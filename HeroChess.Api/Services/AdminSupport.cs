// Vai trò file: Service chung cho Admin: ghi audit, phân trang keyset và kiểm tra quyền fine-grained.
using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Thêm bản ghi audit chứa actor, đối tượng và dữ liệu trước/sau vào DbContext của caller; không tự lưu hoặc commit
/// transaction.
/// </summary>
public sealed class AdminAuditWriter(AppDbContext db, TimeProvider clock)
{
    // Write: Thêm dòng admin_audit_log vào DbContext của caller; caller gọi SaveChanges/commit cùng thao tác nghiệp vụ.
    public AdminAuditLog Write(Guid actorUserId, string action, string entityType, string entityId,
        object? before = null, object? after = null, string? reason = null)
    {
        var row = new AdminAuditLog
        {
            Id = Guid.NewGuid(),
            ActorUserId = actorUserId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BeforeData = before is null ? null : GameJson.Document(before),
            AfterData = after is null ? null : GameJson.Document(after),
            Reason = reason,
            CreatedAt = clock.GetUtcNow()
        };
        db.AdminAuditLogs.Add(row);
        return row;
    }
}

/// <summary>
/// Các phép kiểm đầu vào quản trị như giá Xu, SP, mã, tên và lý do; chuyển dữ liệu sai thành ApiException trước khi
/// ghi DB.
/// </summary>
public static class AdminValidation
{
    public const int MaxHeroPrice = 10_000;

    public static long ParseHeroPrice(string value)
    {
        var price = ParseCoinPrice(value);
        if (price > MaxHeroPrice)
            throw new ApiException(400, "HERO_PRICE_TOO_HIGH", $"Hero price cannot exceed {MaxHeroPrice} coins.");
        return price;
    }

    // CoinPrice: Parse giá coin dạng chuỗi; số nguyên >= 0, chuẩn bất biến, không dấu phẩy.
    public static long ParseCoinPrice(string value)
    {
        if (!long.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var price) || price < 0)
            throw new ApiException(400, "INVALID_COIN_PRICE", "coinPrice must be a non-negative integer string.");
        return price;
    }

    // SetupPoints: Luật DB hero_check = class_code = 'GENERAL' OR setup_points >= 1.
    // Không validate ở đây thì Postgres ném lỗi check ra ngoài thành 500 INTERNAL_ERROR.
    public static short RequireSetupPoints(string classCode, int setupPoints, int maximum = 10)
    {
        var minimum = classCode == "GENERAL" ? 0 : 1;
        if (maximum is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(maximum));
        if (setupPoints < minimum || setupPoints > maximum)
            throw new ApiException(422, "INVALID_SETUP_POINTS", $"setupPoints must be an integer from {minimum} to {maximum}.", new { minimum, maximum });
        return (short)setupPoints;
    }

    // Reason: Lý do bắt buộc cho thao tác nhạy cảm; chuẩn hóa khoảng trắng và giới hạn độ dài.
    public static string RequireReason(string? reason, string code = "REASON_REQUIRED")
    {
        var text = reason?.Trim();
        if (string.IsNullOrWhiteSpace(text)) throw new ApiException(400, code, "A reason is required for this action.");
        if (text.Length > 500) throw new ApiException(400, "REASON_TOO_LONG", "The reason must not exceed 500 characters.");
        return text;
    }

    // Name: Kiểm tra tên hiển thị 1..120 ký tự sau trim.
    public static string RequireName(string? value, int maxLength = 120)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text)) throw new ApiException(400, "NAME_REQUIRED", "A name is required.");
        if (text.Length > maxLength) throw new ApiException(400, "NAME_TOO_LONG", $"The name must not exceed {maxLength} characters.");
        return text;
    }

    // Code: Kiểm tra mã định danh viết hoa, gồm chữ/số/dấu gạch.
    public static string RequireCode(string? value)
    {
        var text = value?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(text)) throw new ApiException(400, "CODE_REQUIRED", "A code is required.");
        if (text.Length > 80) throw new ApiException(400, "CODE_TOO_LONG", "The code must not exceed 80 characters.");
        foreach (var ch in text)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
                throw new ApiException(400, "INVALID_CODE", "The code may only contain letters, digits, '-' and '_'.");
        return text;
    }
}
