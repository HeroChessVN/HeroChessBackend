using HeroChess.Contracts;

namespace HeroChess.Api.Services;

/// <summary>Kiểm chính sách và giá trị cấu hình trước khi tạo bản phát hành; không sửa dữ liệu.</summary>
public static class GameplayConfigurationValidation
{
    /// <summary>Trả mã trường và lý do lỗi để form Admin hiển thị đúng vị trí.</summary>
    public static IReadOnlyDictionary<string, string> Validate(GameplayConfiguration? value,
        IReadOnlyDictionary<string, IntegerParameterPolicy>? policies)
    {
        if (value is null || policies is null)
            return new Dictionary<string, string> { [value is null ? "configuration" : "parameterPolicy"] = "REQUIRED" };
        var values = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["minArmyPieces"] = value.MinArmyPieces, ["maxArmyPieces"] = value.MaxArmyPieces,
            ["minMajorAndSupportPieces"] = value.MinMajorAndSupportPieces,
            ["maxRooks"] = value.MaxRooks, ["maxCannons"] = value.MaxCannons,
            ["maxHorses"] = value.MaxHorses, ["maxElephants"] = value.MaxElephants,
            ["minSoldiers"] = value.MinSoldiers, ["maxSoldiers"] = value.MaxSoldiers,
            ["setupBudget"] = value.SetupBudget, ["heroSpMaximum"] = value.HeroSpMaximum,
            ["turnSeconds"] = value.TurnSeconds, ["actionLimit"] = value.ActionLimit,
            ["queueSeconds"] = value.QueueSeconds, ["selectionSeconds"] = value.SelectionSeconds,
            ["eloWindow"] = value.EloWindow, ["eloKFactor"] = value.EloKFactor,
            ["winnerCoinReward"] = value.WinnerCoinReward, ["drawCoinReward"] = value.DrawCoinReward
        };
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var metadata = GameplayParameterDefaults.Metadata();
        foreach (var key in policies.Keys.Except(values.Keys)) errors[key] = "UNKNOWN_PARAMETER";
        foreach (var pair in values)
        {
            if (!policies.TryGetValue(pair.Key, out var policy) || policy is null) { errors[pair.Key] = "POLICY_REQUIRED"; continue; }
            // Trần kỹ thuật bảo vệ timer/tải và lưu trữ. Miền nghiệp vụ do Admin đặt trong các trần này.
            var technical = metadata.TechnicalLimits[pair.Key];
            var minimum = technical.Minimum; var maximum = technical.Maximum;
            if (policy.Minimum < minimum || policy.Maximum > maximum || policy.Minimum > policy.Maximum || policy.Step < 1)
            { errors[pair.Key] = "INVALID_POLICY"; continue; }
            if (pair.Value < policy.Minimum || pair.Value > policy.Maximum || ((long)pair.Value - policy.Minimum) % policy.Step != 0)
                errors[pair.Key] = "VALUE_OUTSIDE_POLICY";
        }
        if (value.MinSoldiers > value.MaxSoldiers) errors["minSoldiers"] = "INVALID_PIECE_RANGE";
        if (value.MinArmyPieces > 3L + value.MaxSoldiers + value.MaxRooks + value.MaxCannons + value.MaxHorses + value.MaxElephants)
            errors["minArmyPieces"] = "INSUFFICIENT_CAPACITY";
        if (value.DrawCoinReward > value.WinnerCoinReward) errors["drawCoinReward"] = "DRAW_EXCEEDS_WINNER_REWARD";
        if (!metadata.EloKFactors.Contains(value.EloKFactor)) errors["eloKFactor"] = "UNSUPPORTED_K_FACTOR";
        return errors;
    }
}
