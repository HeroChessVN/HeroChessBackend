// Vai trò file: HTTP quản lý tài khoản admin và quyền fine-grained. Cần quyền 'admin'.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API quản trị tài khoản admin, mật khẩu và quyền truy cập; lấy actor từ phiên xác thực rồi gọi AdminAccountService.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin/accounts")]
public sealed class AdminAccountController(AdminAccountService accounts, ICurrentUser current) : ControllerBase
{
    [HttpGet("~/api/v1/admin/me")]
    public Task<AdminAccessDto> Me(CancellationToken ct) => accounts.AccessAsync(current.UserId, ct);

    // Accounts: Danh sách tài khoản admin kèm quyền.
    // API: GET /api/v1/admin/accounts.
    // Luồng: AdminAccountController.Accounts → AdminAccountService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    [Authorize(Policy = AccountPolicies.AdminRead)]
    public async Task<ActionResult<AdminAccountPageDto>> Accounts(CancellationToken ct = default) =>
        Ok(await accounts.ListAsync(ct));

    // CreateAccount: Tạo tài khoản admin mới (đường cấp admin ở production).
    // API: POST /api/v1/admin/accounts.
    // Luồng: AdminAccountController.CreateAccount → AdminAccountService.CreateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost]
    [Authorize(Policy = AccountPolicies.AdminWrite)]
    public async Task<ActionResult<AdminAccountDto>> CreateAccount(AdminCreateAccountRequest request, CancellationToken ct = default) =>
        Ok(await accounts.CreateAsync(current.UserId, request, ct));

    // UpdateAccount: Sửa thông tin và trạng thái admin theo quyền quản trị; service kiểm tra xung đột email và ghi audit.
    // API: PUT /api/v1/admin/accounts/{id:guid}.
    // Luồng: AdminAccountController.UpdateAccount → AdminAccountService.UpdateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("{id:guid}")]
    [Authorize(Policy = AccountPolicies.AdminWrite)]
    public async Task<ActionResult<AdminAccountDto>> UpdateAccount(Guid id, AdminUpdateAccountRequest request, CancellationToken ct = default) =>
        Ok(await accounts.UpdateAsync(current.UserId, id, request, ct));

    // SetPassword: Đặt mật khẩu mới cho admin qua UserManager; service cập nhật stamp và audit, không trả mật khẩu trong response.
    // API: PUT /api/v1/admin/accounts/{id:guid}/password.
    // Luồng: AdminAccountController.SetPassword → AdminAccountService.SetPasswordAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("{id:guid}/password")]
    [Authorize(Policy = AccountPolicies.AdminWrite)]
    public async Task<IActionResult> SetPassword(Guid id, AdminSetPasswordRequest request, CancellationToken ct = default)
    {
        await accounts.SetPasswordAsync(current.UserId, id, request, ct);
        return NoContent();
    }

    // DeleteAccount: Xóa mềm tài khoản admin khác với lý do; service chặn tự xóa tài khoản đang dùng.
    // API: DELETE /api/v1/admin/accounts/{id:guid}.
    // Luồng: AdminAccountController.DeleteAccount → AdminAccountService.DeleteAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AccountPolicies.AdminWrite)]
    public async Task<IActionResult> DeleteAccount(Guid id, [FromQuery] string reason, CancellationToken ct = default)
    {
        await accounts.DeleteAsync(current.UserId, id, reason, ct);
        return NoContent();
    }

    // UpdatePermissions: Thay toàn bộ quyền của một tài khoản admin.
    // API: PUT /api/v1/admin/accounts/{id:guid}/permissions.
    // Luồng: AdminAccountController.UpdatePermissions → AdminAccountService.UpdatePermissionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("{id:guid}/permissions")]
    [Authorize(Policy = AccountPolicies.AdminWrite)]
    public async Task<ActionResult<AdminAccountDto>> UpdatePermissions(Guid id, AdminUpdatePermissionsRequest request,
        CancellationToken ct = default) =>
        Ok(await accounts.UpdatePermissionsAsync(current.UserId, id, request, ct));

    // PermissionCatalog: Danh sách quyền hợp lệ để AdminWeb dựng form phân quyền.
    // API: GET /api/v1/admin/permissions.
    // Luồng: AdminAccountController.Permissions → AdminPermissions.Describe; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("/api/v1/admin/permissions")]
    [Authorize(Policy = AccountPolicies.AdminRead)]
    public ActionResult<IReadOnlyList<AdminPermissionDto>> Permissions() => Ok(AdminPermissions.Describe());
}
