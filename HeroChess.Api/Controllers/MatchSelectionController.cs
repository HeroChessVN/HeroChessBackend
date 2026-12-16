// Vai trò file: HTTP chọn/confirm/hủy selection trước khi trận bắt đầu.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API chọn/xác nhận đội hình cho một trận và hủy bước selecting; service chốt dữ liệu trước khi chuyển active.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/matches/{matchId:guid}")]
public sealed class MatchSelectionController(MatchSelectionService service, MatchSelectionLifetime lifetime, ICurrentUser current) : ControllerBase
{
    // Get: Đọc đội của mình và trạng thái xác nhận hai bên. Kỹ năng chỉ huy đối thủ chỉ hiện sau khi cả hai xác nhận.
    // API: GET /api/v1/matches/{matchId:guid}/selection.
    // Luồng: MatchSelectionController.Get → MatchSelectionService.GetAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("selection")] public async Task<ActionResult<MatchSelectionDto>> Get(Guid matchId, CancellationToken ct) => Ok(await service.GetAsync(current.UserId, matchId, ct));
    // Select: PUT lineup ID + revision vào selection.
    // API: PUT /api/v1/matches/{matchId:guid}/selection.
    // Luồng: MatchSelectionController.Select → MatchSelectionService.SelectAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("selection")] public async Task<ActionResult<MatchSelectionDto>> Select(Guid matchId, SelectLineupRequest request, CancellationToken ct) => Ok(await service.SelectAsync(current.UserId, matchId, request, ct));
    // Confirm: POST khóa lựa chọn; đủ hai bên thì tạo state start.
    // API: POST /api/v1/matches/{matchId:guid}/confirm.
    // Luồng: MatchSelectionController.Confirm → MatchSelectionService.ConfirmAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("confirm")]
    public async Task<ActionResult<MatchSelectionDto>> Confirm(Guid matchId, CancellationToken ct, [FromQuery] bool waitForCountdown = false) =>
        Ok(await service.ConfirmAsync(current.UserId, matchId, ct, waitForCountdown));

    [HttpPost("board-ready")]
    public async Task<IActionResult> BoardReady(Guid matchId, CancellationToken ct)
    {
        await service.BoardReadyAsync(current.UserId, matchId, ct);
        return NoContent();
    }
    // Cancel: DELETE selection của participant; active match phải resign qua command.
    // API: DELETE /api/v1/matches/{matchId:guid}/selection.
    // Luồng: MatchSelectionController.Cancel → MatchSelectionLifetime.CancelAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpDelete("selection")] public async Task<IActionResult> Cancel(Guid matchId, CancellationToken ct)
    { await lifetime.CancelAsync(matchId, current.UserId, null, ct); return NoContent(); }
}
