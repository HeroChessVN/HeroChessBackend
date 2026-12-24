// Vai trò file: Quản trị nội dung catalog (hero, trait, phe, skill, bộ luật). Mọi thay đổi ghi audit trong cùng transaction.
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Quản lý catalog Hero, phe, skill và timer; kiểm tra model/tham số/revision và ghi audit, không viết lại snapshot
/// của trận đã chốt.
/// </summary>
public sealed partial class AdminCatalogService(AppDbContext db, AdminAuditWriter audit, HeroChess.Rules.Skills.CommandSkillRegistry skillRegistry)
{
    // HeroOptionsAsync: Tải nhân vật lịch sử, loại quân và model dùng cho form Hero; không tạo Hero hoặc tự bật model mới.
    public async Task<AdminHeroOptionsDto> HeroOptionsAsync(CancellationToken ct) => new(
        await db.HistoricalCharacters.AsNoTracking().OrderBy(c => c.Name).Select(c => new AdminHistoricalCharacterDto(c.Id, c.Code, c.Name)).ToArrayAsync(ct),
        AdminHeroModels.Keys, await HeroSpMaximumAsync(ct));

    // ListHeroesAsync: Danh sách hero cho admin, bao gồm cả hero đang tắt; lọc theo lớp/phe/trạng thái và tìm theo tên hoặc mã.
    public async Task<AdminHeroPageDto> ListHeroesAsync(string? query, string? classCode, string? factionCode, bool? enabled,
        bool? inShop, string? cursor, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 200);
        var heroes = db.Heroes.AsNoTracking().Where(x => !x.IsTestFixture && !x.Code.StartsWith("dev-"));
        if (!string.IsNullOrWhiteSpace(query))
        {
            var text = query.Trim();
            heroes = heroes.Where(x => x.Name.Contains(text) || x.Code.Contains(text));
        }
        if (!string.IsNullOrWhiteSpace(classCode)) heroes = heroes.Where(x => x.ClassCode == classCode);
        if (enabled.HasValue) heroes = heroes.Where(x => x.IsEnabled == enabled.Value);
        if (inShop.HasValue) heroes = heroes.Where(x => x.IsInShop == inShop.Value);
        if (!string.IsNullOrWhiteSpace(factionCode))
            heroes = heroes.Where(x => db.HeroFactions.Any(f => f.HeroId == x.Id &&
                db.Factions.Any(k => k.Id == f.FactionId && k.Code == factionCode)));
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            // Hero không có created_at nên phân trang keyset theo mã (duy nhất và tăng dần).
            var afterCode = CursorCodec.ParseText(cursor);
            // CompareTo dịch được thành `code > @p` trong PostgreSQL; cùng thứ tự với ORDER BY nên cursor khớp.
            heroes = heroes.Where(x => x.Code.CompareTo(afterCode) > 0);
        }
        var total = await heroes.CountAsync(ct);
        var rows = await heroes.OrderBy(x => x.Code).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var dtos = await BuildHeroesAsync(page, ct);
        string? next = null;
        if (rows.Count > limit) next = CursorCodec.FormatText(page[^1].Code);
        return new(dtos, next, total);
    }

    // HeroDetailAsync: Chi tiết Hero, số chủ sở hữu, doanh thu và lịch sử giá; trường skin/team skill legacy được trả rỗng.
    public async Task<AdminHeroDetailDto> HeroDetailAsync(Guid heroId, CancellationToken ct)
    {
        var hero = await db.Heroes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == heroId, ct)
            ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found.");
        var dtos = await BuildHeroesAsync([hero], ct);
        var ownerCount = await db.PlayerHeroes.AsNoTracking().CountAsync(x => x.HeroId == heroId, ct);
        var revenue = await db.CoinTransactions.AsNoTracking().Where(x => x.HeroId == heroId)
            .SumAsync(x => (long?)(-x.Amount), ct) ?? 0;
        var auditRows = await db.AdminAuditLogs.AsNoTracking()
            .Where(x => x.EntityType == "hero" && x.EntityId == heroId.ToString("D") && x.Action == "hero.price.update")
            .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);
        var history = auditRows.Select(x => new AdminPriceChangeDto(x.Id, x.ActorUserId,
            PriceOf(x.BeforeData) ?? "", PriceOf(x.AfterData) ?? "", x.Reason, x.CreatedAt)).ToArray();
        // Legacy response fields remain empty for compatibility; hero detail does not own team skills or skins.
        return new(dtos[0], [], [], ownerCount, revenue, history);
    }

    // CreateHeroAsync: Tạo hero mới; mã là duy nhất, giá và lớp được kiểm tra server-side.
    public async Task<AdminHeroDto> CreateHeroAsync(Guid actorId, AdminHeroUpsertRequest request, CancellationToken ct)
    {
        var reason = AdminValidation.RequireReason(request.Reason);
        var name = AdminValidation.RequireName(request.Name);
        var code = request.Code is null ? Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()
            : AdminValidation.RequireCode(request.Code);
        var price = request.CoinPrice is null ? 0 : AdminValidation.ParseHeroPrice(request.CoinPrice);
        var classCode = request.ClassCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(classCode)) throw new ApiException(400, "CLASS_REQUIRED", "classCode is required.");
        if (!await db.ChessClasses.AsNoTracking().AnyAsync(x => x.Code == classCode, ct))
            throw new ApiException(422, "CLASS_NOT_FOUND", "The chess class does not exist.");
        if (await db.Heroes.AsNoTracking().AnyAsync(x => x.Code == code, ct))
            throw new ApiException(409, "HERO_CODE_EXISTS", "A hero with this code already exists.");
        var maximum = await HeroSpMaximumAsync(ct);
        if (request.SetupPoints is int manual) AdminValidation.RequireSetupPoints(classCode, manual, maximum);
        if (classCode != "SOLDIER" && request.CharacterId is null)
            throw new ApiException(400, "CHARACTER_REQUIRED", "Choose the historical character for this hero variant.");
        if (request.CharacterId.HasValue && !await db.HistoricalCharacters.AnyAsync(c => c.Id == request.CharacterId, ct))
            throw new ApiException(422, "CHARACTER_NOT_FOUND", "The historical character does not exist.");
        var hero = new Hero
        {
            Id = Guid.NewGuid(), Code = code, Name = name, ClassCode = classCode,
            CoinPrice = price, IsEnabled = request.IsEnabled ?? false, IsInShop = request.IsInShop ?? false,
            IsStarter = request.IsStarter ?? false, IsTestFixture = false,
            AssetKey = EmptyToNull(request.AssetKey), Description = EmptyToNull(request.Description), TraitId = request.TraitId, CharacterId = request.CharacterId
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var trait = await CheckTraitAsync(hero, ct);
        hero.SetupPoints = HeroBalance.Price(classCode, trait, maximum, request.SetupPoints);
        RequireModel(hero);
        db.Heroes.Add(hero);
        audit.Write(actorId, "hero.create", "hero", hero.Id.ToString("D"), null,
            new { manualSp = request.SetupPoints.HasValue, hero.Code, hero.Name, hero.CoinPrice, hero.CharacterId, hero.SetupPoints, hero.IsEnabled, hero.IsStarter, hero.IsInShop, hero.AssetKey, hero.TraitId }, reason);
        await SaveContentAsync(ct);
        await transaction.CommitAsync(ct);
        return (await BuildHeroesAsync([hero], ct))[0];
    }

    // UpdateHeroAsync: Sửa thông tin hero; chỉ trường được gửi mới thay đổi, giá và thông tin tướng lưu cùng giao dịch.
    public async Task<AdminHeroDto> UpdateHeroAsync(Guid actorId, Guid heroId, AdminHeroUpdateRequest request, CancellationToken ct)
    {
        var reason = AdminValidation.RequireReason(request.Reason);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('hero_chess_release_publish'))", ct);
        var hero = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE id={heroId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found.");
        if (request.CoinPrice is not null)
        {
            var price = AdminValidation.ParseHeroPrice(request.CoinPrice);
            if (price != hero.CoinPrice)
            {
                audit.Write(actorId, "hero.price.update", "hero", heroId.ToString("D"),
                    new { coinPrice = hero.CoinPrice.ToString() }, new { coinPrice = price.ToString() }, reason);
                hero.CoinPrice = price;
            }
        }
        var before = new { hero.Name, hero.SetupPoints, hero.IsEnabled, hero.AssetKey, hero.Description, hero.TraitId, hero.IsStarter, hero.IsInShop, hero.CharacterId };
        if (request.Name is not null) hero.Name = AdminValidation.RequireName(request.Name);
        if (request.SetupPoints.HasValue)
            hero.SetupPoints = AdminValidation.RequireSetupPoints(hero.ClassCode, request.SetupPoints.Value, await HeroSpMaximumAsync(ct));
        if (request.IsEnabled.HasValue) hero.IsEnabled = request.IsEnabled.Value;
        if (request.AssetKey is not null) hero.AssetKey = EmptyToNull(request.AssetKey);
        if (request.Description is not null) hero.Description = EmptyToNull(request.Description);
        if (request.IsStarter.HasValue) hero.IsStarter = request.IsStarter.Value;
        if (request.IsInShop.HasValue) hero.IsInShop = request.IsInShop.Value;
        if (request.CharacterId.HasValue && request.CharacterId != hero.CharacterId)
        {
            if (hero.CharacterId.HasValue) throw new ApiException(400, "CHARACTER_IMMUTABLE", "An assigned historical identity cannot be replaced.");
            if (!await db.HistoricalCharacters.AnyAsync(c => c.Id == request.CharacterId, ct))
                throw new ApiException(422, "CHARACTER_NOT_FOUND", "The historical character does not exist.");
            hero.CharacterId = request.CharacterId;
        }
        if (request.ClearTrait && request.TraitId.HasValue)
            throw new ApiException(422, "TRAIT_CONFLICT", "Choose a trait or remove the current one.");
        if ((request.ClearTrait || request.TraitId.HasValue) && request.TraitId != hero.TraitId)
        {
            hero.TraitId = request.TraitId;
            var trait = await CheckTraitAsync(hero, ct);
            if (!request.SetupPoints.HasValue)
                hero.SetupPoints = HeroBalance.Price(hero.ClassCode, trait, await HeroSpMaximumAsync(ct));
        }
        RequireModel(hero);
        var after = new { manualSp = request.SetupPoints.HasValue, hero.Name, hero.SetupPoints, hero.IsEnabled, hero.AssetKey, hero.Description, hero.TraitId, hero.IsStarter, hero.IsInShop, hero.CharacterId };
        audit.Write(actorId, "hero.update", "hero", heroId.ToString("D"), before, after, reason);
        await db.SaveChangesAsync(ct);
        if ((before.IsStarter && before.IsEnabled) != (hero.IsStarter && hero.IsEnabled))
            await StarterArmy.CurrentAsync(db, ct, grant: true);
        await transaction.CommitAsync(ct);
        return (await BuildHeroesAsync([hero], ct))[0];
    }

    // SP tối đa theo bản gameplay hiện hành; catalog chưa phát hành dùng mức mặc định.
    private async Task<int> HeroSpMaximumAsync(CancellationToken ct)
    {
        var config = await db.GameReleases.AsNoTracking()
            .Where(x => x.Status == "published" && db.Rulesets.Any(r => r.Id == x.RulesetId && r.IsActive))
            .Select(x => x.RuntimeConfig).SingleOrDefaultAsync(ct);
        return config is null ? 10 : GameJson.Read<GameplayConfiguration>(config).HeroSpMaximum;
    }

    public async Task<AdminHeroDto> SetHeroFactionAsync(Guid actorId, Guid heroId, AdminHeroFactionRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var hero = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE id={heroId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found.");
        var current = await db.HeroFactions.AsNoTracking().Where(x => x.HeroId == heroId).ToListAsync(ct);
        var before = current.Select(x => x.FactionId.ToString("D")).ToArray();
        if (request.FactionId is not null && !await db.Factions.AsNoTracking().AnyAsync(x => x.Id == request.FactionId, ct))
            throw new ApiException(422, "FACTION_NOT_FOUND", "The faction does not exist.");
        db.HeroFactions.RemoveRange(current);
        if (request.FactionId is not null) db.HeroFactions.Add(new HeroFaction { HeroId = heroId, FactionId = request.FactionId.Value });
        var after = request.FactionId is null ? Array.Empty<string>() : new[] { request.FactionId.Value.ToString("D") };
        audit.Write(actorId, "hero.faction.set", "hero", heroId.ToString("D"), before, after, request.Reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await BuildHeroesAsync([hero], ct))[0];
    }

    // ListSkillsAsync: Danh sách command skill kèm phe và trạng thái draft/live.
    public async Task<IReadOnlyList<AdminSkillDto>> ListSkillsAsync(CancellationToken ct)
    {
        var skills = await db.TeamSkills.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);
        foreach (var item in skills) ReleaseBalance.PrepareLamSon(item);
        return await SkillDtosAsync(skills, ct);
    }

    // UpdateSkillAsync: Sửa metadata, số lần dùng và CD, kiểm cấu hình skill trước lưu; form timer chuyên biệt dùng UpdateSkillTimingAsync có revision và duration/root.
    public async Task<AdminSkillDto> UpdateSkillAsync(Guid actorId, Guid skillId, AdminSkillUpdateRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var skill = await db.TeamSkills.FromSqlInterpolated($"SELECT * FROM hero_chess.team_skill WHERE id={skillId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "SKILL_NOT_FOUND", "The team skill was not found.");
        ReleaseBalance.PrepareLamSon(skill);
        var before = new { skill.Name, skill.Description, skill.IsEnabled, skill.MaxUses, skill.CooldownTurns };
        if (request.Name is not null) skill.Name = AdminValidation.RequireName(request.Name);
        if (request.Description is not null) skill.Description = request.Description;
        if (request.IsEnabled.HasValue) skill.IsEnabled = request.IsEnabled.Value;
        if (request.MaxUses.HasValue)
        {
            var max = skill.ImplementationKey == Rules.Skills.FactionSkillHandler.Forecast ? 10 : short.MaxValue;
            if (request.MaxUses.Value < 1 || request.MaxUses.Value > max)
                throw new ApiException(400, "INVALID_MAX_USES", $"maxUses must be between 1 and {max}.");
            skill.MaxUses = (short)request.MaxUses.Value;
        }
        if (request.CooldownTurns.HasValue)
        {
            if (request.CooldownTurns.Value < 0 || request.CooldownTurns.Value > short.MaxValue)
                throw new ApiException(400, "INVALID_COOLDOWN", "cooldownTurns is outside the supported range.");
            skill.CooldownTurns = (short?)request.CooldownTurns.Value;
        }
        var timingRules = await db.Rulesets.AsNoTracking().Where(r => r.IsActive).Select(r => r.Config).SingleAsync(ct);
        if (skill.IsEnabled && Rules.Skills.SkillTiming.Version(timingRules.RootElement) >= 2 &&
            !Rules.Skills.SkillTiming.ValidCommand(skill.ImplementationKey, skill.CooldownTurns ?? 0, skill.Parameters.RootElement))
            throw new ApiException(400, "INVALID_SKILL_CONFIG", "The skill requires a positive cooldown and valid duration parameters.");
        var after = new { skill.Name, skill.Description, skill.IsEnabled, skill.MaxUses, skill.CooldownTurns };
        audit.Write(actorId, "skill.update", "team_skill", skillId.ToString("D"), before, after, request.Reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await SkillDtosAsync([skill], ct))[0];
    }

    // ListChessClassesAsync: Danh sách lớp quân lấy nguyên từ bảng hero_chess.chess_class; nguồn duy nhất cho form tạo hero.
    public async Task<IReadOnlyList<ChessClassDto>> ListChessClassesAsync(CancellationToken ct) =>
        await db.ChessClasses.AsNoTracking().OrderBy(x => x.Code)
            .Select(x => new ChessClassDto(x.Code, x.NameVi, x.BaseSp, x.RequiredCount, x.BaseMovementCode)).ToListAsync(ct);

    // ListFactionsAsync: Danh sách phe kèm số hero và số skill thuộc phe.
    public async Task<IReadOnlyList<AdminFactionDto>> ListFactionsAsync(CancellationToken ct)
    {
        var factions = await db.Factions.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);
        var heroCounts = await db.HeroFactions.AsNoTracking().GroupBy(x => x.FactionId)
            .Select(g => new { FactionId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.FactionId, x => x.Count, ct);
        var skillCounts = await db.TeamSkills.AsNoTracking().Where(x => x.FactionId != null).GroupBy(x => x.FactionId!.Value)
            .Select(g => new { FactionId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.FactionId, x => x.Count, ct);
        return factions.Select(x => new AdminFactionDto(x.Id, x.Code, x.Name, x.Description,
            heroCounts.GetValueOrDefault(x.Id), skillCounts.GetValueOrDefault(x.Id))).ToArray();
    }

    // CreateFactionAsync: Tạo phe mới; mã là duy nhất.
    public async Task<AdminFactionDto> CreateFactionAsync(Guid actorId, AdminFactionUpsertRequest request, CancellationToken ct)
    {
        var name = AdminValidation.RequireName(request.Name);
        var code = request.Code is null ? Guid.NewGuid().ToString("N")[..8].ToUpperInvariant() : AdminValidation.RequireCode(request.Code);
        if (await db.Factions.AsNoTracking().AnyAsync(x => x.Code == code, ct))
            throw new ApiException(409, "FACTION_CODE_EXISTS", "A faction with this code already exists.");
        var faction = new Faction { Id = Guid.NewGuid(), Code = code, Name = name, Description = request.Description };
        db.Factions.Add(faction);
        audit.Write(actorId, "faction.create", "faction", faction.Id.ToString("D"), null, new { faction.Code, faction.Name }, request.Reason);
        await db.SaveChangesAsync(ct);
        return new(faction.Id, faction.Code, faction.Name, faction.Description, 0, 0);
    }

    // UpdateFactionAsync: Sửa tên/mô tả phe.
    public async Task<AdminFactionDto> UpdateFactionAsync(Guid actorId, Guid factionId, AdminFactionUpdateRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var faction = await db.Factions.FromSqlInterpolated($"SELECT * FROM hero_chess.faction WHERE id={factionId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "FACTION_NOT_FOUND", "The faction was not found.");
        var before = new { faction.Name, faction.Description };
        if (request.Name is not null) faction.Name = AdminValidation.RequireName(request.Name);
        if (request.Description is not null) faction.Description = request.Description;
        var after = new { faction.Name, faction.Description };
        audit.Write(actorId, "faction.update", "faction", factionId.ToString("D"), before, after, request.Reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var heroCount = await db.HeroFactions.AsNoTracking().CountAsync(x => x.FactionId == factionId, ct);
        var skillCount = await db.TeamSkills.AsNoTracking().CountAsync(x => x.FactionId == factionId, ct);
        return new(faction.Id, faction.Code, faction.Name, faction.Description, heroCount, skillCount);
    }

    // ListRulesetsAsync: Bộ luật kèm số trận đã dùng; chỉ đọc, không cho sửa luật thiết kế.
    public async Task<IReadOnlyList<AdminRulesetDto>> ListRulesetsAsync(CancellationToken ct)
    {
        var usage = await db.Matches.AsNoTracking().GroupBy(x => x.RulesetId)
            .Select(g => new { RulesetId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RulesetId, x => x.Count, ct);
        var lastUsed = await db.Matches.AsNoTracking().GroupBy(x => x.RulesetId)
            .Select(g => new { RulesetId = g.Key, Last = g.Max(x => x.CreatedAt) })
            .ToDictionaryAsync(x => x.RulesetId, x => x.Last, ct);
        var rulesets = await db.Rulesets.AsNoTracking().OrderBy(x => x.Code).ToListAsync(ct);
        return rulesets.Select(x => new AdminRulesetDto(x.Id, x.Code, x.Name,
            x.SetupBudget, x.TurnSeconds, x.ActionLimit, x.IsActive, x.Config.RootElement.Clone(),
            usage.GetValueOrDefault(x.Id),
            lastUsed.TryGetValue(x.Id, out var last) ? last : null)).ToArray();
    }

    // PriceOf: Đọc giá coin từ jsonb audit; dữ liệu cũ không có trường thì trả null.
    private static string? PriceOf(JsonDocument? data) =>
        data is not null && data.RootElement.TryGetProperty("coinPrice", out var value) ? value.GetString() : null;

    // BuildHeroesAsync: Dựng DTO hero kèm mã phe và trait; tải theo lô để tránh N+1.
    public async Task<IReadOnlyList<AdminHeroDto>> BuildHeroesAsync(IReadOnlyList<Hero> heroes, CancellationToken ct)
    {
        if (heroes.Count == 0) return [];
        var ids = heroes.Select(x => x.Id).ToArray();
        var links = await db.HeroFactions.AsNoTracking().Where(x => ids.Contains(x.HeroId)).ToListAsync(ct);
        var factionCodes = await db.Factions.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var traitCodes = await db.HeroTraits.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        return heroes.Select(hero => new AdminHeroDto(hero.Id, hero.Code, hero.Name, hero.ClassCode, hero.CharacterId,
            hero.SetupPoints, hero.CoinPrice.ToString(), hero.IsEnabled, hero.IsInShop, hero.IsStarter, hero.IsTestFixture,
            hero.AssetKey, hero.Description,
            links.Where(l => l.HeroId == hero.Id).Select(l => factionCodes.GetValueOrDefault(l.FactionId, "")).Where(c => c.Length > 0).ToArray(),
            hero.TraitId, hero.TraitId is not null ? traitCodes.GetValueOrDefault(hero.TraitId.Value) : null)).ToArray();
    }

    // SkillDtosAsync: Dựng DTO skill; skill chưa có handler thực thi được đánh dấu DRAFT.
    private async Task<IReadOnlyList<AdminSkillDto>> SkillDtosAsync(IReadOnlyList<TeamSkill> skills, CancellationToken ct)
    {
        if (skills.Count == 0) return [];
        var factionIds = skills.Where(x => x.FactionId is not null).Select(x => x.FactionId!.Value).Distinct().ToArray();
        var factionCodes = await db.Factions.AsNoTracking().Where(x => factionIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        return skills.Select(skill => new AdminSkillDto(skill.Id, skill.Code, skill.Name, skill.FactionId,
            skill.FactionId is not null ? factionCodes.GetValueOrDefault(skill.FactionId.Value) : null,
            skill.ImplementationKey, skill.IsEnabled, skill.MaxUses, skill.CooldownTurns, skill.Description,
            skill.IsEnabled && skillRegistry.IsRegistered(skill.ImplementationKey) ? "LIVE" : "DRAFT")).ToArray();
    }

    // EmptyToNull: Chuẩn hóa chuỗi catalog sau trim để phân biệt dữ liệu trống trong các luồng cập nhật.
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // RequireModel: Chặn bật Hero thật chưa có model trong danh sách Unity được đóng gói; fixture test được xử lý riêng.
    private static void RequireModel(Hero hero)
    {
        if (hero.IsEnabled && !hero.IsTestFixture && !AdminHeroModels.HasModel(hero.Name, hero.AssetKey))
            throw new ApiException(422, "HERO_MODEL_REQUIRED", "Choose a model included in the Unity model catalogue before enabling this hero.");
    }
}
