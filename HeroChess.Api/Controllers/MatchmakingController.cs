// Vai trò file: Tạo/poll/hủy ticket ghép trận; chưa phải controller sửa state bàn cờ.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API tạo, đọc và hủy ticket ghép Ranked/Bot cho player; MatchmakingService quản lý trạng thái bận và tạo trận.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/matchmaking/tickets")]
public sealed class MatchmakingController(MatchmakingService service, ICurrentUser current) : ControllerBase
{
    // API: POST /api/v1/matchmaking/tickets.
    // Luồng: MatchmakingController.Create → MatchmakingService.CreateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost]
    // Create: POST ranked/bot ticket, trả 201.
    public async Task<ActionResult<MatchmakingTicketDto>> Create(CreateMatchmakingTicketRequest request, CancellationToken ct)
    {
        var ticket = await service.CreateAsync(current.UserId, request.Mode, ct, request.Difficulty);
        return Created($"/api/v1/matchmaking/tickets/{ticket.TicketId}", ticket);
    }
    // Get: GET trạng thái ticket thuộc actor.
    // API: GET /api/v1/matchmaking/tickets/{id:guid}.
    // Luồng: MatchmakingController.Get → MatchmakingService.Get; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}")] public ActionResult<MatchmakingTicketDto> Get(Guid id) => Ok(service.Get(current.UserId, id));
    // Cancel: DELETE ticket còn waiting; không hủy trận đã active.
    // API: DELETE /api/v1/matchmaking/tickets/{id:guid}.
    // Luồng: MatchmakingController.Cancel → MatchmakingService.Cancel; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpDelete("{id:guid}")] public IActionResult Cancel(Guid id) { service.Cancel(current.UserId, id); return NoContent(); }
}
