using HeroChess.Rules;

namespace HeroChess.Api.Services;

public sealed partial class BotEngine
{
    // Chỉ xét nước thường từ dữ liệu người chơi thấy. Không suy ra an toàn từ ô chưa kịp duyệt.
    public object Advice(GameState source, RulesetSnapshot rules, IReadOnlyDictionary<Side, FrozenLineup> lineups, CancellationToken ct)
    {
        var start = _clock.GetTimestamp();
        var state = MatchTurnRules.Prepare(source.Clone());
        if (!Supports(state)) throw new InvalidDataException("Unsupported hidden position.");
        var actor = state.SideToMove;
        var enemy = actor == Side.Red ? Side.Black : Side.Red;
        state.RiverSnares.RemoveAll(x => x.Owner != actor);
        var threats = _rules.GenerateLegalActions(state, enemy).Where(m => m.CapturedPieceId != null)
            .Select(m => new { attackerId = m.PieceId, pieceId = m.CapturedPieceId }).ToArray();
        var legal = PositionMoves(state, _rules.GenerateLegalActions(state));
        var rows = new List<(LegalMove Move, bool Risk, bool Gain, int Score)>();
        var checkRisks = new List<LegalMove>();
        var nodes = 0;
        bool Stop() => nodes >= 128 || _clock.GetElapsedTime(start).TotalMilliseconds >= 200;
        var baseline = Evaluate(state, actor);
        foreach (var move in legal)
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count > 0 && Stop()) break;
            nodes++;
            var next = Simulate(state, Move(move), rules, lineups, out var replies);
            if (next == null) continue;
            var risk = replies.Any(r => r.CapturedPieceId == move.PieceId);
            var score = Evaluate(next, actor);
            // Phản ứng nguy hiểm nhất trong các nước ăn lại, rồi thử thêm nước đáp trả ưu tiên.
            var captures = replies.Where(r => r.CapturedPieceId != null)
                .OrderByDescending(r => TacticalValue(next.Pieces.Single(p => p.PieceId == r.CapturedPieceId)));
            var responses = captures.Take(2).Concat(replies.Where(r => r.CapturedPieceId == null).Take(1));
            var complete = true;
            var check = false;
            foreach (var reply in responses)
            {
                if (Stop()) { complete = false; break; }
                nodes++;
                var after = Simulate(next, Move(reply), rules, lineups);
                if (after == null) continue;
                check |= _rules.IsInCheck(after, actor);
                score = Math.Min(score, Evaluate(after, actor));
            }
            if (check) checkRisks.Add(move);
            var gain = !check && complete && move.CapturedPieceId != null && !risk && !move.InterceptedByStake && score > baseline;
            // Khi chưa duyệt đủ, vẫn cảnh báo ăn lại nhưng không xếp hạng nước này.
            rows.Add((move, risk, gain, complete ? score : int.MinValue));
        }
        var suggestions = rows.Where(x => x.Score != int.MinValue).OrderByDescending(x => x.Score)
            .ThenBy(x => x.Risk).Take(2).Select(x => x.Move).ToArray();
        return new
        {
            mode = "support", remainingTurns = MatchTurnRules.SupportRemaining(state, actor),
            inCheck = _rules.IsInCheck(state, actor), threats, suggestions, checkRisks,
            risks = rows.Where(x => x.Risk).Select(x => x.Move).ToArray(),
            captures = rows.Where(x => x.Gain).Select(x => x.Move).ToArray(),
            partial = rows.Count < legal.Count || rows.Any(x => x.Score == int.MinValue)
        };
    }
}

