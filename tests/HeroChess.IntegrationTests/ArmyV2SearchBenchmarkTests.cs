using System.Diagnostics;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class ArmyV2SearchBenchmarkTests
{
    [Fact, Trait("Category", "Benchmark")]
    public void RealClockSearchProducesLegalResultsAndRecordsLatency()
    {
        var maximum = AsymmetricBotTests.Position(Side.Red);
        maximum.Pieces.RemoveAll(x => x.Side == Side.Black);
        foreach (var piece in maximum.Pieces.ToArray())
        {
            var point = piece.Position!.Value;
            maximum.Pieces.Add(BotDifficultyTests.Piece(piece.Class, Side.Black, 8-point.X, 9-point.Y, piece.SetupPoints));
        }
        var minimum = maximum.Clone();
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var keep = minimum.Pieces.Where(x => x.Side == side && (x.Class is PieceClass.General or PieceClass.Advisor ||
                x.Class == PieceClass.Soldier && x.Position!.Value.X is 1 or 4 or 7)).Select(x => x.PieceId).ToHashSet();
            minimum.Pieces.RemoveAll(x => x.Side == side && !keep.Contains(x.PieceId));
        }
        var trade = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2 };
        trade.Pieces.AddRange(new[] { BotDifficultyTests.Piece(PieceClass.General,Side.Red,3,0,0), BotDifficultyTests.Piece(PieceClass.General,Side.Black,5,9,0),
            BotDifficultyTests.Piece(PieceClass.Rook,Side.Red,0,4,7), BotDifficultyTests.Piece(PieceClass.Soldier,Side.Black,0,6,1), BotDifficultyTests.Piece(PieceClass.Rook,Side.Black,1,6,7) });
        var check = trade.Clone();
        check.Pieces.Single(x => x.Side == Side.Black && x.Class == PieceClass.Rook).Position = new(3,4);
        var skills = trade.Clone();
        var lineups = BotDifficultyTests.Lineups();
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var frozen = new List<FrozenSkill>(); var slot = 0;
            foreach (var key in new[] { SkillKeys.Thanh, SkillKeys.Rao, SkillKeys.Khien })
            {
                var id=Guid.NewGuid(); var parameters=GameJson.Element(new {durationTurns=3}); slot++;
                skills.SkillStates[side].Add(new(slot,id,1,0,key,Parameters:parameters,CooldownTurns:4));
                frozen.Add(new(slot,id,key,1,4,Parameters:parameters));
            }
            lineups[side] = lineups[side] with { Skills = frozen };
        }
        var nearEnd=maximum.Clone(); nearEnd.CountedActions=149;
        var positions = new Dictionary<string,GameState> { ["minimum_12"]=minimum, ["asymmetric_26"]=AsymmetricBotTests.Position(Side.Red),
            ["maximum_40"]=maximum,["exchange"]=trade,["in_check"]=check,["skills_ready"]=skills,["action_limit_149"]=nearEnd };
        var engine=BotDifficultyTests.Engine(TimeProvider.System);
        var rules=BotDifficultyTests.Rules() with { HeroTraitsEnabled=true,ActionLimitPolicy="draw" };
        var rows=new List<object>();
        double Percentile(List<double> samples,double p) => samples.Order().ElementAt(Math.Max(0,(int)Math.Ceiling(samples.Count*p)-1));
        foreach(var (name,state) in positions)
        {
            foreach(var difficulty in new[]{"easy","medium","hard"})
            {
                var config=BotConfiguration.ForRequest("bot",difficulty);
                engine.Choose(Guid.Empty,state,config,rules,lineups,default); // JIT warm-up, excluded from samples.
                var samples=new List<double>(); var nodes=new List<int>(); var depth=new List<int>(); var exhausted=0;
                for(var i=0;i<5;i++)
                {
                    var before=GameJson.Element(state); var started=Stopwatch.GetTimestamp();
                    var result=engine.Choose(Guid.Empty,state,config,rules,lineups,default);
                    samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds); nodes.Add(result.Nodes); depth.Add(result.CompletedDepth);
                    if(result.BudgetExhausted)exhausted++;
                    Assert.NotNull(result.Action); Assert.InRange(result.Nodes,0,config.Limits.Nodes);
                    Assert.NotNull(engine.Simulate(state,result.Action.Value,rules,lineups));
                    Assert.True(JsonElement.DeepEquals(before,GameJson.Element(state)));
                }
                rows.Add(new {scenario=name,profile=difficulty,samples=samples.Count,p50Ms=Percentile(samples,.5),p95Ms=Percentile(samples,.95),maxNodes=nodes.Max(),minCompletedDepth=depth.Min(),budgetExhausted=exhausted,softBudgetMs=config.Limits.Milliseconds});
            }
            var forecastSamples=new List<double>();
            for(var i=0;i<3;i++)
            {
                var before=GameJson.Element(state); var started=Stopwatch.GetTimestamp();
                var forecast=GameJson.Element(engine.Forecast(state,rules,lineups,default,Side.Red));
                forecastSamples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                Assert.InRange(forecast.GetProperty("variation").GetArrayLength(),1,5);
                Assert.True(JsonElement.DeepEquals(before,GameJson.Element(state)));
            }
            rows.Add(new {scenario=name,profile="lam_son",samples=forecastSamples.Count,p50Ms=Percentile(forecastSamples,.5),p95Ms=Percentile(forecastSamples,.95),softBudgetMs=1000});
        }
        var output=Environment.GetEnvironmentVariable("HERO_CHESS_BENCHMARK_OUT") ?? Path.Combine(AppContext.BaseDirectory,"army-v2-search-benchmark.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output,JsonSerializer.Serialize(new {createdAtUtc=DateTimeOffset.UtcNow,framework=Environment.Version.ToString(),os=Environment.OSVersion.ToString(),logicalProcessors=Environment.ProcessorCount,
            note="Single-process smoke benchmark, 5 bot/3 forecast samples per scenario; p95 is a small-sample estimate, not a concurrent-user capacity claim. Forecast node telemetry is not exposed.",rows},new JsonSerializerOptions{WriteIndented=true}));
    }
}
