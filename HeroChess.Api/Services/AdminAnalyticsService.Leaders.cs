using HeroChess.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public sealed record Leader(Guid EntityId, string Metric, string Label, string? Uid, string? PreviousScore, string Score, long Rank, long Total, long Tied, double? Ratio, long? Wins, long? Played);

    public async Task<List<Leader>> LeadersAsync(string? metric, int page, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        ValidateRange(from, to);
        if (page < 1 || metric is not (null or "bought" or "revenue" or "online" or "picks" or "heroWins" or "played" or "wins" or "logins"
            or "winRate" or "heroLosses" or "leastPicks"))
            throw new ApiException(400, "INVALID_RANKING", "Invalid ranking or page.");
        var start = from?.ToUniversalTime() ?? DateTimeOffset.MinValue;
        var end = to?.ToUniversalTime() ?? clock.GetUtcNow();
        var filter = metric ?? "";
        var offset = metric == null ? 0L : (page - 1L) * 10;
        var limit = metric == null ? 1 : 10;
        // Compare the two leading scores, even if the leader changed. Detail pages only need the current period.
        var duration = end - start;
        var since = metric == null && from.HasValue && duration > TimeSpan.Zero && duration <= start - DateTimeOffset.MinValue
            ? start - duration : start;
        return await db.Database.SqlQuery<Leader>($"""
            WITH sales AS (
                SELECT c.created_at < {start} AS prior, h.id, h.name, count(*) AS bought, sum(-c.amount::numeric) AS revenue
                FROM hero_chess.coin_transaction c JOIN hero_chess.hero h ON h.id = c.hero_id
                JOIN hero_chess.user_account u ON u.id = c.player_id AND u.role = 'player' AND NOT u.is_guest
                WHERE c.kind = 'hero_purchase' AND c.created_at >= {since} AND c.created_at < {end}
                  AND NOT h.is_test_fixture AND h.code NOT LIKE 'dev-%' AND h.class_code <> 'SOLDIER'
                GROUP BY prior, h.id, h.name
            ), sides AS (
                SELECT m.ended_at < {start} AS prior, p.player_id, u.display_name, u.uid, p.lineup_snapshot, m.result = p.side || '_win' AS won,
                       m.result = CASE p.side WHEN 'red' THEN 'black_win' WHEN 'black' THEN 'red_win' END AS lost
                FROM hero_chess.game_match m JOIN hero_chess.match_participant p ON p.match_id = m.id
                JOIN hero_chess.user_account u ON u.id = p.player_id AND u.role = 'player' AND NOT u.is_guest
                WHERE m.status = 'completed' AND p.participant_type = 'human' AND m.ended_at >= {since} AND m.ended_at <= {end}
            ), heroes AS (
                SELECT s.prior, h.id, h.name, count(*) AS picks, count(*) FILTER (WHERE s.won) AS wins,
                       count(*) FILTER (WHERE s.lost) AS losses
                FROM sides s CROSS JOIN LATERAL (
                    SELECT DISTINCT lower(piece->>'heroId') AS hero_id
                    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(s.lineup_snapshot->'pieces') = 'array'
                        THEN s.lineup_snapshot->'pieces' ELSE '[]'::jsonb END) piece
                ) pick JOIN hero_chess.hero h ON h.id::text = pick.hero_id
                WHERE NOT h.is_test_fixture AND h.code NOT LIKE 'dev-%' AND h.class_code <> 'SOLDIER'
                GROUP BY prior, h.id, h.name
            ), players AS (
                SELECT prior, player_id, display_name, uid, count(*) AS played, count(*) FILTER (WHERE won) AS wins
                FROM sides GROUP BY prior, player_id, display_name, uid
            ), scores(metric, prior, id, label, uid, score) AS (
                SELECT 'bought', prior, id, name, NULL::text, bought FROM sales UNION ALL
                SELECT 'revenue', prior, id, name, NULL::text, revenue FROM sales UNION ALL
                SELECT 'picks', prior, id, name, NULL::text, picks FROM heroes UNION ALL
                SELECT 'heroWins', prior, id, name, NULL::text, wins FROM heroes UNION ALL
                SELECT 'heroLosses', prior, id, name, NULL::text, losses FROM heroes UNION ALL
                SELECT 'leastPicks', periods.prior, h.id, h.name, NULL::text, coalesce(a.picks, 0)
                FROM (SELECT DISTINCT prior FROM heroes) periods
                CROSS JOIN hero_chess.hero h
                LEFT JOIN heroes a ON a.id = h.id AND a.prior = periods.prior
                WHERE h.is_enabled AND NOT h.is_test_fixture AND h.code NOT LIKE 'dev-%' AND h.class_code <> 'SOLDIER'
                UNION ALL
                SELECT 'winRate', prior, player_id, display_name, uid, 100.0 * wins / played FROM players WHERE played >= 5 UNION ALL
                SELECT 'played', prior, player_id, display_name, uid, played FROM players UNION ALL
                SELECT 'wins', prior, player_id, display_name, uid, wins FROM players UNION ALL
                SELECT 'logins', e.occurred_at < {start}, u.id, u.display_name, u.uid, count(*)
                FROM hero_chess.player_login_event e JOIN hero_chess.user_account u ON u.id = e.player_id
                WHERE e.occurred_at >= {since} AND e.occurred_at < {end} AND NOT u.is_guest
                GROUP BY 2, u.id, u.display_name, u.uid UNION ALL
                SELECT 'online', o.disconnected_at < {start}, u.id, u.display_name, u.uid, floor(max(extract(epoch FROM disconnected_at - connected_at)))
                FROM hero_chess.player_online_session o JOIN hero_chess.user_account u ON u.id = o.player_id
                WHERE o.disconnected_at >= {since} AND o.disconnected_at < {end} AND NOT u.is_guest
                GROUP BY 2, u.id, u.display_name, u.uid
            ), previous AS (
                SELECT metric, CASE WHEN metric = 'leastPicks' THEN min(score) ELSE max(score) END AS best
                FROM scores WHERE prior GROUP BY metric
            ), current_scores AS (
                SELECT *, CASE WHEN metric = 'leastPicks' THEN -score ELSE score END AS sort_score
                FROM scores WHERE NOT prior AND (score > 0 OR metric IN ('leastPicks', 'winRate')) AND ({filter} = '' OR metric = {filter})
            ), ranked AS (
                SELECT *, rank() OVER (PARTITION BY metric ORDER BY sort_score DESC) AS place,
                    row_number() OVER (PARTITION BY metric ORDER BY sort_score DESC, label, id) AS pos,
                    count(*) OVER (PARTITION BY metric) AS total,
                    sum(score) OVER (PARTITION BY metric) AS volume,
                    count(*) OVER (PARTITION BY metric, score) AS tied
                FROM current_scores
            )
            SELECT ranked.id AS "EntityId", metric AS "Metric", label AS "Label", ranked.uid AS "Uid", best::text AS "PreviousScore", score::text AS "Score", place AS "Rank", total AS "Total", tied AS "Tied",
                (100.0 * score / nullif(CASE
                    WHEN metric = 'wins' THEN p.played
                    WHEN metric IN ('heroWins','heroLosses') THEN (SELECT picks FROM heroes h WHERE NOT h.prior AND h.id = ranked.id)
                    WHEN metric IN ('picks','leastPicks') THEN (SELECT count(*) FROM sides WHERE NOT prior)
                    WHEN metric IN ('bought','revenue','played','logins') THEN volume
                END, 0))::float8 AS "Ratio", p.wins AS "Wins", p.played AS "Played"
            FROM ranked LEFT JOIN previous USING (metric)
            LEFT JOIN players p ON metric IN ('wins', 'winRate') AND NOT p.prior AND p.player_id = ranked.id
            WHERE pos > {offset} AND pos <= {offset + limit} ORDER BY metric, pos
            """).ToListAsync(ct);
    }
}
