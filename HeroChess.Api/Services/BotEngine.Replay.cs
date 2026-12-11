using System.Text.Json;
using HeroChess.Rules;

namespace HeroChess.Api.Services;

public sealed partial class BotEngine
{
    public const string ReplayAnalysisProfile = "selective-replay-three-ply-v1";
    public ReplayMoveAnalysis AnalyseReplayMove(GameState original, JsonElement played, RulesetSnapshot rules,
        IReadOnlyDictionary<Side, FrozenLineup> lineups, CancellationToken ct)
    {
        const int width = 8, replyWidth = 4, continuationWidth = 4, nodeLimit = 180;
        var started = _clock.GetTimestamp();
        var nodes = 0;
        var state = MatchTurnRules.Prepare(original.Clone());
        var actor = state.SideToMove;
        // Search both sides with the same public information as the replay board.
        state.RiverSnares.Clear();
        var actual = Analyse(played) ?? throw new InvalidDataException("The stored action cannot be simulated.");
        var best = actual;
        var options = 1;
        var exhausted = Stop();
        if (!exhausted && actual.Completed)
        {
            foreach (var action in PositionCandidates(state, PositionMoves(state, _rules.GenerateLegalActions(state)), width)
                         .DistinctBy(a => a.GetRawText()).Where(a => !JsonElement.DeepEquals(a, played)).Take(width - 1))
            {
                if (Stop()) { exhausted = true; break; }
                var option = Analyse(action);
                if (option is null) continue;
                if (!option.Completed) { exhausted = true; break; }
                options++;
                if (option.Score > best.Score) best = option;
            }
        }

        return new(actual.Completed ? actual : actual with { Score = null }, best.Completed ? best : null, options, nodes, exhausted || !actual.Completed);

        bool Stop()
        {
            ct.ThrowIfCancellationRequested();
            return nodes >= nodeLimit || _clock.GetElapsedTime(started).TotalMilliseconds >= 500;
        }

        ReplayMoveOption? Analyse(JsonElement action)
        {
            ct.ThrowIfCancellationRequested();
            nodes++;
            var next = Simulate(state, action, rules, lineups, out var replies);
            if (next is null) return null;
            var first = Step(state, action, next);
            var score = PositionScore(next, actor, replies);
            var line = new[] { first };
            var movedId = first.PieceId;
            var threatenedBefore = movedId is not null && _rules.GenerateLegalActions(state, actor == Side.Red ? Side.Black : Side.Red)
                .Any(move => move.CapturedPieceId == movedId);
            var attacks = movedId is not null && next.Result is null
                ? _rules.GenerateLegalActions(next, actor).Where(move => move.PieceId == movedId && move.CapturedPieceId.HasValue)
                    .Select(move => move.CapturedPieceId!.Value).Distinct().ToArray()
                : [];
            var stillThreatened = movedId is not null && replies.Any(move => move.CapturedPieceId == movedId);
            if (next.Result is not null || next.SideToMove == actor)
                return new(score, line, threatenedBefore && !stillThreatened && next.Result is null, attacks, true);

            var worst = int.MaxValue;
            foreach (var response in Branch(next, replies, replyWidth))
            {
                if (Stop()) return new(null, [first], threatenedBefore && !stillThreatened, attacks, false);
                nodes++;
                var after = Simulate(next, response, rules, lineups, out var counters);
                if (after is null) continue;
                var reply = Step(next, response, after);
                var replyScore = PositionScore(after, actor, counters);
                ReplayVariationStep? counter = null;
                if (after.Result is null && after.SideToMove == actor)
                {
                    var highest = int.MinValue;
                    foreach (var follow in Branch(after, counters, continuationWidth))
                    {
                        if (Stop()) return new(null, [first], threatenedBefore && !stillThreatened, attacks, false);
                        nodes++;
                        var final = Simulate(after, follow, rules, lineups, out var following);
                        if (final is null) continue;
                        var value = PositionScore(final, actor, following) - (final.Result is null && final.SideToMove != actor ? ImmediateCaptureLoss(final, following) : 0);
                        if (value <= highest) continue;
                        highest = value;
                        counter = Step(after, follow, final);
                    }
                    if (counter is not null) replyScore = highest;
                }
                if (replyScore >= worst) continue;
                worst = replyScore;
                line = counter is null ? [first, reply] : [first, reply, counter];
            }

            return new(worst == int.MaxValue ? score : worst, line, threatenedBefore && !stillThreatened, attacks, true);
        }
    }

    // ponytail: use a selective beam with two reserved captures. Increase widths only after measuring replay CPU.
    private IEnumerable<JsonElement> Branch(GameState state, IReadOnlyList<LegalMove> moves, int width)
    {
        var captures = OrderMoves(state, moves.Where(move => move.CapturedPieceId.HasValue).ToArray()).Take(2).Select(Move);
        return captures.Concat(PositionCandidates(state, PositionMoves(state, moves), width))
            .DistinctBy(action => action.GetRawText()).Take(width);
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
public sealed record ReplayMoveAnalysis(ReplayMoveOption Played, ReplayMoveOption? Recommended, int ComparedOptions, int Nodes, bool BudgetExhausted, string ProfileVersion = BotEngine.ReplayAnalysisProfile);
