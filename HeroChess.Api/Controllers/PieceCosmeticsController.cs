using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API danh mục và trang bị bộ quân theo tài khoản; không thay Hero, SP hoặc luật di chuyển trong trận.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1")]
public sealed class PieceCosmeticsController(PieceCosmeticService pieces, ICurrentUser current) : ControllerBase
{
    // Catalog: Lấy danh mục bộ quân cùng sở hữu và bộ đang trang bị của player hiện tại.
    // API: GET /api/v1/piece-cosmetics.
    // Luồng: PieceCosmeticsController.Catalog → PieceCosmeticService.CatalogAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("piece-cosmetics")]
    public Task<PieceCosmeticCatalogDto> Catalog(CancellationToken ct) => pieces.CatalogAsync(current.UserId, ct);

    // Equip: Trang bị bộ quân đã sở hữu hoặc mẫu mặc định; chỉ thay hình thức hiển thị, không sửa quân trận.
    // API: PUT /api/v1/me/piece-cosmetic.
    // Luồng: PieceCosmeticsController.Equip → PieceCosmeticService.EquipAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("me/piece-cosmetic")]
    public Task<PieceCosmeticDto> Equip(EquipPieceCosmeticRequest request, CancellationToken ct) =>
        pieces.EquipAsync(current.UserId, request, ct);
}
