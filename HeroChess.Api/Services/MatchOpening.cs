using System.Text.Json;
using HeroChess.Api.Data;
using HeroChess.Api.Infrastructure;

namespace HeroChess.Api.Services;

internal static class MatchOpening
{
    internal static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);
    // Three one-second beats, the 720 ms start banner, and a delivery margin for the schedule.
    private static readonly TimeSpan CountdownLead = TimeSpan.FromMilliseconds(4720);
    private const string WantsCountdownKey = "openingCountdown";
    private const string ReadyKey = "openingBoardReady";
    private const string StartsAtKey = "openingStartsAt";

    internal static void Confirm(MatchParticipant participant, bool waitForCountdown) =>
        Set(participant, WantsCountdownKey, waitForCountdown);

    internal static bool WantsCountdown(MatchParticipant participant) => Flag(participant, WantsCountdownKey);

    internal static void Ready(MatchParticipant participant)
    {
        if (!Flag(participant, ReadyKey)) Set(participant, ReadyKey, true);
    }

    internal static bool AllReady(GameMatch match) =>
        match.Participants.All(p => !WantsCountdown(p) || Flag(p, ReadyKey));

    internal static void Schedule(GameMatch match, MatchState state, DateTimeOffset now)
    {
        var startsAt = now + CountdownLead;
        Set(match.Participants.Single(p => p.Side == "red"), StartsAtKey, startsAt);
        match.StartedAt = startsAt;
        state.TurnDeadlineAt = startsAt.AddSeconds(GameJson.Read<RulesetSnapshot>(match.RulesetSnapshot).TurnSeconds);
        state.UpdatedAt = now;
    }

    internal static DateTimeOffset? StartsAt(IEnumerable<MatchParticipant> participants, int version)
    {
        if (version != 0) return null;
        var red = participants.FirstOrDefault(p => p.Side == "red");
        return red is not null && red.Stats.RootElement.TryGetProperty(StartsAtKey, out var value) &&
            value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) ? time : null;
    }

    internal static bool Held(MatchState state, IEnumerable<MatchParticipant> participants, DateTimeOffset now) =>
        state.Version == 0 && (state.TurnDeadlineAt is null || StartsAt(participants, state.Version) > now);

    private static bool Flag(MatchParticipant participant, string key) =>
        participant.Stats.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static void Set<T>(MatchParticipant participant, string key, T value)
    {
        var stats = GameJson.Read<Dictionary<string, JsonElement>>(participant.Stats);
        stats[key] = GameJson.Element(value);
        participant.Stats = GameJson.Document(stats);
    }
}
