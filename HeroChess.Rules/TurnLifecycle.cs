namespace HeroChess.Rules;
using HeroChess.Rules.Effects;
using HeroChess.Rules.Skills;

/// <summary>
/// Advances cooldowns, effects, traps and obstacles at the start of a shared turn.
/// The caller checks ProcessedTurns and persists the cloned result exactly once.
/// Newly created timers start ticking on a subsequent turn.
/// </summary>
public static class TurnLifecycle
{
    /// <summary>
    /// Trạng thái sau xử lý đầu lượt cùng các sự kiện hết hiệu ứng, gỡ vật cản và giảm hồi chiêu để caller lưu/phát đồng
    /// bộ.
    /// </summary>
    public sealed record LifecycleResult(
        GameState State,
        IReadOnlyList<EffectExpiredEvent> ExpiredEffects,
        IReadOnlyList<ObstacleRemovedEvent> RemovedStakes,
        IReadOnlyList<CooldownDecrementedEvent> DecrementedCooldowns);

    /// <summary>
    /// Sự kiện một hiệu ứng kết thúc do hết thời gian trong TurnLifecycle, kèm định danh hiệu ứng/kỹ năng và bên tạo.
    /// </summary>
    public sealed record EffectExpiredEvent(Guid EffectId, Guid SkillId, Side Creator, string Code);
    /// <summary>
    /// Sự kiện gỡ vật cản trong vòng đời lượt, có ID, vị trí, loại và liên kết hiệu ứng nếu có.
    /// </summary>
    public sealed record ObstacleRemovedEvent(Guid ObstacleId, BoardPoint Position, string Kind, Guid? EffectId);
    /// <summary>
    /// Sự kiện giảm hồi chiêu của một slot skill theo bên và giá trị còn lại; caller dùng để ghi/phát thay đổi lượt.
    /// </summary>
    public sealed record CooldownDecrementedEvent(Side Side, int SlotNo, Guid SkillId, int NewCooldown);

    // Apply: Clone rồi giảm CD, hiệu ứng, bẫy và vật cản theo một lượt chung; caller đánh dấu ProcessedTurns và lưu để không tick hai lần.
    public static LifecycleResult Apply(GameState state, Side sideToMove)
    {
        var next = state.Clone();
        var expiredEffects = new List<EffectExpiredEvent>();
        var removedStakes = new List<ObstacleRemovedEvent>();
        var decrementedCooldowns = new List<CooldownDecrementedEvent>();

        // Cooldown uses shared board turns: each new turn advances both sides' skills.
        foreach (var (owner, skillList) in next.SkillStates)
        {
            for (var i = 0; i < skillList.Count; i++)
            {
                var skill = skillList[i];
                if (skill.CooldownRemaining > 0 && SkillTiming.Tick(next, skill.CooldownStartedAtTurn))
                {
                    var newCooldown = skill.CooldownRemaining - 1;
                    // Replace with a new SkillState (record is immutable after construction).
                    skillList[i] = skill with { CooldownRemaining = newCooldown };
                    // Only emit event if the cooldown didn't expire (newCooldown > 0).
                    // If it expired, the next turn it will simply be 0 and won't decrement further.
                    if (newCooldown > 0)
                    {
                        decrementedCooldowns.Add(new CooldownDecrementedEvent(
                            owner, skill.SlotNo, skill.SkillId, newCooldown));
                    }
                }
            }
        }

        foreach (var piece in next.Pieces)
        {
            if (!piece.TraitState.TryGetValue(SkillKeys.QuangTrungCooldownRemainingKey, out var cooldown) || cooldown is not > 0 ||
                !SkillTiming.Tick(next, piece.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownStartedAtTurnKey)))
                continue;
            piece.TraitState[SkillKeys.QuangTrungCooldownRemainingKey] = cooldown - 1;
            if (cooldown == 1)
                piece.TraitState[SkillKeys.QuangTrungCooldownKey] = 1;
        }
        foreach (var piece in next.Pieces)
        {
            if (piece.TraitState.TryGetValue(SkillKeys.HeroCooldownRemainingKey, out var cooldown) && cooldown is > 0 &&
                SkillTiming.Tick(next, piece.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownStartedAtTurnKey)))
                piece.TraitState[SkillKeys.HeroCooldownRemainingKey] = cooldown - 1;
        }
        foreach (var piece in next.Pieces)
        {
            for (var i = piece.Effects.Count - 1; i >= 0; i--)
            {
                var effect = piece.Effects[i];
                if (effect.Code is not (SkillKeys.ShieldEffect or FactionSkillHandler.Rooted or FactionSkillHandler.Rally) ||
                    effect.RemainingTurns is not > 0 || !SkillTiming.Tick(next, effect.CreatedAtTurn)) continue;
                if (effect.RemainingTurns == 1) piece.Effects.RemoveAt(i);
                else piece.Effects[i] = effect with { RemainingTurns = effect.RemainingTurns - 1 };
            }
        }

        next.RiverSnares.RemoveAll(trap => trap.ExpiresAt <= next.TurnIndex);

        // Step 2: Decrement active or disabled effects on every shared board turn.
        // RemainingDuration is never reset by control transfer or disabling.
        // Disabled Effects continue their timers — Disabled ≠ Ended (§9.2).
        foreach (var effect in next.EffectInstances)
        {
            if (effect.State != EffectStateValue.Ended && effect.RemainingDuration > 0 && SkillTiming.Tick(next, effect.CreatedAtTurn))
            {
                effect.RemainingDuration -= 1;
                if (effect.RemainingDuration == 0)
                {
                    effect.State = EffectStateValue.Ended;
                    expiredEffects.Add(new EffectExpiredEvent(
                        effect.EffectId, effect.SkillId, effect.Creator, effect.Code));
                }
            }
        }

        // Step 3: Decrement obstacle lifetime on every shared board turn.
        // Applies to timed stakes, Thành, Rào and hero-created obstacles.
        // The placer metadata still tracks ownership; it no longer controls the timer.
        var j = 0;
        while (j < next.Obstacles.Count)
        {
            var obstacle = next.Obstacles[j];
            if (obstacle.RemainingLifetime is null or <= 0 || !SkillTiming.Tick(next, obstacle.CreatedAtTurn))
            {
                j++;
                continue;
            }

            var newLifetime = obstacle.RemainingLifetime!.Value - 1;
            next.Obstacles[j] = obstacle with { RemainingLifetime = newLifetime };
            if (newLifetime == 0)
            {
                var removed = next.Obstacles[j];
                removedStakes.Add(new ObstacleRemovedEvent(
                    removed.ObstacleId, removed.Position, removed.Kind,
                    GetStakeEffectId(next, removed)));
                next.Obstacles.RemoveAt(j);
                next.ObstacleMetadata.Remove(removed.ObstacleId);
                next.StakeMetadata.Remove(removed.ObstacleId);
                foreach (var pieceId in next.ThdTuongCocStakes.Where(x => x.Value == removed.ObstacleId).Select(x => x.Key).ToArray())
                    next.ThdTuongCocStakes.Remove(pieceId);
                continue;
            }
            j++;
        }

        return new LifecycleResult(next, expiredEffects, removedStakes, decrementedCooldowns);
    }

    /// <summary>
    /// Checks whether a given turn has already been processed for a given side.
    /// Used by the caller to enforce exactly-once semantics.
    /// </summary>
    public static bool IsTurnProcessed(GameState state, Side side, int turnIndex)
    {
        if (!state.ProcessedTurns.TryGetValue(side, out var processed))
            return false;
        return processed.Contains(turnIndex);
    }

    /// <summary>
    /// Marks a turn as processed for a given side.
    /// Call this AFTER successfully committing the lifecycle result.
    /// </summary>
    public static void MarkTurnProcessed(GameState state, Side side, int turnIndex)
    {
        if (!state.ProcessedTurns.ContainsKey(side))
            state.ProcessedTurns[side] = new List<int>();
        if (!state.ProcessedTurns[side].Contains(turnIndex))
            state.ProcessedTurns[side].Add(turnIndex);
    }

    // GetStakeEffectId: Tra liên kết EffectId của vật cản khi lifecycle phát event hết hạn; không tìm lại từ catalog hiện tại.
    private static Guid? GetStakeEffectId(GameState state, ObstacleState stake) =>
        state.StakeMetadata.TryGetValue(stake.ObstacleId, out var meta) ? meta.EffectId : null;

}

/// <summary>
/// Metadata for physical stake obstacles, keyed by ObstacleId.
/// Tracks the original placer (immutable) and the linked EffectId.
/// Stored on GameState so it is persisted and cloned correctly.
///
/// RemainingLifetime is on ObstacleState and decrements per shared turn.
/// </summary>
public sealed class StakeMetadata
{
    /// <summary>
    /// The Side that originally placed this stake. Immutable — never changes.
    /// </summary>
    public Side Placer { get; init; }

    /// <summary>
    /// The EffectId of the blocking Effect this stake is linked to.
    /// May be null if the Effect has already expired.
    /// </summary>
    public Guid? EffectId { get; init; }
}

/// <summary>
/// Step 6: General obstacle metadata.
/// Tracks the original placer Side for any obstacle (Thành, Rào, THD Cọc).
/// Used to retain who placed the obstacle.
/// </summary>
public sealed class ObstacleMetadata
{
    /// <summary>
    /// The Side that originally placed this obstacle. Immutable — never changes.
    /// </summary>
    public Side Placer { get; init; }
}
