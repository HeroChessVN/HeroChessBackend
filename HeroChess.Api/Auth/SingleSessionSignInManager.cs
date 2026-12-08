using HeroChess.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using System.Security.Claims;

namespace HeroChess.Api.Auth;

// Successful player login replaces the previous session; refresh keeps the same stamp.
public sealed class SingleSessionSignInManager(UserManager<User> users, IHttpContextAccessor accessor,
    IUserClaimsPrincipalFactory<User> factory, IOptions<IdentityOptions> options,
    ILogger<SignInManager<User>> logger, IAuthenticationSchemeProvider schemes,
    IUserConfirmation<User> confirmation, AppDbContext? db = null, TimeProvider? clock = null)
    : SignInManager<User>(users, accessor, factory, options, logger, schemes, confirmation)
{
    // PasswordSignInAsync: Kiểm tra mật khẩu qua Identity rồi đổi stamp khi player đăng nhập thành công; HTTP và WS của phiên cũ bị thu hồi ở bước phân quyền.
    public override async Task<SignInResult> PasswordSignInAsync(User user, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var result = await CheckPasswordSignInAsync(user, password, lockoutOnFailure);
        if (!result.Succeeded) return result;
        if (user.Role == "player" && !(await UserManager.UpdateSecurityStampAsync(user)).Succeeded)
            return SignInResult.Failed;
        return await SignInOrTwoFactorAsync(user, isPersistent);
    }

    public override async Task SignInWithClaimsAsync(User user, AuthenticationProperties? authenticationProperties,
        IEnumerable<Claim> additionalClaims)
    {
        await base.SignInWithClaimsAsync(user, authenticationProperties, additionalClaims);
        if (db is null || user is not Player { IsGuest: false } || !HttpMethods.IsPost(Context.Request.Method) ||
            !string.Equals(Context.Request.Path.Value?.TrimEnd('/'), "/api/v1/auth/login", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO hero_chess.player_login_event (player_id, occurred_at)
                VALUES ({user.Id}, {(clock ?? TimeProvider.System).GetUtcNow()})
                """, Context.RequestAborted);
        }
        catch (OperationCanceledException) when (Context.RequestAborted.IsCancellationRequested) { }
        catch (NpgsqlException exception)
        {
            Logger.LogWarning(exception, "Could not record a successful player login for analytics.");
        }
    }
}
