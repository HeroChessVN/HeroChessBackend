// Vai trò file: HTTP số liệu admin: dashboard, cân bằng và bot. Chỉ đọc, không sinh số liệu giả.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API số liệu tổng quan, cân bằng nội dung và phân tích bot; chuyển bộ lọc thời gian đến AdminAnalyticsService.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin")]
public sealed class AdminAnalyticsController(AdminAnalyticsService analytics) : ControllerBase
{
    // Stats: Số liệu tổng quan cho dashboard.
    // API: GET /api/v1/admin/stats.
    // Luồng: AdminAnalyticsController.Stats → AdminAnalyticsService.StatsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("stats")]
    [Authorize(Policy = AccountPolicies.ReadAll)]
    public async Task<ActionResult<AdminStatsDto>> Stats([FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, CancellationToken ct = default) =>
        Ok(await analytics.StatsAsync(ct, from, to));

    // Balance: Báo cáo cân bằng theo mode (ranked hoặc bot).
    // API: GET /api/v1/admin/analytics/balance.
    // Luồng: AdminAnalyticsController.Balance → AdminAnalyticsService.BalanceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("analytics/balance")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<AdminBalanceAnalyticsDto>> Balance([FromQuery] string mode = "ranked",
        [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null, [FromQuery] bool includeHeroTrend = false,
        [FromQuery] bool includeTeamTrend = false, CancellationToken ct = default) =>
        Ok(await analytics.BalanceAsync(mode, from, to, ct, includeHeroTrend, includeTeamTrend));

    [HttpGet("analytics/balance/heroes/{heroId:guid}/matches")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> HeroHistory(Guid heroId, [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, [FromQuery] int page = 1, [FromQuery] string? outcome = null,
        [FromQuery] string? player = null, [FromQuery] bool excludeMirrors = false, CancellationToken ct = default) =>
        Ok(await analytics.HeroHistoryAsync(heroId, from, to, page, ct, outcome, player, excludeMirrors));

    [HttpGet("analytics/balance/players/{playerId:guid}/matches")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> PlayerHistory(Guid playerId, [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, [FromQuery] int page = 1, [FromQuery] string? outcome = null,
        [FromQuery] string? mode = null, CancellationToken ct = default) =>
        Ok(await analytics.PlayerHistoryAsync(playerId, from, to, page, ct, outcome, mode));

    [HttpGet("analytics/balance/players/comparison")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> PlayerComparison([FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, [FromQuery] string? mode = null,
        [FromQuery] string? outcome = null, [FromQuery] string? player = null,
        [FromQuery] int offset = 0, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await analytics.PlayerComparisonAsync(from, to, mode, outcome, ct, player, offset, limit));

    [HttpGet("analytics/balance/bot/matches")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> BotHistory([FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, [FromQuery] int page = 1, [FromQuery] string? outcome = null,
        [FromQuery] string? player = null, [FromQuery] string? difficulty = null, CancellationToken ct = default) =>
        Ok(await analytics.BotHistoryAsync(from, to, page, ct, outcome, player, difficulty));

    [HttpGet("analytics/balance/ranked/matches")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> RankedHistory([FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, [FromQuery] int page = 1, [FromQuery] bool firstMove = false,
        [FromQuery] string? outcome = null, CancellationToken ct = default) =>
        Ok(await analytics.RankedHistoryAsync(from, to, page, ct, firstMove, outcome));

    [HttpGet("analytics/balance/teams/matches")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> TeamHistory([FromQuery] string? faction = null, [FromQuery] Guid? skillId = null,
        [FromQuery] bool equipped = false, [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null,
        [FromQuery] int page = 1, [FromQuery] string? outcome = null, [FromQuery] string? player = null,
        [FromQuery] bool excludeMirrors = false, CancellationToken ct = default) =>
        Ok(await analytics.TeamHistoryAsync(faction, skillId, equipped, from, to, page, ct, outcome, player, excludeMirrors));

    // Bot: Báo cáo hiệu suất bot, tách khỏi cân bằng PvP.
    // API: GET /api/v1/admin/analytics/bot.
    // Luồng: AdminAnalyticsController.Bot → AdminAnalyticsService.BotAnalyticsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("analytics/bot")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<AdminBotAnalyticsDto>> Bot([FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null, CancellationToken ct = default) =>
        Ok(await analytics.BotAnalyticsAsync(from, to, ct));

    [HttpGet("analytics/telemetry")]
    [Authorize(Policy = AccountPolicies.ReadAll)]
    public async Task<IActionResult> Telemetry([FromQuery] int days = 30, CancellationToken ct = default) =>
        Ok(await analytics.TelemetryAsync(days, ct));

    [HttpGet("analytics/leaders")]
    [Authorize(Policy = AccountPolicies.ReadAll)]
    public async Task<IActionResult> Leaders([FromQuery] string? metric = null, [FromQuery] int page = 1,
        [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null, CancellationToken ct = default) =>
        Ok(await analytics.LeadersAsync(metric, page, from, to, ct));

    [HttpGet("analytics/players/active")]
    [Authorize(Policy = AccountPolicies.PlayerRead)]
    public async Task<IActionResult> ActivePlayers([FromQuery] DateOnly date, [FromQuery] string indicator = "active", [FromQuery] string? query = null,
        [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok(await analytics.ActivePlayersAsync(date, query, page, ct, indicator));

    [HttpGet("analytics/players/completed-games")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<IActionResult> CompletedGames([FromQuery] DateOnly date, [FromQuery] string? query = null,
        [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok(await analytics.CompletedGamesAsync(date, query, page, ct));

    [HttpGet("analytics/players/daily")]
    [Authorize(Policy = AccountPolicies.ReadAll)]
    public async Task<ActionResult<AdminPlayerTrendDto>> PlayerTrend([FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken ct = default) =>
        Ok(await analytics.PlayerTrendAsync(from, to, ct));

    [HttpGet("analytics/players/activity")]
    [Authorize(Policy = AccountPolicies.ReadAll)]
    public async Task<ActionResult<AdminPlayerActivityDto>> PlayerActivity([FromQuery] string period = "month",
        [FromQuery] DateOnly? date = null, CancellationToken ct = default) =>
        Ok(await analytics.PlayerActivityAsync(period, date, ct));

    [HttpGet("analytics/heroes/{heroId:guid}")]
    [Authorize(Policy = AccountPolicies.AnalyticsRead)]
    public async Task<ActionResult<AdminHeroAnalyticsDto>> HeroAnalytics(Guid heroId, [FromQuery] string mode = "ranked",
        [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? cursor = null, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        Ok(await analytics.HeroAnalyticsAsync(heroId, mode, from, to, cursor, limit, ct));
}
