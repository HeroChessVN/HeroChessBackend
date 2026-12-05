// Vai trò file: Exception nghiệp vụ mang HTTP status, mã lỗi và details; middleware chuyển thành JSON cho client.
namespace HeroChess.Api.Infrastructure;

/// <summary>
/// Lỗi nghiệp vụ mang HTTP status, mã, thông điệp, chi tiết và thời gian thử lại; ApiExceptionMiddleware chuyển thành
/// JSON lỗi.
/// </summary>
public sealed class ApiException(int statusCode, string code, string message, object? details = null, int? retryAfterSeconds = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public object? Details { get; } = details;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}
