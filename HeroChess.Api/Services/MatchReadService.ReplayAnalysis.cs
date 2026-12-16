using System.Text.Json;
using System.Threading.RateLimiting;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Rules;
using HeroChess.Rules.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace HeroChess.Api.Services;

public sealed partial class MatchReadService
{
    private const int ReplayAnalysisPageSize = 6;
    private static readonly MemoryCache ReplayAnalysisCache = new(new MemoryCacheOptions { SizeLimit = 1024 });
    // ponytail: one replay request per instance at a time; live forecast retains its own worker budget.
    private static readonly ConcurrencyLimiter ReplayAnalysisLimiter = new(new ConcurrencyLimiterOptions { PermitLimit = 1 });

    public async Task<ReplayMoveAnalysis> AnalyseReplayAsync(Guid playerId, Guid matchId, int sequence,
        CommandSkillDispatcher dispatcher, CancellationToken ct)
    {
        using var request = TakeReplayRequest(playerId);
        var (match, participants) = await ReplayAnalysisMatchAsync(playerId, matchId, ct);
        var rows = await ReplayAnalysisRowsAsync(matchId, [sequence], ct);
        if (!rows.TryGetValue(sequence, out var action))
            throw new ApiException(404, "REPLAY_ACTION_NOT_FOUND", "The replay action was not found.");

        return await AnalyseReplayActionAsync(match, participants, action, rows, new BotEngine(dispatcher, clock), ct);
    }

    public async Task<ReplayAnalysisPage> AnalyseReplayPageAsync(Guid playerId, Guid matchId, int afterSequence, int limit,
        CommandSkillDispatcher dispatcher, CancellationToken ct)
    {
        using var request = TakeReplayRequest(playerId);
        var (match, participants) = await ReplayAnalysisMatchAsync(playerId, matchId, ct);
        limit = Math.Clamp(limit, 1, ReplayAnalysisPageSize);
        var sequences = await db.MatchActions.AsNoTracking()
            .Where(a => a.MatchId == matchId && a.SequenceNo > afterSequence &&
                (a.Kind == "move" || a.Kind == "hero_active" || a.Kind == "team_skill"))
            .OrderBy(a => a.SequenceNo).Select(a => a.SequenceNo).Take(limit + 1).ToListAsync(ct);
        if (sequences.Count == 0) return new([], null);

        var page = sequences.Take(limit).ToArray();
        var rows = await ReplayAnalysisRowsAsync(matchId, page, ct);
        var bot = new BotEngine(dispatcher, clock);
        var entries = new List<ReplayAnalysisEntry>(page.Length);
        foreach (var sequence in page)
        {
            ct.ThrowIfCancellationRequested();
            if (!rows.TryGetValue(sequence, out var action))
            {
                entries.Add(new(sequence, null, "REPLAY_ACTION_NOT_FOUND"));
                continue;
            }
            try { entries.Add(new(sequence, await AnalyseReplayActionAsync(match, participants, action, rows, bot, ct), null)); }
            catch (ApiException error) when (error.StatusCode == 422) { entries.Add(new(sequence, null, error.Code)); }
        }
        return new(entries, sequences.Count > limit ? page[^1] : null);
    }

    private static RateLimitLease TakeReplayRequest(Guid playerId)
    {
        var lease = ForecastRequests.AttemptAcquire(playerId);
        if (lease.IsAcquired) return lease;
        var retry = lease.TryGetMetadata(MetadataName.RetryAfter, out var duration)
            ? Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds)) : 60;
        lease.Dispose();
        throw TrafficLimits.Rejected("REPLAY_ANALYSIS_RATE_LIMITED", retry);
    }

    private static RateLimitLease TakeReplayWorker()
    {
        var lease = ReplayAnalysisLimiter.AttemptAcquire(1);
        if (lease.IsAcquired) return lease;
        lease.Dispose();
        throw TrafficLimits.Rejected("REPLAY_ANALYSIS_BUSY", 1);
    }

    private async Task<(GameMatch Match, List<MatchParticipant> Participants)> ReplayAnalysisMatchAsync(
        Guid playerId, Guid matchId, CancellationToken ct)
    {
        var match = await db.Matches.AsNoTracking().SingleOrDefaultAsync(m => m.Id == matchId, ct);
        var participants = await db.MatchParticipants.AsNoTracking().Where(p => p.MatchId == matchId).ToListAsync(ct);
        if (match is null || !participants.Any(p => p.PlayerId == playerId))
            throw new ApiException(404, "MATCH_NOT_FOUND", "The match was not found.");
        if (match.Status != "completed" || match.EndedAt is null)
            throw new ApiException(409, "REPLAY_ANALYSIS_NOT_AVAILABLE", "Analysis is available after the match ends.");
        return (match, participants);
    }

    private Task<Dictionary<int, MatchAction>> ReplayAnalysisRowsAsync(Guid matchId, IReadOnlyList<int> sequences, CancellationToken ct)
    {
        // Include the same bounded lookback the match bot uses, plus the actual action at each sequence.
        var wanted = sequences.SelectMany(sequence => Enumerable.Range(Math.Max(0, sequence - 16), Math.Min(sequence, 16) + 1))
            .Distinct().ToArray();
        return db.MatchActions.AsNoTracking().Where(a => a.MatchId == matchId && wanted.Contains(a.SequenceNo))
            .ToDictionaryAsync(a => a.SequenceNo, ct);
    }

    private async Task<ReplayMoveAnalysis> AnalyseReplayActionAsync(GameMatch match, List<MatchParticipant> participants,
        MatchAction played, Dictionary<int, MatchAction> rows, BotEngine bot, CancellationToken ct)
    {
        if (played.Kind is not ("move" or "hero_active" or "team_skill")) throw UnsupportedAction();
        var cacheKey = (match.Id, played.SequenceNo, BotEngine.ReplayAnalysisProfile);
        if (ReplayAnalysisCache.TryGetValue<ReplayMoveAnalysis>(cacheKey, out var cached)) return cached!;
        // Serialize misses for this move across API instances. A cache hit never needs the search worker.
        var version = BotEngine.ReplayAnalysisProfile;
        var sequence = played.SequenceNo;
        var lockKey = $"{match.Id:N}/{sequence}/{version}";
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        if (ReplayAnalysisCache.TryGetValue<ReplayMoveAnalysis>(cacheKey, out cached)) return cached!;
        var stored = await db.Database.SqlQuery<string>($"""
            SELECT analysis_data::text AS "Value" FROM hero_chess.match_action_analysis
            WHERE match_id={match.Id} AND sequence_no={sequence} AND engine_version={version}
            """).SingleOrDefaultAsync(ct);
        if (stored is not null)
        {
            var hit = JsonSerializer.Deserialize<ReplayMoveAnalysis>(stored, GameJson.Options)!;
            await transaction.CommitAsync(ct);
            return Remember(hit);
        }

        ReplayMoveAnalysis Remember(ReplayMoveAnalysis value) =>
            ReplayAnalysisCache.Set(cacheKey, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) });

        try
        {
            if (!rows.TryGetValue(played.SequenceNo - 1, out var preceding))
                throw new InvalidDataException("The preceding replay snapshot is missing.");
            var state = StateSchemaUpgrade.UpgradeToCurrent(GameJson.Read<GameState>(preceding.StateAfter));
            if (!BotEngine.Supports(state) || state.Result is not null || state.ForecastReview is not null ||
                played.ActorSide != (state.SideToMove == Side.Red ? "red" : "black"))
                throw new InvalidDataException("The replay position does not support analysis.");

            var payload = played.RequestPayload.RootElement;
            ReplayMoveAnalysis Note(string feedback) => new(new(null, [], false, [], false), null, 0, 0, false)
                { Feedback = feedback };
            if (played.Kind == "move")
            {
                var id = payload.GetProperty("pieceId").GetGuid();
                var after = GameJson.Read<GameState>(played.StateAfter);
                if (after.EndReason == "river_snare" || after.Pieces.Any(p => p.PieceId == id &&
                    p.Effects.Any(e => e.Code == FactionSkillHandler.Rooted && e.RemainingTurns > 0)))
                    return Remember(Note("hidden_trap"));
            }
            // Never expose real hidden trap targets, even in a completed participant replay.
            if (played.Kind == "team_skill")
            {
                var slot = payload.GetProperty("slot").GetInt32();
                if (state.SkillStates[state.SideToMove].Any(skill => skill.SlotNo == slot && MatchTurnRules.IsSupport(skill)))
                    return Remember(Note("support"));
                if (state.SkillStates[state.SideToMove].Any(skill => skill.SlotNo == slot && skill.ImplementationKey == FactionSkillHandler.Trap))
                    throw UnsupportedAction();
            }

            var rules = GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot);
            var lineups = participants.ToDictionary(p => p.Side == "red" ? Side.Red : Side.Black,
                p => GameJson.Read<FrozenLineup>(p.LineupSnapshot));
            var history = BotSearchHistory.FromActions(rows.Values.Where(row => row.SequenceNo <= preceding.SequenceNo).ToArray(),
                preceding.SequenceNo);
            foreach (var previous in history) previous.RiverSnares.Clear();
            using var lease = TakeReplayWorker();
            var analysis = bot.AnalyseReplayMove(state, ReplaySearchAction(played.Kind, payload), rules, lineups, ct, history);
            if (!analysis.BudgetExhausted && analysis.CompletedDepth >= 2 && analysis.ComparedOptions > 1)
            {
                var json = JsonSerializer.Serialize(analysis, GameJson.Options);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO hero_chess.match_action_analysis(match_id,sequence_no,engine_version,analysis_data)
                    VALUES ({match.Id},{sequence},{version},CAST({json} AS jsonb))
                    ON CONFLICT DO NOTHING
                    """, ct);
            }
            await transaction.CommitAsync(ct);
            return Remember(analysis);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            logger.LogWarning(error, "Invalid replay snapshot for match {MatchId} at sequence {Sequence}", match.Id, played.SequenceNo);
            throw new ApiException(422, "INVALID_REPLAY_ANALYSIS_SNAPSHOT", "The stored replay position cannot be analysed.");
        }
    }

    private static JsonElement ReplaySearchAction(string kind, JsonElement payload)
    {
        static object Point(JsonElement point) => new { x = point.GetProperty("x").GetInt32(), y = point.GetProperty("y").GetInt32() };

        if (kind == "move")
            return GameJson.Element(new { type = kind, pieceId = payload.GetProperty("pieceId").GetGuid(), to = Point(payload.GetProperty("to")) });

        // Rebuild the supported target fields for the rules engine. Never echo the raw client payload.
        var target = new Dictionary<string, object>();
        if (payload.TryGetProperty("target", out var raw) && raw.ValueKind == JsonValueKind.Object)
        {
            if (raw.TryGetProperty("pieceId", out var piece)) target["pieceId"] = piece.GetGuid();
            if (raw.TryGetProperty("position", out var position)) target["position"] = Point(position);
            if (raw.TryGetProperty("to", out var to)) target["to"] = Point(to);
        }
        return kind == "team_skill"
            ? GameJson.Element(new { type = kind, slot = payload.GetProperty("slot").GetInt32(), target })
            : GameJson.Element(new { type = kind, pieceId = payload.GetProperty("pieceId").GetGuid(),
                skillCode = payload.GetProperty("skillCode").GetString(), target });
    }

    private static ApiException UnsupportedAction() =>
        new(422, "REPLAY_ACTION_UNSUPPORTED", "This replay action cannot be analysed.");
}

public sealed record ReplayAnalysisEntry(int SequenceNo, ReplayMoveAnalysis? Analysis, string? ErrorCode);
public sealed record ReplayAnalysisPage(IReadOnlyList<ReplayAnalysisEntry> Entries, int? NextAfterSequence);
