# Kiểm tra đội hình trước khi vào trận

## Hành vi backend

Player phải có ít nhất một đội hình **đã lưu trên server và hiện còn hợp lệ** trước khi tạo trận.

| Thao tác | Kiểm tra mới |
|---|---|
| `POST /api/v1/matchmaking/tickets` với `ranked` hoặc `bot` | Kiểm đội hình của người gửi trước khi giữ ticket/reservation. |
| Hai ticket Ranked được ghép | Kiểm lại cả hai người trước khi tạo trận; người đã chờ có thể vừa xóa/sửa đội hình. |
| `POST /api/v1/matchmaking/rooms/{roomId}/start` | Kiểm cả chủ phòng và khách trước khi tạo trận Custom. |
| `POST /api/v1/matchmaking/rooms/{roomId}/rematch` | Kiểm lại cả hai người trước khi tạo ván đấu lại. |

Backend dùng lại `LineupValidator` với catalog, ruleset và quyền sở hữu hiện tại. Các điều kiện gồm đủ 16 slot đúng loại, Hero được sở hữu/đang bật, ngân sách SP, giới hạn nhân vật, cosmetic legacy và ba skill hợp lệ. Có một bản ghi lineup nhưng dữ liệu không còn hợp lệ vẫn bị chặn. Có nhiều đội thì chỉ cần ít nhất một đội hợp lệ.

Tạo/tham gia phòng riêng vẫn được phép trước khi có đội hình. Chốt bắt buộc của backend nằm ở **Start/Rematch**, trước khi tạo trận. Khi bị chặn, phòng và thành viên vẫn được giữ; không tạo thêm trận `selecting` rỗng. Lỗi ở bước gửi ticket không giữ tài khoản trong hàng đợi. Nếu người chờ Ranked mất đội hình hợp lệ khi ghép, yêu cầu ghép bị từ chối và hai ticket của lần ghép đó được dọn theo luồng lỗi hiện có.

Đây là kiểm tra điều kiện vào trận, chưa tự chọn đội hình. Sau khi tạo trận, client vẫn phải chọn và xác nhận đội hình qua `/selection` và `/confirm`. Backend tiếp tục kiểm tra lại ở hai bước này vì dữ liệu có thể đổi sau khi tạo trận.

Backend kiểm đội hình đã lưu; danh sách **1–3 đội mang vào trận** trong `FormationRepository.MatchLoadout()` là lựa chọn của Unity. Unity cần kiểm cả lựa chọn này trước khi mở màn chọn đội.

## Phản hồi lỗi

HTTP **422 Unprocessable Entity**:

```json
{
  "code": "VALID_LINEUP_REQUIRED",
  "message": "Người chơi cần có ít nhất một đội hình hợp lệ trước khi tạo trận. Hãy tạo hoặc sửa đội hình rồi thử lại.",
  "requestId": "...",
  "details": {
    "playerId": "ID-nguoi-choi-dang-thieu-doi-hinh-hop-le"
  }
}
```

`details.playerId` xác định **người cần sửa đội hình**, không mặc định là người gửi request. Ví dụ chủ phòng bấm Start nhưng khách thiếu đội hình thì ID trong lỗi là của khách. So sánh với `playerId`/`userId` trong dữ liệu `/me` của phiên hiện hành.

Không bổ sung trường vào body tạo ticket, Start hoặc Rematch. Tiếp tục dùng các request hiện có.

## Các chỗ Unity cần sửa

Source nằm trong `Assets/HeroChess/Scripts` của project Unity:

| File | Điểm xử lý |
|---|---|
| `Runtime/Backend/HeroChessOnlineDemo.cs` | `Queue`, `ConfirmLineup`, luồng mở/refresh selection. |
| `Runtime/Backend/HeroChessOnlineDemo.PlayerApis.cs` | `CreateCustomRoom`, `JoinCustomRoom`, `StartCustomRoom`, `RematchRoutine`, `EnterRoomMatch`, `RoomCanStart`, `MutateRoom`. |
| `Runtime/Backend/HeroChessApi.cs` | Đọc lỗi JSON, `ErrorMessage`/`KnownGameplayMessage` và chuyển lỗi tới caller. |
| `Runtime/UI/CustomRoomScreen.cs` | Nút bắt đầu, thông báo thiếu đội hình và điều hướng. |

### 1. Dùng chung bước chuẩn bị đội hình

Tách kiểm tra đang có trong `Queue()` thành một bước dùng chung cho các đường tạo trận mới:

1. Đọc lại `/api/v1/lineups` và đồng bộ dữ liệu đội hình theo luồng hiện có. Dùng `isValid` do server trả; không chỉ đếm số đội local.
2. Nếu không còn đội hợp lệ, báo: **Bạn cần tạo một đội hình hợp lệ trước khi vào trận.** Cho mở danh sách đội hình bằng `FormationNavigation.OpenList()`.
3. Kiểm tra các đội trong `FormationRepository.MatchLoadout()` còn tồn tại và hợp lệ theo dữ liệu vừa tải. Nếu chưa chọn được đội mang vào trận, báo: **Hãy chọn ít nhất một đội hình hợp lệ mang vào trận.**
4. Chỉ gửi request tạo trận khi bước chuẩn bị của chính người chơi thành công.

Áp dụng cho Ranked, Bot, Start Custom và Rematch. Có thể dùng cùng bước kiểm tra khi tạo/join phòng trên UI để người chơi chuẩn bị trước khi tham gia; endpoint backend tạo/join phòng vẫn giữ hành vi đã mô tả ở trên.

Nếu `RoomMatchOpen` đã có trận, giữ đường `EnterRoomMatch()` để tiếp tục trận. Không bắt tạo một đội mới trước khi quay lại trận đã tồn tại. Request Start/Rematch gửi lại sau khi đã tạo thành công vẫn trả cùng trận theo cơ chế idempotency hiện có.

### 2. Xử lý lỗi backend theo người đang thiếu đội hình

Cho luồng matchmaking/phòng nhận được `code` và `details` từ JSON lỗi. Callback chỉ có `(status, text)` hiện tại không đủ để xác định người cần sửa. Giữ tương thích các caller cũ khi bổ sung cách nhận dữ liệu lỗi có cấu trúc; không phân tích chuỗi tiếng Anh/tiếng Việt để quyết định nhánh.

Khi nhận `VALID_LINEUP_REQUIRED`:

- Nếu `details.playerId` là chính mình: dừng thao tác bắt đầu, tải lại đội hình, hiện lời nhắc và cho mở màn xếp đội hình.
- Nếu là người còn lại: hiện **Đối thủ chưa có đội hình hợp lệ. Hãy chờ họ chuẩn bị đội hình rồi bắt đầu lại.** Giữ màn phòng; không chuyển chủ phòng sang sửa đội của chính mình.
- Nếu thiếu ID hoặc không đối chiếu được: báo cần kiểm tra đội hình của hai người, đọc lại phòng/trạng thái ghép và chờ thao tác chủ động tiếp theo.
- Không coi lỗi 422 này là mất đăng nhập hay mất kết nối; không logout và không tự lặp Start/Rematch.

Nếu mở màn đội hình từ phòng Custom, giữ rõ vòng đời phòng: ẩn panel không đồng nghĩa gọi `leave`/`end_session`. Duy trì heartbeat/presence của phòng theo luồng hiện có. Nếu UI yêu cầu rời phòng để chỉnh đội hình thì phải giải thích và yêu cầu người chơi chọn rời; không rời ngầm.

### 3. Chỉ điều hướng khi đã có trận hợp lệ

- `MutateRoom` thất bại thì hiển thị lỗi và giữ màn phòng. Không gọi `EnterRoomMatch`/`OpenMatch` từ nhánh thất bại.
- Chỉ mở `MatchFoundScene` khi response/phòng hiện hành có `matchId` thực sự.
- Nếu một ticket Ranked bị dọn do người đang chờ không còn đội hợp lệ, kết thúc trạng thái tìm kiếm cũ và cho người dùng thử lại; không giữ animation tìm trận vô hạn.
- Ở màn chọn đội, nếu danh sách đội mang vào trận đã rỗng do dữ liệu đổi, cung cấp đường quay về chuẩn bị đội hình/hủy selection; không để màn trống không có hành động xử lý.
- Không tự xác nhận, tạo đội hình mặc định hoặc tự chọn đội khác để vượt lỗi. Dùng lựa chọn của người chơi và các endpoint selection/confirm hiện có.

## Kiểm tra trên Unity

| Tình huống | Kết quả cần thấy |
|---|---|
| Không có đội hình, bấm Ranked/Bot | Báo thiếu đội hình và cho mở màn đội hình; không tìm trận. |
| Có đội hình hợp lệ nhưng chưa chọn đội mang vào trận | Yêu cầu chọn đội; không mở màn chọn đội rỗng. |
| Chủ phòng thiếu đội hình | Start bị chặn, báo chủ phòng chuẩn bị đội; phòng không mất. |
| Khách thiếu đội hình | Chủ phòng nhận thông báo về khách; không bị điều hướng sửa đội của chủ phòng. |
| Đội đủ 16 ô nhưng quá SP/thiếu quyền Hero/skill không hợp lệ | Bị chặn như đội không hợp lệ; có đường mở chi tiết để sửa. |
| Có một đội hỏng và một đội hợp lệ | Cho tiếp tục nếu đã chọn đội hợp lệ mang vào trận. |
| Xóa/sửa đội hình sau khi đã vào hàng Ranked | Xử lý lỗi/trạng thái ticket mới, không kẹt màn tìm trận. |
| Xóa Hero/đội hình sau ván trước rồi bấm đấu lại | Backend từ chối, UI giữ phòng và báo đúng người. |
| Cả hai đã chuẩn bị đủ | Vào selection, chọn/confirm rồi mới mở bàn cờ active. |
| Mất phản hồi Start/Rematch rồi gửi lại | Trở lại đúng trận đã tạo, không tạo thêm ván hoặc bắt sửa đội để resume. |

## Điểm đối chiếu backend

- `HeroChess.Api/Services/MatchmakingService.cs`: `RequireValidLineupAsync`, `CreateTicketAsync`, `NewMatchAsync`.
- `HeroChess.Api/Services/MatchmakingService.Rooms.cs`: `StartRoomAsync`, `RematchRoomAsync`, `AddRoomMatchAsync`.
- `HeroChess.Api/Services/MatchSelectionService.cs`: tiếp tục kiểm dữ liệu khi chọn/xác nhận.
- `tests/HeroChess.IntegrationTests/CustomRoomFlowTests.cs` và `ReviewRegressionTests.cs`: mở rộng ba test hiện có cho lỗi thiếu/không hợp lệ, xác định đúng player, rollback, retry và tạo trận mới sau khi hủy selection.

Thay đổi backend này không tự sửa source Unity. Hai file Excel và các report Word không được thay đổi trong lần sửa này.
