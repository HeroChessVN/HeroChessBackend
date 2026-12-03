using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace HeroChess.IntegrationTests;

public sealed class AccountEmailTests
{
    [Fact]
    public async Task Successful_login_replaces_player_session_but_failure_and_refresh_do_not()
    {
        await using var app = await Start();
        using var client = app.GetTestClient();
        var credentials = new { email = "session@example.com", password = "Start1234" };
        using (var scope = app.Services.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            Assert.True((await manager.CreateAsync(new Player { Email = credentials.email,
                UserName = credentials.email, EmailConfirmed = true }, credentials.password)).Succeeded);
        }
        async Task<string> Login()
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", credentials);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            return json.GetProperty("refreshToken").GetString()!;
        }
        var oldRefresh = await Login();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false",
            new { credentials.email, password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = oldRefresh })).StatusCode);
        var current = await Login();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = oldRefresh })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = current })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = current })).StatusCode);
    }
    [Fact]
    public async Task Login_errors_have_clear_messages_without_distinguishing_unknown_email_from_wrong_password()
    {
        await using var app = await Start(limitEmail: true);
        using var client = app.GetTestClient();
        const string email = "login-message@example.com", password = "Start1234";
        (await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password })).EnsureSuccessStatusCode();
        var unverified = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, unverified.StatusCode);
        var pending = await unverified.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("LOGIN_NOT_ALLOWED", pending.GetProperty("code").GetString());
        Assert.Equal("NotAllowed", pending.GetProperty("detail").GetString());
        Assert.Contains("xác minh email", pending.GetProperty("message").GetString());
        var mail = app.Services.GetRequiredService<CapturedMail>();
        (await client.GetAsync(new Uri(mail.Confirmation!).PathAndQuery)).EnsureSuccessStatusCode();
        string? firstMessage = null;
        foreach (var credentials in new[] { new { email, password = "Wrong1234" }, new { email = "unknown@example.com", password } })
        {
            var response = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", credentials);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var error = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal("INVALID_CREDENTIALS", error.GetProperty("code").GetString());
            Assert.Equal("Failed", error.GetProperty("detail").GetString());
            Assert.Contains("Email hoặc mật khẩu không đúng", error.GetProperty("message").GetString());
            Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("requestId").GetString()));
            firstMessage ??= error.GetProperty("message").GetString();
            Assert.Equal(firstMessage, error.GetProperty("message").GetString());
        }
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password })).EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("khoa@fpt.edu.vn", true)]
    [InlineData("user+game@example.com", true)]
    [InlineData("a", false)]
    [InlineData("user@@example.com", false)]
    [InlineData(" user@example.com", false)]
    [InlineData("user@example.com\r\nBcc:other@example.com", false)]
    public void Validates_email_at_server_boundary(string email, bool valid) => Assert.Equal(valid, AccountEmailFilter.IsValidEmail(email));

    [Fact]
    public void Mail_links_use_configured_origin_and_reset_secrets_stay_in_fragment()
    {
        var link = AccountEmailSender.ConfirmationUrl("https://game.example", "https://attacker.example/api/v1/auth/confirmEmail?userId=123&amp;code=abc");
        Assert.StartsWith("https://game.example/api/v1/auth/confirmEmail?", link);
        Assert.DoesNotContain("attacker", link);
        Assert.Equal("abc", Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Query)["code"]);
        var reset = new Uri(AccountEmailSender.ResetUrl("https://game.example", "user+game@example.com", "abc+/=?"));
        Assert.Equal("", reset.Query);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(reset.Fragment.TrimStart('#'));
        Assert.Equal("user+game@example.com", query["email"]);
        Assert.Equal("abc+/=?", query["code"]);
    }

    [Fact]
    public void Enabled_configuration_requires_credentials_https_and_a_rollout_date()
    {
        var o = new AccountEmailOptions(); Assert.True(o.IsValid());
        o.Enabled = true; Assert.False(o.IsValid());
        o.Sender = "sender@example.com"; o.Password = "test-only"; o.PublicOrigin = "https://game.example";
        Assert.False(o.IsValid());
        o.RequireConfirmedAfter = DateTimeOffset.UtcNow; Assert.True(o.IsValid());
        o.PublicOrigin = "http://game.example"; Assert.False(o.IsValid());
        o.PublicOrigin = "https://game.example/other"; Assert.False(o.IsValid());
    }

    [Fact]
    public void Email_budget_cannot_be_bypassed_with_case_changes_or_new_addresses()
    {
        using var limiter = new AccountEmailFilter(Options.Create(new AccountEmailOptions { Enabled = true }));
        limiter.Check("User@example.com", "ip-one");
        var blocked = Assert.Throws<ApiException>(() => limiter.Check("USER@example.com", "ip-two"));
        Assert.Equal(429, blocked.StatusCode); Assert.True(blocked.RetryAfterSeconds > 0);
        for (var i = 0; i < 4; i++) limiter.Check($"other-{i}@example.com", "ip-one");
        Assert.Throws<ApiException>(() => limiter.Check("last@example.com", "ip-one"));
    }

    [Fact]
    public async Task New_account_requires_confirmation_and_password_reset_is_single_use()
    {
        await using var app = await Start();
        using var client = app.GetTestClient();
        const string email = "new@example.com", password = "Start1234", newPassword = "Changed1234";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password })).StatusCode);
        var mail = app.Services.GetRequiredService<CapturedMail>();
        Assert.NotNull(mail.Confirmation);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(mail.Confirmation!).PathAndQuery)).StatusCode);
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var tokens = await login.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var refreshToken = tokens.GetProperty("refreshToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/forgotPassword", new { email })).StatusCode);
        Assert.NotNull(mail.ResetCode);
        var reset = new { email, resetCode = mail.ResetCode, newPassword };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/resetPassword", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/resetPassword", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = newPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken })).StatusCode);
    }

    [Fact]
    public async Task Legacy_users_keep_login_and_unknown_or_unverified_reset_requests_send_nothing()
    {
        await using var app = await Start();
        using var client = app.GetTestClient();
        const string email = "legacy@example.com", password = "Start1234";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password })).StatusCode);
        var store = app.Services.GetRequiredService<MemoryStore>();
        store.Users.Values.Single().CreatedAt = DateTimeOffset.UtcNow.AddYears(-1);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password })).StatusCode);
        var mail = app.Services.GetRequiredService<CapturedMail>();
        foreach (var address in new[] { email, "missing@example.com" })
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/forgotPassword", new { email = address })).StatusCode);
        Assert.Null(mail.ResetCode);
    }

    [Fact]
    public async Task Identity_group_filter_rejects_bad_email_and_throttles_resend_before_lookup()
    {
        await using var app = await Start(limitEmail: true);
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/register",
            new { email = " user@example.com", password = "Start1234" })).StatusCode);
        const string email = "limited@example.com";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = "Start1234" })).StatusCode);
        var retry = await client.PostAsJsonAsync("/api/v1/auth/resendConfirmationEmail", new { email });
        Assert.Equal(HttpStatusCode.TooManyRequests, retry.StatusCode);
        Assert.NotNull(retry.Headers.RetryAfter);
        const string missing = "unknown@example.com";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/forgotPassword", new { email = missing })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/v1/auth/forgotPassword", new { email = missing })).StatusCode);
    }

    [Fact]
    public async Task Expired_confirmation_token_does_not_enable_login()
    {
        await using var app = await Start(expiredTokens: true);
        using var client = app.GetTestClient();
        var credentials = new { email = "expired@example.com", password = "Start1234" };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/register", credentials)).StatusCode);
        var link = app.Services.GetRequiredService<CapturedMail>().Confirmation!;
        Assert.False((await client.GetAsync(new Uri(link).PathAndQuery)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login", credentials)).StatusCode);
    }

    [Theory]
    [InlineData(false, false, "success")]
    [InlineData(true, false, "invalid")]
    [InlineData(false, true, "invalid")]
    public async Task Browser_confirmation_redirects_to_safe_result_page_without_exposing_token(bool expired, bool tampered, string outcome)
    {
        await using var app = await Start(limitEmail: true, expiredTokens: expired);
        using var client = app.GetTestClient();
        var credentials = new { email = "browser-confirm@example.com", password = "Start1234" };
        (await client.PostAsJsonAsync("/api/v1/auth/register", credentials)).EnsureSuccessStatusCode();
        var link = new Uri(app.Services.GetRequiredService<CapturedMail>().Confirmation!).PathAndQuery;
        if (tampered) link = "/api/v1/auth/confirmEmail?userId=" + app.Services.GetRequiredService<MemoryStore>().Users.Keys.Single() + "&code=invalid";
        using var request = new HttpRequestMessage(HttpMethod.Get, link);
        request.Headers.Accept.ParseAdd("text/html");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/confirm-email.html?status=" + outcome, response.Headers.Location!.OriginalString);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal(outcome == "success", app.Services.GetRequiredService<MemoryStore>().Users.Values.Single().EmailConfirmed);
        var login = await client.PostAsJsonAsync("/api/v1/auth/login?useCookies=false", credentials);
        Assert.Equal(outcome == "success" ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, login.StatusCode);
    }

    // Real Identity HTTP endpoints and token providers, isolated from PostgreSQL and live SMTP.
    private static async Task<WebApplication> Start(bool limitEmail = false, bool expiredTokens = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthorization();
        builder.Services.Configure<AccountEmailOptions>(o => { o.Enabled = true; o.RequireConfirmedAfter = DateTimeOffset.UtcNow.AddMinutes(-1); });
        builder.Services.AddIdentityApiEndpoints<User>(o => { o.SignIn.RequireConfirmedAccount = true; o.Password.RequireNonAlphanumeric = false; })
            .AddDefaultTokenProviders();
        builder.Services.AddSingleton<MemoryStore>();
        builder.Services.AddScoped<SignInManager<User>, SingleSessionSignInManager>();
        builder.Services.AddSingleton<IUserStore<User>>(sp => sp.GetRequiredService<MemoryStore>());
        builder.Services.AddScoped<IUserConfirmation<User>, AccountEmailConfirmation>();
        builder.Services.AddSingleton<CapturedMail>();
        builder.Services.AddSingleton<IEmailSender<User>>(sp => sp.GetRequiredService<CapturedMail>());
        builder.Services.AddSingleton<AccountEmailFilter>();
        if (expiredTokens) builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromSeconds(-1));
        var app = builder.Build();
        app.UseMiddleware<ApiExceptionMiddleware>();
        app.UseAuthentication(); app.UseAuthorization();
        var group = app.MapGroup("/api/v1/auth");
        if (limitEmail) group.AddEndpointFilter((context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<AccountEmailFilter>().InvokeAsync(context, next));
        group.MapIdentityApi<User>();
        await app.StartAsync();
        return app;
    }

    private sealed class CapturedMail : IEmailSender<User>
    {
        public string? Confirmation, ResetCode;
        public Task SendConfirmationLinkAsync(User u, string email, string link) { Confirmation = WebUtility.HtmlDecode(link); return Task.CompletedTask; }
        public Task SendPasswordResetCodeAsync(User u, string email, string code) { ResetCode = code; return Task.CompletedTask; }
        public Task SendPasswordResetLinkAsync(User u, string email, string link) => throw new NotSupportedException();
    }

    private sealed class MemoryStore : IUserPasswordStore<User>, IUserEmailStore<User>, IUserSecurityStampStore<User>
    {
        public ConcurrentDictionary<Guid, User> Users { get; } = new();
        public Task<IdentityResult> CreateAsync(User u, CancellationToken c) { u.CreatedAt = DateTimeOffset.UtcNow; Users[u.Id] = u; return Task.FromResult(IdentityResult.Success); }
        public Task<IdentityResult> UpdateAsync(User u, CancellationToken c) { Users[u.Id] = u; return Task.FromResult(IdentityResult.Success); }
        public Task<IdentityResult> DeleteAsync(User u, CancellationToken c) { Users.TryRemove(u.Id, out _); return Task.FromResult(IdentityResult.Success); }
        public Task<User?> FindByIdAsync(string id, CancellationToken c) => Task.FromResult(Users.GetValueOrDefault(Guid.Parse(id)));
        public Task<User?> FindByNameAsync(string name, CancellationToken c) => Task.FromResult(Users.Values.SingleOrDefault(u => u.NormalizedUserName == name));
        public Task<User?> FindByEmailAsync(string email, CancellationToken c) => Task.FromResult(Users.Values.SingleOrDefault(u => u.NormalizedEmail == email));
        public Task<string> GetUserIdAsync(User u, CancellationToken c) => Task.FromResult(u.Id.ToString());
        public Task<string?> GetUserNameAsync(User u, CancellationToken c) => Task.FromResult(u.UserName);
        public Task SetUserNameAsync(User u, string? name, CancellationToken c) { u.UserName = name; return Task.CompletedTask; }
        public Task<string?> GetNormalizedUserNameAsync(User u, CancellationToken c) => Task.FromResult(u.NormalizedUserName);
        public Task SetNormalizedUserNameAsync(User u, string? name, CancellationToken c) { u.NormalizedUserName = name; return Task.CompletedTask; }
        public Task SetPasswordHashAsync(User u, string? hash, CancellationToken c) { u.PasswordHash = hash; return Task.CompletedTask; }
        public Task<string?> GetPasswordHashAsync(User u, CancellationToken c) => Task.FromResult(u.PasswordHash);
        public Task<bool> HasPasswordAsync(User u, CancellationToken c) => Task.FromResult(u.PasswordHash is not null);
        public Task SetEmailAsync(User u, string? email, CancellationToken c) { u.Email = email; return Task.CompletedTask; }
        public Task<string?> GetEmailAsync(User u, CancellationToken c) => Task.FromResult(u.Email);
        public Task<bool> GetEmailConfirmedAsync(User u, CancellationToken c) => Task.FromResult(u.EmailConfirmed);
        public Task SetEmailConfirmedAsync(User u, bool confirmed, CancellationToken c) { u.EmailConfirmed = confirmed; return Task.CompletedTask; }
        public Task SetNormalizedEmailAsync(User u, string? email, CancellationToken c) { u.NormalizedEmail = email; return Task.CompletedTask; }
        public Task<string?> GetNormalizedEmailAsync(User u, CancellationToken c) => Task.FromResult(u.NormalizedEmail);
        public Task SetSecurityStampAsync(User u, string stamp, CancellationToken c) { u.SecurityStamp = stamp; return Task.CompletedTask; }
        public Task<string?> GetSecurityStampAsync(User u, CancellationToken c) => Task.FromResult<string?>(u.SecurityStamp);
        public void Dispose() { }
    }
}
