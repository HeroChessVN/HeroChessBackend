using HeroChess.Api.Infrastructure;
using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>Catalog gameplay tại thời điểm phát hành. Giá mua vẫn đọc trực tiếp từ cửa hàng.</summary>
public sealed record ReleaseBalance(IReadOnlyList<Hero> Heroes, IReadOnlyList<TeamSkill> Skills,
    IReadOnlyList<HeroFaction> Factions, IReadOnlyList<Faction>? FactionDefinitions = null)
{
    /// <summary>Đọc dữ liệu đóng băng của đúng ruleset; chỉ phiên bản cũ chưa có release mới đọc catalog trực tiếp.</summary>
    public static async Task<ReleaseBalance> ReadAsync(AppDbContext db, Guid rulesetId, CancellationToken ct)
    {
        var release = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == rulesetId, ct);
        return release is null ? await CaptureAsync(db, ct) : GameJson.Read<ReleaseBalance>(release.BalanceSnapshot);
    }

    /// <summary>Sao chép catalog để tạo bản nháp đầu tiên hoặc đưa nội dung mới vào bản nháp.</summary>
    public static async Task<ReleaseBalance> CaptureAsync(AppDbContext db, CancellationToken ct) => new(
        await db.Heroes.AsNoTracking().Include(x => x.Trait).OrderBy(x => x.Id).ToArrayAsync(ct),
        await db.TeamSkills.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(ct),
        await db.HeroFactions.AsNoTracking().OrderBy(x => x.HeroId).ThenBy(x => x.FactionId).ToArrayAsync(ct),
        await db.Factions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(ct));
}
