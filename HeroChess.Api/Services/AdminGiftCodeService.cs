// Vai trò file: Gift code: admin tạo/sửa, người chơi quy đổi. Quy đổi chạy trong transaction với row lock để chống quy đổi trùng.
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Cryptography;
using Npgsql;

namespace HeroChess.Api.Services;

/// <summary>
/// Quản lý Gift Code và bundle thưởng; khi player đổi mã, khóa dữ liệu rồi cấp Xu/Hero và ghi redemption trong một
/// transaction.
/// </summary>
public sealed class AdminGiftCodeService(AppDbContext db, AdminAuditWriter audit, TimeProvider clock)
{
    // PlayersAsync: Tìm player bằng tiêu chí và cursor để admin chọn người nhận Gift Code.
    public async Task<GiftCodePlayerPageDto> PlayersAsync(string? query, string sort, string? cursor, int limit, CancellationToken ct)
    {
        if (sort is not ("name" or "uid")) throw new ApiException(400, "INVALID_SORT", "sort must be name or uid.");
        limit = Math.Clamp(limit, 1, 50);
        var players = db.Players.AsNoTracking().Where(x => x.Status == "active");
        if (!string.IsNullOrWhiteSpace(query))
        {
            var text = query.Trim().ToLowerInvariant();
            players = players.Where(x => x.DisplayName.ToLower().Contains(text) || x.Uid.ToLower().Contains(text));
        }
        var total = await players.CountAsync(ct);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            string[]? after;
            try { after = JsonSerializer.Deserialize<string[]>(CursorCodec.ParseText(cursor)); }
            catch (JsonException) { throw new ApiException(400, "INVALID_CURSOR", "Invalid player cursor."); }
            if (after is not { Length: 3 } || after[0] != sort || after.Any(x => x is null))
                throw new ApiException(400, "INVALID_CURSOR", "Invalid player cursor.");
            var key = after[1]; var uid = after[2];
            players = sort == "uid" ? players.Where(x => x.Uid.CompareTo(uid) > 0) :
                players.Where(x => x.DisplayName.CompareTo(key) > 0 || (x.DisplayName == key && x.Uid.CompareTo(uid) > 0));
        }
        var ordered = sort == "uid" ? players.OrderBy(x => x.Uid) : players.OrderBy(x => x.DisplayName).ThenBy(x => x.Uid);
        var rows = await ordered.Select(x => new GiftCodePlayerDto(x.Id, x.DisplayName, x.Uid)).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToArray();
        var next = rows.Count > limit ? CursorCodec.FormatText(JsonSerializer.Serialize(new[] { sort, page[^1].DisplayName, page[^1].Uid })) : null;
        return new(page, next, total);
    }

    // RecipientsAsync: Đọc hồ sơ các player trong danh sách người nhận đã chỉ định của mã quà.
    private async Task<Dictionary<Guid, IReadOnlyList<GiftCodePlayerDto>>> RecipientsAsync(IEnumerable<Guid> giftIds, CancellationToken ct)
    {
        var ids = giftIds.ToArray();
        if (ids.Length == 0) return [];
        var rows = await (from r in db.GiftCodeRecipients.AsNoTracking() join p in db.Players.AsNoTracking() on r.PlayerId equals p.Id
            where ids.Contains(r.GiftCodeId) orderby p.DisplayName, p.Uid
            select new { r.GiftCodeId, Player = new GiftCodePlayerDto(p.Id, p.DisplayName, p.Uid) }).ToListAsync(ct);
        return rows.GroupBy(x => x.GiftCodeId).ToDictionary(g => g.Key, g => (IReadOnlyList<GiftCodePlayerDto>)g.Select(x => x.Player).ToArray());
    }

    // RewardsAsync: Đọc và mô tả gói Hero/Xu cấu hình cho Gift Code để form quản trị và chi tiết mã hiển thị thống nhất.
    private async Task<Dictionary<Guid, GiftCodeRewardsDto>> RewardsAsync(IReadOnlyList<GiftCode> codes, CancellationToken ct)
    {
        if (codes.Count == 0) return [];
        var ids = codes.Select(c => c.Id).ToArray();
        var links = await db.GiftCodeRewardHeroes.AsNoTracking().Where(x => ids.Contains(x.GiftCodeId)).ToListAsync(ct);
        var heroIds = links.Select(x => x.HeroId).Concat(codes.Where(c => c.RewardHeroId.HasValue).Select(c => c.RewardHeroId!.Value)).Distinct().ToArray();
        var heroes = await (await ReleaseBalance.AvailableAsync(db, ct)).Where(h => heroIds.Contains(h.Id))
            .Select(h => new GiftCodeHeroDto(h.Id, h.Name, h.Code)).ToDictionaryAsync(h => h.HeroId, ct);
        return codes.ToDictionary(c => c.Id, c => new GiftCodeRewardsDto(c.RewardKind == "coin" ? c.RewardQuantity : c.RewardCoins,
            links.Where(x => x.GiftCodeId == c.Id).Select(x => x.HeroId).Concat(c.RewardHeroId.HasValue ? [c.RewardHeroId.Value] : [])
                .Distinct().Where(heroes.ContainsKey).Select(id => heroes[id]).OrderBy(h => h.HeroName).ToArray()));
    }

    // ListAsync: Danh sách gift code kèm số lượt đã quy đổi; lọc theo trạng thái và tìm theo mã.
    public async Task<AdminGiftCodePageDto> ListAsync(string? query, bool? active, string? cursor, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        var codes = db.GiftCodes.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query)) codes = codes.Where(x => x.Code.ToUpper().Contains(query.Trim().ToUpper()));
        if (active.HasValue) codes = codes.Where(x => x.IsActive == active.Value);
        var total = await codes.CountAsync(ct);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var (at, id) = CursorCodec.Parse(cursor);
            codes = codes.Where(x => x.CreatedAt < at || (x.CreatedAt == at && x.Id.CompareTo(id) < 0));
        }
        var rows = await codes.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var counts = await RedemptionCountsAsync(page.Select(x => x.Id), ct);
        var recipients = await RecipientsAsync(page.Select(x => x.Id), ct);
        var rewards = await RewardsAsync(page, ct);
        var items = page.Select(x => ToDto(x, counts.GetValueOrDefault(x.Id), recipients.GetValueOrDefault(x.Id) ?? [], rewards[x.Id])).ToArray();
        string? next = null;
        if (rows.Count > limit) next = CursorCodec.Format(page[^1].CreatedAt, page[^1].Id);
        return new(items, next, total);
    }

    // DetailAsync: Chi tiết một gift code.
    public async Task<AdminGiftCodeDto> DetailAsync(Guid giftCodeId, CancellationToken ct)
    {
        var code = await db.GiftCodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == giftCodeId, ct)
            ?? throw new ApiException(404, "GIFT_CODE_NOT_FOUND", "The gift code was not found.");
        var counts = await RedemptionCountsAsync([code.Id], ct);
        var recipients = await RecipientsAsync([code.Id], ct);
        var rewards = await RewardsAsync([code], ct);
        return ToDto(code, counts.GetValueOrDefault(code.Id), recipients.GetValueOrDefault(code.Id) ?? [], rewards[code.Id]);
    }

    // CreateAsync: Tạo gift code; mã để trống thì server sinh mã ngẫu nhiên không trùng.
    public async Task<AdminGiftCodeDto> CreateAsync(Guid actorId, AdminGiftCodeUpsertRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var kind = request.RewardKind?.Trim().ToLowerInvariant();
        if (kind is not ("coin" or "hero" or "bundle"))
            throw new ApiException(400, "INVALID_REWARD_KIND", "rewardKind must be coin, hero or bundle.");
        var rewardHeroIds = (request.RewardHeroIds ?? []).Distinct().ToArray();
        if (kind == "bundle")
        {
            if (request.CoinAmount < 0 || rewardHeroIds.Length > 50 || (request.CoinAmount == 0 && rewardHeroIds.Length == 0) || request.RewardQuantity != 1)
                throw new ApiException(400, "INVALID_REWARD_BUNDLE", "A bundle requires positive coins and/or 1 to 50 distinct heroes, and quantity=1.");
            if (request.RewardHeroId is not null || request.RewardCosmeticId is not null)
                throw new ApiException(400, "INVALID_REWARD_TARGET", "Use rewardHeroIds for a bundle.");
            if (await (await ReleaseBalance.AvailableAsync(db, ct)).CountAsync(h => rewardHeroIds.Contains(h.Id) && h.IsEnabled && !h.IsTestFixture && !h.Code.StartsWith("dev-"), ct) != rewardHeroIds.Length)
                throw new ApiException(422, "HERO_NOT_FOUND", "One or more reward heroes are unavailable.");
        }
        else if (request.CoinAmount != 0 || rewardHeroIds.Length > 0)
            throw new ApiException(400, "INVALID_REWARD_TARGET", "Multiple rewards require rewardKind=bundle.");
        if (request.RewardQuantity <= 0) throw new ApiException(400, "INVALID_REWARD_QUANTITY", "rewardQuantity must be positive.");
        if (request.MaxRedemptions <= 0) throw new ApiException(400, "INVALID_MAX_REDEMPTIONS", "maxRedemptions must be positive or null for unlimited.");
        if (request.MaxPerPlayer != 1) throw new ApiException(400, "INVALID_MAX_PER_PLAYER", "Each account may redeem a code once.");
        if (request.Audience is not ("all" or "selected") || request.UsageMode is not ("per_player" or "single_use"))
            throw new ApiException(400, "INVALID_GIFT_POLICY", "Choose a valid audience and usage mode.");
        var playerIds = (request.PlayerIds ?? []).Distinct().ToArray();
        if ((request.Audience == "selected" && playerIds.Length is < 1 or > 200) || (request.Audience == "all" && playerIds.Length != 0))
            throw new ApiException(400, "INVALID_RECIPIENTS", "Selected audience requires 1 to 200 distinct active players; all audience must not specify players.");
        if (playerIds.Length > 0 && await db.Players.CountAsync(x => playerIds.Contains(x.Id) && x.Status == "active", ct) != playerIds.Length)
            throw new ApiException(422, "RECIPIENT_UNAVAILABLE", "One or more selected players are unavailable.");
        if (request.ExpiresAt is not null && request.ExpiresAt <= (request.StartsAt ?? now))
            throw new ApiException(400, "INVALID_EXPIRY", "expiresAt must be after startsAt.");
        if (kind == "hero")
        {
            if (request.RewardQuantity != 1) throw new ApiException(400, "INVALID_REWARD_QUANTITY", "A hero reward grants exactly one hero.");
            if (request.RewardHeroId is null) throw new ApiException(400, "REWARD_HERO_REQUIRED", "rewardHeroId is required for hero rewards.");
            if (!await (await ReleaseBalance.AvailableAsync(db, ct)).AnyAsync(x => x.Id == request.RewardHeroId && x.IsEnabled && !x.IsTestFixture && !x.Code.StartsWith("dev-"), ct))
                throw new ApiException(422, "HERO_NOT_FOUND", "The reward hero is unavailable.");
            if (request.RewardCosmeticId is not null) throw new ApiException(400, "INVALID_REWARD_TARGET", "Hero rewards cannot reference a cosmetic.");
        }
        if (kind == "coin" && request.RewardHeroId is not null || kind == "coin" && request.RewardCosmeticId is not null)
            throw new ApiException(400, "INVALID_REWARD_TARGET", "Coin rewards cannot reference a hero or cosmetic.");

        var code = request.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code))
        {
            do { code = NewCode(); }
            while (await db.GiftCodes.AsNoTracking().AnyAsync(x => x.Code == code, ct));
        }
        else
        {
            if (code.Length is < 3 or > 64 || code.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
                throw new ApiException(400, "INVALID_GIFT_CODE", "Use 3 to 64 letters, digits, hyphens or underscores.");
            if (await db.GiftCodes.AsNoTracking().AnyAsync(x => x.Code.Trim().ToUpper() == code, ct))
                throw new ApiException(409, "GIFT_CODE_EXISTS", "A gift code with this code already exists.");
        }

        var row = new GiftCode
        {
            Id = Guid.NewGuid(), Code = code, RewardKind = kind, RewardQuantity = request.RewardQuantity,
            RewardHeroId = kind == "hero" ? request.RewardHeroId : null,
            RewardCosmeticId = kind == "cosmetic" ? request.RewardCosmeticId : null,
            RewardCoins = kind == "bundle" ? request.CoinAmount : 0,
            StartsAt = request.StartsAt?.ToUniversalTime() ?? now, ExpiresAt = request.ExpiresAt?.ToUniversalTime(),
            MaxRedemptions = request.UsageMode == "single_use" ? 1 : request.MaxRedemptions, MaxPerPlayer = 1,
            Audience = request.Audience, UsageMode = request.UsageMode,
            IsActive = request.IsActive ?? true, CreatedBy = actorId, CreatedAt = now, UpdatedAt = now
        };
        db.GiftCodes.Add(row);
        db.GiftCodeRewardHeroes.AddRange(rewardHeroIds.Select(id => new GiftCodeRewardHero { GiftCodeId = row.Id, HeroId = id }));
        db.GiftCodeRecipients.AddRange(playerIds.Select(id => new GiftCodeRecipient { GiftCodeId = row.Id, PlayerId = id }));
        audit.Write(actorId, "giftcode.create", "gift_code", row.Id.ToString("D"), null,
            new { row.Code, row.RewardKind, row.RewardQuantity, row.RewardCoins, RewardHeroIds = rewardHeroIds, row.MaxRedemptions, row.MaxPerPlayer, row.Audience, row.UsageMode, PlayerIds = playerIds }, request.Reason);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505", ConstraintName: "uq_gift_code_normalized" or "uq_gift_code_code" })
        { throw new ApiException(409, "GIFT_CODE_EXISTS", "A gift code with this code already exists."); }
        return await DetailAsync(row.Id, ct);
    }

    // UpdateAsync: Sửa cấu hình gift code; không cho giảm maxRedemptions xuống dưới số lượt đã quy đổi.
    public async Task<AdminGiftCodeDto> UpdateAsync(Guid actorId, Guid giftCodeId, AdminGiftCodeUpdateRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await db.GiftCodes.FromSqlInterpolated($"SELECT * FROM hero_chess.gift_code WHERE id={giftCodeId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "GIFT_CODE_NOT_FOUND", "The gift code was not found.");
        var before = new { row.IsActive, row.ExpiresAt, row.MaxRedemptions, row.MaxPerPlayer };
        if (request.IsActive.HasValue) row.IsActive = request.IsActive.Value;
        if (request.ExpiresAt.HasValue) row.ExpiresAt = request.ExpiresAt.Value.ToUniversalTime();
        if (request.ClearExpiry && request.ExpiresAt.HasValue) throw new ApiException(400, "INVALID_EXPIRY", "Cannot set and clear expiry together.");
        if (request.ClearExpiry) row.ExpiresAt = null;
        if (request.ExpiresAt.HasValue && row.ExpiresAt <= row.StartsAt) throw new ApiException(400, "INVALID_EXPIRY", "Expiry must be after the start time.");
        if (request.ClearMaxRedemptions)
        {
            if (request.MaxRedemptions.HasValue || row.UsageMode == "single_use") throw new ApiException(400, "INVALID_MAX_REDEMPTIONS", "Cannot clear the limit for a single-use code or set and clear together.");
            row.MaxRedemptions = null;
        }
        if (request.MaxRedemptions.HasValue)
        {
            if (request.MaxRedemptions.Value <= 0) throw new ApiException(400, "INVALID_MAX_REDEMPTIONS", "maxRedemptions must be positive.");
            if (row.UsageMode == "single_use" && request.MaxRedemptions != 1) throw new ApiException(400, "INVALID_MAX_REDEMPTIONS", "A single-use code has a fixed limit of one.");
            var used = await db.GiftCodeRedemptions.AsNoTracking().CountAsync(x => x.GiftCodeId == giftCodeId, ct);
            if (request.MaxRedemptions.Value < used)
                throw new ApiException(409, "MAX_REDEMPTIONS_BELOW_USED", "maxRedemptions cannot be lower than the number of existing redemptions.");
            row.MaxRedemptions = request.MaxRedemptions.Value;
        }
        if (request.MaxPerPlayer.HasValue)
        {
            if (request.MaxPerPlayer.Value != 1) throw new ApiException(400, "INVALID_MAX_PER_PLAYER", "Each account may redeem a code once.");
            row.MaxPerPlayer = 1;
        }
        row.UpdatedAt = clock.GetUtcNow();
        var after = new { row.IsActive, row.ExpiresAt, row.MaxRedemptions, row.MaxPerPlayer };
        audit.Write(actorId, "giftcode.update", "gift_code", giftCodeId.ToString("D"), before, after, request.Reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await DetailAsync(giftCodeId, ct);
    }

    // RedemptionsAsync: Lịch sử quy đổi của một gift code.
    public async Task<AdminGiftCodeRedemptionPageDto> RedemptionsAsync(Guid giftCodeId, string? cursor, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        var query = db.GiftCodeRedemptions.AsNoTracking().Where(x => x.GiftCodeId == giftCodeId);
        var total = await query.CountAsync(ct);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var (at, id) = CursorCodec.Parse(cursor);
            query = query.Where(x => x.RedeemedAt < at || (x.RedeemedAt == at && x.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(x => x.RedeemedAt).ThenByDescending(x => x.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var names = await db.Players.AsNoTracking().Where(x => page.Select(p => p.PlayerId).Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
        var items = page.Select(x => new AdminGiftCodeRedemptionDto(x.Id, x.PlayerId, names.GetValueOrDefault(x.PlayerId),
            x.RewardKind, x.RewardQuantity, x.CoinBalanceAfter, x.RedeemedAt,
            x.Rewards.RootElement.TryGetProperty("coinAmount", out _) ? x.Rewards.Deserialize<GiftCodeRewardsDto>(GameJson.Options) : null)).ToArray();
        string? next = null;
        if (rows.Count > limit) next = CursorCodec.Format(page[^1].RedeemedAt, page[^1].Id);
        return new(items, next, total);
    }

    // RedeemAsync: Người chơi quy đổi mã. Lock gift_code để serialize, kiểm tra hạn dùng và trao thưởng trong một transaction.
    // ponytail: one code serializes claims; use a counter plus per-player unique claim if event volume outgrows this lock.
    public async Task<RedeemGiftCodeDto> RedeemAsync(Guid playerId, RedeemGiftCodeRequest request, CancellationToken ct)
    {
        var code = request.Code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code)) throw new ApiException(400, "CODE_REQUIRED", "A gift code is required.");
        if (code.Length > 64) throw new ApiException(400, "INVALID_GIFT_CODE", "The code must not exceed 64 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await db.GiftCodes.FromSqlInterpolated($"SELECT * FROM hero_chess.gift_code WHERE upper(btrim(code))={code} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "GIFT_CODE_NOT_FOUND", "The gift code was not found.");
        var now = clock.GetUtcNow();
        if (!row.IsActive) throw new ApiException(409, "GIFT_CODE_INACTIVE", "The gift code is not active.");
        if (now < row.StartsAt) throw new ApiException(409, "GIFT_CODE_NOT_STARTED", "The gift code is not active yet.");
        if (row.ExpiresAt is not null && now >= row.ExpiresAt) throw new ApiException(409, "GIFT_CODE_EXPIRED", "The gift code has expired.");
        if (row.Audience == "selected" && !await db.GiftCodeRecipients.AnyAsync(x => x.GiftCodeId == row.Id && x.PlayerId == playerId, ct))
            throw new ApiException(403, "GIFT_CODE_NOT_ELIGIBLE", "This gift code is not available to your account.");
        var used = await db.GiftCodeRedemptions.AsNoTracking().CountAsync(x => x.GiftCodeId == row.Id, ct);
        var limit = row.UsageMode == "single_use" ? 1 : row.MaxRedemptions;
        if (limit.HasValue && used >= limit.Value) throw new ApiException(409, "GIFT_CODE_EXHAUSTED", "The gift code has reached its redemption limit.");
        var usedByPlayer = await db.GiftCodeRedemptions.AsNoTracking().CountAsync(x => x.GiftCodeId == row.Id && x.PlayerId == playerId, ct);
        if (usedByPlayer > 0) throw new ApiException(409, "GIFT_CODE_ALREADY_REDEEMED", "You have already redeemed this gift code.");
        var wallet = await db.Wallets.FromSqlInterpolated($"SELECT * FROM hero_chess.player_wallet WHERE player_id={playerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PLAYER_WALLET_NOT_FOUND", "The player wallet was not found.");

        var coins = row.RewardKind == "coin" ? row.RewardQuantity : row.RewardKind == "bundle" ? row.RewardCoins : 0;
        var heroIds = row.RewardKind == "hero" ? new[] { row.RewardHeroId!.Value } : row.RewardKind == "bundle"
            ? await db.GiftCodeRewardHeroes.Where(x => x.GiftCodeId == row.Id).Select(x => x.HeroId).OrderBy(x => x).ToArrayAsync(ct) : [];
        var heroes = await (await ReleaseBalance.AvailableAsync(db, ct)).Where(x => heroIds.Contains(x.Id) && x.IsEnabled && !x.IsTestFixture && !x.Code.StartsWith("dev-"))
            .Select(x => new GiftCodeHeroDto(x.Id, x.Name, x.Code)).ToDictionaryAsync(x => x.HeroId, ct);
        if (heroes.Count != heroIds.Length || (row.RewardKind == "bundle" && coins == 0 && heroIds.Length == 0))
            throw new ApiException(409, "GIFT_REWARD_UNAVAILABLE", "The gift rewards are unavailable.");
        var granted = new List<GiftCodeHeroDto>();
        var skipped = new List<Guid>();
        foreach (var heroId in heroIds)
        {
            if (await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO hero_chess.player_hero(player_id,hero_id,acquired_via,acquired_at) VALUES({playerId},{heroId},'admin',{now}) ON CONFLICT(player_id,hero_id) DO NOTHING", ct) == 1)
                granted.Add(heroes[heroId]);
            else skipped.Add(heroId);
        }
        if (coins == 0 && granted.Count == 0 && row.RewardKind is "hero" or "bundle")
            throw new ApiException(409, row.RewardKind == "hero" ? "HERO_ALREADY_OWNED" : "NO_REWARDS_AVAILABLE", "You already own all heroes in this gift code. The code was not consumed.");
        long? balanceAfter = null;
        if (coins > 0)
        {
            if (wallet.Balance > long.MaxValue - coins) throw new ApiException(422, "COIN_BALANCE_OVERFLOW", "The reward exceeds the wallet balance limit.");
            wallet.Balance += coins;
            balanceAfter = wallet.Balance;
            db.CoinTransactions.Add(new CoinTransaction
            {
                Id = Guid.NewGuid(), PlayerId = playerId, IdempotencyKey = $"giftcode:{row.Id}:{usedByPlayer + 1}",
                Kind = "admin_adjustment", Amount = coins, BalanceAfter = wallet.Balance, CreatedAt = now
            });
        }
        if (row.RewardKind == "cosmetic")
        {
            var cosmeticId = row.RewardCosmeticId!.Value;
            if (await db.PlayerCosmetics.AsNoTracking().AnyAsync(x => x.PlayerId == playerId && x.CosmeticId == cosmeticId, ct))
                throw new ApiException(409, "COSMETIC_ALREADY_OWNED", "You already own this cosmetic.");
            db.PlayerCosmetics.Add(new PlayerCosmetic { PlayerId = playerId, CosmeticId = cosmeticId, AcquiredAt = now });
        }
        var rewards = new GiftCodeRewardsDto(coins, granted, skipped);

        db.GiftCodeRedemptions.Add(new GiftCodeRedemption
        {
            Id = Guid.NewGuid(), GiftCodeId = row.Id, PlayerId = playerId, RedemptionNo = usedByPlayer + 1,
            RewardKind = row.RewardKind, RewardQuantity = row.RewardQuantity, CoinBalanceAfter = balanceAfter, RedeemedAt = now, Rewards = GameJson.Document(rewards)
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(row.Code, row.RewardKind, row.RewardQuantity, row.RewardHeroId, row.RewardCosmeticId,
            wallet.Balance.ToString(System.Globalization.CultureInfo.InvariantCulture), rewards);
    }

    // RedemptionCountsAsync: Đếm số lượt đã quy đổi theo gift code.
    private async Task<Dictionary<Guid, int>> RedemptionCountsAsync(IEnumerable<Guid> giftCodeIds, CancellationToken ct)
    {
        var ids = giftCodeIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        var rows = await db.GiftCodeRedemptions.AsNoTracking().Where(x => ids.Contains(x.GiftCodeId)).GroupBy(x => x.GiftCodeId)
            .Select(g => new { GiftCodeId = g.Key, Count = g.Count() }).ToListAsync(ct);
        return rows.ToDictionary(x => x.GiftCodeId, x => x.Count);
    }

    // ToDto: Dựng DTO gift code kèm số lượt đã quy đổi.
    private static AdminGiftCodeDto ToDto(GiftCode row, int redemptionCount, IReadOnlyList<GiftCodePlayerDto> recipients, GiftCodeRewardsDto rewards) => new(row.Id, row.Code, row.RewardKind,
        row.RewardQuantity, row.RewardHeroId, row.RewardCosmeticId, row.StartsAt, row.ExpiresAt, row.MaxRedemptions,
        1, row.IsActive, redemptionCount, row.CreatedAt, row.UpdatedAt, row.Audience, row.UsageMode, recipients, rewards);

    // NewCode: Sinh mã gift code 12 ký tự dễ gõ, chỉ chữ hoa và số tránh ký tự nhầm lẫn.
    private static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Create(12, alphabet, (span, chars) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        });
    }
}
