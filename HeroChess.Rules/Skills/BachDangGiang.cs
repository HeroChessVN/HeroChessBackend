using System.Text.Json;

namespace HeroChess.Rules.Skills;

/// <summary>
/// Kiểm cấu hình và giải quyết active đặt Cọc của Trần Hưng Đạo; dùng trạng thái và target đã được luồng command xác
/// định.
/// </summary>
public static class BachDangGiang
{
    public const int DefaultDuration = 3;
    public const string PublicDescription = "Đặt Cọc công khai trên sông. Quân địch không có Khiên bị loại tại Cọc đầu tiên trên đường đi, kể cả ô chân Mã hoặc ô đáp.";

    // TryReadParameters: Đọc CD và thời hạn Cọc dương từ trait để khóa đội hình và thực thi dùng chung quy tắc cấu hình.
    public static bool TryReadParameters(JsonElement? parameters, out int cooldown, out int duration)
    {
        cooldown = SkillKeys.ThDTuongCocCooldownTurns;
        duration = DefaultDuration;
        if (parameters is null) return true;
        return parameters.Value.ValueKind == JsonValueKind.Object &&
            Read(parameters.Value, "cooldownTurns", ref cooldown) && Read(parameters.Value, "durationTurns", ref duration);

        // Đọc tham số nguyên dương nếu được cung cấp; thiếu trường thì giữ giá trị mặc định, sai kiểu/giá trị thì từ chối.
        static bool Read(JsonElement obj, string key, ref int value) => !obj.TryGetProperty(key, out var field) ||
            (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out value) && value > 0);
    }

    // Execute: Đặt Cọc công khai từ active Trần Hưng Đạo loại Tượng, kiểm mục tiêu, CD và Cọc đang tồn tại của chính quân tạo.
    public static CommandSkillResult Execute(GameState state, Side actor, Guid pieceId, JsonElement target)
    {
        var hero = state.Pieces.FirstOrDefault(p => p.PieceId == pieceId && p.Side == actor &&
            p.Status == PieceStatus.Alive && p.Position is not null && p.Class == PieceClass.Elephant &&
            p.TraitKind == "active" && p.TraitImplementationKey == SkillKeys.ThDTuongCoc);
        if (hero is null)
            return CommandSkillResult.Failure(state, "HERO_SKILL_NOT_AVAILABLE", "The selected hero cannot use Bạch Đằng Giang.");
        if (hero.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownRemainingKey) is > 0)
            return CommandSkillResult.Failure(state, "SKILL_ON_COOLDOWN", "Bạch Đằng Giang is on cooldown.");
        if (state.ThdTuongCocStakes.TryGetValue(pieceId, out var existing) && state.Obstacles.Any(o => o.ObstacleId == existing))
            return CommandSkillResult.Failure(state, "STAKE_ALREADY_ACTIVE", "Wait until the current stake expires.");
        if (!TryReadParameters(hero.TraitParameters, out var cooldown, out var duration) ||
            state.SkillTimingVersion >= 2 && (!SkillTiming.ValidHero(SkillKeys.ThDTuongCoc, hero.TraitParameters) ||
                !SkillTiming.FitsTurn(state.TurnIndex, cooldown) || !SkillTiming.FitsTurn(state.TurnIndex, duration)))
            return CommandSkillResult.Failure(state, "INVALID_HERO_SKILL_CONFIG", "Bạch Đằng Giang requires positive integer cooldown and duration.");
        if (target.ValueKind != JsonValueKind.Object || !target.TryGetProperty("position", out var point) ||
            point.ValueKind != JsonValueKind.Object ||
            !point.TryGetProperty("x", out var x) || x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out var px) ||
            !point.TryGetProperty("y", out var y) || y.ValueKind != JsonValueKind.Number || !y.TryGetInt32(out var py) ||
            px is < 0 or > 8 || py is not (4 or 5))
            return CommandSkillResult.Failure(state, "INVALID_TARGET", "Choose an empty river cell (y=4 or y=5).");
        var position = new BoardPoint(px, py);
        if (!SkillPlacement.IsCellFree(state, position, actor))
            return CommandSkillResult.Failure(state, "CELL_OCCUPIED", "Choose an empty river cell.");

        var next = state.Clone();
        var stakeId = Guid.NewGuid();
        next.Obstacles.Add(new ObstacleState(stakeId, position, SkillKeys.ObstacleKindThDTuongCoc, duration, state.TurnIndex));
        next.ObstacleMetadata[stakeId] = new ObstacleMetadata { Placer = actor };
        next.ThdTuongCocStakes[pieceId] = stakeId;
        next.Pieces.Single(p => p.PieceId == pieceId).TraitState[SkillKeys.HeroCooldownRemainingKey] = cooldown;
        next.Pieces.Single(p => p.PieceId == pieceId).TraitState[SkillKeys.HeroCooldownStartedAtTurnKey] = state.TurnIndex;
        return CommandSkillResult.Success(next, new object[] { new { type = "hero_skill.activated", code = SkillKeys.ThDTuongCoc, pieceId } });
    }
}
