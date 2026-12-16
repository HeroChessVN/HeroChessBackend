using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using HeroChess.Api.Services;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static HeroChess.IntegrationTests.MatchFlowTests;

namespace HeroChess.IntegrationTests;

public sealed class BotWorkerCapacityTests(HeroChessFactory factory) : IClassFixture<HeroChessFactory>
{
    [Trait("Category", "Benchmark")]
    [BotEvaluation]
    public async Task Measure_ranked_commands_with_upgraded_bot_load()
    {
        await factory.Services.GetRequiredService<BotTurnScheduler>().StopAsync(default);
        var runtime = factory.Services.GetRequiredService<IOptions<MatchRuntimeOptions>>().Value;
        var previous = runtime.UpgradedBotDifficulties;
        runtime.UpgradedBotDifficulties = ["hard"];
        var records = new List<object>();
        try
        {
            foreach (var count in new[] { 0, 1, 2, 4, 8 })
            {
                using var scheduler = new BotTurnScheduler(factory.Services.GetRequiredService<IServiceScopeFactory>(),
                    factory.Services.GetRequiredService<ILogger<BotTurnScheduler>>(), Options.Create(new MatchRuntimeOptions()));
                await scheduler.StartAsync(default);
                var flow = new MatchFlowTests(factory);
                var red = await flow.CreatePlayerWithLineup();
                var black = await flow.CreatePlayerWithLineup();
                await Post<MatchmakingTicketDto>(red.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"));
                var ranked = (await Post<MatchmakingTicketDto>(black.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("ranked"))).MatchId!.Value;
                await Select(red, ranked); await Select(black, ranked);
                (await red.Client.PostAsync($"/api/v1/matches/{ranked}/confirm", null)).EnsureSuccessStatusCode();
                (await black.Client.PostAsync($"/api/v1/matches/{ranked}/confirm", null)).EnsureSuccessStatusCode();
                async Task<Guid> OpenBot((HttpClient Client, LineupDto Lineup) player)
                {
                    var id = (await Post<MatchmakingTicketDto>(player.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot", "hard"))).MatchId!.Value;
                    await Select(player, id);
                    (await player.Client.PostAsync($"/api/v1/matches/{id}/confirm", null)).EnsureSuccessStatusCode();
                    return id;
                }
                var bots = new List<(HttpClient Client, Guid Id, LineupDto Lineup)>();
                for (var i = 0; i < count; i++)
                {
                    var player = await flow.CreatePlayerWithLineup();
                    bots.Add((player.Client, await OpenBot(player), player.Lineup));
                }
                var samples = new List<double>();
                var waits = new List<double>();
                async Task<MatchCommandRequest> NextCommand(HttpClient client, Guid id, MatchStateDto state)
                {
                    var legal = (await client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{id}/legal-actions", Json))!;
                    if (legal.Length > 0) return Command(state.Version, legal[0]);
                    await using var scope = factory.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var row = await db.MatchStates.AsNoTracking().SingleAsync(x => x.MatchId == id);
                    var board = StateSchemaUpgrade.UpgradeToCurrent(GameJson.Read<GameState>(row.State));
                    var action = MatchCommandService.FindLegalSkillAction(board, new XiangqiRulesEngine(),
                        scope.ServiceProvider.GetRequiredService<CommandSkillDispatcher>());
                    Assert.NotNull(action);
                    return new(Guid.NewGuid(), state.Version, action.Value);
                }
                var process = System.Diagnostics.Process.GetCurrentProcess();
                var cpu = process.TotalProcessorTime;
                for (var round = 0; round < 20; round++)
                {
                    for (var i = 0; i < bots.Count; i++)
                    {
                        var bot = bots[i];
                        var current = (await bot.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{bot.Id}/state", Json))!;
                        if (current.Status != "active")
                            bots[i] = (bot.Client, await OpenBot((bot.Client, bot.Lineup)), bot.Lineup);
                    }
                    var jobs = bots.Select(async bot =>
                    {
                        var state = (await bot.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{bot.Id}/state", Json))!;
                        var command = await NextCommand(bot.Client, bot.Id, state);
                        var ack = await Post<MatchCommandResultDto>(bot.Client, $"/api/v1/matches/{bot.Id}/commands", command);
                        if (ack.Snapshot.Status != "active") return 0d;
                        scheduler.Schedule(bot.Id, ack.SequenceNo);
                        var wait = System.Diagnostics.Stopwatch.StartNew();
                        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        do
                        {
                            await Task.Delay(25, deadline.Token);
                            state = (await bot.Client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{bot.Id}/state", Json, deadline.Token))!;
                        } while (state.Version == ack.SequenceNo);
                        Assert.Equal(ack.SequenceNo + 1, state.Version);
                        return wait.Elapsed.TotalMilliseconds;
                    }).ToArray();
                    var client = round % 2 == 0 ? red.Client : black.Client;
                    var board = (await client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{ranked}/state", Json))!;
                    var rankedCommand = await NextCommand(client, ranked, board);
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    await Post<MatchCommandResultDto>(client, $"/api/v1/matches/{ranked}/commands", rankedCommand);
                    samples.Add(timer.Elapsed.TotalMilliseconds);
                    waits.AddRange(await Task.WhenAll(jobs));
                }
                samples.Sort();
                records.Add(new { bots = count, samples = samples.Count, rankedP95 = samples[18],
                    botCompletionMaxMs = waits.DefaultIfEmpty(0).Max(), cpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds });
                var directory = Environment.GetEnvironmentVariable("HERO_CHESS_BOT_EVALUATION_OUT") ?? Path.Combine(Path.GetTempPath(), "herochess-bot-evaluation");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "mixed-load.json"), System.Text.Json.JsonSerializer.Serialize(records));
                await scheduler.StopAsync(default);
            }
        }
        finally { runtime.UpgradedBotDifficulties = previous; }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Fixed_worker_count_bounds_inflight_and_completes_independent_matches(int workers)
    {
        await factory.Services.GetRequiredService<BotTurnScheduler>().StopAsync(default);
        var matches = new List<(HttpClient Client, Guid Id)>();
        using var scheduler = new BotTurnScheduler(factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<ILogger<BotTurnScheduler>>(), Options.Create(new MatchRuntimeOptions { BotWorkerCount = workers }));
        long running = 0, peak = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) => { if (instrument.Name == "herochess.bot.in_flight") meter.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) =>
        {
            var total = Interlocked.Add(ref running, value);
            long before;
            do { before = Volatile.Read(ref peak); if (before >= total) break; }
            while (Interlocked.CompareExchange(ref peak, total, before) != before);
        });
        listener.Start();
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var player = await new MatchFlowTests(factory).CreatePlayerWithLineup();
                var ticket = await Post<MatchmakingTicketDto>(player.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot", "hard"));
                var id = ticket.MatchId!.Value; matches.Add((player.Client, id));
                await Select(player, id);
                (await player.Client.PostAsync($"/api/v1/matches/{id}/confirm", null)).EnsureSuccessStatusCode();
                var moves = (await player.Client.GetFromJsonAsync<LegalMoveDto[]>($"/api/v1/matches/{id}/legal-actions", Json))!;
                await Post<MatchCommandResultDto>(player.Client, $"/api/v1/matches/{id}/commands", Command(0, moves[0]));
                scheduler.Schedule(id, 1);
            }
            await scheduler.StartAsync(default);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            foreach (var (client, id) in matches)
            {
                MatchStateDto state;
                do
                {
                    await Task.Delay(25, deadline.Token);
                    state = (await client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{id}/state", Json, deadline.Token))!;
                } while (state.Version == 1);
                Assert.Equal(2, state.Version); Assert.Equal("red", state.SideToMove);
            }
            await scheduler.StopAsync(default);
            Assert.Equal(workers, Volatile.Read(ref peak));
            Assert.Equal(0, Volatile.Read(ref running));
        }
        finally
        {
            await scheduler.StopAsync(default);
            foreach (var (client, id) in matches)
            {
                var state = (await client.GetFromJsonAsync<MatchStateDto>($"/api/v1/matches/{id}/state", Json))!;
                if (state.Status == "active") await Post<MatchCommandResultDto>(client, $"/api/v1/matches/{id}/commands",
                    new MatchCommandRequest(Guid.NewGuid(), state.Version, System.Text.Json.JsonSerializer.SerializeToElement(new { type = "resign" }, Json)));
            }
        }
    }
}
