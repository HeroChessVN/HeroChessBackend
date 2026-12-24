using System.Text.Json;

namespace HeroChess.Rules.Skills;

/// <summary>
/// Luật active của các Hero Sĩ được hỗ trợ: kiểm tham số, sinh mục tiêu và áp dụng đổi chỗ/bảo vệ Tướng theo từng
/// implementation key.
/// </summary>
public static class AdvisorHeroSkills
{
    // IsActive: Nhận diện key active Sĩ được hỗ trợ để API, bot và catalog đi vào cùng nhánh handler.
    public static bool IsActive(string? key) => key is SkillKeys.LeLaiSwapGeneral or SkillKeys.TranThuDoGeneralShield;

    // TryReadParameters: Đọc CD và duration hợp lệ của active Sĩ từ cấu hình; dùng cả lúc khóa đội hình và thực thi skill.
    public static bool TryReadParameters(string? key, JsonElement? parameters, out int cooldown, out int duration)
    {
        cooldown = duration = 0;
        if (!IsActive(key) || parameters is not { ValueKind: JsonValueKind.Object } obj ||
            !Positive(obj, "cooldownTurns", out cooldown)) return false;
        return key == SkillKeys.LeLaiSwapGeneral ||
            Positive(obj, "durationTurns", out duration) && duration >= 2 && cooldown > duration;

        // Đọc một tham số JSON nguyên dương; thiếu, sai kiểu hoặc không dương thì báo không hợp lệ.
        static bool Positive(JsonElement obj, string key, out int value)
        {
            value = 0;
            return obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
                field.TryGetInt32(out value) && value > 0;
        }
    }

    // Execute: Thực thi Lê Lai đổi chỗ hoặc Trần Thủ Độ tạo Khiên cho Tướng sau kiểm quân, mục tiêu, root và timer; trả clone hoặc lỗi.
    public static CommandSkillResult Execute(GameState state, Side actor, Guid pieceId, string key, JsonElement target)
    {
        if (state.SideToMove != actor) return Fail("WRONG_TURN", "It is not this side's turn.");
        var hero = state.Pieces.FirstOrDefault(p => p.PieceId == pieceId && p.Side == actor && p.Class == PieceClass.Advisor &&
            p.Status == PieceStatus.Alive && p.Position is not null && p.TraitKind == "active" && p.TraitImplementationKey == key);
        if (!state.PublicRiverStakes || state.Result is not null || !IsActive(key) || hero is null)
            return Fail("HERO_SKILL_NOT_AVAILABLE", "The selected advisor skill is not available.");
        if (hero.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownRemainingKey) is > 0)
            return Fail("SKILL_ON_COOLDOWN", "The advisor skill is on cooldown.");
        if (!TryReadParameters(key, hero.TraitParameters, out var cooldown, out var duration) ||
            state.SkillTimingVersion >= 2 && (!SkillTiming.FitsTurn(state.TurnIndex, cooldown) ||
                key == SkillKeys.TranThuDoGeneralShield && !SkillTiming.FitsTurn(state.TurnIndex, duration)))
            return Fail("INVALID_HERO_SKILL_CONFIG", "The advisor skill requires a positive cooldown and a shorter shield duration of at least two shared turns.");
        if (target.ValueKind != JsonValueKind.Object || !target.TryGetProperty("pieceId", out var value) ||
            value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var generalId))
            return Fail("INVALID_TARGET", "Select a living allied General.");
        var general = state.Pieces.FirstOrDefault(p => p.PieceId == generalId && p.Side == actor && p.Class == PieceClass.General &&
            p.Status == PieceStatus.Alive && p.Position is not null);
        if (general is null) return Fail("INVALID_TARGET", "Select a living allied General.");
        if (key == SkillKeys.LeLaiSwapGeneral)
        {
            if (!InPalace(actor, hero.Position!.Value) || !InPalace(actor, general.Position!.Value) || hero.Position == general.Position)
                return Fail("INVALID_TARGET", "Both pieces must occupy distinct cells in their own palace.");
            if (state.ArmyRulesVersion >= 2 && (!OnAdvisorPoint(hero.Position.Value) || !OnAdvisorPoint(general.Position.Value)))
                return Fail("INVALID_TARGET", "Both pieces must be on palace corners or the center.");
            if (Rooted(hero) || Rooted(general)) return Fail("PIECE_ROOTED", "A rooted piece cannot swap positions.");
        }
        else if (general.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0))
            return Fail("ALREADY_SHIELDED", "The General already has a shield.");

        var next = state.Clone();
        var source = next.Pieces.Single(p => p.PieceId == pieceId);
        var receiver = next.Pieces.Single(p => p.PieceId == generalId);
        source.TraitState[SkillKeys.HeroCooldownRemainingKey] = cooldown;
        source.TraitState[SkillKeys.HeroCooldownStartedAtTurnKey] = state.TurnIndex;
        if (key == SkillKeys.LeLaiSwapGeneral)
        {
            (source.Position, receiver.Position) = (receiver.Position, source.Position);
            return CommandSkillResult.Success(next, new object[]
            {
                new { type = "piece.moved", pieceId, from = hero.Position, to = source.Position },
                new { type = "piece.moved", pieceId = generalId, from = general.Position, to = receiver.Position }
            });
        }
        receiver.Effects.Add(new EffectState(SkillKeys.ShieldEffect, pieceId, duration, state.TurnIndex));
        return CommandSkillResult.Success(next, new object[] { new { type = "shield.applied", pieceId = generalId } });

        // Trả thất bại kỹ năng kèm state ban đầu và mã lỗi; không áp dụng thay đổi đang thử hoặc tiêu hồi chiêu.
        CommandSkillResult Fail(string code, string message) => CommandSkillResult.Failure(state, code, message);
        // Kiểm quân còn hiệu ứng giữ chân đang có thời gian dương để chặn active di chuyển/đổi chỗ tương ứng.
        static bool Rooted(PieceState piece) => piece.Effects.Any(e => e.Code == FactionSkillHandler.Rooted && e.RemainingTurns > 0);
        // Đã kiểm tra cung nhà. Hàng giữa chỉ nhận tâm, hai hàng còn lại chỉ nhận góc.
        static bool OnAdvisorPoint(BoardPoint p) => p.Y is 1 or 8 ? p.X == 4 : p.X != 4;
        static bool InPalace(Side side, BoardPoint point) => point.X is >= 3 and <= 5 &&
            (side == Side.Red ? point.Y is >= 0 and <= 2 : point.Y is >= 7 and <= 9);
    }
}
