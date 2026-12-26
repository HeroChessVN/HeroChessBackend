using System.Text.Json;
using System.Net.Http.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using HeroChess.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests
{
    [Fact]
    public void ImpossibleReplayMoveCannotProduceAdviceOrChangeSnapshot()
    {
        var state = new GameState { SideToMove = Side.Red };
        state.Pieces.AddRange([BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
            BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0)]);
        var before = GameJson.Element(state);
        var invalid = GameJson.Element(new { type = "move", pieceId = Guid.Empty, to = new { x = 4, y = 0 } });
        Assert.Throws<InvalidDataException>(() => BotDifficultyTests.Engine().AnalyseReplayMove(state, invalid,
            BotDifficultyTests.Rules(), BotDifficultyTests.Lineups(), default));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
    }

    [Fact]
    public async Task Replay_persists_completed_endgame_once_for_both_players()
    {
        var red = await CreatePlayerWithLineup();
        var black = await CreatePlayerWithLineup();
        const string tickets = "/api/v1/matchmaking/tickets";
        await Post<MatchmakingTicketDto>(red.Client, tickets, new CreateMatchmakingTicketRequest("ranked"));
        var id = (await Post<MatchmakingTicketDto>(black.Client, tickets, new CreateMatchmakingTicketRequest("ranked"))).MatchId!.Value;
        await Select(red, id);
        await Select(black, id);
        var url = $"/api/v1/matches/{id}";
        (await red.Client.PostAsync(url + "/confirm", null)).EnsureSuccessStatusCode();
        (await black.Client.PostAsync(url + "/confirm", null)).EnsureSuccessStatusCode();
        var moves = await red.Client.GetFromJsonAsync<LegalMoveDto[]>(url + "/legal-actions", Json);
        await Post<MatchCommandResultDto>(red.Client, url + "/commands", Command(0, moves![0]));
        await Post<MatchCommandResultDto>(black.Client, url + "/commands", new MatchCommandRequest(Guid.NewGuid(), 1, GameJson.Element(new { type = "resign" })));

        // Use a small deterministic endgame so even an instrumented CI run completes the search.
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actions = await db.MatchActions.Where(a => a.MatchId == id).OrderBy(a => a.SequenceNo).ToListAsync();
        var state = new GameState { SideToMove = Side.Red, PublicRiverStakes = true, SkillTimingVersion = 2 };
        var pawn = BotDifficultyTests.Piece(PieceClass.Soldier, Side.Red, 0, 4, 1);
        state.Pieces.AddRange([pawn, BotDifficultyTests.Piece(PieceClass.General, Side.Red, 3, 0, 0),
            BotDifficultyTests.Piece(PieceClass.General, Side.Black, 5, 9, 0)]);
        actions[0].StateAfter = GameJson.Document(state);
        actions[1].RequestPayload = GameJson.Document(new { type = "move", pieceId = pawn.PieceId, to = new { x = 0, y = 5 } });
        pawn.Position = new(0, 5);
        state.SideToMove = Side.Black;
        actions[1].StateAfter = GameJson.Document(state);
        await db.SaveChangesAsync();

        var path = url + "/replay/1/analysis";
        var pair = await Task.WhenAll(red.Client.GetFromJsonAsync<JsonElement>(path), black.Client.GetFromJsonAsync<JsonElement>(path));
        Assert.True(JsonElement.DeepEquals(pair[0], pair[1]));
        var json = await db.Database.SqlQuery<string>($"SELECT analysis_data::text AS \"Value\" FROM hero_chess.match_action_analysis WHERE match_id={id}").SingleAsync();
        Console.WriteLine($"Replay JSONB text bytes={System.Text.Encoding.UTF8.GetByteCount(json)}");
        // JSONB uses string sides, MVC uses numeric enum values. Compare the full HTTP representation.
        var restored = JsonSerializer.Deserialize<ReplayMoveAnalysis>(json, GameJson.Options);
        Assert.True(JsonElement.DeepEquals(pair[0], JsonSerializer.SerializeToElement(restored, Json)));
    }
}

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
        Assert.Null((comparison with { ComparedOptions = 1 }).Annotation);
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
        Assert.Null((analysis with { BudgetExhausted = false }).Rating);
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
        if (!analysis.BudgetExhausted) Assert.Equal("bad_trade", analysis.Feedback);
        Assert.InRange(analysis.CompletedDepth, 2, 3);
        Assert.InRange(recommended.Variation.Length, 2, 7);
        var simulated = state;
        foreach (var step in recommended.Variation)
            simulated = Assert.IsType<GameState>(engine.Simulate(simulated, step.Action, rules, lineups));
        Assert.True(JsonElement.DeepEquals(before, GameJson.Element(state)));
    }
}
