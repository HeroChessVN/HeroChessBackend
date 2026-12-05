// Vai trò file: Luật di chuyển/chiếu của 7 class và special movement; cùng nguồn legal moves cho player, bot và web.
using HeroChess.Rules.Effects;
using HeroChess.Rules.Skills;

namespace HeroChess.Rules;

/// <summary>
/// Lõi luật bàn cờ: sinh nước hợp lệ, kiểm chiếu/an toàn Tướng và giải quyết nước đi cùng bẫy/vật cản; không truy cập
/// DB hoặc HTTP.
/// </summary>
public sealed class XiangqiRulesEngine
{
    private static readonly (int dx, int dy)[] Orthogonal = { (1, 0), (-1, 0), (0, 1), (0, -1) };
    private static readonly (int dx, int dy)[] Diagonal = { (1, 1), (1, -1), (-1, 1), (-1, -1) };
    private readonly MovementHandlerRegistry _handlers;

    // XiangqiRulesEngine: Nhận registry tùy biến hoặc dùng registry mặc định.
    public XiangqiRulesEngine(MovementHandlerRegistry? handlers = null) => _handlers = handlers ?? new();

    // Active area effects use the controller recorded for each destination.
    private static bool IsBlockedByTerrainEffect(GameState state, PieceState piece, BoardPoint destination)
    {
        // Short-circuit: if no Active effect covers this position, it's always free.
        // Only "terrain" kind effects restrict movement via PositionControllers.
        IEnumerable<EffectInstance> activeEffectsAtPos = state.EffectInstances
            .Where(e => e.State == EffectStateValue.Active && e.TargetPositions.Contains(destination));

        // Filter to area effects that control board positions.
        var terrainEffects = new List<EffectInstance>();
        foreach (var e in activeEffectsAtPos)
        {
            if (string.Equals(e.PayloadString("kind"), "terrain", StringComparison.Ordinal))
                terrainEffects.Add(e);
        }

        if (terrainEffects.Count == 0) return false;

        // For each Active terrain effect covering this position, check PositionControllers.
        foreach (var effect in terrainEffects)
        {
            if (!effect.PositionControllers.TryGetValue(destination, out var controller))
                continue; // No controller entry at this exact position.

            // The position is controlled by this terrain effect. Block if it's not this piece's side.
            if (controller != piece.Side) return true;
        }

        return false;
    }

    // GenerateLegalActions: Sinh đích giả định rồi mô phỏng để lọc tự chiếu, ăn quân mình và ăn Tướng.
    public IReadOnlyList<LegalMove> GenerateLegalActions(GameState state, Side? side = null)
    {
        if (state.ForecastReview is not null) return Array.Empty<LegalMove>();
        if (state.Result is not null) return Array.Empty<LegalMove>();
        var actor = side ?? state.SideToMove;
        var legal = new List<LegalMove>();
        foreach (var piece in state.Pieces.Where(x => x.Side == actor && IsAlive(x)))
        {
            foreach (var destination in GeneratePseudoDestinations(state, piece, attacksOnly: false))
            {
                var target = PieceAt(state, destination);
                if (target?.Side == actor || target?.Class == PieceClass.General ||
                    target?.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0) == true) continue;
                if (state.Obstacles.Any(o => o.Position == destination &&
                    RulesGeometry.IsBlockingObstacle(o) &&
                    (o.Kind != SkillKeys.ObstacleKindRao &&
                     !(o.Kind == SkillKeys.ObstacleKindThanh &&
                       (piece.Class == PieceClass.Cannon || piece.MovementImplementationKey == SkillKeys.LyThuongKietXe))))) continue;
                var candidate = MoveUnchecked(state, piece.PieceId, destination, runHandler: false);
                if (IsSafeAfterPublicExpiry(candidate, actor))
                {
                    var intercepted = FindPublicStake(state, piece, destination) is not null;
                    legal.Add(new(piece.PieceId, piece.Position!.Value, destination,
                        intercepted ? null : target?.PieceId, intercepted));
                }
            }
        }
        return legal;
    }

    // GenerateQuangTrungSpecialMoves: Sinh đích active chạy dài của Quang Trung đúng phe, CD, root và an toàn Tướng; dùng cho API hero-actions và bot.
    public IReadOnlyList<LegalMove> GenerateQuangTrungSpecialMoves(GameState state, Guid pieceId)
    {
        var piece = state.Pieces.FirstOrDefault(p => p.PieceId == pieceId && p.Side == state.SideToMove && IsAlive(p) &&
            IsQuangTrung(p));
        if (state.Result is not null || piece is null || piece.Position is not { } from || IsRooted(piece) ||
            piece.TraitState.GetValueOrDefault(SkillKeys.QuangTrungCooldownKey) != 1 ||
            piece.TraitState.GetValueOrDefault(SkillKeys.QuangTrungCooldownRemainingKey) is > 0 ||
            !_handlers.TryGet(SkillKeys.QuangTrungSpecialMove, out var handler)) return Array.Empty<LegalMove>();
        var result = new List<LegalMove>();
        foreach (var to in handler.GenerateDestinations(state, piece))
        {
            var target = PieceAt(state, to);
            if (target?.Side == piece.Side || target?.Class == PieceClass.General ||
                target?.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0) == true ||
                state.Obstacles.Any(o => o.Position == to && RulesGeometry.IsBlockingObstacle(o)) ||
                IsBlockedByTerrainEffect(state, piece, to)) continue;
            var candidate = MoveUnchecked(state, pieceId, to, runHandler: false);
            if (IsSafeAfterPublicExpiry(candidate, piece.Side))
            {
                var intercepted = FindPublicStake(state, piece, to) is not null;
                result.Add(new LegalMove(pieceId, from, to,
                    intercepted ? null : target?.PieceId, intercepted));
            }
        }
        return result;
    }

    // ApplyHeroSpecialMove: Xác nhận đích thuộc active legal list, thực hiện nước dài rồi ghi CD của Quang Trung trên state kết quả.
    public ApplyMoveResult ApplyHeroSpecialMove(GameState state, MoveAction action)
    {
        if (state.ForecastReview is not null)
            return ApplyMoveResult.Failure(state, "TURN_ALREADY_COMMITTED", "Finish reviewing the forecast before ending this turn.");
        var hero = state.Pieces.FirstOrDefault(p => p.PieceId == action.PieceId);
        var cooldown = SkillKeys.QuangTrungCooldownTurns;
        if (state.SkillTimingVersion >= 2 && (hero is null ||
            !SkillTiming.Positive(hero.TraitParameters, "cooldownTurns", out cooldown) || !SkillTiming.FitsTurn(state.TurnIndex, cooldown)))
            return ApplyMoveResult.Failure(state, "INVALID_HERO_SKILL_CONFIG", "Quang Trung requires a positive cooldownTurns.");
        if (!GenerateQuangTrungSpecialMoves(state, action.PieceId).Any(m => m.To == action.To))
            return ApplyMoveResult.Failure(state, "ILLEGAL_HERO_MOVE", "The selected hero skill destination is not legal.");
        var result = ResolveMove(state, action);
        var next = result.State;
        var piece = next.Pieces.Single(p => p.PieceId == action.PieceId);
        piece.TraitState[SkillKeys.QuangTrungCooldownKey] = 0;
        piece.TraitState[SkillKeys.QuangTrungCooldownRemainingKey] = cooldown;
        piece.TraitState[SkillKeys.HeroCooldownStartedAtTurnKey] = state.TurnIndex;
        return result;
    }

    // ApplyMove: Chỉ nhận nước trong legal list; kết thúc do hết hành động xét sau lifecycle ở MatchCommandService.
    public ApplyMoveResult ApplyMove(GameState state, MoveAction action)
    {
        if (state.ForecastReview is not null)
            return ApplyMoveResult.Failure(state, "TURN_ALREADY_COMMITTED", "Finish reviewing the forecast before ending this turn.");
        if (state.Result is not null)
            return ApplyMoveResult.Failure(state, "MATCH_ENDED", "The match has already ended.");

        var move = GenerateLegalActions(state).FirstOrDefault(x => x.PieceId == action.PieceId && x.To == action.To);
        if (move is null)
            return ApplyMoveResult.Failure(state, "ILLEGAL_MOVE", "The requested move is not legal in the current state.");

        return ResolveMove(state, action);
    }

    // ResolveMove: Giải quyết nước đã hợp lệ: xét bẫy ẩn trên đường, Cọc, điểm dừng/capture thực tế rồi hoàn tất nước.
    private ApplyMoveResult ResolveMove(GameState state, MoveAction action)
    {
        var moving = state.Pieces.Single(p => p.PieceId == action.PieceId);
        // Resolve hidden snares only after normal legality; legal destinations must not reveal traps.
        var snare = state.RiverSnares.Count == 0 ? null : CrossedCells(moving.Class, moving.Position!.Value, action.To)
            .Select(point => state.RiverSnares.FirstOrDefault(t => t.Owner != moving.Side && t.Position == point &&
                t.ExpiresAt > state.TurnIndex && !RulesGeometry.IsBlocked(state, point) &&
                !state.Obstacles.Any(o => o.Position == point)))
            .FirstOrDefault(trap => trap is not null);
        var destination = snare?.Position ?? action.To;
        var stake = FindPublicStake(state, moving, destination);
        if (stake is null)
        {
            var stopped = MoveUnchecked(state, action.PieceId, destination, runHandler: true);
            if (snare is not null)
            {
                stopped.RiverSnares.Remove(snare);
                stopped.Pieces.Single(p => p.PieceId == action.PieceId).Effects.Add(new EffectState(FactionSkillHandler.Rooted, null,
                    state.SkillTimingVersion >= 2 ? snare.RootDurationTurns ?? throw new InvalidDataException("The trap has no frozen root duration.") : 5,
                    state.TurnIndex));
            }
            return CompleteMove(state, stopped, snareHit: snare is not null);
        }

        var next = state.Clone();
        var piece = next.Pieces.Single(p => p.PieceId == action.PieceId);
        piece.Position = null;
        piece.Status = PieceStatus.Captured;
        return CompleteMove(state, next, stake);
    }

    // FindPublicStake: Tìm Cọc công khai đầu tiên quân chạm trên đường hoặc chân Mã; chỉ trả Cọc đối địch còn có tác dụng.
    private static ObstacleState? FindPublicStake(GameState state, PieceState piece, BoardPoint to)
    {
        if (!state.PublicRiverStakes || state.ThdTuongCocStakes.Count == 0 ||
            piece.Position is not { } from || piece.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0))
            return null;

        // Tìm Cọc đối phương còn hiệu lực tại ô xét với metadata chủ sở hữu phù hợp để giải quyết tương tác khi quân đi qua.
        ObstacleState? At(BoardPoint point) => state.Obstacles.FirstOrDefault(o => o.Position == point &&
            o.Kind == SkillKeys.ObstacleKindThDTuongCoc && o.RemainingLifetime is > 0 &&
            state.ObstacleMetadata.TryGetValue(o.ObstacleId, out var owner) && owner.Placer != piece.Side);

        foreach (var point in CrossedCells(piece.Class, from, to))
            if (At(point) is { } hit) return hit;
        return null;
    }

    // CompleteMove: Hoàn tất nước với đổi lượt và kiểm hậu quả mất Tướng/an toàn do hazard; phân biệt kết quả thật với ô đích dự định.
    private ApplyMoveResult CompleteMove(GameState state, GameState next, ObstacleState? stakeHit = null, bool snareHit = false)
    {
        next.Version++;
        next.TurnIndex++;
        next.CountedActions++;
        next.ConsecutiveTimeouts[state.SideToMove] = 0;
        next.SideToMove = Opposite(state.SideToMove);

        if (!next.Pieces.Any(p => p.Side == state.SideToMove && p.Class == PieceClass.General && IsAlive(p)) ||
            ((stakeHit is not null || snareHit) && !IsSafeAfterPublicExpiry(next, state.SideToMove, turnAdvanced: true)))
        {
            next.Result = state.SideToMove == Side.Red ? "black_win" : "red_win";
            next.EndReason = snareHit ? "river_snare" : "river_stake";
        }

        return ApplyMoveResult.Success(next, stakeHit);
    }

    // ApplyTeamSkill: Entry legacy chưa thực thi; API đang dùng MatchTurnRules.ApplySkill và CommandSkillDispatcher, không đi qua stub này.
    public ApplyMoveResult ApplyTeamSkill(GameState state, int skillSlot) =>
        ApplyMoveResult.Failure(state, "SKILL_NOT_IMPLEMENTED", $"Team skill slot {skillSlot} has no implemented handler.");

    // IsSafeAfterPublicExpiry: Kiểm an toàn Tướng hiện tại và sau bước hết hiệu ứng công khai; không giải bẫy ẩn để làm lộ ô bẫy qua legal list.
    public bool IsSafeAfterPublicExpiry(GameState state, Side actor, bool turnAdvanced = false)
    {
        if (IsInCheck(state, actor)) return false;
        if (state.SkillTimingVersion < 2) return true;
        var turn = state.TurnIndex + (turnAdvanced ? 0 : 1);
        // Xác định timer có giảm ở lượt kế tiếp không; bỏ qua timer vừa tạo trong lượt hiện tại khi kiểm an toàn sau hết hạn.
        bool Ticks(int? created) => created != turn - 1;
        // Only clone for a public boundary that can change king safety; never resolve hidden snares here.
        var expires = state.Pieces.Any(p => p.Effects.Any(e => e.RemainingTurns == 1 && Ticks(e.CreatedAtTurn)) ||
            p.TraitState.GetValueOrDefault(SkillKeys.QuangTrungCooldownRemainingKey) == 1 &&
            Ticks(p.TraitState.GetValueOrDefault(SkillKeys.HeroCooldownStartedAtTurnKey))) ||
            state.Obstacles.Any(o => o.RemainingLifetime == 1 && Ticks(o.CreatedAtTurn)) ||
            state.EffectInstances.Any(e => e.RemainingDuration == 1 && Ticks(e.CreatedAtTurn));
        if (!expires) return true;
        var preview = state.Clone();
        preview.TurnIndex = turn;
        return !IsInCheck(TurnLifecycle.Apply(preview, Opposite(actor)).State, actor);
    }

    // IsInCheck: Xét Tướng thiếu, lộ mặt hai Tướng và các quân địch đang khống chế ô Tướng.
    public bool IsInCheck(GameState state, Side side)
    {
        var general = state.Pieces.FirstOrDefault(x => x.Side == side && x.Class == PieceClass.General && IsAlive(x));
        if (general?.Position is not { } generalPosition) return true;
        if (general.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0)) return false;

        var otherGeneral = state.Pieces.FirstOrDefault(x => x.Side != side && x.Class == PieceClass.General && IsAlive(x));
        if (otherGeneral?.Position is { } otherPosition && otherPosition.X == generalPosition.X &&
            CountBlockers(state, generalPosition, otherPosition) == 0) return true;

        return state.Pieces
            .Where(x => x.Side != side && IsAlive(x))
            .Any(x => (GeneratePseudoDestinations(state, x, attacksOnly: true).Contains(generalPosition) ||
                (IsQuangTrung(x) && !IsRooted(x) &&
                 x.TraitState.GetValueOrDefault(SkillKeys.QuangTrungCooldownKey) == 1 &&
                 x.TraitState.GetValueOrDefault(SkillKeys.QuangTrungCooldownRemainingKey) is not > 0 &&
                 _handlers.TryGet(SkillKeys.QuangTrungSpecialMove, out var special) &&
                 special.GenerateDestinations(state, x).Contains(generalPosition) &&
                 !IsBlockedByTerrainEffect(state, x, generalPosition))) &&
                FindPublicStake(state, x, generalPosition) is null);
    }

    // GeneratePseudoDestinations: Sinh đích theo class/handler trước khi lọc an toàn Tướng; tham số attacksOnly hiện chưa được tách xử lý trong thân hàm.
    // Phase 3.5: Each destination is validated against Active EffectInstances before being yielded.
    // Step 5 (Hero Skills): Quang Trung cooldown-gated movement; Phạm Ngũ Lão hoành sóc pass-through.
    private IEnumerable<BoardPoint> GeneratePseudoDestinations(GameState state, PieceState piece, bool attacksOnly)
    {
        if (piece.Position is not { } from || IsRooted(piece)) yield break;
        if (piece.MovementImplementationKey is not null)
        {
            // Step 5 Hero Skill routing: resolve the effective handler key for hero-specific skills.
            var effectiveKey = piece.MovementImplementationKey;
            if (_handlers.TryGet(effectiveKey, out var custom))
            {
                foreach (var point in custom.GenerateDestinations(state, piece))
                    if (!IsBlockedByTerrainEffect(state, piece, point))
                        yield return point;
            }
            yield break;
        }

        switch (piece.Class)
        {
            case PieceClass.General:
                foreach (var (dx, dy) in Orthogonal)
                {
                    var to = new BoardPoint(from.X + dx, from.Y + dy);
                    if (InPalace(piece.Side, to) && !IsBlockedByTerrainEffect(state, piece, to))
                        yield return to;
                }
                break;
            case PieceClass.Advisor:
                foreach (var (dx, dy) in Diagonal)
                {
                    var to = new BoardPoint(from.X + dx, from.Y + dy);
                    if (InPalace(piece.Side, to) && !IsBlockedByTerrainEffect(state, piece, to))
                        yield return to;
                }
                break;
            case PieceClass.Elephant:
                foreach (var (dx, dy) in Diagonal)
                {
                    var eye = new BoardPoint(from.X + dx, from.Y + dy);
                    var to = new BoardPoint(from.X + 2 * dx, from.Y + 2 * dy);
                    if (to.IsOnBoard && RulesGeometry.IsHomeSide(piece.Side, to.Y) && !RulesGeometry.IsBlocked(state, eye)
                        && !IsBlockedByTerrainEffect(state, piece, to))
                        yield return to;
                }
                break;
            case PieceClass.Rook:
                foreach (var point in RayMoves(state, piece, cannon: false))
                    if (!IsBlockedByTerrainEffect(state, piece, point))
                        yield return point;
                break;
            case PieceClass.Cannon:
                foreach (var point in RayMoves(state, piece, cannon: true))
                    if (!IsBlockedByTerrainEffect(state, piece, point))
                        yield return point;
                break;
            case PieceClass.Horse:
                foreach (var (dx, dy) in new[] { (2, 1), (2, -1), (-2, 1), (-2, -1), (1, 2), (-1, 2), (1, -2), (-1, -2) })
                {
                    var leg = Math.Abs(dx) == 2
                        ? new BoardPoint(from.X + Math.Sign(dx), from.Y)
                        : new BoardPoint(from.X, from.Y + Math.Sign(dy));
                    var to = new BoardPoint(from.X + dx, from.Y + dy);
                    if (to.IsOnBoard && !RulesGeometry.IsBlocked(state, leg)
                        && !IsBlockedByTerrainEffect(state, piece, to))
                        yield return to;
                }
                break;
            case PieceClass.Soldier:
                var direction = piece.Side == Side.Red ? 1 : -1;
                var forward = new BoardPoint(from.X, from.Y + direction);
                if (forward.IsOnBoard && !IsBlockedByTerrainEffect(state, piece, forward))
                    yield return forward;
                var crossed = piece.Side == Side.Red ? from.Y >= 5 : from.Y <= 4;
                if (piece.Effects.Any(e => e.Code == FactionSkillHandler.Rally && e.RemainingTurns > 0))
                {
                    var directions = crossed ? new[] { (0, direction), (-1, 0), (1, 0) } : new[] { (0, direction) };
                    foreach (var (dx, dy) in directions)
                    {
                        var middle = new BoardPoint(from.X + dx, from.Y + dy);
                        var end = new BoardPoint(from.X + 2 * dx, from.Y + 2 * dy);
                        if (end.IsOnBoard && PieceAt(state, middle) is null && !state.Obstacles.Any(o => o.Position == middle) &&
                            !IsBlockedByTerrainEffect(state, piece, middle) &&
                            !IsBlockedByTerrainEffect(state, piece, end)) yield return end;
                    }
                }
                if (crossed)
                {
                    if (from.X > 0)
                    {
                        var left = new BoardPoint(from.X - 1, from.Y);
                        if (!IsBlockedByTerrainEffect(state, piece, left))
                            yield return left;
                    }
                    if (from.X < 8)
                    {
                        var right = new BoardPoint(from.X + 1, from.Y);
                        if (!IsBlockedByTerrainEffect(state, piece, right))
                            yield return right;
                    }
                }
                break;
        }
    }

    // RayMoves: Duyệt từng tia cho Xe/Pháo; Pháo cần một vật cản làm ngòi trước khi ăn.
    private static IEnumerable<BoardPoint> RayMoves(GameState state, PieceState piece, bool cannon)
    {
        var from = piece.Position!.Value;
        foreach (var (dx, dy) in Orthogonal)
        {
            var screened = false;
            for (var distance = 1; distance <= 9; distance++)
            {
                var to = new BoardPoint(from.X + dx * distance, from.Y + dy * distance);
                if (!to.IsOnBoard) break;
                var target = PieceAt(state, to);
                var obstacle = state.Obstacles.Any(x => x.Position == to && RulesGeometry.IsBlockingObstacle(x));
                var occupied = target is not null || obstacle;

                if (!cannon)
                {
                    if (obstacle)
                    {
                        if (state.Obstacles.Any(x => x.Position == to && x.Kind == SkillKeys.ObstacleKindRao))
                            yield return to;
                        break;
                    }
                    if (target is null) yield return to;
                    else { yield return to; break; }
                    continue;
                }

                if (!screened)
                {
                    if (!occupied) yield return to;
                    else if (state.Obstacles.Any(x => x.Position == to && x.Kind == SkillKeys.ObstacleKindThanh))
                    {
                        yield return to;
                        break;
                    }
                    else screened = true;
                }
                else if (occupied)
                {
                    if (target is not null || state.Obstacles.Any(x => x.Position == to && x.Kind is SkillKeys.ObstacleKindThanh or SkillKeys.ObstacleKindRao))
                        yield return to;
                    break;
                }
            }
        }
    }

    // MoveUnchecked: Clone rồi di chuyển/đánh dấu quân bị ăn; chỉ gọi AfterMove khi thực sự apply, không khi mô phỏng legal.
    private GameState MoveUnchecked(GameState state, Guid pieceId, BoardPoint to, bool runHandler)
    {
        var next = state.Clone();
        var piece = next.Pieces.Single(x => x.PieceId == pieceId);
        var from = piece.Position!.Value;
        var captured = PieceAt(next, to);

        // Resolve effective handler key for all checks below.
        var effectiveKey = piece.MovementImplementationKey;

        // Lý Thường Kiệt Pháo destroys the Thành at its destination and moves into that square.
        var destroyedObstacle = next.Obstacles.FirstOrDefault(o => o.Position == to &&
            (o.Kind == SkillKeys.ObstacleKindRao ||
             (o.Kind == SkillKeys.ObstacleKindThanh &&
              (piece.Class == PieceClass.Cannon || piece.MovementImplementationKey == SkillKeys.LyThuongKietXe))));
        if (destroyedObstacle is not null)
        {
            next.Obstacles.Remove(destroyedObstacle);
            next.ObstacleMetadata.Remove(destroyedObstacle.ObstacleId);
        }

        // Apply the move: update piece position and handle normal piece capture.
        if (captured is not null)
        {
            captured.Position = null;
            captured.Status = PieceStatus.Captured;
        }
        piece.Position = to;

        if (runHandler && !state.PublicRiverStakes && !piece.Effects.Any(e => e.Code == SkillKeys.ShieldEffect && e.RemainingTurns > 0) &&
            next.Obstacles.Any(o => o.Position == to && o.Kind == SkillKeys.ObstacleKindThDTuongCoc &&
                next.ObstacleMetadata.TryGetValue(o.ObstacleId, out var owner) && owner.Placer != piece.Side))
        {
            piece.Position = null;
            piece.Status = PieceStatus.Captured;
        }

        if (piece.Status == PieceStatus.Captured) return next;

        if (runHandler)
        {
            // Run the standard handler's AfterMove (e.g., WildElephant lastMoveDistance).
            // Use the already-resolved effectiveKey from above.
            if (_handlers.TryGet(effectiveKey, out var handler))
                handler.AfterMove(piece, from, to);

            // Hoành Sóc applies to the next move by this piece, whether or not it crosses an ally.
            if (effectiveKey == SkillKeys.HoanhSoc)
                piece.TraitState.Remove(SkillKeys.HoanhSocChargedKey);

            if (captured is not null)
                GrantHoanhSocChargeAfterCapture(piece);

        }

        return next;
    }

    // IsRooted: Đọc hiệu ứng khóa chân còn hạn để chặn sinh nước di chuyển của quân.
    private static bool IsRooted(PieceState piece) =>
        piece.Effects.Any(e => e.Code == FactionSkillHandler.Rooted && e.RemainingTurns > 0);

    // CrossedCells: Liệt kê các ô một nước đi chạm, gồm chân Mã khi phù hợp; dùng giải bẫy theo đường đi thay vì chỉ ô đích.
    private static IEnumerable<BoardPoint> CrossedCells(PieceClass @class, BoardPoint from, BoardPoint to)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        if (@class == PieceClass.Horse && Math.Abs(dx) + Math.Abs(dy) == 3 && dx != 0 && dy != 0)
            yield return Math.Abs(dx) == 2 ? new BoardPoint(from.X + Math.Sign(dx), from.Y) : new BoardPoint(from.X, from.Y + Math.Sign(dy));
        else if (dx == 0 || dy == 0 || Math.Abs(dx) == Math.Abs(dy))
            for (var i = 1; i < Math.Max(Math.Abs(dx), Math.Abs(dy)); i++)
                yield return new BoardPoint(from.X + i * Math.Sign(dx), from.Y + i * Math.Sign(dy));
        yield return to;
    }

    /// <summary>
    /// After a successful capture by Phạm Ngũ Lão, grants the hoành sóc charge.
    /// The charge is stored in TraitState["hoanhSocCharged"] = 1.
    /// This is a ONE-MOVE charge, consumed by the next move of this piece.
    /// Repeated captures refresh the single-use charge; it never stacks.
    /// </summary>
    private static void GrantHoanhSocChargeAfterCapture(PieceState piece)
    {
        // Only Phạm Ngũ Lão (rook.hoanh_soc) gets the charge.
        if (piece.MovementImplementationKey != SkillKeys.HoanhSoc) return;
        // Do NOT stack — if already charged, leave the existing charge.
        if (piece.TraitState.ContainsKey(SkillKeys.HoanhSocChargedKey)) return;
        piece.TraitState[SkillKeys.HoanhSocChargedKey] = 1;
    }

    // IsQuangTrung: Nhận diện Tướng có movement/trait Quang Trung từ dữ liệu frozen trước khi sinh hoặc thực hiện active đặc biệt.
    private static bool IsQuangTrung(PieceState piece) => piece.Class == PieceClass.General &&
        (piece.TraitImplementationKey == SkillKeys.QuangTrungSpecialMove ||
         piece.TraitImplementationKey == "general.orthogonal_range_3" ||
         piece.MovementImplementationKey == "general.orthogonal_range_3");

    // CountBlockers: Đếm vật cản giữa hai tọa độ thẳng hàng; dùng kiểm tra hai Tướng đối mặt.
    private static int CountBlockers(GameState state, BoardPoint from, BoardPoint to)
    {
        var dx = Math.Sign(to.X - from.X);
        var dy = Math.Sign(to.Y - from.Y);
        var current = new BoardPoint(from.X + dx, from.Y + dy);
        var count = 0;
        while (current != to)
        {
            if (RulesGeometry.IsBlocked(state, current)) count++;
            current = new(current.X + dx, current.Y + dy);
        }
        return count;
    }

    // PieceAt: Tìm quân còn sống ở một tọa độ.
    private static PieceState? PieceAt(GameState state, BoardPoint point) =>
        state.Pieces.FirstOrDefault(x => IsAlive(x) && x.Position == point);
    // IsAlive: Quân được tính còn sống khi status Alive và có position.
    private static bool IsAlive(PieceState piece) => piece.Status == PieceStatus.Alive && piece.Position is not null;
    // Opposite: Đổi Red sang Black hoặc ngược lại.
    private static Side Opposite(Side side) => side == Side.Red ? Side.Black : Side.Red;
    // InPalace: Kiểm tra ô nằm trên bàn và trong cung của đúng bên.
    private static bool InPalace(Side side, BoardPoint point) => point.IsOnBoard && point.X is >= 3 and <= 5 &&
        (side == Side.Red ? point.Y is >= 0 and <= 2 : point.Y is >= 7 and <= 9);
}
