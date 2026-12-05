using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;

namespace HeroChess.Rules.Effects;

/// <summary>
/// Represents one active Effect in the game.
///
/// Invariants (enforced by EffectFactory):
/// - EffectId, Creator, CreationOrder are set once at creation and never mutated.
/// - Duration is set once at creation and never mutated.
/// - RemainingDuration is initialized to Duration and counts down; it is never reset
///   by control transfer or disabling.
/// - Every position in TargetPositions has an entry in PositionControllers.
/// - State is Active | Disabled | Ended.
/// </summary>
public sealed class EffectInstance
{
    /// <summary>
    /// Unique identifier for this Effect within a match. Assigned once; never changes.
    /// </summary>
    public Guid EffectId { get; init; }

    /// <summary>
    /// Stable identifier for the effect kind.
    /// </summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>
    /// The Skill that produced this Effect.
    /// </summary>
    public Guid SkillId { get; init; }

    /// <summary>
    /// The Side that created this Effect. Immutable — NEVER changes after creation.
    /// </summary>
    public Side Creator { get; init; }

    /// <summary>
    /// Maps each affected board position to the Side currently controlling that portion.
    /// Key = position, Value = Side currently controlling this portion.
    /// Every position in TargetPositions has an entry here.
    /// Mutable — updated by control transfer operations.
    /// </summary>
    [JsonConverter(typeof(PositionControllersJsonConverter))]
    public Dictionary<BoardPoint, Side> PositionControllers { get; set; } = new();

    /// <summary>
    /// Reserved snapshot field; no supported skill performs pending control transfers.
    /// </summary>
    public Side? PendingController { get; set; }

    /// <summary>
    /// Monotonic counter assigned at creation. Immutable — never changes.
    /// </summary>
    public int CreationOrder { get; init; }

    /// <summary>
    /// Current state: Active | Disabled | Ended.
    /// </summary>
    public EffectStateValue State { get; set; }

    /// <summary>
    /// The total duration of this Effect, measured in player turns.
    /// Set at creation per Skill rules. Immutable — never changes.
    /// </summary>
    public int Duration { get; init; }
    public int? CreatedAtTurn { get; init; }

    /// <summary>
    /// Remaining shared duration of this Effect.
    /// Initialized to Duration at creation.
    /// Counts down at the start of each subsequent shared board turn.
    /// RemainingDuration never resets on transfer or disabling.
    /// </summary>
    public int RemainingDuration { get; set; }

    /// <summary>
    /// All board positions this Effect covers.
    /// Persisted as explicit board intersections.
    /// </summary>
    public IReadOnlyList<BoardPoint> TargetPositions { get; init; } = Array.Empty<BoardPoint>();

    /// <summary>
    /// Skill-dependent payload. Key = string, value = object? for flexibility.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Payload { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    // PayloadString: Đọc trường chuỗi từ payload hiệu ứng cho engine và handler, không tự thực hiện hiệu ứng.
    public string? PayloadString(string key) => Payload.TryGetValue(key, out var value) ? value switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
        _ => null
    } : null;

    // PayloadGuid: Đọc GUID từ payload hiệu ứng khi handler cần liên kết tới quân hoặc đối tượng nguồn.
    public Guid? PayloadGuid(string key) => Payload.TryGetValue(key, out var value) ? value switch
    {
        Guid id => id,
        JsonElement { ValueKind: JsonValueKind.String } json when json.TryGetGuid(out var id) => id,
        _ => null
    } : null;

    /// <summary>
    /// Creates a deep clone of this EffectInstance.
    /// All fields are copied; collections are cloned to avoid shared references.
    /// </summary>
    public EffectInstance Clone()
    {
        var copy = new EffectInstance
        {
            EffectId = EffectId,
            Code = Code,
            SkillId = SkillId,
            Creator = Creator,
            CreationOrder = CreationOrder,
            State = State,
            Duration = Duration,
            CreatedAtTurn = CreatedAtTurn,
            RemainingDuration = RemainingDuration,
            TargetPositions = new List<BoardPoint>(TargetPositions),
            Payload = new Dictionary<string, object?>(Payload, StringComparer.Ordinal),
            PendingController = PendingController
        };
        foreach (var kvp in PositionControllers)
            copy.PositionControllers[kvp.Key] = kvp.Value;
        return copy;
    }
}

/// <summary>
/// Chuyển Dictionary với khóa BoardPoint thành dạng JSON và đọc lại khi lưu/đọc snapshot hiệu ứng.
/// </summary>
public sealed class PositionControllersJsonConverter : JsonConverter<Dictionary<BoardPoint, Side>>
{
    // Read: Đọc bản đồ tọa độ và phe điều khiển từ JSON snapshot vào Dictionary có key BoardPoint cho effect system.
    public override Dictionary<BoardPoint, Side> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        var controllers = new Dictionary<BoardPoint, Side>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException();
            var parts = (reader.GetString() ?? string.Empty).Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)) throw new JsonException("Invalid board position key.");
            reader.Read();
            controllers.Add(new BoardPoint(x, y), JsonSerializer.Deserialize<Side>(ref reader, options));
        }
        return controllers;
    }

    // Write: Ghi Dictionary tọa độ/phe sang định dạng JSON ổn định để snapshot có thể lưu và đọc lại.
    public override void Write(Utf8JsonWriter writer, Dictionary<BoardPoint, Side> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (position, side) in value)
        {
            writer.WritePropertyName(FormattableString.Invariant($"{position.X},{position.Y}"));
            JsonSerializer.Serialize(writer, side, options);
        }
        writer.WriteEndObject();
    }
}
