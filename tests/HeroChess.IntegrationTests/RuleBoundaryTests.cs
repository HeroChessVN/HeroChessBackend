using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class MatchFlowTests
{
    private sealed class FailingScopes : IServiceScopeFactory
    {
        private int attempts;
        public TaskCompletionSource Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IServiceScope CreateScope()
        {
            if (Interlocked.Increment(ref attempts) == 2) Retried.TrySetResult();
            throw new InvalidOperationException("Simulated unavailable scope");
        }
    }

    [Theory]
    [InlineData(typeof(MatchTimeoutHostedService))]
    [InlineData(typeof(MatchMaintenanceHostedService))]
    public async Task WorkerRetriesAfterDependencyFailure(Type workerType)
    {
        var scopes = new FailingScopes();
        using var worker = (Microsoft.Extensions.Hosting.BackgroundService)
            ActivatorUtilities.CreateInstance(_factory.Services, workerType, scopes);
        await worker.StartAsync(default);
        try { await scopes.Retried.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { await worker.StopAsync(default); }
        Assert.False(worker.ExecuteTask!.IsFaulted);
    }

    [Theory]
    [InlineData("DUPLICATE_SKILL")]
    [InlineData("INVALID_SKILL_SLOTS")]
    [InlineData("INVALID_COSMETIC")]
    [InlineData("COSMETIC_NOT_OWNED")]
    public async Task InvalidEquipmentCannotReplaceSavedArmy(string code)
    {
        var player = await CreatePlayerWithLineup();
        var army = player.Lineup;
        var skills = army.Skills.ToArray();
        var entries = army.Entries.ToArray();
        if (code == "DUPLICATE_SKILL") skills[1] = skills[1] with { SkillId = skills[0].SkillId };
        else if (code == "INVALID_SKILL_SLOTS") skills[1] = skills[1] with { SlotNo = 4 };
        else
        {
            var id = Guid.NewGuid();
            if (code == "COSMETIC_NOT_OWNED")
            {
                await using var scope = _factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Cosmetics.Add(new Cosmetic { Id = id, HeroId = entries[0].HeroId, Code = $"skin-{id:N}",
                    Name = "Test skin", AssetKey = $"test/{id:N}", IsEnabled = true });
                await db.SaveChangesAsync();
            }
            entries[0] = entries[0] with { CosmeticId = id };
        }
        using var response = await player.Client.PutAsJsonAsync($"/api/v1/lineups/{army.Id}",
            new SaveLineupRequest(army.Name, army.RulesetId, entries, skills, army.Revision));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(error.GetProperty("details").EnumerateArray(), x => x.GetProperty("code").GetString() == code);
        var saved = Assert.Single((await player.Client.GetFromJsonAsync<LineupDto[]>("/api/v1/lineups", Json))!, x => x.Id == army.Id);
        Assert.Equal(army.Revision, saved.Revision);
        Assert.Equal(army.Skills.ToArray(), saved.Skills.ToArray());
        Assert.Equal(army.Entries.ToArray(), saved.Entries.ToArray());
    }

    [Fact]
    public async Task UnpublishedCatalogMismatchStopsConfirmation()
    {
        var player = await CreatePlayerWithLineup();
        var ticket = await Post<MatchmakingTicketDto>(player.Client, "/api/v1/matchmaking/tickets", new CreateMatchmakingTicketRequest("bot"));
        var id = ticket.MatchId!.Value;
        await Select(player, id);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var game = db.Matches.Where(x => x.Id == id);
        await game.ExecuteUpdateAsync(s => s.SetProperty(m => m.ContentVersion, "stale-catalog"));
        using var response = await player.Client.PostAsync($"/api/v1/matches/{id}/confirm", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("CONTENT_VERSION_CHANGED", await response.Content.ReadAsStringAsync());
        Assert.Null(await game.Select(m => m.StartedAt).SingleAsync());
    }
}

public sealed partial class UserMigrationTests
{
    // Only the disposable migration database is changed. Keep the same draft revision
    // to prove each failed publish leaves the draft editable.
    private static async Task CheckUnpublishableBalances(HeroChessFactory factory, HttpClient admin, string url, AdminGameReleaseDto draft)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.GameReleases.SingleAsync(x => x.Id == draft.Release.Id);
        var original = row.BalanceSnapshot;
        foreach (var code in new[] { "MISSING_SUPPORT_HEROES", "UNSUPPORTED_COMMAND:", "SKILL_TIMING:" })
        {
            var balance = GameJson.Read<ReleaseBalance>(original);
            var skill = balance.Skills.First(x => x.IsEnabled && x.FactionId == null);
            if (code == "MISSING_SUPPORT_HEROES")
            {
                foreach (var hero in balance.Heroes.Where(h => h.ClassCode is "ROOK" or "CANNON" or "HORSE" or "ELEPHANT"))
                    hero.IsEnabled = false;
            }
            else if (code == "UNSUPPORTED_COMMAND:") skill.ImplementationKey = "unknown.command";
            else skill.CooldownTurns = -1;
            row.BalanceSnapshot = GameJson.Document(balance);
            await db.SaveChangesAsync();
            using var response = await admin.PostAsJsonAsync(url + "/publish", new PublishGameReleaseRequest(draft.Revision));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("RELEASE_NOT_READY", error.GetProperty("code").GetString());
            Assert.Contains(error.GetProperty("details").GetProperty("balanceErrors").EnumerateArray(),
                item => item.GetString() == (code.EndsWith(':') ? code + skill.Id : code));
        }
        row.BalanceSnapshot = original;
        await db.SaveChangesAsync();
    }

    private static async Task CheckDraftGuards(HttpClient admin, HttpClient owner, AdminGameReleaseDto draft)
    {
        const string path = "/api/v1/admin/game-releases";
        var url = $"{path}/{draft.Release.Id}";
        static async Task Reject(HttpResponseMessage response, HttpStatusCode status, string code)
        {
            using (response)
            {
                Assert.Equal(status, response.StatusCode);
                Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
        }
        await Reject(await admin.PostAsJsonAsync(path, new { version = "bad version!" }), HttpStatusCode.UnprocessableEntity, "INVALID_RELEASE_VERSION");
        await Reject(await admin.PostAsJsonAsync(path, new { version = "policy-test" }), HttpStatusCode.Conflict, "RELEASE_VERSION_EXISTS");
        await Reject(await admin.PutAsJsonAsync(url, new UpdateGameReleaseRequest(draft.Revision, new(), null, "Release", " ", "2.0.0")),
            HttpStatusCode.UnprocessableEntity, "INVALID_RELEASE_METADATA");
        var balance = await admin.GetFromJsonAsync<JsonElement>(url + "/balance");
        var id = balance.GetProperty("heroes")[0].GetProperty("id").GetGuid();
        foreach (var sp in new[] { -1, 11 })
            await Reject(await admin.PutAsJsonAsync($"{url}/heroes/{id}/sp", new ReleaseHeroSpRequest(draft.Revision, sp, "Test limit")),
                HttpStatusCode.UnprocessableEntity, "HERO_SP_OUT_OF_RANGE");
        var imports = await Task.WhenAll(new[] { admin, owner }.Select(c => c.PostAsJsonAsync(url + "/import-catalog", new PublishGameReleaseRequest(draft.Revision))));
        using var success = Assert.Single(imports, x => x.IsSuccessStatusCode);
        await Reject(Assert.Single(imports, x => !x.IsSuccessStatusCode), HttpStatusCode.Conflict, "STALE_REVISION");
        Assert.Equal(draft.Revision + 1, (await success.Content.ReadFromJsonAsync<AdminGameReleaseDto>())!.Revision);
    }
}
