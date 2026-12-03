using System.Text.Json;
using HeroChess.Rules;
using HeroChess.Rules.Effects;
using HeroChess.Rules.Skills;
using Xunit;

namespace HeroChess.Rules.Tests;

/// <summary>
/// Tests for ThanhHandler (Thành Command Skill).
/// </summary>
public sealed class ThanhHandlerTests
{
    private static GameState MakeState() => new()
    {
        StateSchemaVersion = 4,
        SideToMove = Side.Red,
        EffectInstances = new List<EffectInstance>(),
        ProcessedTurns = new Dictionary<Side, List<int>> { [Side.Red] = new(), [Side.Black] = new() },
        StakeMetadata = new Dictionary<Guid, StakeMetadata>(),
        SkillStates = new Dictionary<Side, List<SkillState>>
        {
            [Side.Red] = new() { new(1, Guid.NewGuid(), null, 0, SkillKeys.Thanh) },
            [Side.Black] = new()
        },
        ObstacleMetadata = new Dictionary<Guid, ObstacleMetadata>()
    };

    private static JsonElement Target(int x, int y) =>
        JsonSerializer.SerializeToElement(new { position = new { x, y } });

    private static CommandSkillContext Context(GameState state, Side side = Side.Red) =>
        new(state, side, 1, Guid.NewGuid(), SkillKeys.Thanh, 2, Target(0, 0));

    private static ThanhHandler Handler() => new();

    [Fact]
    public void Execute_creates_Thanh_obstacle()
    {
        var state = MakeState();
        var ctx = Context(state);
        var result = Handler().Execute(ctx);

        Assert.True(result.Accepted);
        Assert.Single(result.State.Obstacles, o => o.Kind == SkillKeys.ObstacleKindThanh);
    }

    [Fact]
    public void Execute_Thanh_has_remaining_lifetime_6()
    {
        var state = MakeState();
        var ctx = Context(state, Side.Red);
        var result = Handler().Execute(ctx);

        var thanh = result.State.Obstacles.Single(o => o.Kind == SkillKeys.ObstacleKindThanh);
        Assert.Equal(6, thanh.RemainingLifetime);
    }

    [Fact]
    public void Execute_Thanh_placed_on_own_half()
    {
        var state = MakeState();
        // Red's half: y = 0..4
        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Thanh, 2, Target(0, 0));
        var result = Handler().Execute(ctx);

        Assert.True(result.Accepted);
    }

    [Fact]
    public void Execute_Thanh_rejected_on_enemy_half()
    {
        var state = MakeState();
        // Red trying to place Thành on Black's half: y >= 5
        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Thanh, 2, Target(0, 5));
        var result = Handler().Execute(ctx);

        Assert.False(result.Accepted);
        Assert.Equal("WRONG_HALF", result.Error!.Code);
    }

    [Fact]
    public void Execute_Thanh_rejected_on_occupied_cell()
    {
        var state = MakeState();
        // Add a Red piece at (0,0)
        state.Pieces.Add(new PieceState { PieceId = Guid.NewGuid(), Class = PieceClass.Soldier, Side = Side.Red, Position = new BoardPoint(0, 0) });

        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Thanh, 2, Target(0, 0));
        var result = Handler().Execute(ctx);

        Assert.False(result.Accepted);
        Assert.Equal("CELL_OCCUPIED", result.Error!.Code);
    }

    [Fact]
    public void Execute_Thanh_rejected_off_board()
    {
        var state = MakeState();
        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Thanh, 2, Target(-1, 0));
        var result = Handler().Execute(ctx);

        Assert.False(result.Accepted);
        Assert.Equal("INVALID_POSITION", result.Error!.Code);
    }

    [Fact]
    public void Execute_Thanh_Black_on_own_half()
    {
        var state = MakeState();
        // Black's half: y = 5..9
        var ctx = new CommandSkillContext(state, Side.Black, 1, Guid.NewGuid(),
            SkillKeys.Thanh, 2, Target(0, 5));
        var result = Handler().Execute(ctx);

        Assert.True(result.Accepted);
    }
}

/// <summary>
/// Tests for RaoHandler (Rào Command Skill).
/// </summary>
public sealed class RaoHandlerTests
{
    private static GameState MakeState() => new()
    {
        StateSchemaVersion = 4,
        SideToMove = Side.Red,
        EffectInstances = new List<EffectInstance>(),
        ProcessedTurns = new Dictionary<Side, List<int>> { [Side.Red] = new(), [Side.Black] = new() },
        StakeMetadata = new Dictionary<Guid, StakeMetadata>(),
        SkillStates = new Dictionary<Side, List<SkillState>>
        {
            [Side.Red] = new() { new(1, Guid.NewGuid(), null, 0, SkillKeys.Rao) },
            [Side.Black] = new()
        },
        ObstacleMetadata = new Dictionary<Guid, ObstacleMetadata>()
    };

    private static JsonElement Target(int x, int y) =>
        JsonSerializer.SerializeToElement(new { position = new { x, y } });

    private static CommandSkillContext Context(GameState state, Side side = Side.Red) =>
        new(state, side, 1, Guid.NewGuid(), SkillKeys.Rao, 1, Target(0, 0));

    private static RaoHandler Handler() => new();

    [Fact]
    public void Execute_creates_Rao_obstacle()
    {
        var state = MakeState();
        var ctx = Context(state);
        var result = Handler().Execute(ctx);

        Assert.True(result.Accepted);
        Assert.Single(result.State.Obstacles, o => o.Kind == SkillKeys.ObstacleKindRao);
    }

    [Fact]
    public void Execute_Rao_has_remaining_lifetime_4()
    {
        var state = MakeState();
        var ctx = Context(state);
        var result = Handler().Execute(ctx);

        var rao = result.State.Obstacles.Single(o => o.Kind == SkillKeys.ObstacleKindRao);
        Assert.Equal(4, rao.RemainingLifetime);
    }

    [Fact]
    public void Execute_Rao_placed_on_own_half()
    {
        var state = MakeState();
        var ctx = Context(state, Side.Red);
        var result = Handler().Execute(ctx);

        Assert.True(result.Accepted);
    }

    [Fact]
    public void Execute_Rao_rejected_on_enemy_half()
    {
        var state = MakeState();
        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Rao, 1, Target(0, 5));
        var result = Handler().Execute(ctx);

        Assert.False(result.Accepted);
        Assert.Equal("WRONG_HALF", result.Error!.Code);
    }

    [Fact]
    public void Execute_Rao_rejected_on_occupied_cell()
    {
        var state = MakeState();
        state.Pieces.Add(new PieceState { PieceId = Guid.NewGuid(), Class = PieceClass.Soldier, Side = Side.Red, Position = new BoardPoint(0, 0) });

        var ctx = new CommandSkillContext(state, Side.Red, 1, Guid.NewGuid(),
            SkillKeys.Rao, 1, Target(0, 0));
        var result = Handler().Execute(ctx);

        Assert.False(result.Accepted);
        Assert.Equal("CELL_OCCUPIED", result.Error!.Code);
    }
}
