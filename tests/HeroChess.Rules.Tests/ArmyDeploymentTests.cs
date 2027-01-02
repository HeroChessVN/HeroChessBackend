using HeroChess.Rules;
using Xunit;

namespace HeroChess.Rules.Tests;

public sealed class ArmyDeploymentTests
{
    [Theory]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    public void FullArmyChargesEverySoldierAtBudgetBoundary(int total)
    {
        var army = Minimum(); // 15 SP
        foreach (var x in new[] { 1, 2, 3, 5, 6, 7 })
            army.Add(army[3] with { EntryNo = army.Count + 1, Position = new(x, 3) });
        foreach (var x in new[] { 0, 2, 6, 8 })
            army.Add(new(army.Count + 1, Guid.NewGuid(), null, PieceClass.Cannon, 7, new(x, 2)));
        army[^1] = army[^1] with { SetupPoints = total - 42 };
        var errors = ArmyDeployment.Validate(army, 50, 10, limits: new());
        if (total <= 50) Assert.Empty(errors);
        else Assert.Equal("SP_BUDGET_EXCEEDED", Assert.Single(errors).Code);
    }

    [Theory]
    [InlineData("elephant.diagonal_range", 4, 4, 4)]
    [InlineData("elephant.alternating_distance", 2, 2, 2)]
    [InlineData("elephant.river_crossing", 1, 1, 1)]
    [InlineData("quang_trung.special_move", 4, 4, 0)]
    public void TraitRangeComesFromFrozenParameters(string key, int distance, int x, int y)
    {
        Assert.True(new MovementHandlerRegistry().TryGet(key, out var handler));
        var piece = new PieceState { Side = Side.Red, Position = new(0, 0),
            TraitParameters = System.Text.Json.JsonSerializer.SerializeToElement(new { maxSteps = distance }) };
        var destinations = handler.GenerateDestinations(new GameState(), piece).ToArray();
        Assert.Contains(new BoardPoint(x, y), destinations);
        Assert.DoesNotContain(destinations, p => p.X > distance || p.Y > distance);
    }

    [Theory]
    [InlineData(PieceClass.Horse)]
    [InlineData(PieceClass.Elephant)]
    public void NewRanksAndClassCapsAreReleaseSpecific(PieceClass type)
    {
        var army = Minimum();
        foreach (int x in new[] { 0, 2, 6, 8 })
            army.Add(new(army.Count + 1, Guid.NewGuid(), Guid.NewGuid(), type, 3, new(x, 2)));
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10), e => e.Code == "INVALID_DEPLOYMENT");
        Assert.Empty(ArmyDeployment.Validate(army, 50, 10, limits: new()));
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10, limits: new(MaxHorses: 5, MaxElephants: 5)),
            e => e.Code == "CLASS_COUNT_" + type.ToString().ToUpperInvariant());
        army[^1] = army[^1] with { Class = PieceClass.Rook };
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10, limits: new()), e => e.Code == "INVALID_DEPLOYMENT");
    }

    [Fact]
    public void NineSoldiersCanRepeatOnlyWithinTheirConfiguredLimit()
    {
        var army = Minimum();
        foreach (int x in new[] { 1, 2, 3, 5, 6, 7 })
            army.Add(army[3] with { EntryNo = army.Count + 1, Position = new(x, 3) });
        Assert.Empty(ArmyDeployment.Validate(army, 50, 10, limits: new()));
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10, draft: true, limits: new(MaxSoldiers: 8)),
            e => e.Code == "CLASS_COUNT_SOLDIER");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(1000000)]
    public void RejectOutOfRangePieceCost(int sp)
    {
        var army = Minimum();
        army[1] = army[1] with { SetupPoints = sp };
        Assert.Contains(new ArmyDeploymentError("HERO_SP_OUT_OF_RANGE", 2), ArmyDeployment.Validate(army, 50, 10));
    }

    [Fact]
    public void DuplicateAdvisorFailsEvenWithoutHistoricalIdentity()
    {
        var army = Minimum();
        army[2] = army[2] with { HeroId = army[1].HeroId };
        foreach (var draft in new[] { true, false })
            Assert.Equal(new int?[] { 2, 3 }, ArmyDeployment.Validate(army, 50, 10, draft)
                .Where(x => x.Code == "DUPLICATE_HERO").Select(x => x.EntryNo));
    }

    [Fact]
    public void OnlyDraftMayOmitDeploymentCoordinates()
    {
        var army = Minimum();
        army[6] = army[6] with { Position = null };
        Assert.Empty(ArmyDeployment.Validate(army, 50, 10, draft: true));
        Assert.Equal(new ArmyDeploymentError("POSITION_REQUIRED", 7), Assert.Single(ArmyDeployment.Validate(army, 50, 10)));
    }

    private static List<ArmyEntry> Minimum()
    {
        var pawn = Guid.NewGuid();
        return [new(1, Guid.NewGuid(), null, PieceClass.General, 0, new(4, 0)),
            new(2, Guid.NewGuid(), null, PieceClass.Advisor, 1, new(3, 0)),
            new(3, Guid.NewGuid(), null, PieceClass.Advisor, 1, new(5, 0)),
            new(4, pawn, null, PieceClass.Soldier, 1, new(4, 3)),
            new(5, pawn, null, PieceClass.Soldier, 1, new(0, 3)),
            new(6, pawn, null, PieceClass.Soldier, 1, new(8, 3)),
            new(7, Guid.NewGuid(), null, PieceClass.Elephant, 2, new(2, 0)),
            new(8, Guid.NewGuid(), null, PieceClass.Elephant, 2, new(6, 0)),
            new(9, Guid.NewGuid(), null, PieceClass.Horse, 3, new(1, 0)),
            new(10, Guid.NewGuid(), null, PieceClass.Horse, 3, new(7, 0))];
    }

    [Fact] public void ReadyRequiresBothMinimumsButDraftOnlyChecksUpperLimit()
    {
        var army = Minimum();
        Assert.Contains(ArmyDeployment.Validate(army.Take(9).ToArray(), 50, 10), e => e.Code == "ENTRY_COUNT");
        for (int i = 6; i < 10; i++) army[i] = army[3] with { EntryNo = i + 1, Position = new(new[] { 1, 3, 5, 7 }[i - 6], 3) };
        Assert.Empty(ArmyDeployment.Validate(army, 50, 10, draft: true));
        Assert.Equal("MAJOR_SUPPORT_COUNT", Assert.Single(ArmyDeployment.Validate(army, 50, 10)).Code);
        army[6] = Minimum()[6];
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10), e => e.Code == "MAJOR_SUPPORT_COUNT");
        army[7] = Minimum()[7];
        Assert.Empty(ArmyDeployment.Validate(army, 50, 10));
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10, minArmyPieces: 11), e => e.Code == "ENTRY_COUNT");
        Assert.Contains(ArmyDeployment.Validate(army, 50, 10, minMajorAndSupportPieces: 3), e => e.Code == "MAJOR_SUPPORT_COUNT");
    }

    [Fact] public void RepeatedSoldierIsCountedAsSeparatePiece() => Assert.Empty(ArmyDeployment.Validate(Minimum(), 50, 10));
    [Theory]
    [InlineData(PieceClass.Rook)]
    [InlineData(PieceClass.Elephant)]
    [InlineData(PieceClass.Horse)]
    [InlineData(PieceClass.Cannon)]
    public void FourRowDeploymentReservesPalaceCenterOnlyDuringSetup(PieceClass type)
    {
        var entries = Minimum();
        entries.Add(new(11, Guid.NewGuid(), null, type, 3, new(4, 1)));
        foreach (var draft in new[] { true, false })
            Assert.Equal(new ArmyDeploymentError("PALACE_CENTER_OCCUPIED", 11),
                Assert.Single(ArmyDeployment.Validate(entries, 50, 10, draft)));
        Assert.Empty(ArmyDeployment.Validate([entries[^1]], 50, 10, draft: true, deploymentVersion: 2));
        entries[^1] = entries[^1] with { Position = new(3, 1) };
        Assert.Empty(ArmyDeployment.Validate(entries, 50, 10));
    }

    [Fact] public void MissingScreenIsRejected()
    {
        var entries = Minimum(); entries[3] = entries[3] with { Position = new(2, 3) };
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
    [Fact]
    public void FourRowsAllowForwardCannonsAndKeepLegacyRulesSeparate()
    {
        var entries = Minimum();
        entries.Add(new(11, Guid.NewGuid(), null, PieceClass.Cannon, 6, new(1, 2)));
        Assert.Empty(ArmyDeployment.Validate(entries, 50, 10));
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10, deploymentVersion: 2), e => e.Code == "INVALID_DEPLOYMENT");
        var legacy = Minimum().Select(e => e.Class == PieceClass.Soldier
            ? e with { Position = new(e.Position!.Value.X, 2) } : e).ToArray();
        Assert.Empty(ArmyDeployment.Validate(legacy, 50, 10, deploymentVersion: 2));
        Assert.Contains(ArmyDeployment.Validate(legacy, 50, 10), e => e.Code == "GENERAL_SCREEN_REQUIRED");
    }
    [Theory]
    [InlineData(PieceClass.Soldier, 1, 2)]
    [InlineData(PieceClass.Soldier, 1, 4)]
    [InlineData(PieceClass.Cannon, 1, 3)]
    [InlineData(PieceClass.Rook, 0, 2)]
    [InlineData(PieceClass.Elephant, 3, 3)]
    [InlineData(PieceClass.General, 4, 1)]
    public void InvalidZonesAreRejected(PieceClass type, int x, int y)
    {
        var entries = new[] { new ArmyEntry(1, Guid.NewGuid(), null, type, 1, new(x,y)) };
        Assert.Contains(ArmyDeployment.Validate(entries, 50, 10, true), e => e.Code == "INVALID_DEPLOYMENT");
    }
}
