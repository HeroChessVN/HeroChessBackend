using System.Text.Json;
using HeroChess.Rules;

namespace HeroChess.Api.Services;

public sealed partial class BotEngine
{
    public const string ReplayAnalysisProfile = "hard-minimax-replay-v3";

    public const int ReplayNodeLimit = 480;

    public ReplayMoveAnalysis AnalyseReplayMove(GameState original, JsonElement played, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, CancellationToken ct, IReadOnlyList<GameState>? history = null)
    {
        const int width = 8;
        var budget = new SearchBudget(_clock, BotConfiguration.Upgraded("hard"), ct, (ReplayNodeLimit, 550), evaluateCheckAtHorizon: true);
        var state = MatchTurnRules.Prepare(original.Clone());
        var actor = state.SideToMove;
        state.RiverSnares.Clear();
        var branch = (history ?? []).Append(state).ToArray();
        var roots = new List<(SearchOption Root, int Cost, ReplayMoveOption View, bool Played)>();
        foreach (var action in CandidatesForReplay())
        {
            if (!budget.Take()) break;
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is null) continue;
            var isPlayed = JsonElement.DeepEquals(action, played);
            var cost = EdgeCost(state, action, next, history ?? [], actor, budget);
            var score = UpgradeScore(next, actor, replies, budget);
            if (next.Result is null) score -= cost + CaptureRisk(next, replies);
            var first = Step(state, action, next);
            var enemy = actor == Side.Red ? Side.Black : Side.Red;
            var attacks = first.PieceId is { } id && next.Result is null
                ? budget.Legal(next, actor, _rules).Where(move => move.PieceId == id && move.CapturedPieceId.HasValue)
                    .Select(move => move.CapturedPieceId!.Value).Distinct().ToArray()
                : [];
            var escaped = first.PieceId is { } moved && next.Result is null &&
                budget.Legal(state, enemy, _rules).Any(move => move.CapturedPieceId == moved) &&
                !replies.Any(move => move.CapturedPieceId == moved);
            roots.Add((new(action, next, replies, score), cost, new(score, [first], escaped, attacks, true), isPlayed));
        }

        if (roots.Count == 0 || !roots[0].Played)
            throw new InvalidDataException("The stored action cannot be simulated.");

        var actual = roots[0].View;
        var alternatives = roots.Where(root => !root.Played).OrderByDescending(root => root.View.Score).ToArray();
        var alternative = alternatives.FirstOrDefault().View;
        var depth = 1;
        var incomplete = budget.Stop();
        // As in the in-game Hard bot, retain the last iteration in which all compared moves reached the same depth.
        for (var targetDepth = 2; targetDepth <= 3 && !incomplete; targetDepth++)
        {
            budget.CaptureLimit = targetDepth == 2 ? 12 : 32;
            var iteration = new List<(SearchOption Root, int Cost, ReplayMoveOption View, bool Played)>();
            foreach (var candidate in alternatives.Prepend(roots[0]))
            {
                // Equal tactical extension limits for the played move and every alternative.
                budget.ResetExtensions();
                var variation = new List<ReplayVariationStep>();
                var root = candidate.Root;
                var value = Search(root.Next, root.Replies, targetDepth - 1, -2_000_000, 2_000_000,
                    actor, branch, rules, lineups, budget, out var finished, variation: variation);
                if (!finished) { incomplete = true; break; }
                if (Math.Abs(value) < 1_000_000) value -= candidate.Cost;
                iteration.Add((root, candidate.Cost,
                    candidate.View with { Score = value, Variation = [candidate.View.Variation[0], .. variation] }, candidate.Played));
            }
            if (incomplete) break;
            depth = targetDepth;
            actual = iteration[0].View;
            alternatives = iteration.Skip(1).OrderByDescending(root => root.View.Score).ToArray();
            alternative = alternatives.FirstOrDefault().View;
            // ponytail: cap the last iteration to the played move and the best four alternatives.
            if (targetDepth == 2) alternatives = alternatives.Take(4).ToArray();
            if (targetDepth < 3 && budget.Stop()) incomplete = true;
        }

        var recommended = alternative?.Score > actual.Score ? alternative : actual;
        var analysis = new ReplayMoveAnalysis(actual, recommended, roots.Count, budget.Nodes, incomplete)
        {
            CompletedDepth = depth,
            AlternativeScore = alternative?.Score
        };

        return analysis with { Feedback = Feedback() };

        // Chỉ gắn nhận xét khi có bằng chứng trong nhánh đã duyệt, kể cả nước ăn bù.
        string? Feedback()
        {
            if (incomplete || depth < 2 || analysis.ScoreLoss is not int loss) return null;
            if (analysis.Annotation == "!!") return "standout";
            if (loss < 75) return null;
            if (recommended.Score == 1_000_000 && actual.Score != 1_000_000) return "missed_win";
            if (actual.Score == -1_000_000 && recommended.Score != -1_000_000) return "allows_loss";
            int Material(ReplayMoveOption option) => option.Variation.SelectMany(step => step.CapturedPieceIds)
                .Select(id => state.Pieces.Single(piece => piece.PieceId == id))
                .Sum(piece => (piece.Side == actor ? -1 : 1) * TacticalValue(piece));
            var balance = Material(actual);
            var better = Material(recommended);
            if (better <= balance) return null;
            if (balance < 0 && actual.Variation.Length > 1 && actual.Variation[1].CapturedPieceIds.Length > 0)
                return actual.Variation[0].CapturedPieceIds.Length > 0 ? "bad_trade" : "exposed";
            return better > 0 && recommended.Variation[0].CapturedPieceIds.Length > 0 ? "missed_capture" : null;
        }

        IEnumerable<JsonElement> CandidatesForReplay()
        {
            // Always search the actual move, even when Hard would cut it from the beam.
            yield return played;
            foreach (var action in UpgradeCandidates(state, budget.Legal(state, actor, _rules), width, budget)
                         .Where(action => !JsonElement.DeepEquals(action, played)).Take(width - 1))
                yield return action;
        }
    }

    private static ReplayVariationStep Step(GameState before, JsonElement action, GameState after)
    {
        var piece = action.TryGetProperty("pieceId", out var id) ? before.Pieces.FirstOrDefault(p => p.PieceId == id.GetGuid()) : null;
        var survivors = after.Pieces.Where(p => p.Status == PieceStatus.Alive).Select(p => p.PieceId).ToHashSet();
        var captures = before.Pieces.Where(p => p.Status == PieceStatus.Alive && !survivors.Contains(p.PieceId))
            .Select(p => p.PieceId).ToArray();
        return new(before.SideToMove, action, piece?.PieceId, piece?.HeroName, piece?.Position, after.Pieces.FirstOrDefault(p => p.PieceId == piece?.PieceId)?.Position, captures);
    }
}

public sealed record ReplayVariationStep(Side Side, JsonElement Action, Guid? PieceId, string? HeroName, BoardPoint? From, BoardPoint? To, Guid[] CapturedPieceIds);
public sealed record ReplayMoveOption(int? Score, ReplayVariationStep[] Variation, bool EscapedCapture, Guid[] ThreatenedPieceIds, bool Completed);
public sealed record ReplayMoveAnalysis(ReplayMoveOption Played, ReplayMoveOption? Recommended, int ComparedOptions, int Nodes, bool BudgetExhausted, string ProfileVersion = BotEngine.ReplayAnalysisProfile)
{
    public string? Feedback { get; init; }
    public int CompletedDepth { get; init; }
    public int? AlternativeScore { get; init; }

    public string? Annotation => Rating switch
    {
        5 when CompletedDepth >= 2 && ComparedOptions > 1 && Played.Score - AlternativeScore >= 150 => "!!",
        5 => "!",
        4 => "=",
        3 => "?!",
        2 => "?",
        1 => "??",
        _ => null
    };

    public int? ScoreLoss =>
        Played is { Completed: true, Score: int playedScore } &&
        Recommended is { Completed: true, Score: int recommendedScore } &&
        ComparedOptions > 1 && Feedback is not ("hidden_trap" or "support")
            ? Math.Max(0, recommendedScore - playedScore)
            : null;

    // ponytail: fixed thresholds in engine score units. Calibrate against real HeroChess replays when available.
    public int? Rating => ScoreLoss switch
    {
        null => null,
        < 25 => 5,
        < 75 => 4,
        < 150 => 3,
        < 300 => 2,
        _ => 1
    };
}
