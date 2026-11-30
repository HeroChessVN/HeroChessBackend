using HeroChess.Api.Auth;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Controllers;

[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/players/{playerId:guid}")]
public sealed class PlayersController(AppDbContext db, PlayerProfileService profiles,
    RankingService ranking, MatchHistoryService history) : ControllerBase
{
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

    [HttpGet("matches/{matchId:guid}")]
    public async Task<ActionResult<PublicMatchDetailDto>> Match(Guid playerId, Guid matchId, CancellationToken ct)
    {
        await RequirePlayer(playerId, ct);
        var match = await history.DetailAsync(playerId, matchId, ct, publicView: true);
        return Ok(new PublicMatchDetailDto(match.MatchId, match.Mode, match.Status, match.Result, match.EndReason,
            match.CreatedAt, match.StartedAt, match.EndedAt, match.Sides.Select(x => new PublicMatchSideDto(
                x.Side, x.Player, x.IsBot, x.Outcome, x.EloBefore, x.EloAfter, x.Lineup)).ToArray(), match.ReplayAvailable, match.ActionCount));
    }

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
