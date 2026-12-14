using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>BR-ABU-01..05. Đối chiếu theo tài khoản, kể cả khi đổi màu. Chỉ ghi nhận để Admin xem xét.</summary>
internal static class RankedFairPlay
{
    private const int ShortGame = 6;
    private const int Threshold = 3;

    private static IQueryable<GameMatch> Recent(AppDbContext db, Guid player, DateTimeOffset end) =>
        db.Matches.Where(m => m.Mode == "ranked" && m.Status == "completed" && m.StartedAt != null
            && m.EndedAt > end.AddHours(-24) && m.EndedAt <= end && m.Participants.Any(p => p.PlayerId == player));

    public static Task<Guid[]> RepeatOpponentsAsync(AppDbContext db, Guid player, DateTimeOffset now, CancellationToken ct) =>
        Recent(db, player, now).SelectMany(m => m.Participants)
            .Where(p => p.PlayerId != null && p.PlayerId != player)
            .GroupBy(p => p.PlayerId!.Value).Where(g => g.Count() >= 2).Select(g => g.Key).ToArrayAsync(ct);

    public static async Task RecordAsync(AppDbContext db, GameMatch match, CancellationToken ct)
    {
        if (match.EndedAt is not { } end || match.Result is not ("red_win" or "black_win" or "draw")) return;
        var red = match.Participants.Single(p => p.Side == "red");
        var black = match.Participants.Single(p => p.Side == "black");
        if (red.PlayerId is not Guid a || black.PlayerId is not Guid b) return;
        var actions = await db.MatchStates.Where(s => s.MatchId == match.Id).Select(s => (int?)s.CountedActions).SingleOrDefaultAsync(ct);
        if (actions is null or > ShortGame) return;
        Guid? winner = match.Result == "draw" ? null : match.Result == "red_win" ? a : b;
        var games = Recent(db, a, end).Where(m => m.Id != match.Id && m.Participants.Any(p => p.PlayerId == b)
            && m.State != null && m.State.CountedActions <= ShortGame);
        games = winner is null ? games.Where(m => m.Result == "draw")
            : games.Where(m => m.Participants.Any(p => p.PlayerId == winner && m.Result == p.Side + "_win"));
        var previous = await games.OrderByDescending(m => m.EndedAt).ThenBy(m => m.Id)
            .Select(m => m.Id).Take(Threshold - 1).ToListAsync(ct);
        if (previous.Count < Threshold - 1) return;

        // Lưu một lần trên bản ghi bên đỏ, kể cả khi bên đen thắng. Không quy trách nhiệm cho bên đỏ.
        var stats = GameJson.Read<Dictionary<string, JsonElement>>(red.Stats);
        stats["fairPlay"] = GameJson.Element(new AdminFairPlayDto(winner, actions.Value, previous));
        red.Stats = GameJson.Document(stats);
    }
}
