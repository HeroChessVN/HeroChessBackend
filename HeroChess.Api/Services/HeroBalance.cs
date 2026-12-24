using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

/// <summary>Cơ chế do engine hỗ trợ. Admin chỉ điều chỉnh các trường mà handler đọc.</summary>
public static class HeroBalance
{
    public static readonly IReadOnlyDictionary<string, int> Base = new Dictionary<string, int>
    {
        ["GENERAL"] = 0, ["ADVISOR"] = 1, ["ELEPHANT"] = 2, ["ROOK"] = 8,
        ["CANNON"] = 6, ["HORSE"] = 3, ["SOLDIER"] = 1
    };

    private static TraitField Range(int value, int min, int max) => new("maxSteps", "Tầm tối đa (ô)", min, max, value);
    private static TraitField Cooldown(int value) => new("cooldownTurns", "Hồi chiêu (lượt)", 1, short.MaxValue, value);
    private static TraitField Duration(int value, int min) => new("durationTurns", "Hiệu lực (lượt)", min, short.MaxValue, value);

    public static readonly TraitTemplate[] Templates =
    [
        new("general.king_move","GENERAL","Đi tám hướng trong cung","special_move",1,0,[]),
        new("general.orthogonal_range_1_no_palace","GENERAL","Đi thẳng một ô ngoài cung, không qua sông","special_move",1,0,[]),
        new(SkillKeys.QuangTrungSpecialMove,"GENERAL","Đi thẳng trong sân nhà","active",3,0,[Range(3, 2, 4), Cooldown(7)]),
        new(SkillKeys.AdvisorPalaceStep,"ADVISOR","Đi tám hướng trong cung","special_move",1,0,[]),
        new(SkillKeys.LeLaiSwapGeneral,"ADVISOR","Đổi chỗ với Tướng tại góc hoặc tâm cung","active",3,1,[Cooldown(7)]),
        new(SkillKeys.TranThuDoGeneralShield,"ADVISOR","Tạo Khiên cho Tướng","active",2,1,[Cooldown(5), Duration(2, 2)]),
        new("elephant.diagonal_range","ELEPHANT","Đi chéo nhiều cự ly trong sân nhà","special_move",1,0,[Range(2, 2, 4)]),
        new("elephant.alternating_distance","ELEPHANT","Đi chéo, không lặp cự ly trước","special_move",3,1,[Range(4, 2, 4)]),
        new("elephant.river_crossing","ELEPHANT","Đi chéo qua sông","special_move",2,0,[Range(2, 1, 2)]),
        new(SkillKeys.ThDTuongCoc,"ELEPHANT","Đặt cọc chặn đường","active",3,1,[Cooldown(5), Duration(3, 1)]),
        new("rook.hoanh_soc","ROOK","Hoành Sóc","special_move",2,1,[]),
        new(SkillKeys.LyThuongKietXe,"ROOK","Vượt hoặc phá Thành, Rào","special_move",2,1,[]),
        new(SkillKeys.LyThuongKietPhao,"CANNON","Dùng vật cản làm ngòi hoặc phá Thành","special_move",2,1,[])
    ];

    /// <summary>SP cho Hero mới hoặc khi đổi Trait. Giá nhập tay vẫn chịu giới hạn của luật hiện hành.</summary>
    public static short Price(string classCode, HeroTrait? trait, int maximum, int? manual = null)
    {
        var points = manual ?? Estimate(classCode, trait?.ImplementationKey, trait?.Parameters.RootElement, maximum)?.Suggested
            ?? throw new ApiException(422, "HERO_SP_UNAVAILABLE", "This class or trait has no automatic SP formula.");
        return AdminValidation.RequireSetupPoints(classCode, points, maximum);
    }

    /// <summary>Tính từng thành phần của công thức v1 để hiển thị và kiểm tra mức SP.</summary>
    public static HeroSpEstimate? Estimate(string classCode, string? key, JsonElement? parameters, int maximum)
    {
        if (!Base.TryGetValue(classCode, out var basic)) return null;
        var template = Templates.SingleOrDefault(t => t.Key == key && t.ClassCode == classCode);
        if (key != null && template == null) return null;
        int range = 0, duration = 0, cooldown = 0;
        foreach (var field in template?.Fields ?? [])
        {
            var n = SkillTiming.Positive(parameters, field.Key, out var value) ? value : field.DefaultValue;
            if (field.Key == "maxSteps") range = n - field.DefaultValue;
            if (field.Key == "durationTurns") duration = Math.Clamp(n - field.DefaultValue, -1, 2);
            if (field.Key == "cooldownTurns") cooldown = n <= 2 ? 1 : n <= 5 ? 0 : n <= 8 ? -1 : -2;
        }
        var effect = template?.Effect ?? 0;
        var condition = template?.Condition ?? 0;
        var raw = basic + Math.Max(0, effect + range + duration + cooldown - condition);
        return new(basic, effect, range, duration, cooldown, condition, raw, Math.Min(maximum, raw));
    }
}
