// Vai trò file: Đường đọc state/legal actions có kiểm tra participant; không được tin matchId từ client là quyền truy cập.
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using System.Diagnostics;
using System.Threading.RateLimiting;

namespace HeroChess.Api.Services;

/// <summary>
/// Đọc snapshot/nước hợp lệ và tính forecast với kiểm quyền, projection, cache và giới hạn tài nguyên; không nhận bàn
/// cờ tùy ý từ client.
/// </summary>
public sealed partial class MatchReadService(AppDbContext db, TimeProvider clock, PlayerProfileService profiles, ILogger<MatchReadService> logger,
    HeroNameLookup heroNames)
{
    private static readonly MemoryCache ForecastCache = new(new MemoryCacheOptions { SizeLimit = 128 });
    private static readonly MatchLockRegistry ForecastLocks = new();
    private static readonly PartitionedRateLimiter<Guid> ForecastRequests = PartitionedRateLimiter.Create<Guid, Guid>(playerId =>
        RateLimitPartition.GetFixedWindowLimiter(playerId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        }));
    private static readonly ConcurrencyLimiter ForecastLimiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 1, QueueLimit = 4, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    public async Task<ReplayMoveAnalysis> AnalyseReplayAsync(Guid playerId, Guid matchId, int sequence,
        CommandSkillDispatcher dispatcher, CancellationToken ct)
    {
        using var requestLease = ForecastRequests.AttemptAcquire(playerId);
        if (!requestLease.IsAcquired) throw TrafficLimits.Rejected("REPLAY_ANALYSIS_RATE_LIMITED", 60);
        var match = await db.Matches.AsNoTracking().SingleOrDefaultAsync(m => m.Id == matchId, ct);
        var participants = await db.MatchParticipants.AsNoTracking().Where(p => p.MatchId == matchId).ToListAsync(ct);
        if (match is null || !participants.Any(p => p.PlayerId == playerId))
            throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        if (match.Status != "completed" || match.EndedAt is null)
            throw new ApiException(409, "REPLAY_ANALYSIS_NOT_AVAILABLE", "Analysis is available after the match ends.");

        var cacheKey = ("replay-analysis", playerId, matchId, sequence, BotEngine.ReplayAnalysisProfile);
        if (ForecastCache.TryGetValue<ReplayMoveAnalysis>(cacheKey, out var cachedAnalysis)) return cachedAnalysis!;
        var actions = await db.MatchActions.AsNoTracking()
            .Where(a => a.MatchId == matchId && (a.SequenceNo == sequence || a.SequenceNo == sequence - 1))
            .OrderBy(a => a.SequenceNo).ToListAsync(ct);
        var played = actions.SingleOrDefault(a => a.SequenceNo == sequence)
            ?? throw new ApiException(404, "REPLAY_ACTION_NOT_FOUND", "The replay action was not found.");
        // Only expose stored payloads for piece moves and active hero movement.
        if (played.Kind is not ("move" or "hero_active"))
            throw new ApiException(422, "REPLAY_ACTION_UNSUPPORTED", "This replay action cannot be analysed.");

        using var lease = ForecastLimiter.AttemptAcquire(1);
        if (!lease.IsAcquired) throw TrafficLimits.Rejected("REPLAY_ANALYSIS_BUSY", 1);
        try
        {
            if (actions.Count != 2) throw new InvalidDataException("The preceding replay snapshot is missing.");
            var state = StateSchemaUpgrade.UpgradeToCurrent(GameJson.Read<GameState>(actions[0].StateAfter));
            if (!BotEngine.Supports(state) || state.Result is not null || state.ForecastReview is not null ||
                played.ActorSide != (state.SideToMove == Side.Red ? "red" : "black"))
                throw new InvalidDataException("The replay position does not support analysis.");

            var rules = GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot);
            var lineups = participants.ToDictionary(p => p.Side == "red" ? Side.Red : Side.Black,
                p => GameJson.Read<FrozenLineup>(p.LineupSnapshot));
            var payload = played.RequestPayload.RootElement;
            var pieceId = payload.GetProperty("pieceId").GetGuid();
            var isHeroMove = played.Kind == "hero_active";
            if (isHeroMove && !payload.GetProperty("skillCode").ValueEquals(SkillKeys.QuangTrungSpecialMove))
                throw new ApiException(422, "REPLAY_ACTION_UNSUPPORTED", "This replay action cannot be analysed.");
            var destination = (isHeroMove ? payload.GetProperty("target") : payload).GetProperty("to");
            // Rebuild from the fields required by the rules engine, discarding arbitrary client payload fields.
            var to = new { x = destination.GetProperty("x").GetInt32(), y = destination.GetProperty("y").GetInt32() };
            var action = isHeroMove
                ? GameJson.Element(new { type = played.Kind, pieceId, skillCode = SkillKeys.QuangTrungSpecialMove, target = new { to } })
                : GameJson.Element(new { type = played.Kind, pieceId, to });
            var analysis = new BotEngine(dispatcher, clock).AnalyseReplayMove(state, action, rules, lineups, ct);
            ForecastCache.Set(cacheKey, analysis, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2) });
            return analysis;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            logger.LogWarning(error, "Invalid replay snapshot for match {MatchId} at sequence {Sequence}", matchId, sequence);
            throw new ApiException(422, "INVALID_REPLAY_ANALYSIS_SNAPSHOT", "The stored replay position cannot be analysed.");
        }
    }

    // ForecastAsync: Xác thực lần kích hoạt Lam Sơn, gom request trùng, giới hạn tài nguyên và cache kết quả; không cho client gửi bàn cờ tự chọn để phân tích.
    public async Task<object> ForecastAsync(Guid playerId, Guid matchId, int version, CommandSkillDispatcher dispatcher, CancellationToken ct)
    {
        if (version < 1) throw new ApiException(400, "INVALID_FORECAST_VERSION", "A positive activation sequence is required.");
        using var requestLease = ForecastRequests.AttemptAcquire(playerId);
        if (!requestLease.IsAcquired) throw TrafficLimits.Rejected("FORECAST_RATE_LIMITED",
            requestLease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)) : 60);
        var actionId = await ValidateForecastAsync(playerId, matchId, version, ct);
        var key = (playerId, matchId, version);
        if (ForecastCache.TryGetValue<JsonElement>(key, out var cached))
        {
            BotTelemetry.Forecasts.Add(1, new KeyValuePair<string, object?>("outcome", "cache_hit"));
            return cached;
        }
        // Reuse bounded striped gates to coalesce retries without holding the match's command lock.
        var gate = ForecastLocks.For(matchId);
        var waitingAt = Stopwatch.GetTimestamp();
        await gate.WaitAsync(ct);
        try
        {
            await ValidateForecastAsync(playerId, matchId, version, ct);
            if (ForecastCache.TryGetValue<JsonElement>(key, out cached))
            {
                BotTelemetry.Forecasts.Add(1, new KeyValuePair<string, object?>("outcome", "cache_hit"));
                return cached;
            }
            using var lease = await ForecastLimiter.AcquireAsync(1, ct);
            if (!lease.IsAcquired) throw TrafficLimits.Rejected("FORECAST_BUSY", 1);
            BotTelemetry.ForecastWait.Record(Stopwatch.GetElapsedTime(waitingAt).TotalSeconds);
            var action = await db.MatchActions.AsNoTracking().SingleAsync(a => a.Id == actionId, ct);
            var match = await db.Matches.AsNoTracking().SingleAsync(m => m.Id == matchId, ct);
            var participants = await db.MatchParticipants.AsNoTracking().Where(p => p.MatchId == matchId).ToListAsync(ct);
            JsonElement result;
            try
            {
                var lineups = participants.ToDictionary(p => p.Side == "red" ? Side.Red : Side.Black,
                    p => GameJson.Read<FrozenLineup>(p.LineupSnapshot));
                var state = StateSchemaUpgrade.UpgradeToCurrent(GameJson.Read<GameState>(action.StateAfter));
                var actor = participants.Single(p => p.PlayerId == playerId);
                var side = actor.Side == "red" ? Side.Red : Side.Black;
                var rules = GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot);
                if (state.ForecastReview is not null)
                    state = MatchTurnRules.AfterAction(MatchTurnRules.CompleteForecastReview(state), rules, dispatcher).State;
                var searchAt = Stopwatch.GetTimestamp();
                var assisted = MatchTurnRules.SupportRemaining(state, side) > 0;
                var history = assisted ? [] : await BotSearchHistory.LoadAsync(db, matchId, version, ct);
                object prediction;
                try
                {
                    var engine = new BotEngine(dispatcher, clock);
                    prediction = assisted
                        ? engine.Advice(state, rules, lineups, ct)
                        : engine.Forecast(state, rules, lineups, ct, side, history);
                }
                finally { BotTelemetry.ForecastSearch.Record(Stopwatch.GetElapsedTime(searchAt).TotalSeconds); }
                result = GameJson.Element(new { version, prediction });
            }
            catch (TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                BotTelemetry.Forecasts.Add(1, new KeyValuePair<string, object?>("outcome", "timeout"));
                throw new ApiException(503, "FORECAST_TIMEOUT", "The forecast could not complete in time. Retry or finish reviewing the turn.");
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or NullReferenceException)
            {
                logger.LogWarning(error, "Invalid forecast snapshot for match {MatchId} activation {Version}", matchId, version);
                throw new ApiException(422, "INVALID_FORECAST_SNAPSHOT", "The stored forecast position cannot be analysed.");
            }
            ct.ThrowIfCancellationRequested();
            // An Undo may have committed while this request waited or calculated.
            await ValidateForecastAsync(playerId, matchId, version, ct);
            ForecastCache.Set(key, result, new MemoryCacheEntryOptions
            {
                Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2)
            });
            BotTelemetry.Forecasts.Add(1, new KeyValuePair<string, object?>("outcome", "computed"));
            return result;
        }
        finally { gate.Release(); }
    }

    // ValidateForecastAsync: Kiểm action Lam Sơn thuộc actor và còn trên nhánh hiện hành sau Undo; gọi lại trước/sau search để bắt thay đổi khi đang đợi.
    private async Task<Guid> ValidateForecastAsync(Guid playerId, Guid matchId, int version, CancellationToken ct)
    {
        var actor = await db.MatchParticipants.AsNoTracking().SingleOrDefaultAsync(p => p.MatchId == matchId && p.PlayerId == playerId, ct)
            ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        var live = await db.MatchStates.AsNoTracking().Where(s => s.MatchId == matchId && s.Version == version)
            .Select(s => s.State).SingleOrDefaultAsync(ct);
        var side = actor.Side == "red" ? Side.Red : Side.Black;
        if (live != null)
        {
            var current = GameJson.Read<GameState>(live);
            if (current.SideToMove == side && current.Result is null && MatchTurnRules.SupportRemaining(current, side) > 0 &&
                await db.Matches.AnyAsync(m => m.Id == matchId && m.Status == "active", ct))
                return await db.MatchActions.Where(a => a.MatchId == matchId && a.SequenceNo == version).Select(a => (Guid?)a.Id)
                    .SingleOrDefaultAsync(ct) ?? throw ForecastNotFound();
        }
        var action = await db.MatchActions.AsNoTracking().Where(a => a.MatchId == matchId && a.SequenceNo == version &&
            a.Kind == "team_skill" && a.ActorSide == actor.Side).Select(a => new { a.Id, a.ResolvedEvents }).SingleOrDefaultAsync(ct);
        if (action is null || action.ResolvedEvents.RootElement.ValueKind != JsonValueKind.Array ||
            !action.ResolvedEvents.RootElement.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object &&
            e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "team_skill.activated" &&
            e.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == FactionSkillHandler.Forecast &&
            !(e.TryGetProperty("support", out var support) && support.ValueKind == JsonValueKind.True)))
            throw ForecastNotFound();

        var head = await db.MatchStates.AsNoTracking().Where(s => s.MatchId == matchId).Select(s => (int?)s.Version).SingleOrDefaultAsync(ct);
        if (head is null || head < version) throw ForecastNotFound();
        // Only Undo entries can jump over the activation; ordinary moves need no per-action reads.
        var undos = await db.MatchActions.AsNoTracking().Where(a => a.MatchId == matchId && a.Kind == "undo" &&
            a.SequenceNo > version && a.SequenceNo <= head).OrderByDescending(a => a.SequenceNo)
            .Select(a => new { a.SequenceNo, a.ResolvedEvents }).Take(257).ToListAsync(ct);
        // shortcut: cap lineage work at 256 Undo entries; page this indexed query if real matches exceed that ceiling.
        if (undos.Count > 256) throw new ApiException(422, "FORECAST_HISTORY_TOO_LONG", "The forecast history is too long to validate.");
        foreach (var undo in undos)
        {
            if (undo.SequenceNo > head) continue;
            var entry = undo.ResolvedEvents.RootElement.ValueKind == JsonValueKind.Array
                ? undo.ResolvedEvents.RootElement.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object &&
                    e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "match.undone")
                : default;
            if (entry.ValueKind == JsonValueKind.Undefined || !entry.TryGetProperty("targetSequence", out var target) ||
                target.ValueKind != JsonValueKind.Number || !target.TryGetInt32(out var sequence) || sequence < 0 || sequence >= undo.SequenceNo)
                throw new ApiException(422, "INVALID_FORECAST_HISTORY", "The stored Undo history is invalid.");
            head = sequence;
            if (head < version) throw ForecastNotFound();
        }
        return action.Id;

        // Tạo lỗi 404 thống nhất khi lần kích hoạt Lam Sơn không tồn tại, sai quyền hoặc không còn thuộc nhánh hiện hành.
        static ApiException ForecastNotFound() => new(404, "FORECAST_NOT_FOUND", "No valid forecast activation exists on this match branch.");
    }
    // StateAsync: Authorize rồi đọc match/state hiện tại, báo chưa start nếu chưa có bàn cờ.
    public async Task<MatchStateDto> StateAsync(Guid playerId, Guid matchId, CancellationToken ct)
    {
        var startedAt = Stopwatch.GetTimestamp();
        var result = await (from participant in db.MatchParticipants.AsNoTracking()
            join match in db.Matches.AsNoTracking() on participant.MatchId equals match.Id
            join state in db.MatchStates.AsNoTracking() on match.Id equals state.MatchId into states
            from state in states.DefaultIfEmpty()
            where participant.MatchId == matchId && participant.PlayerId == playerId
            select new { match.Id, match.Mode, match.Status, match.SettledAt, State = state, participant.Side }).SingleOrDefaultAsync(ct)
            ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        if (result.State is null) throw new ApiException(409, "MATCH_NOT_STARTED", "The match has not started.");
        var queryMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        var row = result.State;
        var participants = await db.MatchParticipants.AsNoTracking().Where(x => x.MatchId == matchId).OrderBy(x => x.Side).ToListAsync(ct);
        var sides = await BuildSidesAsync(participants, playerId, ct);
        var names = await heroNames.MissingAsync(db, [row.State.RootElement], ct);
        var dto = new MatchStateDto(result.Id, result.Mode, result.Status, row.Version, row.SideToMove, row.TurnIndex,
            row.CountedActions, row.TurnDeadlineAt, clock.GetUtcNow(), row.StateSchemaVersion,
            MatchStateProjection.State(row.State.RootElement, result.Side == "red" ? Side.Red : Side.Black, names), result.SettledAt,
            sides, sides.FirstOrDefault(x => x.IsBot)?.Bot, MatchOpening.StartsAt(participants, row.Version));
        logger.LogDebug("match.state timing match={MatchId} version={Version} queryMs={QueryMs:F1} totalMs={TotalMs:F1}",
            matchId, row.Version, queryMs, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return dto;
    }

    // LegalAsync: Sinh nước hợp lệ từ snapshot server bằng Rules chung; không ghi state.
    public async Task<IReadOnlyList<LegalMoveDto>> LegalAsync(Guid playerId, Guid matchId, CancellationToken ct)
    {
        await Authorize(playerId, matchId, ct);
        var row = await db.MatchStates.AsNoTracking().SingleOrDefaultAsync(x => x.MatchId == matchId, ct)
            ?? throw new ApiException(409, "MATCH_NOT_STARTED", "The match has not started.");
        var state = GameJson.Read<GameState>(row.State);
        // Phase 3.4: v3 → v4 state schema upgrade. Idempotent. Ensures GenerateLegalActions works with v3 state.
        state = StateSchemaUpgrade.UpgradeToCurrent(state);
        if (state.ForecastReview is not null) return [];
        return new XiangqiRulesEngine().GenerateLegalActions(state).Select(x => new LegalMoveDto(x.PieceId, x.From.X, x.From.Y, x.To.X, x.To.Y, x.CapturedPieceId)).ToArray();
    }

    // HeroActionsAsync: Sinh đích active Quang Trung khi caller là bên tới lượt và không review; endpoint chỉ đọc, không thực hiện hành động.
    public async Task<IReadOnlyList<LegalMoveDto>> HeroActionsAsync(Guid playerId, Guid matchId, Guid pieceId, CancellationToken ct)
    {
        var side = await db.MatchParticipants.AsNoTracking().Where(x => x.MatchId == matchId && x.PlayerId == playerId)
            .Select(x => x.Side).SingleOrDefaultAsync(ct) ?? throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        var row = await db.MatchStates.AsNoTracking().SingleOrDefaultAsync(x => x.MatchId == matchId, ct);
        if (row is null || row.SideToMove != side) return [];
        var state = StateSchemaUpgrade.UpgradeToCurrent(GameJson.Read<GameState>(row.State));
        if (state.ForecastReview is not null) return [];
        if (MatchTurnRules.MoveOnly(state) || !state.PublicRiverStakes) return [];
        return new XiangqiRulesEngine().GenerateQuangTrungSpecialMoves(state, pieceId)
            .Select(x => new LegalMoveDto(x.PieceId, x.From.X, x.From.Y, x.To.X, x.To.Y, x.CapturedPieceId)).ToArray();
    }

    // Authorize: Chỉ cho player có participant trong trận đi tiếp.
    public async Task Authorize(Guid playerId, Guid matchId, CancellationToken ct)
    {
        if (!await db.MatchParticipants.AsNoTracking().AnyAsync(x => x.MatchId == matchId && x.PlayerId == playerId, ct))
            throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
    }

    // SidesAsync: Hồ sơ người chơi của cả hai phe; phe bot chỉ có isBot.
    public async Task<IReadOnlyList<MatchSidePlayerDto>> SidesAsync(Guid matchId, Guid viewerId, CancellationToken ct)
    {
        var participants = await db.MatchParticipants.AsNoTracking().Where(x => x.MatchId == matchId).OrderBy(x => x.Side).ToListAsync(ct);
        return await BuildSidesAsync(participants, viewerId, ct);
    }

    private async Task<IReadOnlyList<MatchSidePlayerDto>> BuildSidesAsync(
        IReadOnlyList<MatchParticipant> participants, Guid viewerId, CancellationToken ct)
    {
        var playerIds = participants.Where(x => x.PlayerId is not null).Select(x => x.PlayerId!.Value).ToArray();
        var playerProfiles = await profiles.ForPlayersAsync(playerIds, null, ct);
        return participants.Select(x => new MatchSidePlayerDto(x.Side, x.ParticipantType == "bot",
            x.PlayerId is not null && playerProfiles.TryGetValue(x.PlayerId.Value, out var profile) ? profile : null,
            x.PlayerId == viewerId, BotConfiguration.Client(x.BotConfig))).ToArray();
    }

    // ToDto: Gộp metadata trận, state, deadline và giờ server thành DTO đồng bộ client.
    public static MatchStateDto ToDto(GameMatch match, MatchState state, DateTimeOffset now, Side viewer) =>
        new(match.Id, match.Mode, match.Status, state.Version, state.SideToMove, state.TurnIndex, state.CountedActions,
            state.TurnDeadlineAt, now, state.StateSchemaVersion, MatchStateProjection.State(state.State.RootElement, viewer), match.SettledAt,
            Bot: BotConfiguration.Client(match.Participants.FirstOrDefault(p => p.ParticipantType == "bot")?.BotConfig),
            OpeningStartsAt: MatchOpening.StartsAt(match.Participants, state.Version));
}
