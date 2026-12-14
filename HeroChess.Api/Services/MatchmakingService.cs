// Vai trò file: Singleton giữ ticket/reservation trong RAM; khi ghép được thì lưu trận và participant vào PostgreSQL.
using System.Collections.Concurrent;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HeroChess.Api.Services;

/// <summary>
/// Quản lý ticket và trạng thái bận trong process, ghép Ranked hoặc tạo Bot/Custom rồi lưu trận cùng participant và
/// chính sách frozen.
/// </summary>
public sealed partial class MatchmakingService(IServiceScopeFactory scopes, IOptions<MatchmakingOptions> options,
    IOptions<MatchRuntimeOptions> runtime, CatalogVersionService catalogVersions, RatingPolicy ratings, RewardPolicy rewards)
{
    private const string PlayerBusyMessage = "Mỗi tài khoản chỉ được tham gia một phòng, lượt ghép hoặc trận đấu tại một thời điểm. Hãy quay lại phiên đang chơi hoặc kết thúc phòng/trận hiện tại trước khi ghép trận mới.";
    // Ticket: Ticket ghép trận mutable trong RAM; khác GameMatch đã lưu DB.
    private sealed record Ticket(Guid Id, Guid PlayerId, string Mode, int Elo, DateTimeOffset CreatedAt, BotConfiguration Bot, Guid RulesetId, int EloWindow, DateTimeOffset ExpiresAt)
    {
        public string Status { get; set; } = "waiting";
        public Guid? MatchId { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Ticket> _tickets = new();
    private readonly Dictionary<Guid, Guid> _playerTickets = new();
    private readonly ConcurrentDictionary<Guid, Guid> _reservations = new();
    // ponytail: Serialize room and ticket admission on this API instance. Revisit if admission latency or replica count grows.
    private readonly SemaphoreSlim _admission = new(1, 1);

    // CreateAsync: Chặn player bận; ghép ranked trong cửa sổ Elo hoặc tạo bot match, rồi trả ticket.
    public async Task<MatchmakingTicketDto> CreateAsync(Guid playerId, string? mode, CancellationToken cancellationToken, string? difficulty = null)
    {
        mode = mode?.Trim().ToLowerInvariant();
        if (mode is not ("ranked" or "bot")) throw new ApiException(400, "INVALID_MODE", "Mode must be ranked or bot.");
        var botConfig = BotConfiguration.ForRequest(mode, difficulty);
        if (mode == "bot" && botConfig.Difficulty is { } level && runtime.Value.UpgradedBotDifficulties.Contains(level))
            botConfig = BotConfiguration.Upgraded(level);
        await ReleaseFinishedReservationAsync(playerId, cancellationToken);

        await _admission.WaitAsync(cancellationToken);
        try { return await CreateTicketAsync(playerId, mode, botConfig, cancellationToken); }
        finally { _admission.Release(); }
    }

    // CreateTicketAsync: Kiểm tra tài khoản bận, giữ reservation và ghép ticket trong cửa sổ Elo; ghép xong mới lưu match/participant.
    private async Task<MatchmakingTicketDto> CreateTicketAsync(Guid playerId, string mode, BotConfiguration botConfig, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var busy = await db.MatchParticipants.AsNoTracking().AnyAsync(p => p.PlayerId == playerId &&
            db.Matches.Any(m => m.Id == p.MatchId && (m.Status == "selecting" || m.Status == "active")), cancellationToken);
        if (busy || _reservations.ContainsKey(playerId) || await db.CustomRoomMembers.AnyAsync(x => x.PlayerId == playerId, cancellationToken))
            throw new ApiException(409, "PLAYER_BUSY", PlayerBusyMessage);
        var currentRuleset = await db.Rulesets.AsNoTracking().SingleAsync(x => x.IsActive, cancellationToken);
        var release = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == currentRuleset.Id && x.Status == "published", cancellationToken);
        var policy = release is null ? null : GameJson.Read<GameplayConfiguration>(release.RuntimeConfig);
        ExpireTickets(currentRuleset.Id, DateTimeOffset.UtcNow);
        await RequireValidLineupAsync(db, playerId, cancellationToken);
        var elo = await db.Ratings.AsNoTracking().Where(x => x.PlayerId == playerId).Select(x => x.Elo).SingleAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var window = policy?.EloWindow ?? options.Value.EloWindow;
        bool Eligible(Ticket x) => x.Mode == "ranked" && x.Status == "waiting" && x.RulesetId == currentRuleset.Id
            && x.ExpiresAt > now && Math.Abs((long)x.Elo - elo) <= Math.Min(x.EloWindow, window);
        bool hasChoice;
        lock (_gate) hasChoice = mode == "ranked" && _tickets.Values.Where(Eligible).Skip(1).Any();
        var repeats = hasChoice ? await RankedFairPlay.RepeatOpponentsAsync(db, playerId, now, cancellationToken) : [];
        Ticket ticket;
        Ticket? opponent = null;
        lock (_gate)
        {
            if (_playerTickets.ContainsKey(playerId) || !_reservations.TryAdd(playerId, Guid.Empty))
                throw new ApiException(409, "PLAYER_BUSY", PlayerBusyMessage);
            ticket = new(Guid.NewGuid(), playerId, mode, elo, DateTimeOffset.UtcNow, botConfig, currentRuleset.Id, policy?.EloWindow ?? options.Value.EloWindow, DateTimeOffset.UtcNow.AddSeconds(policy?.QueueSeconds ?? 120));
            _tickets[ticket.Id] = ticket;
            _playerTickets[playerId] = ticket.Id;
            _reservations[playerId] = ticket.Id;
            if (mode == "ranked")
                opponent = _tickets.Values.Where(x => x.Id != ticket.Id && Eligible(x) && x.ExpiresAt > DateTimeOffset.UtcNow)
                    .OrderBy(x => repeats.Contains(x.PlayerId)).ThenBy(x => x.CreatedAt).FirstOrDefault();
            if (mode == "bot") ticket.Status = "matching";
            if (opponent is not null) { ticket.Status = "matching"; opponent.Status = "matching"; }
        }

        try
        {
            if (mode == "bot")
            {
                var matchId = await CreateMatchAsync(db, ticket, null, cancellationToken);
                MarkMatched(ticket, null, matchId);
            }
            else if (opponent is not null)
            {
                var matchId = await CreateMatchAsync(db, opponent, ticket, cancellationToken);
                MarkMatched(opponent, ticket, matchId);
            }
        }
        catch
        {
            Remove(ticket);
            if (opponent is not null) Remove(opponent);
            throw;
        }
        return ToDto(ticket);
    }

    /// <summary>Hủy vé hết hạn hoặc thuộc release cũ; không đụng selecting/active đã tạo.</summary>
    public async Task SweepTicketsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rulesetId = await db.Rulesets.AsNoTracking().Where(x => x.IsActive).Select(x => x.Id).SingleAsync(ct);
        ExpireTickets(rulesetId, DateTimeOffset.UtcNow);
    }

    private void ExpireTickets(Guid rulesetId, DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach (var ticket in _tickets.Values.Where(x => x.Status == "waiting" && (x.RulesetId != rulesetId || x.ExpiresAt <= now)))
            {
                ticket.Status = ticket.RulesetId != rulesetId ? "release_changed" : "expired";
                _playerTickets.Remove(ticket.PlayerId); _reservations.TryRemove(ticket.PlayerId, out _);
            }
        }
    }

    // Get: Chỉ cho chủ ticket xem trạng thái ghép trận.
    public MatchmakingTicketDto Get(Guid playerId, Guid ticketId)
    {
        lock (_gate)
        {
            if (!_tickets.TryGetValue(ticketId, out var ticket) || ticket.PlayerId != playerId)
                throw new ApiException(404, "TICKET_NOT_FOUND", "The matchmaking ticket was not found.");
            return ToDto(ticket);
        }
    }

    // Cancel: Hủy ticket còn waiting; đã thành trận thì dùng cancel selection.
    public void Cancel(Guid playerId, Guid ticketId)
    {
        lock (_gate)
        {
            if (!_tickets.TryGetValue(ticketId, out var ticket) || ticket.PlayerId != playerId)
                throw new ApiException(404, "TICKET_NOT_FOUND", "The matchmaking ticket was not found.");
            if (ticket.Status != "waiting") throw new ApiException(409, "TICKET_ALREADY_MATCHED", "A matched ticket can no longer be cancelled.");
            ticket.Status = "cancelled";
            _playerTickets.Remove(playerId);
            _reservations.TryRemove(playerId, out _);
        }
    }

    // Release: Bỏ reservation của player sau settlement để có thể queue tiếp.
    public void Release(Guid playerId, Guid matchId) => _reservations.TryRemove(new KeyValuePair<Guid, Guid>(playerId, matchId));

    // ReleaseFinishedReservationAsync: Dọn reservation còn sót khi trận đã terminal để player có thể vào hàng hoặc phòng mới.
    private async Task ReleaseFinishedReservationAsync(Guid playerId, CancellationToken ct)
    {
        if (!_reservations.TryGetValue(playerId, out var matchId) || matchId == Guid.Empty) return;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var match = await db.Matches.Where(x => x.Id == matchId && (x.Status == "completed" || x.Status == "cancelled"))
            .Select(x => new { x.SettledAt }).SingleOrDefaultAsync(ct);
        if (match is null) return;

        // The client can receive match.ended before settlement has committed the new Elo.
        if (match.SettledAt is null)
        {
            var gate = scope.ServiceProvider.GetRequiredService<MatchLockRegistry>().For(matchId);
            await gate.WaitAsync(ct);
            try { await scope.ServiceProvider.GetRequiredService<SettlementService>().SettleAsync(matchId, ct); }
            finally { gate.Release(); }
        }
        Release(playerId, matchId);
    }

    // CreateMatchAsync: Tạo selecting match, frozen ruleset/reward/rating và hai participant; bot không có player account.
    // waiting là người đã đứng trong hàng; joining là người tới sau. Bot thì joining null và người chơi luôn đỏ.
    private async Task<Guid> CreateMatchAsync(AppDbContext db, Ticket waiting, Ticket? joining, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var red = waiting;
        var black = joining;
        if (joining is not null)
        {
            var waitingScore = await RecentColorScore(db, waiting.PlayerId, ct);
            var joiningScore = await RecentColorScore(db, joining.PlayerId, ct);
            // Điểm cao hơn nghĩa là vừa cầm đỏ nhiều hơn. Người đó nhận đen; hòa thì người đã chờ vẫn là đỏ.
            if (waitingScore > joiningScore) { red = joining; black = waiting; }
        }
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('hero_chess_release_publish'))", ct);
        if (!await db.Rulesets.AnyAsync(x => x.Id == waiting.RulesetId && x.IsActive, ct))
            throw new ApiException(409, "RELEASE_CHANGED", "The rules changed. Reload your armies and queue again.");
        var humans = black is null ? new[] { red.PlayerId } : new[] { red.PlayerId, black.PlayerId };
        var match = await NewMatchAsync(db, joining is null ? "bot" : "ranked", ct, humans);
        var redElo = red.Elo;
        match.Participants.Add(new MatchParticipant { MatchId = match.Id, Side = "red", PlayerId = red.PlayerId, ParticipantType = "human", EloBefore = redElo });
        if (black is null)
            match.Participants.Add(new MatchParticipant { MatchId = match.Id, Side = "black", ParticipantType = "bot",
                BotConfig = waiting.Bot == BotConfiguration.Legacy ? GameJson.Document(new { strategy = "capture_sp_v1" }) : GameJson.Document(waiting.Bot),
                EloBefore = waiting.Bot == BotConfiguration.Legacy ? 1000 : null });
        else
            match.Participants.Add(new MatchParticipant { MatchId = match.Id, Side = "black", PlayerId = black.PlayerId, ParticipantType = "human", EloBefore = black.Elo });
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return match.Id;
    }

    /// <summary>
    /// Yêu cầu player có ít nhất một đội hình hợp lệ theo catalog/quyền sở hữu hiện tại trước khi giữ ticket hoặc tạo trận.
    /// </summary>
    private async Task RequireValidLineupAsync(AppDbContext db, Guid playerId, CancellationToken ct)
    {
        var lineups = await db.Lineups.AsNoTracking().Include(x => x.Entries).Include(x => x.Skills)
            .Where(x => !x.IsDraft && x.PlayerId == playerId && db.Rulesets.Any(r => r.Id == x.RulesetId && r.IsActive))
            .OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        var validator = new LineupValidator(db, runtime);
        // ponytail: Kiểm lần lượt và dừng ở đội hợp lệ đầu tiên; gom truy vấn catalog nếu đo tải thấy admission chậm.
        foreach (var lineup in lineups)
        {
            LineupValidator.UpgradeSoldiers(lineup);
            var input = new SaveLineupRequest(lineup.Name, lineup.RulesetId,
                lineup.Entries.Select(x => new LineupEntryInput(x.SlotNo, x.HeroId, x.CosmeticId, x.StartX, x.StartY)).ToArray(),
                lineup.Skills.Select(x => new LineupSkillInput(x.SlotNo, x.TeamSkillId)).ToArray(), lineup.Revision);
            if ((await validator.ValidateAsync(playerId, input, ct)).Errors.Count == 0) return;
        }
        throw new ApiException(422, "VALID_LINEUP_REQUIRED",
            "Người chơi cần có ít nhất một đội hình hợp lệ trước khi tạo trận. Hãy tạo hoặc sửa đội hình rồi thử lại.",
            new { playerId });
    }

    // NewMatchAsync: Kiểm lại đội hình của mọi người chơi rồi tạo selecting match với rule/policy frozen; dùng chung cho Ranked/Bot/Custom/rematch.
    private async Task<GameMatch> NewMatchAsync(AppDbContext db, string mode, CancellationToken ct, IReadOnlyList<Guid> playerIds)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('hero_chess_release_publish'))", ct);
        foreach (var playerId in playerIds) await RequireValidLineupAsync(db, playerId, ct);
        var ruleset = await db.Rulesets.AsNoTracking().SingleAsync(x => x.IsActive, ct);
        var release = await db.GameReleases.AsNoTracking().SingleOrDefaultAsync(x => x.RulesetId == ruleset.Id && x.Status == "published", ct);
        var configuration = release is null ? null : GameJson.Read<GameplayConfiguration>(release.RuntimeConfig);
        var contentVersion = release is null ? await catalogVersions.ComputeAsync(db, ct, runtime.Value.HeroTraitsEnabled) : release.Version;
        return new GameMatch
        {
            Id = Guid.NewGuid(), Mode = mode, Status = "selecting", RulesetId = ruleset.Id,
            RulesetSnapshot = GameJson.Document(new RulesetSnapshot(ruleset.Code, ruleset.SetupBudget, ruleset.TurnSeconds, ruleset.ActionLimit,
                LineupValidator.CurrentConfig(ruleset.Config.RootElement), ratings.Version, rewards.Version, configuration?.EloKFactor ?? runtime.Value.EloKFactor,
                configuration?.WinnerCoinReward ?? runtime.Value.WinnerCoinReward, configuration?.DrawCoinReward ?? runtime.Value.DrawCoinReward, runtime.Value.HeroTraitsEnabled,
                release is null ? "remaining_sp" : "draw", configuration?.SelectionSeconds ?? runtime.Value.SelectionSeconds)), ContentVersion = contentVersion, CreatedAt = DateTimeOffset.UtcNow
        };
    }

    // RecentColorScore: Tám ván xếp hạng đã bắt đầu, ván mới nặng hơn. Dương nghĩa là vừa cầm đỏ nhiều hơn.
    private static async Task<int> RecentColorScore(AppDbContext db, Guid playerId, CancellationToken ct)
    {
        var sides = await (
            from participant in db.MatchParticipants.AsNoTracking()
            join match in db.Matches.AsNoTracking() on participant.MatchId equals match.Id
            where participant.PlayerId == playerId && match.Mode == "ranked" && match.StartedAt != null
            orderby match.StartedAt descending
            select participant.Side).Take(8).ToListAsync(ct);
        var score = 0;
        var weight = sides.Count;
        foreach (var side in sides)
        {
            score += string.Equals(side, "red", StringComparison.OrdinalIgnoreCase) ? weight : -weight;
            weight--;
        }
        return score;
    }

    // MarkMatched: Gắn matchId vào ticket và chuyển reservation sang trận vừa tạo.
    private void MarkMatched(Ticket first, Ticket? second, Guid matchId)
    {
        lock (_gate)
        {
            foreach (var ticket in new[] { first, second }.Where(x => x is not null))
            {
                ticket!.Status = "matched"; ticket.MatchId = matchId; _reservations[ticket.PlayerId] = matchId;
                _playerTickets.Remove(ticket.PlayerId);
            }
        }
    }

    // Remove: Dọn ticket/reservation khi tạo trận thất bại.
    private void Remove(Ticket ticket)
    {
        lock (_gate) { _tickets.Remove(ticket.Id); _playerTickets.Remove(ticket.PlayerId); _reservations.TryRemove(ticket.PlayerId, out _); }
    }
    // ToDto: Chuyển ticket RAM thành DTO; không để client truy cập object nội bộ.
    private static MatchmakingTicketDto ToDto(Ticket x) => new(x.Id, x.Mode, x.Status, x.MatchId, x.CreatedAt,
        x.Bot.Difficulty is null ? null : new(x.Bot.Difficulty, x.Bot.StrategyVersion, x.Bot.SearchProfileVersion));
}
