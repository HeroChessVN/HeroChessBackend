// Vai trò file: HTTP đọc trận/replay và command fallback; REST và WS dùng chung MatchCommandService.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API đọc trạng thái, nước hợp lệ, dự báo, lịch sử/replay và gửi command; lệnh được xử lý tập trung ở
/// MatchCommandService.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/matches")]
public sealed class MatchesController(ICurrentUser current, MatchReadService read, MatchCommandService commands, MatchHistoryService history) : ControllerBase
{
    // State: GET snapshot hiện tại có kiểm tra participant.
    // API: GET /api/v1/matches/{id:guid}/state.
    // Luồng: MatchesController.State → MatchReadService.StateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/state")] public async Task<ActionResult<MatchStateDto>> State(Guid id, CancellationToken ct) => Ok(await read.StateAsync(current.UserId, id, ct));
    // Legal: GET legal moves từ Rules server.
    // API: GET /api/v1/matches/{id:guid}/legal-actions.
    // Luồng: MatchesController.Legal → MatchReadService.LegalAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/legal-actions")] public async Task<ActionResult<IReadOnlyList<LegalMoveDto>>> Legal(Guid id, CancellationToken ct) => Ok(await read.LegalAsync(current.UserId, id, ct));
    // HeroActions: Trả đích active Quang Trung hợp lệ khi quân thuộc player đến lượt; không thực hiện nước đi.
    // API: GET /api/v1/matches/{id:guid}/hero-actions.
    // Luồng: MatchesController.HeroActions → MatchReadService.HeroActionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/hero-actions")] public async Task<ActionResult<IReadOnlyList<LegalMoveDto>>> HeroActions(Guid id, [FromQuery] Guid pieceId, CancellationToken ct) => Ok(await read.HeroActionsAsync(current.UserId, id, pieceId, ct));
    // Forecast: Đọc dự báo Lam Sơn của lần kích hoạt đã xác thực theo version; service kiểm quyền, nhánh Undo, cache và ngân sách tính.
    // API: GET /api/v1/matches/{id:guid}/forecast.
    // Luồng: MatchesController.Forecast → MatchReadService.ForecastAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/forecast")] public async Task<object> Forecast(Guid id,
        [FromQuery, Microsoft.AspNetCore.Mvc.ModelBinding.BindRequired, System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)] int version,
        [FromServices] HeroChess.Rules.Skills.CommandSkillDispatcher dispatcher, CancellationToken ct) =>
        await read.ForecastAsync(current.UserId, id, version, dispatcher, ct);
    // Command: POST action qua pipeline có dedup/version/transaction.
    // API: POST /api/v1/matches/{id:guid}/commands.
    // Luồng: MatchesController.Command → MatchCommandService.ExecuteAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{id:guid}/commands"), RequestSizeLimit(65536)] public async Task<ActionResult<MatchCommandResultDto>> Command(Guid id, MatchCommandRequest request, CancellationToken ct) => Ok(await commands.ExecuteAsync(current.UserId, id, request, null, ct));
    // List: GET lịch sử trận của actor; lọc theo mode và kết quả nếu client truyền.
    // API: GET /api/v1/matches.
    // Luồng: MatchesController.List → MatchHistoryService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet] public async Task<ActionResult<MatchPageDto>> List([FromQuery] string? cursor, [FromQuery] int limit = 20, [FromQuery] string? mode = null, [FromQuery] string? outcome = null, CancellationToken ct = default) => Ok(await history.ListAsync(current.UserId, cursor, limit, mode, outcome, ct));
    // Detail: GET chi tiết một trận; chỉ participant của trận được xem.
    // API: GET /api/v1/matches/{id:guid}.
    // Luồng: MatchesController.Detail → MatchHistoryService.DetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}")] public async Task<ActionResult<MatchDetailDto>> Detail(Guid id, CancellationToken ct = default) => Ok(await history.DetailAsync(current.UserId, id, ct));
    // Lineup: GET lineup đã đóng băng của trận; bên đối thủ chỉ hiện khi trận đã bắt đầu.
    // API: GET /api/v1/matches/{id:guid}/lineup.
    // Luồng: MatchesController.Lineup → MatchHistoryService.LineupAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/lineup")] public async Task<ActionResult<MatchLineupDto>> Lineup(Guid id, CancellationToken ct = default) => Ok(await history.LineupAsync(current.UserId, id, ct));
    // Replay: GET trang action đã lưu của trận đã bắt đầu, chỉ cho participant.
    // API: GET /api/v1/matches/{id:guid}/replay.
    // Luồng: MatchesController.Replay → MatchHistoryService.ReplayAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/replay")] public async Task<ActionResult<ReplayPageDto>> Replay(Guid id, [FromQuery] int afterSequence = -1, [FromQuery] int limit = 50, CancellationToken ct = default) => Ok(await history.ReplayAsync(current.UserId, id, afterSequence, limit, ct));

    [HttpGet("{id:guid}/replay/analysis")]
    public Task<ReplayAnalysisPage> AnalyseReplayPage(Guid id, [FromServices] HeroChess.Rules.Skills.CommandSkillDispatcher dispatcher,
        [FromQuery] int afterSequence = 0, [FromQuery] int limit = 6, CancellationToken ct = default) =>
        read.AnalyseReplayPageAsync(current.UserId, id, afterSequence, limit, dispatcher, ct);

    [HttpGet("{id:guid}/replay/{sequence:int:min(1)}/analysis")]
    public Task<ReplayMoveAnalysis> AnalyseReplay(Guid id, int sequence,
        [FromServices] HeroChess.Rules.Skills.CommandSkillDispatcher dispatcher, CancellationToken ct) =>
        read.AnalyseReplayAsync(current.UserId, id, sequence, dispatcher, ct);
}
