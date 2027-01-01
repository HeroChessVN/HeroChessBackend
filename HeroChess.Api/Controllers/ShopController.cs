// Vai trò file: HTTP mua hero và xem cửa hàng; quyền sở hữu và giá được kiểm tra trong service.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API danh mục và mua Hero/bàn cờ/bộ quân; nhận Idempotency-Key rồi giao kiểm tra giá, ví và transaction cho
/// ShopService.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/shop")]
public sealed class ShopController(ShopService shop, ShopCatalogService catalog, ICurrentUser current) : ControllerBase
{
    // PurchasePiece: Mua bộ quân bằng giá server và Idempotency-Key; service trừ ví, cấp sở hữu và ghi giao dịch trong cùng transaction.
    // API: POST /api/v1/shop/piece-cosmetics/{id:guid}/purchase.
    // Luồng: ShopController.PurchasePiece → ShopService.PurchasePieceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("piece-cosmetics/{id:guid}/purchase")]
    public Task<PurchasePieceCosmeticDto> PurchasePiece(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopPurchaseRequest? request,
        CancellationToken ct) =>
        shop.PurchasePieceAsync(current.UserId, id, request?.ExpectedCoinPrice,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), ct);

    // PurchaseBoard: Mua bàn cờ bằng giá server và Idempotency-Key; retry cùng nội dung không bị trừ Xu hai lần.
    // API: POST /api/v1/shop/board-cosmetics/{id:guid}/purchase.
    // Luồng: ShopController.PurchaseBoard → ShopService.PurchaseBoardAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("board-cosmetics/{id:guid}/purchase")]
    public Task<PurchaseBoardCosmeticDto> PurchaseBoard(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopPurchaseRequest? request,
        CancellationToken ct) =>
        shop.PurchaseBoardAsync(current.UserId, id, request?.ExpectedCoinPrice,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), ct);

    // API: POST /api/v1/shop/heroes/{heroId:guid}/purchase.
    // Luồng: ShopController.PurchaseHero → ShopService.PurchaseHeroAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("heroes/{heroId:guid}/purchase")]
    // PurchaseHero: Đọc header Idempotency-Key và chuyển actor/hero sang ShopService.
    public async Task<ActionResult<PurchaseHeroDto>> PurchaseHero(Guid heroId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShopPurchaseRequest? request,
        CancellationToken ct) =>
        Ok(await shop.PurchaseHeroAsync(current.UserId, heroId, request?.ExpectedCoinPrice,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), ct));

    // Heroes: Danh sách hero đang bán trong cửa hàng.
    // API: GET /api/v1/shop/heroes.
    // Luồng: ShopController.Heroes → ShopCatalogService.ListAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("heroes")]
    public async Task<ActionResult<IReadOnlyList<HeroDto>>> Heroes(CancellationToken ct) =>
        Ok(await catalog.ListAsync(current.UserId, ct));

    // Owned: Hero người chơi đang sở hữu kèm nguồn nhận.
    // API: GET /api/v1/shop/owned.
    // Luồng: ShopController.Owned → ShopCatalogService.OwnedAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("owned")]
    public async Task<ActionResult<IReadOnlyList<AdminOwnedHeroDto>>> Owned(CancellationToken ct) =>
        Ok(await catalog.OwnedAsync(current.UserId, ct));

    // Purchases: Lịch sử mua hero của người chơi.
    // API: GET /api/v1/shop/purchases.
    // Luồng: ShopController.Purchases → ShopCatalogService.PurchasesAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("purchases")]
    public async Task<ActionResult<IReadOnlyList<AdminPurchaseDto>>> Purchases(CancellationToken ct) =>
        Ok(await catalog.PurchasesAsync(current.UserId, ct));
}
