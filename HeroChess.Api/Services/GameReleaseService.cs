using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using HeroChess.Rules;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

/// <summary>Quản lý nháp, xác thực và phát hành luật trong transaction; không viết lại snapshot trận.</summary>
public sealed class GameReleaseService(AppDbContext db, AdminAuditWriter audit, TimeProvider clock,
    MatchConnectionHub hub, CommandSkillRegistry skillRegistry)
{
    public async Task<IReadOnlyList<AdminGameReleaseDto>> ListAsync(CancellationToken ct) =>
        (await db.GameReleases.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToArrayAsync(ct)).Select(AdminDto).ToArray();

    public async Task<PublicGameReleaseDto?> CurrentAsync(CancellationToken ct)
    {
        var row = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.Status == "published" &&
            db.Rulesets.Any(r => r.Id == x.RulesetId && r.IsActive), ct);
        return row is null ? null : PublicDto(row);
    }

    public async Task<IReadOnlyList<PublicGameReleaseDto>> ChangelogAsync(CancellationToken ct) =>
        (await db.GameReleases.AsNoTracking().Where(x => x.Status == "published")
            .OrderByDescending(x => x.PublishedAt).Take(100).ToArrayAsync(ct)).Select(PublicDto).ToArray();

    /// <summary>Xem đầy đủ catalog đóng băng để so sánh nháp với bản đã phát hành.</summary>
    public async Task<ReleaseBalance> BalanceAsync(Guid id, CancellationToken ct)
    {
        var value = await db.GameReleases.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.BalanceSnapshot).SingleOrDefaultAsync(ct)
            ?? throw new ApiException(404, "RELEASE_NOT_FOUND", "Release was not found.");
        return GameJson.Read<ReleaseBalance>(value);
    }

    /// <summary>Nhập catalog đang soạn vào nháp, có revision và audit; không thay luật đã phát hành.</summary>
    public async Task<AdminGameReleaseDto> ImportCatalogAsync(Guid actor, Guid id, int revision, CancellationToken ct)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var row = await LockedDraftAsync(id, revision, ct);
            var before = row.BalanceSnapshot.RootElement.Clone();
            row.BalanceSnapshot = GameJson.Document(await ReleaseBalance.CaptureAsync(db, ct));
            row.Revision++;
            audit.Write(actor, "release.import_catalog", "game_release", id.ToString(), before, row.BalanceSnapshot.RootElement);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return AdminDto(row);
        }
        catch (Npgsql.PostgresException error) when (error.SqlState == Npgsql.PostgresErrorCodes.SerializationFailure)
        {
            throw new ApiException(409, "STALE_REVISION", "The catalog or draft changed during import. Reload and try again.");
        }
    }

    /// <summary>Tạo ruleset mới không active, sao chép balance; các bản cũ không bị đổi.</summary>
    public async Task<AdminGameReleaseDto> CreateAsync(Guid actor, CreateGameReleaseRequest input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Version) || input.Version.Length > 52 ||
            input.Version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            throw new ApiException(422, "INVALID_RELEASE_VERSION", "Version must contain 1–52 letters, digits, dots, underscores or hyphens.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPublicationAsync(ct);
        if (await db.GameReleases.AnyAsync(x => x.Version == input.Version, ct))
            throw new ApiException(409, "RELEASE_VERSION_EXISTS", "This version already exists.");
        var current = await db.Rulesets.AsNoTracking().SingleAsync(x => x.IsActive, ct);
        var prior = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == current.Id, ct);
        var configuration = prior is null ? new GameplayConfiguration() : GameJson.Read<GameplayConfiguration>(prior.RuntimeConfig);
        var ruleset = new Ruleset { Id = Guid.NewGuid(), Code = "release-" + input.Version, Name = input.Version,
            SetupBudget = (short)configuration.SetupBudget, TurnSeconds = (short)configuration.TurnSeconds,
            ActionLimit = configuration.ActionLimit, Config = GameJson.Document(current.Config.RootElement) };
        var row = new GameRelease { Id = Guid.NewGuid(), Version = input.Version, RulesetId = ruleset.Id,
            RuntimeConfig = GameJson.Document(configuration),
            ParameterPolicy = prior is null ? GameJson.Document(GameplayParameterDefaults.Create()) : GameJson.Document(prior.ParameterPolicy.RootElement),
            BalanceSnapshot = GameJson.Document(await ReleaseBalance.ReadAsync(db, current.Id, ct)),
            CreatedBy = actor, CreatedAt = clock.GetUtcNow() };
        db.Rulesets.Add(ruleset); db.GameReleases.Add(row);
        audit.Write(actor, "release.create", "game_release", row.Id.ToString(), after: AdminDto(row));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return AdminDto(row);
    }

    public async Task<AdminGameReleaseDto> UpdateAsync(Guid actor, Guid id, UpdateGameReleaseRequest input, CancellationToken ct)
    {
        var errors = GameplayConfigurationValidation.Validate(input.Configuration, input.ParameterPolicy);
        if (errors.Count != 0) throw new ApiException(422, "INVALID_GAMEPLAY_CONFIGURATION", "Correct the configuration fields.", errors);
        if (string.IsNullOrWhiteSpace(input.ChangelogTitle) || input.ChangelogTitle.Length > 160 ||
            string.IsNullOrWhiteSpace(input.ChangelogBody) || input.ChangelogBody.Length > 10000 ||
            !Version.TryParse(input.MinClientVersion, out _) || input.MinClientVersion.Length > 80)
            throw new ApiException(422, "INVALID_RELEASE_METADATA", "Provide a title, changelog and numeric client version.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await LockedDraftAsync(id, input.ExpectedRevision, ct);
        var before = AdminDto(row);
        row.RuntimeConfig = GameJson.Document(input.Configuration); row.ParameterPolicy = GameJson.Document(input.ParameterPolicy);
        row.ChangelogTitle = input.ChangelogTitle.Trim(); row.ChangelogBody = input.ChangelogBody.Trim();
        row.MinClientVersion = input.MinClientVersion; row.Revision++;
        audit.Write(actor, "release.update", "game_release", id.ToString(), before, AdminDto(row));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return AdminDto(row);
    }

    /// <summary>Sửa SP của Hero trong nháp; catalog cửa hàng và bản published giữ nguyên.</summary>
    public async Task<AdminGameReleaseDto> HeroSpAsync(Guid actor, Guid id, Guid heroId, ReleaseHeroSpRequest input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await LockedDraftAsync(id, input.ExpectedRevision, ct);
        var balance = GameJson.Read<ReleaseBalance>(row.BalanceSnapshot);
        var hero = balance.Heroes.SingleOrDefault(x => x.Id == heroId) ?? throw new ApiException(404, "HERO_NOT_FOUND", "Hero is not part of this release.");
        var max = GameJson.Read<GameplayConfiguration>(row.RuntimeConfig).HeroSpMaximum;
        if (input.SetupPoints < (hero.ClassCode == "GENERAL" ? 0 : 1) || input.SetupPoints > max)
            throw new ApiException(422, "HERO_SP_OUT_OF_RANGE", $"SP must be an integer from {(hero.ClassCode == "GENERAL" ? 0 : 1)} to {max}.");
        var before = AdminDto(row); hero.SetupPoints = (short)input.SetupPoints;
        row.BalanceSnapshot = GameJson.Document(balance); row.Revision++;
        audit.Write(actor, "release.hero_sp", "game_release", id.ToString(), before, AdminDto(row));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return AdminDto(row);
    }

    /// <summary>Khóa phát hành toàn cục trong DB, kiểm lại nháp, đổi active nguyên tử và thông báo tải lại.</summary>
    public async Task<AdminGameReleaseDto> PublishAsync(Guid actor, Guid id, PublishGameReleaseRequest input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPublicationAsync(ct);
        var row = await LockedDraftAsync(id, input.ExpectedRevision, ct);
        var config = GameJson.Read<GameplayConfiguration>(row.RuntimeConfig);
        var policy = GameJson.Read<Dictionary<string, IntegerParameterPolicy>>(row.ParameterPolicy);
        var errors = GameplayConfigurationValidation.Validate(config, policy);
        var balance = GameJson.Read<ReleaseBalance>(row.BalanceSnapshot);
        var invalidHeroes = balance.Heroes.Where(x => x.IsEnabled && (x.SetupPoints < (x.ClassCode == "GENERAL" ? 0 : 1) || x.SetupPoints > config.HeroSpMaximum)).Select(x => x.Id).ToArray();
        var ruleset = await db.Rulesets.SingleAsync(x => x.Id == row.RulesetId, ct);
        var balanceErrors = ValidateBalance(balance, SkillTiming.Version(ruleset.Config.RootElement)).ToList();
        balanceErrors.AddRange(balance.Skills.Where(x => x.IsEnabled && !skillRegistry.IsRegistered(x.ImplementationKey))
            .Select(x => $"UNSUPPORTED_COMMAND:{x.Id}"));
        if (errors.Count > 0 || invalidHeroes.Length > 0 || balanceErrors.Count > 0 || string.IsNullOrWhiteSpace(row.ChangelogTitle) || string.IsNullOrWhiteSpace(row.ChangelogBody))
            throw new ApiException(422, "RELEASE_NOT_READY", "Correct configuration, balance and changelog before publishing.", new { errors, invalidHeroes, balanceErrors });
        // Lần chuyển lớn phải đợi trận cũ kết thúc; các lần publish sau giữ selecting/active của release cũ.
        if (!await db.GameReleases.AnyAsync(x => x.Status == "published", ct) &&
            await db.Matches.AnyAsync(x => x.Status == "selecting" || x.Status == "active", ct))
            throw new ApiException(409, "CUTOVER_MATCHES_REMAIN", "Finish or cancel legacy matches before the first asymmetric release.");
        ruleset.SetupBudget = (short)config.SetupBudget; ruleset.TurnSeconds = (short)config.TurnSeconds; ruleset.ActionLimit = config.ActionLimit;
        var settings = System.Text.Json.Nodes.JsonNode.Parse(ruleset.Config.RootElement.GetRawText())!.AsObject();
        settings["armyDeploymentVersion"] = 2;
        ruleset.Config = System.Text.Json.JsonDocument.Parse(settings.ToJsonString());
        await db.Rulesets.Where(x => x.IsActive).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
        ruleset.IsActive = true;
        // Ghi ruleset khi release còn nháp; trigger khóa nội dung ngay khi release chuyển published.
        await db.SaveChangesAsync(ct);
        row.Status = "published"; row.PublishedAt = clock.GetUtcNow(); row.PublishedBy = actor; row.Revision++;
        audit.Write(actor, "release.publish", "game_release", id.ToString(), after: AdminDto(row));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        await hub.BroadcastAllAsync(new { type = "game.release_changed", payload = PublicDto(row) }, CancellationToken.None);
        return AdminDto(row);
    }

    /// <summary>Kiểm cấu hình có thể thi hành trước publish; lỗi nháp không được đẩy sang người chơi.</summary>
    public static IReadOnlyList<string> ValidateBalance(ReleaseBalance balance, int timingVersion)
    {
        var errors = new List<string>();
        if (timingVersion == 0) errors.Add("UNSUPPORTED_SKILL_TIMING");
        var movement = new MovementHandlerRegistry();
        foreach (var hero in balance.Heroes.Where(x => x.IsEnabled))
        {
            if (!Enum.TryParse<PieceClass>(hero.ClassCode, true, out var pieceClass) || !Enum.IsDefined(pieceClass))
                errors.Add($"HERO_CLASS:{hero.Id}");
            if (hero.Trait is { } special && (special.Kind is not ("active" or "special_move") || special.Kind == "special_move" && !movement.TryGet(special.ImplementationKey, out _) ||
                special.Kind == "active" && special.ImplementationKey is not (SkillKeys.QuangTrungSpecialMove or SkillKeys.ThDTuongCoc) && !AdvisorHeroSkills.IsActive(special.ImplementationKey)))
                errors.Add($"UNSUPPORTED_HERO_TRAIT:{hero.Id}");
            if (hero.Trait is { } bound)
            {
                var expected = bound.ImplementationKey switch
                {
                    SkillKeys.QuangTrungSpecialMove => "GENERAL", SkillKeys.ThDTuongCoc => "ELEPHANT",
                    SkillKeys.LeLaiSwapGeneral or SkillKeys.TranThuDoGeneralShield => "ADVISOR",
                    _ => bound.ImplementationKey.Split('.')[0].ToUpperInvariant()
                };
                if (Enum.TryParse<PieceClass>(expected, true, out _) && hero.ClassCode != expected)
                    errors.Add($"HERO_TRAIT_CLASS:{hero.Id}");
            }
            if (hero.Trait is { } advisor && (AdvisorHeroSkills.IsActive(advisor.ImplementationKey) || advisor.ImplementationKey == SkillKeys.AdvisorPalaceStep) &&
                advisor.Kind != (advisor.ImplementationKey == SkillKeys.AdvisorPalaceStep ? "special_move" : "active"))
                errors.Add($"HERO_TRAIT_CLASS:{hero.Id}");
            if (hero.Trait is { ImplementationKey: SkillKeys.ThDTuongCoc } stake && !BachDangGiang.TryReadParameters(stake.Parameters.RootElement, out _, out _))
                errors.Add($"HERO_PARAMETERS:{hero.Id}");
            if (timingVersion >= 2 && hero.Trait is { } trait && !SkillTiming.ValidHero(trait.ImplementationKey, trait.Parameters.RootElement))
                errors.Add($"HERO_TIMING:{hero.Id}");
        }
        foreach (var skill in balance.Skills.Where(x => x.IsEnabled))
        {
            if (skill.MaxUses < 0 || skill.CooldownTurns < 0 || timingVersion >= 2 &&
                !SkillTiming.ValidCommand(skill.ImplementationKey, skill.CooldownTurns ?? 0, skill.Parameters.RootElement))
                errors.Add($"SKILL_TIMING:{skill.Id}");
        }
        foreach (var group in balance.Factions.GroupBy(x => x.HeroId))
            if (group.Count() > 1 || !balance.Heroes.Any(x => x.Id == group.Key)) errors.Add($"HERO_FACTION:{group.Key}");
        if (!balance.Heroes.Any(x => x.IsEnabled && x.ClassCode == "GENERAL") ||
            balance.Heroes.Where(x => x.IsEnabled && x.ClassCode == "ADVISOR").Select(x => x.CharacterId?.ToString() ?? x.Id.ToString()).Distinct().Count() < 2 ||
            !balance.Heroes.Any(x => x.IsEnabled && x.ClassCode == "SOLDIER")) errors.Add("MISSING_REQUIRED_HERO_CLASSES");
        if (balance.Skills.Count(x => x.IsEnabled && x.FactionId == null) < 3) errors.Add("MISSING_COMMON_COMMANDS");
        return errors;
    }

    private Task<int> LockPublicationAsync(CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('hero_chess_release_publish'))", ct);

    private async Task<GameRelease> LockedDraftAsync(Guid id, int revision, CancellationToken ct)
    {
        var row = await db.GameReleases.FromSqlInterpolated($"SELECT * FROM hero_chess.game_release WHERE id={id} FOR UPDATE").SingleOrDefaultAsync(ct)
            ?? throw new ApiException(404, "RELEASE_NOT_FOUND", "Release was not found.");
        if (row.Status != "draft") throw new ApiException(409, "RELEASE_IMMUTABLE", "Create a new draft to change a published release.");
        if (row.Revision != revision) throw new ApiException(409, "STALE_REVISION", "Reload the draft before editing.");
        return row;
    }

    private static PublicGameReleaseDto PublicDto(GameRelease x) => new(x.Id, x.RulesetId, x.Version, x.SchemaVersion,
        x.MinClientVersion, GameJson.Read<GameplayConfiguration>(x.RuntimeConfig), x.ChangelogTitle, x.ChangelogBody, x.PublishedAt);
    private static AdminGameReleaseDto AdminDto(GameRelease x) => new(PublicDto(x), x.Status, x.Revision,
        GameJson.Read<Dictionary<string, IntegerParameterPolicy>>(x.ParameterPolicy),
        GameJson.Read<ReleaseBalance>(x.BalanceSnapshot).Heroes.Select(h => new ReleaseHeroSpDto(h.Id, h.Name, h.ClassCode, h.SetupPoints, h.IsEnabled)).ToArray());
}
