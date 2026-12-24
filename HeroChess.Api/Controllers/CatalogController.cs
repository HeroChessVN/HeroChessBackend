// Vai trò file: Trả catalog nội dung hiện bật và ownership của actor; controller này đọc EF trực tiếp.
using HeroChess.Api.Auth;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Data;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API trả ruleset, loại quân, Hero, phe và kỹ năng hiện hành để client dựng thư viện và đội hình; đọc catalog qua
/// AppDbContext.
/// </summary>
[ApiController]
[Authorize(Policy = AccountPolicies.Account)]
[Route("api/v1")]
public sealed class CatalogController(AppDbContext db, ICurrentUser current, IOptions<MatchRuntimeOptions> runtime) : ControllerBase
{
    // API: GET /api/v1/catalog.
    // Luồng: CatalogController.Catalog → AppDbContext; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("catalog")]
    // Catalog: Gộp ruleset/class/slot/hero/faction/team skill thành DTO, gắn IsOwned theo player.
    public async Task<ActionResult<CatalogDto>> Catalog(CancellationToken cancellationToken, [FromQuery] Guid? matchId = null)
    {
        var ruleset = await db.Rulesets.AsNoTracking().SingleOrDefaultAsync(x => matchId == null ? x.IsActive :
            db.Matches.Any(m => m.Id == matchId && m.RulesetId == x.Id &&
                db.MatchParticipants.Any(p => p.MatchId == m.Id && p.PlayerId == current.UserId)), cancellationToken);
        if (ruleset is null) return NotFound(new ApiError("MATCH_NOT_FOUND", "The match was not found.", HttpContext.TraceIdentifier));
        var owned = await db.PlayerHeroes.AsNoTracking().Where(x => x.PlayerId == current.UserId && db.Players.Any(p => p.Id == current.UserId)).Select(x => x.HeroId).ToHashSetAsync(cancellationToken);
        var balance = await ReleaseBalance.ReadAsync(db, ruleset.Id, cancellationToken);
        var factionLinks = balance.Factions;
        var factions = balance.FactionDefinitions ?? await db.Factions.AsNoTracking().ToArrayAsync(cancellationToken);
        var heroes = balance.Heroes.Where(x => x.IsEnabled).OrderBy(x => x.ClassCode).ThenBy(x => x.Code).ToList();
        var prices = await db.Heroes.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.CoinPrice, cancellationToken);
        var biographies = await db.HistoricalCharacters.AsNoTracking().Where(x => x.Description != null)
            .ToDictionaryAsync(x => x.Id, x => x.Description, cancellationToken);

        var config = matchId == null ? LineupValidator.CurrentConfig(ruleset.Config.RootElement)
            : GameJson.Read<RulesetSnapshot>(await db.Matches.Where(m => m.Id == matchId)
                .Select(m => m.RulesetSnapshot).SingleAsync(cancellationToken)).Config;
        var armyVersion = await db.GameReleases.AsNoTracking()
            .Where(r => r.RulesetId == ruleset.Id && r.Status == "published")
            .Select(r => (int?)r.SchemaVersion).SingleOrDefaultAsync(cancellationToken) ?? 1;
        var classLimits = LineupValidator.ClassLimits(config);
        var classes = await db.ChessClasses.AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
        return Ok(new CatalogDto(
            new(ruleset.Id, ruleset.Code, ruleset.Name, ruleset.SetupBudget, ruleset.TurnSeconds, ruleset.ActionLimit, config),
            classes.Select(x =>
            {
                var item = new ChessClassDto(x.Code, x.NameVi, x.BaseSp, x.RequiredCount, x.BaseMovementCode);
                if (armyVersion == 1) return item;
                var limits = ArmyDeployment.ClassLimits(Enum.Parse<PieceClass>(x.Code, true), classLimits);
                return item with { RequiredCount = null, MinCount = limits.Min, MaxCount = limits.Max };
            }).ToArray(),
            armyVersion == 1 ? await db.LineupSlots.AsNoTracking().OrderBy(x => x.SlotNo).Select(x => new LineupSlotDto(x.SlotNo, x.ClassCode, x.StartX, x.StartY)).ToListAsync(cancellationToken) : [],
            heroes.Select(x => new HeroDto(x.Id, x.Code, x.Name, x.CharacterId, x.ClassCode, x.SetupPoints,
                x.Trait is null ? null : Trait(x.Trait), factionLinks.Where(f => f.HeroId == x.Id).Select(f => f.FactionId).ToArray(),
                x.AssetKey, owned.Contains(x.Id), prices.GetValueOrDefault(x.Id).ToString())
            {
                Biography = x.CharacterId is Guid characterId ? biographies.GetValueOrDefault(characterId) : x.Description
            }).ToArray(),
            heroes.Select(x => x.Trait).OfType<HeroTrait>().DistinctBy(x => x.Id).OrderBy(x => x.Code).Select(Trait).ToArray(),
            factions.OrderBy(x => x.Code).Select(x => new FactionDto(x.Id, x.Code, x.Name, x.Description)).ToArray(),
            balance.Skills.Where(x => x.IsEnabled).OrderBy(x => x.Code)
                .Where(x => runtime.Value.NewFactionSkillsEnabled || !FactionSkillHandler.IsNewFactionSkill(x.ImplementationKey))
                .Select(x => new TeamSkillDto(x.Id, x.Code, x.Name, x.FactionId, x.ImplementationKey,
                    x.Parameters.RootElement.Clone(), x.Eligibility.RootElement.Clone(), x.MaxUses, x.CooldownTurns, x.AssetKey, x.Description)).ToArray(), armyVersion));
    }

    // API: GET /api/v1/me/heroes.
    // Luồng: CatalogController.OwnedHeroes → AppDbContext; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("me/heroes"), Authorize(Policy = AccountPolicies.Player)]
    // OwnedHeroes: Trả danh sách hero ID player đang sở hữu.
    public async Task<ActionResult<IReadOnlyList<Guid>>> OwnedHeroes(CancellationToken cancellationToken) =>
        Ok(await db.PlayerHeroes.AsNoTracking().Where(x => x.PlayerId == current.UserId).OrderBy(x => x.HeroId).Select(x => x.HeroId).ToListAsync(cancellationToken));

    // Trait: Chuyển metadata năng lực Hero thành DTO catalog; client dùng tên, mô tả và tham số để trình bày thẻ kỹ năng.
    private static TraitDto Trait(HeroTrait trait) => new(trait.Id, trait.Code, trait.Name, trait.Kind,
        trait.ImplementationKey, trait.Parameters.RootElement.Clone(),
        trait.ImplementationKey == SkillKeys.ThDTuongCoc ? BachDangGiang.PublicDescription : trait.Description);
}
