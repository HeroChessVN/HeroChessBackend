// Vai trò file: Quản lý tài khoản admin và quyền fine-grained. Tạo admin qua API cần quyền 'admin' và luôn ghi audit.
using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// Quản lý vòng đời tài khoản admin qua Identity/EF Core, cập nhật quyền và stamp, kiểm tra ràng buộc và ghi audit.
/// </summary>
public sealed class AdminAccountService(AppDbContext db, AdminAuditWriter audit, UserManager<User> users, TimeProvider clock)
{
    public async Task<AdminAccessDto> AccessAsync(Guid id, CancellationToken ct)
    {
        var row = await db.AdminPermissions.AsNoTracking().SingleOrDefaultAsync(p => p.AdminUserId == id, ct);
        return new(row is null || row.IsSuperAdmin ? [AdminPermissions.Wildcard] : row.Permissions, row?.IsSuperAdmin == true);
    }

    // ListAsync: Danh sách tài khoản admin kèm quyền đang có.
    public async Task<AdminAccountPageDto> ListAsync(CancellationToken ct)
    {
        var admins = await db.Admins.AsNoTracking().Where(x => x.AdminDeletedAt == null).OrderBy(x => x.DisplayName).ToListAsync(ct);
        var ids = admins.Select(x => x.Id).ToArray();
        var rows = await db.AdminPermissions.AsNoTracking().Where(x => ids.Contains(x.AdminUserId)).ToDictionaryAsync(x => x.AdminUserId, ct);
        var items = admins.Select(x => new AdminAccountDto(x.Id, x.DisplayName, x.Email, x.Status,
            rows.TryGetValue(x.Id, out var row) ? row.Permissions : [AdminPermissions.Wildcard], x.CreatedAt, row?.IsSuperAdmin == true)).ToArray();
        return new(items);
    }

    // CreateAsync: Tạo tài khoản admin mới bằng UserManager để mật khẩu được hash đúng chuẩn Identity.
    public async Task<AdminAccountDto> CreateAsync(Guid actorId, AdminCreateAccountRequest request, CancellationToken ct)
    {
        var email = RequireEmail(request.Email);
        var displayName = AdminValidation.RequireName(request.DisplayName, 80);
        var permissions = Normalize(request.Permissions);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = new Admin { DisplayName = displayName, Email = email, UserName = email, EmailConfirmed = true };
        var result = await users.CreateAsync(account, request.Password);
        if (!result.Succeeded)
            throw new ApiException(422, "ACCOUNT_CREATE_FAILED",
                string.Join(" ", result.Errors.Select(x => x.Description)));
        await SetPermissionsAsync(actorId, account.Id, permissions, "admin.account.create", request.Email, ct);
        await transaction.CommitAsync(ct);
        return ToDto(await db.Admins.SingleAsync(x => x.Id == account.Id, ct), permissions);
    }

    // UpdateAsync: Khóa admin cần sửa, kiểm tra thông tin mới và trạng thái, cập nhật tài khoản cùng audit trong transaction.
    public async Task<AdminAccountDto> UpdateAsync(Guid actorId, Guid id, AdminUpdateAccountRequest request, CancellationToken ct)
    {
        var email = RequireEmail(request.Email);
        var name = AdminValidation.RequireName(request.DisplayName, 80);
        if (request.Status is not ("active" or "disabled"))
            throw new ApiException(400, "INVALID_STATUS", "status must be 'active' or 'disabled'.");
        var reason = AdminValidation.RequireReason(request.Reason);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LockAsync(id, ct, actorId, request.CurrentPassword);
        if (actorId == id && target.Status != request.Status)
            throw new ApiException(409, "CANNOT_MODIFY_SELF", "An administrator cannot change their own account status.");
        var before = new { target.Email, target.DisplayName, target.Status };
        if (!string.Equals(target.Email, email, StringComparison.OrdinalIgnoreCase) || target.Status != request.Status)
            target.SecurityStamp = Guid.NewGuid().ToString("N");
        if (!string.Equals(target.Email, email, StringComparison.OrdinalIgnoreCase)) target.EmailConfirmed = false;
        target.Email = email; target.UserName = email; target.DisplayName = name; target.Status = request.Status;
        target.UpdatedAt = clock.GetUtcNow();
        Check(await users.UpdateAsync(target), "ACCOUNT_UPDATE_FAILED");
        audit.Write(actorId, "admin.account.update", "admin", id.ToString("D"), before,
            new { target.Email, target.DisplayName, target.Status }, reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var access = await AccessAsync(id, ct);
        return ToDto(target, access.Permissions) with { IsSuperAdmin = access.IsSuperAdmin };
    }

    // SetPasswordAsync: Đặt mật khẩu admin bằng Identity và cập nhật stamp; dùng từ API quản lý tài khoản, có ghi audit.
    public async Task SetPasswordAsync(Guid actorId, Guid id, AdminSetPasswordRequest request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.NewPassword)) throw new ApiException(400, "PASSWORD_REQUIRED", "A new password is required.");
        var reason = AdminValidation.RequireReason(request.Reason);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LockAsync(id, ct, actorId, request.CurrentPassword);
        var token = await users.GeneratePasswordResetTokenAsync(target);
        Check(await users.ResetPasswordAsync(target, token, request.NewPassword), "PASSWORD_UPDATE_FAILED");
        target.UpdatedAt = clock.GetUtcNow();
        // Never include the password, hash, reset token or stamp in audit data.
        audit.Write(actorId, "admin.password.update", "admin", id.ToString("D"), reason: reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // DeleteAsync: Xóa mềm admin và thu hồi quyền truy cập; chặn actor tự xóa mình để tránh mất tài khoản đang thao tác.
    public async Task DeleteAsync(Guid actorId, Guid id, string reason, CancellationToken ct)
    {
        if (actorId == id) throw new ApiException(409, "CANNOT_DELETE_SELF", "You cannot delete your own administrator account.");
        var text = AdminValidation.RequireReason(reason);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LockAsync(id, ct);
        var before = new { target.Email, target.DisplayName, target.Status };
        // Keep the user row because audit records and issued Gift Codes reference its author.
        target.AdminDeletedAt = clock.GetUtcNow(); target.UpdatedAt = target.AdminDeletedAt.Value;
        target.Status = "disabled"; target.PasswordHash = null; target.SecurityStamp = Guid.NewGuid().ToString("N");
        target.Email = null; target.NormalizedEmail = null;
        target.UserName = null; target.NormalizedUserName = null;
        target.EmailConfirmed = false;
        audit.Write(actorId, "admin.account.delete", "admin", id.ToString("D"), before, new { deleted = true }, text);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // LockAsync: Đọc và khóa dòng user_account của admin còn tồn tại trước khi sửa mật khẩu, quyền hoặc trạng thái.
    private async Task<Admin> LockAsync(Guid id, CancellationToken ct, Guid? self = null, string? password = null)
    {
        var target = await db.Users.FromSqlInterpolated($"SELECT * FROM hero_chess.user_account WHERE id={id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (target is not Admin { AdminDeletedAt: null } admin)
            throw new ApiException(404, "ADMIN_NOT_FOUND", "The administrator account was not found.");
        if (await db.AdminPermissions.AnyAsync(p => p.AdminUserId == id && p.IsSuperAdmin, ct))
        {
            if (self != id) throw new ApiException(403, "SUPER_ADMIN_PROTECTED", "Không được thay đổi tài khoản Super Admin.");
            if (string.IsNullOrEmpty(password) || !await users.CheckPasswordAsync(admin, password))
                throw new ApiException(403, "REAUTH_REQUIRED", "Cần xác nhận mật khẩu hiện tại.");
        }
        return admin;
    }

    // RequireEmail: Chuẩn hóa và kiểm tra email tại luồng CRUD admin, trả lỗi nghiệp vụ nếu không hợp lệ.
    private static string RequireEmail(string? email)
    {
        var value = email?.Trim() ?? "";
        if (!AccountEmailFilter.IsValidEmail(value)) throw new ApiException(400, "INVALID_EMAIL", "A valid email address is required.");
        return value;
    }

    // Check: Chuyển IdentityResult thất bại thành lỗi API 422 để controller và AdminWeb nhận mô tả đúng.
    private static void Check(IdentityResult result, string code)
    {
        if (!result.Succeeded) throw new ApiException(422, code, string.Join(" ", result.Errors.Select(x => x.Description)));
    }

    // ToDto: Chọn thông tin admin được phép trả về cùng quyền; không xuất password hash hoặc SecurityStamp.
    private static AdminAccountDto ToDto(Admin target, string[] permissions) =>
        new(target.Id, target.DisplayName, target.Email, target.Status, permissions, target.CreatedAt);

    // UpdatePermissionsAsync: Thay toàn bộ quyền admin qua Normalize; chỉ cấp toàn quyền khi yêu cầu ghi rõ wildcard.
    public async Task<AdminAccountDto> UpdatePermissionsAsync(Guid actorId, Guid targetAdminId, AdminUpdatePermissionsRequest request, CancellationToken ct)
    {
        var permissions = Normalize(request.Permissions);
        if (actorId == targetAdminId && !permissions.Contains(AdminPermissions.Wildcard) && !permissions.Contains(AdminPermissions.Admin))
            throw new ApiException(409, "CANNOT_MODIFY_SELF", "An administrator cannot revoke their own administrator management permission.");
        var target = await db.Admins.AsNoTracking().SingleOrDefaultAsync(x => x.Id == targetAdminId && x.AdminDeletedAt == null, ct)
            ?? throw new ApiException(404, "ADMIN_NOT_FOUND", "The administrator account was not found.");
        await SetPermissionsAsync(actorId, targetAdminId, permissions, "admin.permissions.update", target.Email, ct);
        return new(target.Id, target.DisplayName, target.Email, target.Status, permissions, target.CreatedAt);
    }

    // SetPermissionsAsync: Thêm hoặc cập nhật dòng quyền của admin cùng audit; không xóa tài khoản hoặc ghi thay đổi ngoài transaction.
    private async Task SetPermissionsAsync(Guid actorId, Guid targetAdminId, string[] permissions, string action, string? entityRef, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(targetAdminId, ct);
        var existing = await db.AdminPermissions.FromSqlInterpolated($"SELECT * FROM hero_chess.admin_permission WHERE admin_user_id={targetAdminId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        var before = existing?.Permissions ?? [AdminPermissions.Wildcard];
        if (existing is null)
            db.AdminPermissions.Add(new AdminPermission { AdminUserId = targetAdminId, Permissions = permissions, UpdatedAt = clock.GetUtcNow(), UpdatedBy = actorId });
        else { existing.Permissions = permissions; existing.UpdatedAt = clock.GetUtcNow(); existing.UpdatedBy = actorId; }
        audit.Write(actorId, action, "admin", targetAdminId.ToString("D"), before, permissions, entityRef);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    // Normalize: Chuẩn hóa danh sách quyền; chỉ nhận key đã biết và giữ wildcard.
    private static string[] Normalize(IReadOnlyList<string>? permissions)
    {
        if (permissions is null || permissions.Count == 0)
            throw new ApiException(400, "EMPTY_PERMISSIONS", "Select at least one permission.");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in permissions)
        {
            var key = raw?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (key == AdminPermissions.Wildcard)
            {
                if (permissions.Count != 1) throw new ApiException(400, "INVALID_PERMISSIONS", "Full access must be selected on its own.");
                return [AdminPermissions.Wildcard];
            }
            if (!AdminPermissions.All.Contains(key))
                throw new ApiException(400, "UNKNOWN_PERMISSION", $"Unknown permission '{key}'.");
            set.Add(key);
        }
        if (set.Count == 0) throw new ApiException(400, "EMPTY_PERMISSIONS", "At least one permission is required.");
        return set.OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }
}
