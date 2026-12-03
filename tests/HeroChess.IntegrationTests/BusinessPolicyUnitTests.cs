using System.Text.Json;
using HeroChess.Api.Services;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.Extensions.Options;
using Xunit;

namespace HeroChess.IntegrationTests;

// Pure policy tests: no host, database, clock or network is required.
public sealed class BusinessPolicyUnitTests
{
    private static readonly MatchRuntimeOptions Defaults = new();

    [Theory]
    [InlineData(1000, 1000, 1, 1016)]
    [InlineData(1000, 1000, 0.5, 1000)]
    [InlineData(1000, 1000, 0, 984)]
    [InlineData(1200, 1000, 1, 1208)]
    [InlineData(1200, 1000, 0.5, 1192)]
    [InlineData(1200, 1000, 0, 1176)]
    [InlineData(1000, 1200, 1, 1024)]
    [InlineData(1000, 1200, 0.5, 1008)]
    [InlineData(1000, 1200, 0, 992)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 1, 0, 0)]
    [InlineData(1000, 1400, 1, 1029)]
    public void Elo_uses_expected_score_actual_result_rounding_and_zero_floor(int own, int opponent, double score, int expected)
    {
        var policy = new RatingPolicy(Options.Create(Defaults));
        Assert.Equal(expected, policy.Calculate(own, opponent, score));
    }

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(16, 1008)]
    [InlineData(32, 1016)]
    [InlineData(1, 1000)] // 0.5 rounds to the nearest even integer.
    [InlineData(3, 1002)] // 1.5 rounds to the nearest even integer.
    public void Elo_honors_the_frozen_K_including_zero_and_halfway_rounding(int k, int expected)
    {
        Assert.Equal(expected, new RatingPolicy(Options.Create(Defaults)).Calculate(1000, 1000, 1, k));
    }

    [Theory]
    [InlineData("ranked", "completed", "red_win", "red", 10)]
    [InlineData("ranked", "completed", "red_win", "black", 0)]
    [InlineData("ranked", "completed", "black_win", "black", 10)]
    [InlineData("ranked", "completed", "black_win", "red", 0)]
    [InlineData("ranked", "completed", "draw", "red", 5)]
    [InlineData("ranked", "completed", "draw", "black", 5)]
    [InlineData("ranked", "active", null, "red", 0)]
    [InlineData("ranked", "cancelled", null, "red", 0)]
    [InlineData("bot", "completed", "red_win", "red", 0)]
    [InlineData("custom", "completed", "red_win", "red", 0)]
    public void Coin_rewards_only_eligible_completed_ranked_results(string mode, string status, string? result, string side, long expected)
    {
        Assert.Equal(expected, new RewardPolicy(Options.Create(Defaults)).Reward(mode, status, result, side));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(25, 7)]
    public void Coin_uses_frozen_rewards_including_zero(int winner, int draw)
    {
        var policy = new RewardPolicy(Options.Create(Defaults));
        Assert.Equal(winner, policy.Reward("ranked", "completed", "red_win", "red", winner, draw));
        Assert.Equal(draw, policy.Reward("ranked", "completed", "draw", "black", winner, draw));
    }

    [Theory]
    [InlineData(149, 5, 4, null)]
    [InlineData(150, 5, 4, "red_win")]
    [InlineData(150, 4, 5, "black_win")]
    [InlineData(150, 5, 5, "draw")]
    [InlineData(151, 5, 5, "draw")]
    public void Action_limit_compares_only_living_piece_SP_at_the_boundary(int actions, int redSp, int blackSp, string? expected)
    {
        var state = new GameState { CountedActions = actions };
        state.Pieces.Add(new PieceState { Side = Side.Red, Status = PieceStatus.Alive, SetupPoints = redSp });
        state.Pieces.Add(new PieceState { Side = Side.Black, Status = PieceStatus.Alive, SetupPoints = blackSp });
        state.Pieces.Add(new PieceState { Side = Side.Black, Status = PieceStatus.Captured, SetupPoints = 100 });
        MatchTurnRules.ApplyActionLimit(state, 150);
        Assert.Equal(expected, state.Result);
        Assert.Equal(expected is null ? null : "action_limit_sp", state.EndReason);
    }

    [Fact]
    public void Direct_match_result_has_priority_over_action_limit_SP()
    {
        var state = new GameState { CountedActions = 150, Result = "black_win", EndReason = "resign" };
        state.Pieces.Add(new PieceState { Side = Side.Red, Status = PieceStatus.Alive, SetupPoints = 100 });
        MatchTurnRules.ApplyActionLimit(state, 150);
        Assert.Equal("black_win", state.Result);
        Assert.Equal("resign", state.EndReason);
    }

    [Theory]
    [InlineData(FactionSkillHandler.Trap, 4, 5, false)]
    [InlineData(FactionSkillHandler.Trap, 5, 5, true)]
    [InlineData(FactionSkillHandler.Trap, 6, 5, true)]
    [InlineData(FactionSkillHandler.Forecast, 4, 5, false)]
    [InlineData(FactionSkillHandler.Forecast, 5, 5, true)]
    [InlineData(FactionSkillHandler.Rally, 4, 5, false)]
    [InlineData(FactionSkillHandler.Rally, 5, 5, true)]
    [InlineData(FactionSkillHandler.Forecast, 5, 8, false)]
    [InlineData(FactionSkillHandler.Forecast, 8, 8, true)]
    [InlineData(FactionSkillHandler.Trap, 0, 0, false)]
    [InlineData(FactionSkillHandler.Trap, 11, 12, false)]
    [InlineData("unknown", 11, 5, false)]
    public void Faction_eligibility_uses_configured_threshold_and_rejects_invalid_requirements(string key, int count, int required, bool expected)
    {
        Assert.Equal(expected, FactionSkillEligibility.CanUse(key, count,
            JsonSerializer.SerializeToElement(new { minNonSoldierFactionHeroes = required })));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"minNonSoldierFactionHeroes\":\"5\"}")]
    [InlineData("{\"minNonSoldierFactionHeroes\":5.5}")]
    public void Faction_eligibility_fails_closed_for_malformed_configuration(string json)
    {
        Assert.False(FactionSkillEligibility.CanUse(FactionSkillHandler.Trap, 11, JsonSerializer.Deserialize<JsonElement>(json)));
    }
}
