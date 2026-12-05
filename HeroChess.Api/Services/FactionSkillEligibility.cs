using System.Text.Json;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

/// <summary>
/// Kiểm điều kiện sử dụng skill phe theo snapshot Hero/phe và cấu hình eligibility; dùng chung khi lưu/chọn đội hình.
/// </summary>
public static class FactionSkillEligibility
{
    // CanUseTranSkill: So số Hero nhà Trần ngoài Tốt với ngưỡng yêu cầu đã đọc từ catalog khi kiểm đội hình.
    public static bool CanUseTranSkill(int nonSoldierHeroes, int requiredHeroes) => nonSoldierHeroes >= requiredHeroes;
    // CanUseHauLeSkill: So số Hero Hậu Lê ngoài Tốt với ngưỡng để được trang bị Lam Sơn Quân Lược.
    public static bool CanUseHauLeSkill(int nonSoldierHeroes, int requiredHeroes) => nonSoldierHeroes >= requiredHeroes;
    // CanUseTaySonSkill: So số Hero Tây Sơn ngoài Tốt với ngưỡng để được trang bị Hịch Xuất Quân.
    public static bool CanUseTaySonSkill(int nonSoldierHeroes, int requiredHeroes) => nonSoldierHeroes >= requiredHeroes;

    // CanUse: Đọc minNonSoldierFactionHeroes hợp lệ rồi chọn phép kiểm theo skill key; metadata lỗi không được mở kỹ năng.
    public static bool CanUse(string implementationKey, int nonSoldierHeroes, JsonElement eligibility)
    {
        // Use the same DB requirement sent in the catalogue; invalid metadata must not unlock a skill.
        if (eligibility.ValueKind != JsonValueKind.Object ||
            !eligibility.TryGetProperty("minNonSoldierFactionHeroes", out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var requiredHeroes) ||
            requiredHeroes is < 1 or > 11) return false;
        return implementationKey switch
        {
            FactionSkillHandler.Trap => CanUseTranSkill(nonSoldierHeroes, requiredHeroes),
            FactionSkillHandler.Forecast => CanUseHauLeSkill(nonSoldierHeroes, requiredHeroes),
            FactionSkillHandler.Rally => CanUseTaySonSkill(nonSoldierHeroes, requiredHeroes),
            _ => false
        };
    }
}
