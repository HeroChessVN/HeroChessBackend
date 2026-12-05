using HeroChess.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Auth;

// Successful player login replaces the previous session; refresh keeps the same stamp.
public sealed class SingleSessionSignInManager(UserManager<User> users, IHttpContextAccessor accessor,
    IUserClaimsPrincipalFactory<User> factory, IOptions<IdentityOptions> options,
    ILogger<SignInManager<User>> logger, IAuthenticationSchemeProvider schemes,
    IUserConfirmation<User> confirmation)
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
}
