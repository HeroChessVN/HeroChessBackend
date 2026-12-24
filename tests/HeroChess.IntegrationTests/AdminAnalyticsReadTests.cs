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
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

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
        var start = new DateTimeOffset(2100, 1, 1, 16, 59, 0, TimeSpan.Zero);
        var red = new Player { DisplayName = "Analytics red", CreatedAt = start };
        var black = new Player { DisplayName = "Analytics black", CreatedAt = start.AddMinutes(1) };
        db.Players.AddRange(red, black); await db.SaveChangesAsync();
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
        var balance = await service.BalanceAsync(mode, start, start.AddDays(1), default, includeHeroTrend: true, includeTeamTrend: true);
        Assert.InRange(reads.Count, 1, 8); // Old per-side/per-match queries exceed this even with eight matches.
        Assert.Equal(8, balance.MatchCount);
        var row = Assert.Single(balance.Heroes);
        Assert.Equal(hero.Id, row.HeroId);
        Assert.Equal(16, row.Picks); // One hero presence per side, not duplicate snapshot slots.
        Assert.Equal(100d, row.PickRate);
        Assert.Equal(mode == "bot" ? 1 : 2, row.PlayerCount);
        Assert.Equal(0, row.ExclusiveMatches);
        if (mode == "ranked")
        {
            var teamsDay = Assert.Single(balance.TeamTrend!);
            Assert.Equal(("2100-01-02", 16), (teamsDay.Day, teamsDay.Lineups));
            var carriedSkill = teamsDay.Equipped[shield.Id];
            var usedSkill = teamsDay.Activated[shield.Id];
            Assert.Equal((16, 8), (carriedSkill.Uses, carriedSkill.Wins));
            Assert.Equal((8, 8), (usedSkill.Uses, usedSkill.Wins));
            foreach (var faction in balance.Factions)
                Assert.Equal((faction.Matches, faction.Wins), (teamsDay.Factions[faction.FactionCode].Uses, teamsDay.Factions[faction.FactionCode].Wins));
            var dayCounts = Assert.Single(balance.HeroTrend!);
            Assert.Equal(("2100-01-02", 16), (dayCounts.Day, dayCounts.Lineups));
            var counts = dayCounts.Heroes[hero.Id];
            Assert.Equal((16, 0, 0), (counts.Picks, counts.ExclusiveMatches, counts.ExclusiveWins));
        }
        else Assert.Null(balance.HeroTrend);
        Assert.Equal(0, row.ExclusiveWins);
        var activated = await service.TeamHistoryAsync(null, shield.Id, false, start, start.AddDays(1), 2, default);
        Assert.Equal(mode == "ranked" ? 8 : 0, activated.Total);
        Assert.Equal(mode == "ranked" ? 3 : 0, activated.Items.Length);
        Assert.Equal(activated.Total, activated.Wins);
        if (mode == "ranked")
        {
            var usedDay = Assert.Single(activated.Trend!);
            Assert.Equal((16, 8, 8, 8), (usedDay.Lineups, usedDay.Picks, usedDay.Wins, usedDay.Decided));
            var equipped = await service.TeamHistoryAsync(null, shield.Id, true, start, start.AddDays(1), 1, default);
            var equippedDay = Assert.Single(equipped.Trend!);
            Assert.Equal(equipped.Total, equippedDay.Matches);
            Assert.Equal(equipped.Draws, equippedDay.Draws);
            Assert.Equal((16, 16, 0, 0), (equippedDay.Lineups, equippedDay.Picks, equippedDay.Wins, equippedDay.Decided));
            var excluded = await service.TeamHistoryAsync(null, shield.Id, true, start, start.AddDays(1), 1, default, excludeMirrors: true);
            Assert.Empty(excluded.Trend!);
            var filtered = await service.TeamHistoryAsync(null, shield.Id, false, start, start.AddDays(1), 1, default, "loss", black.Uid);
            var filteredDay = Assert.Single(filtered.Trend!);
            Assert.Equal((8, 0, 0), (filteredDay.Lineups, filteredDay.Picks, filteredDay.Decided));
        }
        else Assert.Empty(activated.Trend!);
        Assert.All(activated.Items, item => Assert.Equal("red", Assert.Single(item.Sides, side => side.MatchesSubject).Side));
        var carried = await service.TeamHistoryAsync(null, shield.Id, true, start, start.AddDays(1), 1, default, "loss", black.Uid);
        Assert.Equal(mode == "ranked" ? 8 : 0, carried.Losses);
        Assert.Equal(0, (await service.TeamHistoryAsync(null, shield.Id, false, start, start.AddDays(1), 1, default, player: black.Uid)).Total);
        Assert.Equal(0, (await service.TeamHistoryAsync(null, shield.Id, true, start, start.AddDays(1), 1, default, excludeMirrors: true)).Total);
        foreach (var f in balance.Factions)
        {
            var teams = await service.TeamHistoryAsync(f.FactionCode, null, false, start, start.AddDays(1), 1, default);
            Assert.Equal(mode == "ranked" ? 8 : 0, teams.Total);
            if (mode == "ranked")
            {
                var factionDay = Assert.Single(teams.Trend!);
                Assert.Equal((16, 16, 0), (factionDay.Lineups, factionDay.Picks, factionDay.Decided));
                var redWins = await service.TeamHistoryAsync(f.FactionCode, null, false, start, start.AddDays(1), 1, default, "win", red.Uid);
                var redDay = Assert.Single(redWins.Trend!);
                Assert.Equal((8, 8, 8, 8), (redDay.Lineups, redDay.Picks, redDay.Wins, redDay.Decided));
            }
            Assert.All(teams.Items, item => Assert.All(item.Sides, side => Assert.True(side.MatchesSubject)));
        }
        var matchList = await new AdminMatchService(db).ListAsync(mode, "completed", start, start.AddDays(1), null, null, 1, default);
        Assert.Equal(matchList.Total, matchList.Trend!.Sum(day => day.Matches));
        Assert.Single(matchList.Items);
        var botGames = await service.BotHistoryAsync(start, start.AddDays(1), 2, default);
        Assert.Equal(mode == "bot" ? 8 : 0, botGames.Total);
        Assert.Equal(botGames.Total, botGames.BotTrend!.Sum(day => day.Matches));
        Assert.Equal(botGames.Total, botGames.BotTrend!.Sum(day => day.Wins));
        Assert.Equal(botGames.Draws, botGames.BotTrend!.Sum(day => day.Draws));
        Assert.All(botGames.Items, item => Assert.InRange(item.CreatedAt, start, start.AddDays(1)));
        Assert.Null(botGames.RankedTrend);
        if (mode == "bot")
        {
            Assert.Equal(3, botGames.Items.Length);
            var selected = await service.BotHistoryAsync(start, start.AddDays(1), 1, default, "win", red.Uid, "unknown");
            Assert.Equal(8, Assert.Single(selected.BotTrend!).Decided);
            Assert.Empty((await service.BotHistoryAsync(start, start.AddDays(1), 1, default, "loss")).BotTrend!);
            Assert.Empty((await service.BotHistoryAsync(start, start.AddDays(1), 1, default, player: black.Uid)).BotTrend!);
            Assert.Empty((await service.BotHistoryAsync(start, start.AddDays(1), 1, default, difficulty: "hard")).BotTrend!);
        }
        var ranked = await service.RankedHistoryAsync(start, start.AddDays(1), 2, default);
        Assert.Equal(mode == "ranked" ? 8 : 0, ranked.Total);
        Assert.Equal(mode == "ranked" ? 3 : 0, ranked.Items.Length);
        var opening = await service.RankedHistoryAsync(start, start.AddDays(1), 1, default, true);
        Assert.Equal(balance.FirstMoveAdvantage.SampleSize, opening.Total);
        Assert.Equal(opening.Total, opening.Wins);
        Assert.Equal(ranked.Total, ranked.RankedTrend!.Sum(day => day.Matches));
        Assert.Equal(opening.Total, ranked.RankedTrend!.Sum(day => day.Decided));
        Assert.Equal(opening.Wins, ranked.RankedTrend!.Sum(day => day.Wins));
        Assert.Equal(opening.RankedTrend!.Sum(day => day.Wins), opening.Wins);
        Assert.Empty((await service.RankedHistoryAsync(start, start.AddDays(1), 1, default, true, "loss")).RankedTrend!);
        Assert.Null(ranked.PlayerTrend);
        if (mode == "ranked")
        {
            var rankedDay = Assert.Single(ranked.RankedTrend!);
            Assert.Equal(new DateOnly(2100, 1, 2), rankedDay.Day);
            var won = await service.RankedHistoryAsync(start, start.AddDays(1), 2, default, true, "win");
            Assert.Equal(rankedDay, Assert.Single(won.RankedTrend!));
        }
        Assert.All(opening.Items, game => Assert.Equal("red", game.FirstSide));
        Assert.Equal(0, (await service.RankedHistoryAsync(start, start.AddDays(1), 1, default, true, "loss")).Total);
        var personal = await service.PlayerHistoryAsync(red.Id, start, start.AddDays(1), 2, default);
        Assert.Equal((8, 8, 0, 3), (personal.Total, personal.Wins, personal.Losses, personal.Items.Length));
        var comparison = await service.PlayerComparisonAsync(start, start.AddDays(1), mode, null, default);
        Assert.Equal(mode == "bot" ? 1 : 2, comparison.Length);
        var comparedWinner = comparison.Single(p => p.Id == red.Id);
        Assert.Equal(personal.PlayerTrend!, comparedWinner.Days);
        Assert.Equal((red.Uid, 8), (comparedWinner.Uid, comparedWinner.Matches));
        var comparedLosses = await service.PlayerComparisonAsync(start, start.AddDays(1), mode, "loss", default);
        if (mode == "bot") Assert.Empty(comparedLosses);
        else
        {
            Assert.Equal(black.Id, Assert.Single(comparedLosses).Id);
            Assert.Equal(0, Assert.Single(comparedLosses[0].Days).Wins);
        }
        Assert.Empty(await service.PlayerComparisonAsync(start, start.AddMinutes(1), mode, null, default));
        var playerDay = Assert.Single(personal.PlayerTrend!);
        Assert.Equal((new DateOnly(2100, 1, 2), 8, 8, 8), (playerDay.Day, playerDay.Matches, playerDay.Wins, playerDay.Decided));
        var filteredPlayer = await service.PlayerHistoryAsync(red.Id, start, start.AddDays(1), 1, default, "win", mode);
        Assert.Equal(playerDay, Assert.Single(filteredPlayer.PlayerTrend!));
        Assert.Empty((await service.PlayerHistoryAsync(red.Id, start, start.AddMinutes(1), 1, default)).PlayerTrend!);
        Assert.Equal(red.DisplayName, personal.PlayerName);
        Assert.Equal(red.Uid, personal.PlayerUid);
        Assert.All(personal.Items, game =>
        {
            Assert.Equal(mode, game.Mode);
            Assert.All(game.Sides, side =>
            {
                Assert.Equal(balance.Factions.Select(f => f.FactionCode).OrderBy(code => code),
                    side.Factions.Select(f => f.Code));
                var skill = Assert.Single(side.SkillDetails);
                Assert.Equal(shield.Id, skill.Id);
                Assert.True(skill.CanViewHistory);
                Assert.Equal(shield.Name, Assert.Single(side.Skills));
            });
            Assert.Equal(red.Id, game.Sides[0].PlayerId);
            Assert.Equal(mode == "bot" ? (Guid?)null : black.Id, game.Sides[1].PlayerId);
        });
        var noLoss = await service.PlayerHistoryAsync(red.Id, start, start.AddDays(1), 1, default, "loss");
        Assert.Equal(0, noLoss.Total);
        Assert.Empty(noLoss.PlayerTrend!);
        Assert.Equal(mode == "bot" ? 0 : 8, (await service.PlayerHistoryAsync(black.Id, start, start.AddDays(1), 1, default, "loss", "ranked")).Total);
        Assert.Equal(mode == "bot" ? 8 : 0, (await service.PlayerHistoryAsync(red.Id, start, start.AddDays(1), 1, default, "win", "bot")).Total);
        var history = await service.HeroHistoryAsync(hero.Id, start, start.AddDays(1), 1, default);
        Assert.Equal(mode == "ranked" ? 8 : 0, history.Total);
        if (mode == "ranked")
        {
            Task<AdminAnalyticsService.HeroHistory> Filter(string? outcome, string? player, bool exclude = false) =>
                service.HeroHistoryAsync(hero.Id, start, start.AddDays(1), 1, default, outcome, player, exclude);
            Assert.Equal(8, (await Filter("win", " ANALYTICS RED ")).Total);
            Assert.Equal(0, (await Filter("loss", red.Uid)).Total);
            Assert.Equal(8, (await Filter("loss", black.Uid)).Total);
            Assert.Equal(0, (await Filter("win", black.DisplayName)).Total);
            Assert.Equal(0, (await Filter("draw", null)).Total);
            Assert.Equal(0, (await Filter(null, null, true)).Total);
            Assert.Equal(0, (await Filter(null, "no-such-player")).Total);
            await Assert.ThrowsAsync<ApiException>(() => Filter("bad", null));
            var dayStats = Assert.Single(history.Trend!);
            Assert.Equal(new DateOnly(2100, 1, 2), dayStats.Day);
            Assert.Equal((16, 16, 0, 0), (dayStats.Lineups, dayStats.Picks, dayStats.Wins, dayStats.Decided));
            Assert.Empty((await Filter(null, null, true)).Trend!);
            var redStats = Assert.Single((await Filter("win", red.Uid)).Trend!);
            Assert.Equal((8, 8, 8, 8), (redStats.Lineups, redStats.Picks, redStats.Wins, redStats.Decided));
            var blackStats = Assert.Single((await Filter(null, black.Uid)).Trend!);
            Assert.Equal((8, 8, 0, 8), (blackStats.Lineups, blackStats.Picks, blackStats.Wins, blackStats.Decided));
            var absent = await db.Heroes.FirstAsync(h => h.Id != hero.Id && !h.IsTestFixture &&
                !h.Code.StartsWith("dev-") && h.ClassCode != "SOLDIER");
            var unused = await service.HeroHistoryAsync(absent.Id, start, start.AddDays(1), 1, default);
            var unusedDay = Assert.Single(unused.Trend!);
            Assert.Equal((16, 0, 0), (unusedDay.Lineups, unusedDay.Picks, unusedDay.Decided));
            Assert.Equal((0, 0, 0), (history.Wins, history.Losses, history.Draws));
            var wins = await Filter("win", null);
            Assert.Equal((8, 8, 0, 0), (wins.Total, wins.Wins, wins.Losses, wins.Draws));
            var losses = await Filter(null, black.Uid);
            Assert.Equal((8, 0, 8, 0), (losses.Total, losses.Wins, losses.Losses, losses.Draws));
            var pageTwo = await service.HeroHistoryAsync(hero.Id, start, start.AddDays(1), 2, default, "win");
            Assert.Equal(wins.Wins, pageTwo.Wins);
            Assert.Equal(wins.Trend, pageTwo.Trend);
            var next = await service.HeroHistoryAsync(hero.Id, start, start.AddDays(1), 2, default);
            Assert.Equal(5, history.Items.Length);
            Assert.Equal(3, next.Items.Length);
            Assert.Equal(8, history.Items.Concat(next.Items).Select(m => m.Id).Distinct().Count());
            Assert.All(history.Items, m =>
            {
                Assert.Equal(2, m.Sides.Length);
                Assert.Equal(red.DisplayName, m.Sides[0].DisplayName);
                Assert.Equal(black.DisplayName, m.Sides[1].DisplayName);
                Assert.All(m.Sides, side =>
                {
                    Assert.Equal(2, side.Pieces.Single(p => p.Id == hero.Id).Count);
                    Assert.Equal(hero.Id, Assert.Single(side.Pieces, p => p.CanViewHistory).Id);
                });
            });
        }
        Assert.Equal(8, Assert.Single(balance.Skills).Uses);
        Assert.Equal(16, Assert.Single(balance.Skills).Matches);
        var empty = await service.BalanceAsync(mode, start.AddDays(2), null, default);
        Assert.Equal(0, empty.MatchCount); Assert.Empty(empty.Heroes);
        var stats = await service.StatsAsync(default, start, start.AddDays(1));
        Assert.Equal(8, stats.TotalMatches);
        Assert.Equal(await db.Heroes.CountAsync(x => !x.IsTestFixture && !x.Code.StartsWith("dev-") && x.ClassCode != "SOLDIER"), stats.TotalHeroes);
        await Assert.ThrowsAsync<ApiException>(() => service.BalanceAsync(mode, start.AddDays(1), start, default));

        var trend = await service.PlayerTrendAsync(new DateOnly(2100, 1, 1), new DateOnly(2100, 1, 3), default);
        Assert.Equal("Asia/Ho_Chi_Minh", trend.TimeZone);
        Assert.Collection(trend.Days,
            day => { Assert.Equal("2100-01-01", day.Date); Assert.Equal(1, day.NewPlayers); Assert.Equal(0, day.PlayersWithCompletedMatches); },
            day => { Assert.Equal("2100-01-02", day.Date); Assert.Equal(1, day.NewPlayers); Assert.Equal(mode == "bot" ? 1 : 2, day.PlayersWithCompletedMatches); },
            day => { Assert.Equal("2100-01-03", day.Date); Assert.Equal(0, day.NewPlayers); Assert.Equal(0, day.PlayersWithCompletedMatches); });

        var detail = await service.HeroAnalyticsAsync(hero.Id, mode, start, start.AddDays(1), null, 3, default);
        Assert.Equal(8, detail.MatchCount);
        Assert.Equal(16, detail.Appearances);
        Assert.Equal(8, detail.Wins);
        Assert.Equal(8, detail.Losses);
        Assert.Equal(50d, detail.WinRate);
        Assert.Equal(16, Assert.Single(detail.CompanionSkills).Selections);
        Assert.Contains(detail.Situations, row => row.Dimension == "turnOrder" && row.Key == "first" && row.Wins == 8);
        Assert.Contains(detail.Situations, row => row.Dimension == "turnOrder" && row.Key == "second" && row.Losses == 8);
        Assert.Equal(3, detail.History.Count);
        Assert.All(detail.History, match => { Assert.Equal(2, match.Appearances.Count); Assert.Equal(120d, match.DurationSeconds); });
        Assert.NotNull(detail.NextCursor);
        var nextPage = await service.HeroAnalyticsAsync(hero.Id, mode, start, start.AddDays(1), detail.NextCursor, 100, default);
        Assert.Equal(5, nextPage.History.Count);
        Assert.Empty(nextPage.History.Select(x => x.MatchId).Intersect(detail.History.Select(x => x.MatchId)));
        Assert.Null(nextPage.NextCursor);
        Assert.Equal(detail.Appearances, nextPage.Appearances);
        await Assert.ThrowsAsync<ApiException>(() => service.HeroAnalyticsAsync(hero.Id, mode, start, start.AddDays(91), null, 20, default));

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hero_chess.player_login_event (player_id, occurred_at)
            VALUES ({red.Id}, {start}), ({red.Id}, {start.AddMinutes(1)}), ({red.Id}, {start.AddMinutes(2)})
            """);
        db.Wallets.Add(new PlayerWallet { PlayerId = red.Id, Balance = 750 });
        await db.SaveChangesAsync();
        db.CoinTransactions.AddRange(
            new CoinTransaction { PlayerId = red.Id, IdempotencyKey = Guid.NewGuid().ToString(), Kind = "hero_purchase",
                HeroId = hero.Id, Amount = -200, BalanceAfter = 800, CreatedAt = start.AddMinutes(2) },
            new CoinTransaction { PlayerId = red.Id, IdempotencyKey = Guid.NewGuid().ToString(), Kind = "admin_adjustment",
                Amount = -50, BalanceAfter = 750, CreatedAt = start.AddMinutes(3) });
        await db.SaveChangesAsync();
        var activityService = new AdminAnalyticsService(db, new FixedClock(start.AddDays(2)));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hero_chess.player_online_session (player_id, connected_at, disconnected_at)
            VALUES ({red.Id}, {start}, {start.AddSeconds(125)})
            """);
        var leaders = await activityService.LeadersAsync(null, 1, start, start.AddDays(1), default);
        Assert.Equal(mode == "bot" ? 10 : 11, leaders.Count);
        var rate = leaders.Single(x => x.Metric == "winRate");
        Assert.Equal(red.Uid, rate.Uid);
        Assert.Equal(8L, rate.Played);
        Assert.Equal(8L, rate.Wins);
        Assert.Equal(100d, double.Parse(rate.Score, System.Globalization.CultureInfo.InvariantCulture));
        var rates = await activityService.LeadersAsync("winRate", 1, start, start.AddDays(1), default);
        Assert.Equal(mode == "bot" ? 1 : 2, rates.Count);
        if (mode == "ranked")
        {
            Assert.Equal(black.Uid, rates[1].Uid);
            Assert.Equal(0L, rates[1].Wins);
            Assert.Equal("8", leaders.Single(x => x.Metric == "heroLosses").Score);
        }
        else Assert.DoesNotContain(leaders, x => x.Metric == "heroLosses");
        var least = leaders.Single(x => x.Metric == "leastPicks");
        Assert.Equal("0", least.Score);
        Assert.True(least.Tied > 1);
        var leastPage = await activityService.LeadersAsync("leastPicks", 1, start, start.AddDays(1), default);
        Assert.Equal(least.Label, leastPage[0].Label);
        Assert.All(leastPage, entry => Assert.Equal(1L, entry.Rank));
        var telemetry = await activityService.TelemetryAsync(7, default);
        Assert.Equal(14, telemetry.Count);
        var day = telemetry.Single(x => x.Day == new DateOnly(2100, 1, 2));
        Assert.Equal(8, day.Matches);
        Assert.Equal(mode == "bot" ? 1 : 2, day.Active);
        Assert.Equal(1, day.Sessions);
        Assert.Equal(125d, day.Seconds);
        var roster = await activityService.ActivePlayersAsync(day.Day, null, 1, default);
        Assert.Equal(day.Active, roster.Count);
        var activeRed = Assert.Single(roster, x => x.PlayerId == red.Id);
        Assert.Equal(8L, activeRed.Matches);
        Assert.Equal(2L, activeRed.Logins);
        Assert.Equal(125d, activeRed.Seconds);
        Assert.Equal(day.Active, activeRed.Total);
        Assert.Equal(red.Id, Assert.Single(await activityService.ActivePlayersAsync(day.Day, null, 1, default, "duration")).PlayerId);
        Assert.Empty(await activityService.ActivePlayersAsync(day.Day, null, 1, default, "retention"));
        var completed = await activityService.CompletedGamesAsync(day.Day, red.Uid, 1, default);
        Assert.Equal(day.Matches, completed.Count);
        Assert.All(completed, x => Assert.Equal(red.DisplayName, x.Red));
        Assert.Empty(await activityService.CompletedGamesAsync(day.Day.AddDays(-1), null, 1, default));
        Assert.Equal(red.Id, rate.EntityId);
        Assert.Equal(hero.Id, leaders.Single(x => x.Metric == "heroWins").EntityId);
        if (mode == "ranked") Assert.Null(roster.Single(x => x.PlayerId == black.Id).Seconds);
        var loginOnly = Assert.Single(await activityService.ActivePlayersAsync(day.Day.AddDays(-1), "ANALYTICS RED", 1, default));
        Assert.Equal(1L, loginOnly.Logins);
        Assert.Equal(0L, loginOnly.Matches);
        Assert.Equal(red.Id, Assert.Single(await activityService.ActivePlayersAsync(day.Day, red.Uid, 1, default)).PlayerId);
        Assert.Empty(await activityService.ActivePlayersAsync(day.Day, "%", 1, default));
        Assert.Empty(await activityService.ActivePlayersAsync(day.Day, null, 2, default));
        await Assert.ThrowsAsync<ApiException>(() => activityService.ActivePlayersAsync(day.Day.AddDays(3), null, 1, default));
        Assert.Equal(100d, leaders.Single(x => x.Metric == "picks").Ratio);
        Assert.Equal(mode == "bot" ? 100d : 50d, leaders.Single(x => x.Metric == "heroWins").Ratio);
        var winner = leaders.Single(x => x.Metric == "wins");
        Assert.Equal(red.DisplayName, winner.Label);
        Assert.Equal(red.Uid, winner.Uid);
        Assert.Null(winner.PreviousScore);
        Assert.Null(leaders.Single(x => x.Metric == "picks").Uid);
        var compared = await activityService.LeadersAsync(null, 1, start.AddMinutes(1), start.AddMinutes(3), default);
        var logins = compared.Single(x => x.Metric == "logins");
        Assert.Equal("1", logins.PreviousScore);
        Assert.Equal("2", logins.Score);
        Assert.Equal(red.Uid, logins.Uid);
        Assert.Equal("125", leaders.Single(x => x.Metric == "online").Score);
        Assert.Equal("1", leaders.Single(x => x.Metric == "bought").Score);
        Assert.Equal("200", leaders.Single(x => x.Metric == "revenue").Score);
        Assert.Equal(mode == "bot" ? "8" : "16", leaders.Single(x => x.Metric == "picks").Score);
        Assert.Equal("8", leaders.Single(x => x.Metric == "heroWins").Score);
        var played = await activityService.LeadersAsync("played", 1, start, start.AddDays(1), default);
        Assert.Equal(mode == "bot" ? 1 : 2, played.Count);
        Assert.All(played, entry => Assert.Equal(1L, entry.Rank));
        Assert.Empty(await activityService.LeadersAsync("played", 2, start, start.AddDays(1), default));
        Assert.Empty(await activityService.LeadersAsync(null, 1, start.AddDays(1), null, default));
        var activity = await activityService.PlayerActivityAsync("day", new DateOnly(2100, 1, 2), default);
        var midnight = Assert.Single(activity.Points, point => point.Date == "2100-01-02T00:00");
        Assert.Equal(2, midnight.Logins);
        Assert.Equal(1, midnight.NewPlayers);
        Assert.Equal(8, midnight.Matches);
        Assert.Equal("200", midnight.CoinSpent);
        Assert.Equal(mode == "bot" ? 8 : 16, Assert.Single(activity.FavoriteHeroes).Picks);
        var yearly = await activityService.PlayerActivityAsync("year", new DateOnly(2100, 1, 1), default);
        Assert.Equal("2100-01-01", Assert.Single(yearly.Points).Date);
        Assert.Equal(3, yearly.Points[0].Logins);
        Assert.Equal(2, yearly.Points[0].NewPlayers);
        var month = await activityService.PlayerActivityAsync("month", new DateOnly(2100, 1, 1), default);
        Assert.Equal("200", Assert.Single(month.Points, point => point.Date == "2100-01-02").CoinSpent);
        var historical = await activityService.PlayerActivityAsync("day", new DateOnly(2000, 1, 1), default);
        Assert.All(historical.Points, point => Assert.Null(point.Logins));
        if (mode == "bot")
        {
            var bots = await service.BotAnalyticsAsync(start, start.AddDays(1), default);
            Assert.Equal(8, bots.BotMatches); Assert.Equal(8, bots.PlayerWins);
            Assert.Equal("unknown", Assert.Single(bots.ByDifficulty).Difficulty);
            var dailyBot = Assert.Single(bots.DifficultyTrend);
            Assert.Equal(("2100-01-02", "unknown", 8, 8),
                (dailyBot.Day, dailyBot.Difficulty, dailyBot.Matches, dailyBot.PlayerWins));
            Assert.Empty((await service.BotAnalyticsAsync(start, start.AddMinutes(1), default)).DifficultyTrend);
        }
        // Midnight in Vietnam: registration on this date seven days earlier belongs to this cohort.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE hero_chess.user_account SET created_at = {start.AddMinutes(1).AddDays(-7)} WHERE id = {red.Id}
            """);
        var cohort = (await activityService.TelemetryAsync(7, default)).Single(x => x.Day == day.Day);
        var returning = await activityService.ActivePlayersAsync(day.Day, null, 1, default, "retention");
        Assert.Equal(1L, cohort.Eligible);
        Assert.Equal(cohort.Returned, returning.Count);
        Assert.Equal(red.Id, Assert.Single(returning).PlayerId);

        var catalog = new AdminCatalogService(db, new AdminAuditWriter(db, TimeProvider.System), new HeroChess.Rules.Skills.CommandSkillRegistry());
        Assert.Empty((await catalog.ListHeroesAsync("dev-", null, null, null, null, null, 200, default)).Items);
        var shop = new AdminShopService(db, new AdminAuditWriter(db, TimeProvider.System), catalog);
        Assert.Empty((await shop.ListAsync("dev-", null, null, 200, default)).Items);

        if (mode == "ranked")
        {
            var missing = new GameMatch { Id = Guid.NewGuid(), Mode = mode, Status = "completed", RulesetId = rule.Id,
                CreatedAt = start.AddDays(1).AddSeconds(-10), StartedAt = start.AddDays(1).AddSeconds(-10), EndedAt = start.AddDays(1).AddMinutes(2),
                Result = "red_win", EndReason = "checkmate" };
            db.Matches.Add(missing);
            foreach (var side in new[] { "red", "black" })
                db.MatchParticipants.Add(new MatchParticipant { MatchId = missing.Id, Side = side,
                    PlayerId = side == "red" ? red.Id : black.Id, ParticipantType = "human",
                    LineupSnapshot = JsonDocument.Parse("{}") });
            await db.SaveChangesAsync();
            var full = await service.RankedHistoryAsync(start, start.AddDays(2), 1, default);
            var nextDay = full.RankedTrend!.Last();
            Assert.Equal((new DateOnly(2100, 1, 3), 1, 0, 0), (nextDay.Day, nextDay.Matches, nextDay.Decided, nextDay.Wins));
            Assert.Equal(9, full.Total);
            Assert.Equal(8, (await service.RankedHistoryAsync(start, start.AddDays(2), 1, default, true)).Total);
        }
    }
}
