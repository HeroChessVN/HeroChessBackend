using System.Text.Json;

namespace HeroChess.Rules.Skills;

/// <summary>
/// Đọc và kiểm phiên bản/tham số timer, xác định lúc tick theo lượt chung; giữ tương thích snapshot cũ và tránh tràn
/// chỉ số lượt.
/// </summary>
public static class SkillTiming
{
    // Version: Đọc phiên bản timer từ ruleset; dữ liệu cũ mặc định v1, giá trị không hỗ trợ trả 0 để validation từ chối.
    public static int Version(JsonElement config) => config.ValueKind == JsonValueKind.Object &&
        config.TryGetProperty("skillTimingVersion", out var value)
        ? value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var version) && version is 1 or 2 ? version : 0
        : 1;

    // Tick: Quyết định timer có được giảm ở lượt chung hiện tại; v2 giữ nguyên timer ngay sau lượt vừa tạo nó.
    public static bool Tick(GameState state, int? startedAt) =>
        state.SkillTimingVersion < 2 || startedAt != state.TurnIndex - 1;

    // Positive: Đọc tham số nguyên dương từ JSON, không tự lấy giá trị mặc định khi cấu hình v2 bị sai.
    public static bool Positive(JsonElement? parameters, string name, out int value)
    {
        value = 0;
        return parameters is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var field) &&
            field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out value) && value > 0;
    }

    // FitsTurn: Kiểm duration/CD dương và không tràn chỉ số lượt khi cộng thời hạn trong handler.
    public static bool FitsTurn(int turn, int duration) => duration > 0 && turn >= 0 && duration < int.MaxValue - turn;

    // ValidCommand: Xác thực các timer bắt buộc theo command/faction key trước khi khóa đội hình hoặc dispatch.
    public static bool ValidCommand(string key, int cooldown, JsonElement? parameters) => FitsTurn(0, cooldown) &&
        (key is not (SkillKeys.Thanh or SkillKeys.Rao or SkillKeys.Khien or FactionSkillHandler.Trap or FactionSkillHandler.Rally) ||
         Positive(parameters, "durationTurns", out var duration) && FitsTurn(0, duration)) &&
        (key != FactionSkillHandler.Forecast || parameters is not { ValueKind: JsonValueKind.Object } obj ||
         !obj.TryGetProperty("supportTurns", out _) ||
         Positive(parameters, "supportTurns", out var turns) && turns <= 15 && cooldown > turns) &&
        (key != FactionSkillHandler.Trap || Positive(parameters, "rootDurationTurns", out var root) && FitsTurn(0, root));

    // ValidHero: Xác thực timer của active Hero theo key để catalog và runtime thống nhất điều kiện cấu hình.
    public static bool ValidHero(string key, JsonElement? parameters)
    {
        if (key is SkillKeys.QuangTrungSpecialMove or SkillKeys.ThDTuongCoc)
            return Positive(parameters, "cooldownTurns", out var cooldown) && FitsTurn(0, cooldown) &&
                (key != SkillKeys.ThDTuongCoc || Positive(parameters, "durationTurns", out var duration) && FitsTurn(0, duration));
        return !AdvisorHeroSkills.IsActive(key) || AdvisorHeroSkills.TryReadParameters(key, parameters, out var cd, out var lifetime) &&
            FitsTurn(0, cd) && (lifetime == 0 || FitsTurn(0, lifetime));
    }

    // Duration: Lấy thời hạn tương thích cho v1 hoặc tham số frozen hợp lệ cho v2; cấu hình v2 sai trả 0 để caller từ chối.
    public static int Duration(CommandSkillContext ctx, int legacyDuration) => ctx.State.SkillTimingVersion < 2
        ? legacyDuration : Positive(ctx.Parameters, "durationTurns", out var duration) ? duration : 0;
}
