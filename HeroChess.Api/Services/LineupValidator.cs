using HeroChess.Api.Infrastructure;
// Kiểm tra slot, class, ownership, SP, cosmetic và điều kiện kỹ năng khi lưu/chọn đội hình.
using HeroChess.Api.Data;
using HeroChess.Contracts;
using HeroChess.Rules.Skills;
using HeroChess.Rules;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Services;

/// <summary>
/// Kết quả kiểm đội hình gồm tổng SP và danh sách lỗi để service quyết định chấp nhận và client chỉ ra mục cần sửa.
/// </summary>
public sealed record LineupValidationResult(int TotalSp, int Budget, IReadOnlyList<LineupValidationError> Errors,
    IReadOnlyDictionary<int, string> SlotClasses);

/// <summary>
/// Kiểm ruleset, đủ slot/class, quyền Hero/cosmetic, giới hạn nhân vật, SP và ba skill hợp lệ trước khi lưu/chốt đội
/// hình.
/// </summary>
public sealed class LineupValidator(AppDbContext db, IOptions<MatchRuntimeOptions> runtime)
{
    // Ruleset đã phát hành là bất biến. Catalog và trận mới dùng bốn hàng ngay cả khi DB còn ghi v2.
    public static JsonElement CurrentConfig(JsonElement config)
    {
        if (!config.TryGetProperty("armyDeploymentVersion", out var version) || version.GetInt32() is not (2 or 3))
            return config.Clone();
        var settings = System.Text.Json.Nodes.JsonNode.Parse(config.GetRawText())!.AsObject();
        settings["armyDeploymentVersion"] = 3;
        var defaults = new GameplayConfiguration();
        settings["minArmyPieces"] ??= defaults.MinArmyPieces;
        settings["maxArmyPieces"] ??= defaults.MaxArmyPieces;
        settings["minMajorAndSupportPieces"] ??= defaults.MinMajorAndSupportPieces;
        return JsonSerializer.SerializeToElement(settings);
    }

    // Cấu hình cũ thiếu cờ này nên vẫn dùng giới hạn và vùng triển khai ban đầu.
    public static ArmyDeployment.Limits? ClassLimits(JsonElement config) =>
        config.TryGetProperty("armyRulesVersion", out var version) && version.GetInt32() == 2
            ? config.Deserialize<ArmyDeployment.Limits>(GameJson.Options) : null;

    // Chỉ chuyển tọa độ từ đội đã lưu. Không sửa request do client gửi hay snapshot trận.
    internal static void UpgradeSoldiers(SavedLineup lineup)
    {
        foreach (var entry in lineup.Entries)
            if (entry.ClassCode == "SOLDIER" && entry.StartY == 2) entry.StartY = 3;
    }

    internal static bool UsesThreeRows(JsonElement config) =>
        config.TryGetProperty("armyDeploymentVersion", out var version) && version.GetInt32() == 2;

    // ValidateAsync: Đọc catalog/ownership và gom tất cả lỗi validation, tổng SP và ánh xạ slot; không ghi DB.
    public async Task<LineupValidationResult> ValidateAsync(Guid playerId, SaveLineupRequest request, CancellationToken cancellationToken, bool allowInactive = false, bool threeRows = false)
    {
        var errors = new List<LineupValidationError>();
        if (request.Entries is null || request.Skills is null || request.Entries.Any(x => x is null) || request.Skills.Any(x => x is null))
            return new(0, 0, new[] { new LineupValidationError("INVALID_COLLECTION", "Entries and skills must be non-null lists without null items.") }, new Dictionary<int, string>());
        var ruleset = await db.Rulesets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.RulesetId, cancellationToken);
        var release = ruleset is null ? null : await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == ruleset.Id && x.Status == "published", cancellationToken);
        var asymmetric = release?.SchemaVersion >= 2;
        // Luật hết hiệu lực hoặc thiếu bản phát hành Army không được rơi về 16 ô legacy.
        if (ruleset is null || (!ruleset.IsActive && !allowInactive) ||
            (!asymmetric && ruleset.Config.RootElement.TryGetProperty("armyDeploymentVersion", out _)))
        {
            var selected = request.Entries.ToLookup(e => e.HeroId);
            var total = release is null ? 0 : GameJson.Read<ReleaseBalance>(release.BalanceSnapshot).Heroes
                .Sum(h => h.SetupPoints * selected[h.Id].Count());
            return new(total, ruleset?.SetupBudget ?? 0, [new("RULESET_UNAVAILABLE",
                "Reload the catalog and copy older armies to the current ruleset.")], new Dictionary<int, string>());
        }
        var budget = ruleset.SetupBudget;
        var balance = release is null ? await ReleaseBalance.CaptureAsync(db, cancellationToken)
            : GameJson.Read<ReleaseBalance>(release.BalanceSnapshot);
        if (request.IsDraft && !asymmetric) errors.Add(new("DRAFT_UNSUPPORTED", "Drafts require the asymmetric ruleset."));
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 80)
            errors.Add(new("INVALID_NAME", "Lineup name must contain 1 to 80 characters."));

        var slots = asymmetric ? new Dictionary<int, string>() : await db.LineupSlots.AsNoTracking().ToDictionaryAsync(x => (int)x.SlotNo, x => x.ClassCode, cancellationToken);
        if (!asymmetric && request.Entries.Count != 16) errors.Add(new("ENTRY_COUNT", "A lineup must contain exactly 16 entries."));
        foreach (var duplicate in request.Entries.GroupBy(x => x.SlotNo).Where(x => x.Count() > 1))
            errors.Add(new("DUPLICATE_SLOT", "A lineup slot may only be used once.", duplicate.Key));
        foreach (var slot in asymmetric ? Array.Empty<int>() : slots.Keys.Except(request.Entries.Select(x => x.SlotNo)))
            errors.Add(new("MISSING_SLOT", "The required lineup slot is missing.", slot));

        var heroIds = request.Entries.Select(x => x.HeroId).Distinct().ToArray();
        var heroes = balance.Heroes.Where(x => heroIds.Contains(x.Id)).ToDictionary(x => x.Id);
        if (asymmetric)
        {
            slots = request.Entries.Where(x => heroes.ContainsKey(x.HeroId)).GroupBy(x => x.SlotNo).ToDictionary(g => g.Key, g => heroes[g.First().HeroId].ClassCode);
            var army = new List<ArmyEntry>();
            foreach (var entry in request.Entries)
            {
                if (!heroes.TryGetValue(entry.HeroId, out var hero)) continue;
                if (!Enum.TryParse<PieceClass>(hero.ClassCode, true, out var type)) { errors.Add(new("UNSUPPORTED_CLASS", "Unknown piece class.", entry.SlotNo)); continue; }
                if (entry.StartX.HasValue != entry.StartY.HasValue) errors.Add(new("INCOMPLETE_POSITION", "Both coordinates are required.", entry.SlotNo));
                army.Add(new(entry.SlotNo, hero.Id, hero.CharacterId, type, hero.SetupPoints,
                    entry.StartX is int x && entry.StartY is int y ? new BoardPoint(x,y) : null));
            }
            var config = GameJson.Read<GameplayConfiguration>(release!.RuntimeConfig);
            var deployment = threeRows ? 2 : 3;
            errors.AddRange(ArmyDeployment.Validate(army, config.SetupBudget, config.HeroSpMaximum, request.IsDraft, deployment,
                    config.MinArmyPieces, config.MaxArmyPieces, config.MinMajorAndSupportPieces, ClassLimits(ruleset.Config.RootElement))
                .Select(e => new LineupValidationError(e.Code, DeploymentMessage(e.Code, deployment, config), e.EntryNo)));
        }
        var timing = SkillTiming.Version(ruleset.Config.RootElement);
        if (timing == 0) errors.Add(new("INVALID_SKILL_CONFIG", "The ruleset timing version is unsupported."));
        if (timing >= 2 && runtime.Value.HeroTraitsEnabled && heroes.Values.Any(h => h.Trait is { } t &&
            !SkillTiming.ValidHero(t.ImplementationKey, t.Parameters.RootElement)))
            errors.Add(new("INVALID_HERO_SKILL_CONFIG", "An active hero has an invalid timer configuration."));
        var owned = await db.PlayerHeroes.AsNoTracking().Where(x => x.PlayerId == playerId && heroIds.Contains(x.HeroId)).Select(x => x.HeroId).ToHashSetAsync(cancellationToken);
        foreach (var entry in request.Entries)
        {
            if (!slots.TryGetValue(entry.SlotNo, out var expectedClass)) { errors.Add(new("UNKNOWN_SLOT", "The lineup slot does not exist.", entry.SlotNo)); continue; }
            if (!heroes.TryGetValue(entry.HeroId, out var hero)) { errors.Add(new("HERO_NOT_FOUND", "The selected hero does not exist.", entry.SlotNo)); continue; }
            if (hero.ClassCode != expectedClass) errors.Add(new("WRONG_CLASS", $"Slot {entry.SlotNo} requires {expectedClass}.", entry.SlotNo));
            if (!hero.IsEnabled) errors.Add(new("HERO_DISABLED", "The selected hero is disabled.", entry.SlotNo));
            if (!owned.Contains(hero.Id)) errors.Add(new("HERO_NOT_OWNED", "The selected hero is not owned.", entry.SlotNo));
        }

        // Chỉ đội hình cố định phiên bản 1 yêu cầu cả năm Tốt dùng cùng cosmetic.
        var soldierEntries = request.Entries.Where(x => slots.GetValueOrDefault(x.SlotNo) == "SOLDIER").ToList();
        if (!asymmetric && soldierEntries.Count == 5)
        {
            var soldierCosmetics = soldierEntries.Select(x => x.CosmeticId).Distinct().ToList();
            if (soldierCosmetics.Count > 1)
                errors.Add(new("INCONSISTENT_SOLDIER_COSMETIC", "All five Pawn slots must use the same cosmetic/model."));
        }

        foreach (var duplicateCharacter in (asymmetric ? Array.Empty<LineupEntryInput>() : request.Entries).Where(x => heroes.TryGetValue(x.HeroId, out var h) && h.CharacterId is not null)
                     .GroupBy(x => heroes[x.HeroId].CharacterId).Where(x => x.Count() > 1))
            foreach (var entry in duplicateCharacter) errors.Add(new("DUPLICATE_CHARACTER", "A historical character cannot appear twice in one lineup.", entry.SlotNo));

        var cosmetics = request.Entries.Where(x => x.CosmeticId is not null).Select(x => x.CosmeticId!.Value).Distinct().ToArray();
        var ownedCosmetics = await db.PlayerCosmetics.AsNoTracking().Where(x => x.PlayerId == playerId && cosmetics.Contains(x.CosmeticId)).Select(x => x.CosmeticId).ToHashSetAsync(cancellationToken);
        var cosmeticRows = await db.Cosmetics.AsNoTracking().Where(x => cosmetics.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        foreach (var entry in request.Entries.Where(x => x.CosmeticId is not null))
        {
            var id = entry.CosmeticId!.Value;
            if (!cosmeticRows.TryGetValue(id, out var cosmetic) || cosmetic.HeroId != entry.HeroId || !cosmetic.IsEnabled)
                errors.Add(new("INVALID_COSMETIC", "The cosmetic is unavailable for this hero.", entry.SlotNo));
            else if (!ownedCosmetics.Contains(id)) errors.Add(new("COSMETIC_NOT_OWNED", "The cosmetic is not owned.", entry.SlotNo));
        }

        var totalSp = request.Entries.Where(x => heroes.ContainsKey(x.HeroId)).Sum(x => heroes[x.HeroId].SetupPoints);
        if (!asymmetric && totalSp > budget) errors.Add(new("SP_BUDGET_EXCEEDED", $"Lineup costs {totalSp} SP but the budget is {budget}."));

        if (request.Skills.Count > 3 || (!request.IsDraft && request.Skills.Count != 3)) errors.Add(new("SKILL_COUNT", "A lineup must contain exactly three team skills."));
        if (request.Skills.Select(x => x.SlotNo).Distinct().Count() != request.Skills.Count || request.Skills.Any(x => x.SlotNo is < 1 or > 3))
            errors.Add(new("INVALID_SKILL_SLOTS", "Team skill slots must be unique values from 1 to 3."));
        if (request.Skills.Select(x => x.SkillId).Distinct().Count() != request.Skills.Count)
            errors.Add(new("DUPLICATE_SKILL", "The same team skill cannot be selected twice."));
        var skillIds = request.Skills.Select(x => x.SkillId).Distinct().ToArray();
        var skills = balance.Skills.Where(x => skillIds.Contains(x.Id)).ToList();
        if (timing >= 2 && skills.Any(s => !SkillTiming.ValidCommand(s.ImplementationKey, s.CooldownTurns ?? 0, s.Parameters.RootElement)))
            errors.Add(new("INVALID_SKILL_CONFIG", "An enabled skill has an invalid timer configuration."));
        if (skills.Count != skillIds.Length || skills.Any(x => !x.IsEnabled)) errors.Add(new("SKILL_UNAVAILABLE", "One or more team skills are unavailable."));
        if (skills.Count(x => x.FactionId is not null) > 1) errors.Add(new("MULTIPLE_FACTION_SKILLS", "At most one faction team skill may be active."));
        var newFactionSkill = skills.FirstOrDefault(s => FactionSkillHandler.IsNewFactionSkill(s.ImplementationKey));
        if (newFactionSkill is not null && !runtime.Value.NewFactionSkillsEnabled)
            errors.Add(new("SKILL_UNAVAILABLE", "The faction skill has not been enabled on this server."));
        else if (newFactionSkill is not null)
        {
            var nonSoldiers = heroes.Values.Where(h => h.ClassCode != "SOLDIER").Select(h => h.Id).ToArray();
            var members = balance.Factions.Count(link => link.FactionId == newFactionSkill.FactionId && nonSoldiers.Contains(link.HeroId));
            if (!FactionSkillEligibility.CanUse(newFactionSkill.ImplementationKey, members, newFactionSkill.Eligibility.RootElement))
                errors.Add(new("FACTION_REQUIREMENT_NOT_MET", "The lineup does not meet this faction skill's hero requirement, excluding soldiers."));
        }

        return new(totalSp, budget, errors, slots);
    }
    private static string DeploymentMessage(string code, int deployment, GameplayConfiguration config) => code switch
    {
        "POSITION_REQUIRED" => "Place every piece before marking the army ready.",
        "PALACE_CENTER_OCCUPIED" => "Leave the palace center empty at column 5, row 2 in front of the General.",
        "INVALID_DEPLOYMENT" => "This piece is outside its deployment zone.",
        "DUPLICATE_POSITION" => "Only one piece may occupy an intersection.",
        "GENERAL_SCREEN_REQUIRED" => $"Place a Soldier at column 5, row {deployment + 1} in front of the General.",
        "ENTRY_COUNT" => $"A ready army needs {config.MinArmyPieces}–{config.MaxArmyPieces} pieces. Drafts may contain up to {config.MaxArmyPieces} pieces.",
        "MAJOR_SUPPORT_COUNT" => $"Include at least {config.MinMajorAndSupportPieces} Rooks, Cannons, Horses or Elephants in total.",
        "DUPLICATE_HERO" or "DUPLICATE_CHARACTER" => "Only Soldiers may repeat a Hero or historical character.",
        "SP_BUDGET_EXCEEDED" => "The army exceeds the release SP budget.",
        "HERO_SP_OUT_OF_RANGE" => "Hero SP is outside this release's limits.",
        _ when code.StartsWith("CLASS_COUNT_") => "The number of pieces in this class is outside the permitted limits.",
        _ => "Invalid army entry."
    };
}
