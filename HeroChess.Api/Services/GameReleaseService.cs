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
    public async Task<IReadOnlyList<AdminGameReleaseDto>> ListAsync(CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        var rows = await db.GameReleases.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToArrayAsync(ct);
        return rows.Select(x => x.Status == "draft" ? AdminDto(x) with { ParameterPolicy = policy.Policy } : AdminDto(x)).ToArray();
    }

    private sealed record PolicyRow(int Revision, System.Text.Json.JsonDocument Policy);

    public async Task<ParameterPolicyDto> PolicyAsync(CancellationToken ct)
    {
        var row = await db.Database.SqlQueryRaw<PolicyRow>(
            """SELECT revision AS "Revision", policy AS "Policy" FROM hero_chess.gameplay_parameter_policy WHERE id=1""")
            .SingleOrDefaultAsync(ct);
        // Trước lần phát hành đầu tiên, bản mặc định có revision 1.
        if (row == null) return new(1, GameplayParameterDefaults.Create());
        var policy = Policies(row.Policy);
        var errors = GameplayConfigurationValidation.ValidatePolicy(policy);
        if (errors.Count > 0)
            throw new ApiException(409, "INVALID_POLICY", "Giới hạn đã lưu không hợp lệ.", errors);
        return new(row.Revision, policy);
    }

    private async Task<ParameterPolicyDto> LockedPolicyAsync(int? expected, CancellationToken ct)
    {
        await LockPublicationAsync(ct);
        var current = await PolicyAsync(ct);
        // Client cũ chỉ dùng được khi chính sách chưa từng thay đổi.
        if ((expected ?? 1) != current.Revision)
            throw new ApiException(409, "POLICY_CHANGED", "Giới hạn đã thay đổi. Tải lại và kiểm tra trước khi lưu.");
        return current;
    }

    public async Task<ParameterPolicyDto> UpdatePolicyAsync(Guid actor, UpdateParameterPolicyRequest input, CancellationToken ct)
    {
        var reason = AdminValidation.RequireReason(input.Reason);
        var errors = GameplayConfigurationValidation.ValidatePolicy(input.Policy);
        if (errors.Count > 0) throw new ApiException(422, "INVALID_POLICY", "Kiểm tra lại giới hạn.", errors);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var before = await LockedPolicyAsync(input.ExpectedRevision, ct);
        var after = new ParameterPolicyDto(before.Revision + 1, input.Policy);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hero_chess.gameplay_parameter_policy(id, policy, revision, updated_by)
            VALUES (1, {GameJson.Document(input.Policy)}, {after.Revision}, {actor})
            ON CONFLICT (id) DO UPDATE SET policy=excluded.policy, revision=excluded.revision,
                updated_at=now(), updated_by=excluded.updated_by
            """, ct);
        audit.Write(actor, "release.policy.update", "gameplay_parameter_policy", "1", before, after, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return after;
    }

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
            var active = await ReleaseBalance.PublishedAsync(db, ct);
            var config = GameJson.Read<GameplayConfiguration>(row.RuntimeConfig);
            row.BalanceSnapshot = GameJson.Document(await PrepareDraftAsync(active, true, config.HeroSpMaximum, ct));
            row.Revision++;
            audit.Write(actor, "release.import_catalog", "game_release", id.ToString(), before, row.BalanceSnapshot.RootElement);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return AdminDto(row);
        }
        // EF can wrap PostgreSQL 40001 while the second import waits for FOR UPDATE.
        catch (Exception error) when (error.GetBaseException() is Npgsql.PostgresException
            { SqlState: Npgsql.PostgresErrorCodes.SerializationFailure })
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
        var active = prior == null ? null : GameJson.Read<ReleaseBalance>(prior.BalanceSnapshot);
        var row = new GameRelease { Id = Guid.NewGuid(), Version = input.Version, RulesetId = ruleset.Id, MinClientVersion = prior?.MinClientVersion ?? "2.0.0",
            RuntimeConfig = GameJson.Document(configuration),
            ParameterPolicy = GameJson.Document((await PolicyAsync(ct)).Policy),
            BalanceSnapshot = GameJson.Document(await PrepareDraftAsync(active, false, configuration.HeroSpMaximum, ct)),
            CreatedBy = actor, CreatedAt = clock.GetUtcNow() };
        db.Rulesets.Add(ruleset); db.GameReleases.Add(row);
        audit.Write(actor, "release.create", "game_release", row.Id.ToString(), after: AdminDto(row));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return AdminDto(row);
    }

    public async Task<AdminGameReleaseDto> UpdateAsync(Guid actor, Guid id, UpdateGameReleaseRequest input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var policy = (await LockedPolicyAsync(input.ExpectedPolicyRevision, ct)).Policy;
        if (input.ParameterPolicy is { } supplied && (supplied.Count != policy.Count ||
            policy.Any(p => !supplied.TryGetValue(p.Key, out var entry) || entry != p.Value)))
            throw new ApiException(403, "POLICY_READ_ONLY", "Không được sửa giới hạn trong bản nháp.");
        var errors = GameplayConfigurationValidation.Validate(input.Configuration, policy);
        if (errors.Count != 0) throw new ApiException(422, "INVALID_GAMEPLAY_CONFIGURATION", "Correct the configuration fields.", errors);
        if (string.IsNullOrWhiteSpace(input.ChangelogTitle) || input.ChangelogTitle.Length > 160 ||
            string.IsNullOrWhiteSpace(input.ChangelogBody) || input.ChangelogBody.Length > 10000 ||
            !Version.TryParse(input.MinClientVersion, out _) || input.MinClientVersion.Length > 80)
            throw new ApiException(422, "INVALID_RELEASE_METADATA", "Provide a title, changelog and numeric client version.");
        var row = await LockedDraftAsync(id, input.ExpectedRevision, ct);
        var before = AdminDto(row);
        var balance = GameJson.Read<ReleaseBalance>(row.BalanceSnapshot);
        if (input.UpgradeLamSon)
        {
            foreach (var skill in balance.Skills) ReleaseBalance.PrepareLamSon(skill);
            row.BalanceSnapshot = GameJson.Document(balance);
        }
        foreach (var skill in balance.Skills.Where(s => s.IsEnabled && s.ImplementationKey == FactionSkillHandler.Forecast))
            if (ReleaseBalance.LamSonError(skill) is { } field)
                throw new ApiException(422, "INVALID_LAM_SON", $"Lam Sơn cần sửa {field} trước khi lưu.");
        row.RuntimeConfig = GameJson.Document(input.Configuration); row.ParameterPolicy = GameJson.Document(policy);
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
        var reason = AdminValidation.RequireReason(input.Reason);
        var before = new { hero.Id, hero.SetupPoints, row.Revision };
        hero.SetupPoints = (short)input.SetupPoints;
        row.BalanceSnapshot = GameJson.Document(balance); row.Revision++;
        audit.Write(actor, "release.hero_sp", "game_release", id.ToString(), before,
            new { hero.Id, hero.SetupPoints, row.Revision, Estimate = HeroBalance.Estimate(hero.ClassCode,
                hero.Trait?.ImplementationKey, hero.Trait?.Parameters.RootElement, max) }, reason);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return AdminDto(row);
    }

    /// <summary>Khóa phát hành toàn cục trong DB, kiểm lại nháp, đổi active nguyên tử và thông báo tải lại.</summary>
    public async Task<AdminGameReleaseDto> PublishAsync(Guid actor, Guid id, PublishGameReleaseRequest input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var policy = (await LockedPolicyAsync(input.ExpectedPolicyRevision, ct)).Policy;
        var row = await LockedDraftAsync(id, input.ExpectedRevision, ct);
        var config = GameJson.Read<GameplayConfiguration>(row.RuntimeConfig);
        var errors = GameplayConfigurationValidation.Validate(config, policy);
        var balance = GameJson.Read<ReleaseBalance>(row.BalanceSnapshot).ForPublication();
        var invalidHeroes = balance.Heroes.Where(x => x.IsEnabled && (x.SetupPoints < (x.ClassCode == "GENERAL" ? 0 : 1) || x.SetupPoints > config.HeroSpMaximum)).Select(x => x.Id).ToArray();
        var ruleset = await db.Rulesets.SingleAsync(x => x.Id == row.RulesetId, ct);
        var balanceErrors = ValidateBalance(balance, SkillTiming.Version(ruleset.Config.RootElement)).ToList();
        if (errors.Count == 0 && invalidHeroes.Length == 0 && !CanBuildArmy(balance, config))
            balanceErrors.Add("MISSING_SUPPORT_HEROES");
        balanceErrors.AddRange(balance.Skills.Where(x => x.IsEnabled && !skillRegistry.IsRegistered(x.ImplementationKey))
            .Select(x => $"UNSUPPORTED_COMMAND:{x.Id}"));
        if (errors.Count > 0 || invalidHeroes.Length > 0 || balanceErrors.Count > 0 || string.IsNullOrWhiteSpace(row.ChangelogTitle) || string.IsNullOrWhiteSpace(row.ChangelogBody))
            throw new ApiException(422, "RELEASE_NOT_READY", "Correct configuration, balance and changelog before publishing.", new { errors, invalidHeroes, balanceErrors });
        // Lần chuyển lớn phải đợi trận cũ kết thúc; các lần publish sau giữ selecting/active của release cũ.
        if (!await db.GameReleases.AnyAsync(x => x.Status == "published", ct) &&
            await db.Matches.AnyAsync(x => x.Status == "selecting" || x.Status == "active", ct))
            throw new ApiException(409, "CUTOVER_MATCHES_REMAIN", "Finish or cancel legacy matches before the first asymmetric release.");
        var current = await db.Rulesets.AsNoTracking().SingleAsync(x => x.IsActive, ct);
        if (!StarterArmy.Enabled(current))
            await db.Heroes.Where(h => StarterArmy.Additions.Contains(h.Code) && !h.IsTestFixture)
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.IsStarter, true), ct);
        await StarterArmy.CheckAndGrantAsync(db, balance, config, ruleset.Id, ct);
        await SyncCatalogSpAsync(actor, id, balance, ct);
        row.ParameterPolicy = GameJson.Document(policy);
        row.BalanceSnapshot = GameJson.Document(balance with { CatalogSpAtDraft = null });
        ruleset.SetupBudget = (short)config.SetupBudget; ruleset.TurnSeconds = (short)config.TurnSeconds; ruleset.ActionLimit = config.ActionLimit;
        var settings = System.Text.Json.Nodes.JsonNode.Parse(ruleset.Config.RootElement.GetRawText())!.AsObject();
        settings["armyDeploymentVersion"] = 3;
        settings["armyRulesVersion"] = 2;
        settings["maxRooks"] = config.MaxRooks;
        settings["maxCannons"] = config.MaxCannons;
        settings["maxHorses"] = config.MaxHorses;
        settings["maxElephants"] = config.MaxElephants;
        settings["minSoldiers"] = config.MinSoldiers;
        settings["maxSoldiers"] = config.MaxSoldiers;
        row.RuntimeConfig = GameJson.Document(config);
        settings["minArmyPieces"] = config.MinArmyPieces;
        settings["maxArmyPieces"] = config.MaxArmyPieces;
        settings["minMajorAndSupportPieces"] = config.MinMajorAndSupportPieces;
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

    // Thử từng loại Tốt. Mỗi nhân vật khác chỉ đóng góp một biến thể.
    // Với cùng số quân từng hệ, chỉ cần giữ phương án ít SP nhất.
    internal static bool CanBuildArmy(ReleaseBalance balance, GameplayConfiguration config) =>
        FindArmy(balance, config) != null;

    internal static Hero[]? FindArmy(ReleaseBalance balance, GameplayConfiguration config)
    {
        var heroes = balance.Heroes.Where(h => h.IsEnabled).ToArray();
        foreach (var soldier in heroes.Where(h => h.ClassCode == "SOLDIER"))
        {
            var costs = new Dictionary<(int G, int A, int R, int C, int H, int E), (int Cost, Hero[] Pieces)> { [default] = (0, []) };
            foreach (var character in heroes.Where(h => h.ClassCode != "SOLDIER" &&
                         (soldier.CharacterId == null || h.CharacterId != soldier.CharacterId)).GroupBy(h => h.CharacterId ?? h.Id))
            {
                var previous = costs.ToArray();
                foreach (var hero in character)
                foreach (var (counts, spent) in previous)
                {
                    var (g, a, r, c, h, e) = counts;
                    switch (hero.ClassCode)
                    {
                        case "GENERAL" when g < 1: g++; break;
                        case "ADVISOR" when a < 2: a++; break;
                        case "ROOK" when r < config.MaxRooks: r++; break;
                        case "CANNON" when c < config.MaxCannons: c++; break;
                        case "HORSE" when h < config.MaxHorses: h++; break;
                        case "ELEPHANT" when e < config.MaxElephants: e++; break;
                        default: continue;
                    }
                    var support = r + c + h + e;
                    var soldiers = Math.Max(config.MinSoldiers, config.MinArmyPieces - 3 - support);
                    var cost = spent.Cost + hero.SetupPoints;
                    if (3 + support + soldiers > config.MaxArmyPieces || cost + config.MinSoldiers * soldier.SetupPoints > config.SetupBudget) continue;
                    if (g == 1 && a == 2 && support >= config.MinMajorAndSupportPieces && soldiers <= config.MaxSoldiers &&
                        cost + soldiers * soldier.SetupPoints <= config.SetupBudget) return [..spent.Pieces, hero, ..Enumerable.Repeat(soldier, soldiers)];
                    var key = (g, a, r, c, h, e);
                    if (!costs.TryGetValue(key, out var best) || cost < best.Cost) costs[key] = (cost, [..spent.Pieces, hero]);
                }
            }
        }
        return null;
    }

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
            if (skill.ImplementationKey == FactionSkillHandler.Forecast && ReleaseBalance.LamSonError(skill) is { } field)
                errors.Add($"LAM_SON:{field}");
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

    // Chỉ đổi giá mặc định của bản cũ trong nháp đầu tiên. Sau đó giữ cả mức Admin đã chốt khác công thức.
    private async Task<ReleaseBalance> PrepareDraftAsync(ReleaseBalance? active, bool import, int maximum, CancellationToken ct)
    {
        var source = (import || active == null ? await ReleaseBalance.CaptureAsync(db, ct) : active).ForPublication();
        if (!import && active != null)
            foreach (var skill in source.Skills) ReleaseBalance.PrepareLamSon(skill);
        var baseline = source.Heroes.ToDictionary(h => h.Id, h => h.SetupPoints);
        if (active is not { SpFormulaVersion: >= 1 })
        {
            var priorIds = active?.Heroes.Select(h => h.Id).ToHashSet();
            // Không chuyển giá cũ nếu người quản trị vừa chọn mức thủ công trong catalog.
            var overrides = await db.AdminAuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "hero" && (a.Action == "hero.create" || a.Action == "hero.update") &&
                    a.AfterData != null && a.AfterData.RootElement.GetProperty("manualSp").GetBoolean())
                .Select(a => a.EntityId).ToHashSetAsync(ct);
            var prices = await db.Heroes.AsNoTracking().ToDictionaryAsync(h => h.Id, h => h.SetupPoints, ct);
            foreach (var hero in source.Heroes)
            {
                if (hero.IsTestFixture || priorIds?.Contains(hero.Id) == false || overrides.Contains(hero.Id.ToString())) continue;
                var legacy = hero.ClassCode switch
                {
                    "ROOK" when hero.Trait == null => 7,
                    "ROOK" when hero.Trait?.ImplementationKey is "rook.hoanh_soc" or "rook.ly_thuong_kiet" => 8,
                    "HORSE" when hero.Trait == null => 4,
                    _ => -1
                };
                if (legacy < 0) continue;
                var calculated = HeroBalance.Price(hero.ClassCode, hero.Trait, maximum);
                if (hero.SetupPoints == legacy) hero.SetupPoints = calculated;
                // Bản đang chạy có thể đã đổi Xe 7 → 8 và Mã 4 → 3 riêng trong snapshot.
                if (hero.SetupPoints == calculated && prices.GetValueOrDefault(hero.Id) == legacy)
                    baseline[hero.Id] = (short)legacy;
            }
        }
        return source with { CatalogSpAtDraft = baseline, SpFormulaVersion = 1 };
    }

    // Chỉ cập nhật cột SP trong cùng giao dịch phát hành. Không đụng giá Xu hoặc các trường đang soạn.
    private async Task SyncCatalogSpAsync(Guid actor, Guid releaseId, ReleaseBalance balance, CancellationToken ct)
    {
        if (balance.CatalogSpAtDraft == null)
            throw new ApiException(409, "SP_BASELINE_REQUIRED", "Import the catalog into this legacy draft before publishing.",
                new { balanceErrors = new[] { "SP_BASELINE_REQUIRED" } });

        var target = balance.Heroes.Where(h => !h.IsTestFixture).ToDictionary(h => h.Id);
        var ids = target.Keys.ToArray();
        var rows = await db.Heroes.FromSqlInterpolated($"SELECT * FROM hero_chess.hero WHERE id = ANY({ids}) ORDER BY id FOR UPDATE")
            .AsNoTracking().Include(h => h.Trait).ToDictionaryAsync(h => h.Id, ct);
        var conflicts = new List<string>();
        foreach (var (id, next) in target)
        {
            if (!rows.TryGetValue(id, out var current) || !current.IsEnabled ||
                !balance.CatalogSpAtDraft.TryGetValue(id, out var expected) ||
                (current.SetupPoints != expected && current.SetupPoints != next.SetupPoints) ||
                current.TraitId != next.TraitId ||
                (current.Trait != null && (next.Trait == null ||
                    !System.Text.Json.JsonElement.DeepEquals(current.Trait.Parameters.RootElement, next.Trait.Parameters.RootElement))))
                conflicts.Add($"SP_CATALOG_CHANGED:{id}");
        }
        if (conflicts.Count != 0)
            throw new ApiException(409, "SP_CATALOG_CHANGED", "Review changed heroes and import the catalog again.",
                new { balanceErrors = conflicts });

        var changed = rows.Values.Where(h => h.SetupPoints != target[h.Id].SetupPoints).ToArray();
        foreach (var group in changed.GroupBy(h => target[h.Id].SetupPoints))
        {
            var keys = group.Select(h => h.Id).ToArray();
            var price = group.Key;
            await db.Heroes.Where(h => keys.Contains(h.Id)).ExecuteUpdateAsync(s => s.SetProperty(h => h.SetupPoints, price), ct);
        }
        foreach (var row in await db.ChessClasses.ToListAsync(ct))
            if (HeroBalance.Base.TryGetValue(row.Code, out var points)) row.BaseSp = (short)points;
        if (changed.Length > 0)
            audit.Write(actor, "release.sync_sp", "game_release", releaseId.ToString(),
                changed.Select(h => new { h.Id, h.SetupPoints }), changed.Select(h => new { h.Id, target[h.Id].SetupPoints }));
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

    // Bổ sung các trường mới khi đọc release cũ, không ghi đè miền Admin đã chỉnh.
    private static Dictionary<string, IntegerParameterPolicy> Policies(System.Text.Json.JsonDocument document)
    {
        var result = GameJson.Read<Dictionary<string, IntegerParameterPolicy>>(document);
        var defaults = GameplayParameterDefaults.Create();
        foreach (var (key, value) in defaults) result.TryAdd(key, value);
        if (result["minArmyPieces"] == new IntegerParameterPolicy(8, 14)) result["minArmyPieces"] = defaults["minArmyPieces"];
        if (result["minMajorAndSupportPieces"] == new IntegerParameterPolicy(0, 4)) result["minMajorAndSupportPieces"] = defaults["minMajorAndSupportPieces"];
        return result;
    }

    private static GameplayConfiguration ReadConfiguration(GameRelease row)
    {
        var config = GameJson.Read<GameplayConfiguration>(row.RuntimeConfig);
        return row.Status == "published" && !row.RuntimeConfig.RootElement.TryGetProperty("maxHorses", out _)
            ? config with { MaxHorses = 4, MaxElephants = 4, MaxSoldiers = 7 } : config;
    }

    private static PublicGameReleaseDto PublicDto(GameRelease x) => new(x.Id, x.RulesetId, x.Version, x.SchemaVersion,
        x.MinClientVersion, ReadConfiguration(x), x.ChangelogTitle, x.ChangelogBody, x.PublishedAt);
    private static AdminGameReleaseDto AdminDto(GameRelease x)
    {
        var dto = PublicDto(x);
        var balance = GameJson.Read<ReleaseBalance>(x.BalanceSnapshot);
        var lam = balance.Skills.FirstOrDefault(s => s.ImplementationKey == FactionSkillHandler.Forecast);
        return new(dto, x.Status, x.Revision,
        Policies(x.ParameterPolicy),
        balance.Heroes.Select(h => new ReleaseHeroSpDto(h.Id, h.Name, h.ClassCode, h.SetupPoints, h.IsEnabled,
            HeroBalance.Estimate(h.ClassCode, h.Trait?.ImplementationKey, h.Trait?.Parameters.RootElement, dto.Configuration.HeroSpMaximum))).ToArray(),
        lam == null ? null : new(lam.IsEnabled, SkillTiming.Positive(lam.Parameters.RootElement, "supportTurns", out var turns) ? turns : null,
            lam.CooldownTurns, lam.MaxUses, ReleaseBalance.LamSonError(lam)));
    }
}
