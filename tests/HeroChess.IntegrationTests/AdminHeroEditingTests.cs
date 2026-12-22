using System.Net;
using System.Net.Http.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests
{
    [Fact]
    public async Task Workshop_shares_one_character_and_biography_across_piece_classes()
    {
        using var admin = await AdminClient();
        var workshop = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/admin/hero-workshop", Json);
        var characters = workshop.GetProperty("characters").EnumerateArray().ToArray();
        var heroes = workshop.GetProperty("heroes").EnumerateArray().ToArray();
        foreach (var code in new[] { "ly-thuong-kiet", "nguyen-nhac", "nguyen-lu", "tran-hung-dao" })
        {
            var character = Assert.Single(characters, c => c.GetProperty("code").GetString()!.StartsWith(code, StringComparison.Ordinal));
            Assert.Equal(code, character.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(character.GetProperty("description").GetString()));
            Assert.Equal(2, heroes.Count(h => h.GetProperty("characterId").GetString() == character.GetProperty("id").GetString()));
        }
    }

    [Fact]
    public async Task Workshop_validates_traits_and_keeps_unmodelled_heroes_in_admin()
    {
        using var admin = await AdminClient();
        const string root = "/api/v1/admin/";
        var tag = Guid.NewGuid().ToString("N").ToUpperInvariant();
        async Task<Guid> Save(string path, object body)
        {
            var res = await admin.PostAsJsonAsync(root + path, body, Json);
            Assert.True(res.IsSuccessStatusCode, path + " " + await res.Content.ReadAsStringAsync());
            return await res.Content.ReadFromJsonAsync<Guid>(Json);
        }
        var character = new CharacterEdit(tag, "Nhân vật " + tag, "Tiểu sử", "Test draft");
        var characterId = await Save("characters", character);
        var trait = new TraitEdit(tag, "Đi chéo", "elephant.diagonal_range", new() { ["maxSteps"] = 3 }, null, "Test trait");
        var traitId = await Save("hero-traits", trait);
        var traitPath = root + "hero-traits/" + traitId;
        var charPath = root + "characters/" + characterId;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        try
        {
            (await admin.PutAsJsonAsync(charPath, character with { Description = "Updated" }, Json)).EnsureSuccessStatusCode();
            var catalog = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>(root + "hero-workshop", Json);
            var entry = catalog.GetProperty("traits").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == traitId);
            var edit = trait with { Revision = entry.GetProperty("revision").GetString() };
            Assert.Equal(4, entry.GetProperty("estimate").GetProperty("suggested").GetInt32());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync(traitPath,
                edit with { Values = new() { ["maxSteps"] = 5 } }, Json)).StatusCode);
            (await admin.PutAsJsonAsync(traitPath, edit with { Values = new() { ["maxSteps"] = 4 } }, Json)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(traitPath, edit, Json)).StatusCode);
            var hero = new AdminHeroUpsertRequest(null, "Nhân vật " + tag, "ELEPHANT", null, "100", false, true, true,
                "missing-model", null, traitId, "Draft only", characterId);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(root + "heroes", hero with { ClassCode = "ROOK" }, Json)).StatusCode);
            var res = await admin.PostAsJsonAsync(root + "heroes", hero, Json);
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
            var created = (await res.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
            var pricePath = root + "heroes/" + created.Id;
            var priceEdit = new { coinPrice = "10000", reason = "Price limit" };
            var changed = await admin.PatchAsJsonAsync(pricePath, priceEdit, Json);
            changed.EnsureSuccessStatusCode();
            Assert.Equal("10000", (await changed.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!.CoinPrice);
            var rejected = await admin.PatchAsJsonAsync(pricePath, priceEdit with { coinPrice = "10001" }, Json);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal(traitId, created.TraitId);
            Assert.Equal(5, created.SetupPoints);
            var workshop = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>(root + "hero-workshop", Json);
            var current = workshop.GetProperty("traits").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == traitId);
            var change = trait with { Revision = current.GetProperty("revision").GetString() };
            (await admin.PutAsJsonAsync(traitPath, change, Json)).EnsureSuccessStatusCode();
            Assert.Equal(4, await db.Heroes.Where(h => h.Id == created.Id).Select(h => h.SetupPoints).SingleAsync());
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(root + "heroes", hero, Json)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync(traitPath + "?reason=test")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync(charPath + "?reason=test")).StatusCode);
            var patch = new AdminHeroUpdateRequest(null, null, true, null, null, null, "Enable draft");
            var path = root + "heroes/" + created.Id;
            var blocked = await admin.PatchAsJsonAsync(path, patch, Json);
            Assert.Contains("HERO_MODEL_REQUIRED", await blocked.Content.ReadAsStringAsync());
            Assert.False(await (await ReleaseBalance.AvailableAsync(db, default)).AnyAsync(h => h.Id == created.Id));
            Assert.DoesNotContain((await ReleaseBalance.CaptureAsync(db, default)).ForPublication().Heroes, h => h.Id == created.Id);
            var cleared = await admin.PatchAsJsonAsync(path, patch with { IsEnabled = false, ClearTrait = true }, Json);
            cleared.EnsureSuccessStatusCode();
            var basic = (await cleared.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
            Assert.Null(basic.TraitId);
            Assert.Equal(2, basic.SetupPoints);
            async Task<int> ChangePrice(object body)
            {
                using var response = await admin.PatchAsJsonAsync(path, body, Json);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!.SetupPoints;
            }
            Assert.Equal(4, await ChangePrice(new { traitId, reason = "Assign" }));
            Assert.Equal(7, await ChangePrice(new { traitId, setupPoints = 7, reason = "Manual" }));
            Assert.Equal(7, await ChangePrice(new { traitId, description = "Updated", reason = "Keep override" }));
            Assert.Equal(6, await ChangePrice(new { clearTrait = true, setupPoints = 6, reason = "Manual on detach" }));
            var autoRook = await admin.PostAsJsonAsync(root + "heroes", new { name = "Xe thử", classCode = "ROOK", characterId, reason = "Base price" }, Json);
            autoRook.EnsureSuccessStatusCode();
            Assert.Equal(8, (await autoRook.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!.SetupPoints);
            (await admin.DeleteAsync(traitPath + "?reason=test")).EnsureSuccessStatusCode();
            await db.Heroes.Where(h => h.CharacterId == characterId).ExecuteDeleteAsync();
            (await admin.DeleteAsync(charPath + "?reason=test")).EnsureSuccessStatusCode();
        }
        finally
        {
            await db.Heroes.Where(h => h.CharacterId == characterId).ExecuteDeleteAsync();
            await db.HeroTraits.Where(t => t.Id == traitId).ExecuteDeleteAsync();
            await db.HistoricalCharacters.Where(c => c.Id == characterId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Hero_editor_requires_identity_checks_models_and_saves_flags_sp_and_explicit_clears()
    {
        var admin = await AdminClient();
        var options = (await admin.GetFromJsonAsync<AdminHeroOptionsDto>("/api/v1/admin/hero-options", Json))!;
        Assert.Contains("lelai", options.ModelKeys);
        var characterId = options.Characters.Single(c => c.Code == "le-lai").Id;
        var request = new AdminHeroUpsertRequest(null, "Lê Lai", "ADVISOR", 2, "200", null, false, false,
            "lelai", "Temporary description", null, "Create editor fixture", characterId);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/heroes", request with { CharacterId = null }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync("/api/v1/admin/heroes", request with { CharacterId = Guid.NewGuid() }, Json)).StatusCode);
        var createdResponse = await admin.PostAsJsonAsync("/api/v1/admin/heroes", request, Json);
        createdResponse.EnsureSuccessStatusCode();
        var hero = (await createdResponse.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
        try
        {
            Assert.False(hero.IsEnabled); Assert.Equal(characterId, hero.CharacterId);
            var endpoint = $"/api/v1/admin/heroes/{hero.Id}";
            var patch = new AdminHeroUpdateRequest(null, 3, true, "", "", null, "Enable known model and clear text", true, true);
            var response = await admin.PatchAsJsonAsync(endpoint, patch, Json); response.EnsureSuccessStatusCode();
            var saved = (await response.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
            Assert.Equal(3, saved.SetupPoints); Assert.True(saved.IsStarter); Assert.True(saved.IsInShop); Assert.True(saved.IsEnabled);
            Assert.Null(saved.AssetKey); Assert.Null(saved.Description);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PatchAsJsonAsync(endpoint, patch with { SetupPoints = 1000000 }, Json)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync(endpoint, patch with { Reason = " " }, Json)).StatusCode);
            response = await admin.PatchAsJsonAsync(endpoint, patch with { Name = "No packaged model whatsoever" }, Json);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains("HERO_MODEL_REQUIRED", await response.Content.ReadAsStringAsync());
            var secondResponse = await admin.PostAsJsonAsync("/api/v1/admin/heroes", request with { ClassCode = "ROOK", SetupPoints = 7, IsEnabled = true }, Json);
            secondResponse.EnsureSuccessStatusCode();
            var second = (await secondResponse.Content.ReadFromJsonAsync<AdminHeroDto>(Json))!;
            Assert.Equal("ROOK", second.ClassCode);
            // Both variants point to the same identity, so the existing lineup rule detects them together.
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rule = await db.Rulesets.SingleAsync(r => r.IsActive);
            var validation = await scope.ServiceProvider.GetRequiredService<LineupValidator>().ValidateAsync(Guid.NewGuid(),
                new SaveLineupRequest("Duplicate identity", rule.Id, [new(1, hero.Id, null), new(2, second.Id, null)], []), default);
            Assert.Contains(validation.Errors, e => e.Code == "DUPLICATE_CHARACTER");
            var skills = (await admin.GetFromJsonAsync<AdminSkillDto[]>("/api/v1/admin/skills", Json))!;
            Assert.All(skills.Where(s => s.IsEnabled && s.Code is "bach_dang_tran_phap" or "lam_son_quan_luoc" or "hich_xuat_quan"), s => Assert.Equal("LIVE", s.Status));
            Assert.Equal(3, skills.Count(s => s.IsEnabled && s.Code is "bach_dang_tran_phap" or "lam_son_quan_luoc" or "hich_xuat_quan"));
        }
        finally
        {
            // A catalogue edit must not change the starter roster seen by later tests.
            await using var cleanup = _factory.Services.CreateAsyncScope();
            var db = cleanup.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Heroes.Where(h => h.Id == hero.Id).ExecuteUpdateAsync(s => s
                .SetProperty(h => h.IsStarter, false).SetProperty(h => h.IsEnabled, false));
        }
    }
}
