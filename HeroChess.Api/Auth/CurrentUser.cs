// Vai trò file: Adapter đọc user đang đăng nhập từ HttpContext; gần với lấy principal từ SecurityContext trong Spring.
using System.Security.Claims;

namespace HeroChess.Api.Auth;

/// <summary>
/// Cung cấp ID của người dùng đã xác thực để controller/service không lấy người thực hiện từ body do client gửi.
/// </summary>
public interface ICurrentUser { Guid UserId { get; } }

/// <summary>
/// Đọc UserId từ claims của HttpContext hiện hành; thiếu định danh GUID hợp lệ thì từ chối bằng
/// UnauthorizedAccessException.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    // UserId: Đọc NameIdentifier trong claims đã xác thực; thiếu GUID hợp lệ thì ném UnauthorizedAccessException.
    public Guid UserId
    {
        get
        {
            var value = accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out var id) ? id : throw new UnauthorizedAccessException("Authenticated user identity is missing.");
        }
    }
}
