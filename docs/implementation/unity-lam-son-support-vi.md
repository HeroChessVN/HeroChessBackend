# Unity · Lam Sơn Quân Lược

## Chọn cơ chế từ snapshot trận

Trong `state.skillStates[ownSide]`, tìm `implementationKey == "lam_son_quan_luoc"`. Đọc `parameters.supportTurns` của chính kỹ năng đó. Không suy luận từ phiên bản ứng dụng hoặc catalog mới nhất.

- Thiếu trường này thì giữ luồng cũ dùng `forecastReview`, hiển thị chuỗi dự báo và xác nhận bằng `end_turn`.
- Giá trị dương thì dùng hỗ trợ trực tiếp. Người chơi chọn nước đi trên bàn thật. Có thể bỏ qua gợi ý.
- Vẫn cần đủ 5 Hero Hậu Lê ngoài Tốt để trang bị. Cấu hình đề xuất là 5 lượt chung, hồi 15 lượt chung, tối đa 3 lần. Hiển thị số lượt và số lần còn lại theo server.

## Sửa ở đâu

Trong `Assets/HeroChess/Scripts/Runtime/` kiểm tra các điểm sau.

| File | Việc cần làm |
|---|---|
| Backend/HeroChessOnlineDemo.CommandSkills.cs | Tách hai cơ chế khi nhận ACK. Giữ bàn tương tác khi bật hỗ trợ. |
| Backend/HeroChessOnlineDemo.cs | Đọc trường mới, lấy phân tích theo version sau ACK, khi đổi lượt và kết nối lại. |
| Backend/HeroChessOnlineDemo.HeroSkills.cs và HeroChessOnlineDemo.Undo.cs | Khóa kỹ năng chủ động và Undo trong lúc chờ nước đi ngay sau kích hoạt. |
| Board/LamSonForecastView.cs và Board/XiangqiPlayHud.cs | Giữ cửa sổ cũ cho trận cũ. Với hỗ trợ mới, tô dấu trên bàn thật và cho ẩn gợi ý. |
| Backend/HeroChessOnlineDemo.CardCopy.cs | Ghi rõ hiệu lực tính cả lượt kích hoạt và phải đi quân trước khi hết giờ. |

## Giao tiếp

1. Gửi `POST /api/v1/matches/{matchId}/commands` với commandId mới, expectedVersion hiện tại và `action` như dưới đây. Lấy slot từ snapshot.

```json
{"type":"team_skill","slot":1}
```

2. Áp dụng snapshot ACK. Version tăng, phe đi, turnIndex, countedActions và deadline giữ nguyên. Trong lượt kích hoạt chỉ cho đi hoặc ăn quân bằng `move`. Đặc tính đi quân thụ động vẫn áp dụng. Không mở màn hình chờ xác nhận, không gửi end_turn. Đồng hồ tiếp tục chạy cả khi đang tải phân tích.
3. Khi nhận snapshot mới, tính `elapsed = turnIndex - cooldownStartedAtTurn` nếu mốc bắt đầu có giá trị, kể cả 0. Khi trận active, đúng lượt mình, ngoài replay và `0 <= elapsed < supportTurns`, gọi `GET /api/v1/matches/{matchId}/forecast?version={snapshot.version}`. Ví dụ bật ở lượt 10 thì xem được ở 10, 12, 14. Chỉ khóa kỹ năng khác khi elapsed bằng 0.
4. Ví dụ phản hồi rút gọn với một gợi ý.

```json
{
  "version": 21,
  "prediction": {
    "mode": "support", "remainingTurns": 5, "inCheck": false,
    "threats": [], "risks": [], "checkRisks": [], "captures": [],
    "suggestions": [
      {"pieceId":"11111111-1111-1111-1111-111111111111","from":{"x":0,"y":9},"to":{"x":0,"y":8},"capturedPieceId":null,"interceptedByStake":false}
    ],
    "partial": false
  }
}
```

5. Đỏ đánh dấu quân mình đang bị đe dọa theo `threats[].pieceId`, quân gây nguy hiểm là `attackerId`. Các mảng còn lại dùng cùng dạng nước đi như suggestions. Khi chọn quân, lọc theo pieceId và tô ô toạ độ to. Cam cho nguy cơ bị ăn lại (risks), vàng cho nguy cơ bị chiếu (checkRisks), xanh lá cho nước ăn có lợi (captures). Dùng mũi tên xanh dương cho tối đa hai gợi ý và giữ biểu tượng cảnh báo nếu trùng. Xoay tọa độ như bàn hiện có khi chơi bên Đen.
6. Phân tích chọn lọc tối đa hai nửa lượt với ngân sách 128 nút và 200 ms mềm. Không xét bẫy ẩn của địch. Khi partial là true, hiển thị “Đã phân tích một phần”. Ngay cả khi trả đủ, ô không đánh dấu vẫn có thể nguy hiểm. Dùng `/legal-actions` làm nguồn nước hợp lệ. Gửi move theo version mới, chờ server xác nhận đích thực tế.

## Xử lý lỗi và kiểm thử

- 422 LAM_SON_NO_MOVE khi không có nước thường hợp lệ. Không tự trừ lượt dùng. 422 LAM_SON_MOVE_ONLY sau kích hoạt thì đưa về chế độ chọn quân.
- Khi nhận 409, tải lại state. Nếu mất ACK, thử lại cùng commandId. Khi GET trả 404, bỏ gợi ý cũ và đối chiếu state. Khi quá tải hoặc mất mạng, cho thử tải lại nếu còn đúng lượt. Không khóa thao tác đi vì lỗi GET.
- Bỏ phản hồi khác trận, khác version hoặc đã chuyển phe. Xóa dấu khi đổi lượt, hết hiệu lực, kết thúc trận, Undo hoặc vào replay. Khi kết nối lại, dựng lại từ snapshot. Không gửi gợi ý cho đối thủ hay lưu vào replay công khai.
- Thử cả hai màu, trận bot và PvP. Kiểm tra bật lúc đang bị chiếu, đi giải chiếu, thử kích hoạt lần hai cùng lượt, hết giờ trước khi đi, đổi lượt rồi tải lại, Undo về trước kích hoạt và mở trận cũ. Đối thủ gọi forecast của mình phải nhận 404.

## Phát hành

Sau khi client sẵn sàng, kiểm tra thông số trong Admin → Kỹ năng. Trong Phiên bản luật, tạo nháp, nhập catalog vào nháp, kiểm tra thay đổi rồi phát hành. Xác nhận trận mới có supportTurns. Trận đã đóng băng cấu hình cũ tiếp tục áp dụng cơ chế cũ. Không cần thay schema cho phần hỗ trợ này.

