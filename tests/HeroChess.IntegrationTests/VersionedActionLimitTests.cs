using System.Text.Json;
using HeroChess.Api.Services;
using HeroChess.Rules;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class VersionedActionLimitTests
{
    [Fact] public void NewPolicyDrawsEvenWithMaterialAdvantage()
    {
        var state = new GameState { CountedActions = 150 };
        state.Pieces.Add(new PieceState { Side = Side.Red, SetupPoints = 10 });
        MatchTurnRules.ApplyActionLimit(state, 150, "draw");
        Assert.Equal("draw", state.Result);
        Assert.Equal("action_limit_draw", state.EndReason);
    }
    [Fact] public void DirectWinHasPriorityOverLimit()
    {
        var state = new GameState { CountedActions = 150, Result = "red_win", EndReason = "checkmate" };
        MatchTurnRules.ApplyActionLimit(state, 150, "draw");
        Assert.Equal("red_win", state.Result);
        Assert.Equal("checkmate", state.EndReason);
    }
    [Fact] public void LegacySnapshotWithoutPolicyKeepsMaterialRule()
    {
        var rules = JsonSerializer.Deserialize<RulesetSnapshot>("""
            {"Code":"legacy","SetupBudget":50,"TurnSeconds":90,"ActionLimit":150,"Config":{},
             "RatingPolicyVersion":"v1","RewardPolicyVersion":"v1","EloKFactor":32,"WinnerCoinReward":10,"DrawCoinReward":5}
            """);
        Assert.Equal("remaining_sp", rules!.ActionLimitPolicy);
        var state = new GameState { CountedActions = 150 };
        state.Pieces.Add(new PieceState { Side = Side.Red, SetupPoints = 10 });
        MatchTurnRules.ApplyActionLimit(state, rules.ActionLimit, rules.ActionLimitPolicy);
        Assert.Equal("red_win", state.Result);
    }
}
