using HeroChess.Api.Services;
using HeroChess.Contracts;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class GameplayConfigurationValidationTests
{
    [Fact] public void MissingConfigurationOrPolicyReturnsValidationError()
    {
        Assert.Equal("REQUIRED", GameplayConfigurationValidation.Validate(null, GameplayParameterDefaults.Create())["configuration"]);
        Assert.Equal("REQUIRED", GameplayConfigurationValidation.Validate(new(), null)["parameterPolicy"]);
        var policies = GameplayParameterDefaults.Create().ToDictionary(x => x.Key, x => x.Value);
        policies["turnSeconds"] = null!;
        Assert.Equal("POLICY_REQUIRED", GameplayConfigurationValidation.Validate(new(), policies)["turnSeconds"]);
    }

    [Theory]
    [InlineData("GENERAL", 0, 10, true)]
    [InlineData("ROOK", 0, 10, false)]
    [InlineData("HORSE", 11, 10, false)]
    [InlineData("HORSE", 11, 12, true)]
    [InlineData("GENERAL", 1000000, 10, false)]
    public void HeroSpUsesBusinessMaximum(string type, int sp, int maximum, bool accepted)
    {
        if (accepted) Assert.Equal(sp, AdminValidation.RequireSetupPoints(type, sp, maximum));
        else
        {
            var error = Assert.Throws<HeroChess.Api.Infrastructure.ApiException>(() => AdminValidation.RequireSetupPoints(type, sp, maximum));
            Assert.DoesNotContain("32767", error.Message);
        }
    }

    [Fact] public void ApprovedDefaultsAreValid() =>
        Assert.Empty(GameplayConfigurationValidation.Validate(new(), GameplayParameterDefaults.Create()));

    [Fact] public void NarrowingPolicyDoesNotClampValue()
    {
        var policies = GameplayParameterDefaults.Create().ToDictionary(x => x.Key, x => x.Value);
        policies["heroSpMaximum"] = new(1, 8);
        Assert.Equal("VALUE_OUTSIDE_POLICY", GameplayConfigurationValidation.Validate(new(), policies)["heroSpMaximum"]);
    }

    [Fact] public void InvalidPolicyAndRewardAreRejected()
    {
        var policies = GameplayParameterDefaults.Create().ToDictionary(x => x.Key, x => x.Value);
        policies["turnSeconds"] = new(120, 30);
        var errors = GameplayConfigurationValidation.Validate(new() { WinnerCoinReward = 5, DrawCoinReward = 10 }, policies);
        Assert.Equal("INVALID_POLICY", errors["turnSeconds"]);
        Assert.Equal("DRAW_EXCEEDS_WINNER_REWARD", errors["drawCoinReward"]);
    }
}
