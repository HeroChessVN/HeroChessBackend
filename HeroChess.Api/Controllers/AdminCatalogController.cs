// Vai trò file: HTTP cho quản trị nội dung (hero, phe, skill, bộ luật). Quyền kiểm tra server-side theo policy.
using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API đọc/sửa catalog Hero, phe và metadata/timer kỹ năng; service kiểm tra nội dung, revision và ghi audit theo thao
/// tác.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Admin)]
[Route("api/v1/admin")]
public sealed class AdminCatalogController(AdminCatalogService catalog, ICurrentUser current, IAuthorizationService authorization) : ControllerBase
{
    [HttpGet("hero-workshop"), Authorize(Policy = AccountPolicies.HeroRead)]
    public Task<object> Workshop(CancellationToken ct) => catalog.WorkshopAsync(ct);

    [HttpPost("characters"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public Task<Guid> CreateCharacter(CharacterEdit request, CancellationToken ct) =>
        catalog.SaveCharacterAsync(current.UserId, null, request, ct);

    [HttpPut("characters/{id:guid}"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public Task<Guid> EditCharacter(Guid id, CharacterEdit request, CancellationToken ct) =>
        catalog.SaveCharacterAsync(current.UserId, id, request, ct);

    [HttpDelete("characters/{id:guid}"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<IActionResult> DeleteCharacter(Guid id, [FromQuery] string reason, CancellationToken ct)
    {
        await catalog.RemoveContentAsync(current.UserId, id, false, reason, ct);
        return NoContent();
    }

    [HttpPost("hero-traits"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public Task<Guid> CreateTrait(TraitEdit request, CancellationToken ct) =>
        catalog.SaveTraitAsync(current.UserId, null, request, ct);

    [HttpPut("hero-traits/{id:guid}"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public Task<Guid> EditTrait(Guid id, TraitEdit request, CancellationToken ct) =>
        catalog.SaveTraitAsync(current.UserId, id, request, ct);

    [HttpDelete("hero-traits/{id:guid}"), Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<IActionResult> DeleteTrait(Guid id, [FromQuery] string reason, CancellationToken ct)
    {
        await catalog.RemoveContentAsync(current.UserId, id, true, reason, ct);
        return NoContent();
    }

    // HeroOptions: Trả nhân vật lịch sử, class và model hợp lệ để AdminWeb dựng form tạo/sửa Hero.
    // API: GET /api/v1/admin/hero-options.
    // Luồng: AdminCatalogController.HeroOptions → AdminCatalogService.HeroOptionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("hero-options")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<AdminHeroOptionsDto>> HeroOptions(CancellationToken ct = default) =>
        Ok(await catalog.HeroOptionsAsync(ct));

    // Heroes: Danh sách hero cho admin, gồm cả hero đang tắt.
    // API: GET /api/v1/admin/heroes.
    // Luồng: AdminCatalogController.Heroes → AdminCatalogService.ListHeroesAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("heroes")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<AdminHeroPageDto>> Heroes([FromQuery] string? query, [FromQuery] string? classCode,
        [FromQuery] string? factionCode, [FromQuery] bool? enabled, [FromQuery] bool? inShop,
        [FromQuery] string? cursor, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        Ok(await catalog.ListHeroesAsync(query, classCode, factionCode, enabled, inShop, cursor, limit, ct));

    // HeroDetail: Chi tiết Hero, số chủ sở hữu, doanh thu và lịch sử giá; các trường skin/team skill legacy để rỗng.
    // API: GET /api/v1/admin/heroes/{id:guid}.
    // Luồng: AdminCatalogController.HeroDetail → AdminCatalogService.HeroDetailAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("heroes/{id:guid}")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<AdminHeroDetailDto>> HeroDetail(Guid id, CancellationToken ct = default) =>
        Ok(await catalog.HeroDetailAsync(id, ct));

    // CreateHero: Tạo hero mới. Đặt giá hoặc mở bán cần quyền cửa hàng.
    // API: POST /api/v1/admin/heroes.
    // Luồng: AdminCatalogController.CreateHero → AdminCatalogService.CreateHeroAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("heroes")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminHeroDto>> CreateHero(AdminHeroUpsertRequest request, CancellationToken ct = default)
    {
        if ((request.CoinPrice is not null || request.IsInShop == true) &&
            !(await authorization.AuthorizeAsync(User, AccountPolicies.ShopWrite)).Succeeded)
            return Forbid();
        return Ok(await catalog.CreateHeroAsync(current.UserId, request, ct));
    }

    // UpdateHero: Sửa thông tin hero (đổi giá cần thêm quyền quản lý cửa hàng).
    // API: PATCH /api/v1/admin/heroes/{id:guid}.
    // Luồng: AdminCatalogController.UpdateHero → AdminCatalogService.UpdateHeroAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("heroes/{id:guid}")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminHeroDto>> UpdateHero(Guid id, AdminHeroUpdateRequest request, CancellationToken ct = default)
    {
        if ((request.CoinPrice is not null || request.IsInShop.HasValue) &&
            !(await authorization.AuthorizeAsync(User, AccountPolicies.ShopWrite)).Succeeded)
            return Forbid();
        return Ok(await catalog.UpdateHeroAsync(current.UserId, id, request, ct));
    }

    // SetHeroFaction: Gán phe cho hero; tối đa một phe mỗi hero.
    // API: PUT /api/v1/admin/heroes/{id:guid}/faction.
    // Luồng: AdminCatalogController.SetHeroFaction → AdminCatalogService.SetHeroFactionAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPut("heroes/{id:guid}/faction")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminHeroDto>> SetHeroFaction(Guid id, AdminHeroFactionRequest request, CancellationToken ct = default) =>
        Ok(await catalog.SetHeroFactionAsync(current.UserId, id, request, ct));

    // Skills: Danh sách command skill kèm trạng thái DRAFT/LIVE.
    // API: GET /api/v1/admin/skills.
    // Luồng: AdminCatalogController.Skills → AdminCatalogService.ListSkillsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("skills")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<IReadOnlyList<AdminSkillDto>>> Skills(CancellationToken ct = default) =>
        Ok(await catalog.ListSkillsAsync(ct));

    // UpdateSkill: Sửa thông tin, số lần dùng và cooldown của kỹ năng; timer chuyên biệt được quản lý ở API skill-timings.
    // API: PATCH /api/v1/admin/skills/{id:guid}.
    // Luồng: AdminCatalogController.UpdateSkill → AdminCatalogService.UpdateSkillAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("skills/{id:guid}")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminSkillDto>> UpdateSkill(Guid id, AdminSkillUpdateRequest request, CancellationToken ct = default) =>
        Ok(await catalog.UpdateSkillAsync(current.UserId, id, request, ct));

    // SkillTimings: Đọc cấu hình thời gian của kỹ năng Hero và kỹ năng đội để AdminWeb hiển thị màn hình cân bằng.
    // API: GET /api/v1/admin/skill-timings.
    // Luồng: AdminCatalogController.SkillTimings → AdminCatalogService.ListSkillTimingsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("skill-timings")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<IReadOnlyList<AdminSkillTimingDto>>> SkillTimings(CancellationToken ct = default) =>
        Ok(await catalog.ListSkillTimingsAsync(ct));

    // UpdateSkillTiming: Cập nhật timer kỹ năng kèm revision và lý do; thay đổi catalog không viết lại snapshot trận đã chốt.
    // API: PATCH /api/v1/admin/skill-timings/{kind}/{id:guid}.
    // Luồng: AdminCatalogController.UpdateSkillTiming → AdminCatalogService.UpdateSkillTimingAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("skill-timings/{kind}/{id:guid}")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminSkillTimingDto>> UpdateSkillTiming(string kind, Guid id,
        AdminSkillTimingUpdateRequest request, CancellationToken ct = default) =>
        Ok(await catalog.UpdateSkillTimingAsync(current.UserId, kind, id, request, ct));

    // ChessClasses: Trả danh mục loại quân để AdminWeb chọn class khi tạo Hero.
    // API: GET /api/v1/admin/chess-classes.
    // Luồng: AdminCatalogController.ChessClasses → AdminCatalogService.ListChessClassesAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("chess-classes")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<IReadOnlyList<ChessClassDto>>> ChessClasses(CancellationToken ct = default) =>
        Ok(await catalog.ListChessClassesAsync(ct));

    // Factions: Danh sách phe kèm số hero và số skill.
    // API: GET /api/v1/admin/factions.
    // Luồng: AdminCatalogController.Factions → AdminCatalogService.ListFactionsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("factions")]
    [Authorize(Policy = AccountPolicies.HeroRead)]
    public async Task<ActionResult<IReadOnlyList<AdminFactionDto>>> Factions(CancellationToken ct = default) =>
        Ok(await catalog.ListFactionsAsync(ct));

    // CreateFaction: Tạo phe mới.
    // API: POST /api/v1/admin/factions.
    // Luồng: AdminCatalogController.CreateFaction → AdminCatalogService.CreateFactionAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("factions")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminFactionDto>> CreateFaction(AdminFactionUpsertRequest request, CancellationToken ct = default) =>
        Ok(await catalog.CreateFactionAsync(current.UserId, request, ct));

    // UpdateFaction: Sửa phe.
    // API: PATCH /api/v1/admin/factions/{id:guid}.
    // Luồng: AdminCatalogController.UpdateFaction → AdminCatalogService.UpdateFactionAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPatch("factions/{id:guid}")]
    [Authorize(Policy = AccountPolicies.HeroWrite)]
    public async Task<ActionResult<AdminFactionDto>> UpdateFaction(Guid id, AdminFactionUpdateRequest request, CancellationToken ct = default) =>
        Ok(await catalog.UpdateFactionAsync(current.UserId, id, request, ct));

    // Rulesets: Bộ luật và số trận đã dùng; chỉ đọc.
    // API: GET /api/v1/admin/rulesets.
    // Luồng: AdminCatalogController.Rulesets → AdminCatalogService.ListRulesetsAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("rulesets")]
    [Authorize(Policy = AccountPolicies.RulesetRead)]
    public async Task<ActionResult<IReadOnlyList<AdminRulesetDto>>> Rulesets(CancellationToken ct = default) =>
        Ok(await catalog.ListRulesetsAsync(ct));
}
