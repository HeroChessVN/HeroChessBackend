using HeroChess.Api.Services;
using HeroChess.Contracts;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class GameplayConfigurationValidationTests
{
    [Fact] public void LimitsStayInsideTheSupportedClassRanges()
    {
        var policies = GameplayParameterDefaults.Create();
        var invalid = GameplayConfigurationValidation.Validate(new()
            { MaxHorses = 9, MaxElephants = 1, MaxRooks = 5, MaxCannons = 6, MinSoldiers = 0, MaxSoldiers = 10 }, policies);
        foreach (var key in new[] { "maxHorses", "maxElephants", "maxRooks", "maxCannons", "minSoldiers", "maxSoldiers" })
            Assert.Equal("VALUE_OUTSIDE_POLICY", invalid[key]);
        Assert.Empty(GameplayConfigurationValidation.Validate(new()
            { MaxHorses = 8, MaxElephants = 8, MaxRooks = 4, MaxCannons = 5, MinSoldiers = 5, MaxSoldiers = 5 }, policies));
    }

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

    [Fact] public void PolicyMayExcludeCurrentValuesButMustAllowAValidConfiguration()
    {
        var policy = GameplayParameterDefaults.Create().ToDictionary();
        policy["maxRooks"] = new(2, 2);
        Assert.Empty(GameplayConfigurationValidation.ValidatePolicy(policy));
        policy["eloKFactor"] = new(17, 47, 8);
        policy["winnerCoinReward"] = new(1, 10, 6);
        policy["drawCoinReward"] = new(8, 10);
        policy["turnSeconds"] = new(1, 2, 0);
        policy.Remove("minSoldiers");
        var errors = GameplayConfigurationValidation.ValidatePolicy(policy);
        Assert.Equal("INVALID_POLICY", errors["turnSeconds"]);
        Assert.Equal("POLICY_REQUIRED", errors["minSoldiers"]);
        policy["turnSeconds"] = new(1, 2);
        policy["minSoldiers"] = new(1, 5);
        errors = GameplayConfigurationValidation.ValidatePolicy(policy);
        Assert.Equal("UNSUPPORTED_K_FACTOR", errors["eloKFactor"]);
        Assert.Equal("DRAW_EXCEEDS_WINNER_REWARD", errors["drawCoinReward"]);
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
