// Vai trò file: Các record request/response dùng chung giữa API và client, gần Java record DTO; không có logic truy cập DB.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HeroChess.Contracts;

// ApiError: Phong bì lỗi gồm code, message, requestId và details.
public sealed record ApiError(string Code, string Message, string? RequestId = null, object? Details = null);

// MeDto: userId/role/status chung; chỉ Player có playerId/isGuest/coinBalance/elo, Admin trả các trường game null.
public sealed record MeDto(Guid UserId, string DisplayName, string Role, string Status, Guid? PlayerId = null, bool? IsGuest = null, string? CoinBalance = null, int? Elo = null,
    string? AvatarName = null, string? FrameName = null, string? AvatarUrl = null, string? Description = null, string? Uid = null);

// UpdateProfileRequest: Sửa hồ sơ hiển thị; field null nghĩa là giữ nguyên giá trị đang lưu.
public sealed record UpdateProfileRequest(string? DisplayName = null, string? AvatarName = null, string? FrameName = null, string? Description = null);

// PlayerProfileDto: Hồ sơ công khai của một tài khoản trong trận; không chứa email hay dữ liệu riêng tư.
public sealed record PlayerProfileDto(Guid PlayerId, string DisplayName, int Elo, string? AvatarName, string? FrameName, string? AvatarUrl, string? Uid = null);

// MatchSidePlayerDto: Một phe trong trận kèm hồ sơ người chơi; phe bot không có hồ sơ.
public sealed record MatchSidePlayerDto(string Side, bool IsBot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlayerProfileDto? Player,
    bool IsSelf = false, BotInfoDto? Bot = null);

/// <summary>
/// Độ khó và phiên bản strategy/search profile công khai của bot trong ticket, state hoặc lịch sử trận.
/// </summary>
public sealed record BotInfoDto(string Difficulty, string StrategyVersion, string SearchProfileVersion);

// CatalogDto: Gói catalog để client xây đội hình.
public sealed record CatalogDto(
    RulesetDto Ruleset,
    IReadOnlyList<ChessClassDto> Classes,
    IReadOnlyList<LineupSlotDto> Slots,
    IReadOnlyList<HeroDto> Heroes,
    IReadOnlyList<TraitDto> Traits,
    IReadOnlyList<FactionDto> Factions,
    IReadOnlyList<TeamSkillDto> TeamSkills, int ArmyVersion = 1);

// RulesetDto: Bộ luật đang bật được công khai cho client.
public sealed record RulesetDto(Guid Id, string Code, string Name, int SetupBudget, int TurnSeconds, int ActionLimit, JsonElement Config);
// RequiredCount chỉ dùng cho đội hình cố định. Đội hình động dùng MinCount và MaxCount.
public sealed record ChessClassDto(string Code, string NameVi, int BaseSp, int? RequiredCount, string BaseMovementCode)
{
    public int? MinCount { get; init; }
    public int? MaxCount { get; init; }
}
// LineupSlotDto: Slot và tọa độ xuất phát.
public sealed record LineupSlotDto(int SlotNo, string ClassCode, int StartX, int StartY);
// TraitDto: Metadata trait; không phải state hiệu ứng trong trận.
public sealed record TraitDto(Guid Id, string Code, string Name, string Kind, string ImplementationKey, JsonElement Parameters, string? Description);
// FactionDto: Metadata phe.
public sealed record FactionDto(Guid Id, string Code, string Name, string? Description);
// TeamSkillDto: Metadata skill và điều kiện/charge/cooldown thiết kế.
public sealed record TeamSkillDto(Guid Id, string Code, string Name, Guid? FactionId, string ImplementationKey, JsonElement Parameters, JsonElement Eligibility, int? MaxUses, int? CooldownTurns, string? AssetKey, string? Description);
// HeroDto: Hero catalog kèm quyền sở hữu của actor; FactionIds còn là list vì contract/schema cũ.
public sealed record HeroDto(Guid Id, string Code, string Name, Guid? CharacterId, string ClassCode, int SetupPoints, TraitDto? Trait, IReadOnlyList<Guid> FactionIds, string? AssetKey, bool IsOwned, string CoinPrice)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Biography { get; init; }
}

// SaveLineupRequest: Input lưu lineup; ExpectedRevision dùng khi sửa.
public sealed record SaveLineupRequest(
    string Name,
    Guid RulesetId,
    IReadOnlyList<LineupEntryInput> Entries,
    IReadOnlyList<LineupSkillInput> Skills,
    int? ExpectedRevision = null,
    bool IsDraft = false);

// LineupEntryInput: Chọn hero/cosmetic cho một slot.
public sealed record LineupEntryInput(int SlotNo, Guid HeroId, Guid? CosmeticId, int? StartX = null, int? StartY = null);
// LineupSkillInput: Chọn skill cho một slot.
public sealed record LineupSkillInput(int SlotNo, Guid SkillId);
// LineupValidationError: Lỗi validation, có thể gắn một slot cụ thể.
public sealed record LineupValidationError(string Code, string Message, int? SlotNo = null);
// LineupDto: Đội hình đã lưu, revision, SP và kết quả validation.
public sealed record LineupDto(
    Guid Id,
    string Name,
    int Revision,
    Guid RulesetId,
    IReadOnlyList<LineupEntryInput> Entries,
    IReadOnlyList<LineupSkillInput> Skills,
    int TotalSp,
    int Budget,
    bool IsValid,
    IReadOnlyList<LineupValidationError> ValidationErrors,
    bool IsDraft = false, int ArmyVersion = 1);

// CreateMatchmakingTicketRequest: Yêu cầu queue ranked hoặc bot.
public sealed record CreateMatchmakingTicketRequest(string Mode = "ranked", string? Difficulty = null);
// MatchmakingTicketDto: Ticket, trạng thái và matchId sau ghép.
public sealed record MatchmakingTicketDto(Guid TicketId, string Mode, string Status, Guid? MatchId, DateTimeOffset CreatedAt, BotInfoDto? Bot = null);
// SelectLineupRequest: Chọn lineup có revision mong đợi.
public sealed record SelectLineupRequest(Guid LineupId, int ExpectedRevision);
// MatchSelectionSideDto: Chỉ chủ đội nhận ID nguồn và revision. Với đối thủ, selectedLineup là null trước khi cả hai xác nhận,
// sau đó có kỹ năng chỉ huy nhưng ẩn ID, tên, tổng SP và danh sách quân.
// IsSelf đánh dấu phe của người đang gọi API, kể cả khi họ chưa chọn đội hình.
public sealed record MatchSelectionSideDto(string Side, bool Confirmed, bool IsBot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PlayerProfileDto? Player,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? OwnLineupId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? OwnLineupRevision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MatchSelectedLineupDto? SelectedLineup = null,
    bool IsSelf = false, BotInfoDto? Bot = null);
// MatchSelectedLineupDto: Đội hình đã chọn cho trận này, không phải mọi đội hình đã lưu.
public sealed record MatchSelectedLineupDto(Guid Id, string Name, int TotalSp,
    IReadOnlyList<MatchSelectedLineupEntryDto> Entries, IReadOnlyList<MatchSelectedLineupSkillDto> Skills);
// MatchSelectedLineupEntryDto: Một hero trong đội hình đã chọn; heroId trùng id trong catalog.
public sealed record MatchSelectedLineupEntryDto(int SlotNo, Guid HeroId);
// MatchSelectedLineupSkillDto: Một command skill đã chọn; skillId trùng id trong catalog.
public sealed record MatchSelectedLineupSkillDto(int SlotNo, Guid SkillId);
// MatchSelectionDto: Selection hai bên và trạng thái trận.
public sealed record MatchSelectionDto(Guid MatchId, string Mode, string Status, IReadOnlyList<MatchSelectionSideDto> Sides,
    Guid? RulesetId = null, DateTimeOffset? SelectionExpiresAt = null, DateTimeOffset? ServerNow = null);
// WsTicketDto: Vé mở socket một lần cùng hạn dùng.
public sealed record WsTicketDto(string Ticket, DateTimeOffset ExpiresAt);

// MatchStateDto: State JSON kèm version/deadline/serverNow, dấu settlement và hồ sơ người chơi hai phe.
public sealed record MatchStateDto(
    Guid MatchId,
    string Mode,
    string Status,
    int Version,
    string SideToMove,
    int TurnIndex,
    int CountedActions,
    DateTimeOffset? DeadlineAt,
    DateTimeOffset ServerNow,
    int StateSchemaVersion,
    JsonElement State,
    DateTimeOffset? SettledAt,
    IReadOnlyList<MatchSidePlayerDto>? Sides = null, BotInfoDto? Bot = null, DateTimeOffset? OpeningStartsAt = null);

// LegalMoveDto: Nước hợp lệ server tính để UI tô ô.
public sealed record LegalMoveDto(Guid PieceId, int FromX, int FromY, int ToX, int ToY, Guid? CapturedPieceId);
// MatchCommandRequest: commandId chống trùng, expectedVersion chống stale, action JSON.
public sealed record MatchCommandRequest(Guid CommandId, int ExpectedVersion, JsonElement Action);
// MatchCommandResultDto: ACK action gồm duplicate flag, sequence, events và snapshot.
public sealed record MatchCommandResultDto(Guid MatchId, Guid CommandId, int SequenceNo, bool Duplicate, JsonElement ResolvedEvents, MatchStateDto Snapshot);
// MatchListItemDto: Một mục lịch sử trận kèm hồ sơ hai phe, đổi Elo, thưởng, thời lượng và cờ replay sẵn có.
public sealed record MatchListItemDto(Guid MatchId, string Mode, string Status, string? Side, string? Result, string? EndReason,
    DateTimeOffset CreatedAt, DateTimeOffset? EndedAt,
    string? Outcome = null, Guid? OpponentPlayerId = null, string? OpponentDisplayName = null,
    int? EloBefore = null, int? EloAfter = null, int? EloDelta = null,
    double? DurationSeconds = null, bool ReplayAvailable = false,
    int RatingChange = 0, int Bonus = 0, IReadOnlyList<MatchSidePlayerDto>? Sides = null);
// MatchPageDto: Trang lịch sử cùng cursor tiếp theo.
public sealed record MatchPageDto(IReadOnlyList<MatchListItemDto> Items, string? NextCursor);
// ReplayEntryDto: Một action lịch sử với stateAfter frozen.
public sealed record ReplayEntryDto(int SequenceNo, string Kind, string? ActorSide, JsonElement ResolvedEvents, JsonElement StateAfter, DateTimeOffset CommittedAt);
// ReplayPageDto: Trang replay theo sequence.
public sealed record ReplayPageDto(Guid MatchId, IReadOnlyList<ReplayEntryDto> Entries, int? NextAfterSequence);

public sealed record ShopPurchaseRequest(string? ExpectedCoinPrice);

// PurchaseHeroDto: Kết quả mua, số coin đã trừ và số dư.
public sealed record PurchaseHeroDto(Guid HeroId, bool Acquired, string CoinBalance, string Charged);
/// <summary>
/// Thông tin bàn cờ hiển thị trong catalog, gồm giá, asset/preview và quyền sở hữu của player đang xem.
/// </summary>
public sealed record BoardCosmeticDto(Guid Id, string Code, string Name, string CoinPrice, string AssetKey, string PreviewKey, bool IsOwned);
/// <summary>
/// Danh sách bàn cờ khả dụng và mã bàn cờ hiện đang trang bị theo tài khoản.
/// </summary>
public sealed record BoardCosmeticCatalogDto(IReadOnlyList<BoardCosmeticDto> Items, string SelectedCode);
/// <summary>
/// Mã bàn cờ player muốn trang bị; server tự xác định tài khoản và kiểm quyền sở hữu.
/// </summary>
public sealed record EquipBoardCosmeticRequest(string Code);
/// <summary>
/// Kết quả mua bàn cờ: món đã nhận, số dư hiện tại và khoản Xu đã tính cho lần mua; tiền biểu diễn bằng chuỗi.
/// </summary>
public sealed record PurchaseBoardCosmeticDto(Guid BoardCosmeticId, bool Acquired, string CoinBalance, string Charged);
/// <summary>
/// Thông tin bộ quân hiển thị trong catalog cùng giá, asset/preview và quyền sở hữu của player hiện tại.
/// </summary>
public sealed record PieceCosmeticDto(Guid Id, string Code, string Name, string CoinPrice, string AssetKey, string PreviewKey, bool IsOwned);
/// <summary>
/// Danh sách bộ quân khả dụng và mã bộ quân đang trang bị theo tài khoản.
/// </summary>
public sealed record PieceCosmeticCatalogDto(IReadOnlyList<PieceCosmeticDto> Items, string SelectedCode);
/// <summary>
/// Mã bộ quân player yêu cầu trang bị; không mang theo thay đổi Hero, SP hoặc luật trận.
/// </summary>
public sealed record EquipPieceCosmeticRequest(string Code);
/// <summary>
/// Kết quả mua bộ quân cùng trạng thái cấp món, số dư hiện tại và khoản Xu đã trả của giao dịch.
/// </summary>
public sealed record PurchasePieceCosmeticDto(Guid PieceCosmeticId, bool Acquired, string CoinBalance, string Charged);
// UpdatePriceRequest: Giá coin dạng chuỗi và lý do chỉnh.
public sealed record UpdatePriceRequest(string CoinPrice, string? Reason = null);
// AdminPriceDto: Xác nhận giá mới và thời điểm thay đổi.
public sealed record AdminPriceDto(Guid Id, string EntityType, string CoinPrice, DateTimeOffset ChangedAt);
// AdminAuditDto: Một bản ghi audit với actor, đích và dữ liệu trước/sau.
public sealed record AdminAuditDto(Guid Id, Guid ActorUserId, string Action, string EntityType, string EntityId,
    JsonElement? BeforeData, JsonElement? AfterData, string? Reason, DateTimeOffset CreatedAt);
// AdminAuditPageDto: Trang audit cùng cursor.
public sealed record AdminAuditPageDto(IReadOnlyList<AdminAuditDto> Items, string? NextCursor);

// RankingEntryDto: Một dòng bảng xếp hạng; chỉ có dữ liệu công khai, không lộ email hay thông tin nhạy cảm.
public sealed record RankingEntryDto(int Rank, Guid PlayerId, string DisplayName, int Rating,
    int GamesPlayed, int Wins, int Draws, int Losses, string? AvatarUrl = null, string? AvatarName = null, string? FrameName = null);
// RankingPageDto: Trang bảng xếp hạng cùng cursor tiếp theo (keyset theo rating rồi playerId).
public sealed record RankingPageDto(IReadOnlyList<RankingEntryDto> Items, string? NextCursor, int Total);
// MyRankingDto: Thông tin xếp hạng của người chơi hiện tại; null khi chưa có hồ sơ rating.
public sealed record MyRankingDto(int? Rank, Guid PlayerId, string DisplayName, int Rating,
    int GamesPlayed, int Wins, int Draws, int Losses, int Total);

/// <summary>
/// Hồ sơ công khai của player gồm mô tả, xếp hạng và số Hero sở hữu; không chứa credential hoặc email riêng tư.
/// </summary>
public sealed record PublicPlayerProfileDto(PlayerProfileDto Player, string Description, MyRankingDto Ranking, int OwnedHeroCount = 0);
/// <summary>
/// Một trận trong lịch sử được phép công khai: kết quả, hai bên, thay đổi Elo, thời lượng và khả năng xem replay.
/// </summary>
public sealed record PublicMatchListItemDto(Guid MatchId, string Mode, string Status, string? Side,
    string? Result, string? EndReason, DateTimeOffset CreatedAt, DateTimeOffset? EndedAt,
    string? Outcome, int? EloBefore, int? EloAfter, int? EloDelta, double? DurationSeconds,
    bool ReplayAvailable, IReadOnlyList<MatchSidePlayerDto> Sides);
/// <summary>
/// Trang lịch sử trận công khai gồm danh sách và cursor để lấy trang kế tiếp.
/// </summary>
public sealed record PublicMatchPageDto(IReadOnlyList<PublicMatchListItemDto> Items, string? NextCursor);
/// <summary>
/// Một bên trong chi tiết trận công khai, gồm player/bot, kết quả, Elo trước/sau và đội hình đã chốt.
/// </summary>
public sealed record PublicMatchSideDto(string Side, PlayerProfileDto? Player, bool IsBot,
    string? Outcome, int? EloBefore, int? EloAfter, MatchSideLineupDto Lineup);
/// <summary>
/// Chi tiết trận được phép công khai: trạng thái, mốc thời gian, hai bên, số action và khả năng xem replay.
/// </summary>
public sealed record PublicMatchDetailDto(Guid MatchId, string Mode, string Status, string? Result,
    string? EndReason, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt,
    IReadOnlyList<PublicMatchSideDto> Sides, bool ReplayAvailable, int ActionCount);
// MatchDetailDto: Chi tiết một trận đã kết thúc: hai bên, kết quả, Elo, thời lượng, replay và lineup đã đóng băng.
public sealed record MatchDetailDto(Guid MatchId, string Mode, string Status, string? Result, string? EndReason,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt,
    IReadOnlyList<MatchSideDto> Sides, bool ReplayAvailable, int ActionCount);
// MatchSideDto: Một bên trong trận kèm hồ sơ người chơi, kết quả và lineup đã dùng lúc đấu.
public sealed record MatchSideDto(string Side, Guid? PlayerId, string? DisplayName, string ParticipantType,
    string? Outcome, int? EloBefore, int? EloAfter, long CoinReward, MatchSideLineupDto Lineup,
    bool IsBot = false, PlayerProfileDto? Player = null, BotInfoDto? Bot = null);
// MatchLineupDto: Lineup của các bên trong trận; bên đối thủ chỉ hiện khi trận đã bắt đầu.
public sealed record MatchLineupDto(Guid MatchId, IReadOnlyList<MatchSideLineupDto> Sides);
// MatchSideLineupDto: Lineup đã đóng băng của một bên.
public sealed record MatchSideLineupDto(string Side, IReadOnlyList<MatchLineupEntryDto> Entries, IReadOnlyList<MatchLineupSkillDto> Skills);
// MatchLineupEntryDto: Một hero trong lineup snapshot của trận; dữ liệu đóng băng tại thời điểm trận.
public sealed record MatchLineupEntryDto(int SlotNo, Guid HeroId, string? HeroCode, string? HeroName,
    string ClassCode, int SetupPoints, string? FactionCode, int StartX, int StartY, Guid? CosmeticId);
// MatchLineupSkillDto: Command skill đã trang bị tại thời điểm trận.
public sealed record MatchLineupSkillDto(int SlotNo, Guid SkillId, string? Code, string? Name, string? ImplementationKey);
