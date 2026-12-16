using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HeroChess.Rules;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

public sealed partial class BotEngine
{
    /// <summary>Đếm mọi lần mô phỏng của bản mới, dùng chung ngân sách cho gốc, phản ứng và trao đổi.</summary>
    private sealed class SearchBudget(TimeProvider clock, BotConfiguration config, CancellationToken cancellation,
        (int Nodes, int Milliseconds)? limits = null, bool evaluateCheckAtHorizon = false)
    {
        private readonly long _started = clock.GetTimestamp();
        public int Nodes { get; private set; }
        public int Extensions { get; private set; }
        public string? Reason { get; set; }
        public bool SeparateEvasions => config.SearchProfileVersion == "bounded-v4";
        public bool EvaluateCheckAtHorizon => evaluateCheckAtHorizon;
        public void ResetExtensions() => Extensions = 0;
        public int CaptureLimit { get; set; } = 32;
        // Search positions are immutable after Simulate. Reuse by object identity within this one decision,
        // never by the approximate repetition key and never across matches.
        private readonly Dictionary<(GameState, Side), IReadOnlyList<LegalMove>> _moves = [];
        private readonly Dictionary<(GameState, Side), bool> _checks = [];
        public IReadOnlyList<LegalMove> Legal(GameState state, Side side, XiangqiRulesEngine rules)
        {
            if (!_moves.TryGetValue((state, side), out var moves))
                _moves[(state, side)] = moves = rules.GenerateLegalActions(state, side);
            return moves;
        }
        public bool InCheck(GameState state, Side side, XiangqiRulesEngine rules)
        {
            if (!_checks.TryGetValue((state, side), out var check))
                _checks[(state, side)] = check = rules.IsInCheck(state, side);
            return check;
        }
        public bool Stop()
        {
            cancellation.ThrowIfCancellationRequested();
            if (Nodes >= (limits?.Nodes ?? config.Limits.Nodes)) Reason ??= "nodes";
            else if (clock.GetElapsedTime(_started).TotalMilliseconds >= (limits?.Milliseconds ?? config.Limits.Milliseconds)) Reason ??= "time";
            else return false;
            return true;
        }
        public bool Take(bool extension = false)
        {
            if (Stop()) return false;
            if (extension && Extensions >= 32) { Reason = "extension_nodes"; return false; }
            Nodes++;
            if (extension) Extensions++;
            return true;
        }
    }

    /// <summary>Chọn theo profile mới trên bản sao đã che thông tin, giữ kết quả vòng hoàn chỉnh khi hết ngân sách.</summary>
    private BotDecision ChooseUpgraded(Guid matchId, GameState state, BotConfiguration config, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, IReadOnlyList<GameState> history, CancellationToken ct)
    {
        var budget = new SearchBudget(_clock, config, ct);
        if (state.Result is not null) return new(null, 0, 0, false);
        var legal = budget.Legal(state, state.SideToMove, _rules);
        JsonElement? fallback = legal.Count > 0 ? Move(OrderMoves(state, legal)[0]) :
            MatchCommandService.FindLegalSkillAction(state, _rules, dispatcher);
        if (fallback is null) return new(null, 0, 0, budget.Stop());
        var actor = state.SideToMove;
        var roots = new List<SearchOption>();
        var complete = true;
        foreach (var action in UpgradeCandidates(state, legal, config.Limits.Width, budget))
        {
            if (!budget.Take()) { complete = false; break; }
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is null) continue;
            var score = UpgradeScore(next, actor, replies, budget);
            if (next.Result is null)
                score -= EdgeCost(state, action, next, history, actor, budget) + CaptureRisk(next, replies) * (config.Difficulty == "easy" ? 1 : 2) / 2;
            roots.Add(new(action, next, replies, score));
        }
        if (roots.Count == 0) return new(fallback, budget.Nodes, 0, budget.Stop());
        var shallow = roots.OrderByDescending(x => x.Score).ToArray();
        var best = shallow[0].Action;
        var depth = complete ? 1 : 0;
        if (config.Difficulty == "easy")
        {
            var choices = shallow.Where(x => x.Score >= shallow[0].Score - 150 &&
                (shallow[0].Next.Result != Win(actor) || x.Next.Result == Win(actor))).Take(4).ToArray();
            // ponytail: deterministic weighted sampling of four shallow actions; deeper combinations belong to Hard.
            int[] weights = [50, 30, 15, 5];
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{matchId:N}/{state.Version}/{config.StrategyVersion}"));
            var pick = (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) % (uint)weights.Take(choices.Length).Sum());
            var index = 0;
            while (pick >= weights[index]) pick -= weights[index++];
            return new(choices[index].Action, budget.Nodes, depth, budget.Stop());
        }
        if (config.Difficulty == "medium")
        {
            foreach (var root in shallow.Take(4))
            {
                if (budget.Stop()) break;
                if (root.Next.Result is not null) continue;
                var loss = GuardedLoss(root.Next, root.Replies, rules, lineups, budget);
                var score = UpgradeScore(root.Next, actor, root.Replies, budget) -
                    EdgeCost(state, root.Action, root.Next, history, actor, budget) - loss;
                roots[roots.IndexOf(root)] = root with { Score = score };
            }
            best = roots.OrderByDescending(x => x.Score).First().Action;
        }
        else if (complete)
        {
            // A selective opponent beam can omit a known legal capture. Keep its verified material loss
            // as a safety bound until wider search can demonstrate compensation.
            var safety = new Dictionary<string, int>();
            foreach (var root in shallow.Take(4))
            {
                if (root.Next.Result is not null || budget.Stop()) continue;
                var loss = GuardedLoss(root.Next, root.Replies, rules, lineups, budget);
                var guardedScore = UpgradeScore(root.Next, actor, root.Replies, budget) -
                    EdgeCost(state, root.Action, root.Next, history, actor, budget) - loss;
                roots[roots.IndexOf(root)] = root with { Score = guardedScore };
                if (loss > 0)
                    safety[root.Action.GetRawText()] = guardedScore;
            }
            // Use the same guarded shallow baseline as Medium before selecting roots for deeper search.
            shallow = roots.OrderByDescending(x => x.Score).ToArray();
            best = shallow[0].Action;
            // ponytail: dense 40-piece boards use three roots/four replies to finish a full iteration within the profile budget.
            // Widen only after measuring the target VM; shallow safety scoring still examines all twelve roots.
            var beam = shallow.Take(state.Pieces.Count(p => p.Status == PieceStatus.Alive) >= 36 ? 3 : 4).ToArray();
            for (var targetDepth = 2; targetDepth <= 3 && !budget.Stop(); targetDepth++)
            {
                // Dành ít nhất 20 lượt mở rộng ăn quân cho vòng cuối. Giải chiếu dùng ngân sách chung.
                budget.CaptureLimit = budget.SeparateEvasions && targetDepth == 2 ? 12 : 32;
                var refined = new List<SearchOption>();
                var alpha = -2_000_000;
                foreach (var root in beam)
                {
                    var cost = EdgeCost(state, root.Action, root.Next, history, actor, budget);
                    var value = Search(root.Next, root.Replies, targetDepth - 1, alpha + cost, 2_000_000,
                        actor, history.Append(state).ToArray(), rules, lineups, budget, out var finished);
                    if (!finished) { refined.Clear(); break; }
                    value = Math.Abs(value) < 1_000_000 ? value - cost : value;
                    // ponytail: cap optimistic selective lines by a demonstrated immediate material loss.
                    // Full-width replies or a deeper verified exchange search can eventually replace this bound.
                    if (Math.Abs(value) < 1_000_000 && safety.TryGetValue(root.Action.GetRawText(), out var safe))
                        value = Math.Min(value, safe);
                    refined.Add(root with { Score = value });
                    alpha = Math.Max(alpha, value);
                }
                if (refined.Count != beam.Length) break;
                beam = refined.OrderByDescending(x => x.Score).ToArray();
                best = beam[0].Action;
                depth = targetDepth;
            }
        }
        return new(best, budget.Nodes, depth, budget.Stop())
        {
            IncompleteReason = depth < config.Limits.Depth ? budget.Reason : null,
            ExtensionNodes = budget.Extensions
        };
    }

    private static string Win(Side side) => side == Side.Red ? "red_win" : "black_win";

    /// <summary>Giá trị quân dùng chung cho bot và Lam Sơn. Mỗi quân chỉ nhận thưởng một lần theo cơ chế Trait.</summary>
    internal static int TacticalValue(PieceState piece)
    {
        var basis = piece.Class switch
        {
            PieceClass.General => 10000, PieceClass.Rook => 900, PieceClass.Cannon => 450,
            PieceClass.Horse => 400, PieceClass.Advisor or PieceClass.Elephant => 200, _ => 100
        };
        // Snapshot cũ có thể chỉ lưu khóa di chuyển. Điểm vị trí được tính riêng trên bàn.
        var bonus = (piece.TraitImplementationKey ?? piece.MovementImplementationKey) switch
        {
            "general.king_move" or SkillKeys.AdvisorPalaceStep => 30,
            "general.orthogonal_range_1_no_palace" or "elephant.river_crossing" => 50,
            SkillKeys.QuangTrungSpecialMove or "elephant.diagonal_range" or "elephant.alternating_distance" => 40,
            SkillKeys.LeLaiSwapGeneral => 60,
            SkillKeys.TranThuDoGeneralShield => 40,
            SkillKeys.ThDTuongCoc => 50,
            "rook.hoanh_soc" => 70,
            SkillKeys.LyThuongKietXe or SkillKeys.LyThuongKietPhao => 50,
            _ => 0
        };
        return basis + bonus;
    }

    private static int RootPenalty(PieceState piece)
    {
        return Math.Min(20, TacticalValue(piece) * 3 / 100);
    }

    /// <summary>Chấm vật chất, phát triển, cơ động và an toàn Tướng; dùng lại danh sách replies của mô phỏng.</summary>
    private int UpgradeScore(GameState state, Side actor, IReadOnlyList<LegalMove> replies, SearchBudget budget)
    {
        if (state.Result is not null) return Evaluate(state, actor);
        var score = 0;
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var pieces = state.Pieces.Where(p => p.Side == side && p.Status == PieceStatus.Alive && p.Position is not null).ToArray();
            var moves = side == state.SideToMove ? replies : budget.Legal(state, side, _rules);
            var value = pieces.Sum(TacticalValue) + Math.Clamp(pieces.Sum(p => PositionValue(p, p.Position!.Value)), -60, 60) +
                Math.Min(20, moves.Count / 2);
            value -= pieces.Where(p => p.Effects.Any(e => e.Code == FactionSkillHandler.Rooted && e.RemainingTurns > 0))
                .Sum(RootPenalty);
            value += Math.Min(8, moves.Count(m => pieces.Any(p => p.Class == PieceClass.General && p.PieceId == m.PieceId) && !m.InterceptedByStake) * 2);
            if (budget.InCheck(state, side, _rules)) value -= 35;
            score += side == actor ? value : -value;
        }
        return Math.Clamp(score, -100_000, 100_000);
    }

    private static int CaptureRisk(GameState state, IReadOnlyList<LegalMove> replies) => replies
        .Where(x => x.CapturedPieceId is not null)
        .Select(x => TacticalValue(state.Pieces.Single(p => p.PieceId == x.CapturedPieceId))).DefaultIfEmpty(0).Max();

    /// <summary>Chi phí cơ hội và lặp, không phạt kết quả terminal hoặc nước bắt buộc cứu Tướng.</summary>
    private int EdgeCost(GameState before, JsonElement action, GameState after, IReadOnlyList<GameState> history, Side observer, SearchBudget budget)
    {
        if (after.Result is not null) return 0;
        var repeat = RepeatCost(after, history, observer);
        var previous = history.LastOrDefault(x => x.SideToMove == before.SideToMove);
        if (previous is not null && action.GetProperty("type").GetString() == "move" && !budget.InCheck(before, before.SideToMove, _rules))
        {
            var id = action.GetProperty("pieceId").GetGuid();
            var destination = after.Pieces.Single(x => x.PieceId == id).Position;
            var threatened = budget.Legal(before, after.SideToMove, _rules).Any(x => x.CapturedPieceId == id);
            var captured = after.Pieces.Count(x => x.Status == PieceStatus.Captured) > before.Pieces.Count(x => x.Status == PieceStatus.Captured);
            if (!threatened && !captured && previous?.Pieces.FirstOrDefault(x => x.PieceId == id)?.Position == destination)
                repeat = Math.Max(repeat, 12);
        }
        return ActionCost(action) + repeat;
    }

    /// <summary>Xếp mục tiêu skill theo đe dọa thật, xen nước ăn, cứu quân và phát triển trước khi cắt beam.</summary>
    private IEnumerable<JsonElement> UpgradeCandidates(GameState state, IReadOnlyList<LegalMove> legal, int width, SearchBudget budget)
    {
        var enemy = state.SideToMove == Side.Red ? Side.Black : Side.Red;
        var threats = budget.Legal(state, enemy, _rules).Where(x => x.CapturedPieceId is not null).ToArray();
        var danger = threats.Select(x => x.CapturedPieceId!.Value).ToHashSet();
        var general = state.Pieces.FirstOrDefault(p => p.Side == enemy && p.Class == PieceClass.General && p.Status == PieceStatus.Alive)?.Position;
        var checks = general is null ? [] : legal.Where(m => CouldCheck(m, general.Value)).ToArray();
        var ordered = legal.OrderBy(x => x.InterceptedByStake).ThenByDescending(x =>
            x.CapturedPieceId is { } id ? TacticalValue(state.Pieces.Single(p => p.PieceId == id)) + 1000 :
            (checks.Contains(x) ? 900 : danger.Contains(x.PieceId) ? 500 : 0) + PositionValue(state.Pieces.Single(p => p.PieceId == x.PieceId), x.To) -
                PositionValue(state.Pieces.Single(p => p.PieceId == x.PieceId), x.From)).ToArray();
        var skills = new List<(JsonElement Action, int Benefit)>();
        foreach (var action in ActionSkillCandidates(state))
        {
            if (budget.Stop()) break;
            var benefit = 0;
            if (action.TryGetProperty("target", out var target))
            {
                if (target.TryGetProperty("pieceId", out var id))
                    benefit = danger.Contains(id.GetGuid()) ? 1000 : -1;
                else if (target.TryGetProperty("position", out var point))
                {
                    var x = point.GetProperty("x").GetInt32();
                    var y = point.GetProperty("y").GetInt32();
                    benefit = threats.Any(m => m.From.X == m.To.X && x == m.From.X && Between(y, m.From.Y, m.To.Y) ||
                        m.From.Y == m.To.Y && y == m.From.Y && Between(x, m.From.X, m.To.X)) ? 1000 : -1;
                }
            }
            skills.Add((action, benefit));
        }
        var captures = ordered.Where(x => x.CapturedPieceId is not null).Take(2).ToArray();
        var defense = ordered.Where(x => danger.Contains(x.PieceId)).DistinctBy(x => x.PieceId).Take(2);
        var quiet = ordered.Where(x => x.CapturedPieceId is null).DistinctBy(x => x.PieceId).Take(2);
        var useful = skills.OrderByDescending(x => x.Benefit).Where(x => x.Benefit >= 0).Select(x => x.Action).Take(2);
        var checking = ordered.Where(x => checks.Contains(x)).Take(2).ToArray();
        var tactical = captures.Take(1).Concat(checking.Take(1)).Concat(captures.Skip(1)).Concat(checking.Skip(1));
        var candidates = tactical.Concat(defense).Select(Move).Concat(useful).Concat(quiet.Select(Move))
            .Concat(ordered.Select(Move)).Concat(skills.OrderByDescending(x => x.Benefit).Select(x => x.Action));
        // In check, try skill blocks before the remaining quiet evasions. Every action is still validated by Simulate.
        return candidates.DistinctBy(x => x.GetRawText()).Take(width);

        static bool Between(int value, int a, int b) => value > Math.Min(a, b) && value < Math.Max(a, b);

        // Geometry is only an ordering hint. Simulate remains responsible for traits, blockers and king safety.
        bool CouldCheck(LegalMove move, BoardPoint king)
        {
            var piece = state.Pieces.Single(p => p.PieceId == move.PieceId);
            var dx = Math.Abs(move.To.X - king.X);
            var dy = Math.Abs(move.To.Y - king.Y);
            if (piece.Class == PieceClass.Horse) return dx == 1 && dy == 2 || dx == 2 && dy == 1;
            if (piece.Class == PieceClass.Soldier)
                return (move.To.X == king.X && king.Y - move.To.Y == (piece.Side == Side.Red ? 1 : -1)) ||
                    ((piece.Side == Side.Red ? move.To.Y >= 5 : move.To.Y <= 4) && dy == 0 && dx == 1);
            if (piece.Class is not (PieceClass.Rook or PieceClass.Cannon) || dx != 0 && dy != 0) return false;
            var blockers = state.Pieces.Count(p => p.Status == PieceStatus.Alive && p.PieceId != move.PieceId &&
                p.Position is { } point && (dx == 0 && point.X == king.X && Between(point.Y, move.To.Y, king.Y) ||
                    dy == 0 && point.Y == king.Y && Between(point.X, move.To.X, king.X)));
            blockers += state.Obstacles.Count(o => dx == 0 && o.Position.X == king.X && Between(o.Position.Y, move.To.Y, king.Y) ||
                dy == 0 && o.Position.Y == king.Y && Between(o.Position.X, move.To.X, king.X));
            return blockers == (piece.Class == PieceClass.Cannon ? 1 : 0);
        }
    }

    /// <summary>Ước lượng mất ròng sau tối đa hai đòn ăn và một lần ăn lại mỗi đòn; giữ cận bảo thủ cho đòn chưa thử.</summary>
    private int GuardedLoss(GameState state, IReadOnlyList<LegalMove> replies, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, SearchBudget budget)
    {
        var losses = replies.Where(x => x.CapturedPieceId is not null)
            .Select(x => (Move: x, Loss: TacticalValue(state.Pieces.Single(p => p.PieceId == x.CapturedPieceId))))
            .OrderByDescending(x => x.Loss).ToArray();
        var worst = 0;
        for (var i = 0; i < losses.Length; i++)
        {
            var loss = losses[i].Loss;
            if (i < 2 && budget.Take())
            {
                var next = Simulate(state, Move(losses[i].Move), rules, lineups, out var counters);
                if (next?.Result == Win(state.SideToMove)) return 100_000;
                if (next is not null && next.Result is null)
                {
                    var counter = counters.FirstOrDefault(x => x.CapturedPieceId == losses[i].Move.PieceId);
                    if (counter is not null && budget.Take())
                    {
                        var after = Simulate(next, Move(counter), rules, lineups);
                        if (after is not null && after.Result == Win(after.SideToMove == Side.Red ? Side.Black : Side.Red)) loss = 0;
                        else if (after is not null) loss = Math.Max(0, loss - TacticalValue(next.Pieces.Single(p => p.PieceId == counter.CapturedPieceId)));
                    }
                }
            }
            worst = Math.Max(worst, loss);
        }
        return worst;
    }

    /// <summary>Minimax theo bên đi thật, alpha-beta và mở rộng tối đa hai ply ăn quân và hai ply giải chiếu ở v4.</summary>
    private int Search(GameState state, IReadOnlyList<LegalMove> legal, int depth, int alpha, int beta, Side actor,
        IReadOnlyList<GameState> history, RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups,
        SearchBudget budget, out bool complete, int extension = 2, int evasions = 2, List<ReplayVariationStep>? variation = null)
    {
        complete = true;
        if (state.Result is not null) return Evaluate(state, actor);
        if (budget.Stop()) { complete = false; return 0; }
        var maximizing = state.SideToMove == actor;
        var inCheck = budget.InCheck(state, state.SideToMove, _rules);
        var forced = depth == 0 && inCheck && budget.SeparateEvasions;
        if (forced && evasions == 0)
        {
            // Replay needs comparable finite-depth scores for every root, including unresolved checks at the horizon.
            if (budget.EvaluateCheckAtHorizon) return UpgradeScore(state, actor, legal, budget);
            budget.Reason = "check_depth";
            complete = false;
            return 0;
        }
        if (depth == 0 && !forced && (extension == 0 || budget.Extensions >= budget.CaptureLimit))
        {
            if (inCheck) budget.Reason = extension == 0 ? "check_depth" : "check_nodes";
            complete = !inCheck;
            return inCheck ? 0 : UpgradeScore(state, actor, legal, budget);
        }
        var best = maximizing ? -2_000_000 : 2_000_000;
        if (depth == 0 && !inCheck)
        {
            best = UpgradeScore(state, actor, legal, budget);
            if (maximizing) alpha = Math.Max(alpha, best); else beta = Math.Min(beta, best);
            if (alpha >= beta) return best;
        }
        // Narrow king evasions made some viable defenses look like forced losses.
        // Reserve a wider beam in check; unfinished iterations retain the guarded shallow decision.
        var width = inCheck ? 12 : depth > 0 ?
            (maximizing ? 3 : state.Pieces.Count(p => p.Status == PieceStatus.Alive) >= 36 ? 4 : 6) : 2;
        var candidates = UpgradeCandidates(state, legal, width, budget);
        if (depth == 0 && !inCheck)
            candidates = legal.Where(x => x.CapturedPieceId is not null)
                .OrderByDescending(x => TacticalValue(state.Pieces.Single(p => p.PieceId == x.CapturedPieceId))).Take(2).Select(Move);
        var found = false;
        foreach (var action in candidates)
        {
            // Hết phần ăn thêm vẫn có thể dùng kết quả đã xét khi Tướng an toàn.
            if (budget.SeparateEvasions && depth == 0 && !inCheck && budget.Extensions >= budget.CaptureLimit) break;
            if (!budget.Take(depth == 0 && !forced)) { complete = false; return 0; }
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is null) continue;
            found = true;
            var cost = EdgeCost(state, action, next, history, actor, budget) * (maximizing ? -1 : 1);
            List<ReplayVariationStep>? continuation = variation is null ? null : [];
            var score = Search(next, replies, Math.Max(0, depth - 1), alpha - cost, beta - cost, actor,
                history.Append(state).ToArray(), rules, lineups, budget, out var finished,
                depth == 0 && !forced ? extension - 1 : extension, forced ? evasions - 1 : evasions, continuation);
            if (!finished) { complete = false; return 0; }
            if (next.Result is null && Math.Abs(score) < 1_000_000) score += cost;
            if (maximizing ? score > best : score < best)
            {
                best = score;
                if (variation is not null)
                {
                    variation.Clear();
                    variation.Add(Step(state, action, next));
                    variation.AddRange(continuation!);
                }
            }
            if (maximizing) alpha = Math.Max(alpha, best); else beta = Math.Min(beta, best);
            if (alpha >= beta) break;
        }
        if (!found && inCheck)
        {
            if (budget.EvaluateCheckAtHorizon) return UpgradeScore(state, actor, legal, budget);
            budget.Reason = "no_evasion";
            complete = false;
            return 0;
        }
        return found || depth == 0 ? best : UpgradeScore(state, actor, legal, budget);
    }
}
