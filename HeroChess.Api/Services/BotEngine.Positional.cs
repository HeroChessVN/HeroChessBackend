using System.Text;
using System.Text.Json;
using HeroChess.Rules;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

/// <summary>
/// Phần tìm kiếm vị trí của BotEngine: chọn beam đa dạng, minimax hai ply chọn lọc, điểm phòng thủ/phát triển và phạt
/// lặp.
/// </summary>
public sealed partial class BotEngine
{
    /// <summary>
    /// Phần tìm kiếm vị trí của BotEngine: chọn beam đa dạng, minimax hai ply chọn lọc, điểm phòng thủ/phát triển và phạt
    /// lặp.
    /// </summary>
    private sealed record SearchOption(JsonElement Action, GameState Next, IReadOnlyList<LegalMove> Replies, int Score);

    // Selective two-ply minimax. Finish a whole iteration before replacing its shallow result.
    private IReadOnlyList<SearchOption> SearchPosition(GameState state, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, IReadOnlyList<GameState> history,
        int width, int replyWidth, Side observer, Func<bool> stop, ref int nodes, out int depth, CancellationToken ct)
    {
        depth = 0;
        if (state.Result is not null) return [];
        var actor = state.SideToMove;
        var legal = _rules.GenerateLegalActions(state);
        var moves = PositionMoves(state, legal);
        var roots = new List<SearchOption>();
        var firstAtRisk = false;
        var candidates = PositionCandidates(state, moves, width);
        if (moves.Count == 0 && MatchCommandService.FindLegalSkillAction(state, _rules, dispatcher) is { } onlySkill)
            candidates = new[] { onlySkill }.Concat(candidates);
        foreach (var action in candidates.DistinctBy(a => a.GetRawText()))
        {
            ct.ThrowIfCancellationRequested();
            // A soft cutoff must still leave one rules-validated action, including skill-only turns.
            if (roots.Count > 0 && stop() && !(roots.Count == 1 && firstAtRisk)) break;
            nodes++;
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is null) continue;
            if (roots.Count == 0) firstAtRisk = ImmediateCaptureLoss(next, replies) > 0;
            var score = PositionScore(next, actor, replies);
            if (next.Result is null) score -= ActionCost(action) + RepeatCost(next, history, observer);
            if (next.Result is null)
            {
                // Use the existing bounded exchange probe, not both an exchange penalty and another capture penalty.
                var loss = stop() ? ImmediateCaptureLoss(next, replies) :
                    ExchangeLoss(next, replies, Evaluate(next, actor), actor, rules, lineups, stop, ref nodes, ct);
                // A clean defense is preferable to a small positional gain that still offers an exchange.
                score -= loss + (replies.Any(m => m.CapturedPieceId is not null) ? 24 : 0);
            }
            roots.Add(new(action, next, replies, score));
            if (roots.Count >= width) break;
        }
        if (roots.Count == 0) return [];
        depth = 1;
        var shallow = roots.OrderByDescending(x => x.Score).ToArray();
        if (stop()) return shallow;
        var refined = new List<SearchOption>();
        var alpha = int.MinValue;
        // ponytail: refine only the stronger half of the beam; widen after profiling the target VM.
        foreach (var root in shallow.Take(Math.Max(2, width / 2)))
        {
            if (root.Next.Result is not null) { refined.Add(root); alpha = Math.Max(alpha, root.Score); continue; }
            var worst = int.MaxValue;
            var rootCost = ActionCost(root.Action) + RepeatCost(root.Next, history, observer);
            var branch = history.Append(state).ToArray();
            // Captures were evaluated with countercaptures by ExchangeLoss; do not score them again as an unanswerable loss.
            var replies = PositionCandidates(root.Next, PositionMoves(root.Next, root.Replies.Where(m => m.CapturedPieceId is null).ToArray()), replyWidth);
            var attempts = 0;
            foreach (var response in replies)
            {
                if (stop()) return shallow;
                ct.ThrowIfCancellationRequested();
                nodes++;
                var after = Simulate(root.Next, response, rules, lineups, out var following);
                if (after is null) continue;
                attempts++;
                var score = PositionScore(after, actor, following);
                if (after.Result is null)
                    score += ActionCost(response) + RepeatCost(after, branch, observer) - rootCost;
                worst = Math.Min(worst, score);
                if (worst <= alpha || attempts >= replyWidth) break; // alpha-beta cutoff on the minimizing reply
            }
            // Retain the shallow exchange guard if captures were omitted by the bounded reply list.
            var value = worst == int.MaxValue ? root.Score : Math.Min(root.Score, worst);
            refined.Add(root with { Score = value });
            alpha = Math.Max(alpha, value);
        }
        depth = 2;
        return refined.OrderByDescending(x => x.Score).ToArray();
    }

    // PositionMoves: Xếp nước theo tránh Cọc, ăn quân, cứu quân bị đe dọa và cải thiện vị trí trước khi cắt beam.
    private IReadOnlyList<LegalMove> PositionMoves(GameState state, IReadOnlyList<LegalMove> legal)
    {
        var enemy = state.SideToMove == Side.Red ? Side.Black : Side.Red;
        var endangered = _rules.GenerateLegalActions(state, enemy).Where(x => x.CapturedPieceId is not null)
            .Select(x => x.CapturedPieceId!.Value).ToHashSet();
        return legal.OrderBy(x => x.InterceptedByStake)
            .ThenByDescending(x => x.CapturedPieceId is not null ? 1000 + state.Pieces.Single(p => p.PieceId == x.CapturedPieceId).SetupPoints * 100 :
                (endangered.Contains(x.PieceId) ? 80 : 0) + PositionValue(state.Pieces.Single(p => p.PieceId == x.PieceId), x.To) -
                PositionValue(state.Pieces.Single(p => p.PieceId == x.PieceId), x.From))
            .ThenBy(x => x.From.X).ThenBy(x => x.From.Y).ThenBy(x => x.To.X).ThenBy(x => x.To.Y).ToArray();
    }

    // PositionCandidates: Dành chỗ cho các quân khác nhau, nước ăn và skill trong beam; giảm tình trạng nhiều nước của một Xe lấn hết ứng viên.
    private IEnumerable<JsonElement> PositionCandidates(GameState state, IReadOnlyList<LegalMove> moves, int width)
    {
        // Reserve distinct pieces and skills rather than filling the beam with one rook's coordinates.
        var quiet = moves.Where(m => m.CapturedPieceId is null).DistinctBy(x => x.PieceId).Take(Math.Max(1, width / 2)).ToArray();
        foreach (var move in quiet) yield return Move(move);
        var captures = moves.Where(m => m.CapturedPieceId is not null).Take(2).ToArray();
        var skills = PositionSkills(state).Take(2).ToArray();
        for (var i = 0; i < 2; i++)
        {
            if (i < captures.Length) yield return Move(captures[i]);
            if (i < skills.Length) yield return skills[i];
        }
        var selected = quiet.Concat(captures).ToArray();
        foreach (var move in moves.Except(selected)) yield return Move(move);
    }

    // PositionSkills: Ưu tiên mục tiêu skill bảo vệ quân hoặc chặn đường ăn thẳng; đây là xếp hạng heuristic, không thay kiểm tra luật.
    private IEnumerable<JsonElement> PositionSkills(GameState state)
    {
        var enemy = state.SideToMove == Side.Red ? Side.Black : Side.Red;
        var captures = _rules.GenerateLegalActions(state, enemy).Where(m => m.CapturedPieceId is not null).ToArray();
        var candidates = ActionSkillCandidates(state).Select(a => (Action: a, Score: Benefit(a))).ToArray();
        // One useful target per ready skill before its other targets.
        var ordered = candidates.OrderByDescending(a => a.Score).ToArray();
        var first = ordered.DistinctBy(a => a.Action.GetProperty("type").GetString() == "hero_active"
            ? a.Action.GetProperty("pieceId").ToString() : a.Action.GetProperty("slot").ToString()).ToArray();
        return first.Concat(ordered.Except(first)).Select(a => a.Action);

        // Ước lượng giá trị bảo vệ của target skill từ quân đang bị ăn hoặc đường ăn thẳng có thể bị chặn; chỉ dùng xếp ứng viên.
        int Benefit(JsonElement action)
        {
            if (!action.TryGetProperty("target", out var target)) return 0;
            if (target.TryGetProperty("pieceId", out var id))
                return captures.Where(m => m.CapturedPieceId == id.GetGuid()).Select(m => Value(m)).DefaultIfEmpty(-1).Max();
            if (!target.TryGetProperty("position", out var pos)) return 0;
            var point = new BoardPoint(pos.GetProperty("x").GetInt32(), pos.GetProperty("y").GetInt32());
            return captures.Where(m => m.From.X == m.To.X && point.X == m.From.X && Between(point.Y, m.From.Y, m.To.Y) ||
                m.From.Y == m.To.Y && point.Y == m.From.Y && Between(point.X, m.From.X, m.To.X))
                .Select(Value).DefaultIfEmpty(-1).Max();
        }
        // Cho điểm quân đang bị đe dọa: Tướng 1.000, các quân khác SP nhân 100; dùng xếp target phòng thủ.
        int Value(LegalMove capture) => state.Pieces.Single(p => p.PieceId == capture.CapturedPieceId) is { Class: PieceClass.General } ? 1000 :
            state.Pieces.Single(p => p.PieceId == capture.CapturedPieceId).SetupPoints * 100;
        // Kiểm số nguyên nằm hẳn giữa hai đầu mút, dùng xác định ô skill có chắn đường ăn ngang/dọc hay không.
        static bool Between(int n, int a, int b) => n > Math.Min(a, b) && n < Math.Max(a, b);
    }

    // PositionValue: Tính điểm phát triển và trung tâm theo loại quân, hướng tiến của phe; dùng cho move ordering và đánh giá Hard/Lam Sơn.
    private static int PositionValue(PieceState p, BoardPoint position)
    {
        var advance = p.Side == Side.Red ? position.Y : 9 - position.Y;
        var center = 4 - Math.Abs(position.X - 4);
        return p.Class switch
        {
            PieceClass.Horse => center * 3 + Math.Min(advance, 5) * 3,
            PieceClass.Rook => center + Math.Min(advance, 6) * 2,
            PieceClass.Cannon => center * 2 + Math.Min(advance, 5),
            PieceClass.Soldier => advance * 2 + (advance >= 5 ? center * 2 : 0),
            PieceClass.Advisor or PieceClass.Elephant => Math.Min(advance, 4),
            _ => 0
        };
    }

    // PositionScore: Cộng Evaluate với vị trí, mobility, root và ô thoát Tướng có chặn mức; dùng chung cho Hard và Lam Sơn.
    private int PositionScore(GameState state, Side actor, IReadOnlyList<LegalMove> replies)
    {
        if (state.Result is not null) return Evaluate(state, actor);
        var score = Evaluate(state, actor);
        foreach (var side in new[] { Side.Red, Side.Black })
        {
            var pieces = state.Pieces.Where(p => p.Side == side && p.Status == PieceStatus.Alive && p.Position is not null).ToArray();
            var positional = pieces.Sum(p => PositionValue(p, p.Position!.Value) - (p.Class switch
            {
                PieceClass.Horse => 3, PieceClass.Cannon => 4, PieceClass.Soldier => 6, _ => 0
            }));
            // Keep development and mobility small relative to major-piece material.
            positional = Math.Min(60, positional);
            var mobility = side == state.SideToMove ? replies : _rules.GenerateLegalActions(state, side);
            positional += Math.Min(20, mobility.Count / 2);
            positional -= pieces.Where(p => p.Effects.Any(e => e.Code == FactionSkillHandler.Rooted && e.RemainingTurns > 0))
                .Sum(p => Math.Min(20, p.SetupPoints * 3));
            var general = pieces.FirstOrDefault(p => p.Class == PieceClass.General);
            if (general is not null)
            {
                var escapes = mobility.Count(m => m.PieceId == general.PieceId && !m.InterceptedByStake);
                positional += Math.Min(8, escapes * 2);
            }
            score += side == actor ? positional : -positional;
        }
        return score;
    }

    // ActionCost: Trừ chi phí cơ hội khi tiêu lượt cho skill: team skill 18, active Hero 8, move 0; không tự cấm skill trong thế yên.
    private static int ActionCost(JsonElement action)
    {
        var type = action.GetProperty("type").GetString();
        if (type == "move") return 0;
        // Opportunity cost: spend a ready skill only when its simulated benefit exceeds a quiet move.
        return type == "team_skill" ? 18 : 8;
    }

    // RepeatCost: Phạt thế lặp trong tám state gần nhất, mỗi lần 16 tối đa 48; không tạo luật hòa vì lặp nước.
    private static int RepeatCost(GameState next, IReadOnlyList<GameState> history, Side observer)
    {
        if (next.Result is not null) return 0;
        var key = PositionKey(next, observer);
        return Math.Min(48, history.TakeLast(8).Count(p => PositionKey(p, observer) == key) * 16);
    }

    // PositionKey: Rút gọn thế nhìn từ observer để so lặp, bỏ độ lớn một số timer và bẫy đối thủ; không dùng làm hash xác thực.
    private static string PositionKey(GameState state, Side observer)
    {
        var text = new StringBuilder().Append(state.SideToMove).Append('|');
        foreach (var p in state.Pieces.Where(p => p.Status == PieceStatus.Alive).OrderBy(p => p.PieceId))
        {
            text.Append(p.PieceId).Append(':').Append(p.Position).Append(':');
            foreach (var effect in p.Effects.Where(e => e.RemainingTurns is null or > 0).OrderBy(e => e.Code)) text.Append(effect.Code).Append(',');
            foreach (var trait in p.TraitState.OrderBy(t => t.Key))
            {
                if (trait.Key == SkillKeys.HeroCooldownStartedAtTurnKey) continue;
                text.Append(trait.Key).Append('=');
                if (trait.Key is SkillKeys.HeroCooldownRemainingKey or SkillKeys.QuangTrungCooldownRemainingKey) text.Append(trait.Value is not > 0);
                else text.Append(trait.Value);
                text.Append(',');
            }
            text.Append(';');
        }
        foreach (var o in state.Obstacles.OrderBy(o => o.Position.X).ThenBy(o => o.Position.Y)) text.Append(o.Position).Append(o.Kind);
        foreach (var trap in state.RiverSnares.Where(t => t.Owner == observer && t.ExpiresAt > state.TurnIndex)
            .OrderBy(t => t.Position.X).ThenBy(t => t.Position.Y)) text.Append("trap:").Append(trap.Position);
        foreach (var effect in state.EffectInstances.Where(e => e.RemainingDuration > 0).OrderBy(e => e.CreationOrder))
        {
            text.Append(effect.Code).Append(effect.State).Append(effect.PendingController);
            foreach (var pair in effect.PositionControllers.OrderBy(p => p.Key.X).ThenBy(p => p.Key.Y)) text.Append(pair.Key).Append(pair.Value);
        }
        foreach (var pair in state.SkillStates.OrderBy(p => p.Key))
            foreach (var skill in pair.Value.OrderBy(s => s.SlotNo)) text.Append(pair.Key).Append(skill.SlotNo).Append(skill.CooldownRemaining == 0).Append(skill.UsesRemaining);
        // Timer magnitudes deliberately ignored: discourage shuffling while waiting, without declaring a rules draw.
        return text.ToString();
    }
}
