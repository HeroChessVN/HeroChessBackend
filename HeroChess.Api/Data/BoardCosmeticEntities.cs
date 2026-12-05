namespace HeroChess.Api.Data;

/// <summary>
/// Định nghĩa bàn cờ trong catalog gồm mã, giá, asset/preview và trạng thái; không biểu diễn quyền sở hữu của riêng
/// player.
/// </summary>
public sealed class BoardCosmetic
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public long CoinPrice { get; set; }
    public string AssetKey { get; set; } = "";
    public string PreviewKey { get; set; } = "";
    public bool IsEnabled { get; set; }
}

/// <summary>
/// Quyền sở hữu bàn cờ của player, kèm thời điểm nhận và idempotency key để truy vết/retry lần mua.
/// </summary>
public sealed class PlayerBoardCosmetic
{
    public Guid PlayerId { get; set; }
    public Guid BoardCosmeticId { get; set; }
    public DateTimeOffset AcquiredAt { get; set; }
    public string IdempotencyKey { get; set; } = "";
}

/// <summary>
/// Bàn cờ player đang trang bị ở cấp tài khoản; lưu riêng với lineup và danh sách bàn cờ đã sở hữu.
/// </summary>
public sealed class PlayerBoardLoadout
{
    public Guid PlayerId { get; set; }
    public Guid BoardCosmeticId { get; set; }
}
