using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests
{
    [Fact]
    public async Task Skill_timing_edits_validate_supported_fields_preserve_parameters_audit_and_reject_stale_writes()
    {
        const string path = "/api/v1/admin/skill-timings";
        var admin = await AdminClient();
        var player = await Register($"timer-{Guid.NewGuid():N}@hero.local");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.GetAsync(path)).StatusCode);
        var list = (await admin.GetFromJsonAsync<AdminSkillTimingDto[]>(path, Json))!;
        var support = list.Single(s => s.Code == "lam_son_quan_luoc");
        await using (var read = _factory.Services.CreateAsyncScope())
        {
            var raw = await read.ServiceProvider.GetRequiredService<AppDbContext>().TeamSkills.SingleAsync(s => s.Id == support.Id);
            Assert.Equal(raw.Parameters.RootElement.TryGetProperty("supportTurns", out var turns) ? turns.GetInt32() : (int?)null,
                support.Timers.Single(t => t.Key == "supportTurns").Value);
            Assert.Equal((int?)raw.MaxUses, support.Timers.Single(t => t.Key == "maxUses").Value);
        }
        foreach (var invalidValues in new[] { new Dictionary<string, int> { ["supportTurns"] = 5, ["cooldownTurns"] = 5 },
            new Dictionary<string, int> { ["maxUses"] = 0 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"{path}/team/{support.Id}",
                new AdminSkillTimingUpdateRequest(support.Revision, invalidValues, "invalid support"), Json)).StatusCode);
        var trap = list.Single(s => s.Kind == "team" && s.Code == "bach_dang_tran_phap");
        Assert.Equal(3, trap.Timers.Count);
        var thuDo = list.Single(s => s.Kind == "hero" && s.Code == "tran-thu-do-tran-quoc-ho-quan");
        Assert.Equal(2, thuDo.Timers.Count);
        Assert.Contains(list, s => s.Kind == "hero" && s.Timers.Count == 0);
        var endpoint = $"{path}/team/{trap.Id}";
        var reason = $"timer integration {Guid.NewGuid():N}";
        var req = new AdminSkillTimingUpdateRequest(trap.Revision, new Dictionary<string, int> { ["durationTurns"] = 9 }, reason);
        Assert.Equal(HttpStatusCode.Forbidden, (await player.PatchAsJsonAsync(endpoint, req, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(endpoint, req with { Values = new Dictionary<string, int> { ["forecastDepth"] = 5 } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(endpoint, req with { Values = new Dictionary<string, int> { ["durationTurns"] = 0 } }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(endpoint, req with { Reason = " " }, Json)).StatusCode);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entity = await db.TeamSkills.SingleAsync(s => s.Id == trap.Id);
        var original = entity.Parameters.RootElement.Clone();
        var originalCd = entity.CooldownTurns;
        var trait = await db.HeroTraits.SingleAsync(s => s.Id == thuDo.Id);
        var traitOriginal = trait.Parameters.RootElement.Clone();
        var initialSp = await db.Heroes.Where(h => h.TraitId == thuDo.Id).Select(h => h.SetupPoints).SingleAsync();
        try
        {
            var response = await admin.PatchAsJsonAsync(endpoint, req, Json);
            response.EnsureSuccessStatusCode();
            var saved = (await response.Content.ReadFromJsonAsync<AdminSkillTimingDto>(Json))!;
            Assert.Equal(9, saved.Timers.Single(t => t.Key == "durationTurns").Value);
            Assert.NotEqual(trap.Revision, saved.Revision);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync(endpoint, req, Json)).StatusCode);
            await db.Entry(entity).ReloadAsync();
            Assert.Equal(originalCd, entity.CooldownTurns);
            foreach (var property in original.EnumerateObject().Where(p => p.Name != "durationTurns"))
                Assert.Equal(property.Value.GetRawText(), entity.Parameters.RootElement.GetProperty(property.Name).GetRawText());
            var log = await db.AdminAuditLogs.SingleAsync(a => a.EntityId == trap.Id.ToString("D") && a.Action == "skill.timing.update" && a.Reason == reason);
            Assert.Equal(reason, log.Reason);
            Assert.Contains("durationTurns", log.AfterData!.RootElement.GetRawText());
            var heroEndpoint = $"{path}/hero/{thuDo.Id}";
            var invalid = new AdminSkillTimingUpdateRequest(thuDo.Revision, new Dictionary<string, int> { ["durationTurns"] = 7, ["cooldownTurns"] = 5 }, "invalid shield");
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(heroEndpoint, invalid, Json)).StatusCode);
            response = await admin.PatchAsJsonAsync(heroEndpoint, invalid with { Values = new Dictionary<string, int> { ["durationTurns"] = 4, ["cooldownTurns"] = 6 } }, Json);
            response.EnsureSuccessStatusCode();
            await db.Entry(trait).ReloadAsync();
            Assert.Equal(4, trait.Parameters.RootElement.GetProperty("durationTurns").GetInt32());
            Assert.Equal(6, trait.Parameters.RootElement.GetProperty("cooldownTurns").GetInt32());
            Assert.Equal(3, await db.Heroes.Where(h => h.TraitId == thuDo.Id).Select(h => h.SetupPoints).SingleAsync());
        }
        finally
        {
            entity.CooldownTurns = originalCd; entity.Parameters = GameJson.Document(original);
            trait.Parameters = GameJson.Document(traitOriginal);
            await db.Heroes.Where(h => h.TraitId == thuDo.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.SetupPoints, initialSp));
            await db.SaveChangesAsync();
        }
    }
}
