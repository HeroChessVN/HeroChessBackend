using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using System.Text.Json;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class AsymmetricBotTests
{
    [Theory]
    [InlineData("easy", Side.Red)] [InlineData("medium", Side.Red)] [InlineData("hard", Side.Red)]
    [InlineData("easy", Side.Black)] [InlineData("medium", Side.Black)] [InlineData("hard", Side.Black)]
    public void AllProfilesChooseLegalActionsWithTwentyAgainstSix(string difficulty, Side actor)
    {
        var state = Position(actor);
        var before = GameJson.Element(state);
        var bot = BotDifficultyTests.Engine();
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var decision = bot.Choose(Guid.Empty, state, BotConfiguration.ForRequest("bot", difficulty), rules, BotDifficultyTests.Lineups(), default);
        Assert.NotNull(decision.Action);
        Assert.NotNull(bot.Simulate(state, decision.Action.Value, rules, BotDifficultyTests.Lineups()));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
        Assert.Equal(26, state.Pieces.Select(x => x.PieceId).Distinct().Count());
    }

    [Fact]
    public void ForecastAndAnalysisUseDynamicPiecesAndPreserveSource()
    {
        var state = Position(Side.Red);
        var before = GameJson.Element(state);
        var bot = BotDifficultyTests.Engine();
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var lineups = BotDifficultyTests.Lineups();
        var forecast = GameJson.Element(bot.Forecast(state, rules, lineups, default, Side.Red));
        Assert.InRange(forecast.GetProperty("variation").GetArrayLength(), 1, 5);
        var move = new XiangqiRulesEngine().GenerateLegalActions(state)[0];
        var action = GameJson.Element(new { type = "move", pieceId = move.PieceId, to = new { x = move.To.X, y = move.To.Y } });
        var result = bot.AnalyseReplayMove(state, action, rules, lineups, default);
        Assert.Equal(BotEngine.ReplayAnalysisProfile, result.ProfileVersion);
        Assert.NotNull(result.Played.Score);
        Assert.True(result.Recommended!.Score >= result.Played.Score);
        Assert.InRange(result.Nodes, 1, BotEngine.ReplayNodeLimit);
        Assert.NotNull(bot.Simulate(state, result.Recommended.Variation[0].Action, rules, lineups));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => bot.AnalyseReplayMove(state, action, rules, lineups, cancelled.Token));
    }

    [Theory]
    [InlineData("easy")] [InlineData("medium")] [InlineData("hard")]
    public void MaximumFortyPieceBoardRespectsNodeBudgetAndChoosesLegalAction(string difficulty)
    {
        var state = Position(Side.Black);
        state.Pieces.RemoveAll(x => x.Side == Side.Black);
        foreach (var piece in state.Pieces.ToArray())
        {
            var point = piece.Position!.Value;
            state.Pieces.Add(BotDifficultyTests.Piece(piece.Class, Side.Black, 8 - point.X, 9 - point.Y, piece.SetupPoints));
        }
        Assert.Equal(40, state.Pieces.Count);
        var before = GameJson.Element(state);
        var engine = BotDifficultyTests.Engine();
        var config = BotConfiguration.ForRequest("bot", difficulty);
        var rules = BotDifficultyTests.Rules() with { ActionLimitPolicy = "draw" };
        var decision = engine.Choose(Guid.Empty, state, config, rules, BotDifficultyTests.Lineups(), default);
        Assert.NotNull(decision.Action);
        Assert.NotNull(engine.Simulate(state, decision.Action.Value, rules, BotDifficultyTests.Lineups()));
        Assert.InRange(decision.Nodes, 0, config.Limits.Nodes);
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
    }

    internal static GameState Position(Side turn)
    {
        var state = new GameState { PublicRiverStakes = true, SkillTimingVersion = 2, SideToMove = turn };
        void Add(PieceClass type, Side side, int x, int y, int sp) => state.Pieces.Add(BotDifficultyTests.Piece(type, side, x, y, sp));
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            int y = side == Side.Red ? 0 : 9;
            Add(PieceClass.General, side, 4, y, 0);
            Add(PieceClass.Advisor, side, 3, y, 1); Add(PieceClass.Advisor, side, 5, y, 1);
        }
        foreach (int x in new[] { 0, 2, 6, 8 }) Add(PieceClass.Elephant, Side.Red, x, 0, 2);
        foreach (var point in new[] { (1, 0), (7, 0), (0, 1), (2, 1) }) Add(PieceClass.Horse, Side.Red, point.Item1, point.Item2, 4);
        foreach (int x in new[] { 6, 8 }) Add(PieceClass.Cannon, Side.Red, x, 1, 6);
        foreach (int x in Enumerable.Range(1, 7)) Add(PieceClass.Soldier, Side.Red, x, 3, 1);
        foreach (int x in new[] { 2, 4, 6 }) Add(PieceClass.Soldier, Side.Black, x, 6, 1);
        return state;
    }
}
