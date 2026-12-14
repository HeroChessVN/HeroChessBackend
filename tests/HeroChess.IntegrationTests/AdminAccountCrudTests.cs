using System.Net;
using System.Net.Http.Json;
using HeroChess.Api.Data;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed partial class AdminModuleTests
{
    private async Task<AdminAccountDto> CreateManagedAdmin(HttpClient actor, string email, string password)
    {
        var response = await actor.PostAsJsonAsync("/api/v1/admin/accounts",
            new AdminCreateAccountRequest(email, "Managed Admin", password, [AdminPermissions.Admin, AdminPermissions.GiftCode]), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var account = (await response.Content.ReadFromJsonAsync<AdminAccountDto>(Json))!;
        Assert.NotEqual(default, account.CreatedAt);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True((await db.Admins.AsNoTracking().SingleAsync(x => x.Id == account.Id)).EmailConfirmed);
        return account;
    }

    [Fact]
    public async Task Admin_can_edit_email_name_status_and_revoke_old_sessions()
    {
        var actor = await AdminClient();
        var email = $"edit-{Guid.NewGuid():N}@hero.local";
        var password = $"A1!{Guid.NewGuid():N}";
        var account = await CreateManagedAdmin(actor, email, password);
        var target = await Login(email, password);
        var nextEmail = $"renamed-{Guid.NewGuid():N}@hero.local";
        var path = $"/api/v1/admin/accounts/{account.Id}";
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync(path,
            new AdminUpdateAccountRequest("bad email", "Admin", "active", "test"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await actor.PutAsJsonAsync(path,
            new AdminUpdateAccountRequest(_factory.DevelopmentAdminEmail, "Admin", "active", "test"), Json)).StatusCode);
        var updated = await actor.PutAsJsonAsync(path, new AdminUpdateAccountRequest(nextEmail, "New Name", "active", "rename"), Json);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var dto = (await updated.Content.ReadFromJsonAsync<AdminAccountDto>(Json))!;
        Assert.Equal("New Name", dto.DisplayName);
        Assert.Equal(nextEmail, dto.Email);
        Assert.Equal(HttpStatusCode.Forbidden, (await target.GetAsync("/api/v1/admin/accounts")).StatusCode);
        var renamed = await Login(nextEmail, password);
        Assert.Equal(HttpStatusCode.OK, (await renamed.GetAsync("/api/v1/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.PutAsJsonAsync(path,
            new AdminUpdateAccountRequest(nextEmail, "New Name", "disabled", "lock"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email = nextEmail, password }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.PutAsJsonAsync(path,
            new AdminUpdateAccountRequest(nextEmail, "New Name", "active", "unlock"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await renamed.GetAsync("/api/v1/admin/accounts")).StatusCode);
        await Login(nextEmail, password);
    }

    [Fact]
    public async Task Admin_password_change_validates_and_revokes_access_and_refresh_without_logging_secrets()
    {
        var actor = await AdminClient();
        var email = $"password-{Guid.NewGuid():N}@hero.local";
        var oldPassword = $"A1!{Guid.NewGuid():N}";
        var account = await CreateManagedAdmin(actor, email, oldPassword);
        var target = await Login(email, oldPassword);
        var tokens = (await (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email, password = oldPassword }, Json)).Content.ReadFromJsonAsync<TokenResponse>(Json))!;
        var path = $"/api/v1/admin/accounts/{account.Id}/password";
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await actor.PutAsJsonAsync(path,
            new AdminSetPasswordRequest("weak", "test"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync("/api/v1/admin/accounts")).StatusCode);
        var newPassword = $"B2!{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(path,
            new AdminSetPasswordRequest(newPassword, "reset credentials"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await target.GetAsync("/api/v1/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = tokens.RefreshToken }, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { email, password = oldPassword }, Json)).StatusCode);
        await Login(email, newPassword);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var log = await db.AdminAuditLogs.SingleAsync(x => x.Action == "admin.password.update" && x.EntityId == account.Id.ToString());
        Assert.Null(log.BeforeData); Assert.Null(log.AfterData);
        Assert.Equal("reset credentials", log.Reason);
    }

    [Fact]
    public async Task Admin_delete_blocks_self_preserves_history_hides_account_and_allows_email_reuse()
    {
        var actor = await AdminClient();
        var me = (await actor.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}",
            new AdminUpdateAccountRequest(_factory.DevelopmentAdminEmail, "Admin", "disabled", "test"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}/permissions",
            new AdminUpdatePermissionsRequest([AdminPermissions.Read]), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.DeleteAsync($"/api/v1/admin/accounts/{me.UserId}?reason=test")).StatusCode);
        var email = $"delete-{Guid.NewGuid():N}@hero.local";
        var password = $"A1!{Guid.NewGuid():N}";
        var account = await CreateManagedAdmin(actor, email, password);
        var target = await Login(email, password);
        var gift = await target.PostAsJsonAsync("/api/v1/admin/gift-codes", new AdminGiftCodeUpsertRequest(null,
            "coin", 10, null, null, null, null, 1, 1, true, "retain author"), Json);
        Assert.Equal(HttpStatusCode.OK, gift.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.DeleteAsync($"/api/v1/admin/accounts/{account.Id}?reason=remove")).StatusCode);
        var list = (await actor.GetFromJsonAsync<AdminAccountPageDto>("/api/v1/admin/accounts", Json))!;
        Assert.DoesNotContain(list.Items, x => x.Id == account.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await target.GetAsync("/api/v1/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await actor.PutAsJsonAsync($"/api/v1/admin/accounts/{account.Id}/password",
            new AdminSetPasswordRequest(password, "cannot revive"), Json)).StatusCode);
        var replacement = await CreateManagedAdmin(actor, email, password);
        Assert.NotEqual(account.Id, replacement.Id);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.NotNull((await db.Admins.SingleAsync(x => x.Id == account.Id)).AdminDeletedAt);
        Assert.True(await db.GiftCodes.AnyAsync(x => x.CreatedBy == account.Id));
        Assert.True(await db.AdminAuditLogs.AnyAsync(x => x.ActorUserId == account.Id));
    }

    [Fact]
    public async Task Admin_management_requires_permission_and_never_targets_players()
    {
        var actor = await AdminClient();
        var player = await Register();
        var me = (await player.GetFromJsonAsync<MeDto>("/api/v1/me", Json))!;
        var body = new AdminUpdateAccountRequest("someone@hero.local", "Name", "active", "test");
        Assert.Equal(HttpStatusCode.Forbidden, (await player.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}", body, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await actor.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}", body, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await actor.DeleteAsync($"/api/v1/admin/accounts/{me.UserId}?reason=test")).StatusCode);
        var email = $"readonly-{Guid.NewGuid():N}@hero.local";
        var password = $"A1!{Guid.NewGuid():N}";
        var created = await actor.PostAsJsonAsync("/api/v1/admin/accounts",
            new AdminCreateAccountRequest(email, "Read only", password, [AdminPermissions.Read]), Json);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var limited = await Login(email, password);
        foreach (var action in new[] {
            limited.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}", body, Json),
            limited.PutAsJsonAsync($"/api/v1/admin/accounts/{me.UserId}/password", new AdminSetPasswordRequest(password, "test"), Json),
            limited.DeleteAsync($"/api/v1/admin/accounts/{me.UserId}?reason=test") })
            Assert.Equal(HttpStatusCode.Forbidden, (await action).StatusCode);
    }
}

