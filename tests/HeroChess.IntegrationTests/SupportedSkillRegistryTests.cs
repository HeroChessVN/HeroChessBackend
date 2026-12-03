using System.Text.Json;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class SupportedSkillRegistryTests(HeroChessFactory factory) : IClassFixture<HeroChessFactory>
{
    [Fact]
    public void Production_registry_only_dispatches_the_six_supported_team_skills()
    {
        using var scope = factory.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<CommandSkillRegistry>();
        string[] supported = [SkillKeys.Thanh, SkillKeys.Rao, SkillKeys.Khien,
            FactionSkillHandler.Trap, FactionSkillHandler.Forecast, FactionSkillHandler.Rally];
        Assert.Equal(supported.Order(), registry.RegisteredKeys.Order());

        var dispatcher = scope.ServiceProvider.GetRequiredService<CommandSkillDispatcher>();
        string[] retired = ["van_coc_tran_giang", "phan_ky_doat_the", "pha_tran_doat_phong", "binh_lam_thuy_hien"];
        foreach (var key in retired)
        {
            var id = Guid.NewGuid();
            var state = new GameState { SideToMove = Side.Red };
            state.SkillStates[Side.Red] = [new SkillState(1, id, null, 0, key)];
            var action = JsonSerializer.SerializeToElement(new { type = "team_skill", slot = 1, target = new { } });
            var result = dispatcher.Dispatch(state, Side.Red, new FrozenSkillSnapshot(1, id, key, 6), action);

            Assert.False(result.Accepted);
            Assert.Equal("SKILL_NOT_IMPLEMENTED", result.Error!.Code);
            Assert.Same(state, result.State);
            Assert.Empty(result.Events);
            Assert.Empty(state.EffectInstances);
            Assert.Empty(state.Obstacles);
            Assert.Equal(0, state.SkillStates[Side.Red][0].CooldownRemaining);
        }
    }
}
