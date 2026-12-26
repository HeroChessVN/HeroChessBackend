using HeroChess.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using HeroChess.Api.Services;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Auth;

// Limits run before lookup, including unknown addresses, to avoid exposing account existence through 429s.
public sealed class AccountEmailFilter(IOptions<AccountEmailOptions> options) : IEndpointFilter, IDisposable
{
    private readonly PartitionedRateLimiter<string> emails = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new() { PermitLimit = 1, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    private readonly PartitionedRateLimiter<string> addresses = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new() { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    private readonly FixedWindowRateLimiter global = new(new() { PermitLimit = 60, Window = TimeSpan.FromHours(1), QueueLimit = 0 });

    // InvokeAsync: Filter bao quanh Identity API: chuẩn hóa lỗi đăng nhập, kiểm tra email và giới hạn gửi thư, định dạng phản hồi xác minh cho trang web.
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        // Identity cũng có đường đổi email riêng. Super Admin phải dùng luồng có xác thực lại và audit.
        if (context.Arguments.OfType<InfoRequest>().Any(r => !string.IsNullOrEmpty(r.NewEmail)) &&
            Guid.TryParse(context.HttpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id))
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            if (await db.AdminPermissions.AnyAsync(p => p.AdminUserId == id && p.IsSuperAdmin, context.HttpContext.RequestAborted))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        var email = context.Arguments.Select(a => a switch
        {
            RegisterRequest r => r.Email,
            ResendConfirmationEmailRequest r => r.Email,
            ForgotPasswordRequest r => r.Email,
            ResetPasswordRequest r => r.Email,
            _ => null
        }).FirstOrDefault(e => e is not null);
        if (email is not null && !IsValidEmail(email))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address without surrounding spaces."] });

        var sendsEmail = context.Arguments.Any(a => a is RegisterRequest or ResendConfirmationEmailRequest or ForgotPasswordRequest);
        if (options.Value.Enabled && sendsEmail && email is not null)
            Check(email, context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        var result = await next(context);
        var response = result;
        while (response is INestedHttpResult nested) response = nested.Result;
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) && request.Path.Equals(new PathString("/api/v1/auth/confirmEmail")) &&
            request.GetTypedHeaders().Accept?.Any(a => a.MediaType.Value == "text/html" && (a.Quality ?? 1) > 0) == true)
        {
            // Keep Identity's validation and API responses; browsers get a token-free result page.
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            var status = (response as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
            var outcome = status is >= 200 and < 300 ? "success" : status is >= 400 and < 500 ? "invalid" : "error";
            return Results.Redirect("/account/confirm-email.html?status=" + outcome);
        }
        if (context.Arguments.Any(a => a is LoginRequest) && response is ProblemHttpResult { StatusCode: 401 } problem)
        {
            var (code, message) = problem.ProblemDetails.Detail switch
            {
                "NotAllowed" => ("LOGIN_NOT_ALLOWED", "Không thể đăng nhập. Nếu chưa xác minh email, hãy mở liên kết trong thư hoặc chọn gửi lại email xác minh."),
                "LockedOut" => ("ACCOUNT_LOCKED", "Tài khoản tạm thời bị khóa. Vui lòng thử lại sau."),
                "RequiresTwoFactor" => ("TWO_FACTOR_REQUIRED", "Tài khoản yêu cầu xác thực hai bước."),
                _ => ("INVALID_CREDENTIALS", "Email hoặc mật khẩu không đúng. Vui lòng kiểm tra lại.")
            };
            // Preserve Identity's HTTP status/detail while adding the normal client-facing error fields.
            problem.ProblemDetails.Extensions["code"] = code;
            problem.ProblemDetails.Extensions["message"] = message;
            problem.ProblemDetails.Extensions["requestId"] = context.HttpContext.TraceIdentifier;
        }
        return result;
    }

    // IsValidEmail: Kiểm tra email tại biên API, loại khoảng trắng ngoài, ký tự điều khiển và địa chỉ không hợp lệ.
    public static bool IsValidEmail(string email) => email.Length is > 0 and <= 254 && email == email.Trim() &&
        !email.Any(char.IsControl) && new EmailAddressAttribute().IsValid(email) &&
        MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;

    // Check: Giới hạn gửi email theo IP, digest địa chỉ nhận và toàn hệ thống; được luồng xác minh/reset dùng trước khi gửi thư.
    public void Check(string email, string address)
    {
        using var ip = addresses.AttemptAcquire(address);
        Require(ip, 60);
        // Store a digest instead of the email in process-local limiter partitions.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant())));
        using var own = emails.AttemptAcquire(key);
        Require(own, 60);
        using var all = global.AttemptAcquire();
        Require(all, 3600);
    }

    // Require: Chuyển kết quả rate limiter bị từ chối thành 429 kèm thời gian thử lại, dùng trong Check.
    private static void Require(RateLimitLease lease, int fallback)
    {
        if (!lease.IsAcquired)
            throw TrafficLimits.Rejected("RATE_LIMITED", lease.TryGetMetadata(MetadataName.RetryAfter, out var time)
                ? Math.Max(1, (int)Math.Ceiling(time.TotalSeconds)) : fallback);
    }

    // Dispose: Giải phóng các limiter khi filter singleton kết thúc vòng đời ứng dụng.
    public void Dispose() { emails.Dispose(); addresses.Dispose(); global.Dispose(); }
}
