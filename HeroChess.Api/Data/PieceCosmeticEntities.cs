namespace HeroChess.Api.Data;

/// <summary>
/// Định nghĩa bộ quân/đế quân trong catalog, giá và asset hiển thị; không thay danh tính hoặc chỉ số Hero.
/// </summary>
public sealed class PieceCosmetic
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
/// Quyền sở hữu bộ quân của player và thông tin lần nhận/mua; idempotency key bảo vệ request mua gửi lại.
/// </summary>
public sealed class PlayerPieceCosmetic
{
    public Guid PlayerId { get; set; }
    public Guid PieceCosmeticId { get; set; }
    public DateTimeOffset AcquiredAt { get; set; }
    public string IdempotencyKey { get; set; } = "";
}

/// <summary>
/// Bộ quân player đang trang bị theo tài khoản; độc lập với từng đội hình đã lưu.
/// </summary>
public sealed class PlayerPieceLoadout
{
    public Guid PlayerId { get; set; }
    public Guid PieceCosmeticId { get; set; }
}
