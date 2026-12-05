// Vai trò file: HTTP có bearer auth dùng để xin vé mở WebSocket.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API cấp vé WebSocket ngắn hạn gắn với player và security stamp; client dùng vé để mở kết nối thay vì đưa access
/// token vào URL.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/ws-ticket")]
public sealed class WsTicketController(WsTicketService tickets, ICurrentUser current, IOptions<IdentityOptions> identity) : ControllerBase
{
    // Issue: POST cấp vé một lần và thời gian hết hạn cho actor hiện tại.
    // API: POST /api/v1/ws-ticket.
    // Luồng: WsTicketController.Issue → WsTicketService.Issue; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost] public ActionResult<WsTicketDto> Issue() { var issued = tickets.Issue(current.UserId, User.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType) ?? ""); return Ok(new WsTicketDto(issued.Ticket, issued.ExpiresAt)); }
}
