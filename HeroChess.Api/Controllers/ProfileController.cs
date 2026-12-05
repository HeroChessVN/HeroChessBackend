// Vai trò file: Hồ sơ tài khoản chung; chỉ Player có thêm ví/Elo, Admin không giả lập dữ liệu game.
using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API thông tin tài khoản hiện hành, cập nhật hồ sơ và ảnh đại diện; PlayerProfileService kiểm tra dữ liệu và dựng
/// response.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Account)]
[Route("api/v1")]
public sealed class ProfileController(AppDbContext db, ICurrentUser current, PlayerProfileService profiles) : ControllerBase
{
    // API: GET /api/v1/me.
    // Luồng: ProfileController.Me → PlayerProfileService.MeAsync → AppDbContext; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("me")]
    // Me: userId có ở cả hai loại; playerId/coin/Elo là null cho Admin. Policy kiểm tra status hiện tại.
    public async Task<ActionResult<MeDto>> Me(CancellationToken cancellationToken)
    {
        var account = await db.Users.AsNoTracking().SingleAsync(x => x.Id == current.UserId, cancellationToken);
        if (account is Admin) return Ok(new MeDto(account.Id, account.DisplayName, account.Role, account.Status));
        return Ok(await profiles.MeAsync(current.UserId, cancellationToken));
    }

    // UpdateMe: PATCH hồ sơ hiển thị (tên, ảnh, khung); Admin không có dữ liệu game nên bị chặn.
    // API: PATCH /api/v1/me.
    // Luồng: ProfileController.UpdateMe → PlayerProfileService.UpdateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("me"), Authorize(Policy = AccountPolicies.Player)]
    public async Task<ActionResult<MeDto>> UpdateMe(UpdateProfileRequest request, CancellationToken cancellationToken) =>
        Ok(await profiles.UpdateAsync(current.UserId, request, cancellationToken));

    // UploadAvatar: POST ảnh đại diện tải lên từ máy; multipart với field "file".
    // API: POST /api/v1/me/avatar.
    // Luồng: ProfileController.UploadAvatar → PlayerProfileService.UploadAvatarAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("me/avatar"), Authorize(Policy = AccountPolicies.Player), RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<ActionResult<MeDto>> UploadAvatar(IFormFile? file, CancellationToken cancellationToken) =>
        Ok(await profiles.UploadAvatarAsync(current.UserId, file, cancellationToken));
}
