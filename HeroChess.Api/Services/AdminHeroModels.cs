using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HeroChess.Api.Services;

// Approved model names exported from the Unity Resources/HeroChessModels asset.
// Refresh the embedded list when shipping a Unity build with added/removed models.
public static class AdminHeroModels
{
    public static IReadOnlyList<string> Keys { get; } = Load();
    private static string[] Load()
    {
        using var stream = typeof(AdminHeroModels).Assembly.GetManifestResourceStream("HeroChess.Api.Data.hero-models.json")!;
        return JsonSerializer.Deserialize<string[]>(stream)!;
    }

    public static bool HasModel(string? name, string? assetKey) => Matches(assetKey) || Matches(name);

    private static bool Matches(string? raw)
    {
        var key = Key(raw);
        if (key.Length == 0 || key == "tot") return false;
        return Keys.Any(model => Key(model) == key || Math.Min(Key(model).Length, key.Length) >= 8 &&
            (key.Contains(Key(model), StringComparison.Ordinal) || Key(model).Contains(key, StringComparison.Ordinal)));
    }

    private static string Key(string? raw)
    {
        var normalized = (raw ?? "").Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var key = new string(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)).ToArray()).ToLowerInvariant();
        key = key.Replace("yetkieu", "yetkeu", StringComparison.Ordinal);
        return key switch { "lyvanbu" => "lyvanbuu", "tranquankhai" => "tranquangkhai", _ => key };
    }
}
