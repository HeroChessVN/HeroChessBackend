// Chọn và khóa đội hình. Khi cả hai xác nhận, kiểm tra khai cuộc trước khi tạo bàn cờ.
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace HeroChess.Api.Services;

/// <summary>
/// Điều phối chọn/xác nhận đội hình theo revision, kiểm catalog và chốt snapshot; đủ hai bên thì khởi tạo bàn cờ
/// active.
/// </summary>
public sealed class MatchSelectionService(AppDbContext db, LineupValidator validator, MatchLockRegistry locks, TimeProvider clock,
    CatalogVersionService catalogVersions, PlayerProfileService profiles, CommandSkillDispatcher dispatcher, MatchConnectionHub hub)
{
    // SelectAsync: Kiểm tra quyền/revision/ruleset, validate và snapshot đội hình; bot dùng bản sao đội hình người chơi.
    public async Task<MatchSelectionDto> SelectAsync(Guid playerId, Guid matchId, SelectLineupRequest request, CancellationToken ct)
    {
        var gate = locks.For(matchId); await gate.WaitAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var match = await LoadLockedMatch(matchId, ct);
            var participant = RequireHuman(match, playerId);
            if (match.Status != "selecting") throw new ApiException(409, "MATCH_NOT_SELECTING", "The match is no longer accepting selections.");
            RequireSelectionTime(match);
            if (participant.ConfirmedAt is not null) throw new ApiException(409, "SELECTION_LOCKED", "The confirmed selection cannot be changed.");
            var lineup = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills)
                .SingleOrDefaultAsync(x => x.Id == request.LineupId && x.PlayerId == playerId, ct)
                ?? throw new ApiException(404, "LINEUP_NOT_FOUND", "The lineup was not found.");
            var threeRows = LineupValidator.UsesThreeRows(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).Config);
            if (!threeRows) LineupValidator.UpgradeSoldiers(lineup);
            if (lineup.IsDraft) throw new ApiException(422, "LINEUP_IS_DRAFT", "Complete and save the army as ready first.");
            if (lineup.Revision != request.ExpectedRevision) throw new ApiException(409, "STALE_REVISION", "The lineup revision has changed.");
            if (lineup.RulesetId != match.RulesetId) throw new ApiException(422, "RULESET_MISMATCH", "The lineup uses a different ruleset.");
            var input = new SaveLineupRequest(lineup.Name, lineup.RulesetId,
                lineup.Entries.Select(x => new LineupEntryInput(x.SlotNo, x.HeroId, x.CosmeticId, x.StartX, x.StartY)).ToArray(),
                lineup.Skills.Select(x => new LineupSkillInput(x.SlotNo, x.TeamSkillId)).ToArray(), lineup.Revision);
            var validation = await validator.ValidateAsync(playerId, input, ct, allowInactive: true, threeRows: threeRows);
            if (validation.Errors.Count > 0) throw new ApiException(422, "INVALID_LINEUP", "The lineup is no longer valid.", validation.Errors);
            var timing = await CheckTimingAsync(match, ct);
            var frozen = await Freeze(lineup, validation.TotalSp, GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).HeroTraitsEnabled, timing, ct);
            participant.SourceLineupId = lineup.Id;
            participant.SourceLineupRevision = lineup.Revision;
            participant.LineupSnapshot = GameJson.Document(frozen);

            if (match.Mode == "bot")
            {
                var bot = match.Participants.Single(x => x.ParticipantType == "bot");
                bot.LineupSnapshot = GameJson.Document(frozen with { LineupId = Guid.Empty, Revision = 1 });
                bot.ConfirmedAt = clock.GetUtcNow();
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await ToDto(match, playerId, ct);
        }
        finally { gate.Release(); }
    }

    // ConfirmAsync: Participant đã khóa thì trả lại trạng thái; còn lại kiểm tra catalog và lineup, khóa rồi start nếu đủ hai bên.
    public async Task<MatchSelectionDto> ConfirmAsync(Guid playerId, Guid matchId, CancellationToken ct, bool waitForCountdown = false)
    {
        var gate = locks.For(matchId); await gate.WaitAsync(ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var match = await LoadLockedMatch(matchId, ct);
            var participant = RequireHuman(match, playerId);
            if (match.Status == "active") { await transaction.CommitAsync(ct); return await ToDto(match, playerId, ct); }
            if (match.Status != "selecting") throw new ApiException(409, "MATCH_NOT_SELECTING", "The match cannot be confirmed.");
            RequireSelectionTime(match);
            if (participant.ConfirmedAt is not null) { await transaction.CommitAsync(ct); return await ToDto(match, playerId, ct); }
            if (participant.SourceLineupId is null) throw new ApiException(422, "SELECTION_REQUIRED", "Select a lineup before confirming.");
            var heroTraitsEnabled = GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).HeroTraitsEnabled;
            var timing = await CheckTimingAsync(match, ct);
            if (!await db.GameReleases.AnyAsync(x => x.RulesetId == match.RulesetId && x.Status == "published", ct) &&
                match.ContentVersion != await catalogVersions.ComputeAsync(db, ct, heroTraitsEnabled))
                throw new ApiException(409, "CONTENT_VERSION_CHANGED", "Catalog content changed. Cancel this selection and create a new match.");
            var lineup = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills)
                .SingleOrDefaultAsync(x => x.Id == participant.SourceLineupId && x.PlayerId == playerId, ct)
                ?? throw new ApiException(422, "SELECTED_LINEUP_MISSING", "The selected lineup no longer exists.");
            var threeRows = LineupValidator.UsesThreeRows(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).Config);
            if (!threeRows) LineupValidator.UpgradeSoldiers(lineup);
            if (lineup.IsDraft) throw new ApiException(422, "LINEUP_IS_DRAFT", "Complete the army before confirming.");
            if (lineup.Revision != participant.SourceLineupRevision) throw new ApiException(409, "STALE_REVISION", "The selected lineup revision has changed.");
            var input = new SaveLineupRequest(lineup.Name, lineup.RulesetId,
                lineup.Entries.Select(x => new LineupEntryInput(x.SlotNo, x.HeroId, x.CosmeticId, x.StartX, x.StartY)).ToArray(),
                lineup.Skills.Select(x => new LineupSkillInput(x.SlotNo, x.TeamSkillId)).ToArray(), lineup.Revision);
            var validation = await validator.ValidateAsync(playerId, input, ct, allowInactive: true, threeRows: threeRows);
            if (validation.Errors.Count > 0) throw new ApiException(422, "INVALID_LINEUP", "The selected lineup is no longer valid.", validation.Errors);
            participant.LineupSnapshot = GameJson.Document(await Freeze(lineup, validation.TotalSp, heroTraitsEnabled, timing, ct));
            if (match.Mode == "bot")
            {
                var bot = match.Participants.Single(x => x.ParticipantType == "bot");
                var frozen = GameJson.Read<FrozenLineup>(participant.LineupSnapshot);
                bot.LineupSnapshot = GameJson.Document(frozen with { LineupId = Guid.Empty, Revision = 1 });
            }
            MatchOpening.Confirm(participant, waitForCountdown);
            participant.ConfirmedAt ??= clock.GetUtcNow();
            if (match.Participants.All(x => x.ConfirmedAt is not null) && !Start(match))
            {
                foreach (var side in match.Participants) side.ConfirmedAt = null;
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
                throw new ApiException(422, "INVALID_OPENING", "Opening position gives check or leaves the starting side without a legal action. Change the deployment and confirm again.");
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await ToDto(match, playerId, ct);
        }
        finally { gate.Release(); }
    }

    public Task BoardReadyAsync(Guid playerId, Guid matchId, CancellationToken ct) =>
        TryScheduleOpeningAsync(matchId, playerId, ct);

    public async Task TryScheduleOpeningAsync(Guid matchId, Guid? playerId, CancellationToken ct)
    {
        var gate = locks.For(matchId);
        await gate.WaitAsync(ct);
        bool scheduled = false;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var match = await LoadLockedMatch(matchId, ct);
            var participant = playerId.HasValue ? RequireHuman(match, playerId.Value) : null;
            if (match.Status != "active" || (participant != null && !MatchOpening.WantsCountdown(participant)) ||
                !match.Participants.Any(MatchOpening.WantsCountdown)) return;
            var state = await db.MatchStates.SingleOrDefaultAsync(x => x.MatchId == matchId, ct);
            if (state is not { Version: 0, TurnDeadlineAt: null }) return;

            var now = clock.GetUtcNow();
            if (participant != null) MatchOpening.Ready(participant);
            if (MatchOpening.AllReady(match) || match.StartedAt <= now - MatchOpening.ReadyTimeout)
            {
                MatchOpening.Schedule(match, state, now);
                scheduled = true;
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally { gate.Release(); }
        if (scheduled)
            await hub.BroadcastAsync(matchId, new { type = "match.opening_ready", payload = new { matchId } }, CancellationToken.None);
    }

    // GetAsync: Đọc selection đã lọc dữ liệu theo người xem.
    public async Task<MatchSelectionDto> GetAsync(Guid playerId, Guid matchId, CancellationToken ct)
    {
        var match = await db.Matches.AsNoTracking().Include(x => x.Participants).SingleOrDefaultAsync(x => x.Id == matchId, ct)
            ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        _ = RequireHuman(match, playerId);
        return await ToDto(match, playerId, ct);
    }

    // LoadLockedMatch: Lấy match cùng participant dưới row lock PostgreSQL để serialize mutation.
    private async Task<GameMatch> LoadLockedMatch(Guid id, CancellationToken ct) =>
        await db.Matches.FromSqlInterpolated($"SELECT * FROM hero_chess.game_match WHERE id={id} FOR UPDATE")
            .Include(x => x.Participants).SingleOrDefaultAsync(ct)
        ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");

    // RequireHuman: Tìm participant thuộc player đang gọi; người ngoài nhận MATCH_NOT_FOUND.
    private void RequireSelectionTime(GameMatch match)
    {
        if (match.CreatedAt.AddSeconds(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).SelectionSeconds) <= clock.GetUtcNow())
            throw new ApiException(409, "SELECTION_EXPIRED", "The selection deadline has passed. Find a new match.");
    }

    private static MatchParticipant RequireHuman(GameMatch match, Guid playerId) =>
        match.Participants.SingleOrDefault(x => x.PlayerId == playerId)
        ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");

    // Freeze: Sao chép hero/class/SP, vị trí và team skill để trận không phụ thuộc lineup nguồn về sau.
    private async Task<int> CheckTimingAsync(GameMatch match, CancellationToken ct)
    {
        var version = SkillTiming.Version(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).Config);
        var live = await db.Rulesets.AsNoTracking().Where(r => r.Id == match.RulesetId).Select(r => r.Config).SingleAsync(ct);
        var current = SkillTiming.Version(live.RootElement);
        if (version == 0 || current == 0) throw new ApiException(422, "INVALID_SKILL_CONFIG", "The ruleset timing version is unsupported.");
        if (version != current) throw new ApiException(409, "CONTENT_VERSION_CHANGED", "Skill timing changed. Cancel this selection and create a new match.");
        return version;
    }

    // Freeze: Sao chép Hero, SP, vị trí, trait và skill timer vào FrozenLineup để catalog thay đổi không viết lại đội hình trận đã chốt.
    private async Task<FrozenLineup> Freeze(SavedLineup lineup, int totalSp, bool includeTraits, int timing, CancellationToken ct)
    {
        var heroIds = lineup.Entries.Select(x => x.HeroId).ToArray();
        var balance = await ReleaseBalance.ReadAsync(db, lineup.RulesetId, ct);
        var heroes = balance.Heroes.Where(x => heroIds.Contains(x.Id)).ToDictionary(x => x.Id);
        if (!includeTraits) foreach (var hero in heroes.Values) hero.Trait = null;
        if (timing >= 2 && heroes.Values.Any(h => h.Trait is { } t &&
            !SkillTiming.ValidHero(t.ImplementationKey, t.Parameters.RootElement)))
            throw new ApiException(422, "INVALID_HERO_SKILL_CONFIG", "An active hero has an invalid frozen timer configuration.");
        if (heroes.Values.Any(x => x.Trait is { ImplementationKey: SkillKeys.ThDTuongCoc } trait &&
            !BachDangGiang.TryReadParameters(trait.Parameters.RootElement, out _, out _)))
            throw new ApiException(422, "INVALID_HERO_SKILL_CONFIG", "Bạch Đằng Giang requires positive integer cooldown and duration.");
        if (heroes.Values.Any(x => x.Trait is { } trait && AdvisorHeroSkills.IsActive(trait.ImplementationKey) &&
            (x.ClassCode != "ADVISOR" || trait.Kind != "active" ||
             !AdvisorHeroSkills.TryReadParameters(trait.ImplementationKey, trait.Parameters.RootElement, out _, out _))))
            throw new ApiException(422, "INVALID_HERO_SKILL_CONFIG", "The advisor skill configuration is invalid.");
        if (heroes.Values.Any(x => x.Trait is { ImplementationKey: SkillKeys.AdvisorPalaceStep } trait &&
            (x.ClassCode != "ADVISOR" || trait.Kind != "special_move")))
            throw new ApiException(422, "INVALID_HERO_SKILL_CONFIG", "Palace-step traits require an Advisor with special movement.");
        var slots = await db.LineupSlots.AsNoTracking().ToDictionaryAsync(x => x.SlotNo, ct);
        var skillIds = lineup.Skills.Select(x => x.TeamSkillId).ToArray();
        var skills = balance.Skills.Where(x => skillIds.Contains(x.Id)).ToDictionary(x => x.Id);
        if (timing >= 2 && skills.Values.Any(s => !SkillTiming.ValidCommand(s.ImplementationKey, s.CooldownTurns ?? 0, s.Parameters.RootElement)))
            throw new ApiException(422, "INVALID_SKILL_CONFIG", "An enabled skill has an invalid timer configuration.");
        return new FrozenLineup(lineup.Id, lineup.Revision, totalSp,
            lineup.Entries.OrderBy(x => x.SlotNo).Select(x =>
            {
                var hero = heroes[x.HeroId];
                var trait = hero.Trait;
                var movement = trait?.ImplementationKey == SkillKeys.QuangTrungSpecialMove ? "general.orthogonal_range_1_no_palace" :
                    trait?.Kind == "special_move" ? trait.ImplementationKey : null;
                return new FrozenPiece(x.SlotNo, x.HeroId, x.ClassCode, hero.SetupPoints, x.StartX ?? slots[x.SlotNo].StartX,
                    x.StartY ?? slots[x.SlotNo].StartY, x.CosmeticId, hero.Name, movement, trait?.Kind, trait?.ImplementationKey,
                    trait?.Name, trait?.ImplementationKey == SkillKeys.ThDTuongCoc ? BachDangGiang.PublicDescription : trait?.Description,
                    trait?.Parameters.RootElement.Clone());
            }).ToArray(),
            lineup.Skills.OrderBy(x => x.SlotNo).Select(x => new FrozenSkill(x.SlotNo, x.TeamSkillId, skills[x.TeamSkillId].ImplementationKey,
                skills[x.TeamSkillId].MaxUses, skills[x.TeamSkillId].CooldownTurns ?? 0,
                skills[x.TeamSkillId].Name, skills[x.TeamSkillId].Description, skills[x.TeamSkillId].Parameters.RootElement.Clone())).ToArray(),
            lineup.Name);
    }

    // Không đổi màu. Chênh đúng 3 SP vẫn để Đỏ đi trước.
    public static Side FirstTurn(string mode, int redSp, int blackSp) =>
        mode is "ranked" or "custom" && redSp - blackSp > 3 ? Side.Black : Side.Red;

    // Start: Tạo các quân với ID riêng, xoay vị trí Black, lưu state version 0 và action start; không chạy gameplay skill.
    private bool Start(GameMatch match)
    {
        var now = clock.GetUtcNow();
        var rules = GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot);
        var state = new GameState { ArmyRulesVersion = rules.Config.TryGetProperty("armyRulesVersion", out var version) ? version.GetInt32() : 1, RulesetCode = rules.Code, ContentVersion = match.ContentVersion,
            PublicRiverStakes = rules.HeroTraitsEnabled, SkillTimingVersion = SkillTiming.Version(rules.Config) };
        foreach (var participant in match.Participants.OrderBy(x => x.Side))
        {
            var side = participant.Side == "red" ? Side.Red : Side.Black;
            var lineup = GameJson.Read<FrozenLineup>(participant.LineupSnapshot);
            foreach (var frozen in lineup.Pieces)
            {
                var start = side == Side.Red ? new BoardPoint(frozen.StartX, frozen.StartY) : new BoardPoint(8 - frozen.StartX, 9 - frozen.StartY);
                if (!Enum.TryParse<PieceClass>(frozen.ClassCode, true, out var pieceClass)) throw new ApiException(422, "UNSUPPORTED_CLASS", $"Unsupported class {frozen.ClassCode}.");
                var piece = new PieceState { PieceId = Guid.NewGuid(), HeroId = frozen.HeroId, Side = side, Class = pieceClass,
                    SetupPoints = frozen.SetupPoints, Position = start, StartPosition = start, HeroName = frozen.HeroName,
                    MovementImplementationKey = rules.HeroTraitsEnabled ? frozen.MovementImplementationKey : null,
                    TraitKind = rules.HeroTraitsEnabled ? frozen.TraitKind : null,
                    TraitImplementationKey = rules.HeroTraitsEnabled ? frozen.TraitImplementationKey : null,
                    TraitName = rules.HeroTraitsEnabled ? frozen.TraitName : null,
                    TraitDescription = rules.HeroTraitsEnabled ? frozen.TraitDescription : null,
                    TraitParameters = rules.HeroTraitsEnabled ? frozen.TraitParameters : null };
                if (piece.TraitImplementationKey == SkillKeys.QuangTrungSpecialMove)
                    piece.TraitState[SkillKeys.QuangTrungCooldownKey] = 1;
                state.Pieces.Add(piece);
            }
            state.SkillStates[side].AddRange(lineup.Skills.Select(x => new SkillState(x.SlotNo, x.SkillId, x.MaxUses, 0,
                x.ImplementationKey, x.Name, x.Description, x.Parameters, x.CooldownTurns)));
        }
        if (state.ArmyRulesVersion >= 2)
            state.SideToMove = FirstTurn(match.Mode,
                state.Pieces.Where(p => p.Side == Side.Red).Sum(p => p.SetupPoints),
                state.Pieces.Where(p => p.Side == Side.Black).Sum(p => p.SetupPoints));
        var engine = new XiangqiRulesEngine();
        if (rules.ActionLimitPolicy == "draw" && (engine.IsInCheck(state, Side.Red) || engine.IsInCheck(state, Side.Black) || (engine.GenerateLegalActions(state).Count == 0 && MatchCommandService.FindLegalSkillAction(state, engine, dispatcher) is null))) return false;
        TurnLifecycle.MarkTurnProcessed(state, state.SideToMove, state.TurnIndex);
        match.Status = "active"; match.StartedAt = now;
        var stateDoc = GameJson.Document(state);
        match.State = new MatchState { MatchId = match.Id, Version = 0, SideToMove = state.SideToMove == Side.Red ? "red" : "black", TurnIndex = 0, CountedActions = 0,
            TurnDeadlineAt = match.Participants.Any(MatchOpening.WantsCountdown) ? null : now.AddSeconds(rules.TurnSeconds),
            StateSchemaVersion = state.StateSchemaVersion, State = stateDoc, UpdatedAt = now };
        db.MatchActions.Add(new MatchAction { Id = Guid.NewGuid(), MatchId = match.Id, SequenceNo = 0, CommandId = Guid.NewGuid(), Kind = "start",
            RequestPayload = GameJson.Document(new { }), ResolvedEvents = GameJson.Document(new[] { new { type = "match.started" } }),
            StateAfter = GameJson.Document(state), StateSchemaVersion = state.StateSchemaVersion, ReceivedAt = now, CommittedAt = now });
        return true;
    }

    // ToDto chỉ trả đầy đủ đội của người xem. Khi cả hai xác nhận, đối thủ được xem các kỹ năng chỉ huy.
    private async Task<MatchSelectionDto> ToDto(GameMatch match, Guid viewer, CancellationToken ct)
    {
        var participants = match.Participants.OrderBy(x => x.Side).ToArray();
        var playerIds = participants.Where(x => x.PlayerId is not null).Select(x => x.PlayerId!.Value).ToArray();
        var playerProfiles = await profiles.ForPlayersAsync(playerIds, null, ct);
        var sides = new List<MatchSelectionSideDto>(participants.Length);
        foreach (var participant in participants)
        {
            var own = participant.PlayerId == viewer;
            var isBot = participant.ParticipantType == "bot";
            // Đội hình đã chọn cho trận này: đọc từ snapshot đã đóng băng, không phải mọi lineup đã lưu.
            var selected = own ? Selected(participant) : null;
            if (!own && match.Participants.All(x => x.ConfirmedAt is not null))
            {
                var revealed = Selected(participant);
                if (revealed is not null) selected = revealed with { Id = Guid.Empty, Name = "", TotalSp = 0, Entries = Array.Empty<MatchSelectedLineupEntryDto>() };
            }
            sides.Add(new MatchSelectionSideDto(participant.Side, participant.ConfirmedAt is not null, isBot,
                participant.PlayerId is not null && playerProfiles.TryGetValue(participant.PlayerId.Value, out var profile) ? profile : null,
                own ? participant.SourceLineupId : null, own ? participant.SourceLineupRevision : null, selected, own, BotConfiguration.Client(participant.BotConfig)));
        }
        return new(match.Id, match.Mode, match.Status, sides, match.RulesetId,
            match.CreatedAt.AddSeconds(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).SelectionSeconds), clock.GetUtcNow());
    }

    // Selected: Dựng đội hình đã chọn từ snapshot; bot không có đội hình riêng và chưa chọn thì trả null.
    private static MatchSelectedLineupDto? Selected(MatchParticipant participant)
    {
        if (participant.ParticipantType == "bot") return null;
        if (participant.LineupSnapshot.RootElement.ValueKind != JsonValueKind.Object ||
            !participant.LineupSnapshot.RootElement.TryGetProperty("pieces", out _)) return null;
        var frozen = GameJson.Read<FrozenLineup>(participant.LineupSnapshot);
        if (frozen.Pieces.Count == 0) return null;
        return new MatchSelectedLineupDto(frozen.LineupId, frozen.Name ?? "", frozen.TotalSp,
            frozen.Pieces.OrderBy(x => x.SlotNo).Select(x => new MatchSelectedLineupEntryDto(x.SlotNo, x.HeroId)).ToArray(),
            frozen.Skills.OrderBy(x => x.SlotNo).Select(x => new MatchSelectedLineupSkillDto(x.SlotNo, x.SkillId)).ToArray());
    }
}
