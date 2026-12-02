using System.Net.Http.Json;
using HeroChess.Contracts;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests
{
    [Fact]
    public async Task Hero_detail_does_not_claim_team_skills_or_hero_skins_and_retired_command_stays_absent()
    {
        var admin = await AdminClient();
        var heroes = (await admin.GetFromJsonAsync<AdminHeroPageDto>("/api/v1/admin/heroes?limit=1", Json))!;
        var detail = (await admin.GetFromJsonAsync<AdminHeroDetailDto>($"/api/v1/admin/heroes/{Assert.Single(heroes.Items).Id}", Json))!;
        Assert.Empty(detail.Skills);
        Assert.Empty(detail.Cosmetics);
        var skills = (await admin.GetFromJsonAsync<AdminSkillDto[]>("/api/v1/admin/skills", Json))!;
        Assert.DoesNotContain(skills, s => s.Code == "tran-hung-dao-tuong-coc");
        var timers = (await admin.GetFromJsonAsync<AdminSkillTimingDto[]>("/api/v1/admin/skill-timings", Json))!;
        Assert.Contains(timers, s => s.Kind == "hero" && s.Timers.Any(t => t.Key == "durationTurns") && s.Code == "bach-dang-giang");
    }
}
