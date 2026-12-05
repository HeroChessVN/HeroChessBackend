using HeroChess.Api.Auth;
using HeroChess.Api.Infrastructure;
using HeroChess.Api.Services;
using HeroChess.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HeroChess.Api.Controllers;

/// <summary>
/// API tạo/tham gia/rời phòng Custom, cập nhật hiện diện, bắt đầu và đấu lại; điều phối qua MatchmakingService.
/// </summary>
[ApiController, Authorize(Policy = AccountPolicies.Player), Route("api/v1/matchmaking/rooms")]
public sealed class CustomRoomController(MatchmakingService service, ICurrentUser current) : ControllerBase
{
    // Create: Tạo hoặc lấy lại phòng riêng do player sở hữu; trả vị trí đọc phòng bằng CreatedAtAction.
    // API: POST /api/v1/matchmaking/rooms.
    // Luồng: CustomRoomController.Create → MatchmakingService.CreateRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost]
    public async Task<ActionResult<CustomRoomDto>> Create(CancellationToken ct)
    {
        var room = await service.CreateRoomAsync(current.UserId, ct);
        return CreatedAtAction(nameof(Get), new { roomId = room.RoomId }, room);
    }

    // Current: Tìm phòng hiện tại của player, trả 204 nếu chưa tham gia phòng nào.
    // API: GET /api/v1/matchmaking/rooms/current.
    // Luồng: CustomRoomController.Current → MatchmakingService.ReadRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("current")]
    public async Task<ActionResult<CustomRoomDto>> Current(CancellationToken ct)
    {
        var room = await service.ReadRoomAsync(current.UserId, null, ct);
        return room is null ? NoContent() : Ok(room);
    }

    // Get: Đọc phòng theo ID với kiểm tra tư cách thành viên; không có phòng phù hợp thì trả 404.
    // API: GET /api/v1/matchmaking/rooms/{roomId:guid}.
    // Luồng: CustomRoomController.Get → MatchmakingService.ReadRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpGet("{roomId:guid}")]
    public async Task<ActionResult<CustomRoomDto>> Get(Guid roomId, CancellationToken ct) =>
        Ok(await service.ReadRoomAsync(current.UserId, roomId, ct) ??
            throw new ApiException(404, "ROOM_NOT_FOUND", "The room was not found."));

    // Join: Tham gia bằng mã phòng; service kiểm tra mã, chỗ trống và trạng thái bận của cả hai tài khoản.
    // API: POST /api/v1/matchmaking/rooms/join.
    // Luồng: CustomRoomController.Join → MatchmakingService.JoinRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("join")]
    public async Task<ActionResult<CustomRoomDto>> Join(JoinCustomRoomRequest request, CancellationToken ct) =>
        Ok(await service.JoinRoomAsync(current.UserId, request.Code, ct));

    // Leave: Rời phòng với lý do từ client; service áp dụng quy tắc chuyển chủ hoặc đóng phòng.
    // API: POST /api/v1/matchmaking/rooms/{roomId:guid}/leave.
    // Luồng: CustomRoomController.Leave → MatchmakingService.LeaveRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{roomId:guid}/leave")]
    public async Task<IActionResult> Leave(Guid roomId, LeaveCustomRoomRequest request, CancellationToken ct)
    {
        await service.LeaveRoomAsync(current.UserId, roomId, request.Reason, ct);
        return NoContent();
    }

    // Presence: Cập nhật dấu hiện diện để worker dọn thành viên/phòng mất kết nối quá hạn.
    // API: POST /api/v1/matchmaking/rooms/{roomId:guid}/presence.
    // Luồng: CustomRoomController.Presence → MatchmakingService.RoomPresenceAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{roomId:guid}/presence")]
    public async Task<IActionResult> Presence(Guid roomId, CancellationToken ct)
    {
        await service.RoomPresenceAsync(current.UserId, roomId, ct);
        return NoContent();
    }

    // Start: Yêu cầu chủ phòng tạo trận khi đủ hai thành viên; retry không tạo thêm trận đang mở.
    // API: POST /api/v1/matchmaking/rooms/{roomId:guid}/start.
    // Luồng: CustomRoomController.Start → MatchmakingService.StartRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{roomId:guid}/start")]
    public async Task<ActionResult<CustomRoomDto>> Start(Guid roomId, CancellationToken ct) =>
        Ok(await service.StartRoomAsync(current.UserId, roomId, ct));

    // Rematch: Tạo hoặc lấy lại trận tái đấu theo previousMatchId và requestId, tránh tạo trùng khi gửi lại.
    // API: POST /api/v1/matchmaking/rooms/{roomId:guid}/rematch.
    // Luồng: CustomRoomController.Rematch → MatchmakingService.RematchRoomAsync; xem tài liệu API trong docs/defense/HeroChess_API_Guide_VI.docx.
    [HttpPost("{roomId:guid}/rematch")]
    public async Task<ActionResult<CustomRoomDto>> Rematch(Guid roomId, RematchCustomRoomRequest request, CancellationToken ct) =>
        Ok(await service.RematchRoomAsync(current.UserId, roomId, request.PreviousMatchId, request.RequestId, ct));
}
