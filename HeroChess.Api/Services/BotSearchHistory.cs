using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;
using HeroChess.Rules;
using Microsoft.EntityFrameworkCore;

namespace HeroChess.Api.Services;

public static class BotSearchHistory
{
    public static async Task<IReadOnlyList<GameState>> LoadAsync(AppDbContext db, Guid matchId, int head, CancellationToken ct)
    {
        // ponytail: one bounded read of 16 snapshots; history outside this window is omitted, never a discarded Undo branch.
        var rows = await db.MatchActions.AsNoTracking().Where(a => a.MatchId == matchId && a.SequenceNo <= head)
            .OrderByDescending(a => a.SequenceNo).Take(16)
            .Select(a => new MatchAction { SequenceNo = a.SequenceNo, Kind = a.Kind, StateAfter = a.StateAfter, ResolvedEvents = a.ResolvedEvents }).ToListAsync(ct);
        return FromActions(rows, head);
    }

    public static IReadOnlyList<GameState> FromActions(IReadOnlyList<MatchAction> rows, int head)
    {
        var bySequence = rows.ToDictionary(a => a.SequenceNo);
        var history = new List<GameState>();
        while (head > 0 && history.Count < 8 && bySequence.TryGetValue(head, out var row))
        {
            if (row.Kind == "undo")
            {
                var entry = row.ResolvedEvents.RootElement.ValueKind == JsonValueKind.Array
                    ? row.ResolvedEvents.RootElement.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object &&
                        e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.ValueEquals("match.undone")) : default;
                if (entry.ValueKind == JsonValueKind.Undefined || !entry.TryGetProperty("targetSequence", out var target) ||
                    target.ValueKind != JsonValueKind.Number || !target.TryGetInt32(out var sequence) || sequence < 0 || sequence >= head) break;
                head = sequence;
                continue;
            }
            history.Add(GameJson.Read<GameState>(row.StateAfter));
            head--;
        }
        history.Reverse();
        return history;
    }
}
