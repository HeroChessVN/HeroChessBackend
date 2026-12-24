using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>Kiểm tra bằng đúng Hero miễn phí đang bật và SP của phiên bản trận đấu.</summary>
internal static class StarterArmy
{
    internal static readonly string[] Additions = ["tran-binh-trong-elephant", "le-lai-advisor", "ly-van-buu-horse"];
    private static readonly string[] Standard = [
        "tran-khanh-du-rook", "tran-quoc-toan-horse", "le-khoi-elephant", "mac-dinh-chi-advisor",
        "tran-thanh-tong-general", "nguyen-trai-1-advisor", "le-van-hung-elephant", "le-sat-horse",
        "tran-quang-dieu-rook", "nguyen-xi-cannon", "nguyen-van-tuyet-cannon",
        ..Enumerable.Repeat("linh-nha-tran-soldier", 5)];

    internal static bool Enabled(Ruleset rules) =>
        rules.Config.RootElement.TryGetProperty("armyRulesVersion", out var version) && version.GetInt32() >= 2;

    internal static async Task<SaveLineupRequest?> CurrentAsync(AppDbContext db, CancellationToken ct, bool grant = false)
    {
        var rules = await db.Rulesets.AsNoTracking().SingleOrDefaultAsync(x => x.IsActive, ct);
        if (rules == null || !Enabled(rules)) return null;
        var release = await db.GameReleases.AsNoTracking().SingleAsync(x => x.RulesetId == rules.Id && x.Status == "published", ct);
        var balance = GameJson.Read<ReleaseBalance>(release.BalanceSnapshot);
        var config = GameJson.Read<GameplayConfiguration>(release.RuntimeConfig);
        if (grant)
        {
            return await CheckAndGrantAsync(db, balance, config, rules.Id, ct);
        }
        return Build(await LiveAsync(db, balance, ct), config, rules.Id);
    }

    private static async Task<ReleaseBalance> LiveAsync(AppDbContext db, ReleaseBalance balance, CancellationToken ct)
    {
        var ids = await db.Heroes.Where(h => h.IsEnabled && h.IsStarter && !h.IsTestFixture).Select(h => h.Id).ToHashSetAsync(ct);
        foreach (var hero in balance.Heroes) hero.IsStarter = ids.Contains(hero.Id);
        return balance with { Heroes = balance.Heroes.Where(h => h.IsStarter && h.IsEnabled).ToArray() };
    }

    internal static async Task<SaveLineupRequest> CheckAndGrantAsync(AppDbContext db, ReleaseBalance balance, GameplayConfiguration config, Guid rulesId, CancellationToken ct)
    {
        var live = await LiveAsync(db, balance, ct);
        var team = Build(live, config, rulesId);
        var ids = live.Heroes.Select(h => h.Id).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hero_chess.player_hero(player_id, hero_id, acquired_via)
            SELECT p.id, h.id, 'starter' FROM hero_chess.user_account p CROSS JOIN hero_chess.hero h
            WHERE p.role = 'player' AND h.id = ANY({ids})
              AND NOT EXISTS (SELECT 1 FROM hero_chess.player_hero ph WHERE ph.player_id = p.id AND ph.hero_id = h.id)
            ON CONFLICT (player_id, hero_id) DO NOTHING
            """, ct);
        return team;
    }

    private static SaveLineupRequest Build(ReleaseBalance live, GameplayConfiguration config, Guid rulesId)
    {
        string[] preferred = [SkillKeys.Khien, SkillKeys.Thanh, SkillKeys.Rao];
        var skills = live.Skills.Where(s => s.IsEnabled && !s.IsTestFixture && s.FactionId == null)
            .OrderByDescending(s => preferred.Contains(s.ImplementationKey)).ThenBy(s => s.Id)
            .DistinctBy(s => s.ImplementationKey).Take(3).Select((s,i) => new LineupSkillInput(i+1, s.Id)).ToArray();
        var byCode = live.Heroes.ToDictionary(h => h.Code);
        if (skills.Length == 3)
        {
            if (Standard.All(byCode.ContainsKey) && TryBuild(Standard.Select(code => byCode[code]), true) is {} standard)
                return standard;
            if (GameReleaseService.FindArmy(live, config) is {} alternative && TryBuild(alternative, false) is {} fallback)
                return fallback;
        }
        throw new ApiException(422, "INVALID_STARTER_ARMY", "Starter heroes and shared skills must form a valid army.");

        SaveLineupRequest? TryBuild(IEnumerable<Hero> heroes, bool traditional)
        {
            int[] columns = [4, 0, 2, 6, 8, 1, 3, 5, 7];
            int soldiers = 0, advisors = 0, support = 0;
            var entries = new List<ArmyEntry>();
            foreach (var h in heroes.OrderByDescending(h => !traditional && h.ClassCode == "ROOK"))
            {
                var i = entries.Count;
                var point = h.ClassCode switch
                {
                    "SOLDIER" => new BoardPoint(columns[soldiers++], 3),
                    "GENERAL" => new BoardPoint(4, 0),
                    "ADVISOR" => new BoardPoint(advisors++ == 0 ? 3 : 5, 0),
                    _ when traditional => i < 9 ? new BoardPoint(i, 0) : new BoardPoint(i == 9 ? 1 : 7, 2),
                    _ => FreePoint(support++)
                };
                entries.Add(new(i+1, h.Id, h.CharacterId, Enum.Parse<PieceClass>(h.ClassCode, true), h.SetupPoints, point));
            }
            if (ArmyDeployment.Validate(entries, config.SetupBudget, config.HeroSpMaximum, false, 3,
                config.MinArmyPieces, config.MaxArmyPieces, config.MinMajorAndSupportPieces,
                new(config.MaxRooks, config.MaxCannons, config.MaxHorses, config.MaxElephants, config.MinSoldiers, config.MaxSoldiers)).Count != 0)
                return null;
            return new("Đội hình khởi đầu", rulesId, entries.Select(e =>
                new LineupEntryInput(e.EntryNo, e.HeroId, null, e.Position!.Value.X, e.Position.Value.Y)).ToArray(), skills);
        }
    }

    // Xếp Xe trước để dành hàng 3 cho các hệ được phép. Chừa Tướng, hai Sĩ và giữa cung.
    private static BoardPoint FreePoint(int i) => i switch
    {
        < 6 => new(i < 3 ? i : i + 3, 0),
        < 14 => new(i < 10 ? i - 6 : i - 5, 1),
        _ => new(i - 14, 2)
    };
}
