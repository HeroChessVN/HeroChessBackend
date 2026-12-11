using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Rules.Skills;
using System.Text.Json;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class ReleaseBalanceValidationTests
{
    [Fact]
    public void SerializedReleaseKeepsFactionMetadataWhenLiveCatalogChanges()
    {
        var faction = new Faction { Id = Guid.NewGuid(), Code = "tran", Name = "Trần" };
        var balance = new ReleaseBalance(Array.Empty<Hero>(), Array.Empty<TeamSkill>(), Array.Empty<HeroFaction>(), new[] { faction });
        using var snapshot = HeroChess.Api.Infrastructure.GameJson.Document(balance);
        faction.Code = "changed"; faction.Name = "Changed";
        var restored = HeroChess.Api.Infrastructure.GameJson.Read<ReleaseBalance>(snapshot);
        Assert.Equal("tran", Assert.Single(restored.FactionDefinitions!).Code);
        Assert.Equal("Trần", Assert.Single(restored.FactionDefinitions!).Name);
    }

    [Fact]
    public void InvalidAdvisorBindingAndUnknownMovementAreRejectedBeforePublish()
    {
        var hero = new Hero { Id = Guid.NewGuid(), ClassCode = "ROOK", IsEnabled = true,
            Trait = new HeroTrait { Kind = "active", ImplementationKey = SkillKeys.LeLaiSwapGeneral,
                Parameters = JsonDocument.Parse("{\"cooldownTurns\":3}") } };
        var balance = new ReleaseBalance(new[] { hero }, Array.Empty<TeamSkill>(), Array.Empty<HeroFaction>());
        Assert.Contains($"HERO_TRAIT_CLASS:{hero.Id}", GameReleaseService.ValidateBalance(balance, 2));
        hero.Trait.Kind = "special_move"; hero.Trait.ImplementationKey = "unknown.movement";
        Assert.Contains($"UNSUPPORTED_HERO_TRAIT:{hero.Id}", GameReleaseService.ValidateBalance(balance, 2));
        Assert.Contains("MISSING_REQUIRED_HERO_CLASSES", GameReleaseService.ValidateBalance(balance, 2));
        Assert.Contains("MISSING_COMMON_COMMANDS", GameReleaseService.ValidateBalance(balance, 2));
    }
    [Theory]
    [InlineData("SOLDIER", "special_move", "general.king_move")]
    [InlineData("ROOK", "special_move", "cannon.ly_thuong_kiet")]
    [InlineData("GENERAL", "active", "tran_hung_dao_tuong.coc")]
    public void MovementAndActiveTraitsMustMatchTheirPieceClass(string type, string kind, string key)
    {
        var hero = new Hero { Id = Guid.NewGuid(), IsEnabled = true, ClassCode = type,
            Trait = new HeroTrait { Kind = kind, ImplementationKey = key, Parameters = JsonDocument.Parse("{}") } };
        Assert.Contains($"HERO_TRAIT_CLASS:{hero.Id}", GameReleaseService.ValidateBalance(new(new[] {hero},Array.Empty<TeamSkill>(),Array.Empty<HeroFaction>()),2));
    }

    [Fact]
    public void UnknownPassiveCannotBePublishedAsWorkingGameplay()
    {
        var hero = new Hero { Id = Guid.NewGuid(), IsEnabled = true, ClassCode = "ROOK",
            Trait = new HeroTrait { Kind = "passive", ImplementationKey = "unknown.passive", Parameters = JsonDocument.Parse("{}") } };
        Assert.Contains($"UNSUPPORTED_HERO_TRAIT:{hero.Id}", GameReleaseService.ValidateBalance(new(new[] {hero},Array.Empty<TeamSkill>(),Array.Empty<HeroFaction>()),2));
    }
}
