using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class ReplayMoveAnalysisTests
{
    [Theory]
    [InlineData(0, 5)]
    [InlineData(24, 5)]
    [InlineData(25, 4)]
    [InlineData(74, 4)]
    [InlineData(75, 3)]
    [InlineData(149, 3)]
    [InlineData(150, 2)]
    [InlineData(299, 2)]
    [InlineData(300, 1)]
    public void Replay_rating_uses_the_engine_score_loss(int scoreLoss, int expectedRating)
    {
        const int playedScore = -50;
        var played = new ReplayMoveOption(playedScore, [], false, [], true);
        var recommended = played with { Score = playedScore + scoreLoss };
        var analysis = new ReplayMoveAnalysis(played, recommended, 2, 20, false);

        Assert.Equal(scoreLoss, analysis.ScoreLoss);
        Assert.Equal(expectedRating, analysis.Rating);
    }

    [Fact]
    public void Replay_annotations_distinguish_standout_ordinary_and_inaccurate_moves()
    {
        var played = new ReplayMoveOption(120, [], false, [], true);
        var comparison = new ReplayMoveAnalysis(played, played, 3, 30, false) { CompletedDepth = 3, AlternativeScore = -30 };
        Assert.Equal("!!", comparison.Annotation);
        Assert.Equal("!", (comparison with { AlternativeScore = 50 }).Annotation);
        Assert.Equal("!", (comparison with { CompletedDepth = 1 }).Annotation);
        Assert.Equal("=", (comparison with { ComparedOptions = 1 }).Annotation);
        Assert.Equal("=", Lose(25).Annotation);
        Assert.Equal("?!", Lose(75).Annotation);
        Assert.Equal("?", Lose(150).Annotation);
        Assert.Equal("??", Lose(300).Annotation);
        Assert.Null((comparison with { Recommended = null }).Annotation);

        ReplayMoveAnalysis Lose(int points) => comparison with { Recommended = played with { Score = played.Score + points } };
    }

    [Fact]
    public void Replay_rating_requires_a_completed_comparison_when_budget_runs_out()
    {
        var played = new ReplayMoveOption(100, [], false, [], true);
        var analysis = new ReplayMoveAnalysis(played, played, 1, 180, true);

        Assert.Null(analysis.ScoreLoss);
        Assert.Null(analysis.Rating);
        Assert.Equal(5, (analysis with { BudgetExhausted = false }).Rating);
        Assert.Null((analysis with { Recommended = null, BudgetExhausted = false }).Rating);
        Assert.Null((analysis with { Played = played with { Completed = false }, ComparedOptions = 2 }).Rating);
        Assert.Null((analysis with { Recommended = played with { Score = null }, ComparedOptions = 2 }).Rating);
        Assert.Equal(5, (analysis with { Recommended = played with { Score = 99 }, ComparedOptions = 2 }).Rating);
    }

    [Fact]
    public void Replay_compares_a_rook_blunder_with_a_legal_counter_line_without_changing_snapshot()
    {
        var state = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2, SideToMove = Side.Black };
        var rook = BotDifficultyTests.Piece(PieceClass.Rook, Side.Black, 0, 7, 7);
        state.Pieces.AddRange([
            BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
            BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0),
            rook,
            BotDifficultyTests.Piece(PieceClass.Horse, Side.Black, 6, 7, 4),
            BotDifficultyTests.Piece(PieceClass.Soldier, Side.Red, 0, 4, 1),
            BotDifficultyTests.Piece(PieceClass.Rook, Side.Red, 1, 4, 7),
            BotDifficultyTests.Piece(PieceClass.Soldier, Side.Red, 4, 6, 1)]);
        var played = GameJson.Element(new { type = "move", pieceId = rook.PieceId, to = new { x = 0, y = 4 } });
        var before = GameJson.Element(state);
        var engine = BotDifficultyTests.Engine();
        var rules = BotDifficultyTests.Rules();
        var lineups = BotDifficultyTests.Lineups();
        var analysis = engine.AnalyseReplayMove(state, played, rules, lineups, default);

        Assert.True(JsonElement.DeepEquals(played, analysis.Played.Variation[0].Action));
        Assert.Contains(rook.PieceId, analysis.Played.Variation[1].CapturedPieceIds);
        var recommended = Assert.IsType<HeroChess.Api.Services.ReplayMoveOption>(analysis.Recommended);
        Assert.True(recommended.Score > analysis.Played.Score);
        Assert.InRange(analysis.CompletedDepth, 2, 3);
        Assert.InRange(recommended.Variation.Length, 2, 7);
        var simulated = state;
        foreach (var step in recommended.Variation)
            simulated = Assert.IsType<GameState>(engine.Simulate(simulated, step.Action, rules, lineups));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
    }
}
