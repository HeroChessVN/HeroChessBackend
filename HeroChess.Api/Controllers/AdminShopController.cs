// Vai trò file: HTTP quản trị cửa hàng: danh sách, bật/tắt bán, đổi giá và lịch sử mua.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API quản lý danh mục bán, giá Hero và thống kê mua; đọc cả cosmetic bàn cờ/bộ quân cho giao diện cửa hàng quản trị.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin/shop")]
public sealed class AdminShopController(AdminShopService shop, ICurrentUser current) : ControllerBase
{
    // Cosmetics: Liệt kê cosmetic bàn cờ và bộ quân phục vụ màn hình quản lý cửa hàng.
    // API: GET /api/v1/admin/shop/cosmetics.
    // Luồng: AdminShopController.Cosmetics → AdminShopService.ListCosmeticsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("cosmetics")]
    [Authorize(Policy = AccountPolicies.ShopRead)]
    public Task<IReadOnlyList<AdminShopCosmeticDto>> Cosmetics(CancellationToken ct) => shop.ListCosmeticsAsync(ct);

    // Heroes: Danh sách hero trong cửa hàng kèm cờ mua được và số lượt đã mua.
    // API: GET /api/v1/admin/shop/heroes.
    // Luồng: AdminShopController.Heroes → AdminShopService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("heroes")]
    [Authorize(Policy = AccountPolicies.ShopRead)]
    public async Task<ActionResult<AdminShopHeroPageDto>> Heroes([FromQuery] string? query, [FromQuery] bool? inShop,
        [FromQuery] string? cursor, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await shop.ListAsync(query, inShop, cursor, limit, ct));

    // UpdateHero: Đổi giá và/hoặc bật/tắt bán một hero.
    // API: PATCH /api/v1/admin/shop/heroes/{id:guid}.
    // Luồng: AdminShopController.UpdateHero → AdminShopService.UpdateAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("heroes/{id:guid}")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public async Task<ActionResult<AdminHeroDto>> UpdateHero(Guid id, AdminShopUpdateRequest request, CancellationToken ct = default) =>
        Ok(await shop.UpdateAsync(current.UserId, id, request, ct));

    // BatchPrices: Đổi giá nhiều hero; lỗi từng dòng được báo riêng.
    // API: PATCH /api/v1/admin/shop/prices.
    // Luồng: AdminShopController.BatchPrices → AdminShopService.BatchUpdatePricesAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("prices")]
    [Authorize(Policy = AccountPolicies.ShopWrite)]
    public async Task<ActionResult<AdminBatchPriceResultDto>> BatchPrices(AdminBatchPriceRequest request, CancellationToken ct = default) =>
        Ok(await shop.BatchUpdatePricesAsync(current.UserId, request, ct));

    // Purchases: Lịch sử mua hero trong cửa hàng.
    // API: GET /api/v1/admin/shop/purchases.
    // Luồng: AdminShopController.Purchases → AdminShopService.PurchasesAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("purchases")]
    [Authorize(Policy = AccountPolicies.ShopRead)]
    public async Task<ActionResult<AdminPurchasePageDto>> Purchases([FromQuery] Guid? heroId, [FromQuery] string? cursor,
        [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await shop.PurchasesAsync(heroId, cursor, limit, ct));
}
