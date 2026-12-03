using HeroChess.Rules;
using HeroChess.Rules.Effects;
using Xunit;

namespace HeroChess.Rules.Tests;

public sealed class EffectEnforcementTests
{
    private readonly XiangqiRulesEngine _rules = new();

    [Theory]
    [InlineData(EffectStateValue.Active, Side.Black, false)]
    [InlineData(EffectStateValue.Active, Side.Red, true)]
    [InlineData(EffectStateValue.Disabled, Side.Black, true)]
    [InlineData(EffectStateValue.Ended, Side.Black, true)]
    public void Area_snapshot_respects_active_position_control(EffectStateValue status, Side controller, bool allowed)
    {
        var rook = Piece(PieceClass.Rook, Side.Red, 0, 2);
        var target = new BoardPoint(0, 4);
        var state = State(rook);
        var effect = EffectFactory.Create(Guid.NewGuid(), "test.area", Guid.NewGuid(), Side.Black, 1, 3,
            [target], new Dictionary<BoardPoint, Side> { [target] = controller },
            new Dictionary<string, object?> { ["kind"] = "terrain" });
        effect.State = status;
        effect.PendingController = Side.Red;
        state.EffectInstances.Add(effect);

        Assert.Equal(allowed, _rules.GenerateLegalActions(state).Any(m => m.PieceId == rook.PieceId && m.To == target));
    }

    [Fact]
    public void Stake_obstacle_blocks_cannon_screen_unchanged()
    {
        var cannon = Piece(PieceClass.Cannon, Side.Red, 0, 2);
        var screen = Piece(PieceClass.Soldier, Side.Red, 0, 3);
        var target = Piece(PieceClass.Rook, Side.Black, 0, 6);
        var state = State(cannon, screen, target);

        // Stake at (0,4) — additional "screen" for cannon
        state.Obstacles.Add(new ObstacleState(Guid.NewGuid(), new BoardPoint(0, 4), "stake"));

        var moves = _rules.GenerateLegalActions(state)
            .Where(x => x.PieceId == cannon.PieceId)
            .ToList();

        // Cannon path: 0,2 → 0,3(screen) → 0,4(stake) → 0,5 → 0,6(target)
        // With one piece screen (0,3) and one stake (0,4): 2 occupied squares after screen
        // → NOT a valid capture. This verifies stake behavior is unchanged.
        Assert.DoesNotContain(moves, x => x.To == new BoardPoint(0, 6));
    }

    [Fact]
    public void Base_movement_unchanged_without_effects()
    {
        // Rook at (0, 3). Enemy at (5, 3) blocks the rook's path.
        // Rook can capture at (5, 3) but NOT continue to (8, 3) since enemy is there.
        var rook = Piece(PieceClass.Rook, Side.Red, 0, 3);
        var enemy = Piece(PieceClass.Soldier, Side.Black, 5, 3);
        var state = State(rook, enemy);

        var moves = _rules.GenerateLegalActions(state)
            .Where(x => x.PieceId == rook.PieceId)
            .ToList();

        // Capture is legal
        Assert.Contains(moves, x => x.To == new BoardPoint(5, 3) && x.CapturedPieceId == enemy.PieceId);
        // (4,3) is before the blocker — legal
        Assert.Contains(moves, x => x.To == new BoardPoint(4, 3));
        // (0,3) itself is NOT a move — you can't move to where you already are
        Assert.DoesNotContain(moves, x => x.To == new BoardPoint(0, 3));
    }

    private static GameState State(params PieceState[] pieces)
    {
        var state = new GameState();
        state.Pieces.AddRange(pieces);
        if (!pieces.Any(x => x.Class == PieceClass.General && x.Side == Side.Red))
            state.Pieces.Add(Piece(PieceClass.General, Side.Red, 3, 0));
        if (!pieces.Any(x => x.Class == PieceClass.General && x.Side == Side.Black))
            state.Pieces.Add(Piece(PieceClass.General, Side.Black, 5, 9));
        return state;
    }

    private static PieceState Piece(PieceClass pieceClass, Side side, int x, int y) => new()
    {
        PieceId = Guid.NewGuid(),
        HeroId = Guid.NewGuid(),
        Class = pieceClass,
        Side = side,
        Position = new BoardPoint(x, y),
        StartPosition = new BoardPoint(x, y),
        SetupPoints = 1
    };
}
