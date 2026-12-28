namespace HeroChess.Contracts;

/// <summary>Thông số gameplay của một bản phát hành; miền nghiệp vụ được kiểm trên máy chủ.</summary>
public sealed record GameplayConfiguration
{
    public int SetupBudget { get; init; } = 50;
    public int MinArmyPieces { get; init; } = 10;
    public int MaxArmyPieces { get; init; } = 20;
    public int MinMajorAndSupportPieces { get; init; } = 2;
    public int MaxRooks { get; init; } = 3;
    public int MaxCannons { get; init; } = 4;
    public int MaxHorses { get; init; } = 6;
    public int MaxElephants { get; init; } = 6;
    public int MinSoldiers { get; init; } = 3;
    public int MaxSoldiers { get; init; } = 9;
    public int HeroSpMaximum { get; init; } = 10;
    public int TurnSeconds { get; init; } = 90;
    public int ActionLimit { get; init; } = 150;
    public int QueueSeconds { get; init; } = 120;
    public int SelectionSeconds { get; init; } = 120;
    public int EloWindow { get; init; } = 200;
    public int EloKFactor { get; init; } = 32;
    public int WinnerCoinReward { get; init; } = 10;
    public int DrawCoinReward { get; init; } = 5;
}

/// <summary>Miền số nguyên cho form Admin và validation BE; không thay giới hạn engine.</summary>
public sealed record IntegerParameterPolicy(int Minimum, int Maximum, int Step = 1);

/// <summary>Tạo bản nháp từ bản hiện hành; không tự phát hành.</summary>
public sealed record CreateGameReleaseRequest(string Version);
/// <summary>Thay cấu hình bản nháp theo revision; chỉ publish mới áp dụng vào trận mới.</summary>
public sealed record UpdateGameReleaseRequest(int ExpectedRevision, GameplayConfiguration Configuration,
    IReadOnlyDictionary<string, IntegerParameterPolicy>? ParameterPolicy, string ChangelogTitle,
    string ChangelogBody, string MinClientVersion, int? ExpectedPolicyRevision = null, bool UpgradeLamSon = false);
public sealed record PublishGameReleaseRequest(int ExpectedRevision, int? ExpectedPolicyRevision = null);
public sealed record ParameterPolicyDto(int Revision, IReadOnlyDictionary<string, IntegerParameterPolicy> Policy);
public sealed record UpdateParameterPolicyRequest(int ExpectedRevision, IReadOnlyDictionary<string, IntegerParameterPolicy> Policy, string Reason);
public sealed record ReleaseHeroSpRequest(int ExpectedRevision, int SetupPoints, string? Reason = null);
/// <summary>Metadata công khai; không chứa catalog nháp hoặc audit nội bộ.</summary>
public sealed record PublicGameReleaseDto(Guid Id, Guid RulesetId, string Version, int SchemaVersion,
    string MinClientVersion, GameplayConfiguration Configuration, string ChangelogTitle,
    string ChangelogBody, DateTimeOffset? PublishedAt);
public sealed record AdminGameReleaseDto(PublicGameReleaseDto Release, string Status, int Revision,
    IReadOnlyDictionary<string, IntegerParameterPolicy> ParameterPolicy,
    IReadOnlyList<ReleaseHeroSpDto> Heroes, LamSonTimingDto? LamSon = null);
public sealed record LamSonTimingDto(bool Enabled, int? SupportTurns, int? CooldownTurns, int? MaxUses, string? Error);
public sealed record ReleaseHeroSpDto(Guid Id, string Name, string ClassCode, int SetupPoints, bool IsEnabled, HeroSpEstimate? Estimate = null);

public sealed record GameplayParameterMetadataDto(IReadOnlyDictionary<string, IntegerParameterPolicy> TechnicalLimits,
    IReadOnlyList<int> EloKFactors);

/// <summary>Miền nghiệp vụ mặc định đã chốt cho phiên bản Army Builder mới.</summary>
public static class GameplayParameterDefaults
{
    /// <summary>Biên kỹ thuật của engine/storage; miền nghiệp vụ của mỗi nháp phải nằm bên trong.</summary>
    public static GameplayParameterMetadataDto Metadata() => new(new Dictionary<string, IntegerParameterPolicy>(StringComparer.Ordinal)
    {
        ["maxRooks"] = new(2, 4), ["maxCannons"] = new(2, 5), ["maxHorses"] = new(2, 8), ["maxElephants"] = new(2, 8),
        ["minSoldiers"] = new(1, 5), ["maxSoldiers"] = new(5, 9),
        ["minArmyPieces"] = new(10, 14), ["maxArmyPieces"] = new(16, 20), ["minMajorAndSupportPieces"] = new(2, 5),
        ["setupBudget"] = new(40, 60), ["heroSpMaximum"] = new(1, 100), ["turnSeconds"] = new(1, 3600),
        ["actionLimit"] = new(1, 2000), ["queueSeconds"] = new(1, 3600), ["selectionSeconds"] = new(1, 600),
        ["eloWindow"] = new(1, 1000), ["eloKFactor"] = new(16, 48, 8),
        ["winnerCoinReward"] = new(1, 10000), ["drawCoinReward"] = new(0, 10000)
    }, new[] { 16, 24, 32, 40, 48 });

    public static IReadOnlyDictionary<string, IntegerParameterPolicy> Create() =>
        new Dictionary<string, IntegerParameterPolicy>(StringComparer.Ordinal)
        {
            ["maxRooks"] = new(2, 4), ["maxCannons"] = new(2, 5), ["maxHorses"] = new(2, 8), ["maxElephants"] = new(2, 8),
            ["minSoldiers"] = new(1, 5), ["maxSoldiers"] = new(5, 9),
            ["minArmyPieces"] = new(10, 14), ["maxArmyPieces"] = new(16, 20), ["minMajorAndSupportPieces"] = new(2, 5),
            ["setupBudget"] = new(40, 60), ["heroSpMaximum"] = new(1, 20),
            ["turnSeconds"] = new(30, 120), ["actionLimit"] = new(100, 200),
            ["queueSeconds"] = new(60, 300), ["selectionSeconds"] = new(30, 120),
            ["eloWindow"] = new(100, 500), ["eloKFactor"] = new(16, 48, 8),
            ["winnerCoinReward"] = new(5, 20), ["drawCoinReward"] = new(0, 10)
        };
}
