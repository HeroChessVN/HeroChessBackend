// Vai trò file: Số liệu cân bằng và bot cho admin. Chỉ tính từ dữ liệu trận đã kết thúc và luôn kèm cỡ mẫu.
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Tổng hợp số liệu tài khoản/trận, tỷ lệ chọn/thắng nội dung và thống kê bot từ dữ liệu đã lưu theo khoảng thời gian.
/// </summary>
public sealed partial class AdminAnalyticsService(AppDbContext db, TimeProvider clock)
{
    private IQueryable<MatchAction> PlayedActions => db.MatchActions.AsNoTracking()
        .Where(a => a.ActorSide != null && (a.Kind == "move" || a.Kind == "hero_active" ||
            a.Kind == "team_skill" || a.Kind == "end_turn"));

    // StatsAsync: Số liệu tổng quan cho dashboard; đếm trực tiếp trên bảng, không dùng số liệu dựng sẵn.
    public async Task<AdminStatsDto> StatsAsync(CancellationToken ct, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        var totalPlayers = await db.Players.CountAsync(ct);
        var activePlayers = await db.Players.CountAsync(x => x.Status == "active", ct);
        var heroes = await db.Heroes.Where(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode != "SOLDIER")
            .GroupBy(x => 1).Select(g => new { Total = g.Count(), Enabled = g.Count(x => x.IsEnabled), Shop = g.Count(x => x.IsInShop && x.IsEnabled) })
            .SingleOrDefaultAsync(ct);
        ValidateRange(from, to);
        var query = db.Matches.AsNoTracking();
        if (from.HasValue) query = query.Where(x => x.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(x => x.CreatedAt <= to.Value.ToUniversalTime());
        var matches = await query.GroupBy(x => 1).Select(g => new { Total = g.Count(), Completed = g.Count(x => x.Status == "completed"),
            Ranked = g.Count(x => x.Mode == "ranked"), Bot = g.Count(x => x.Mode == "bot"), Active = g.Count(x => x.Status == "active") }).SingleOrDefaultAsync(ct);
        var balance = await db.Wallets.SumAsync(x => (long?)x.Balance, ct) ?? 0;
        var admins = await db.Admins.CountAsync(x => x.AdminDeletedAt == null, ct);
        return new(totalPlayers, activePlayers, totalPlayers - activePlayers, heroes?.Total ?? 0, heroes?.Enabled ?? 0, heroes?.Shop ?? 0,
            matches?.Total ?? 0, matches?.Completed ?? 0, matches?.Ranked ?? 0, matches?.Bot ?? 0, matches?.Active ?? 0, balance, admins, clock.GetUtcNow());
    }

    private sealed class TeamDay
    {
        public int Lineups;
        public readonly Dictionary<string, AdminTeamDayCountsDto> Factions = new();
        public readonly Dictionary<Guid, AdminTeamDayCountsDto> Equipped = new();
        public readonly Dictionary<Guid, AdminTeamDayCountsDto> Activated = new();

        public static void Add<TKey>(Dictionary<TKey, AdminTeamDayCountsDto> counts, TKey id, bool won) where TKey : notnull
        {
            var prior = counts.GetValueOrDefault(id);
            counts[id] = new((prior?.Uses ?? 0) + 1, (prior?.Wins ?? 0) + (won ? 1 : 0));
        }
    }

    // BalanceAsync: Báo cáo cân bằng cho một mode (ranked hoặc bot); cỡ mẫu đi kèm mọi tỉ lệ.
    public async Task<AdminBalanceAnalyticsDto> BalanceAsync(string mode, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct, bool includeHeroTrend = false, bool includeTeamTrend = false)
    {
        var normalized = mode.Trim().ToLowerInvariant();
        ValidateRange(from, to);
        if (normalized is not ("ranked" or "bot")) throw new ApiException(400, "INVALID_MODE", "mode must be 'ranked' or 'bot'.");
        var query = db.Matches.AsNoTracking().Where(x => x.Mode == normalized && x.Status == "completed");
        if (from.HasValue) query = query.Where(x => x.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(x => x.CreatedAt <= to.Value.ToUniversalTime());
        var matches = await query.Select(x => new { x.Id, x.CreatedAt, x.StartedAt, x.EndedAt, x.Result, x.RulesetId }).ToListAsync(ct);
        var matchIds = matches.Select(x => x.Id).ToArray();
        var participants = matchIds.Length == 0 ? [] : await db.MatchParticipants.AsNoTracking().Where(x => matchIds.Contains(x.MatchId)).ToListAsync(ct);
        var byMatch = participants.GroupBy(x => x.MatchId).ToDictionary(g => g.Key, g => g.ToList());
        // Constant query count: never query factions or the first action once per participant/match.
        var heroes = await db.Heroes.AsNoTracking().Where(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode != "SOLDIER")
            .ToDictionaryAsync(x => x.Id, ct);
        var reportHeroIds = heroes.Keys.ToArray();
        var links = await db.HeroFactions.AsNoTracking().Where(x => reportHeroIds.Contains(x.HeroId)).ToListAsync(ct);
        var factionCodes = await db.Factions.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var factionsByHero = links.Where(x => factionCodes.ContainsKey(x.FactionId)).GroupBy(x => x.HeroId)
            .ToDictionary(g => g.Key, g => g.Select(x => factionCodes[x.FactionId]).Distinct().ToArray());
        var firstActors = normalized != "ranked" || matchIds.Length == 0 ? new Dictionary<Guid, string?>() :
            await PlayedActions.Where(x => matchIds.Contains(x.MatchId))
                .GroupBy(x => x.MatchId).Select(g => new { MatchId = g.Key, Side = g.OrderBy(x => x.SequenceNo).Select(x => x.ActorSide).First() })
                .ToDictionaryAsync(x => x.MatchId, x => x.Side, ct);
        var durationsForHumans = new List<double>();
        var dailyHeroes = new SortedDictionary<DateOnly, (int Lineups, Dictionary<Guid, AdminHeroDayCountsDto> Counts)>();
        var usersByHero = new Dictionary<Guid, HashSet<Guid>>();
        var exclusive = new Dictionary<Guid, (int Matches, int Wins, int Draws)>();
        var heroStats = new Dictionary<Guid, (int Picks, int Matches, int Wins, int Draws, int Losses)>();
        var factionStats = new Dictionary<string, (int Matches, int Wins, int Draws, int Losses)>();
        var skillUses = new Dictionary<Guid, int>();
        var dailyTeams = new SortedDictionary<DateOnly, TeamDay>();
        HashSet<(Guid MatchId, string Side, Guid Skill)>? activated = includeTeamTrend && normalized == "ranked" ? [] : null;
        var uses = new Dictionary<Guid, int>();
        var lineupsBySide = participants.ToDictionary(x => (x.MatchId, x.Side), x => x.LineupSnapshot);
        var skillActions = matchIds.Length == 0 ? [] : await db.MatchActions.AsNoTracking()
            .Where(x => matchIds.Contains(x.MatchId) && x.Kind == "team_skill")
            .Select(x => new { x.MatchId, x.ActorSide, x.RequestPayload }).ToListAsync(ct);
        foreach (var action in skillActions)
        {
            if (action.ActorSide is null || !lineupsBySide.TryGetValue((action.MatchId, action.ActorSide), out var lineup) ||
                !action.RequestPayload.RootElement.TryGetProperty("slot", out var slot) || slot.ValueKind != JsonValueKind.Number || !slot.TryGetInt32(out var slotNo) ||
                !lineup.RootElement.TryGetProperty("skills", out var selected) || selected.ValueKind != JsonValueKind.Array) continue;
            foreach (var skill in selected.EnumerateArray())
                if (skill.ValueKind == JsonValueKind.Object && skill.TryGetProperty("slotNo", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var n) && n == slotNo &&
                    skill.TryGetProperty("skillId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var skillId))
                {
                    uses[skillId] = uses.GetValueOrDefault(skillId) + 1;
                    activated?.Add((action.MatchId, action.ActorSide, skillId));
                    break;
                }
        }

        var firstMoveWins = 0;
        var firstMoveSamples = 0;

        foreach (var match in matches)
        {
            var sides = byMatch.GetValueOrDefault(match.Id) ?? [];
            var human = sides.Where(x => x.ParticipantType == "human").ToList();
            TeamDay? teamDay = null;
            if (activated != null)
            {
                var day = DateOnly.FromDateTime(match.CreatedAt.UtcDateTime.AddHours(7));
                if (!dailyTeams.TryGetValue(day, out teamDay)) dailyTeams[day] = teamDay = new();
                teamDay.Lineups += human.Count;
            }
            Dictionary<Guid, AdminHeroDayCountsDto>? dailyCounts = null;
            if (includeHeroTrend && normalized == "ranked")
            {
                var day = DateOnly.FromDateTime(match.CreatedAt.UtcDateTime.AddHours(7));
                var previous = dailyHeroes.GetValueOrDefault(day);
                dailyCounts = previous.Counts ?? [];
                dailyHeroes[day] = (previous.Lineups + human.Count, dailyCounts);
            }
            if (human.Count == 2)
            {
                if (match.StartedAt is not null && match.EndedAt is not null)
                    durationsForHumans.Add((match.EndedAt.Value - match.StartedAt.Value).TotalSeconds);
                // Lợi thế đi trước: phe có hành động đầu tiên và tỉ lệ thắng của phe đi trước.
                var first = firstActors.GetValueOrDefault(match.Id);
                if (first is not null && human.Any(x => x.Side == first))
                {
                    firstMoveSamples++;
                    if (match.Result == first + "_win") firstMoveWins++;
                }
            }
            var picksBySide = sides.ToDictionary(x => x.Side,
                x => PickedHeroes(x.LineupSnapshot).Where(heroes.ContainsKey).ToHashSet());
            foreach (var side in sides)
            {
                var outcome = Outcome(match.Result, side.Side);
                var picked = picksBySide[side.Side];
                var pickedFactions = picked.SelectMany(id => factionsByHero.GetValueOrDefault(id) ?? []).Distinct();
                foreach (var heroId in picked)
                {
                    if (side.ParticipantType == "human" && side.PlayerId is Guid player)
                    {
                        if (!usersByHero.TryGetValue(heroId, out var users)) usersByHero[heroId] = users = [];
                        users.Add(player);
                    }
                    // A mirror pick contributes to popularity but cannot distinguish the two lineups.
                    var comparable = human.Count == 2 && picksBySide.Values.All(set => set.Count > 0) &&
                        picksBySide.Values.Count(set => set.Contains(heroId)) == 1;
                    if (dailyCounts != null)
                    {
                        var counts = dailyCounts.GetValueOrDefault(heroId);
                        dailyCounts[heroId] = new((counts?.Picks ?? 0) + 1,
                            (counts?.ExclusiveMatches ?? 0) + (comparable ? 1 : 0),
                            (counts?.ExclusiveWins ?? 0) + (comparable && outcome == "win" ? 1 : 0));
                    }
                    if (comparable)
                    {
                        var sample = exclusive.GetValueOrDefault(heroId);
                        exclusive[heroId] = (sample.Matches + 1, sample.Wins + (outcome == "win" ? 1 : 0),
                            sample.Draws + (outcome == "draw" ? 1 : 0));
                    }
                    var current = heroStats.GetValueOrDefault(heroId);
                    heroStats[heroId] = (current.Picks + 1, current.Matches + 1,
                        current.Wins + (outcome == "win" ? 1 : 0), current.Draws + (outcome == "draw" ? 1 : 0),
                        current.Losses + (outcome == "loss" ? 1 : 0));
                }
                foreach (var faction in pickedFactions)
                {
                    if (teamDay != null && side.ParticipantType == "human")
                        TeamDay.Add(teamDay.Factions, faction, outcome == "win");
                    var current = factionStats.GetValueOrDefault(faction);
                    factionStats[faction] = (current.Matches + 1,
                        current.Wins + (outcome == "win" ? 1 : 0), current.Draws + (outcome == "draw" ? 1 : 0),
                        current.Losses + (outcome == "loss" ? 1 : 0));
                }
                foreach (var skill in PickedSkills(side.LineupSnapshot))
                {
                    skillUses[skill] = skillUses.GetValueOrDefault(skill) + 1;
                    if (teamDay == null || side.ParticipantType != "human") continue;
                    TeamDay.Add(teamDay.Equipped, skill, outcome == "win");
                    if (activated!.Contains((match.Id, side.Side, skill)))
                        TeamDay.Add(teamDay.Activated, skill, outcome == "win");
                }
            }
        }

        var factionByHero = links.Where(x => factionCodes.ContainsKey(x.FactionId)).GroupBy(x => x.HeroId)
            .ToDictionary(x => x.Key, x => factionCodes[x.First().FactionId]);
        var playerMatchCount = participants.Count(x => x.ParticipantType == "human");
        var totalPicks = heroStats.Values.Sum(x => x.Picks);

        var heroDtos = heroStats.Select(entry =>
        {
            var hero = heroes.GetValueOrDefault(entry.Key);
            var stats = entry.Value;
            var sample = exclusive.GetValueOrDefault(entry.Key);
            return new AdminHeroWinRateDto(entry.Key, hero?.Code ?? "?", hero?.Name ?? "?",
                factionByHero.GetValueOrDefault(entry.Key), stats.Picks, stats.Matches, stats.Wins, stats.Draws, stats.Losses,
                WinRate(stats.Wins, stats.Matches),
                totalPicks == 0 ? null : Math.Round(100.0 * stats.Picks / totalPicks, 2))
            {
                ClassCode = hero?.ClassCode ?? "",
                PlayerCount = usersByHero.GetValueOrDefault(entry.Key)?.Count ?? 0,
                ExclusiveMatches = sample.Matches, ExclusiveWins = sample.Wins, ExclusiveDraws = sample.Draws
            };
        }).OrderByDescending(x => x.Picks).ThenBy(x => x.HeroCode).ToArray();

        var factionDtos = factionStats.Select(entry => new AdminFactionUsageDto(entry.Key, entry.Value.Matches, entry.Value.Wins,
            entry.Value.Draws, entry.Value.Losses, WinRate(entry.Value.Wins, entry.Value.Matches)))
            .OrderByDescending(x => x.Matches).ToArray();

        var skillIdList = skillUses.Keys.ToArray();
        var skillRows = await db.TeamSkills.AsNoTracking().Where(x => skillIdList.Contains(x.Id) && !x.IsTestFixture && !x.Code.StartsWith("dev-"))
            .ToDictionaryAsync(x => x.Id, ct);
        var skillDtos = skillUses.Where(entry => skillRows.ContainsKey(entry.Key)).Select(entry => new AdminSkillUsageDto(entry.Key, skillRows.GetValueOrDefault(entry.Key)?.Code ?? "?",
            skillRows.GetValueOrDefault(entry.Key)?.Name ?? "?", entry.Value, uses.GetValueOrDefault(entry.Key))).OrderByDescending(x => x.Uses).ToArray();

        var averageDuration = durationsForHumans.Count == 0 ? (double?)null
            : Math.Round(durationsForHumans.Average(), 1);
        return new(normalized, matches.Count, playerMatchCount,
            firstMoveSamples == 0 ? new(null, 0) : new(Math.Round(100.0 * firstMoveWins / firstMoveSamples, 2), firstMoveSamples),
            averageDuration, heroDtos, factionDtos, skillDtos)
        {
            TeamTrend = activated == null ? null : dailyTeams.Select(x => new AdminTeamTrendDayDto(
                x.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), x.Value.Lineups, x.Value.Factions,
                x.Value.Equipped.Where(p => skillRows.ContainsKey(p.Key)).ToDictionary(),
                x.Value.Activated.Where(p => skillRows.ContainsKey(p.Key)).ToDictionary())).ToArray(),
            HeroTrend = includeHeroTrend && normalized == "ranked"
                ? dailyHeroes.Select(x => new AdminHeroTrendDayDto(
                    x.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    x.Value.Lineups, x.Value.Counts)).ToArray()
                : null
        };
    }

    // BotAnalyticsAsync: Báo cáo bot tách khỏi cân bằng PvP; tỉ lệ tính trên trận bot đã kết thúc.
    public async Task<AdminBotAnalyticsDto> BotAnalyticsAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        ValidateRange(from, to);
        var query = db.Matches.AsNoTracking().Where(x => x.Mode == "bot" && x.Status == "completed");
        if (from.HasValue) query = query.Where(x => x.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(x => x.CreatedAt <= to.Value.ToUniversalTime());
        var matches = await query.Select(x => new { x.Id, x.Result, x.RulesetId, x.CreatedAt }).ToListAsync(ct);
        var matchIds = matches.Select(x => x.Id).ToArray();
        var participants = matchIds.Length == 0 ? [] : await db.MatchParticipants.AsNoTracking().Where(x => matchIds.Contains(x.MatchId))
            .Select(x => new { x.MatchId, x.ParticipantType, x.Side, x.BotConfig }).ToListAsync(ct);
        var byMatch = participants.GroupBy(x => x.MatchId).ToDictionary(g => g.Key, g => g.ToList());

        var botWins = 0; var playerWins = 0; var draws = 0;
        var daily = new Dictionary<(DateOnly Day, string Difficulty), (int Matches, int PlayerWins)>();
        var byDifficulty = new Dictionary<string, (int Matches, int Wins, int Draws, int Losses)>();
        var byRuleset = new Dictionary<Guid, (int Matches, int Wins, int Draws, int Losses)>();
        var rulesetCodes = await db.Rulesets.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Code, ct);

        foreach (var match in matches)
        {
            var sides = byMatch.GetValueOrDefault(match.Id) ?? [];
            var bot = sides.FirstOrDefault(x => x.ParticipantType == "bot");
            var human = sides.FirstOrDefault(x => x.ParticipantType == "human");
            if (bot is null || human is null) continue;
            var outcome = Outcome(match.Result, bot.Side);
            if (outcome is null) continue;
            if (outcome == "win") botWins++; else if (outcome == "draw") draws++; else playerWins++;
            var difficulty = BotConfiguration.Client(bot.BotConfig)?.Difficulty ?? "unknown";
            var day = DateOnly.FromDateTime(match.CreatedAt.UtcDateTime.AddHours(7));
            var counts = daily.GetValueOrDefault((day, difficulty));
            daily[(day, difficulty)] = (counts.Matches + 1, counts.PlayerWins + (outcome == "loss" ? 1 : 0));
            var current = byDifficulty.GetValueOrDefault(difficulty);
            byDifficulty[difficulty] = (current.Matches + 1, current.Wins + (outcome == "win" ? 1 : 0),
                current.Draws + (outcome == "draw" ? 1 : 0), current.Losses + (outcome == "loss" ? 1 : 0));
            var ruleset = byRuleset.GetValueOrDefault(match.RulesetId);
            byRuleset[match.RulesetId] = (ruleset.Matches + 1, ruleset.Wins + (outcome == "win" ? 1 : 0),
                ruleset.Draws + (outcome == "draw" ? 1 : 0), ruleset.Losses + (outcome == "loss" ? 1 : 0));
        }

        var total = botWins + playerWins + draws;
        return new(total, botWins, playerWins, draws, WinRate(botWins, total),
            byDifficulty.Select(x => new AdminBotDifficultyDto(x.Key, x.Value.Matches, x.Value.Wins, x.Value.Draws, x.Value.Losses,
                WinRate(x.Value.Wins, x.Value.Matches))).OrderBy(x => x.Difficulty).ToArray(),
            byRuleset.Select(x => new AdminBotRulesetDto(x.Key, rulesetCodes.GetValueOrDefault(x.Key), x.Value.Matches, x.Value.Wins,
                x.Value.Draws, x.Value.Losses, WinRate(x.Value.Wins, x.Value.Matches))).ToArray(),
            daily.OrderBy(x => x.Key.Day).ThenBy(x => x.Key.Difficulty)
                .Select(x => new AdminBotDifficultyDayDto(x.Key.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    x.Key.Difficulty, x.Value.Matches, x.Value.PlayerWins)).ToArray());
    }

    // ValidateRange: Kiểm tra khoảng thời gian thống kê trước khi lọc dữ liệu; không chấp nhận mốc đầu sau mốc cuối.
    private static void ValidateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from.HasValue && to.HasValue && from > to)
            throw new ApiException(400, "INVALID_DATE_RANGE", "from must not be after to.");
    }

    // PickedHeroes: Đọc danh sách heroId từ lineup snapshot đã đóng băng.
    private static IReadOnlyList<Guid> PickedHeroes(JsonDocument snapshot)
    {
        if (snapshot.RootElement.ValueKind != JsonValueKind.Object) return [];
        if (!snapshot.RootElement.TryGetProperty("pieces", out var pieces) || pieces.ValueKind != JsonValueKind.Array) return [];
        return pieces.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("heroId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out _))
            .Select(p => p.GetProperty("heroId").GetGuid()).ToArray();
    }

    // PickedSkills: Đọc danh sách skillId từ lineup snapshot đã đóng băng.
    private static IReadOnlyList<Guid> PickedSkills(JsonDocument snapshot)
    {
        if (snapshot.RootElement.ValueKind != JsonValueKind.Object) return [];
        if (!snapshot.RootElement.TryGetProperty("skills", out var skills) || skills.ValueKind != JsonValueKind.Array) return [];
        return skills.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object && s.TryGetProperty("skillId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out _))
            .Select(s => s.GetProperty("skillId").GetGuid()).Distinct().ToArray();
    }

    // WinRate: Tỉ lệ thắng theo phần trăm; null khi không có mẫu để không hiển thị số 0 giả.
    private static double? WinRate(int wins, int samples) => samples == 0 ? null : Math.Round(100.0 * wins / samples, 2);

    // Outcome: Đổi result của trận sang win/loss/draw theo phe.
    private static string? Outcome(string? result, string side) => result switch
    {
        null => null,
        "draw" => "draw",
        _ when result == side + "_win" => "win",
        _ when result.EndsWith("_win", StringComparison.Ordinal) => "loss",
        _ => null
    };
}
