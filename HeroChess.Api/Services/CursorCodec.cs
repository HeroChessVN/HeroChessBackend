using System.Text;
using HeroChess.Api.Infrastructure;

namespace HeroChess.Api.Services;

/// <summary>
/// Mã hóa/giải mã cursor JSON bằng Base64 và kiểm kiểu dữ liệu; dùng cho phân trang, không phải chữ ký bảo mật của
/// cursor.
/// </summary>
internal static class CursorCodec
{
    // Parse: Giải mã cursor thời gian/UUID và kiểm range trước khi phân trang lịch sử hoặc danh sách; sai định dạng trả INVALID_CURSOR.
    public static (DateTimeOffset At, Guid Id) Parse(string cursor)
    {
        string[] parts;
        try { parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|'); }
        catch (FormatException) { throw new ApiException(400, "INVALID_CURSOR", "The cursor is invalid."); }
        if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || ticks < DateTimeOffset.MinValue.Ticks || ticks > DateTimeOffset.MaxValue.Ticks ||
            !Guid.TryParse(parts[1], out var id)) throw new ApiException(400, "INVALID_CURSOR", "The cursor is invalid.");
        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }

    // Format: Mã hóa cặp thời gian UTC và UUID thành cursor ổn định cho lần đọc trang kế tiếp.
    public static string Format(DateTimeOffset at, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{at.UtcTicks}|{id}")));

    // ParseRating: Cursor xếp hạng gồm elo và playerId; elo giảm dần, playerId tăng dần làm tie-break.
    public static (int Elo, Guid Id) ParseRating(string cursor)
    {
        string[] parts;
        try { parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|'); }
        catch (FormatException) { throw new ApiException(400, "INVALID_CURSOR", "The cursor is invalid."); }
        if (parts.Length != 2 || !int.TryParse(parts[0], out var elo) || !Guid.TryParse(parts[1], out var id))
            throw new ApiException(400, "INVALID_CURSOR", "The cursor is invalid.");
        return (elo, id);
    }

    // FormatRating: Mã hóa Elo cùng player ID cho keyset pagination xếp hạng, phối hợp ParseRating và tie-break.
    public static string FormatRating(int elo, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{elo}|{id}")));

    // ParseText/FormatText: Cursor cho bảng không có created_at (ví dụ hero); mã base64 của chuỗi khoá.
    public static string ParseText(string cursor)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(cursor)); }
        catch (FormatException) { throw new ApiException(400, "INVALID_CURSOR", "The cursor is invalid."); }
    }

    // FormatText: Mã hóa khóa chuỗi dùng cho danh mục không có created_at; cursor không phải dữ liệu được mã hóa bảo mật.
    public static string FormatText(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
