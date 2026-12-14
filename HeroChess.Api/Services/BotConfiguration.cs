using System.Text.Json;
using System.Text.Json.Serialization;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;

namespace HeroChess.Api.Services;

// Immutable profiles: changing strength/budgets requires a new version, never relabel an old match.
public sealed record BotConfiguration(int SchemaVersion, string? Difficulty, string StrategyVersion,
    string SearchProfileVersion, string RulesEngineVersion)
{
    public const string RecaptureStrategy = "tactical-v2";
    public const string ExchangeStrategy = "tactical-v3";
    public const string PositionalStrategy = "tactical-v4";
    public const string GuidedStrategy = "guided-v1";
    public const string GuardedStrategy = "guarded-v1";
    public const string DeepStrategy = "tactical-v5";
    [JsonIgnore] public bool IsUpgrade => SearchProfileVersion is "bounded-v2" or "bounded-v3" or "bounded-v4";
    [JsonIgnore] public bool NeedsHistory => StrategyVersion == PositionalStrategy || IsUpgrade;
    public static readonly BotConfiguration Legacy = new(0, null, "capture_sp_v1", "legacy", "rules-v1");
    [JsonIgnore] public (int Depth, int Width, int Nodes, int Milliseconds) Limits => (IsUpgrade, Difficulty) switch
    {
        (true, "easy") => (1, 8, 32, 50), (true, "medium") => (1, 12, 64, 100),
        (true, "hard") => (3, 12, 256, SearchProfileVersion == "bounded-v2" ? 200 : 400),
        (false, "easy") => (0, 16, 32, 50), (false, "medium") => (1, 12, 64, 100), (false, "hard") => (2, 8, 256, 200),
        _ => throw new InvalidDataException("Unsupported bot profile.")
    };

    // Đóng băng chiến lược và ngân sách khi tạo ticket. Trận cũ vẫn đọc profile đã lưu.
    public static BotConfiguration Upgraded(string difficulty)
    {
        var old = ForRequest("bot", difficulty);
        return old with { StrategyVersion = old.Difficulty switch
        { "easy" => GuidedStrategy, "medium" => GuardedStrategy, _ => DeepStrategy },
            SearchProfileVersion = old.Difficulty == "hard" ? "bounded-v4" : "bounded-v2" };
    }

    // ForRequest: Chuẩn hóa độ khó của request bot và gắn chiến lược/profile bất biến; client cũ không gửi độ khó dùng legacy.
    public static BotConfiguration ForRequest(string mode, string? difficulty)
    {
        if (difficulty is null) return Legacy; // old clients keep their existing bot
        var normalized = difficulty.Trim().ToLowerInvariant();
        if (mode != "bot" || normalized is not ("easy" or "medium" or "hard"))
            throw new ApiException(400, "INVALID_BOT_DIFFICULTY", "Difficulty must be easy, medium or hard, for bot mode only.");
        return new(1, normalized, normalized == "hard" ? PositionalStrategy : "tactical-v1", "bounded-v1", "rules-v1");
    }

    // Read: Đọc profile đã lưu của trận và từ chối phiên bản không hỗ trợ, tránh âm thầm đổi thuật toán giữa trận.
    public static BotConfiguration Read(JsonDocument? document)
    {
        try
        {
            if (document is null) throw new InvalidDataException("Missing bot configuration.");
            var json = document.RootElement;
            if (json.TryGetProperty("strategy", out var old) && old.ValueKind == JsonValueKind.String && old.GetString() == Legacy.StrategyVersion &&
                !json.TryGetProperty("schemaVersion", out _)) return Legacy;
            var config = json.Deserialize<BotConfiguration>(GameJson.Options);
            if (config == Legacy) return Legacy;
            if (config?.Difficulty is null)
                throw new InvalidDataException("Unsupported bot configuration version.");
            var current = ForRequest("bot", config.Difficulty);
            var previousHard = current.Difficulty == "hard" && (config == (current with { StrategyVersion = RecaptureStrategy }) || config == (current with { StrategyVersion = ExchangeStrategy }));
            var previousUpgradeHard = config.Difficulty == "hard" &&
                config.SearchProfileVersion is "bounded-v2" or "bounded-v3" &&
                config == (Upgraded("hard") with { SearchProfileVersion = config.SearchProfileVersion });
            if (config != current && config != (current with { StrategyVersion = "tactical-v1" }) && !previousHard &&
                config != Upgraded(config.Difficulty) && !previousUpgradeHard)
                throw new InvalidDataException("Unsupported bot configuration version.");
            return config;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ApiException)
        { throw new InvalidDataException("Invalid bot configuration.", error); }
    }

    // Client: Rút gọn cấu hình bot cho ticket, state và history; dữ liệu lỗi không làm mất khả năng xem lịch sử.
    public static BotInfoDto? Client(JsonDocument? document)
    {
        if (document is null) return null;
        try
        {
            var config = Read(document);
            return config.Difficulty is null ? null : new(config.Difficulty, config.StrategyVersion, config.SearchProfileVersion);
        }
        catch (InvalidDataException) { return null; } // history stays readable; worker handles corruption
    }
}
