using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API hồ sơ và lịch sử trận được phép công khai của player; kết hợp profile, ranking và history thay vì trả entity
/// tài khoản.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/players/{playerId:guid}")]
public sealed class PlayersController(AppDbContext db, PlayerProfileService profiles,
    RankingService ranking, MatchHistoryService history) : ControllerBase
{
    // Profile: Đọc hồ sơ công khai của player khác theo playerId dạng GUID; không trả dữ liệu xác thực riêng tư.
    // API: GET /api/v1/players/{playerId:guid}.
    // Luồng: PlayersController.Profile → PlayerProfileService.ProfileAsync → RankingService.MeAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    public async Task<ActionResult<PublicPlayerProfileDto>> Profile(Guid playerId, CancellationToken ct)
    {
        await RequirePlayer(playerId, ct);
        var description = await db.Players.AsNoTracking().Where(x => x.Id == playerId).Select(x => x.Description).SingleAsync(ct);
        var ownedHeroCount = await (from ownership in db.PlayerHeroes.AsNoTracking()
            join hero in db.Heroes.AsNoTracking() on ownership.HeroId equals hero.Id
            where ownership.PlayerId == playerId && hero.IsEnabled && !hero.Code.StartsWith("dev-") && !hero.Name.StartsWith("DEV")
            select hero.Id).Distinct().CountAsync(ct);
        return Ok(new PublicPlayerProfileDto(await profiles.ProfileAsync(playerId, ct), description ?? "",
            await ranking.MeAsync(playerId, ct), ownedHeroCount));
    }

    // Matches: Phân trang lịch sử trận được phép công khai của player đang xem hồ sơ.
    // API: GET /api/v1/players/{playerId:guid}/matches.
    // Luồng: PlayersController.Matches → MatchHistoryService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("matches")]
    public async Task<ActionResult<PublicMatchPageDto>> Matches(Guid playerId, [FromQuery] string? cursor = null,
        [FromQuery] int limit = 20, [FromQuery] string? mode = null, [FromQuery] string? outcome = null, CancellationToken ct = default)
    {
        await RequirePlayer(playerId, ct);
        var page = await history.ListAsync(playerId, cursor, limit, mode, outcome, ct, publicView: true);
        return Ok(new PublicMatchPageDto(page.Items.Select(x => new PublicMatchListItemDto(x.MatchId, x.Mode, x.Status,
            x.Side, x.Result, x.EndReason, x.CreatedAt, x.EndedAt, x.Outcome, x.EloBefore, x.EloAfter, x.EloDelta,
            x.DurationSeconds, x.ReplayAvailable, x.Sides!.Select(s => s with { IsSelf = false }).ToArray())).ToArray(), page.NextCursor));
    }

    // Match: Đọc chi tiết một trận công khai gắn với player; service áp dụng điều kiện hiển thị trước khi trả dữ liệu.
    // API: GET /api/v1/players/{playerId:guid}/matches/{matchId:guid}.
    // Luồng: PlayersController.Match → MatchHistoryService.DetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("matches/{matchId:guid}")]
    public async Task<ActionResult<PublicMatchDetailDto>> Match(Guid playerId, Guid matchId, CancellationToken ct)
    {
        await RequirePlayer(playerId, ct);
        var match = await history.DetailAsync(playerId, matchId, ct, publicView: true);
        return Ok(new PublicMatchDetailDto(match.MatchId, match.Mode, match.Status, match.Result, match.EndReason,
            match.CreatedAt, match.StartedAt, match.EndedAt, match.Sides.Select(x => new PublicMatchSideDto(
                x.Side, x.Player, x.IsBot, x.Outcome, x.EloBefore, x.EloAfter, x.Lineup)).ToArray(), match.ReplayAvailable, match.ActionCount));
    }

    // Replay: Đọc replay công khai của trận đã hoàn tất qua service; lọc state riêng tư trước khi trả client.
    // API: GET /api/v1/players/{playerId:guid}/matches/{matchId:guid}/replay.
    // Luồng: PlayersController.Replay → MatchHistoryService.ReplayAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("matches/{matchId:guid}/replay")]
    public async Task<ActionResult<ReplayPageDto>> Replay(Guid playerId, Guid matchId,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(-1, int.MaxValue)] int afterSequence = -1,
        [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        await RequirePlayer(playerId, ct);
        return Ok(await history.ReplayAsync(playerId, matchId, afterSequence, limit, ct, publicView: true));
    }

    // Target ID grants read access only to completed matches that this active player actually joined.
    private async Task RequirePlayer(Guid playerId, CancellationToken ct)
    {
        if (!await db.Players.AsNoTracking().AnyAsync(x => x.Id == playerId && x.Status == "active", ct))
            throw new ApiException(404, "PLAYER_NOT_FOUND", "The player profile is unavailable.");
    }
}
