using System.Globalization;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    private const string PlayerTrendTimeZone = "Asia/Ho_Chi_Minh";
    private const int MaxAnalyticsDays = 90;

    public async Task<AdminPlayerTrendDto> PlayerTrendAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var vietnamOffset = TimeSpan.FromHours(7);
        var end = to ?? DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(vietnamOffset).DateTime);
        if (end.DayNumber < 29 || end == DateOnly.MaxValue)
            throw new ApiException(400, "INVALID_DATE_RANGE", "The date range is outside the supported calendar.");
        var start = from ?? end.AddDays(-29);
        var days = end.DayNumber - start.DayNumber + 1;
        if (start == DateOnly.MinValue || days is < 1 or > MaxAnalyticsDays)
            throw new ApiException(400, "INVALID_DATE_RANGE", "Select between 1 and 90 calendar days.");

        var nextDay = end.AddDays(1);
        var points = await db.Database.SqlQuery<AdminPlayerDayDto>($"""
            WITH bounds AS (
                SELECT ({start}::timestamp AT TIME ZONE {PlayerTrendTimeZone}) AS start_at,
                       ({nextDay}::timestamp AT TIME ZONE {PlayerTrendTimeZone}) AS end_at
            ), registrations AS (
                SELECT (u.created_at AT TIME ZONE {PlayerTrendTimeZone})::date AS day, count(*) AS count
                FROM hero_chess.user_account u CROSS JOIN bounds b
                WHERE u.role = 'player' AND NOT u.is_guest AND u.created_at >= b.start_at AND u.created_at < b.end_at
                GROUP BY 1
            ), completed AS (
                SELECT (m.ended_at AT TIME ZONE {PlayerTrendTimeZone})::date AS day,
                       count(DISTINCT p.player_id) AS count
                FROM hero_chess.game_match m
                JOIN hero_chess.match_participant p ON p.match_id = m.id AND p.participant_type = 'human'
                JOIN hero_chess.user_account u ON u.id = p.player_id AND u.role = 'player' AND NOT u.is_guest
                CROSS JOIN bounds b
                WHERE m.status = 'completed' AND m.ended_at >= b.start_at AND m.ended_at < b.end_at
                GROUP BY 1
            ), calendar AS (
                SELECT {start} + i AS day FROM generate_series(0, {days - 1}) AS series(i)
            )
            SELECT to_char(c.day, 'YYYY-MM-DD') AS "Date", COALESCE(r.count, 0) AS "NewPlayers",
                   COALESCE(m.count, 0) AS "PlayersWithCompletedMatches"
            FROM calendar c
            LEFT JOIN registrations r USING (day)
            LEFT JOIN completed m USING (day)
            ORDER BY c.day
            """).ToListAsync(ct);
        return new(PlayerTrendTimeZone, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), points);
    }

    public async Task<AdminHeroAnalyticsDto> HeroAnalyticsAsync(Guid heroId, string mode, DateTimeOffset? from,
        DateTimeOffset? to, string? cursor, int limit, CancellationToken ct)
    {
        var normalizedMode = mode.Trim().ToLowerInvariant();
        if (normalizedMode is not ("ranked" or "bot"))
            throw new ApiException(400, "INVALID_MODE", "mode must be 'ranked' or 'bot'.");
        var end = (to ?? clock.GetUtcNow()).ToUniversalTime();
        if (end.Year < 2)
            throw new ApiException(400, "INVALID_DATE_RANGE", "The end date is outside the supported calendar.");
        var start = (from ?? end.AddDays(-30)).ToUniversalTime();
        ValidateRange(start, end);
        if (end - start > TimeSpan.FromDays(MaxAnalyticsDays))
            throw new ApiException(400, "INVALID_DATE_RANGE", "Select a range of at most 90 days.");
        var after = string.IsNullOrWhiteSpace(cursor) ? ((DateTimeOffset At, Guid Id)?)null : CursorCodec.Parse(cursor);
        limit = Math.Clamp(limit, 1, 100);

        var hero = await db.Heroes.AsNoTracking()
            .Where(h => h.Id == heroId && !h.IsTestFixture && !h.Code.StartsWith("dev-") && h.ClassCode != "SOLDIER")
            .Select(h => new { h.Name, h.ClassCode }).SingleOrDefaultAsync(ct)
            ?? throw new ApiException(404, "HERO_NOT_FOUND", "The hero was not found in the analytics catalog.");
        var heroInLineup = JsonSerializer.Serialize(new { pieces = new[] { new { heroId } } });
        // ponytail: Materialize only lineups matching this Hero in the bounded window. For larger volumes, aggregate indexed Hero appearances at settlement.
        var selected = await (from p in db.MatchParticipants.AsNoTracking()
            join m in db.Matches.AsNoTracking() on p.MatchId equals m.Id
            where m.Mode == normalizedMode && m.Status == "completed" && m.CreatedAt >= start && m.CreatedAt <= end &&
                (m.Result == "red_win" || m.Result == "black_win" || m.Result == "draw") &&
                EF.Functions.JsonContains(p.LineupSnapshot, heroInLineup)
            select new { m.Id, m.CreatedAt, m.StartedAt, m.EndedAt, m.EndReason, m.Result, p.Side, p.LineupSnapshot })
            .ToListAsync(ct);
        if (selected.Count == 0)
            return new(heroId, hero.Name, hero.ClassCode, normalizedMode, start, end, 0, 0, 0, 0, 0, null, [], [], [], null);

        var ids = selected.Select(x => x.Id).Distinct().ToArray();
        var firstActors = await db.MatchActions.AsNoTracking().Where(a => ids.Contains(a.MatchId) && a.ActorSide != null &&
                (a.Kind == "move" || a.Kind == "hero_active" || a.Kind == "team_skill" || a.Kind == "end_turn"))
            .GroupBy(a => a.MatchId)
            .Select(g => new { Id = g.Key, Side = g.OrderBy(a => a.SequenceNo).Select(a => a.ActorSide).First() })
            .ToDictionaryAsync(x => x.Id, x => x.Side, ct);
        var participants = await db.MatchParticipants.AsNoTracking().Where(p => ids.Contains(p.MatchId))
            .Select(p => new { p.MatchId, p.Side, p.PlayerId, p.ParticipantType, p.BotConfig }).ToListAsync(ct);
        var participantBySide = participants.ToDictionary(p => (p.MatchId, p.Side));
        var playerIds = participants.Where(p => p.PlayerId.HasValue).Select(p => p.PlayerId!.Value).Distinct().ToArray();
        var names = await db.Players.AsNoTracking().Where(p => playerIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);

        var matches = selected.GroupBy(x => x.Id).Select(match =>
        {
            var m = match.First();
            var firstSide = firstActors.GetValueOrDefault(m.Id);
            var duration = m.StartedAt is { } began && m.EndedAt is { } ended && ended >= began
                ? (double?)Math.Round((ended - began).TotalSeconds, 1) : null;
            var appearances = match.OrderBy(x => x.Side).Select(x =>
            {
                var opponent = participantBySide.GetValueOrDefault((x.Id, x.Side == "red" ? "black" : "red"));
                return new AdminHeroMatchAppearanceDto(x.Side, Outcome(x.Result, x.Side)!,
                    firstSide is null ? "unknown" : firstSide == x.Side ? "first" : "second",
                    opponent?.ParticipantType,
                    opponent?.PlayerId is { } opponentId ? names.GetValueOrDefault(opponentId) : null,
                    normalizedMode == "bot" ? BotConfiguration.Client(participantBySide.GetValueOrDefault((x.Id, "red"))?.BotConfig
                        ?? participantBySide.GetValueOrDefault((x.Id, "black"))?.BotConfig)?.Difficulty : null);
            }).ToArray();
            return new AdminHeroMatchHistoryDto(m.Id, m.CreatedAt, m.EndedAt, duration, m.EndReason, appearances);
        }).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.MatchId).ToArray();

        var all = matches.SelectMany(m => m.Appearances).ToArray();
        IEnumerable<AdminHeroSituationDto> Group(string dimension, Func<AdminHeroMatchAppearanceDto, string> key) =>
            all.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new AdminHeroSituationDto(
                dimension, g.Key, g.Count(), g.Count(x => x.Outcome == "win"), g.Count(x => x.Outcome == "draw"),
                g.Count(x => x.Outcome == "loss"), WinRate(g.Count(x => x.Outcome == "win"), g.Count())));
        var situations = Group("turnOrder", a => a.TurnOrder).Concat(Group("side", a => a.Side));
        if (normalizedMode == "bot")
            situations = situations.Concat(Group("botDifficulty", a => a.BotDifficulty ?? "unknown"));

        var skills = selected.SelectMany(x => PickedSkills(x.LineupSnapshot)).GroupBy(id => id)
            .Select(g => (Id: g.Key, Selections: g.Count())).OrderByDescending(x => x.Selections).ThenBy(x => x.Id).ToArray();
        var skillIds = skills.Select(x => x.Id).ToArray();
        var skillMetadata = await db.TeamSkills.AsNoTracking().Where(x => skillIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.Name }).ToDictionaryAsync(x => x.Id, ct);
        var companionSkills = skills.Select(x => new AdminHeroCompanionSkillDto(
            x.Id, skillMetadata.GetValueOrDefault(x.Id)?.Code, skillMetadata.GetValueOrDefault(x.Id)?.Name, x.Selections)).ToArray();

        var window = matches.Where(x => after is not { } bound || x.CreatedAt < bound.At ||
            (x.CreatedAt == bound.At && x.MatchId.CompareTo(bound.Id) < 0)).Take(limit + 1).ToArray();
        var history = window.Take(limit).ToArray();
        var next = window.Length > limit ? CursorCodec.Format(history[^1].CreatedAt, history[^1].MatchId) : null;
        var wins = all.Count(x => x.Outcome == "win");
        return new(heroId, hero.Name, hero.ClassCode, normalizedMode, start, end, matches.Length, all.Length,
            wins, all.Count(x => x.Outcome == "draw"), all.Count(x => x.Outcome == "loss"), WinRate(wins, all.Length),
            situations.ToArray(), companionSkills, history, next);
    }
}
