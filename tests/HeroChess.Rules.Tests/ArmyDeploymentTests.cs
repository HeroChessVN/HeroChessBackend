using HeroChess.Rules;
using Xunit;

namespace HeroChess.Rules.Tests;

public sealed class ArmyDeploymentTests
{
    private static List<ArmyEntry> Minimum()
    {
        var pawn = Guid.NewGuid();
        return [new(1, Guid.NewGuid(), null, PieceClass.General, 0, new(4, 0)),
            new(2, Guid.NewGuid(), null, PieceClass.Advisor, 1, new(3, 0)),
            new(3, Guid.NewGuid(), null, PieceClass.Advisor, 1, new(5, 0)),
            new(4, pawn, null, PieceClass.Soldier, 1, new(4, 2)),
            new(5, pawn, null, PieceClass.Soldier, 1, new(0, 2)),
            new(6, pawn, null, PieceClass.Soldier, 1, new(8, 2))];
    }

    [Fact] public void RepeatedSoldierIsCountedAsSeparatePiece() => Assert.Empty(ArmyDeployment.Validate(Minimum(), 50, 10));
    [Fact] public void MissingScreenIsRejected()
    {
        var entries = Minimum(); entries[3] = entries[3] with { Position = new(2, 2) };
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10), x => x.Code == "GENERAL_SCREEN_REQUIRED");
    }
    [Fact] public void DuplicateHistoricalCharacterAcrossClassesIsRejected()
    {
        var entries = Minimum(); var character = Guid.NewGuid();
        entries[0] = entries[0] with { CharacterId = character };
        entries[1] = entries[1] with { CharacterId = character };
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10), x => x.Code == "DUPLICATE_CHARACTER");
    }
    [Fact] public void DraftAllowsMissingPositionButStillRejectsCollision()
    {
        var entries = Minimum().Take(3).Select(x => x with { Position = null }).ToList();
        Assert.Empty(ArmyDeployment.Validate(entries, 50, 10, true));
        entries[0] = entries[0] with { Position = new(4, 0) };
        entries[1] = entries[1] with { Position = new(4, 0) };
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10, true), x => x.Code == "DUPLICATE_POSITION");
    }
    [Fact] public void RepeatedPawnCostsAreNotDeduplicated()
    {
        var entries = Minimum();
        for (var i = 3; i < 6; i++) entries[i] = entries[i] with { SetupPoints = 10 };
        Assert.Contains(ArmyDeployment.Validate(entries, 30, 10), x => x.Code == "SP_BUDGET_EXCEEDED");
    }
    [Theory]
    [InlineData(PieceClass.Rook, 0, 2)]
    [InlineData(PieceClass.Elephant, 3, 3)]
    [InlineData(PieceClass.General, 4, 1)]
    public void InvalidZonesAreRejected(PieceClass type, int x, int y)
    {
        var entries = new[] { new ArmyEntry(1, Guid.NewGuid(), null, type, 1, new(x,y)) };
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10, true), e => e.Code == "INVALID_DEPLOYMENT");
    }
}
