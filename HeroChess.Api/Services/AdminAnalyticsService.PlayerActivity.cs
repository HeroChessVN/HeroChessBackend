using System.Globalization;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public async Task<AdminPlayerActivityDto> PlayerActivityAsync(string period, DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var selected = date ?? today;
        if (selected > today || selected.Year >= DateOnly.MaxValue.Year)
            throw new ApiException(400, "INVALID_DATE_RANGE", "Select a date that is not in the future.");

        period = period.Trim().ToLowerInvariant();
        var (start, next, grain, step) = period switch
        {
            "day" => (selected, selected.AddDays(1), "hour", "1 hour"),
            "month" => (new DateOnly(selected.Year, selected.Month, 1),
                new DateOnly(selected.Year, selected.Month, 1).AddMonths(1), "day", "1 day"),
            "year" => (new DateOnly(selected.Year, 1, 1), new DateOnly(selected.Year + 1, 1, 1), "month", "1 month"),
            _ => throw new ApiException(400, "INVALID_PERIOD", "period must be 'day', 'month', or 'year'.")
        };
        var end = next > today.AddDays(1) ? today.AddDays(1) : next;
        var datePattern = grain == "hour" ? "YYYY-MM-DD\"T\"HH24:MI" : "YYYY-MM-DD";
        var trackedFrom = await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT tracked_from AS "Value" FROM hero_chess.player_login_coverage""").SingleAsync(ct);

        var points = await db.Database.SqlQuery<AdminPlayerActivityPointDto>($"""
            WITH bounds AS (
                SELECT ({start}::timestamp AT TIME ZONE {PlayerTrendTimeZone}) AS start_at,
                       ({end}::timestamp AT TIME ZONE {PlayerTrendTimeZone}) AS end_at
            ), registrations AS (
                SELECT date_trunc({grain}, u.created_at AT TIME ZONE {PlayerTrendTimeZone}) AS bucket,
                       count(*) AS count
                FROM hero_chess.user_account u CROSS JOIN bounds b
                WHERE u.role = 'player' AND NOT u.is_guest AND u.created_at >= b.start_at AND u.created_at < b.end_at
                GROUP BY 1
            ), logins AS (
                SELECT date_trunc({grain}, e.occurred_at AT TIME ZONE {PlayerTrendTimeZone}) AS bucket,
                       count(*) AS count
                FROM hero_chess.player_login_event e CROSS JOIN bounds b
                WHERE e.occurred_at >= b.start_at AND e.occurred_at < b.end_at
                GROUP BY 1
            ), completed AS (
                SELECT date_trunc({grain}, m.ended_at AT TIME ZONE {PlayerTrendTimeZone}) AS bucket,
                       count(*) AS count
                FROM hero_chess.game_match m CROSS JOIN bounds b
                WHERE m.status = 'completed' AND m.ended_at >= b.start_at AND m.ended_at < b.end_at
                    AND EXISTS (
                        SELECT 1 FROM hero_chess.match_participant p
                        JOIN hero_chess.user_account u ON u.id = p.player_id AND u.role = 'player' AND NOT u.is_guest
                        WHERE p.match_id = m.id AND p.participant_type = 'human'
                    )
                GROUP BY 1
            ), spending AS (
                SELECT date_trunc({grain}, c.created_at AT TIME ZONE {PlayerTrendTimeZone}) AS bucket,
                       sum(-c.amount::numeric) AS spent
                FROM hero_chess.coin_transaction c
                JOIN hero_chess.user_account u ON u.id = c.player_id AND u.role = 'player' AND NOT u.is_guest
                CROSS JOIN bounds b
                WHERE c.created_at >= b.start_at AND c.created_at < b.end_at AND c.amount < 0
                    AND c.kind IN ('hero_purchase', 'cosmetic_purchase', 'board_cosmetic_purchase', 'piece_cosmetic_purchase')
                GROUP BY 1
            )
            SELECT to_char(g.bucket, {datePattern}) AS "Date",
                CASE WHEN (g.bucket + {step}::interval) AT TIME ZONE {PlayerTrendTimeZone} <= {trackedFrom}
                    THEN NULL ELSE COALESCE(l.count, 0) END AS "Logins",
                COALESCE(r.count, 0) AS "NewPlayers", COALESCE(m.count, 0) AS "Matches",
                COALESCE(s.spent, 0)::text AS "CoinSpent"
            FROM generate_series({start}::timestamp, {end}::timestamp - interval '1 hour', {step}::interval) AS g(bucket)
            LEFT JOIN registrations r USING (bucket)
            LEFT JOIN logins l USING (bucket)
            LEFT JOIN completed m USING (bucket)
            LEFT JOIN spending s USING (bucket)
            WHERE g.bucket <= date_trunc({grain}, {now} AT TIME ZONE {PlayerTrendTimeZone})
            ORDER BY g.bucket
            """).ToListAsync(ct);

        // ponytail: Expand snapshots only inside the selected period; introduce indexed appearance facts if yearly volume outgrows this read.
        var favorite = await db.Database.SqlQuery<AdminPlayerFavoriteHeroDto>($"""
            WITH picks AS (
                SELECT DISTINCT p.match_id, p.side, lower(piece.value->>'heroId') AS hero_id
                FROM hero_chess.game_match m
                JOIN hero_chess.match_participant p ON p.match_id = m.id AND p.participant_type = 'human'
                JOIN hero_chess.user_account u ON u.id = p.player_id AND u.role = 'player' AND NOT u.is_guest
                CROSS JOIN LATERAL jsonb_array_elements(
                    CASE WHEN jsonb_typeof(p.lineup_snapshot->'pieces') = 'array'
                         THEN p.lineup_snapshot->'pieces' ELSE '[]'::jsonb END
                ) AS piece(value)
                WHERE m.status = 'completed'
                    AND m.ended_at >= ({start}::timestamp AT TIME ZONE {PlayerTrendTimeZone})
                    AND m.ended_at < ({end}::timestamp AT TIME ZONE {PlayerTrendTimeZone})
            )
            SELECT h.id AS "HeroId", h.name AS "HeroName", h.class_code AS "ClassCode", count(*) AS "Picks"
            FROM picks p JOIN hero_chess.hero h ON h.id::text = p.hero_id
            WHERE NOT h.is_test_fixture AND h.code NOT LIKE 'dev-%' AND h.class_code <> 'SOLDIER'
            GROUP BY h.id, h.name, h.class_code
            ORDER BY count(*) DESC, h.name, h.id
            LIMIT 10
            """).ToListAsync(ct);

        return new(PlayerTrendTimeZone, period, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), trackedFrom, points, favorite);
    }
}
