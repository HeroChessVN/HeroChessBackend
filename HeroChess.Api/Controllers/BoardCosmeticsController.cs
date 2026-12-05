using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API danh mục và trang bị bàn cờ của player; lựa chọn lưu theo tài khoản, việc mua có phí thuộc
/// ShopController/ShopService.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1")]
public sealed class BoardCosmeticsController(BoardCosmeticService boards, ICurrentUser current) : ControllerBase
{
    // Catalog: Lấy các bàn cờ hiển thị, quyền sở hữu và lựa chọn đang dùng của player hiện tại.
    // API: GET /api/v1/board-cosmetics.
    // Luồng: BoardCosmeticsController.Catalog → BoardCosmeticService.CatalogAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("board-cosmetics")]
    public Task<BoardCosmeticCatalogDto> Catalog(CancellationToken ct) => boards.CatalogAsync(current.UserId, ct);

    // Equip: Trang bị bàn cờ theo code; service kiểm tra sở hữu và lưu loadout theo tài khoản.
    // API: PUT /api/v1/me/board-cosmetic.
    // Luồng: BoardCosmeticsController.Equip → BoardCosmeticService.EquipAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("me/board-cosmetic")]
    public Task<BoardCosmeticDto> Equip(EquipBoardCosmeticRequest request, CancellationToken ct) =>
        boards.EquipAsync(current.UserId, request, ct);
}
