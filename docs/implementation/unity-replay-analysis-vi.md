# Replay học tập · Hướng dẫn Unity

## Khi nào gọi

Chỉ mở phân tích cho người tham gia trận đã kết thúc. Giữ nguyên màn hình xem lại công khai, không gọi phân tích bằng link chia sẻ. Không gửi bàn cờ, nước giả định hoặc điểm từ client.

- `GET /api/v1/matches/{id}/replay/analysis?afterSequence=0&limit=6` trả về `entries[]` gồm `sequenceNo`, `analysis`, `errorCode` và con trỏ cấp trang `nextAfterSequence`. Dùng đúng con trỏ tới khi null. Hủy yêu cầu khi thoát trận.
- `GET /api/v1/matches/{id}/replay/{sequence}/analysis` trả thẳng một kết quả. Dùng khi xem riêng một bước.
- Gửi token phiên như API lịch sử. Ghép bằng matchId và sequenceNo vì trang phân tích bỏ qua đầu hàng, hoàn tác và các sự kiện khác. Vẫn giữ toàn bộ lịch sử.
- 404 khi không có quyền hoặc không tìm thấy, 409 khi trận chưa kết thúc. 422 hoặc errorCode từng bước thì bỏ nhận xét bước đó. 429 thì chờ Retry-After rồi thử lại. Luôn cho xem diễn biến gốc khi phân tích lỗi.

## Dữ liệu và cách vẽ

Thêm chuỗi nullable `feedback` vào DTO. Giữ `played`, `recommended`, `profileVersion`, `budgetExhausted`, `completedDepth`, `comparedOptions`, `nodes`. Điểm, rating, annotation, scoreLoss và recommended có thể null. Không coi null là 0. Với variation, Side qua HTTP là 0 Đỏ, 1 Đen. Các trường action giữ dạng JSON theo loại lệnh.

| feedback | Hiển thị |
|---|---|
| null hoặc mã chưa hỗ trợ | Để trống |
| support | Kích hoạt Lam Sơn giữ lượt, xem nhận xét ở bước tiếp theo |
| hidden_trap | Bẫy ẩn ảnh hưởng nước đi, miễn đánh giá. Không vẽ vị trí bẫy |
| exposed | Chỉ quân đối phương có thể ăn |
| bad_trade | Minh họa đổi quân bất lợi |
| missed_capture | Chỉ phương án ăn quân có lợi hơn |
| missed_win / allows_loss | Nêu nhánh thắng bị bỏ lỡ hoặc nhánh đối phương có thể thắng |
| standout | Nước vượt trội trong các phương án đã xét |

1. Xử lý hai chú thích support và hidden_trap trước. Bỏ nhận xét chiến thuật khi hết ngân sách, độ sâu dưới 2, ít hơn hai phương án hoặc thiếu biến phân tích. Không kết luận rằng người chơi chỉ có đúng một nước hợp lệ.
2. Giữ màn hình mặc định ở diễn biến thật. Khi so sánh, dùng bản sao bàn ngay trước hành động. Vẽ played.variation[0] đỏ liền và recommended.variation[0] xanh đứt, tránh vẽ trùng. Dùng from, to theo hướng bàn của người xem. Tra tên quân và nạn nhân theo pieceId, capturedPieceIds từ snapshot. Kỹ năng dùng action.slot, target và dữ liệu đã đóng băng.
3. Cho xem phản công giả định bằng played.variation[1] nếu khác phe trên bản sao bàn sau nước thật. Dùng nhãn “Giả định”. Nếu chỉ dựng vị trí, không suy diễn hồi chiêu hay hiệu ứng. Luôn có nút về diễn biến thật. Không gửi lệnh đánh cờ.
4. Thêm ẩn/hiện phân tích, lọc lịch sử theo actorSide của mình, lỗi trước/sau. Chỉ đếm năm loại sai lầm, bỏ qua standout và hai chú thích. Giữ điểm trong phần chi tiết.
5. Kiểm thử cả hai màu, tình huống đổi quân có ăn lại, kích hoạt giữ lượt, bước không hỗ trợ, đổi trận giữa lúc tải, hai người cùng xem và xem lại sau khi hết cache.

## Vận hành BE

Chạy [30_replay_analysis.sql](../../HeroChess.Api/Data/Bootstrap/30_replay_analysis.sql) trước khi đưa BE mới vào môi trường tắt bootstrap. Môi trường bật bootstrap tự tạo bảng. Không có bước sửa dữ liệu trận cũ.

BE kiểm tra quyền mỗi lần rồi tra RAM (10 phút, tối đa 1.024 mục), PostgreSQL và cuối cùng mới chạy tìm kiếm. Khóa giao dịch theo trận, bước và phiên bản tránh tính trùng cùng bước. Chỉ lưu lâu dài khi đã so sánh ít nhất hai phương án, hoàn tất ít nhất hai ply và không hết ngân sách. Kết quả dở dang có thể tính lại sau khi RAM hết hạn. Khi đổi cách đánh giá, tăng ReplayAnalysisProfile để tách dữ liệu. Xóa hành động gốc sẽ xóa các phiên bản liên quan.

Profile hard-minimax-replay-v3 dùng Minimax, Alpha-Beta, tối đa 3 ply chính, 480 node và 550 ms mềm. Kết quả là phương án minh họa trong phạm vi tìm kiếm. Chênh lệch 75, 150, 300 là các mốc hiện hành, chưa hiệu chỉnh trên tập trận người thật.
