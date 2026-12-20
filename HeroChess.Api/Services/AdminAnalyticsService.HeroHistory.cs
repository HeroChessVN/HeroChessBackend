using System.Text.Json;
using HeroChess.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public sealed partial class AdminAnalyticsService
{
    public sealed record HistoryPiece(Guid Id, string Name, int Count, bool CanViewHistory);
    public sealed record HistorySide(string Side, Guid? PlayerId, string? DisplayName, string? Uid, HistoryPiece[] Pieces, string[] Skills);
    public sealed record HistoryGame(Guid Id, string Mode, DateTimeOffset? EndedAt, string? Result, string? FirstSide, HistorySide[] Sides);
    public sealed record HeroHistory(string? HeroName, string? PlayerName, string? PlayerUid, int Total, int Wins, int Losses, int Draws, int Page, int PageSize, HistoryGame[] Items);

    public Task<HeroHistory> HeroHistoryAsync(Guid heroId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome = null, string? player = null, bool excludeMirrors = false) =>
        MatchHistoryAsync(heroId, null, from, to, page, ct, outcome, player, excludeMirrors, "ranked");

    public Task<HeroHistory> PlayerHistoryAsync(Guid playerId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome = null, string? mode = null) =>
        MatchHistoryAsync(null, playerId, from, to, page, ct, outcome, null, false, mode);

    public Task<HeroHistory> RankedHistoryAsync(DateTimeOffset? from, DateTimeOffset? to, int page,
        CancellationToken ct, bool firstMove = false, string? outcome = null) =>
        MatchHistoryAsync(null, null, from, to, page, ct, firstMove ? outcome : null, null, false, "ranked", firstMove);

    private async Task<HeroHistory> MatchHistoryAsync(Guid? heroId, Guid? playerId, DateTimeOffset? from, DateTimeOffset? to,
        int page, CancellationToken ct, string? outcome, string? player, bool excludeMirrors, string? mode, bool firstMove = false)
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
            var piece = JsonSerializer.Serialize(new { pieces = new[] { new { heroId } } });
            picks = picks.Where(p => EF.Functions.JsonContains(p.LineupSnapshot, piece));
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
        var allRanked = !heroId.HasValue && !playerId.HasValue && !firstMove;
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
        if (summary == null) return new(name, playerName, playerUid, 0, 0, 0, 0, 1, size, []);
        var total = summary.Total;
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)size)));
        var matches = await query.OrderByDescending(m => m.EndedAt).ThenBy(m => m.Id)
            .Skip((page - 1) * size).Take(size).Select(m => new { m.Id, m.Mode, m.EndedAt, m.Result }).ToListAsync(ct);
        if (matches.Count == 0) return new(name, playerName, playerUid, total, summary.Wins, summary.Losses, summary.Draws, page, size, []);
        var ids = matches.Select(m => m.Id).ToArray();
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
        var labels = await db.TeamSkills.Where(s => skills.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return new(name, playerName, playerUid, total, summary.Wins, summary.Losses, summary.Draws, page, size, matches.Select(m => new HistoryGame(m.Id, m.Mode, m.EndedAt, m.Result, firstSides?.GetValueOrDefault(m.Id),
            lineups.Where(p => p.MatchId == m.Id).OrderByDescending(p => p.Side == "red")
                .Select(p => new HistorySide(p.Side, p.PlayerId, p.DisplayName, p.Uid,
                    p.Heroes.GroupBy(id => id).Select(g => new HistoryPiece(g.Key,
                        entries.GetValueOrDefault(g.Key)?.Name ?? "Chưa rõ tướng", g.Count(),
                        entries.GetValueOrDefault(g.Key)?.CanViewHistory ?? false)).ToArray(),
                    p.Skills.Select(id => labels.GetValueOrDefault(id, "Chưa rõ kỹ năng")).ToArray()))
                .ToArray())).ToArray());
    }
}
