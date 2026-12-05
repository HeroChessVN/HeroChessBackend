// Vai trò file: HTTP quản trị người chơi: tìm kiếm, hồ sơ, ban/mở khoá, điều chỉnh ví và bộ sưu tập.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API quản lý player: trạng thái, điều chỉnh Xu, quyền sở hữu Hero và lịch sử giao dịch; mỗi thao tác đi qua service
/// và audit.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin/players")]
public sealed class AdminPlayerController(AdminPlayerService players, ICurrentUser current) : ControllerBase
{
    // Players: Danh sách người chơi kèm Elo, số dư và số hero.
    // API: GET /api/v1/admin/players.
    // Luồng: AdminPlayerController.Players → AdminPlayerService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    [Authorize(Policy = AccountPolicies.PlayerRead)]
    public async Task<ActionResult<AdminPlayerPageDto>> Players([FromQuery] string? query, [FromQuery] string? status,
        [FromQuery] string? cursor, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await players.ListAsync(query, status, cursor, limit, ct));

    // PlayerDetail: Hồ sơ đầy đủ của một người chơi.
    // API: GET /api/v1/admin/players/{id:guid}.
    // Luồng: AdminPlayerController.PlayerDetail → AdminPlayerService.DetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AccountPolicies.PlayerRead)]
    public async Task<ActionResult<AdminPlayerDetailDto>> PlayerDetail(Guid id, CancellationToken ct = default) =>
        Ok(await players.DetailAsync(id, ct));

    // SetStatus: Ban hoặc mở khoá tài khoản; lý do bắt buộc.
    // API: PATCH /api/v1/admin/players/{id:guid}/status.
    // Luồng: AdminPlayerController.SetStatus → AdminPlayerService.SetStatusAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("{id:guid}/status")]
    [Authorize(Policy = AccountPolicies.PlayerWrite)]
    public async Task<ActionResult<AdminPlayerDto>> SetStatus(Guid id, AdminPlayerStatusRequest request, CancellationToken ct = default) =>
        Ok(await players.SetStatusAsync(current.UserId, id, request, ct));

    // AdjustCoins: Cộng/trừ coin thủ công.
    // API: POST /api/v1/admin/players/{id:guid}/coins.
    // Luồng: AdminPlayerController.AdjustCoins → AdminPlayerService.AdjustCoinsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{id:guid}/coins")]
    [Authorize(Policy = AccountPolicies.PlayerWrite)]
    public async Task<ActionResult<AdminCoinAdjustmentDto>> AdjustCoins(Guid id, AdminCoinAdjustmentRequest request, CancellationToken ct = default) =>
        Ok(await players.AdjustCoinsAsync(current.UserId, id, request, ct));

    // GrantHero: Cấp hero cho người chơi.
    // API: POST /api/v1/admin/players/{id:guid}/heroes.
    // Luồng: AdminPlayerController.GrantHero → AdminPlayerService.GrantHeroAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{id:guid}/heroes")]
    [Authorize(Policy = AccountPolicies.PlayerWrite)]
    public async Task<ActionResult<AdminOwnedHeroDto>> GrantHero(Guid id, AdminGrantHeroRequest request, CancellationToken ct = default) =>
        Ok(await players.GrantHeroAsync(current.UserId, id, request, ct));

    // RevokeHero: Thu hero do admin cấp.
    // API: DELETE /api/v1/admin/players/{id:guid}/heroes/{heroId:guid}.
    // Luồng: AdminPlayerController.RevokeHero → AdminPlayerService.RevokeHeroAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpDelete("{id:guid}/heroes/{heroId:guid}")]
    [Authorize(Policy = AccountPolicies.PlayerWrite)]
    public async Task<ActionResult<AdminOwnedHeroDto>> RevokeHero(Guid id, Guid heroId, [FromQuery] string? reason, CancellationToken ct = default) =>
        Ok(await players.RevokeHeroAsync(current.UserId, id, heroId, reason, ct));

    // Transactions: Lịch sử biến động ví của một người chơi.
    // API: GET /api/v1/admin/players/{id:guid}/transactions.
    // Luồng: AdminPlayerController.Transactions → AdminPlayerService.TransactionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/transactions")]
    [Authorize(Policy = AccountPolicies.PlayerRead)]
    public async Task<ActionResult<IReadOnlyList<AdminWalletTransactionDto>>> Transactions(Guid id, CancellationToken ct = default) =>
        Ok(await players.TransactionsAsync(id, ct));
}