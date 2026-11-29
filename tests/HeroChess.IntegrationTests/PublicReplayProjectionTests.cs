using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class PublicReplayProjectionTests
{
    [Fact]
    public void Public_replay_hides_both_sides_traps_without_changing_participant_projection()
    {
        var state = new GameState { PublicRiverStakes = true };
        state.RiverSnares.Add(new RiverSnare(Side.Red, new BoardPoint(1, 4), 10));
        state.RiverSnares.Add(new RiverSnare(Side.Black, new BoardPoint(2, 5), 10));
        var stored = GameJson.Element(state);
        var publicState = MatchStateProjection.State(stored, null);
        Assert.Empty(publicState.GetProperty("riverSnares").EnumerateArray());
        Assert.Single(MatchStateProjection.State(stored, Side.Red).GetProperty("riverSnares").EnumerateArray());
        Assert.Single(MatchStateProjection.State(stored, Side.Black).GetProperty("riverSnares").EnumerateArray());
        Assert.Equal(2, stored.GetProperty("riverSnares").GetArrayLength());
    }
}
