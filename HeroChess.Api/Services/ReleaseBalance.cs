using HeroChess.Api.Infrastructure;
using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>Catalog gameplay tại thời điểm phát hành. Giá mua vẫn đọc trực tiếp từ cửa hàng.</summary>
public sealed record ReleaseBalance(IReadOnlyList<Hero> Heroes, IReadOnlyList<TeamSkill> Skills,
    IReadOnlyList<HeroFaction> Factions, IReadOnlyList<Faction>? FactionDefinitions = null,
    Dictionary<Guid, short>? CatalogSpAtDraft = null, int SpFormulaVersion = 0)
{
    public static async Task<ReleaseBalance?> PublishedAsync(AppDbContext db, CancellationToken ct)
    {
        var snapshot = await db.GameReleases.AsNoTracking()
            .Where(r => r.Status == "published" && db.Rulesets.Any(s => s.Id == r.RulesetId && s.IsActive))
            .Select(r => r.BalanceSnapshot).SingleOrDefaultAsync(ct);
        return snapshot == null ? null : GameJson.Read<ReleaseBalance>(snapshot);
    }

    /// <summary>Chỉ cho cấp hoặc mua Hero đang bật và đã có trong phiên bản hiện hành.</summary>
    public static async Task<IQueryable<Hero>> AvailableAsync(AppDbContext db, CancellationToken ct)
    {
        return Available(db, await PublishedAsync(db, ct));
    }

    public static IQueryable<Hero> Available(AppDbContext db, ReleaseBalance? active)
    {
        var query = db.Heroes.AsNoTracking().Where(h => h.IsEnabled);
        if (active == null) return query;
        var ids = active.Heroes.Where(h => h.IsEnabled).Select(h => h.Id).ToArray();
        return query.Where(h => ids.Contains(h.Id));
    }

    /// <summary>Loại bản đang soạn khỏi lần nhập catalog và phát hành mới, giữ nguyên snapshot cũ.</summary>
    public ReleaseBalance ForPublication()
    {
        var heroes = Heroes.Where(h => h.IsEnabled && (h.IsTestFixture || AdminHeroModels.HasModel(h.Name, h.AssetKey))).ToArray();
        var ids = heroes.Select(h => h.Id).ToHashSet();
        return this with { Heroes = heroes, Factions = Factions.Where(f => ids.Contains(f.HeroId)).ToArray() };
    }

    /// <summary>Đọc dữ liệu đóng băng của đúng ruleset; chỉ phiên bản cũ chưa có release mới đọc catalog trực tiếp.</summary>
    public static async Task<ReleaseBalance> ReadAsync(AppDbContext db, Guid rulesetId, CancellationToken ct)
    {
        var release = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == rulesetId, ct);
        return release is null ? await CaptureAsync(db, ct) : GameJson.Read<ReleaseBalance>(release.BalanceSnapshot);
    }

    internal const string LamSonDescription = "Phân tích riêng nguy cơ và cơ hội ăn quân. Sau khi kích hoạt, đi một nước thường trong thời gian còn lại.";
    internal static string? LamSonError(TeamSkill skill)
    {
        if (!HeroChess.Rules.Skills.SkillTiming.Positive(skill.Parameters.RootElement, "supportTurns", out var turns) || turns > 15)
            return "supportTurns";
        if (skill.CooldownTurns is null || skill.CooldownTurns <= turns) return "cooldownTurns";
        return skill.MaxUses is null or < 1 or > 10 ? "maxUses" : null;
    }

    internal static void PrepareLamSon(TeamSkill skill)
    {
        if (skill.ImplementationKey != HeroChess.Rules.Skills.FactionSkillHandler.Forecast ||
            skill.Parameters.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        skill.MaxUses ??= 3;
        skill.CooldownTurns ??= 15;
        if (skill.Parameters.RootElement.TryGetProperty("supportTurns", out _)) return;
        var values = System.Text.Json.Nodes.JsonNode.Parse(skill.Parameters.RootElement.GetRawText())!.AsObject();
        values["supportTurns"] = 5;
        skill.Parameters = System.Text.Json.JsonDocument.Parse(values.ToJsonString());
        skill.Description = LamSonDescription;
    }

    /// <summary>Sao chép catalog để tạo bản nháp đầu tiên hoặc đưa nội dung mới vào bản nháp.</summary>
    public static async Task<ReleaseBalance> CaptureAsync(AppDbContext db, CancellationToken ct)
    {
        var skills = await db.TeamSkills.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(ct);
        foreach (var skill in skills) PrepareLamSon(skill);
        return new(
        await db.Heroes.AsNoTracking().Include(x => x.Trait).OrderBy(x => x.Id).ToArrayAsync(ct),
        skills,
        await db.HeroFactions.AsNoTracking().OrderBy(x => x.HeroId).ThenBy(x => x.FactionId).ToArrayAsync(ct),
        await db.Factions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(ct));
    }
}
