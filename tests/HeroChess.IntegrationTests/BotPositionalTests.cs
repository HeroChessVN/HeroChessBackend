using System.Diagnostics;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Xunit;
using Xunit.Abstractions;

namespace HeroChess.IntegrationTests;

public sealed class BotPositionalTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(Side.Red)]
    [InlineData(Side.Black)]
    public void Quiet_opening_develops_a_piece_instead_of_wasting_shield_or_wall(Side side)
    {
        var state = Opening(side);
        var (engine, lineups) = WithSkills(state);
        var original = GameJson.Element(state);
        var choice = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), lineups, default);
        Assert.Equal("move", choice.Action!.Value.GetProperty("type").GetString());
        var action = choice.Action.Value;
        var piece = state.Pieces.Single(p => p.PieceId == action.GetProperty("pieceId").GetGuid());
        Assert.NotEqual(PieceClass.General, piece.Class);
        Assert.True(JsonElement.DeepEquals(original, GameJson.Element(state)));
    }

    [Theory]
    [InlineData(Side.Red)]
    [InlineData(Side.Black)]
    public void Recent_repeated_position_changes_an_equal_quiet_choice(Side side)
    {
        var state = Opening(side);
        var engine = BotDifficultyTests.Engine();
        var config = BotConfiguration.ForRequest("bot", "hard");
        var first = engine.Choose(Guid.Empty, state, config, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        var repeated = engine.Simulate(state, first.Action!.Value, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups())!;
        var second = engine.Choose(Guid.Empty, state, config, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default, [repeated, repeated, repeated]);
        Assert.False(JsonElement.DeepEquals(first.Action.Value, second.Action!.Value));
    }

    [Fact]
    public void Forecast_quiet_opening_develops_without_immediate_rook_shuffling_or_useless_skills()
    {
        var state = Opening(Side.Black);
        var (engine, lineups) = WithSkills(state);
        var data = GameJson.Element(engine.Forecast(state, BotDifficultyTests.Rules(), lineups, default));
        var sequence = data.GetProperty("variation").EnumerateArray().ToArray();
        Assert.Equal(5, sequence.Length);
        Assert.All(sequence, x => Assert.Equal("move", x.GetProperty("action").GetProperty("type").GetString()));
        for (var i = 2; i < sequence.Length; i++)
        {
            var prior = sequence[i - 2]; var current = sequence[i];
            if (prior.GetProperty("action").GetProperty("pieceId").GetGuid() == current.GetProperty("action").GetProperty("pieceId").GetGuid())
                Assert.False(JsonElement.DeepEquals(prior.GetProperty("from"), current.GetProperty("action").GetProperty("to")));
        }
    }

    [Theory]
    [InlineData(Side.Red)]
    [InlineData(Side.Black)]
    public void Forecast_wider_beam_finds_a_safe_second_capture_beyond_a_ready_skill_slot(Side side)
    {
        var state = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2, SideToMove = side };
        var enemy = side == Side.Black ? Side.Red : Side.Black;
        int Y(int y) => side == Side.Black ? y : 9 - y;
        state.Pieces.AddRange([
            BotDifficultyTests.Piece(PieceClass.General, enemy, 3, Y(0), 0),
            BotDifficultyTests.Piece(PieceClass.General, side, 5, Y(9), 0),
            BotDifficultyTests.Piece(PieceClass.Rook, side, 0, Y(7), 7),
            BotDifficultyTests.Piece(PieceClass.Horse, side, 6, Y(7), 4),
            BotDifficultyTests.Piece(PieceClass.Soldier, enemy, 0, Y(4), 1),
            BotDifficultyTests.Piece(PieceClass.Rook, enemy, 1, Y(4), 7),
            BotDifficultyTests.Piece(PieceClass.Soldier, enemy, 4, Y(6), 1)]);
        // Past the old 250 ms limit, but still within the new one-second comparison budget.
        var (engine, lineups) = WithSkills(state, new ForecastClock());
        var forecast = GameJson.Element(engine.Forecast(state, BotDifficultyTests.Rules(), lineups, default));
        var action = forecast.GetProperty("variation")[0].GetProperty("action");
        Assert.Equal("move", action.GetProperty("type").GetString());
        Assert.Equal(state.Pieces[3].PieceId, action.GetProperty("pieceId").GetGuid());
        var next = engine.Simulate(state, action, BotDifficultyTests.Rules(), lineups)!;
        Assert.Equal(PieceStatus.Captured, next.Pieces[6].Status);
        Assert.Equal(PieceStatus.Alive, next.Pieces[4].Status);
    }

    [Fact]
    public void Search_handles_frozen_shields_and_keeps_a_skill_only_escape()
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0), BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0)] };
        state.Pieces[1].Effects.Add(new(FactionSkillHandler.Rooted, null, 3));
        var (engine, lineups) = WithSkills(state);
        var chosen = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), lineups, default);
        Assert.NotNull(chosen.Action);
        Assert.Equal("team_skill", chosen.Action.Value.GetProperty("type").GetString());
        Assert.NotNull(engine.Simulate(state, chosen.Action.Value, BotDifficultyTests.Rules(), lineups));
    }

    [Fact]
    public void A_forced_legal_retreat_is_still_allowed_when_it_repeats_history()
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0), BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
             BotDifficultyTests.Piece(PieceClass.Advisor, Side.Black, 1, 9, 1), BotDifficultyTests.Piece(PieceClass.Soldier, Side.Black, 0, 7, 1),
             BotDifficultyTests.Piece(PieceClass.Rook, Side.Black, 0, 9, 7)] };
        foreach (var p in state.Pieces.Where(p => p.Side == Side.Black && p.Class != PieceClass.Rook))
            p.Effects.Add(new(FactionSkillHandler.Rooted, null, 4));
        Assert.Single(new XiangqiRulesEngine().GenerateLegalActions(state));
        var engine = BotDifficultyTests.Engine();
        var first = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        var repeated = engine.Simulate(state, first.Action!.Value, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups())!;
        var again = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default, [repeated, repeated, repeated]);
        Assert.True(JsonElement.DeepEquals(first.Action.Value, again.Action!.Value));
    }

    [Fact]
    public void History_follows_undo_lineage_and_stops_at_a_missing_ancestor()
    {
        var rows = Enumerable.Range(1, 7).Select(n => new MatchAction { SequenceNo = n, Kind = "move",
            StateAfter = GameJson.Document(new GameState { Version = n }) }).ToList();
        rows[5].Kind = "undo";
        rows[5].ResolvedEvents = GameJson.Document(new[] { new { type = "match.undone", targetSequence = 2 } });
        Assert.Equal(new[] { 1, 2, 7 }, BotSearchHistory.FromActions(rows, 7).Select(p => p.Version));
        Assert.Equal(new[] { 7 }, BotSearchHistory.FromActions(rows.Where(r => r.SequenceNo >= 3).ToArray(), 7).Select(p => p.Version));
        rows[5].ResolvedEvents = GameJson.Document(new[] { new { type = "match.undone", targetSequence = 7 } });
        Assert.Equal(new[] { 7 }, BotSearchHistory.FromActions(rows, 7).Select(p => p.Version));
    }

    [Fact]
    public void Shield_protects_a_rooted_rook_under_attack_instead_of_a_safe_piece()
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0), BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
             BotDifficultyTests.Piece(PieceClass.Rook, Side.Red, 0, 3, 7), BotDifficultyTests.Piece(PieceClass.Rook, Side.Black, 0, 8, 7)] };
        state.Pieces[3].Effects.Add(new(FactionSkillHandler.Rooted, null, 4));
        var (engine, lineups) = WithSkills(state);
        var choice = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), lineups, default).Action!.Value;
        Assert.Equal("team_skill", choice.GetProperty("type").GetString());
        Assert.Equal(1, choice.GetProperty("slot").GetInt32());
        Assert.Equal(state.Pieces[3].PieceId, choice.GetProperty("target").GetProperty("pieceId").GetGuid());
    }

    [Fact]
    public void Wall_can_block_a_rook_check_when_the_general_cannot_move()
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0), BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
             BotDifficultyTests.Piece(PieceClass.Rook, Side.Red, 5, 4, 7)] };
        state.Pieces[1].Effects.Add(new(FactionSkillHandler.Rooted, null, 4));
        var (engine, lineups) = WithSkills(state);
        state.SkillStates[Side.Black].RemoveAll(s => s.ImplementationKey != SkillKeys.Thanh);
        var choice = engine.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", "hard"), BotDifficultyTests.Rules(), lineups, default).Action!.Value;
        Assert.Equal("team_skill", choice.GetProperty("type").GetString());
        Assert.Equal(2, choice.GetProperty("slot").GetInt32());
        var next = engine.Simulate(state, choice, BotDifficultyTests.Rules(), lineups)!;
        Assert.False(new XiangqiRulesEngine().IsInCheck(next, Side.Black));
        Assert.Contains(next.Obstacles, o => o.Position.X == 5 && o.Position.Y is > 4 and < 9);
    }

    [Fact]
    public void Hidden_enemy_history_does_not_change_a_forecast()
    {
        var state = Opening(Side.Black); var engine = BotDifficultyTests.Engine();
        var history = new[] { state.Clone(), state.Clone() };
        var expected = GameJson.Element(engine.Forecast(state, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default, Side.Red, history));
        foreach (var past in history) past.RiverSnares.Add(new(Side.Black, new(1, 5), 20));
        var actual = GameJson.Element(engine.Forecast(state, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default, Side.Red, history));
        Assert.True(JsonElement.DeepEquals(expected, actual));
    }

    [Fact]
    public void Real_clock_opening_benchmark_records_cost_for_old_hard_new_hard_and_forecast()
    {
        foreach (var mode in new[] { "old-hard", "new-hard", "forecast" })
        {
            var times = new List<double>(); var nodes = new List<int>(); var depths = new List<int>(); var allocated = new List<long>(); var cutoffs = 0;
            for (var i = 0; i < 6; i++)
            {
                var state = Opening(Side.Black); var (_, lineups) = WithSkills(state);
                var engine = new BotEngine(new CommandSkillDispatcher(new CommandSkillRegistry([new KhienHandler(), new ThanhHandler(), new RaoHandler()])));
                var beforeBytes = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
                if (mode == "forecast")
                {
                    var data = GameJson.Element(engine.Forecast(state, BotDifficultyTests.Rules(), lineups, default));
                    Assert.Equal(5, data.GetProperty("variation").GetArrayLength());
                }
                else
                {
                    var config = BotConfiguration.ForRequest("bot", "hard");
                    if (mode == "old-hard") config = config with { StrategyVersion = BotConfiguration.ExchangeStrategy };
                    var result = engine.Choose(Guid.Empty, state, config, BotDifficultyTests.Rules(), lineups, default);
                    Assert.NotNull(result.Action); nodes.Add(result.Nodes); depths.Add(result.CompletedDepth); if (result.BudgetExhausted) cutoffs++;
                }
                times.Add(timer.Elapsed.TotalMilliseconds); allocated.Add(GC.GetAllocatedBytesForCurrentThread() - beforeBytes);
            }
            times.Sort();
            output.WriteLine(JsonSerializer.Serialize(new { mode, runs = times.Count, p50Ms = times[times.Count / 2], maxMs = times[^1], meanAllocatedBytes = allocated.Average(), nodes, depths, cutoffs }));
        }
    }

    internal static GameState Opening(Side side)
    {
        var state = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2, SideToMove = side };
        PieceClass[] rank = [PieceClass.Rook, PieceClass.Horse, PieceClass.Elephant, PieceClass.Advisor, PieceClass.General, PieceClass.Advisor, PieceClass.Elephant, PieceClass.Horse, PieceClass.Rook];
        int[] sp = [7, 4, 2, 1, 0, 1, 2, 4, 7];
        foreach (var owner in new[] { Side.Red, Side.Black })
        {
            var y = owner == Side.Red ? 0 : 9;
            for (var x = 0; x < 9; x++) state.Pieces.Add(BotDifficultyTests.Piece(rank[x], owner, x, y, sp[x]));
            for (var x = 0; x <= 8; x += 2) state.Pieces.Add(BotDifficultyTests.Piece(PieceClass.Soldier, owner, x, owner == Side.Red ? 3 : 6, 1));
            foreach (var x in new[] { 1, 7 }) state.Pieces.Add(BotDifficultyTests.Piece(PieceClass.Cannon, owner, x, owner == Side.Red ? 2 : 7, 6));
        }
        return state;
    }

    internal static (BotEngine, Dictionary<Side, FrozenLineup>) WithSkills(GameState state, TimeProvider? clock = null)
    {
        var lineups = BotDifficultyTests.Lineups();
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var skills = new[] { new FrozenSkill(1, Guid.NewGuid(), SkillKeys.Khien, null, 13, Parameters: JsonSerializer.SerializeToElement(new { durationTurns = 4 })),
                new FrozenSkill(2, Guid.NewGuid(), SkillKeys.Thanh, null, 13, Parameters: JsonSerializer.SerializeToElement(new { durationTurns = 6 })),
                new FrozenSkill(3, Guid.NewGuid(), SkillKeys.Rao, null, 9, Parameters: JsonSerializer.SerializeToElement(new { durationTurns = 4 })) };
            lineups[side] = lineups[side] with { Skills = skills };
            state.SkillStates[side].AddRange(skills.Select(s => new SkillState(s.SlotNo, s.SkillId, null, 0, s.ImplementationKey, Parameters: s.Parameters, CooldownTurns: s.CooldownTurns)));
        }
        return (BotDifficultyTests.Engine(clock), lineups);
    }

    private sealed class ForecastClock : TimeProvider
    {
        private int _calls;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Increment(ref _calls) == 1 ? 0 : 600;
    }
}
