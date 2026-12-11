using HeroChess.Api.Services;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using HeroChess.Api.Data;

namespace HeroChess.Api.Infrastructure;

/// <summary>Client cũ không được gửi lệnh gameplay sau chuyển phiên bản bố trí quân.</summary>
public sealed class GameplayClientCompatibility(GameReleaseService releases, AppDbContext db) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        var path = request.Path.Value ?? "";
        if (request.Method != "GET" && (path.StartsWith("/api/v1/lineups", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/matchmaking", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/rooms", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/matches", StringComparison.OrdinalIgnoreCase)))
        {
            var ct = context.HttpContext.RequestAborted;
            string? minimumVersion;
            if (path.StartsWith("/api/v1/matches/", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(path.Split('/')[4], out var matchId))
            {
                // Trận đã tạo giữ yêu cầu client của release riêng; publish mới không khóa người đang chơi.
                minimumVersion = await (from match in db.Matches.AsNoTracking()
                    join release in db.GameReleases.AsNoTracking() on match.RulesetId equals release.RulesetId
                    where match.Id == matchId && release.Status == "published"
                    select release.MinClientVersion).SingleOrDefaultAsync(ct);
            }
            else minimumVersion = (await releases.CurrentAsync(ct))?.MinClientVersion;
            if (minimumVersion is not null && (request.Headers["X-HeroChess-Capabilities"].ToString() != "army-v2" ||
                !Version.TryParse(request.Headers["X-HeroChess-Client-Version"].ToString(), out var version) ||
                version < Version.Parse(minimumVersion)))
                throw new ApiException(426, "CLIENT_UPDATE_REQUIRED", "Update Hero Chess before playing this release.", new { MinClientVersion = minimumVersion, SchemaVersion = 2 });
        }
        await next();
    }
}
