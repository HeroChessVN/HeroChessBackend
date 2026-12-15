using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Rules;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

/// <summary>
/// Kết quả chọn hành động bot kèm số node đã đếm, độ sâu hoàn tất và cờ chạm ngân sách; action có thể rỗng khi không
/// chọn được.
/// </summary>
public sealed record BotDecision(JsonElement? Action, int Nodes, int CompletedDepth, bool BudgetExhausted)
{
    public string? IncompleteReason { get; init; }
    public int ExtensionNodes { get; init; }
}

/// <summary>
/// Chọn/mô phỏng hành động bot và dựng biến thể Lam Sơn trên GameState clone; dùng luật chung, profile frozen và ngân
/// sách, không tự ghi DB.
/// </summary>
public sealed partial class BotEngine(CommandSkillDispatcher dispatcher, TimeProvider? time = null)
{
    private readonly TimeProvider _clock = time ?? TimeProvider.System;
    private readonly XiangqiRulesEngine _rules = new();

    // Forecast: Mô phỏng Lam Sơn tối đa năm hành động bằng search chọn lọc hai ply; chia chung 256 node, mềm 1 giây và timeout hoàn tất 2 giây.
    public object Forecast(GameState state, RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups,
        CancellationToken ct, Side? viewer = null, IReadOnlyList<GameState>? history = null)
    {
        const int plies = 5, nodeLimit = 256;
        const double searchMilliseconds = 1000, timeoutMilliseconds = 2000;
        ct.ThrowIfCancellationRequested();
        var started = _clock.GetTimestamp();
        state = MatchTurnRules.Prepare(state.Clone());
        var observer = viewer ?? (state.SideToMove == Side.Red ? Side.Black : Side.Red);
        // Placement must not use concealed enemy information either.
        state.RiverSnares.RemoveAll(trap => trap.Owner != observer);
        if (!Supports(state)) throw new InvalidDataException("Forecast cannot analyse legacy hidden states.");
        CheckCompletion();
        MatchTurnRules.Finish(state, rules, dispatcher);
        var initialBoard = Board(state);
        var nodes = 0;
        var variation = new List<object>(plies);
        var recent = (history ?? []).TakeLast(8).ToList();
        object[] threats = [];
        for (var ply = 0; ply < plies && state.Result is null; ply++)
        {
            CheckCompletion();
            var remaining = plies - ply;
            var elapsed = _clock.GetElapsedTime(started).TotalMilliseconds;
            var stepDeadline = elapsed + Math.Max(0, searchMilliseconds - elapsed) / remaining;
            var stepNodes = nodes + Math.Max(0, nodeLimit - nodes) / remaining;
            // Kiểm tra hủy và mốc node/thời gian của lần tìm kiếm hiện tại; caller dùng để dừng mềm với kết quả đã có.
            bool Stop()
            {
                CheckCompletion();
                return nodes >= stepNodes || _clock.GetElapsedTime(started).TotalMilliseconds >= stepDeadline;
            }
            var options = SearchPosition(state, rules, lineups, recent, 8, 2, observer, Stop, ref nodes, out _, ct);
            if (options.Count == 0) throw new InvalidDataException("The nonterminal forecast position has no legal continuation.");
            if (ply == 0)
                threats = options.Where(option => option.Next.Result == (state.SideToMove == Side.Red ? "red_win" : "black_win") ||
                    _rules.IsInCheck(option.Next, option.Next.SideToMove) ||
                    option.Next.Pieces.Count(p => p.Side != state.SideToMove && p.Status == PieceStatus.Alive) <
                    state.Pieces.Count(p => p.Side != state.SideToMove && p.Status == PieceStatus.Alive))
                    .Take(2).Select(option => Describe(option.Action, state, option.Next)).ToArray();
            CheckCompletion();
            variation.Add(Describe(options[0].Action, state, options[0].Next));
            recent.Add(state);
            if (recent.Count > 8) recent.RemoveAt(0);
            state = options[0].Next;
        }
        CheckCompletion();
        return new { initialBoard, variation, threats };

        // Dừng forecast khi request bị hủy hoặc phép tính chạm timeout hoàn tất hai giây, độc lập với mốc search mềm.
        void CheckCompletion()
        {
            ct.ThrowIfCancellationRequested();
            if (_clock.GetElapsedTime(started).TotalMilliseconds >= timeoutMilliseconds)
                throw new TimeoutException("Forecast computation exceeded its completion limit.");
        }

        // Dựng JSON bàn cờ mô phỏng theo góc nhìn observer; lọc dữ liệu ẩn trước khi trả forecast.
        JsonElement Board(GameState board) => MatchStateProjection.State(GameJson.Element(board), observer);

        // Đổi action đã mô phỏng thành bước forecast có phe, quân/skill, ô đi và bàn cờ sau hành động đã qua projection.
        object Describe(JsonElement action, GameState board, GameState after)
        {
            var piece = action.TryGetProperty("pieceId", out var id) ? board.Pieces.FirstOrDefault(p => p.PieceId == id.GetGuid()) : null;
            var skill = action.TryGetProperty("slot", out var slot)
                ? board.SkillStates[board.SideToMove].FirstOrDefault(s => s.SlotNo == slot.GetInt32()) : null;
            return new { side = board.SideToMove, action, from = piece?.Position, pieceClass = piece?.Class,
                pieceName = piece?.HeroName, skillName = skill?.Name ?? (action.GetProperty("type").GetString() == "hero_active" ? piece?.TraitName : null),
                boardAfter = Board(after) };
        }
    }

    // Supports: Kiểm tra state có thể mô phỏng bằng thuật toán hiện tại, từ chối trạng thái legacy chứa cơ chế ẩn không hỗ trợ.
    public static bool Supports(GameState state) => state.PublicRiverStakes || (state.ThdTuongCocStakes.Count == 0 &&
        !state.Obstacles.Any(o => o.Kind == SkillKeys.ObstacleKindThDTuongCoc) &&
        !state.Pieces.Any(p => p.MovementImplementationKey is not null || p.TraitImplementationKey is not null));

    // Choose: Chọn action bot theo profile frozen và ngân sách; loại bẫy đối thủ rồi dùng chọn giả ngẫu nhiên, heuristic hoặc search vị trí.
    public BotDecision Choose(Guid matchId, GameState original, BotConfiguration config, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, CancellationToken ct, IReadOnlyList<GameState>? history = null)
    {
        ct.ThrowIfCancellationRequested();
        // Hidden legacy states cannot be searched using information the player cannot see.
        if (!Supports(original))
            throw new InvalidDataException("Tactical bot cannot search legacy hidden or trait states.");
        var state = MatchTurnRules.Prepare(original.Clone());
        state.RiverSnares.RemoveAll(trap => trap.Owner != state.SideToMove);
        var support = state.SkillStates[state.SideToMove].FirstOrDefault(s => MatchTurnRules.IsSupport(s) &&
            s.CooldownRemaining == 0 && s.UsesRemaining != 0);
        if (support != null && _rules.GenerateLegalActions(state).Count > 0)
        {
            var cast = GameJson.Element(new { type = "team_skill", slot = support.SlotNo, target = new { } });
            if (Simulate(state, cast, rules, lineups) != null) return new(cast, 1, 0, false);
        }
        if (config.IsUpgrade)
            return ChooseUpgraded(matchId, state, config, rules, lineups, history ?? [], ct);
        if (config.StrategyVersion == BotConfiguration.PositionalStrategy)
        {
            var budgetStart = _clock.GetTimestamp();
            var visited = 0;
            // Kiểm tra hủy và mốc node/thời gian của lần tìm kiếm hiện tại; caller dùng để dừng mềm với kết quả đã có.
            bool Stop() { ct.ThrowIfCancellationRequested(); return visited >= config.Limits.Nodes || _clock.GetElapsedTime(budgetStart).TotalMilliseconds >= config.Limits.Milliseconds; }
            var options = SearchPosition(state, rules, lineups, history ?? [], config.Limits.Width, 2, state.SideToMove, Stop, ref visited, out var depth, ct);
            return new(options.FirstOrDefault()?.Action, visited, depth, Stop());
        }
        var limits = config.Limits;
        var scoreExchanges = config.StrategyVersion == BotConfiguration.ExchangeStrategy;
        var guardRecaptures = scoreExchanges || config.StrategyVersion == BotConfiguration.RecaptureStrategy;
        var started = _clock.GetTimestamp();
        var nodes = 0;
        // Báo đã dùng hết ngân sách node hoặc thời gian mềm của profile bot; không đo thời gian chờ queue hay DB.
        bool Exhausted() => nodes >= limits.Nodes || _clock.GetElapsedTime(started).TotalMilliseconds >= limits.Milliseconds;
        var moves = OrderedMoves(state);
        JsonElement? fallback = moves.Count > 0 ? Move(moves[0]) : MatchCommandService.FindLegalSkillAction(state, _rules, dispatcher);
        if (fallback is null || state.Result is not null) return new(null, nodes, 0, false);
        var actor = state.SideToMove;
        if (limits.Depth == 0)
        {
            var actions = moves.Where(move => !move.InterceptedByStake).Select(Move).ToList();
            foreach (var action in ActionSkillCandidates(state).Take(16))
            {
                ct.ThrowIfCancellationRequested();
                if (Exhausted()) break;
                nodes++;
                if (Simulate(state, action, rules, lineups) is { } next &&
                    next.Result != (actor == Side.Red ? "black_win" : "red_win")) actions.Add(action);
            }
            if (actions.Count == 0) actions.Add(fallback.Value);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{matchId:N}/{state.Version}/{config.StrategyVersion}"));
            return new(actions[(int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) % (uint)actions.Count)], nodes, 0, Exhausted());
        }

        // Reserve quiet options for distinct pieces, starting with pieces the opponent can take.
        var quietMoves = moves.Where(m => m.CapturedPieceId is null && !m.InterceptedByStake);
        if (scoreExchanges && moves.Count > 0 && !Exhausted())
        {
            var opponent = actor == Side.Red ? Side.Black : Side.Red;
            var threatened = _rules.GenerateLegalActions(state, opponent)
                .Where(m => m.CapturedPieceId is not null).Select(m => m.CapturedPieceId!.Value).ToHashSet();
            quietMoves = quietMoves.OrderByDescending(m => threatened.Contains(m.PieceId));
        }
        var quiet = guardRecaptures ? quietMoves.DistinctBy(m => m.PieceId).Take(2).ToArray() : [];
        if (quiet.Length > 0)
            moves = quiet.Concat(moves.Except(quiet)).ToArray();

        var roots = new List<(JsonElement Action, GameState State, int Score, int CaptureLoss, IReadOnlyList<LegalMove> Replies)>();
        var rootAttempts = 0;
        foreach (var action in Candidates(state, moves, limits.Width))
        {
            ct.ThrowIfCancellationRequested();
            // Allow a bounded fallback check even if move generation used up the soft budget.
            var needsFallback = guardRecaptures && (rootAttempts == 0 && moves.Count > 0 ||
                rootAttempts == 1 && quiet.Length == 2 && roots.Count == 1 && roots[0].CaptureLoss > 0);
            if (Exhausted() && !needsFallback) break;
            rootAttempts++;
            nodes++;
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is not null)
            {
                var score = Evaluate(next, actor);
                var loss = scoreExchanges ? ExchangeLoss(next, replies, score, actor, rules, lineups, Exhausted, ref nodes, ct) :
                    guardRecaptures ? ImmediateCaptureLoss(next, replies) : 0;
                roots.Add((action, next, score, loss, replies));
            }
        }
        if (roots.Count == 0) return new(fallback, nodes, 0, Exhausted());
        var onePly = roots.OrderByDescending(r => r.Score).First();
        var scores = roots.Select(r => r.Score - r.CaptureLoss).ToArray();
        // Chọn phương án nông tốt nhất đã tính; strategy có guard ăn lại dùng điểm đã trừ tổn thất, strategy còn lại dùng Evaluate.
        JsonElement BestSoFar() => guardRecaptures ? roots[Array.IndexOf(scores, scores.Max())].Action : onePly.Action;
        if (limits.Depth == 1 || Exhausted()) return new(BestSoFar(), nodes, 1, Exhausted());

        var best = fallback.Value;
        var bestScore = int.MinValue;
        foreach (var index in Enumerable.Range(0, roots.Count).OrderByDescending(i => scores[i]))
        {
            var root = roots[index];
            var worst = root.Score;
            if (root.State.Result is null)
            {
                worst = scoreExchanges ? scores[index] : int.MaxValue;
                var replies = guardRecaptures ? OrderMoves(root.State, root.Replies) : OrderedMoves(root.State);
                // Captures already contribute to the exchange score, including unexamined captures at face value.
                if (scoreExchanges)
                    replies = replies.Take(limits.Width).Where(m => m.CapturedPieceId is null).ToArray();
                foreach (var response in Candidates(root.State, replies, limits.Width))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Exhausted()) return new(BestSoFar(), nodes, 1, true);
                    nodes++;
                    var next = Simulate(root.State, response, rules, lineups);
                    if (next is null) continue;
                    worst = Math.Min(worst, Evaluate(next, actor));
                    if (guardRecaptures) scores[index] = Math.Min(scores[index], worst);
                    if (worst <= bestScore) break; // minimizing opponent cannot improve this root
                }
                // An empty selective list is not proof of mate.
                if (worst == int.MaxValue) worst = root.Score;
            }
            if (worst > bestScore) { bestScore = worst; best = root.Action; }
        }
        return new(best, nodes, 2, false);
    }

    // ExchangeLoss: Ước lượng mất quân sau phản ứng đối thủ bằng tối đa hai probe ăn quân và khả năng ăn lại; không phải cây đổi quân đầy đủ.
    private int ExchangeLoss(GameState position, IReadOnlyList<LegalMove> replies, int score, Side actor,
        RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups, Func<bool> exhausted, ref int nodes, CancellationToken ct)
    {
        var captures = OrderMoves(position, replies.Where(m => m.CapturedPieceId is not null).ToArray());
        // A clean defense wins over a small positional gain that relies on a countercapture.
        var loss = captures.Count == 0 ? 0 : 5;
        // ponytail: probe two captures per candidate, then use face value for the rest; widen only after measuring load.
        for (var i = 0; i < captures.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var capture = captures[i];
            if (i == 2 || exhausted())
                return Math.Max(loss, TacticalValue(position.Pieces.Single(p => p.PieceId == capture.CapturedPieceId)));

            nodes++;
            var after = Simulate(position, Move(capture), rules, lineups, out var counters);
            if (after is null) continue;
            var replyScore = Evaluate(after, actor);
            if (after.Result is null && counters.Any(m => m.CapturedPieceId == capture.PieceId))
                replyScore += TacticalValue(after.Pieces.Single(p => p.PieceId == capture.PieceId));
            loss = Math.Max(loss, score - replyScore);
        }
        return loss;
    }

    // Simulate: Clone bàn cờ, áp dụng cùng luật move/skill và chuyển lượt như trận thật; trả state cùng phản ứng khi caller cần, không ghi DB.
    public GameState? Simulate(GameState input, JsonElement action, RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups) =>
        Simulate(input, action, rules, lineups, out _);

    // Simulate: Clone bàn cờ, áp dụng cùng luật move/skill và chuyển lượt như trận thật; trả state cùng phản ứng khi caller cần, không ghi DB.
    private GameState? Simulate(GameState input, JsonElement action, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, out IReadOnlyList<LegalMove> replies)
    {
        replies = [];
        var state = MatchTurnRules.Prepare(input.Clone());
        GameState next;
        var type = action.GetProperty("type").GetString();
        if (type == "move")
        {
            var to = action.GetProperty("to");
            var result = _rules.ApplyMove(state, new(action.GetProperty("pieceId").GetGuid(), new(to.GetProperty("x").GetInt32(), to.GetProperty("y").GetInt32())));
            if (!result.Accepted) return null;
            next = result.State;
        }
        else if (type == "hero_active")
        {
            var result = MatchTurnRules.ApplyHeroSkill(state, action, _rules);
            if (!result.Accepted) return null;
            next = result.State;
        }
        else
        {
            var slot = action.GetProperty("slot").GetInt32();
            var skill = state.SkillStates[state.SideToMove].FirstOrDefault(s => s.SlotNo == slot);
            if (skill is null || !lineups.TryGetValue(state.SideToMove, out var lineup)) return null;
            var frozen = lineup.Skills.FirstOrDefault(s => s.SlotNo == slot && s.SkillId == skill.SkillId);
            if (frozen is null) return null;
            var result = MatchTurnRules.ApplySkill(state, state.SideToMove,
                FrozenSkillSnapshotFactory.FromSkillState(skill, frozen.CooldownTurns), action, dispatcher);
            if (!result.Accepted) return null;
            next = result.State;
        }
        var resultAfterTurn = MatchTurnRules.AfterAction(next, rules, dispatcher);
        replies = resultAfterTurn.Replies;
        return resultAfterTurn.State;
    }

    // One opponent action can capture one piece. This is a short-horizon material estimate for cutoff, not a full exchange search.
    private static int ImmediateCaptureLoss(GameState state, IReadOnlyList<LegalMove> replies) => replies
        .Where(move => move.CapturedPieceId is not null)
        .Select(move => TacticalValue(state.Pieces.Single(p => p.PieceId == move.CapturedPieceId)))
        .DefaultIfEmpty(0).Max();

    // OrderedMoves: Sinh nước đi hợp lệ và chuyển sang thứ tự ưu tiên để các nhánh bot cũ có fallback ổn định.
    private IReadOnlyList<LegalMove> OrderedMoves(GameState state) => OrderMoves(state, _rules.GenerateLegalActions(state));

    // OrderMoves: Xếp nước thường tránh Cọc trước rồi ưu tiên ăn quân có giá trị chiến thuật cao, dùng tọa độ làm tie-break ổn định.
    private static IReadOnlyList<LegalMove> OrderMoves(GameState state, IReadOnlyList<LegalMove> moves)
    {
        return moves.OrderBy(m => m.InterceptedByStake)
            .ThenByDescending(m => m.CapturedPieceId is null ? -1 : TacticalValue(state.Pieces.Single(p => p.PieceId == m.CapturedPieceId)))
            .ThenBy(m => m.From.X).ThenBy(m => m.From.Y).ThenBy(m => m.To.X).ThenBy(m => m.To.Y).ToArray();
    }

    // Candidates: Ghép nước thường và skill thành beam hữu hạn cho chiến lược tactical cũ; không phải danh sách toàn bộ nước hợp lệ.
    private IEnumerable<JsonElement> Candidates(GameState state, IReadOnlyList<LegalMove> moves, int width)
    {
        // shortcut: bounded beam, not exhaustive minimax; increase width only after measured server capacity.
        foreach (var move in moves.Take(4)) yield return Move(move);
        foreach (var action in ActionSkillCandidates(state).Take(8)) yield return action;
        foreach (var move in moves.Skip(4).Take(Math.Max(0, width - 4))) yield return Move(move);
    }

    // ActionSkillCandidates: Xen ứng viên active Hero và command skill để một nhóm không chiếm hết các vị trí đầu beam.
    private IEnumerable<JsonElement> ActionSkillCandidates(GameState state)
    {
        using var heroes = MatchTurnRules.HeroCandidates(state, _rules).GetEnumerator();
        using var team = SkillCandidates(state).GetEnumerator();
        while (true)
        {
            var hasHero = heroes.MoveNext();
            if (hasHero) yield return heroes.Current;
            var hasTeam = team.MoveNext();
            if (hasTeam) yield return team.Current;
            if (!hasHero && !hasTeam) yield break;
        }
    }

    // SkillCandidates: Sinh mục tiêu mẫu cho các skill đã sẵn sàng theo vòng qua slot; search vẫn mô phỏng và xác thực trước khi chọn.
    public static IEnumerable<JsonElement> SkillCandidates(GameState state)
    {
        // Round-robin slots: a structure's 90 targets must not hide later ready skills.
        var streams = state.SkillStates[state.SideToMove]
            .Where(s => !MatchTurnRules.MoveOnly(state) && !MatchTurnRules.IsSupport(s) && s.CooldownRemaining == 0 && s.UsesRemaining != 0).OrderBy(s => s.SlotNo)
            .Select(skill => ForSkill(skill).GetEnumerator()).ToArray();
        try
        {
            while (true)
            {
                var any = false;
                foreach (var stream in streams)
                    if (stream.MoveNext()) { any = true; yield return stream.Current; }
                if (!any) yield break;
            }
        }
        finally { foreach (var stream in streams) stream.Dispose(); }

        // Sinh target theo implementation của một team skill rồi dựng action JSON; mỗi ứng viên vẫn phải được mô phỏng kiểm luật.
        IEnumerable<JsonElement> ForSkill(SkillState skill)
        {
            IEnumerable<object> targets = skill.ImplementationKey switch
            {
                SkillKeys.Khien => state.Pieces.Where(p => p.Side == state.SideToMove && p.Status == PieceStatus.Alive)
                    .OrderByDescending(TacticalValue).ThenBy(p => p.Position?.X).ThenBy(p => p.Position?.Y).Select(p => (object)new { pieceId = p.PieceId }),
                SkillKeys.Thanh or SkillKeys.Rao => Enumerable.Range(0, 9).SelectMany(x => Enumerable.Range(0, 10).Select(y => new BoardPoint(x, y)))
                    .Where(pos => SkillPlacement.IsCellFree(state, pos, state.SideToMove))
                    .OrderBy(pos => Math.Abs(pos.Y - (state.SideToMove == Side.Red ? 2 : 7))).ThenBy(pos => Math.Abs(pos.X - 4))
                    .Select(pos => (object)new { position = new { x = pos.X, y = pos.Y } }),
                FactionSkillHandler.Trap => FactionSkillHandler.Targets(state),
                FactionSkillHandler.Rally => new object[] { new { } },
                _ => []
            };
            foreach (var target in targets) yield return JsonSerializer.SerializeToElement(new { type = "team_skill", slot = skill.SlotNo, target }, GameJson.Options);
        }
    }

    // Move: Đóng gói LegalMove thành JSON action mà cả bot commit và mô phỏng đều đọc được.
    private static JsonElement Move(LegalMove move) => JsonSerializer.SerializeToElement(new
        { type = "move", pieceId = move.PieceId, to = new { x = move.To.X, y = move.To.Y } }, GameJson.Options);

    // Evaluate: Chấm kết quả terminal hoặc chênh lệch giá trị quân, tiến Tốt và chiếu theo actor; score tìm kiếm không phải Elo hay xác suất thắng.
    private int Evaluate(GameState state, Side actor)
    {
        if (state.Result is not null) return state.Result == "draw" ? 0 : state.Result == (actor == Side.Red ? "red_win" : "black_win") ? 1_000_000 : -1_000_000;
        var score = 0;
        foreach (var p in state.Pieces.Where(p => p.Status == PieceStatus.Alive && p.Position is not null))
        {
            var value = TacticalValue(p);
            // Small positional terms never outweigh a normal piece's material value.
            if (p.Class == PieceClass.Soldier) value += (p.Side == Side.Red ? p.Position!.Value.Y : 9 - p.Position!.Value.Y) * 2;
            score += p.Side == actor ? value : -value;
        }
        if (_rules.IsInCheck(state, actor)) score -= 25;
        if (_rules.IsInCheck(state, actor == Side.Red ? Side.Black : Side.Red)) score += 25;
        return score;
    }
}
