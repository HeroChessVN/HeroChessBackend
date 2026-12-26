using HeroChess.Api.Auth;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>Đọc luật hiện hành/changelog và quản lý nháp phát hành có quyền ruleset.</summary>
[ApiController, Route("api/v1")]
public sealed class GameReleaseController(GameReleaseService service, ICurrentUser current) : ControllerBase
{
    [HttpGet("game-release"), AllowAnonymous]
    public Task<PublicGameReleaseDto?> Current(CancellationToken ct) => service.CurrentAsync(ct);

    [HttpGet("game-releases/changelog"), AllowAnonymous]
    public Task<IReadOnlyList<PublicGameReleaseDto>> Changelog(CancellationToken ct) => service.ChangelogAsync(ct);

    [HttpGet("admin/game-releases/parameter-limits"), Authorize(Policy = AccountPolicies.RulesetRead)]
    public GameplayParameterMetadataDto ParameterLimits() => GameplayParameterDefaults.Metadata();

    [HttpGet("admin/game-releases/parameter-policy"), Authorize(Policy = AccountPolicies.RulesetRead)]
    public Task<ParameterPolicyDto> Policy(CancellationToken ct) => service.PolicyAsync(ct);

    [HttpPut("admin/game-releases/parameter-policy"), Authorize(Policy = AccountPolicies.SuperAdmin)]
    public Task<ParameterPolicyDto> UpdatePolicy(UpdateParameterPolicyRequest input, CancellationToken ct) =>
        service.UpdatePolicyAsync(current.UserId, input, ct);

    [HttpGet("admin/game-releases"), Authorize(Policy = AccountPolicies.RulesetRead)]
    public Task<IReadOnlyList<AdminGameReleaseDto>> List(CancellationToken ct) => service.ListAsync(ct);

    [HttpGet("admin/game-releases/{id:guid}/balance"), Authorize(Policy = AccountPolicies.RulesetRead)]
    public Task<ReleaseBalance> Balance(Guid id, CancellationToken ct) => service.BalanceAsync(id, ct);

    [HttpPost("admin/game-releases/{id:guid}/import-catalog"), Authorize(Policy = AccountPolicies.WritePrefix + AdminPermissions.Ruleset)]
    public Task<AdminGameReleaseDto> ImportCatalog(Guid id, PublishGameReleaseRequest input, CancellationToken ct) =>
        service.ImportCatalogAsync(current.UserId, id, input.ExpectedRevision, ct);

    [HttpPost("admin/game-releases"), Authorize(Policy = AccountPolicies.WritePrefix + AdminPermissions.Ruleset)]
    public Task<AdminGameReleaseDto> Create(CreateGameReleaseRequest input, CancellationToken ct) => service.CreateAsync(current.UserId, input, ct);

    [HttpPut("admin/game-releases/{id:guid}"), Authorize(Policy = AccountPolicies.WritePrefix + AdminPermissions.Ruleset)]
    public Task<AdminGameReleaseDto> Update(Guid id, UpdateGameReleaseRequest input, CancellationToken ct) => service.UpdateAsync(current.UserId, id, input, ct);

    [HttpPut("admin/game-releases/{id:guid}/heroes/{heroId:guid}/sp"), Authorize(Policy = AccountPolicies.WritePrefix + AdminPermissions.Ruleset)]
    public Task<AdminGameReleaseDto> HeroSp(Guid id, Guid heroId, ReleaseHeroSpRequest input, CancellationToken ct) => service.HeroSpAsync(current.UserId, id, heroId, input, ct);

    [HttpPost("admin/game-releases/{id:guid}/publish"), Authorize(Policy = AccountPolicies.WritePrefix + AdminPermissions.Ruleset)]
    public Task<AdminGameReleaseDto> Publish(Guid id, PublishGameReleaseRequest input, CancellationToken ct) => service.PublishAsync(current.UserId, id, input, ct);
}
