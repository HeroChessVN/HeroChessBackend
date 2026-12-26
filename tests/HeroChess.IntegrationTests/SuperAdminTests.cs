using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HeroChess.Contracts;
using HeroChess.Api.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class UserMigrationTests
{
    [Fact]
    public async Task OnlyDesignatedOwnerCanNarrowPolicyAndDraftCannotOverrideIt()
    {
        await WithLegacyDatabase(async (connection, connectionString) =>
        {
            await Execute(connection, "DROP SCHEMA hero_chess CASCADE; DROP SCHEMA identity CASCADE");
            var previous = Environment.GetEnvironmentVariable("HERO_CHESS_TEST_DB");
            Environment.SetEnvironmentVariable("HERO_CHESS_TEST_DB", connectionString);
            try
            {
                await using var factory = new HeroChessFactory();
                var admin = factory.CreateClient();
                var owner = factory.CreateClient();
                const string path = "/api/v1/admin/game-releases";
                const string policy = path + "/parameter-policy";
                const string accounts = "/api/v1/admin/accounts";
                var password = "Test1!" + Guid.NewGuid().ToString("N");
                async Task Login(HttpClient client, string email)
                {
                    var reply = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", new { email, password });
                    reply.EnsureSuccessStatusCode();
                    var token = await reply.Content.ReadFromJsonAsync<JsonElement>();
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
                }
                (await admin.PostAsJsonAsync("/api/v1/auth/register", new { email = factory.DevelopmentAdminEmail, password })).EnsureSuccessStatusCode();
                await Login(admin, factory.DevelopmentAdminEmail);
                var created = await admin.PostAsJsonAsync(accounts, new { email = "owner@hero.local", displayName = "Owner", password,
                    permissions = new[] { "ruleset" }, isSuperAdmin = true });
                created.EnsureSuccessStatusCode();
                var account = (await created.Content.ReadFromJsonAsync<AdminAccountDto>())!;
                Assert.False(account.IsSuperAdmin);
                var assign = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "assign-super-admin.sql")))
                    .Replace("adminherochessvn@gmail.com", account.Email);
                await Execute(connection, assign);
                await Execute(connection, assign);
                await SqlFile(connection, "31_super_admin.sql");
                await Login(owner, account.Email!);
                Assert.True((await owner.GetFromJsonAsync<AdminAccessDto>("/api/v1/admin/me"))!.IsSuperAdmin);
                Assert.False((await admin.GetFromJsonAsync<AdminAccessDto>("/api/v1/admin/me"))!.IsSuperAdmin);
                var target = accounts + "/" + account.Id;
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(target + "/permissions", new { permissions = new[] { "*" } })).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(target + "/password", new { newPassword = password, reason = "test" })).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(target, new { email=account.Email, displayName="Owner", status="disabled", reason="test" })).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync(target + "?reason=test")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync(target + "/password", new { newPassword = password, reason = "test" })).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/v1/auth/manage/info",
                    new { newEmail = "other@hero.local" })).StatusCode);
                // Loại nội dung fixture giống luồng phát hành ArmyV2HttpFlowTests.
                await using (var scope = factory.Services.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<AppDbContext>().TeamSkills.Where(x => x.IsTestFixture)
                        .ExecuteUpdateAsync(x => x.SetProperty(s => s.IsEnabled, false));
                await Execute(connection, "UPDATE hero_chess.hero SET is_test_fixture=false WHERE code='tran-binh-trong-elephant'");
                var start = (await admin.GetFromJsonAsync<ParameterPolicyDto>(policy))!;
                var draftResponse = await admin.PostAsJsonAsync(path, new { version = "policy-test" });
                draftResponse.EnsureSuccessStatusCode();
                var draft = (await draftResponse.Content.ReadFromJsonAsync<AdminGameReleaseDto>())!;
                await CheckDraftGuards(admin, owner, draft);
                draft = Assert.Single((await admin.GetFromJsonAsync<AdminGameReleaseDto[]>(path))!);
                var url = path + "/" + draft.Release.Id;
                var four = new UpdateGameReleaseRequest(draft.Revision, new() { MaxRooks = 4 }, null, "Base", "Before limits", "2.0.0", start.Revision);
                var original = await admin.PutAsJsonAsync(url, four);
                original.EnsureSuccessStatusCode();
                draft = (await original.Content.ReadFromJsonAsync<AdminGameReleaseDto>())!;
                await CheckUnpublishableBalances(factory, admin, url, draft);
                var first = await admin.PostAsJsonAsync(url + "/publish", new PublishGameReleaseRequest(draft.Revision, start.Revision));
                first.EnsureSuccessStatusCode();
                var next = await admin.PostAsJsonAsync(path, new { version = "policy-second" });
                next.EnsureSuccessStatusCode();
                draft = (await next.Content.ReadFromJsonAsync<AdminGameReleaseDto>())!;
                url = path + "/" + draft.Release.Id;
                Assert.Equal(4, draft.Release.Configuration.MaxRooks);
                var limits = start.Policy.ToDictionary();
                limits["maxRooks"] = new(2,3);
                var change = new UpdateParameterPolicyRequest(start.Revision, limits, "Limit rook count");
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(policy, change)).StatusCode);
                var attempts = await Task.WhenAll(owner.PutAsJsonAsync(policy, change), owner.PutAsJsonAsync(policy, change));
                var saved = Assert.Single(attempts, x => x.IsSuccessStatusCode);
                Assert.Single(attempts, x => x.StatusCode == HttpStatusCode.Conflict);
                var revision = (await saved.Content.ReadFromJsonAsync<ParameterPolicyDto>())!.Revision;
                Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(policy, change)).StatusCode);
                Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(url + "/publish", new PublishGameReleaseRequest(draft.Revision, start.Revision))).StatusCode);
                Assert.Equal(4, (await admin.GetFromJsonAsync<PublicGameReleaseDto>("/api/v1/game-release"))!.Configuration.MaxRooks);
                Assert.Equal(HttpStatusCode.UnprocessableEntity,
                    (await admin.PostAsJsonAsync(url + "/publish", new PublishGameReleaseRequest(draft.Revision, revision))).StatusCode);
                var input = new UpdateGameReleaseRequest(draft.Revision, new() { MaxRooks=4 }, start.Policy, "New", "Test", "2.0.0", revision);
                Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(url, input)).StatusCode);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync(url, input with { ParameterPolicy = null })).StatusCode);
                var corrected = await admin.PutAsJsonAsync(url, input with { ParameterPolicy = null, Configuration = new() });
                corrected.EnsureSuccessStatusCode();
                draft = (await corrected.Content.ReadFromJsonAsync<AdminGameReleaseDto>())!;
                (await admin.PostAsJsonAsync(url + "/publish", new PublishGameReleaseRequest(draft.Revision, revision))).EnsureSuccessStatusCode();
                var history = (await admin.GetFromJsonAsync<AdminGameReleaseDto[]>(path))!;
                Assert.Equal(4, history.Single(r => r.Release.Version == "policy-test").ParameterPolicy["maxRooks"].Maximum);
                Assert.Equal(3, history.Single(r => r.Release.Version == "policy-second").ParameterPolicy["maxRooks"].Maximum);
                Assert.Equal(3, (await admin.GetFromJsonAsync<ParameterPolicyDto>(policy))!.Policy["maxRooks"].Maximum);
                var reset = await owner.PutAsJsonAsync(target + "/password", new { newPassword = "Test2!" + Guid.NewGuid().ToString("N"),
                    reason = "Owner change", currentPassword = password });
                reset.EnsureSuccessStatusCode();
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/me")).StatusCode);
                await using var audit = new NpgsqlCommand("SELECT count(*) FROM hero_chess.admin_audit_log WHERE action IN ('admin.owner.bootstrap','release.policy.update')", connection);
                Assert.Equal(2L, await audit.ExecuteScalarAsync());
            }
            finally
            {
                Environment.SetEnvironmentVariable("HERO_CHESS_TEST_DB", previous);
                Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", previous);
            }
        });
    }
}
