using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class BotUpgradeTests
{
    [Fact]
    public void Repricing_a_rook_preserves_bot_moves_replay_scores_and_Lam_Son_advice()
    {
        var engine = BotDifficultyTests.Engine();
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var lineups = BotDifficultyTests.Lineups();
        var original = Trade();
        var repriced = original.Clone();
        var rook = repriced.Pieces[2];
        repriced.Pieces[2] = new PieceState
        {
            PieceId = rook.PieceId, HeroId = rook.HeroId, Class = rook.Class, Side = rook.Side,
            Position = rook.Position, StartPosition = rook.StartPosition, Status = rook.Status, SetupPoints = 1
        };
        foreach (var level in new[] { "easy", "medium", "hard" })
        {
            var config = BotConfiguration.Upgraded(level);
            JsonElement Choose(GameState state) => engine.Choose(Guid.Empty, state, config, rules, lineups, default).Action!.Value;
            Assert.True(JsonElement.DeepEquals(Choose(original), Choose(repriced)));
        }
        var move = GameJson.Element(new { type = "move", pieceId = rook.PieceId, to = new { x = 0, y = 3 } });
        int? Score(GameState state) => engine.AnalyseReplayMove(state, move, rules, lineups, default).Played.Score;
        var score = Score(original);
        Assert.NotNull(score);
        Assert.Equal(score, Score(repriced));
        JsonElement Advice(GameState state) => GameJson.Element(engine.Advice(state, rules, lineups, default));
        Assert.True(JsonElement.DeepEquals(Advice(original), Advice(repriced)));
    }

    [Fact]
    public void Hard_400ms_keeps_old_profiles_and_other_levels_unchanged()
    {
        var hard = BotConfiguration.Upgraded("hard");
        Assert.Equal("bounded-v4", hard.SearchProfileVersion);
        var old400 = hard with { SearchProfileVersion = "bounded-v3" };
        Assert.Equal(old400, BotConfiguration.Read(GameJson.Document(old400)));
        Assert.Equal(hard.Limits, old400.Limits);
        Assert.Equal((3, 12, 256, 400), hard.Limits);
        var previous = hard with { SearchProfileVersion = "bounded-v2" };
        Assert.Equal((3, 12, 256, 200), previous.Limits);
        Assert.Equal(previous, BotConfiguration.Read(GameJson.Document(previous)));
        Assert.Equal(hard, BotConfiguration.Read(GameJson.Document(hard)));
        Assert.Equal(200, BotConfiguration.ForRequest("bot", "hard").Limits.Milliseconds);
        Assert.Equal((1, 8, 32, 50), BotConfiguration.Upgraded("easy").Limits);
        Assert.Equal((1, 12, 64, 100), BotConfiguration.Upgraded("medium").Limits);
        foreach (var level in new[] { "easy", "medium" })
            Assert.Throws<InvalidDataException>(() => BotConfiguration.Read(
                GameJson.Document(BotConfiguration.Upgraded(level) with { SearchProfileVersion = "bounded-v4" })));
        var state = Trade();
        var oldDecision = BotDifficultyTests.Engine(new ThreeHundredMillisecondClock()).Choose(Guid.Empty, state, previous,
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        var newDecision = BotDifficultyTests.Engine(new ThreeHundredMillisecondClock()).Choose(Guid.Empty, state, hard,
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        Assert.Equal(0, oldDecision.Nodes);
        Assert.True(oldDecision.BudgetExhausted);
        Assert.InRange(newDecision.Nodes, 1, 256);
        Assert.NotNull(BotDifficultyTests.Engine().Simulate(state, newDecision.Action!.Value,
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups()));
    }

    private sealed class ThreeHundredMillisecondClock : TimeProvider
    {
        private int _calls;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Increment(ref _calls) == 1 ? 0 : 300;
    }

    [Theory]
    [InlineData("easy")]
    [InlineData("medium")]
    [InlineData("hard")]
    public void Profiles_roundtrip_without_relabelling_existing_matches(string level)
    {
        var old = BotConfiguration.ForRequest("bot", level);
        var next = BotConfiguration.Upgraded(level);
        Assert.Equal(old, BotConfiguration.Read(GameJson.Document(old)));
        Assert.Equal(next, BotConfiguration.Read(GameJson.Document(next)));
        Assert.NotEqual(old, next);
        Assert.True(next.NeedsHistory);
        Assert.Equal(next.StrategyVersion, BotConfiguration.Client(GameJson.Document(next))!.StrategyVersion);
        Assert.Throws<InvalidDataException>(() => BotConfiguration.Read(GameJson.Document(next with { StrategyVersion = "unknown" })));
        Assert.Throws<InvalidDataException>(() => BotConfiguration.Read(GameJson.Document(next with { SearchProfileVersion = "bounded-v1" })));
    }

    [Theory]
    [InlineData("easy")]
    [InlineData("medium")]
    [InlineData("hard")]
    public void Every_level_returns_legal_action_keeps_root_and_respects_nodes(string level)
    {
        var engine = BotDifficultyTests.Engine();
        var profile = BotConfiguration.Upgraded(level);
        for (var fixture = 0; fixture < 24; fixture++)
        {
            var state = Fixture(fixture);
            var original = GameJson.Element(state);
            var decision = engine.Choose(Guid.Empty, state, profile, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
            Assert.NotNull(decision.Action);
            Assert.NotNull(engine.Simulate(state, decision.Action!.Value, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups()));
            Assert.InRange(decision.Nodes, 1, profile.Limits.Nodes);
            Assert.InRange(decision.CompletedDepth, 0, profile.Limits.Depth);
            Assert.True(JsonElement.DeepEquals(original, GameJson.Element(state)));
        }
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("hard")]
    public void Avoids_losing_rook_for_a_protected_soldier(string level)
    {
        var state = Trade();
        var engine = BotDifficultyTests.Engine();
        var choice = engine.Choose(Guid.Empty, state, BotConfiguration.Upgraded(level),
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        var next = engine.Simulate(state, choice.Action!.Value, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups())!;
        Assert.Equal(PieceStatus.Alive, next.Pieces[3].Status);
    }

    [Theory]
    [InlineData("easy")]
    [InlineData("medium")]
    [InlineData("hard")]
    public void Immediate_clock_cutoff_keeps_legal_fallback_and_cancellation_throws(string level)
    {
        var engine = BotDifficultyTests.Engine(new ExpiredClock());
        var state = Trade();
        var choice = engine.Choose(Guid.Empty, state, BotConfiguration.Upgraded(level),
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        Assert.Equal(0, choice.Nodes);
        Assert.Equal(0, choice.CompletedDepth);
        Assert.True(choice.BudgetExhausted);
        Assert.NotNull(engine.Simulate(state, choice.Action!.Value, BotDifficultyTests.Rules(), BotDifficultyTests.Lineups()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => engine.Choose(Guid.Empty, state,
            BotConfiguration.Upgraded(level), BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), cancellation.Token));
    }

    [Fact]
    public void Easy_sampling_is_repeatable_and_diverse()
    {
        var engine = BotDifficultyTests.Engine();
        var state = Fixture(0);
        var choices = new HashSet<string>();
        for (var seed = 0; seed < 40; seed++)
        {
            var id = new Guid(seed, 0, 0, new byte[8]);
            var first = engine.Choose(id, state, BotConfiguration.Upgraded("easy"), BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
            var second = engine.Choose(id, state, BotConfiguration.Upgraded("easy"), BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
            Assert.True(JsonElement.DeepEquals(first.Action!.Value, second.Action!.Value));
            choices.Add(first.Action.Value.GetRawText());
        }
        Assert.True(choices.Count >= 2);
    }

    [Fact]
    public void Hard_completes_third_ply_on_small_position()
    {
        var state = Trade();
        state.Pieces.RemoveAll(p => p.Class == PieceClass.Rook);
        var result = BotDifficultyTests.Engine().Choose(Guid.Empty, state, BotConfiguration.Upgraded("hard"),
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default);
        Assert.Equal(3, result.CompletedDepth);
    }

    internal static GameState Trade()
    {
        var state = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2 };
        state.Pieces.AddRange(new[] {
            BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
            BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
            BotDifficultyTests.Piece(PieceClass.Rook, Side.Red, 0, 4, 7),
            BotDifficultyTests.Piece(PieceClass.Soldier, Side.Black, 0, 6, 1),
            BotDifficultyTests.Piece(PieceClass.Rook, Side.Black, 1, 6, 7) });
        return state;
    }

    [Theory]
    [InlineData("easy")]
    [InlineData("medium")]
    [InlineData("hard")]
    public void Skills_remain_legal_when_no_normal_move_exists(string level)
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
             BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0)] };
        state.Pieces[1].Effects.Add(new(HeroChess.Rules.Skills.FactionSkillHandler.Rooted, null, 3));
        var (engine, lineups) = BotPositionalTests.WithSkills(state);
        Assert.Empty(new XiangqiRulesEngine().GenerateLegalActions(state));
        var result = engine.Choose(Guid.Empty, state, BotConfiguration.Upgraded(level), BotDifficultyTests.Rules(), lineups, default);
        Assert.Equal("team_skill", result.Action!.Value.GetProperty("type").GetString());
        Assert.NotNull(engine.Simulate(state, result.Action.Value, BotDifficultyTests.Rules(), lineups));
    }

    [Theory]
    [InlineData("medium", Side.Red)]
    [InlineData("hard", Side.Red)]
    [InlineData("medium", Side.Black)]
    [InlineData("hard", Side.Black)]
    public void Quiet_board_develops_without_wasting_skills_and_ignores_hidden_enemy_traps(string level, Side side)
    {
        var state = BotPositionalTests.Opening(side);
        var (engine, lineups) = BotPositionalTests.WithSkills(state);
        var config = BotConfiguration.Upgraded(level);
        var first = engine.Choose(Guid.Empty, state, config, BotDifficultyTests.Rules(), lineups, default);
        Assert.Equal("move", first.Action!.Value.GetProperty("type").GetString());
        state.RiverSnares.Add(new(side == Side.Red ? Side.Black : Side.Red, new(1, 5), 30));
        var second = engine.Choose(Guid.Empty, state, config, BotDifficultyTests.Rules(), lineups, default);
        Assert.True(JsonElement.DeepEquals(first.Action.Value, second.Action!.Value));
    }

    [Theory]
    [InlineData("medium", false)]
    [InlineData("hard", false)]
    [InlineData("medium", true)]
    [InlineData("hard", true)]
    public void Defensive_skills_rescue_a_rooted_piece_or_block_check(string level, bool check)
    {
        var state = new GameState { PublicRiverStakes = true, SideToMove = Side.Black, Pieces =
            [BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
             BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
             BotDifficultyTests.Piece(PieceClass.Rook, Side.Red, check ? 5 : 0, check ? 4 : 3, 7)] };
        if (!check) state.Pieces.Add(BotDifficultyTests.Piece(PieceClass.Rook, Side.Black, 0, 8, 7));
        var target = state.Pieces[check ? 1 : 3];
        target.Effects.Add(new(HeroChess.Rules.Skills.FactionSkillHandler.Rooted, null, 4));
        var (engine, lineups) = BotPositionalTests.WithSkills(state);
        if (check) state.SkillStates[Side.Black].RemoveAll(s => s.ImplementationKey != HeroChess.Rules.Skills.SkillKeys.Thanh);
        var result = engine.Choose(Guid.Empty, state, BotConfiguration.Upgraded(level), BotDifficultyTests.Rules(), lineups, default);
        Assert.Equal("team_skill", result.Action!.Value.GetProperty("type").GetString());
        var next = engine.Simulate(state, result.Action.Value, BotDifficultyTests.Rules(), lineups)!;
        Assert.False(new XiangqiRulesEngine().IsInCheck(next, Side.Black));
        if (!check)
        {
            Assert.DoesNotContain(new XiangqiRulesEngine().GenerateLegalActions(next), move => move.CapturedPieceId == target.PieceId);
            if (result.Action.Value.GetProperty("slot").GetInt32() == 1)
                Assert.Equal(target.PieceId, result.Action.Value.GetProperty("target").GetProperty("pieceId").GetGuid());
        }
    }

    // 24 reproducible starting boards, paired by colour; hold out indices 16–23 when tuning.
    internal static GameState Fixture(int index)
    {
        var state = AsymmetricBotTests.Position(index % 2 == 0 ? Side.Red : Side.Black);
        if (index % 3 == 0)
            state.Pieces.RemoveAll(p => p.Class is PieceClass.Cannon or PieceClass.Horse);
        if (index % 3 == 1)
            state.Pieces.RemoveAll(p => p.Side == Side.Black && p.Class == PieceClass.Elephant);
        if (index >= 6)
        {
            var soldier = state.Pieces.FirstOrDefault(p => p.Class == PieceClass.Soldier && p.Side == state.SideToMove);
            if (soldier is not null)
            {
                var delta = state.SideToMove == Side.Red ? 1 : -1;
                var point = soldier.Position!.Value;
                var to = new BoardPoint(point.X, point.Y + delta * (1 + index / 12));
                if (state.Pieces.All(p => p.Position != to)) soldier.Position = to;
            }
        }
        // IDs affect hash/ties and must remain stable between benchmark runs.
        var json = GameJson.Element(state).GetRawText();
        for (var i = 0; i < state.Pieces.Count; i++)
            json = json.Replace(state.Pieces[i].PieceId.ToString(), new Guid(i + 1, 0, 0, new byte[8]).ToString());
        using var document = JsonDocument.Parse(json);
        return GameJson.Read<GameState>(document);
    }

    private sealed class ExpiredClock : TimeProvider
    {
        private int _calls;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Increment(ref _calls) == 1 ? 0 : 1000;
    }
}
