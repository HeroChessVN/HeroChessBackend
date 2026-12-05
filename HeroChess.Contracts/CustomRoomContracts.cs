namespace HeroChess.Contracts;

/// <summary>
/// Snapshot phòng Custom trả client: mã, trạng thái, sức chứa, quyền chủ phòng, trận hiện hành/trước và các thành
/// viên.
/// </summary>
public sealed record CustomRoomDto(Guid RoomId, string Code, int MemberCount, int Capacity, string Status,
    bool IsOwner, Guid? MatchId, Guid? LastMatchId, bool OwnerOnline,
    IReadOnlyList<CustomRoomMemberDto> Members);

/// <summary>
/// Một ghế trong phòng, hồ sơ player và các cờ đánh dấu chính mình/chủ phòng theo người đang xem.
/// </summary>
public sealed record CustomRoomMemberDto(int Seat, bool IsSelf, bool IsOwner, PlayerProfileDto Player);

/// <summary>
/// Mã phòng player muốn tham gia; server kiểm mã, chỗ trống và trạng thái bận.
/// </summary>
public sealed record JoinCustomRoomRequest(string? Code);
/// <summary>
/// Lý do rời phòng do client đề nghị; server quyết định rời/chuyển chủ/đóng phòng theo trạng thái thực tế.
/// </summary>
public sealed record LeaveCustomRoomRequest(string? Reason);
/// <summary>
/// Yêu cầu đấu lại gắn trận trước và UUID của ý định; hỗ trợ retry mà không tạo trùng trận.
/// </summary>
public sealed record RematchCustomRoomRequest(Guid PreviousMatchId, Guid RequestId);
