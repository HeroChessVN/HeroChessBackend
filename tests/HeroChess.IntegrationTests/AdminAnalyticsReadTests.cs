using System.Data.Common;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class AdminAnalyticsReadTests(HeroChessFactory factory) : IClassFixture<HeroChessFactory>
{
    private sealed class Reads : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        { Count++; return ValueTask.FromResult(result); }
    }

    [Theory]
    [InlineData("ranked")]
    [InlineData("bot")]
    public async Task Analytics_batches_reads_filters_dev_and_soldiers_and_honors_dates(string mode)
    {
        _ = factory.Services; // Bootstrap the isolated test database.
        var reads = new Reads();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("HERO_CHESS_TEST_DB")).AddInterceptors(reads).Options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var rule = await db.Rulesets.SingleAsync(x => x.IsActive);
        var hero = await db.Heroes.FirstAsync(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode != "SOLDIER");
        var soldier = await db.Heroes.FirstAsync(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode == "SOLDIER");
        // The purchase fixture deliberately has is_test_fixture=false: prefix filtering must still catch it.
        var dev = await db.Heroes.SingleAsync(x => x.Code == "dev-shop-soldier");
        var shield = await db.TeamSkills.SingleAsync(x => x.Code == "khien");
        var red = new Player { DisplayName = "Analytics red" };
        var black = new Player { DisplayName = "Analytics black" };
        db.Players.AddRange(red, black); await db.SaveChangesAsync();
        var start = new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 8; i++)
        {
            var match = new GameMatch { Id = Guid.NewGuid(), Mode = mode, Status = "completed", RulesetId = rule.Id,
                CreatedAt = start, StartedAt = start, EndedAt = start.AddMinutes(2), Result = "red_win", EndReason = "checkmate" };
            db.Matches.Add(match);
            foreach (var side in new[] { "red", "black" })
                db.MatchParticipants.Add(new MatchParticipant { MatchId = match.Id, Side = side,
                    PlayerId = mode == "bot" && side == "black" ? null : side == "red" ? red.Id : black.Id,
                    ParticipantType = mode == "bot" && side == "black" ? "bot" : "human",
                    BotConfig = mode == "bot" && side == "black" ? JsonDocument.Parse("{}") : null,
                    LineupSnapshot = JsonSerializer.SerializeToDocument(new { pieces = new[] {
                        new { heroId = hero.Id.ToString() }, new { heroId = hero.Id.ToString() },
                        new { heroId = soldier.Id.ToString() }, new { heroId = dev.Id.ToString() }, new { heroId = "bad-old-id" }
                    }, skills = new[] { new { slotNo = 1, skillId = shield.Id } } }) });
            await db.SaveChangesAsync(); // Actor-side FK requires participants to exist before the action.
            db.MatchActions.Add(new MatchAction { Id = Guid.NewGuid(), MatchId = match.Id, CommandId = Guid.NewGuid(),
                SequenceNo = 1, ActorSide = "red", Kind = "team_skill", RequestPayload = JsonDocument.Parse("{\"type\":\"team_skill\",\"slot\":1}"),
                ReceivedAt = start, CommittedAt = start });
        }
        await db.SaveChangesAsync();
        var service = new AdminAnalyticsService(db, TimeProvider.System);
        reads.Count = 0;
        var balance = await service.BalanceAsync(mode, start, start.AddDays(1), default);
        Assert.InRange(reads.Count, 1, 8); // Old per-side/per-match queries exceed this even with eight matches.
        Assert.Equal(8, balance.MatchCount);
        var row = Assert.Single(balance.Heroes);
        Assert.Equal(hero.Id, row.HeroId);
        Assert.Equal(16, row.Picks); // One hero presence per side, not duplicate snapshot slots.
        Assert.Equal(100d, row.PickRate);
        Assert.Equal(8, Assert.Single(balance.Skills).Uses);
        Assert.Equal(16, Assert.Single(balance.Skills).Matches);
        var empty = await service.BalanceAsync(mode, start.AddDays(2), null, default);
        Assert.Equal(0, empty.MatchCount); Assert.Empty(empty.Heroes);
        var stats = await service.StatsAsync(default, start, start.AddDays(1));
        Assert.Equal(8, stats.TotalMatches);
        Assert.Equal(await db.Heroes.CountAsync(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode != "SOLDIER"), stats.TotalHeroes);
        await Assert.ThrowsAsync<ApiException>(() => service.BalanceAsync(mode, start.AddDays(1), start, default));
        if (mode == "bot")
        {
            var bots = await service.BotAnalyticsAsync(start, start.AddDays(1), default);
            Assert.Equal(8, bots.BotMatches); Assert.Equal(8, bots.PlayerWins);
            Assert.Equal("unknown", Assert.Single(bots.ByDifficulty).Difficulty);
        }
        var catalog = new AdminCatalogService(db, new AdminAuditWriter(db, TimeProvider.System), new HeroChess.Rules.Skills.CommandSkillRegistry());
        Assert.Empty((await catalog.ListHeroesAsync("dev-", null, null, null, null, null, 200, default)).Items);
        var shop = new AdminShopService(db, new AdminAuditWriter(db, TimeProvider.System), catalog);
        Assert.Empty((await shop.ListAsync("dev-", null, null, 200, default)).Items);
    }
}
