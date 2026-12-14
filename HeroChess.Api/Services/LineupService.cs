// Vai trò file: CRUD đội hình riêng của người chơi; revision chống ghi đè thay đổi từ request cũ.
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

/// <summary>
/// CRUD đội hình của player, kiểm revision và quyền sở hữu, gọi LineupValidator rồi lưu entry/skill nhất quán.
/// </summary>
public sealed class LineupService(AppDbContext db, LineupValidator validator)
{
    /// <summary>Giữ nguyên đội hình cũ, tạo nháp ở luật hiện hành; giữ bố trí và chuyển Tốt theo phiên bản triển khai.</summary>
    public async Task<LineupDto> CopyToCurrentAsync(Guid playerId, Guid id, CancellationToken ct)
    {
        var source = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills)
            .SingleOrDefaultAsync(x => x.Id == id && x.PlayerId == playerId, ct)
            ?? throw new ApiException(404, "LINEUP_NOT_FOUND", "The army was not found.");
        var rulesetId = await db.Rulesets.Where(x => x.IsActive).Select(x => x.Id).SingleAsync(ct);
        var sourceConfig = await db.Rulesets.Where(x => x.Id == source.RulesetId).Select(x => x.Config).SingleAsync(ct);
        if (!sourceConfig.RootElement.TryGetProperty("armyDeploymentVersion", out _))
        {
            var slots = await db.LineupSlots.AsNoTracking().ToDictionaryAsync(x => x.SlotNo, ct);
            foreach (var entry in source.Entries)
            {
                entry.StartX = slots[entry.SlotNo].StartX;
                entry.StartY = slots[entry.SlotNo].StartY;
            }
        }
        else LineupValidator.UpgradeSoldiers(source);
        var entries = source.Entries.OrderBy(x => x.SlotNo).Select((x, i) =>
            new LineupEntryInput(i + 1, x.HeroId, x.CosmeticId, x.StartX, x.StartY)).ToArray();
        var name = source.Name.Length > 70 ? source.Name[..70] : source.Name;
        if (!await db.GameReleases.AnyAsync(x => x.RulesetId == rulesetId && x.Status == "published" && x.SchemaVersion >= 2, ct))
            throw new ApiException(409, "DRAFT_UNSUPPORTED", "Publish the asymmetric ruleset before copying an army.");
        // Giữ nội dung bản sao dù luật mới làm nó vượt budget hoặc Hero bị tắt; validation vẫn chặn vào trận.
        var now = DateTimeOffset.UtcNow;
        var copy = new SavedLineup { Id = Guid.NewGuid(), PlayerId = playerId, RulesetId = rulesetId,
            Name = name + " (copy)", IsDraft = true, Revision = 1, CreatedAt = now, UpdatedAt = now };
        var request = new SaveLineupRequest(copy.Name, rulesetId, entries,
            source.Skills.Select(x => new LineupSkillInput(x.SlotNo, x.TeamSkillId)).ToArray(), IsDraft: true);
        var classes = source.Entries.OrderBy(x => x.SlotNo).Select((x, i) => (Number: i + 1, x.ClassCode))
            .ToDictionary(x => x.Number, x => x.ClassCode);
        AddChildren(copy, request, classes);
        db.Lineups.Add(copy);
        await db.SaveChangesAsync(ct);
        return await ToDto(copy, playerId, ct);
    }
    // ListAsync: Đọc đội hình của actor và tính lại validation hiện tại.
    public async Task<IReadOnlyList<LineupDto>> ListAsync(Guid playerId, CancellationToken cancellationToken, Guid? matchId = null)
    {
        Guid? rulesetId = null;
        var threeRows = false;
        if (matchId is not null)
        {
            var match = await db.Matches.Where(x => x.Id == matchId && db.MatchParticipants.Any(p => p.MatchId == x.Id && p.PlayerId == playerId))
                .Select(x => new { x.RulesetId, x.RulesetSnapshot }).SingleOrDefaultAsync(cancellationToken)
                ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
            rulesetId = match.RulesetId;
            threeRows = LineupValidator.UsesThreeRows(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).Config);
        }
        var lineups = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills)
            .Where(x => x.PlayerId == playerId && (rulesetId == null || x.RulesetId == rulesetId)).OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var output = new List<LineupDto>();
        foreach (var lineup in lineups) output.Add(await ToDto(lineup, playerId, cancellationToken, matchId != null, threeRows));
        return output;
    }

    // CreateAsync: Validate rồi tạo lineup cùng entry/skill; trả DTO đã tính SP.
    public async Task<LineupDto> CreateAsync(Guid playerId, SaveLineupRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateOrThrow(playerId, request, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var lineup = new SavedLineup { Id = Guid.NewGuid(), PlayerId = playerId, RulesetId = request.RulesetId, IsDraft = request.IsDraft, Name = request.Name.Trim(), Revision = 1, CreatedAt = now, UpdatedAt = now };
        AddChildren(lineup, request, validation.SlotClasses);
        db.Lineups.Add(lineup);
        await db.SaveChangesAsync(cancellationToken);
        return await ToDto(lineup, playerId, cancellationToken);
    }

    // UpdateAsync: Kiểm tra expectedRevision, thay toàn bộ entry/skill trong transaction và tăng revision.
    public async Task<LineupDto> UpdateAsync(Guid playerId, Guid id, SaveLineupRequest request, CancellationToken cancellationToken)
    {
        if (request.ExpectedRevision is null) throw new ApiException(400, "EXPECTED_REVISION_REQUIRED", "expectedRevision is required when updating a lineup.");
        var validation = await ValidateOrThrow(playerId, request, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var affected = await db.Lineups.Where(x => x.Id == id && x.PlayerId == playerId && x.RulesetId == request.RulesetId && x.Revision == request.ExpectedRevision)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Name, request.Name.Trim())
                .SetProperty(x => x.IsDraft, request.IsDraft).SetProperty(x => x.Revision, x => x.Revision + 1).SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), cancellationToken);
        if (affected == 0)
        {
            var original = await db.Lineups.AsNoTracking().Where(x => x.Id == id && x.PlayerId == playerId)
                .Select(x => (Guid?)x.RulesetId).SingleOrDefaultAsync(cancellationToken);
            if (original is null) throw new ApiException(404, "LINEUP_NOT_FOUND", "The lineup was not found.");
            if (original != request.RulesetId) throw new ApiException(409, "RULESET_MISMATCH", "Copy the army to the current ruleset before editing.");
            throw new ApiException(409, "STALE_REVISION", "The lineup revision has changed.");
        }
        await db.LineupEntries.Where(x => x.LineupId == id).ExecuteDeleteAsync(cancellationToken);
        await db.LineupSkills.Where(x => x.LineupId == id).ExecuteDeleteAsync(cancellationToken);
        var shell = new SavedLineup { Id = id };
        AddChildren(shell, request, validation.SlotClasses);
        db.LineupEntries.AddRange(shell.Entries);
        db.LineupSkills.AddRange(shell.Skills);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var saved = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills).SingleAsync(x => x.Id == id && x.PlayerId == playerId, cancellationToken);
        return await ToDto(saved, playerId, cancellationToken);
    }

    // DeleteAsync: Xóa đúng owner/revision; phân biệt không tồn tại với revision cũ.
    public async Task DeleteAsync(Guid playerId, Guid id, int expectedRevision, CancellationToken cancellationToken)
    {
        var affected = await db.Lineups.Where(x => x.Id == id && x.PlayerId == playerId && x.Revision == expectedRevision).ExecuteDeleteAsync(cancellationToken);
        if (affected != 0) return;
        var exists = await db.Lineups.AsNoTracking().AnyAsync(x => x.Id == id && x.PlayerId == playerId, cancellationToken);
        throw new ApiException(exists ? 409 : 404, exists ? "STALE_REVISION" : "LINEUP_NOT_FOUND", exists ? "The lineup revision has changed." : "The lineup was not found.");
    }

    // ValidateOrThrow: Chuyển danh sách lỗi validator thành INVALID_LINEUP 422.
    private async Task<LineupValidationResult> ValidateOrThrow(Guid playerId, SaveLineupRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(playerId, request, cancellationToken);
        if (validation.Errors.Count != 0) throw new ApiException(422, "INVALID_LINEUP", "The lineup is invalid.", validation.Errors);
        return validation;
    }

    // AddChildren: Chuyển request entry/skill sang entity con với slot/class đã được validator xác định.
    private static void AddChildren(SavedLineup lineup, SaveLineupRequest request, IReadOnlyDictionary<int, string> slots)
    {
        lineup.Entries.AddRange(request.Entries.Select(x => new SavedLineupEntry { LineupId = lineup.Id, SlotNo = (short)x.SlotNo, ClassCode = slots[x.SlotNo], HeroId = x.HeroId, CosmeticId = x.CosmeticId, StartX = (short?)x.StartX, StartY = (short?)x.StartY }));
        lineup.Skills.AddRange(request.Skills.Select(x => new SavedLineupSkill { LineupId = lineup.Id, SlotNo = (short)x.SlotNo, TeamSkillId = x.SkillId }));
    }

    // ToDto: Tính lại validation và chuyển entity sang DTO; không tin cờ hợp lệ do client gửi.
    private async Task<LineupDto> ToDto(SavedLineup lineup, Guid playerId, CancellationToken cancellationToken, bool allowInactive = false, bool threeRows = false)
    {
        if (!threeRows) LineupValidator.UpgradeSoldiers(lineup);
        var request = new SaveLineupRequest(lineup.Name, lineup.RulesetId,
            lineup.Entries.OrderBy(x => x.SlotNo).Select(x => new LineupEntryInput(x.SlotNo, x.HeroId, x.CosmeticId, x.StartX, x.StartY)).ToArray(),
            lineup.Skills.OrderBy(x => x.SlotNo).Select(x => new LineupSkillInput(x.SlotNo, x.TeamSkillId)).ToArray(), lineup.Revision, lineup.IsDraft);
        var validation = await validator.ValidateAsync(playerId, request, cancellationToken, allowInactive, threeRows);
        var armyVersion = await db.GameReleases.AsNoTracking().Where(x => x.RulesetId == lineup.RulesetId)
            .Select(x => (int?)x.SchemaVersion).SingleOrDefaultAsync(cancellationToken) ?? 1;
        return new(lineup.Id, lineup.Name, lineup.Revision, lineup.RulesetId, request.Entries, request.Skills,
            validation.TotalSp, validation.Budget, !lineup.IsDraft && validation.Errors.Count == 0, validation.Errors, lineup.IsDraft, armyVersion);
    }
}
