// Vai trò file: Chỉ Admin active được truy cập; policy đối chiếu DB thay vì chỉ tin role claim cũ.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API sửa giá Hero/cosmetic và đọc audit; thay đổi giá bàn cờ/bộ quân đi qua transaction của AdminService.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Admin), Route("api/v1/admin")]
public sealed class AdminController(AdminService admin, ICurrentUser current) : ControllerBase
{
    // HeroPrice: PATCH giá hero và ghi audit qua AdminService.
    // API: PATCH /api/v1/admin/heroes/{id:guid}/price.
    // Luồng: AdminController.HeroPrice → AdminService.UpdateHeroPriceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("heroes/{id:guid}/price")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public async Task<ActionResult<AdminPriceDto>> HeroPrice(Guid id, UpdatePriceRequest request, CancellationToken ct) => Ok(await admin.UpdateHeroPriceAsync(current.UserId, id, request, ct));
    // CosmeticPrice: PATCH giá cosmetic và ghi audit.
    // API: PATCH /api/v1/admin/cosmetics/{id:guid}/price.
    // Luồng: AdminController.CosmeticPrice → AdminService.UpdateCosmeticPriceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("cosmetics/{id:guid}/price")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public async Task<ActionResult<AdminPriceDto>> CosmeticPrice(Guid id, UpdatePriceRequest request, CancellationToken ct) => Ok(await admin.UpdateCosmeticPriceAsync(current.UserId, id, request, ct));
    // BoardPrice: Cập nhật giá Xu của bàn cờ trong cửa hàng; kiểm tra quyền quản trị và ghi nhận thay đổi.
    // API: PATCH /api/v1/admin/board-cosmetics/{id:guid}/price.
    // Luồng: AdminController.BoardPrice → AdminService.UpdateBoardPriceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("board-cosmetics/{id:guid}/price")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public Task<AdminPriceDto> BoardPrice(Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        admin.UpdateBoardPriceAsync(current.UserId, id, request, ct);

    // PiecePrice: Sửa giá bộ quân trong catalog cửa hàng; service khóa giá hiện tại, xác thực request và ghi audit.
    // API: PATCH /api/v1/admin/piece-cosmetics/{id:guid}/price.
    // Luồng: AdminController.PiecePrice → AdminService.UpdatePiecePriceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("piece-cosmetics/{id:guid}/price")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public Task<AdminPriceDto> PiecePrice(Guid id, UpdatePriceRequest request, CancellationToken ct) =>
        admin.UpdatePiecePriceAsync(current.UserId, id, request, ct);
    // Audit: GET lịch sử thao tác admin theo cursor.
    // API: GET /api/v1/admin/audit.
    // Luồng: AdminController.Audit → AdminService.AuditAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("audit")]
    [Authorize(Policy = AccountPolicies.AuditRead)]
    public async Task<ActionResult<AdminAuditPageDto>> Audit([FromQuery] string? cursor, [FromQuery] int limit = 20,
        [FromQuery] string? action = null, [FromQuery] string? entityType = null, [FromQuery] string? entityId = null,
        [FromQuery] Guid? actorUserId = null, [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? group = null,
        CancellationToken ct = default) =>
        Ok(await admin.AuditAsync(cursor, limit, action, entityType, entityId, actorUserId, from, to, ct, group));
}
