using System.Net.Http.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ranked_review_tracks_accounts_across_colors_and_ignores_old_or_long_games(bool draws)
    {
        var first = await CreatePlayerWithLineup();
        var second = await CreatePlayerWithLineup();
        async Task<Guid> Id(HttpClient client) => (await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!.PlayerId!.Value;
        var a = await Id(first.Client);
        var b = await Id(second.Client);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settlement = scope.ServiceProvider.GetRequiredService<SettlementService>();
        var admin = scope.ServiceProvider.GetRequiredService<AdminMatchService>();
        var rules = await db.Rulesets.SingleAsync(r => r.IsActive);
        var now = DateTimeOffset.UtcNow;
        async Task<Guid> Finish(int minutesAgo, int actions, bool swap)
        {
            var end = now.AddMinutes(-minutesAgo);
            var match = new GameMatch
            {
                Id = Guid.NewGuid(), Mode = "ranked", RulesetId = rules.Id, Status = "completed",
                CreatedAt = end.AddMinutes(-2), StartedAt = end.AddMinutes(-1), EndedAt = end,
                Result = draws ? "draw" : swap ? "black_win" : "red_win", EndReason = draws ? "draw" : "resign",
                Participants = [new() { Side = "red", PlayerId = swap ? b : a }, new() { Side = "black", PlayerId = swap ? a : b }],
                State = new() { CountedActions = actions, UpdatedAt = end }
            };
            db.Matches.Add(match);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await settlement.SettleAsync(match.Id, default);
            db.ChangeTracker.Clear();
            return match.Id;
        }

        await Finish(1500, 1, false);
        await Finish(30, 7, false);
        var one = await Finish(20, 6, true);
        var two = await Finish(10, 0, false);
        var three = await Finish(0, 6, true);
        await settlement.SettleAsync(three, default);
        var flagged = await admin.ListAsync(null, null, null, null, a, null, 50, default, flaggedOnly: true);
        var row = Assert.Single(flagged.Items);
        Assert.Equal(three, row.Id);
        Assert.Equal(draws ? (Guid?)null : a, row.FairPlay!.WinnerId);
        Assert.Equal(new[] { two, one }, row.FairPlay.PreviousMatchIds);
        Assert.Equal(5, (await db.Ratings.SingleAsync(r => r.PlayerId == a)).GamesPlayed);
        Assert.All(row.Sides, s => Assert.NotNull(s.EloAfter));

        // Hai người chờ lệch nhau 2 cửa sổ Elo, người đến sau có thể gặp cả hai.
        var third = await CreatePlayerWithLineup();
        var c = await Id(third.Client);
        var release = await db.GameReleases.SingleOrDefaultAsync(r => r.RulesetId == rules.Id && r.Status == "published");
        var window = release is null ? scope.ServiceProvider.GetRequiredService<IOptions<MatchmakingOptions>>().Value.EloWindow
            : GameJson.Read<GameplayConfiguration>(release.RuntimeConfig).EloWindow;
        foreach (var rating in await db.Ratings.Where(r => r.PlayerId == a || r.PlayerId == b || r.PlayerId == c).ToListAsync())
            rating.Elo = 2000 + (rating.PlayerId == b ? -window : rating.PlayerId == c ? window : 0);
        await db.SaveChangesAsync();
        var queue = scope.ServiceProvider.GetRequiredService<MatchmakingService>();
        var old = await queue.CreateAsync(b, "ranked", default);
        var fresh = await queue.CreateAsync(c, "ranked", default);
        var joined = await queue.CreateAsync(a, "ranked", default);
        Assert.NotNull(joined.MatchId);
        Assert.Equal(joined.MatchId, queue.Get(c, fresh.TicketId).MatchId);
        Assert.Equal("waiting", queue.Get(b, old.TicketId).Status);
        queue.Cancel(b, old.TicketId);
    }
}
