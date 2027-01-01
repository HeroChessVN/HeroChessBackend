using System.Globalization;
// Vai trò file: Mua hero bằng coin server-side; khóa wallet để tránh hai request cùng tiêu một số dư.
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Mua Hero, bàn cờ và bộ quân: khóa ví/giá, kiểm idempotency và quyền sở hữu, cập nhật số dư/cấp món/ledger trong
/// cùng transaction.
/// </summary>
public sealed class ShopService(AppDbContext db, TimeProvider clock)
{
    // PurchaseBoardAsync: Mua bàn cờ trong transaction có khóa ví/catalog, cấp sở hữu và ledger; Idempotency-Key bảo vệ retry sau mất response.
    public async Task<PurchaseBoardCosmeticDto> PurchaseBoardAsync(Guid playerId, Guid boardId, string? expectedCoinPrice, string? idempotencyHeader, CancellationToken ct)
    {
        if (!Guid.TryParse(idempotencyHeader, out var keyId))
            throw new ApiException(400, "INVALID_IDEMPOTENCY_KEY", "Idempotency-Key must be a UUID.");
        var key = keyId.ToString("D");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wallet = await db.Wallets.FromSqlInterpolated($"SELECT * FROM hero_chess.player_wallet WHERE player_id={playerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PLAYER_NOT_FOUND", "The player wallet was not found.");
        var previous = await db.PlayerBoardCosmetics.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
        if (previous is not null)
        {
            if (previous.BoardCosmeticId != boardId) throw KeyConflict();
            var ledger = await db.CoinTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
            await transaction.CommitAsync(ct);
            return new(boardId, true, wallet.Balance.ToString(), Math.Abs(ledger?.Amount ?? 0).ToString());
        }
        if (await db.PlayerPieceCosmetics.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.PlayerHeroes.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.CoinTransactions.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct))
            throw KeyConflict();
        var board = await db.BoardCosmetics.FromSqlInterpolated($"SELECT * FROM hero_chess.board_cosmetic WHERE id={boardId} FOR SHARE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "BOARD_NOT_FOUND", "The board was not found.");
        if (board.Code == BoardCosmeticService.DefaultCode ||
            await db.PlayerBoardCosmetics.AnyAsync(x => x.PlayerId == playerId && x.BoardCosmeticId == boardId, ct))
            throw new ApiException(409, "BOARD_ALREADY_OWNED", "The board is already owned.");
        if (!board.IsEnabled) throw new ApiException(422, "BOARD_DISABLED", "The board is unavailable.");
        CheckConfirmedPrice(expectedCoinPrice, board.CoinPrice, "COSMETIC_PRICE_CHANGED");
        if (wallet.Balance < board.CoinPrice)
            throw new ApiException(422, "INSUFFICIENT_COINS", "The wallet does not have enough coins.");
        wallet.Balance -= board.CoinPrice;
        var now = clock.GetUtcNow();
        db.PlayerBoardCosmetics.Add(new() { PlayerId = playerId, BoardCosmeticId = boardId, AcquiredAt = now, IdempotencyKey = key });
        if (board.CoinPrice > 0)
            db.CoinTransactions.Add(new() { Id = Guid.NewGuid(), PlayerId = playerId, IdempotencyKey = key,
                Kind = "board_cosmetic_purchase", BoardCosmeticId = boardId, Amount = -board.CoinPrice,
                BalanceAfter = wallet.Balance, CreatedAt = now });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(boardId, true, wallet.Balance.ToString(), board.CoinPrice.ToString());
    }

    // PurchasePieceAsync: Mua bộ quân trong transaction có khóa ví/catalog, cấp sở hữu và ledger; giá lấy từ server thay vì client.
    public async Task<PurchasePieceCosmeticDto> PurchasePieceAsync(Guid playerId, Guid pieceId, string? expectedCoinPrice, string? idempotencyHeader, CancellationToken ct)
    {
        if (!Guid.TryParse(idempotencyHeader, out var keyId))
            throw new ApiException(400, "INVALID_IDEMPOTENCY_KEY", "Idempotency-Key must be a UUID.");
        var key = keyId.ToString("D");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wallet = await db.Wallets.FromSqlInterpolated($"SELECT * FROM hero_chess.player_wallet WHERE player_id={playerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PLAYER_NOT_FOUND", "The player wallet was not found.");
        var previous = await db.PlayerPieceCosmetics.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
        if (previous is not null)
        {
            if (previous.PieceCosmeticId != pieceId) throw KeyConflict();
            var ledger = await db.CoinTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
            await transaction.CommitAsync(ct);
            return new(pieceId, true, wallet.Balance.ToString(), Math.Abs(ledger?.Amount ?? 0).ToString());
        }
        if (await db.PlayerBoardCosmetics.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.PlayerHeroes.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.CoinTransactions.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct))
            throw KeyConflict();
        var piece = await db.PieceCosmetics.FromSqlInterpolated($"SELECT * FROM hero_chess.piece_cosmetic WHERE id={pieceId} FOR SHARE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PIECE_NOT_FOUND", "The piece set was not found.");
        if (piece.Code == PieceCosmeticService.DefaultCode ||
            await db.PlayerPieceCosmetics.AnyAsync(x => x.PlayerId == playerId && x.PieceCosmeticId == pieceId, ct))
            throw new ApiException(409, "PIECE_ALREADY_OWNED", "The piece set is already owned.");
        if (!piece.IsEnabled) throw new ApiException(422, "PIECE_DISABLED", "The piece set is unavailable.");
        CheckConfirmedPrice(expectedCoinPrice, piece.CoinPrice, "COSMETIC_PRICE_CHANGED");
        if (wallet.Balance < piece.CoinPrice)
            throw new ApiException(422, "INSUFFICIENT_COINS", "The wallet does not have enough coins.");
        wallet.Balance -= piece.CoinPrice;
        var now = clock.GetUtcNow();
        db.PlayerPieceCosmetics.Add(new() { PlayerId = playerId, PieceCosmeticId = pieceId, AcquiredAt = now, IdempotencyKey = key });
        if (piece.CoinPrice > 0)
            db.CoinTransactions.Add(new() { Id = Guid.NewGuid(), PlayerId = playerId, IdempotencyKey = key,
                Kind = "piece_cosmetic_purchase", PieceCosmeticId = pieceId, Amount = -piece.CoinPrice,
                BalanceAfter = wallet.Balance, CreatedAt = now });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(pieceId, true, wallet.Balance.ToString(), piece.CoinPrice.ToString());
    }

    // Gọi sau khi xử lý retry và khóa mặt hàng, trước khi kiểm số dư hoặc ghi ví.
    private static void CheckConfirmedPrice(string? expectedCoinPrice, long currentPrice, string conflictCode)
    {
        if (!long.TryParse(expectedCoinPrice, NumberStyles.None, CultureInfo.InvariantCulture, out var confirmedPrice))
            throw new ApiException(400, "INVALID_EXPECTED_COIN_PRICE", "Provide the confirmed price as a non-negative integer string.");
        if (confirmedPrice != currentPrice)
            throw new ApiException(409, conflictCode, "The price changed. Confirm the new price before buying.",
                new { price = currentPrice.ToString(CultureInfo.InvariantCulture) });
    }

    // KeyConflict: Trả lỗi khi Idempotency-Key đã dùng cho nội dung mua khác, tránh coi giao dịch khác là retry hợp lệ.
    private static ApiException KeyConflict() => new(409, "IDEMPOTENCY_KEY_CONFLICT", "This key was already used for another purchase.");
    // PurchaseHeroAsync: Validate UUID key, dedup, kiểm tra hero/ownership/số dư; ghi ví + ownership + ledger trong transaction; mua miễn phí không tạo ledger amount 0.
    public async Task<PurchaseHeroDto> PurchaseHeroAsync(Guid playerId, Guid heroId, string? expectedCoinPrice, string? idempotencyHeader, CancellationToken ct)
    {
        if (!Guid.TryParse(idempotencyHeader, out var keyId))
            throw new ApiException(400, "INVALID_IDEMPOTENCY_KEY", "Idempotency-Key must be a UUID.");
        var key = keyId.ToString("D");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wallet = await db.Wallets.FromSqlInterpolated($"SELECT * FROM hero_chess.player_wallet WHERE player_id={playerId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PLAYER_NOT_FOUND", "The player wallet was not found.");
        var previous = await db.PlayerHeroes.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
        if (previous is not null)
        {
            if (previous.HeroId != heroId) throw new ApiException(409, "IDEMPOTENCY_KEY_CONFLICT", "The idempotency key was already used for another hero.");
            var previousLedger = await db.CoinTransactions.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct);
            await transaction.CommitAsync(ct);
            return new(heroId, true, wallet.Balance.ToString(), Math.Abs(previousLedger?.Amount ?? 0).ToString());
        }
        if (await db.PlayerPieceCosmetics.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.PlayerBoardCosmetics.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct) ||
            await db.CoinTransactions.AnyAsync(x => x.PlayerId == playerId && x.IdempotencyKey == key, ct))
            throw KeyConflict();
        var hero = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE id={heroId} FOR SHARE").SingleOrDefaultAsync(ct)
            ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found.");
        if (!hero.IsEnabled || !await (await ReleaseBalance.AvailableAsync(db, ct)).AnyAsync(h => h.Id == heroId, ct)) throw new ApiException(422, "HERO_DISABLED", "The hero is not available for purchase.");
        if (!hero.IsInShop) throw new ApiException(422, "HERO_NOT_IN_SHOP", "The hero is not listed in the shop.");
        if (await db.PlayerHeroes.AsNoTracking().AnyAsync(x => x.PlayerId == playerId && x.HeroId == heroId, ct))
            throw new ApiException(409, "HERO_ALREADY_OWNED", "The hero is already owned.");
        CheckConfirmedPrice(expectedCoinPrice, hero.CoinPrice, "HERO_PRICE_CHANGED");
        if (wallet.Balance < hero.CoinPrice)
            throw new ApiException(422, "INSUFFICIENT_COINS", "The wallet does not have enough coins.", new { balance = wallet.Balance.ToString(), price = hero.CoinPrice.ToString() });
        wallet.Balance -= hero.CoinPrice;
        var now = clock.GetUtcNow();
        db.PlayerHeroes.Add(new PlayerHero { PlayerId = playerId, HeroId = heroId, AcquiredVia = "purchase", AcquiredAt = now, IdempotencyKey = key });
        if (hero.CoinPrice > 0)
            db.CoinTransactions.Add(new CoinTransaction { Id = Guid.NewGuid(), PlayerId = playerId, IdempotencyKey = key, Kind = "hero_purchase",
                Amount = -hero.CoinPrice, BalanceAfter = wallet.Balance, HeroId = heroId, CreatedAt = now });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(heroId, true, wallet.Balance.ToString(), hero.CoinPrice.ToString());
    }
}
