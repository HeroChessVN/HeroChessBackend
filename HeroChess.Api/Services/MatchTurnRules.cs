using System.Text.Json;
using HeroChess.Api.Infrastructure;
using HeroChess.Rules;
using HeroChess.Rules.Skills;

namespace HeroChess.Api.Services;

// Pure transitions shared by authoritative commands and bot simulation. No DB, clocks or broadcasting.
public static class MatchTurnRules
{
    public static bool IsSupport(SkillState skill) => skill.ImplementationKey == FactionSkillHandler.Forecast &&
        SkillTiming.Positive(skill.Parameters, "supportTurns", out _);

    public static int SupportRemaining(GameState state, Side owner)
    {
        foreach (var skill in state.SkillStates[owner])
            if (IsSupport(skill) && skill.CooldownStartedAtTurn is int start && start <= state.TurnIndex &&
                SkillTiming.Positive(skill.Parameters, "supportTurns", out var turns))
                return Math.Max(0, turns - (state.TurnIndex - start));
        return 0;
    }

    public static bool MoveOnly(GameState state) => state.SkillStates[state.SideToMove]
        .Any(skill => IsSupport(skill) && skill.CooldownStartedAtTurn == state.TurnIndex);

    public static GameState Prepare(GameState state)
    {
        if (TurnLifecycle.IsTurnProcessed(state, state.SideToMove, state.TurnIndex)) return state;
        var result = TurnLifecycle.Apply(state, state.SideToMove).State;
        TurnLifecycle.MarkTurnProcessed(result, result.SideToMove, result.TurnIndex);
        return result;
    }

    // Lam Sơn mới giữ lượt để đi quân. Trận cũ giữ quy trình xem dự báo.
    public static CommandSkillResult ApplySkill(GameState state, Side actor, FrozenSkillSnapshot skill,
        JsonElement action, CommandSkillDispatcher dispatcher, bool reviewForecast = false)
    {
        if (state.ForecastReview is not null)
            return CommandSkillResult.Failure(state, "TURN_ALREADY_COMMITTED", "Finish reviewing the forecast before ending this turn.");
        if (MoveOnly(state)) return CommandSkillResult.Failure(state, "LAM_SON_MOVE_ONLY", "Play a normal move after Lam Son.");
        var result = dispatcher.Dispatch(state, actor, skill, action);
        if (!result.Accepted) return result;
        if (skill.ImplementationKey == FactionSkillHandler.Forecast && SkillTiming.Positive(skill.Parameters, "supportTurns", out _))
        {
            // A free activation cannot consume the last way out of check or create a turn by itself.
            if (new XiangqiRulesEngine().GenerateLegalActions(state).Count == 0)
                return CommandSkillResult.Failure(state, "LAM_SON_NO_MOVE", "A normal move must be available.");
            result.State.Version++;
            return result;
        }
        if (!new XiangqiRulesEngine().IsSafeAfterPublicExpiry(result.State, actor))
            return CommandSkillResult.Failure(state, "KING_IN_CHECK", "The skill must resolve check before ending the turn.");
        if (reviewForecast && skill.ImplementationKey == FactionSkillHandler.Forecast)
        {
            result.State.Version++;
            result.State.ForecastReview = new(actor, result.State.Version);
        }
        else AdvanceSkill(result.State, actor);
        return result;
    }

    // CompleteForecastReview: Kết thúc review Lam Sơn đúng một lần, xóa cờ review rồi hoàn tất hành động và chuyển bên.
    public static GameState CompleteForecastReview(GameState state)
    {
        if (state.ForecastReview is not { } review || review.Owner != state.SideToMove)
            throw new InvalidOperationException("There is no pending forecast turn to complete.");
        var next = state.Clone();
        next.ForecastReview = null;
        AdvanceSkill(next, review.Owner);
        return next;
    }

    // ApplyHeroSkill: Xác thực quân, mã active và mục tiêu, gọi luật Hero tương ứng rồi kiểm an toàn và tiêu lượt.
    public static CommandSkillResult ApplyHeroSkill(GameState state, JsonElement action, XiangqiRulesEngine engine)
    {
        if (state.ForecastReview is not null)
            return CommandSkillResult.Failure(state, "TURN_ALREADY_COMMITTED", "Finish reviewing the forecast before ending this turn.");
        var actor = state.SideToMove;
        if (MoveOnly(state)) return CommandSkillResult.Failure(state, "LAM_SON_MOVE_ONLY", "Play a normal move after Lam Son.");
        var pieceId = action.GetProperty("pieceId").GetGuid();
        var key = action.GetProperty("skillCode").GetString();
        var target = action.GetProperty("target");
        var piece = state.Pieces.FirstOrDefault(p => p.PieceId == pieceId && p.Side == actor &&
            p.Status == PieceStatus.Alive && p.TraitImplementationKey == key);
        if (!state.PublicRiverStakes || state.Result is not null || piece is null ||
            key is not (SkillKeys.QuangTrungSpecialMove or SkillKeys.ThDTuongCoc) && !AdvisorHeroSkills.IsActive(key))
            return CommandSkillResult.Failure(state, "HERO_SKILL_NOT_AVAILABLE", "The selected hero skill is not available.");

        var activated = new { type = "hero_skill.activated", code = key, pieceId, side = actor,
            skillName = piece.TraitName ?? key switch
            {
                SkillKeys.ThDTuongCoc => "Bạch Đằng Giang",
                SkillKeys.LeLaiSwapGeneral => "Lê Lai cứu chúa",
                SkillKeys.TranThuDoGeneralShield => "Trấn Quốc Hộ Quân",
                _ => "Hành Quân Thần Tốc"
            },
            heroName = piece.HeroName, pieceClass = piece.Class };
        if (key == SkillKeys.QuangTrungSpecialMove)
        {
            if (!target.TryGetProperty("to", out var to) || to.ValueKind != JsonValueKind.Object ||
                !to.TryGetProperty("x", out var x) || x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out var px) ||
                !to.TryGetProperty("y", out var y) || y.ValueKind != JsonValueKind.Number || !y.TryGetInt32(out var py) ||
                !new BoardPoint(px, py).IsOnBoard)
                return CommandSkillResult.Failure(state, "INVALID_TARGET", "Quang Trung requires target.to.x/to.y.");
            var move = new MoveAction(pieceId, new BoardPoint(px, py));
            var applied = engine.ApplyHeroSpecialMove(state, move);
            return applied.Accepted ? CommandSkillResult.Success(applied.State, new[] { (object)activated, MoveEvent(state, move, applied) }) :
                CommandSkillResult.Failure(state, applied.Error!.Code, applied.Error.Message);
        }

        var advisor = AdvisorHeroSkills.IsActive(key);
        var placed = advisor ? AdvisorHeroSkills.Execute(state, actor, pieceId, key!, target) : BachDangGiang.Execute(state, actor, pieceId, target);
        if (!placed.Accepted) return placed;
        if (!engine.IsSafeAfterPublicExpiry(placed.State, actor))
            return CommandSkillResult.Failure(state, "KING_IN_CHECK", "The skill must resolve check before ending the turn.");
        AdvanceSkill(placed.State, actor);
        return CommandSkillResult.Success(placed.State, new object[] { activated }.Concat(advisor ? placed.Events : Array.Empty<object>()).ToArray());
    }

    // MoveEvent: Mô tả nước đi đã giải quyết hoặc lần chạm Cọc bằng vị trí thực tế, không dùng ô đích client làm kết quả mặc định.
    public static object MoveEvent(GameState before, MoveAction move, ApplyMoveResult applied)
    {
        if (applied.StakeHit is not { } hit) return new { type = "piece.moved", pieceId = move.PieceId,
            to = applied.State.Pieces.Single(p => p.PieceId == move.PieceId).Position };
        var piece = before.Pieces.Single(p => p.PieceId == move.PieceId);
        return new { type = "river_stake.hit", pieceId = move.PieceId, position = hit.Position, obstacleId = hit.ObstacleId,
            side = before.ObstacleMetadata[hit.ObstacleId].Placer, victimSide = piece.Side, victimClass = piece.Class, victimName = piece.HeroName };
    }

    // HeroCandidates: Sinh ứng viên active Hero có thể thử cho bot và phép kiểm còn hành động; mỗi ứng viên vẫn cần được mô phỏng xác thực.
    public static IEnumerable<JsonElement> HeroCandidates(GameState state, XiangqiRulesEngine engine)
    {
        if (MoveOnly(state) || !state.PublicRiverStakes || state.Result is not null) yield break;
        foreach (var hero in state.Pieces.Where(p => p.Side == state.SideToMove && p.Status == PieceStatus.Alive && p.Position is not null))
        {
            if (AdvisorHeroSkills.IsActive(hero.TraitImplementationKey) &&
                hero.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownRemainingKey) is not > 0)
            {
                var general = state.Pieces.FirstOrDefault(p => p.Side == state.SideToMove && p.Class == PieceClass.General &&
                    p.Status == PieceStatus.Alive && p.Position is not null);
                if (general is not null) yield return Make(hero, new { pieceId = general.PieceId });
            }
            else if (hero.TraitImplementationKey == SkillKeys.QuangTrungSpecialMove)
            {
                foreach (var move in engine.GenerateQuangTrungSpecialMoves(state, hero.PieceId))
                    yield return Make(hero, new { to = move.To });
            }
            else if (hero.TraitImplementationKey == SkillKeys.ThDTuongCoc &&
                hero.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownRemainingKey) is not > 0 &&
                !state.ThdTuongCocStakes.ContainsKey(hero.PieceId))
            {
                foreach (var x in new[] { 4, 3, 5, 2, 6, 1, 7, 0, 8 })
                foreach (var y in new[] { 4, 5 })
                {
                    var point = new BoardPoint(x, y);
                    if (SkillPlacement.IsCellFree(state, point, state.SideToMove))
                        yield return Make(hero, new { position = point });
                }
            }
        }

        // Dựng action hero_active từ quân và target đang xét để bot/kiểm hết hành động dùng cùng cấu trúc command.
        static JsonElement Make(PieceState hero, object target) =>
            GameJson.Element(new { type = "hero_active", pieceId = hero.PieceId, skillCode = hero.TraitImplementationKey, target });
    }

    // AdvanceSkill: Tăng version, turn index và counted actions, reset chuỗi timeout actor và chuyển bên sau một skill hoàn tất.
    private static void AdvanceSkill(GameState next, Side actor)
    {
        next.Version++; next.TurnIndex++; next.CountedActions++;
        next.ConsecutiveTimeouts[actor] = 0;
        next.SideToMove = actor == Side.Red ? Side.Black : Side.Red;
    }

    // AfterAction: Chuẩn bị lifecycle của bên kế tiếp rồi xét kết thúc trận; dùng chung trong commit thật và search bot để tránh lệch luật.
    public static (GameState State, object[] Events, IReadOnlyList<LegalMove> Replies) AfterAction(GameState next, RulesetSnapshot rules, CommandSkillDispatcher dispatcher)
    {
        if (next.ForecastReview is not null) return (next, [], []);
        var events = new List<object>();
        if (next.Result is null && !TurnLifecycle.IsTurnProcessed(next, next.SideToMove, next.TurnIndex))
        {
            var started = TurnLifecycle.Apply(next, next.SideToMove);
            next = started.State;
            TurnLifecycle.MarkTurnProcessed(next, next.SideToMove, next.TurnIndex);
            events.Add(new { type = "turn.started", side = next.SideToMove.ToString().ToLowerInvariant() });
            foreach (var e in started.ExpiredEffects)
                events.Add(new { type = "effect.expired", effectId = e.EffectId, code = e.Code });
            foreach (var e in started.RemovedStakes)
                events.Add(new { type = "stake.removed", obstacleId = e.ObstacleId, position = new { x = e.Position.X, y = e.Position.Y } });
        }
        var replies = Finish(next, rules, dispatcher);
        return (next, events.ToArray(), replies);
    }

    // Finish: Xét hết nước bằng legal list đầy đủ cùng skill hợp lệ rồi mới áp action limit; không coi beam bot rỗng là chiếu bí.
    public static IReadOnlyList<LegalMove> Finish(GameState state, RulesetSnapshot rules, CommandSkillDispatcher dispatcher)
    {
        if (state.Result is not null || state.ForecastReview is not null) return [];
        var engine = new XiangqiRulesEngine();
        // Never use the bot's bounded/top-K candidates to decide whether a match has ended.
        var replies = engine.GenerateLegalActions(state);
        if (replies.Count == 0 && MatchCommandService.FindLegalSkillAction(state, engine, dispatcher) is null)
        {
            state.Result = state.SideToMove == Side.Red ? "black_win" : "red_win";
            state.EndReason = engine.IsInCheck(state, state.SideToMove) ? "checkmate" : "no_legal_actions";
        }
        ApplyActionLimit(state, rules.ActionLimit, rules.ActionLimitPolicy);
        return state.Result is null ? replies : [];
    }

    // ApplyActionLimit: Khi chưa có kết quả trực tiếp, luật draw xử hòa. Chỉ remaining_sp so SP quân còn sống.
    public static void ApplyActionLimit(GameState state, int limit, string policy = "remaining_sp")
    {
        if (state.Result is not null || state.CountedActions < limit) return;
        if (policy == "draw")
        {
            state.Result = "draw";
            state.EndReason = "action_limit_draw";
            return;
        }
        if (policy != "remaining_sp") throw new InvalidDataException("Unsupported action-limit policy.");
        var red = state.Pieces.Where(p => p.Side == Side.Red && p.Status == PieceStatus.Alive).Sum(p => p.SetupPoints);
        var black = state.Pieces.Where(p => p.Side == Side.Black && p.Status == PieceStatus.Alive).Sum(p => p.SetupPoints);
        state.Result = red == black ? "draw" : red > black ? "red_win" : "black_win";
        state.EndReason = "action_limit_sp";
    }
}
