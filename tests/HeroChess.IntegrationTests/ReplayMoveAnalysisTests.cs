using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Rules;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class ReplayMoveAnalysisTests
{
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
        Assert.InRange(recommended.Variation.Length, 2, 3);
        var simulated = state;
        foreach (var step in recommended.Variation)
            simulated = Assert.IsType<GameState>(engine.Simulate(simulated, step.Action, rules, lineups));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
    }
}
