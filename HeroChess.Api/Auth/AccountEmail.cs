using System.Net;
using System.Net.Mail;
using System.Text.Encodings.Web;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Auth;

/// <summary>
/// Cấu hình bật gửi email, máy chủ SMTP và địa chỉ công khai dùng tạo liên kết xác minh/đặt lại mật khẩu.
/// </summary>
public sealed class AccountEmailOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "smtp.gmail.com";
    public int Port { get; set; } = 587;
    public string Sender { get; set; } = "";
    public string Password { get; set; } = "";
    public string PublicOrigin { get; set; } = "";
    public DateTimeOffset RequireConfirmedAfter { get; set; }

    // IsValid: Kiểm tra cấu hình SMTP và public HTTPS origin trước khi bật luồng email; không cho khởi động với cấu hình gửi thiếu hoặc origin không an toàn.
    public bool IsValid() => !Enabled ||
        (Port is > 0 and <= 65535 && !string.IsNullOrWhiteSpace(Host) &&
         MailAddress.TryCreate(Sender, out var address) && address.Address == Sender &&
         !string.IsNullOrWhiteSpace(Password) && RequireConfirmedAfter != default &&
         Uri.TryCreate(PublicOrigin, UriKind.Absolute, out var origin) && origin.Scheme == "https" &&
         origin.AbsolutePath == "/" && origin.Query == "" && origin.Fragment == "" && origin.UserInfo == "");
}

// Existing users retain login access without falsely marking their mailbox as verified.
public sealed class AccountEmailConfirmation(IOptions<AccountEmailOptions> options) : IUserConfirmation<User>
{
    // IsConfirmedAsync: Được Identity gọi lúc đăng nhập; áp dụng mốc rollout email để tài khoản cũ không bị khóa nhầm, tài khoản mới phải xác minh theo cấu hình.
    public async Task<bool> IsConfirmedAsync(UserManager<User> manager, User user) =>
        !options.Value.Enabled || user.CreatedAt < options.Value.RequireConfirmedAfter ||
        await manager.IsEmailConfirmedAsync(user);
}

/// <summary>
/// Adapter gửi email của ASP.NET Core Identity qua SMTP; tạo liên kết từ origin tin cậy và chuyển lỗi gửi thư thành
/// lỗi API.
/// </summary>
public sealed class AccountEmailSender(IOptions<AccountEmailOptions> options, ILogger<AccountEmailSender> logger) : IEmailSender<User>
{
    // SendConfirmationLinkAsync: Gửi thư xác minh của Identity với host lấy từ cấu hình tin cậy; phục vụ register và resendConfirmationEmail.
    public Task SendConfirmationLinkAsync(User user, string email, string confirmationLink)
    {
        // Identity generates a request-host URL. Only retain its query, never trust that host in emails.
        var link = ConfirmationUrl(options.Value.PublicOrigin, confirmationLink);
        return Send(email, "Xác minh email HeroChess", "Xác minh email", link,
            "Bấm nút bên dưới để xác minh email của tài khoản HeroChess. Liên kết có hiệu lực 30 phút.");
    }

    // SendPasswordResetCodeAsync: Tạo link đặt lại mật khẩu chứa mã trong fragment rồi gửi thư cho forgotPassword; tránh đưa mã vào URL request server.
    public Task SendPasswordResetCodeAsync(User user, string email, string resetCode) =>
        Send(email, "Đặt lại mật khẩu HeroChess", "Đặt lại mật khẩu",
            // Fragment keeps the token out of HTTP request URLs and access logs.
            ResetUrl(options.Value.PublicOrigin, email, resetCode),
            "Bạn đã yêu cầu đặt lại mật khẩu HeroChess. Liên kết có hiệu lực 30 phút và hết hiệu lực sau khi đổi mật khẩu thành công.");

    // SendPasswordResetLinkAsync: Từ chối callback reset-link không dùng trong dự án; luồng resetPassword hiện nhận mã do Identity API cấp.
    public Task SendPasswordResetLinkAsync(User user, string email, string resetLink) =>
        throw new NotSupportedException("HeroChess uses the Identity API reset-code flow.");

    // ConfirmationUrl: Thay host của link Identity bằng public origin được cấu hình, chỉ giữ query xác minh cần thiết.
    public static string ConfirmationUrl(string origin, string generated) => origin.TrimEnd('/') +
        "/api/v1/auth/confirmEmail" + new Uri(WebUtility.HtmlDecode(generated), UriKind.Absolute).Query;

    // ResetUrl: Ghép email và mã reset vào fragment của trang đặt lại mật khẩu; trang web đọc fragment rồi gọi API resetPassword.
    public static string ResetUrl(string origin, string email, string code) => origin.TrimEnd('/') + "/account/reset-password.html#" +
        QueryHelpers.AddQueryString("", new Dictionary<string, string?> { ["email"] = email, ["code"] = code }).TrimStart('?');

    // Send: Gửi HTML email qua SMTP với timeout và lỗi nghiệp vụ 503; dùng chung cho xác minh và đặt lại mật khẩu.
    private async Task Send(string email, string subject, string label, string link, string explanation)
    {
        var config = options.Value;
        if (!config.Enabled) return; // Local/test mode only. Deployment instructions explicitly enable delivery.
        var encoder = HtmlEncoder.Default;
        using var message = new MailMessage(new MailAddress(config.Sender, "HeroChess"), new MailAddress(email))
        {
            Subject = subject,
            IsBodyHtml = true,
            Body = $"<h2>HeroChess</h2><p>{encoder.Encode(explanation)}</p>" +
                   $"<p><a href=\"{encoder.Encode(link)}\">{encoder.Encode(label)}</a></p>" +
                   "<p>Nếu bạn không yêu cầu thao tác này, hãy bỏ qua email.</p>"
        };
        using var smtp = new SmtpClient(config.Host, config.Port)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(config.Sender, config.Password.Replace(" ", ""))
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await smtp.SendMailAsync(message, timeout.Token); }
        catch (Exception exception) when (exception is SmtpException or OperationCanceledException)
        {
            // SMTP exceptions may contain recipient addresses. Do not log their message or credentials.
            logger.LogWarning("Account email delivery failed ({FailureType})", exception.GetType().Name);
            throw new ApiException(503, "EMAIL_DELIVERY_FAILED", "Email delivery is temporarily unavailable. Please try again later.");
        }
    }
}
