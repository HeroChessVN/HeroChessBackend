using HeroChess.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public sealed record TelemetryDay(DateOnly Day, long Active, long Matches, long Sessions,
        double Seconds, long Eligible, long Returned);

    public Task<List<TelemetryDay>> TelemetryAsync(int days, CancellationToken ct)
    {
        if (days is not (7 or 30 or 90))
            throw new ApiException(400, "INVALID_PERIOD", "Select 7, 30 or 90 days.");

        // Two adjacent calendar windows in Vietnam. D7 is attributed to the return date.
        var now = clock.GetUtcNow();
        var last = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var first = last.AddDays(1 - 2 * days);
        var since = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();
        return db.Database.SqlQuery<TelemetryDay>($"""
            WITH played AS (
                SELECT (m.ended_at AT TIME ZONE {PlayerTrendTimeZone})::date AS day, m.id, p.player_id
                FROM hero_chess.game_match m
                JOIN hero_chess.match_participant p ON p.match_id = m.id AND p.participant_type = 'human'
                JOIN hero_chess.user_account u ON u.id = p.player_id AND u.role = 'player' AND NOT u.is_guest
                WHERE m.status = 'completed' AND m.ended_at >= {since} AND m.ended_at <= {now}
            ), games AS (
                SELECT day, count(DISTINCT id) AS matches FROM played GROUP BY day
            ), sessions AS (
                SELECT (disconnected_at AT TIME ZONE {PlayerTrendTimeZone})::date AS day, player_id,
                       extract(epoch FROM disconnected_at - connected_at)::float8 AS seconds
                FROM hero_chess.player_online_session
                WHERE disconnected_at >= {since} AND disconnected_at <= {now}
            ), durations AS (
                SELECT day, count(*) AS n, sum(seconds) AS seconds FROM sessions GROUP BY day
            ), activity AS (
                SELECT day, player_id FROM played
                UNION SELECT day, player_id FROM sessions
                UNION SELECT (occurred_at AT TIME ZONE {PlayerTrendTimeZone})::date, player_id
                    FROM hero_chess.player_login_event WHERE occurred_at >= {since} AND occurred_at <= {now}
            ), daily AS (
                SELECT a.day, count(*) AS active FROM activity a
                JOIN hero_chess.user_account u ON u.id = a.player_id AND u.role = 'player' AND NOT u.is_guest
                GROUP BY a.day
            ), cohort AS (
                SELECT (created_at AT TIME ZONE {PlayerTrendTimeZone})::date + 7 AS day, id
                FROM hero_chess.user_account
                WHERE role = 'player' AND NOT is_guest AND created_at >= {since.AddDays(-7)} AND created_at < {since.AddDays(2 * days - 7)}
            ), retention AS (
                SELECT c.day, count(*) AS eligible, count(a.player_id) AS returned
                FROM cohort c LEFT JOIN activity a ON a.day = c.day AND a.player_id = c.id
                GROUP BY c.day
            )
            SELECT d.day AS "Day", coalesce(active,0) AS "Active", coalesce(matches,0) AS "Matches",
                   coalesce(n,0) AS "Sessions", coalesce(seconds,0) AS "Seconds",
                   coalesce(eligible,0) AS "Eligible", coalesce(returned,0) AS "Returned"
            FROM (SELECT {first} + i AS day FROM generate_series(0, {2 * days - 1}) i) d
            LEFT JOIN daily USING (day) LEFT JOIN games USING (day)
            LEFT JOIN durations USING (day) LEFT JOIN retention USING (day)
            ORDER BY d.day
            """).ToListAsync(ct);
    }
}
