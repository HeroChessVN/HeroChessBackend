// Vai trò file: Snapshot nội dung đã đóng băng và options của matchmaking/runtime; khác với DTO trả client.
using System.Text.Json;

namespace HeroChess.Api.Services;

// FrozenLineup: Bản sao lineup dùng trong trận; sửa/xóa lineup nguồn không sửa snapshot.
public sealed record FrozenLineup(Guid LineupId, int Revision, int TotalSp, IReadOnlyList<FrozenPiece> Pieces, IReadOnlyList<FrozenSkill> Skills,
    string? Name = null);
// FrozenPiece: Hero/class/SP/vị trí đã đóng băng cho một slot; snapshot cũ có thêm trait vẫn đọc được.
public sealed record FrozenPiece(int SlotNo, Guid HeroId, string ClassCode, int SetupPoints, int StartX, int StartY, Guid? CosmeticId,
    string? HeroName = null, string? MovementImplementationKey = null, string? TraitKind = null,
    string? TraitImplementationKey = null, string? TraitName = null, string? TraitDescription = null, JsonElement? TraitParameters = null);
// FrozenSkill: Thông số skill đã chốt cho trận; dispatcher/runtime đọc snapshot này để catalog đổi không sửa luật giữa trận.
public sealed record FrozenSkill(int SlotNo, Guid SkillId, string ImplementationKey, int? MaxUses, int CooldownTurns,
    string? Name = null, string? Description = null, JsonElement? Parameters = null);
// RulesetSnapshot: Bộ luật và policy thưởng/Elo của trận, giữ đúng giá trị dù config sau này đổi.
public sealed record RulesetSnapshot(string Code, int SetupBudget, int TurnSeconds, int ActionLimit, JsonElement Config,
    string RatingPolicyVersion, string RewardPolicyVersion, int EloKFactor, int WinnerCoinReward, int DrawCoinReward, bool HeroTraitsEnabled = false,
    string ActionLimitPolicy = "remaining_sp", int SelectionSeconds = 120);

// MatchmakingOptions: Cửa sổ Elo cho ghép ranked.
public sealed class MatchmakingOptions
{
    public int EloWindow { get; set; } = 200;
}

// MatchRuntimeOptions: Options vé WS, giới hạn message, worker poll, reward/K, budget bot và timeout selection.
public sealed class MatchRuntimeOptions
{
    public bool HeroTraitsEnabled { get; set; }
    public bool NewFactionSkillsEnabled { get; set; }
    public int WebSocketTicketSeconds { get; set; } = 30;
    public int MaxWebSocketMessageBytes { get; set; } = 64 * 1024;
    public int TimeoutPollMilliseconds { get; set; } = 500;
    public int WinnerCoinReward { get; set; } = 10;
    public int DrawCoinReward { get; set; } = 5;
    public int EloKFactor { get; set; } = 32;
    public int BotThinkMilliseconds { get; set; } = 250;
    public int BotQueueCapacity { get; set; } = 128;
    public int BotWorkerCount { get; set; } = 1;
    /// <summary>Các cấp dùng thuật toán mới. Nếu thiếu cấu hình, API bật cả ba cấp cho trận mới.</summary>
    public string[] UpgradedBotDifficulties { get; set; } = [];
    public int SelectionSeconds { get; set; } = 120;
}
