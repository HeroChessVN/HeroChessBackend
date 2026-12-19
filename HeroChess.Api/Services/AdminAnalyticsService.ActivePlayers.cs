using HeroChess.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public sealed record ActivePlayer(Guid PlayerId, string DisplayName, string Uid, long Matches,
        long Logins, long Sessions, double? Seconds, DateTimeOffset LastActivity, long Total);

    private (DateTimeOffset Start, DateTimeOffset End, DateTimeOffset Now, string Search) DayFilter(DateOnly date, string? query, int page)
    {
        var now = clock.GetUtcNow();
        var offset = TimeSpan.FromHours(7);
        var today = DateOnly.FromDateTime(now.ToOffset(offset).DateTime);
        if (date > today || date < today.AddDays(-89))
            throw new ApiException(400, "INVALID_DATE_RANGE", "Chọn một ngày trong 90 ngày gần nhất.");
        var search = query?.Trim() ?? "";
        if (page < 1 || search.Length > 100)
            throw new ApiException(400, "INVALID_FILTER", "Trang hoặc từ khóa không hợp lệ.");
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        return (start, start.AddDays(1), now, search);
    }

    public Task<List<ActivePlayer>> ActivePlayersAsync(DateOnly date, string? query, int page, CancellationToken ct, string indicator = "active")
    {
        if (indicator is not ("active" or "duration" or "retention"))
            throw new ApiException(400, "INVALID_FILTER", "Chỉ số không hợp lệ.");
        var (start, end, now, search) = DayFilter(date, query, page);

        // Same event dates as TelemetryAsync. Aggregate before joining to avoid multiplying counts.
        return db.Database.SqlQuery<ActivePlayer>($"""
            WITH events AS (
                SELECT p.player_id, m.ended_at AS at_time, m.id AS match_id, false AS login, NULL::float8 AS seconds
                FROM hero_chess.game_match m
                JOIN hero_chess.match_participant p ON p.match_id = m.id AND p.participant_type = 'human'
                WHERE m.status = 'completed' AND m.ended_at >= {start} AND m.ended_at < {end} AND m.ended_at <= {now}
                UNION ALL
                SELECT player_id, occurred_at, NULL, true, NULL
                FROM hero_chess.player_login_event
                WHERE occurred_at >= {start} AND occurred_at < {end} AND occurred_at <= {now}
                UNION ALL
                SELECT player_id, disconnected_at, NULL, false, extract(epoch FROM disconnected_at - connected_at)::float8
                FROM hero_chess.player_online_session
                WHERE disconnected_at >= {start} AND disconnected_at < {end} AND disconnected_at <= {now}
            ), daily AS (
                SELECT player_id, count(DISTINCT match_id) AS matches, count(*) FILTER (WHERE login) AS logins,
                       count(seconds) AS sessions, sum(seconds) AS seconds, max(at_time) AS last_activity
                FROM events GROUP BY player_id
            )
            SELECT u.id AS "PlayerId", u.display_name AS "DisplayName", u.uid AS "Uid",
                   d.matches AS "Matches", d.logins AS "Logins", d.sessions AS "Sessions", d.seconds AS "Seconds",
                   d.last_activity AS "LastActivity", count(*) OVER () AS "Total"
            FROM daily d JOIN hero_chess.user_account u ON u.id = d.player_id
            WHERE u.role = 'player' AND NOT u.is_guest
              AND ({indicator} <> 'duration' OR d.sessions > 0)
              AND ({indicator} <> 'retention' OR (u.created_at >= {start.AddDays(-7)} AND u.created_at < {end.AddDays(-7)}))
              AND ({search} = '' OR strpos(lower(u.display_name), lower({search})) > 0 OR strpos(lower(u.uid), lower({search})) > 0)
            ORDER BY d.last_activity DESC, u.id
            LIMIT 10 OFFSET {(page - 1L) * 10}
            """).ToListAsync(ct);
    }

    public sealed record CompletedGame(Guid Id, string Mode, string? Result, DateTimeOffset EndedAt,
        string? Red, string? Black, long Total);

    public Task<List<CompletedGame>> CompletedGamesAsync(DateOnly date, string? query, int page, CancellationToken ct)
    {
        var (start, end, now, search) = DayFilter(date, query, page);
        return db.Database.SqlQuery<CompletedGame>($"""
            WITH games AS (
              SELECT m.id, m.mode, m.result, m.ended_at,
                     max(CASE WHEN p.side = 'red' THEN CASE WHEN p.participant_type = 'bot' THEN 'Máy' ELSE u.display_name END END) AS red,
                     max(CASE WHEN p.side = 'black' THEN CASE WHEN p.participant_type = 'bot' THEN 'Máy' ELSE u.display_name END END) AS black
              FROM hero_chess.game_match m
              JOIN hero_chess.match_participant p ON p.match_id = m.id
              LEFT JOIN hero_chess.user_account u ON u.id = p.player_id
              WHERE m.status = 'completed' AND m.ended_at >= {start} AND m.ended_at < {end} AND m.ended_at <= {now}
              GROUP BY m.id
              HAVING bool_or(p.participant_type = 'human' AND u.role = 'player' AND NOT u.is_guest)
                AND ({search} = '' OR bool_or(strpos(lower(u.display_name), lower({search})) > 0 OR strpos(lower(u.uid), lower({search})) > 0))
            )
            SELECT id AS "Id", mode AS "Mode", result AS "Result", ended_at AS "EndedAt",
                   red AS "Red", black AS "Black", count(*) OVER () AS "Total"
            FROM games ORDER BY ended_at DESC, id LIMIT 10 OFFSET {(page - 1L) * 10}
            """).ToListAsync(ct);
    }
}
