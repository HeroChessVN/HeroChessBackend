// Vai trò file: HTTP CRUD đội hình; actor lấy từ token, không nhận playerId tự khai trong body.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API CRUD đội hình đã lưu và validation; LineupService quản lý revision còn LineupValidator kiểm tra luật đội hình.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Player)]
[Route("api/v1/lineups")]
public sealed class LineupsController(LineupService service, ICurrentUser current) : ControllerBase
{
    [HttpPost("{id:guid}/copy-to-current")]
    public Task<LineupDto> CopyToCurrent(Guid id, CancellationToken ct) => service.CopyToCurrentAsync(current.UserId, id, ct);
    // API: GET /api/v1/lineups.
    // Luồng: LineupsController.List → LineupService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    // List: GET danh sách lineup của actor.
    public async Task<ActionResult<IReadOnlyList<LineupDto>>> List(CancellationToken cancellationToken, [FromQuery] Guid? matchId = null) => Ok(await service.ListAsync(current.UserId, cancellationToken, matchId));

    // API: POST /api/v1/lineups.
    // Luồng: LineupsController.Create → LineupService.CreateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost]
    // Create: POST lineup đã validate; trả 201 kèm URL tài nguyên.
    public async Task<ActionResult<LineupDto>> Create(SaveLineupRequest request, CancellationToken cancellationToken)
    {
        var lineup = await service.CreateAsync(current.UserId, request, cancellationToken);
        return Created($"/api/v1/lineups/{lineup.Id}", lineup);
    }

    // API: PUT /api/v1/lineups/{id:guid}.
    // Luồng: LineupsController.Update → LineupService.UpdateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("{id:guid}")]
    // Update: PUT lineup theo ID và expectedRevision.
    public async Task<ActionResult<LineupDto>> Update(Guid id, SaveLineupRequest request, CancellationToken cancellationToken) =>
        Ok(await service.UpdateAsync(current.UserId, id, request, cancellationToken));

    // API: DELETE /api/v1/lineups/{id:guid}.
    // Luồng: LineupsController.Delete → LineupService.DeleteAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpDelete("{id:guid}")]
    // Delete: DELETE lineup đúng owner/revision; thành công trả 204.
    public async Task<IActionResult> Delete(Guid id, [FromQuery] int expectedRevision, CancellationToken cancellationToken)
    {
        await service.DeleteAsync(current.UserId, id, expectedRevision, cancellationToken);
        return NoContent();
    }
}
