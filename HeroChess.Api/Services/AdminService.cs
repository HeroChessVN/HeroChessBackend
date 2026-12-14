// Vai trò file: Admin đã triển khai đổi giá hero/cosmetic và đọc audit. Chưa có API khóa player hay chỉnh SP/skill.
using System.Globalization;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Cập nhật giá Hero/cosmetic với khóa hàng và audit trong cùng transaction; cung cấp truy vấn nhật ký quản trị.
/// </summary>
public sealed class AdminService(AppDbContext db, TimeProvider clock)
{
    // UpdateHeroPriceAsync: Chuyển yêu cầu đổi giá hero vào logic transaction chung.
    public Task<AdminPriceDto> UpdateHeroPriceAsync(Guid actorId, Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        UpdatePrice(actorId, id, "hero", request, ct);
    // UpdateCosmeticPriceAsync: Chuyển yêu cầu đổi giá cosmetic vào logic transaction chung.
    public Task<AdminPriceDto> UpdateCosmeticPriceAsync(Guid actorId, Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        UpdatePrice(actorId, id, "cosmetic", request, ct);
    // UpdateBoardPriceAsync: Khóa giá bàn cờ, kiểm request cập nhật và ghi audit nguyên tử; dùng cho API admin sửa giá cosmetic.
    public Task<AdminPriceDto> UpdateBoardPriceAsync(Guid actorId, Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        UpdatePrice(actorId, id, "board_cosmetic", request, ct);
    // UpdatePiecePriceAsync: Khóa giá bộ quân, kiểm request cập nhật và ghi audit nguyên tử; không đổi giá giao dịch đã ghi trước đó.
    public Task<AdminPriceDto> UpdatePiecePriceAsync(Guid actorId, Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        UpdatePrice(actorId, id, "piece_cosmetic", request, ct);

    // UpdatePrice: Parse coinPrice, lock nội dung, lưu giá trước/sau và lý do vào audit cùng transaction.
    private async Task<AdminPriceDto> UpdatePrice(Guid actorId, Guid id, string entityType, UpdatePriceRequest request, CancellationToken ct)
    {
        if (!long.TryParse(request.CoinPrice, NumberStyles.None, CultureInfo.InvariantCulture, out var price) || price < 0)
            throw new ApiException(400, "INVALID_COIN_PRICE", "coinPrice must be a non-negative integer string.");
        var reason = entityType is "board_cosmetic" or "piece_cosmetic"
            ? AdminValidation.RequireReason(request.Reason) : request.Reason?.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        long before;
        if (entityType == "hero")
        {
            var entity = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found.");
            before = entity.CoinPrice; entity.CoinPrice = price;
        }
        else if (entityType == "board_cosmetic")
        {
            var entity = await db.BoardCosmetics.FromSqlInterpolated($"SELECT * FROM hero_chess.board_cosmetic WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "BOARD_NOT_FOUND", "The board was not found.");
            if (entity.Code == BoardCosmeticService.DefaultCode && price != 0)
                throw new ApiException(422, "DEFAULT_BOARD_FREE", "The default board is always free.");
            before = entity.CoinPrice; entity.CoinPrice = price;
        }
        else if (entityType == "piece_cosmetic")
        {
            var entity = await db.PieceCosmetics.FromSqlInterpolated($"SELECT * FROM hero_chess.piece_cosmetic WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "PIECE_NOT_FOUND", "The piece set was not found.");
            if (entity.Code == PieceCosmeticService.DefaultCode && price != 0)
                throw new ApiException(422, "DEFAULT_PIECE_FREE", "The default piece set is always free.");
            before = entity.CoinPrice; entity.CoinPrice = price;
        }
        else
        {
            var entity = await db.Cosmetics.FromSqlInterpolated($"SELECT * FROM hero_chess.cosmetic WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "COSMETIC_NOT_FOUND", "The cosmetic was not found.");
            before = entity.CoinPrice; entity.CoinPrice = price;
        }
        var now = clock.GetUtcNow();
        db.AdminAuditLogs.Add(new AdminAuditLog { Id = Guid.NewGuid(), ActorUserId = actorId, Action = "price.update", EntityType = entityType,
            EntityId = id.ToString("D"), BeforeData = GameJson.Document(new { coinPrice = before.ToString() }),
            AfterData = GameJson.Document(new { coinPrice = price.ToString() }), Reason = string.IsNullOrWhiteSpace(reason) ? null : reason, CreatedAt = now });
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return new(id, entityType, price.ToString(), now);
    }

    // AuditAsync: Đọc audit theo cursor thời gian/ID, lọc theo action/đích/actor/khoảng thời gian, giới hạn số bản ghi mỗi trang.
    public async Task<AdminAuditPageDto> AuditAsync(string? cursor, int limit, string? action, string? entityType, string? entityId,
        Guid? actorUserId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct, string? group = null)
    {
        limit = Math.Clamp(limit, 1, 100);
        var query = db.AdminAuditLogs.AsNoTracking().AsQueryable();
        query = group?.Trim().ToLowerInvariant() switch
        {
            null or "" => query,
            "hero" => query.Where(x => x.Action.StartsWith("hero.") && x.Action != "hero.price.update" && x.Action != "hero.shop.set"),
            "skill" => query.Where(x => x.Action.StartsWith("skill.")),
            "coin" => query.Where(x => x.Action.StartsWith("player.coins.")),
            "giftcode" => query.Where(x => x.Action.StartsWith("giftcode.")),
            "shop" => query.Where(x => x.Action == "price.update" || x.Action == "hero.price.update" || x.Action == "hero.shop.set"),
            "player" => query.Where(x => x.Action.StartsWith("player.") && !x.Action.StartsWith("player.coins.")),
            "faction" => query.Where(x => x.Action.StartsWith("faction.")),
            "admin" => query.Where(x => x.Action.StartsWith("admin.")),
            _ => throw new ApiException(400, "INVALID_AUDIT_GROUP", "The audit group is invalid.")
        };
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var (at, id) = CursorCodec.Parse(cursor);
            query = query.Where(x => x.CreatedAt < at || (x.CreatedAt == at && x.Id.CompareTo(id) < 0));
        }
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(x => x.Action == action);
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(x => x.EntityType == entityType);
        if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(x => x.EntityId == entityId);
        if (actorUserId is not null) query = query.Where(x => x.ActorUserId == actorUserId);
        if (from > to) throw new ApiException(400, "INVALID_DATE_RANGE", "from must not be after to.");
        if (from.HasValue) query = query.Where(x => x.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(x => x.CreatedAt <= to.Value.ToUniversalTime());
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(limit + 1).ToListAsync(ct);
        var items = rows.Take(limit).Select(x => new AdminAuditDto(x.Id, x.ActorUserId, x.Action, x.EntityType, x.EntityId,
            x.BeforeData?.RootElement.Clone(), x.AfterData?.RootElement.Clone(), x.Reason, x.CreatedAt)).ToArray();
        string? next = null;
        if (rows.Count > limit)
        {
            var last = rows[limit - 1]; next = CursorCodec.Format(last.CreatedAt, last.Id);
        }
        return new(items, next);
    }
}
