namespace HeroChess.Rules;

/// <summary>Một quân trong đội hình triển khai; thông tin Hero/SP phải lấy từ catalog đáng tin cậy.</summary>
public sealed record ArmyEntry(int EntryNo, Guid HeroId, Guid? CharacterId, PieceClass Class,
    int SetupPoints, BoardPoint? Position);

/// <summary>Lỗi bố trí, có thể gắn với một quân cụ thể.</summary>
public sealed record ArmyDeploymentError(string Code, int? EntryNo = null);

/// <summary>Luật bố trận bất đối xứng do máy chủ kiểm tra khi lưu và sử dụng đội hình.</summary>
public static class ArmyDeployment
{
    // Không truyền Limits khi đọc luật cũ (chỉ Pháo được đặt ở hàng 3).
    public sealed record Limits(int MaxRooks = 3, int MaxCannons = 4, int MaxHorses = 6,
        int MaxElephants = 6, int MinSoldiers = 3, int MaxSoldiers = 9);

    /// <summary>Giới hạn quân của từng hệ, dùng chung cho catalog và kiểm tra đội hình.</summary>
    public static (int Min, int Max) ClassLimits(PieceClass type, Limits? limits = null) => type switch
    {
        PieceClass.General => (1, 1), PieceClass.Advisor => (2, 2),
        PieceClass.Rook => (0, limits?.MaxRooks ?? 3),
        PieceClass.Soldier => (limits?.MinSoldiers ?? 3, limits?.MaxSoldiers ?? 7),
        PieceClass.Horse => (0, limits?.MaxHorses ?? 4),
        PieceClass.Elephant => (0, limits?.MaxElephants ?? 4),
        _ => (0, limits?.MaxCannons ?? 4)
    };

    /// <summary>Kiểm số quân, vị trí, SP và trùng nhân vật. Draft được thiếu quân/vị trí nhưng không được vượt giới hạn.</summary>
    public static IReadOnlyList<ArmyDeploymentError> Validate(IReadOnlyList<ArmyEntry> entries,
        int budget, int heroSpMaximum, bool draft = false, int deploymentVersion = 3,
        int minArmyPieces = 10, int maxArmyPieces = 20, int minMajorAndSupportPieces = 2, Limits? limits = null)
    {
        if (deploymentVersion is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(deploymentVersion));
        var soldierY = deploymentVersion == 3 ? 3 : 2;
        if (budget <= 0 || heroSpMaximum <= 0) throw new ArgumentOutOfRangeException(nameof(budget));
        var errors = new List<ArmyDeploymentError>();
        // BR-DEP-12..14. Giữ miền slotNo 1..20 kể cả khi giới hạn tổng quân thấp hơn.
        if (entries.Count > maxArmyPieces || (!draft && entries.Count < minArmyPieces)) errors.Add(new("ENTRY_COUNT"));
        if (!draft && entries.Count(e => e.Class is PieceClass.Rook or PieceClass.Cannon or PieceClass.Horse or PieceClass.Elephant) < minMajorAndSupportPieces)
            errors.Add(new("MAJOR_SUPPORT_COUNT"));
        foreach (var group in entries.GroupBy(x => x.EntryNo))
            if (group.Key is < 1 or > 20 || group.Count() > 1) errors.Add(new("INVALID_ENTRY_NUMBER", group.Key));
        foreach (PieceClass type in Enum.GetValues(typeof(PieceClass)))
        {
            var (min, max) = ClassLimits(type, limits);
            var count = entries.Count(x => x.Class == type);
            if (count > max || (!draft && count < min)) errors.Add(new("CLASS_COUNT_" + type.ToString().ToUpperInvariant()));
        }
        foreach (var entry in entries)
        {
            if (!Enum.IsDefined(typeof(PieceClass), entry.Class)) errors.Add(new("UNSUPPORTED_CLASS", entry.EntryNo));
            if (entry.HeroId == Guid.Empty) errors.Add(new("HERO_REQUIRED", entry.EntryNo));
            if (entry.SetupPoints < (entry.Class == PieceClass.General ? 0 : 1) || entry.SetupPoints > heroSpMaximum)
                errors.Add(new("HERO_SP_OUT_OF_RANGE", entry.EntryNo));
            if (entry.Position is not { } position)
            {
                if (!draft) errors.Add(new("POSITION_REQUIRED", entry.EntryNo));
                continue;
            }
            var allowed = position.IsOnBoard && (entry.Class switch
            {
                PieceClass.General => position == new BoardPoint(4, 0),
                PieceClass.Advisor => position.Y == 0 && position.X is 3 or 5,
                PieceClass.Soldier => position.Y == soldierY,
                PieceClass.Horse or PieceClass.Elephant when limits != null && deploymentVersion == 3 => position.Y is 0 or 1 or 2,
                PieceClass.Cannon when deploymentVersion == 3 => position.Y is 0 or 1 or 2,
                _ => position.Y is 0 or 1
            });
            if (!allowed) errors.Add(new("INVALID_DEPLOYMENT", entry.EntryNo));
            // BR-DEP-11 chỉ áp dụng lúc bố trí bốn hàng. Trong trận, ô giữa cung vẫn đi được.
            else if (deploymentVersion == 3 && position == new BoardPoint(4, 1))
                errors.Add(new("PALACE_CENTER_OCCUPIED", entry.EntryNo));
        }
        foreach (var group in entries.Where(x => x.Position.HasValue).GroupBy(x => x.Position).Where(x => x.Count() > 1))
            foreach (var entry in group) errors.Add(new("DUPLICATE_POSITION", entry.EntryNo));
        foreach (var group in entries.GroupBy(x => x.HeroId).Where(x => x.Count() > 1 && x.Any(e => e.Class != PieceClass.Soldier)))
            foreach (var entry in group) errors.Add(new("DUPLICATE_HERO", entry.EntryNo));
        foreach (var group in entries.Where(x => x.CharacterId.HasValue).GroupBy(x => x.CharacterId)
                     .Where(x => x.Count() > 1 && x.Any(e => e.Class != PieceClass.Soldier)))
            foreach (var entry in group) errors.Add(new("DUPLICATE_CHARACTER", entry.EntryNo));
        if (!draft && !entries.Any(x => x.Class == PieceClass.Soldier && x.Position == new BoardPoint(4, soldierY)))
            errors.Add(new("GENERAL_SCREEN_REQUIRED"));
        if (entries.Sum(x => (long)x.SetupPoints) > budget) errors.Add(new("SP_BUDGET_EXCEEDED"));
        return errors;
    }
}
