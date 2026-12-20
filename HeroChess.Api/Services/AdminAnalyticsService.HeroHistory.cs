using System.Text.Json;
using HeroChess.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public sealed record HistoryPiece(Guid Id, string Name, int Count, bool CanViewHistory);
    public sealed record HistorySkill(Guid Id, string Name, bool CanViewHistory);
    public sealed record HistoryFaction(string Code, string Name);
    public sealed record HistorySide(string Side, Guid? PlayerId, string? DisplayName, string? Uid, HistoryPiece[] Pieces, HistorySkill[] SkillDetails, HistoryFaction[] Factions, bool MatchesSubject)
    {
        // Keep the name list for existing clients.
        public string[] Skills => SkillDetails.Select(skill => skill.Name).ToArray();
    }
    public sealed record HistoryGame(Guid Id, string Mode, DateTimeOffset? EndedAt, string? Result, string? FirstSide, HistorySide[] Sides);
    public sealed record HeroHistory(string? HeroName, string? PlayerName, string? PlayerUid, int Total, int Wins, int Losses, int Draws, int Page, int PageSize, HistoryGame[] Items, string? SubjectName = null)
    {
        public List<HeroTrendDay>? Trend { get; init; }
    }

    public sealed record HeroTrendDay(DateOnly Day, int Lineups, int Picks, int Wins, int Decided);

    public Task<HeroHistory> HeroHistoryAsync(Guid heroId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome = null, string? player = null, bool excludeMirrors = false) =>
        MatchHistoryAsync(heroId, null, from, to, page, ct, outcome, player, excludeMirrors, "ranked");

    // Only static predicates are composed. Filter values stay parameterized in both queries.
    private const string HeroPredicate = "p.lineup_snapshot @> {0}::jsonb";
    private const string FactionPredicate = """
                EXISTS (
                    SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p.lineup_snapshot->'pieces') = 'array'
                        THEN p.lineup_snapshot->'pieces' ELSE '[]'::jsonb END) piece
                    WHERE lower(piece->>'heroId') = ANY({0}))
                """;
    private const string SkillPredicate = """
                EXISTS (
                    SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p.lineup_snapshot->'skills') = 'array'
                        THEN p.lineup_snapshot->'skills' ELSE '[]'::jsonb END) slot
                    WHERE lower(slot->>'skillId') = {0}
                      AND ({1} OR EXISTS (
                        SELECT 1 FROM hero_chess.match_action a
                        WHERE a.match_id = p.match_id AND a.actor_side = p.side AND a.kind = 'team_skill'
                          AND jsonb_typeof(slot->'slotNo') = 'number'
                          AND a.request_payload->'slot' = slot->'slotNo')))
                """;

    // Count every eligible lineup, including those without the selected hero, faction or skill.
    // Detect mirrors before applying a player or outcome filter.
    private const string TrendSql = """
            WITH sides AS (
                SELECT m.id, (m.created_at AT TIME ZONE 'Asia/Ho_Chi_Minh')::date AS day,
                       m.result, p.side, (/*subject*/) AS picked,
                       (@needle = '' OR strpos(lower(u.uid), @needle) > 0
                           OR strpos(lower(u.display_name), @needle) > 0) AS player_ok
                FROM hero_chess.game_match m
                JOIN hero_chess.match_participant p ON p.match_id = m.id
                LEFT JOIN hero_chess.user_account u ON u.id = p.player_id
                WHERE m.status = 'completed' AND m.mode = 'ranked'
                  AND m.created_at >= @rangeStart
                  AND m.created_at <= @rangeEnd
            ), outcomes AS (
                SELECT *, CASE WHEN result = 'draw' THEN 'draw'
                               WHEN result = side || '_win' THEN 'win'
                               WHEN result IN ('red_win','black_win') THEN 'loss' END AS outcome
                FROM sides
            ), eligible AS (
                SELECT *, player_ok AND (@resultFilter = '' OR outcome = @resultFilter) AS included FROM outcomes
            ), games AS (
                SELECT id, day, count(*) FILTER (WHERE included) AS lineups,
                       count(*) FILTER (WHERE included AND picked) AS picks,
                       count(DISTINCT outcome) FILTER (WHERE included AND picked) AS results,
                       bool_or(included AND picked AND outcome = 'win') AS won
                FROM eligible GROUP BY id, day
                HAVING NOT @skipMirrors OR count(*) FILTER (WHERE picked) < 2
            )
            SELECT day AS "Day", sum(lineups)::int AS "Lineups", sum(picks)::int AS "Picks",
                   count(*) FILTER (WHERE results = 1 AND won)::int AS "Wins",
                   count(*) FILTER (WHERE results = 1)::int AS "Decided"
            FROM games GROUP BY day HAVING sum(lineups) > 0 ORDER BY day

            """;

    public Task<HeroHistory> PlayerHistoryAsync(Guid playerId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome = null, string? mode = null) =>
        MatchHistoryAsync(null, playerId, from, to, page, ct, outcome, null, false, mode);

    public Task<HeroHistory> RankedHistoryAsync(DateTimeOffset? from, DateTimeOffset? to, int page,
        CancellationToken ct, bool firstMove = false, string? outcome = null) =>
        MatchHistoryAsync(null, null, from, to, page, ct, firstMove ? outcome : null, null, false, "ranked", firstMove);

    public Task<HeroHistory> TeamHistoryAsync(string? faction, Guid? skillId, bool equipped, DateTimeOffset? from,
        DateTimeOffset? to, int page, CancellationToken ct, string? outcome = null, string? player = null, bool excludeMirrors = false)
    {
        if (string.IsNullOrWhiteSpace(faction) == !skillId.HasValue || (faction != null && skillId.HasValue))
            throw new ApiException(400, "INVALID_FILTER", "Hãy chọn một phe hoặc một kỹ năng.");
        return MatchHistoryAsync(null, null, from, to, page, ct, outcome, player, excludeMirrors,
            "ranked", faction: faction, skillId: skillId, equipped: equipped);
    }

    private async Task<HeroHistory> MatchHistoryAsync(Guid? heroId, Guid? playerId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome, string? player, bool excludeMirrors, string? mode, bool firstMove = false,
        string? faction = null, Guid? skillId = null, bool equipped = false)
    {
        const int size = 5;
        ValidateRange(from, to);
        if (page < 1 || page > int.MaxValue / size)
            throw new ApiException(400, "INVALID_FILTER", "Số trang không hợp lệ.");
        var search = player?.Trim().ToLowerInvariant() ?? "";
        if (mode is not (null or "ranked" or "bot" or "custom") || search.Length > 100 || outcome is not (null or "win" or "loss" or "draw"))
            throw new ApiException(400, "INVALID_FILTER", "Bộ lọc trận đấu không hợp lệ.");
        var catalog = db.Heroes.Select(h => new
        {
            h.Id, h.Name,
            CanViewHistory = !h.IsTestFixture && !h.Code.StartsWith("dev-") && h.ClassCode != "SOLDIER"
        });
        string? name = null, playerName = null, playerUid = null;
        var picks = db.MatchParticipants.AsQueryable();
        string? predicate = null;
        object[] predicateArgs = [];
        if (playerId is Guid accountId)
        {
            var account = await db.Players.Where(u => u.Id == accountId).Select(u => new { u.DisplayName, u.Uid })
                .SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "PLAYER_NOT_FOUND", "Không tìm thấy người chơi.");
            playerName = account.DisplayName;
            playerUid = account.Uid;
            picks = picks.Where(p => p.PlayerId == accountId && p.ParticipantType == "human");
        }
        else if (heroId.HasValue)
        {
            name = await catalog.Where(h => h.Id == heroId && h.CanViewHistory).Select(h => h.Name).SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "HERO_NOT_FOUND", "Không tìm thấy tướng.");
            predicate = HeroPredicate;
            predicateArgs = [JsonSerializer.Serialize(new { pieces = new[] { new { heroId } } })];
        }
        string? subjectName = null;
        if (faction != null)
        {
            var members = await (from link in db.HeroFactions
                                 join f in db.Factions on link.FactionId equals f.Id
                                 join hero in catalog on link.HeroId equals hero.Id
                                 where f.Code == faction && hero.CanViewHistory
                                 select hero.Id).ToListAsync(ct);
            var memberIds = members.Select(id => id.ToString()).ToArray();
            subjectName = faction;
            predicate = FactionPredicate;
            predicateArgs = [memberIds];
        }
        if (skillId is Guid skill)
        {
            subjectName = await db.TeamSkills.Where(s => s.Id == skill && !s.IsTestFixture && !s.Code.StartsWith("dev-"))
                .Select(s => s.Name).SingleOrDefaultAsync(ct)
                ?? throw new ApiException(404, "SKILL_NOT_FOUND", "Không tìm thấy kỹ năng.");
            // Resolve the action slot using this side's frozen lineup, never the opposing side's skills.
            predicate = SkillPredicate;
            predicateArgs = [skill.ToString(), equipped];
        }
        List<HeroTrendDay>? trend = null;
        if (predicate != null)
        {
            picks = db.MatchParticipants.FromSqlRaw("SELECT p.* FROM hero_chess.match_participant p WHERE " + predicate,
                predicateArgs);
            var sql = TrendSql.Replace("/*subject*/", predicate);
            object[] args = [.. predicateArgs,
                new Npgsql.NpgsqlParameter("needle", search),
                new Npgsql.NpgsqlParameter("resultFilter", outcome ?? ""),
                new Npgsql.NpgsqlParameter("skipMirrors", excludeMirrors),
                new Npgsql.NpgsqlParameter("rangeStart", from?.ToUniversalTime() ?? DateTimeOffset.MinValue),
                new Npgsql.NpgsqlParameter("rangeEnd", to?.ToUniversalTime() ?? DateTimeOffset.MaxValue)];
            trend = await db.Database.SqlQueryRaw<HeroTrendDay>(sql, args).ToListAsync(ct);
        }
        if (firstMove)
        {
            // Same population as BalanceAsync: two humans and a known first actor.
            picks = picks.Where(p => p.ParticipantType == "human" &&
                db.MatchParticipants.Count(other => other.MatchId == p.MatchId && other.ParticipantType == "human") == 2 &&
                p.Side == db.MatchActions.Where(a => a.MatchId == p.MatchId && a.SequenceNo > 0)
                    .OrderBy(a => a.SequenceNo).Select(a => a.ActorSide).FirstOrDefault());
        }
        var candidates = picks;
        if (search.Length > 0)
            candidates = candidates.Where(p => db.Players.Any(u => u.Id == p.PlayerId &&
                (u.Uid.ToLower().Contains(search) || u.DisplayName.ToLower().Contains(search))));

        // The player and outcome must belong to the same side, even in a mirror match.
        var query = db.Matches.AsNoTracking().Where(m => (mode == null || m.Mode == mode) && m.Status == "completed");
        var allRanked = !heroId.HasValue && !playerId.HasValue && !firstMove && subjectName == null;
        if (!allRanked) query = query.Where(m => candidates.Any(p => p.MatchId == m.Id && (outcome == null ||
                (outcome == "draw" && m.Result == "draw") ||
                (outcome == "win" && m.Result == p.Side + "_win") ||
                (outcome == "loss" && m.Result == (p.Side == "red" ? "black_win" : "red_win")))));
        if (excludeMirrors)
            query = query.Where(m => picks.Count(p => p.MatchId == m.Id) == 1);
        if (from.HasValue) query = query.Where(m => m.CreatedAt >= from.Value.ToUniversalTime());
        if (to.HasValue) query = query.Where(m => m.CreatedAt <= to.Value.ToUniversalTime());
        // A decisive mirror has no single outcome unless a player or outcome filter resolves the side.
        var summary = allRanked
            ? new { Total = await query.CountAsync(ct), Wins = 0, Losses = 0, Draws = 0 }
            : await query.Select(m => new
        {
            Draw = m.Result == "draw",
            Won = outcome != "loss" && candidates.Any(p => p.MatchId == m.Id && m.Result == p.Side + "_win"),
            Lost = outcome != "win" && candidates.Any(p => p.MatchId == m.Id &&
                m.Result == (p.Side == "red" ? "black_win" : "red_win"))
        }).GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Wins = g.Count(x => x.Won && !x.Lost),
            Losses = g.Count(x => x.Lost && !x.Won),
            Draws = g.Count(x => x.Draw)
        }).SingleOrDefaultAsync(ct);
        if (summary == null) return new(name, playerName, playerUid, 0, 0, 0, 0, 1, size, [], subjectName) { Trend = trend };
        var total = summary.Total;
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)size)));
        var matches = await query.OrderByDescending(m => m.EndedAt).ThenBy(m => m.Id)
            .Skip((page - 1) * size).Take(size).Select(m => new { m.Id, m.Mode, m.EndedAt, m.Result }).ToListAsync(ct);
        if (matches.Count == 0) return new(name, playerName, playerUid, total, summary.Wins, summary.Losses, summary.Draws, page, size, [], subjectName) { Trend = trend };
        var ids = matches.Select(m => m.Id).ToArray();
        var matchingSides = subjectName == null ? [] : await picks.Where(p => ids.Contains(p.MatchId))
            .Select(p => new { p.MatchId, p.Side }).ToListAsync(ct);
        var firstSides = firstMove ? await picks.Where(p => ids.Contains(p.MatchId))
            .ToDictionaryAsync(p => p.MatchId, p => p.Side, ct) : null;
        var sides = await (from p in db.MatchParticipants.AsNoTracking()
                           join user in db.Players on p.PlayerId equals user.Id into users
                           from u in users.DefaultIfEmpty()
                           where ids.Contains(p.MatchId)
                           select new { p.MatchId, p.Side, p.LineupSnapshot, PlayerId = (Guid?)u.Id,
                               DisplayName = p.ParticipantType == "bot" ? "Máy" : u.DisplayName, u.Uid }).ToListAsync(ct);
        var lineups = sides.Select(p => new { p.MatchId, p.Side, p.PlayerId, p.DisplayName, p.Uid,
            Heroes = PickedHeroes(p.LineupSnapshot), Skills = PickedSkills(p.LineupSnapshot) }).ToArray();
        var heroes = lineups.SelectMany(p => p.Heroes).Distinct().ToArray();
        var skills = lineups.SelectMany(p => p.Skills).Distinct().ToArray();
        var entries = await catalog.Where(h => heroes.Contains(h.Id)).ToDictionaryAsync(h => h.Id, ct);
        // Use the same hero eligibility as the faction report, in one lookup for the whole page.
        var eligibleIds = entries.Values.Where(h => h.CanViewHistory).Select(h => h.Id).ToArray();
        var memberships = await (from link in db.HeroFactions
                                 join f in db.Factions on link.FactionId equals f.Id
                                 where eligibleIds.Contains(link.HeroId)
                                 select new { link.HeroId, f.Code, f.Name }).ToListAsync(ct);
        var byHero = memberships.ToLookup(x => x.HeroId, x => new HistoryFaction(x.Code, x.Name));
        var skillEntries = await db.TeamSkills.Where(s => skills.Contains(s.Id))
            .Select(s => new HistorySkill(s.Id, s.Name, !s.IsTestFixture && !s.Code.StartsWith("dev-")))
            .ToDictionaryAsync(s => s.Id, ct);
        return new(name, playerName, playerUid, total, summary.Wins, summary.Losses, summary.Draws, page, size, matches.Select(m => new HistoryGame(m.Id, m.Mode, m.EndedAt, m.Result, firstSides?.GetValueOrDefault(m.Id),
            lineups.Where(p => p.MatchId == m.Id).OrderByDescending(p => p.Side == "red")
                .Select(p => new HistorySide(p.Side, p.PlayerId, p.DisplayName, p.Uid,
                    p.Heroes.GroupBy(id => id).Select(g => new HistoryPiece(g.Key,
                        entries.GetValueOrDefault(g.Key)?.Name ?? "Chưa rõ tướng", g.Count(),
                        entries.GetValueOrDefault(g.Key)?.CanViewHistory ?? false)).ToArray(),
                    p.Skills.Select(id => skillEntries.GetValueOrDefault(id) ?? new HistorySkill(id, "Chưa rõ kỹ năng", false)).ToArray(),
                    p.Heroes.SelectMany(id => byHero[id]).DistinctBy(f => f.Code).OrderBy(f => f.Code).ToArray(),
                    matchingSides.Any(row => row.MatchId == p.MatchId && row.Side == p.Side)))
                .ToArray())).ToArray(), subjectName) { Trend = trend };
    }
}
