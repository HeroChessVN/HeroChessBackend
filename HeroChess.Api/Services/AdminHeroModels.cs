using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HeroChess.Api.Services;

// Approved model names exported from the Unity Resources/HeroChessModels asset.
// Refresh the embedded list when shipping a Unity build with added/removed models.
public static class AdminHeroModels
{
    public static IReadOnlyList<string> Keys { get; } = Load();
    // Load: Đọc danh sách model Unity đã export từ resource nhúng của API khi khởi tạo catalog model.
    private static string[] Load()
    {
        using var stream = typeof(AdminHeroModels).Assembly.GetManifestResourceStream("HeroChess.Api.Data.hero-models.json")!;
        return JsonSerializer.Deserialize<string[]>(stream)!;
    }

    // HasModel: Kiểm tra tên hoặc asset key Hero có khớp model Unity được duyệt trước khi cho bật Hero.
    public static bool HasModel(string? name, string? assetKey) => Matches(assetKey) || Matches(name);

    // Matches: So khóa tên đã chuẩn hóa với danh sách model, có ngưỡng khớp một phần để hạn chế nhầm tên quá ngắn.
    private static bool Matches(string? raw)
    {
        var key = Key(raw);
        if (key.Length == 0 || key == "tot") return false;
        return Keys.Any(model => Key(model) == key || Math.Min(Key(model).Length, key.Length) >= 8 &&
            (key.Contains(Key(model), StringComparison.Ordinal) || Key(model).Contains(key, StringComparison.Ordinal)));
    }

    // Key: Bỏ dấu, ký tự phân cách và chuẩn hóa một số cách viết tên để so model với catalog Hero.
    private static string Key(string? raw)
    {
        var normalized = (raw ?? "").Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var key = new string(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)).ToArray()).ToLowerInvariant();
        key = key.Replace("yetkieu", "yetkeu", StringComparison.Ordinal);
        return key switch { "lyvanbu" => "lyvanbuu", "tranquankhai" => "tranquangkhai", _ => key };
    }
}
