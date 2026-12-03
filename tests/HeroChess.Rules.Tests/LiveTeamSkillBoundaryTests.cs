using System.Text.Json;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Xunit;

namespace HeroChess.Rules.Tests;

// Current catalogue skills only. Legacy handlers have separate compatibility tests.
public sealed class LiveTeamSkillBoundaryTests
{
    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);
    private static ICommandSkillHandler Handler(string key) => key switch
    {
        SkillKeys.Thanh => new ThanhHandler(), SkillKeys.Rao => new RaoHandler(),
        SkillKeys.Khien => new KhienHandler(), _ => new FactionSkillHandler(key)
    };
    private static CommandSkillContext Context(GameState state, string key, JsonElement target, JsonElement? parameters = null) =>
        new(state, state.SideToMove, 1, Guid.NewGuid(), key, 7, target,
            parameters ?? Json("{\"durationTurns\":6,\"rootDurationTurns\":4}"));
    private static GameState State(Side side = Side.Red) => new() { SkillTimingVersion = 2, SideToMove = side };
    private static void Rejected(GameState state, string key, JsonElement target, string error, JsonElement? parameters = null)
    {
        var before = JsonSerializer.Serialize(state);
        var result = Handler(key).Execute(Context(state, key, target, parameters));
        Assert.False(result.Accepted); Assert.Equal(error, result.Error!.Code);
        Assert.Same(state, result.State); Assert.Empty(result.Events); Assert.Null(result.CooldownTurns);
        Assert.Equal(before, JsonSerializer.Serialize(state));
    }
    public static IEnumerable<object[]> BadStructureTargets()
    {
        string[] targets = ["null", "[]", "{}", "{\"position\":null}", "{\"position\":[]}",
            "{\"position\":{}}", "{\"position\":{\"x\":\"0\",\"y\":0}}", "{\"position\":{\"x\":0.5,\"y\":0}}",
            "{\"position\":{\"x\":2147483648,\"y\":0}}", "{\"position\":{\"x\":0}}",
            "{\"position\":{\"x\":0,\"y\":null}}", "{\"position\":{\"x\":0,\"y\":0.5}}",
            "{\"position\":{\"x\":0,\"y\":2147483648}}"];
        foreach (var key in new[] { SkillKeys.Thanh, SkillKeys.Rao }) foreach (var target in targets) yield return [key, target];
    }
    [Theory, MemberData(nameof(BadStructureTargets))]
    public void Structure_rejects_malformed_coordinates_without_spending_resources(string key, string target) =>
        Rejected(State(), key, Json(target), "INVALID_TARGET");

    [Theory]
    [InlineData(SkillKeys.Thanh, -1, 0)] [InlineData(SkillKeys.Thanh, 9, 0)]
    [InlineData(SkillKeys.Thanh, 0, -1)] [InlineData(SkillKeys.Thanh, 0, 10)]
    [InlineData(SkillKeys.Rao, -1, 0)] [InlineData(SkillKeys.Rao, 9, 0)]
    [InlineData(SkillKeys.Rao, 0, -1)] [InlineData(SkillKeys.Rao, 0, 10)]
    public void Structure_rejects_each_off_board_edge(string key, int x, int y) =>
        Rejected(State(), key, JsonSerializer.SerializeToElement(new { position = new { x, y } }), "INVALID_POSITION");

    [Theory]
    [InlineData(SkillKeys.Thanh, Side.Red, 5)] [InlineData(SkillKeys.Thanh, Side.Black, 4)]
    [InlineData(SkillKeys.Rao, Side.Red, 5)] [InlineData(SkillKeys.Rao, Side.Black, 4)]
    public void Structure_cannot_be_placed_on_enemy_half(string key, Side side, int y) =>
        Rejected(State(side), key, JsonSerializer.SerializeToElement(new { position = new { x = 4, y } }), "WRONG_HALF");

    public static IEnumerable<object[]> InvalidLifetimes()
    {
        foreach (var key in new[] { SkillKeys.Thanh, SkillKeys.Rao, SkillKeys.Khien, FactionSkillHandler.Trap, FactionSkillHandler.Rally })
            foreach (var parameters in new[] { "null", "{}", "{\"durationTurns\":0}", "{\"durationTurns\":-1}", "{\"durationTurns\":1.5}", "{\"durationTurns\":2147483647}" })
                yield return [key, parameters];
    }
    [Theory, MemberData(nameof(InvalidLifetimes))]
    public void Invalid_frozen_lifetime_is_rejected_before_target_validation(string key, string parameters) =>
        Rejected(State(), key, Json("{}"), "INVALID_SKILL_CONFIG", Json(parameters));

    [Theory]
    [InlineData(SkillKeys.Thanh, Side.Red, 4)] [InlineData(SkillKeys.Thanh, Side.Black, 5)]
    [InlineData(SkillKeys.Rao, Side.Red, 4)] [InlineData(SkillKeys.Rao, Side.Black, 5)]
    public void Structure_uses_frozen_lifetime_and_records_placer_and_creation_event(string key, Side side, int y)
    {
        var state = State(side); state.TurnIndex = 10;
        var result = Handler(key).Execute(Context(state, key, JsonSerializer.SerializeToElement(new { position = new { x = 4, y } })));
        Assert.True(result.Accepted); Assert.Empty(state.Obstacles);
        var obstacle = Assert.Single(result.State.Obstacles);
        Assert.Equal(new BoardPoint(4, y), obstacle.Position); Assert.Equal(6, obstacle.RemainingLifetime);
        Assert.Equal(10, obstacle.CreatedAtTurn); Assert.Equal(side, result.State.ObstacleMetadata[obstacle.ObstacleId].Placer);
        Assert.Equal(key == SkillKeys.Thanh ? SkillKeys.ObstacleKindThanh : SkillKeys.ObstacleKindRao, obstacle.Kind);
        Assert.True(CommandSkillTestHelpers.EventHasType(Assert.Single(result.Events), "obstacle.created"));
    }

    [Theory]
    [InlineData("null")] [InlineData("[]")] [InlineData("{}")]
    [InlineData("{\"pieceId\":5}")] [InlineData("{\"pieceId\":\"bad-guid\"}")]
    [InlineData("{\"pieceId\":null}")]
    public void Shield_rejects_malformed_piece_identity(string target) => Rejected(State(), SkillKeys.Khien, Json(target), "INVALID_TARGET");

    [Theory]
    [InlineData("missing")] [InlineData("enemy")] [InlineData("captured")] [InlineData("no-position")]
    public void Shield_only_targets_a_living_positioned_ally(string scenario)
    {
        var state = State(); var piece = new PieceState { PieceId = Guid.NewGuid(), Side = scenario == "enemy" ? Side.Black : Side.Red,
            Class = PieceClass.General, Status = PieceStatus.Alive, Position = new(4, 0) };
        if (scenario == "captured") piece.Status = PieceStatus.Captured;
        if (scenario == "no-position") piece.Position = null;
        if (scenario != "missing") state.Pieces.Add(piece);
        Rejected(state, SkillKeys.Khien, JsonSerializer.SerializeToElement(new { pieceId = piece.PieceId }), "INVALID_TARGET");
    }

    public static IEnumerable<object[]> BadTrapTargets()
    {
        foreach (var target in new[] { "null", "[]", "{}", "{\"positions\":null}", "{\"positions\":{}}", "{\"positions\":[]}",
            "{\"positions\":[{},{}]}", "{\"positions\":[{},{},{},{}]}" }) yield return [target];
        foreach (var point in new[] { "null", "[]", "{}", "{\"x\":null,\"y\":4}", "{\"x\":0.5,\"y\":4}",
            "{\"x\":2147483648,\"y\":4}", "{\"x\":0}", "{\"x\":0,\"y\":null}", "{\"x\":0,\"y\":4.5}",
            "{\"x\":0,\"y\":2147483648}", "{\"x\":-1,\"y\":4}", "{\"x\":9,\"y\":4}", "{\"x\":0,\"y\":3}",
            "{\"x\":0,\"y\":6}", "{\"x\":1,\"y\":4}" })
            yield return ["{\"positions\":[{\"x\":1,\"y\":4},{\"x\":2,\"y\":5}," + point + "]}"];
    }
    [Theory, MemberData(nameof(BadTrapTargets))]
    public void Tran_traps_reject_bad_count_coordinates_and_duplicates_atomically(string target) =>
        Rejected(State(), FactionSkillHandler.Trap, Json(target), "INVALID_TARGET");

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"rootDurationTurns\":0}")]
    [InlineData("{\"rootDurationTurns\":2147483647}")]
    public void Tran_traps_require_a_valid_root_lifetime(string root)
    {
        var parameters = JsonSerializer.Deserialize<Dictionary<string, int>>(root)!; parameters["durationTurns"] = 6;
        Rejected(State(), FactionSkillHandler.Trap, Json("{}"), "INVALID_SKILL_CONFIG", JsonSerializer.SerializeToElement(parameters));
    }

    [Theory]
    [InlineData(1, 6)] [InlineData(2, 7)]
    public void Tran_traps_respect_timing_version_and_leave_original_state_untouched(int version, int expiry)
    {
        var state = new GameState { SkillTimingVersion = version, SideToMove = Side.Red };
        var result = Handler(FactionSkillHandler.Trap).Execute(Context(state, FactionSkillHandler.Trap,
            Json("{\"positions\":[{\"x\":0,\"y\":4},{\"x\":8,\"y\":5},{\"x\":4,\"y\":4}]}")));
        Assert.True(result.Accepted); Assert.Empty(state.RiverSnares); Assert.Equal(3, result.State.RiverSnares.Count);
        Assert.All(result.State.RiverSnares, trap => { Assert.Equal(expiry, trap.ExpiresAt); Assert.Equal(4, trap.RootDurationTurns); });
    }

    [Fact]
    public void Tay_Son_rally_buffs_only_living_allied_soldiers()
    {
        var state = State();
        foreach (var (side, kind, status) in new[] { (Side.Red, PieceClass.Soldier, PieceStatus.Alive),
            (Side.Black, PieceClass.Soldier, PieceStatus.Alive), (Side.Red, PieceClass.Rook, PieceStatus.Alive),
            (Side.Red, PieceClass.Soldier, PieceStatus.Captured) })
            state.Pieces.Add(new PieceState { PieceId = Guid.NewGuid(), Side = side, Class = kind, Status = status, Position = new(0, 3) });
        var result = Handler(FactionSkillHandler.Rally).Execute(Context(state, FactionSkillHandler.Rally, Json("{}")));
        Assert.True(result.Accepted); Assert.All(state.Pieces, p => Assert.Empty(p.Effects));
        var effect = Assert.Single(result.State.Pieces[0].Effects);
        Assert.Equal(FactionSkillHandler.Rally, effect.Code); Assert.Equal(6, effect.RemainingTurns);
        Assert.All(result.State.Pieces.Skip(1), p => Assert.Empty(p.Effects));
    }

    [Theory]
    [InlineData(FactionSkillHandler.Trap, true)] [InlineData(FactionSkillHandler.Forecast, true)]
    [InlineData(FactionSkillHandler.Rally, true)] [InlineData("retired-or-unknown", false)]
    public void Only_three_current_faction_keys_are_recognized(string key, bool expected) =>
        Assert.Equal(expected, FactionSkillHandler.IsNewFactionSkill(key));
}
