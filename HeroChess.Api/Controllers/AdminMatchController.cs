// Vai trò file: HTTP tra cứu trận cho admin. Chỉ đọc; không nới quyền xem trận của người chơi.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API quản trị tra cứu trận, đội hình và action đã lưu; dùng AdminMatchService để dựng dữ liệu phục vụ điều tra.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin/matches")]
public sealed class AdminMatchController(AdminMatchService matches) : ControllerBase
{
    // Matches: Danh sách trận với bộ lọc mode/status/thời gian/người chơi.
    // API: GET /api/v1/admin/matches.
    // Luồng: AdminMatchController.Matches → AdminMatchService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<AdminMatchPageDto>> Matches([FromQuery] string? mode, [FromQuery] string? status,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] Guid? playerId,
        [FromQuery] string? cursor, [FromQuery] int limit = 50, [FromQuery] bool flaggedOnly = false, CancellationToken ct = default) =>
        Ok(await matches.ListAsync(mode, status, from, to, playerId, cursor, limit, ct, flaggedOnly));

    // MatchDetail: Chi tiết trận gồm snapshot luật và lineup đã đóng băng.
    // API: GET /api/v1/admin/matches/{id:guid}.
    // Luồng: AdminMatchController.MatchDetail → AdminMatchService.DetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<AdminMatchDetailDto>> MatchDetail(Guid id, CancellationToken ct = default) =>
        Ok(await matches.DetailAsync(id, ct));

    // Actions: Nhật ký hành động theo sequence.
    // API: GET /api/v1/admin/matches/{id:guid}/actions.
    // Luồng: AdminMatchController.Actions → AdminMatchService.ActionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/actions")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<IReadOnlyList<AdminMatchActionDto>>> Actions(Guid id,
        [FromQuery] int afterSequence = -1, [FromQuery] int limit = 100, CancellationToken ct = default) =>
        Ok(await matches.ActionsAsync(id, afterSequence, limit, ct));
}
