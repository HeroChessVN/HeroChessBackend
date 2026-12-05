// Vai trò file: HTTP quản trị gift code (admin) và quy đổi mã (player).
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API tạo, cập nhật và tra cứu Gift Code, đối tượng nhận và lịch sử đổi; yêu cầu quyền quản trị tương ứng.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin/gift-codes")]
public sealed class AdminGiftCodeController(AdminGiftCodeService giftCodes, ICurrentUser current) : ControllerBase
{
    // Players: Tìm người chơi cho danh sách người nhận Gift Code; dùng phân trang và yêu cầu quyền cấp mã.
    // API: GET /api/v1/admin/gift-codes/players.
    // Luồng: AdminGiftCodeController.Players → AdminGiftCodeService.PlayersAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("players")]
    [Authorize(Policy = AccountPolicies.GiftCodeWrite)]
    public async Task<ActionResult<GiftCodePlayerPageDto>> Players([FromQuery] string? query = null,
        [FromQuery] string sort = "name", [FromQuery] string? cursor = null, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        Ok(await giftCodes.PlayersAsync(query, sort, cursor, limit, ct));

    // GiftCodes: Danh sách gift code kèm số lượt đã quy đổi.
    // API: GET /api/v1/admin/gift-codes.
    // Luồng: AdminGiftCodeController.GiftCodes → AdminGiftCodeService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet]
    [Authorize(Policy = AccountPolicies.GiftCodeRead)]
    public async Task<ActionResult<AdminGiftCodePageDto>> GiftCodes([FromQuery] string? query, [FromQuery] bool? active,
        [FromQuery] string? cursor, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await giftCodes.ListAsync(query, active, cursor, limit, ct));

    // GiftCodeDetail: Chi tiết một gift code.
    // API: GET /api/v1/admin/gift-codes/{id:guid}.
    // Luồng: AdminGiftCodeController.GiftCodeDetail → AdminGiftCodeService.DetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AccountPolicies.GiftCodeRead)]
    public async Task<ActionResult<AdminGiftCodeDto>> GiftCodeDetail(Guid id, CancellationToken ct = default) =>
        Ok(await giftCodes.DetailAsync(id, ct));

    // CreateGiftCode: Tạo gift code; để trống Code để server sinh mã.
    // API: POST /api/v1/admin/gift-codes.
    // Luồng: AdminGiftCodeController.CreateGiftCode → AdminGiftCodeService.CreateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost]
    [Authorize(Policy = AccountPolicies.GiftCodeWrite)]
    public async Task<ActionResult<AdminGiftCodeDto>> CreateGiftCode(AdminGiftCodeUpsertRequest request, CancellationToken ct = default) =>
        Ok(await giftCodes.CreateAsync(current.UserId, request, ct));

    // UpdateGiftCode: Sửa cấu hình gift code.
    // API: PATCH /api/v1/admin/gift-codes/{id:guid}.
    // Luồng: AdminGiftCodeController.UpdateGiftCode → AdminGiftCodeService.UpdateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("{id:guid}")]
    [Authorize(Policy = AccountPolicies.GiftCodeWrite)]
    public async Task<ActionResult<AdminGiftCodeDto>> UpdateGiftCode(Guid id, AdminGiftCodeUpdateRequest request, CancellationToken ct = default) =>
        Ok(await giftCodes.UpdateAsync(current.UserId, id, request, ct));

    // Redemptions: Lịch sử quy đổi của một gift code.
    // API: GET /api/v1/admin/gift-codes/{id:guid}/redemptions.
    // Luồng: AdminGiftCodeController.Redemptions → AdminGiftCodeService.RedemptionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{id:guid}/redemptions")]
    [Authorize(Policy = AccountPolicies.GiftCodeRead)]
    public async Task<ActionResult<AdminGiftCodeRedemptionPageDto>> Redemptions(Guid id, [FromQuery] string? cursor,
        [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await giftCodes.RedemptionsAsync(id, cursor, limit, ct));
}

/// <summary>
/// API để player đổi Gift Code bằng tài khoản hiện hành; AdminGiftCodeService kiểm tra hạn mức và cấp thưởng nguyên
/// tử.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Player)]
[Route("api/v1/gift-codes")]
public sealed class GiftCodeController(AdminGiftCodeService giftCodes, ICurrentUser current) : ControllerBase
{
    // Redeem: Người chơi quy đổi mã gift code; transaction nguyên tử chống quy đổi trùng.
    // API: POST /api/v1/gift-codes/redeem.
    // Luồng: GiftCodeController.Redeem → AdminGiftCodeService.RedeemAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("redeem")]
    public async Task<ActionResult<RedeemGiftCodeDto>> Redeem(RedeemGiftCodeRequest request, CancellationToken ct = default) =>
        Ok(await giftCodes.RedeemAsync(current.UserId, request, ct));
}
