# HeroChess · TODO Replay · 16/12/2026

## Thứ tự thực hiện

1. Lưu phân tích vào PostgreSQL (RP-01).
2. Phản hồi học tập và kiểm thử replay (RP-02 đến RP-07).
3. [x] CI toàn bộ test BE và frontend, tách benchmark, xuất kết quả, coverage và ánh xạ nghiệp vụ cho tài liệu kiểm thử.

## Lưu kết quả

- [x] **RP-01 · Lưu kết quả phân tích khi được yêu cầu lần đầu.** Phạm vi BE và PostgreSQL. Giữ hợp đồng API hiện tại.
  - Kiểm tra quyền xem và trận đã kết thúc trước khi đọc dữ liệu. Tra RAM → DB → tính các nước còn thiếu. Chỉ lấy worker khi cần tính, kiểm tra lại RAM sau khi lấy khóa PostgreSQL.
  - Bảng `match_action_analysis` gồm `match_id`, `sequence_no`, `engine_version`, `analysis_data` (JSONB), `created_at`. Dùng ba trường đầu làm khóa chính, liên kết hành động gốc và xóa theo hành động.
  - Dùng chung kết quả đã lọc thông tin ẩn giữa các bên có quyền. Gộp yêu cầu đồng thời cho cùng một khóa. Không lưu lỗi hoặc đánh giá tạm như kết quả chính thức. Đổi phiên bản khi thay cách chấm. Đo dung lượng thực tế.
  - Nghiệm thu bằng hai tài khoản cùng trận. Sau khi xóa cache RAM hoặc khởi động lại, đọc lại cùng kết quả mà không chạy tìm kiếm. Kiểm tra trang thiếu một phần, lỗi giữa chừng, truy cập trái phép và đổi phiên bản.

## Đánh giá và hiển thị

- [x] **RP-02 · Ưu tiên giải thích nước sai.** Hiện một hậu quả và một phương án thay thế ngay trên bàn trước nước đi. Cho xem một nước phản công minh họa nếu muốn. Để trống nhận xét mặc định khi chưa đủ bằng chứng. Giữ mọi nước trong lịch sử.
- [x] **RP-03 · Tránh chấm oan.** Phân biệt nước bắt buộc với thiếu phương án so sánh. Kiểm tra đổi quân có bù, nước chuẩn bị, bỏ lỡ chiếu hết, bẫy ẩn, kích hoạt Lam Sơn giữ lượt và phân tích dở dang.
- [ ] **RP-04 · Kiểm tra bằng replay mẫu.** Đối chiếu lời giải thích với nước hợp lệ, đúng quân, đúng phe, đúng phiên bản. Phân biệt diễn biến thật với nước giả định. Đo tỷ lệ cảnh báo sai trước khi chỉnh ngưỡng.

- [x] **RP-05 · Hiển thị nhận xét.** Ẩn điểm 1–5 mặc định. Để trống nước trung tính, nước chuẩn bị an toàn và trường hợp chưa đủ bằng chứng. Chỉ cảnh báo khi có hậu quả hoặc cơ hội cụ thể. Dùng từ “vượt trội” thay cho khẳng định tối ưu tuyệt đối.
- [x] **RP-06 · Giao diện học lại.** Vẽ nước sai màu đỏ, một nước đề xuất màu xanh. Cho xem phản công, chuyển đến sai lầm trước hoặc sau, lọc nước của mình và ẩn hiện phân tích. Đưa chỉ số kỹ thuật vào phần nâng cao.
- [x] **RP-07 · Ngoại lệ.** Không cho điểm riêng khi bật Lam Sơn giữ lượt. Chú thích sự kiện bẫy ẩn mà không tiết lộ vị trí bí mật. Không cho 5/5 khi thiếu phương án đối chiếu. Giữ Minimax, Alpha-Beta, 3 ply chính, 480 node và 550 ms mềm. Thử ngưỡng ScoreLoss 75/150/300 trên replay mẫu trước khi cố định. Xét riêng trường hợp chiếu hết đã xác minh.

## Kết quả local ngày 16/12/2026

- 481/481 Rules, 429/429 API và policy trên PostgreSQL 18 tạm, 59/59 frontend, 1/1 benchmark tìm kiếm Army v2. Không chạy năm benchmark dài. Xem artifacts/verified/summary.md và artifacts/verified/test-cases.csv trên máy vừa chạy. Đây là bản có thay đổi local, chưa có run GitHub mới.
- 26 lượt đã có mã BR từ tài liệu trong repo. Những dòng còn trống cần đối chiếu workbook chính thức. Chưa tính tỷ lệ tự động hóa từ số lượt chạy.
- RP-01 đã kiểm tra hai tài khoản đọc đồng thời và duy nhất một bản ghi. JSON đọc ra ở thế tàn cuộc mẫu dài 2.254 byte UTF-8, chưa tính chỉ mục và dung lượng đĩa. Đã kiểm tra đọc từ bản ghi có sẵn khi RAM trống, bỏ phiên bản cũ và từ chối người ngoài. Một khai cuộc chỉ duyệt được 1 ply khi hết ngân sách nên không ghi xuống DB.
- RP-02, RP-03, RP-05, RP-06, RP-07 đã triển khai. Kiểm tra Chrome headless bằng dữ liệu mô phỏng, chuyển đến lỗi, so sánh, đổi sang phản công và trở lại bàn thật. [Hướng dẫn Unity và triển khai DB](implementation/unity-replay-analysis-vi.md).
- RP-04 còn phần hiệu chỉnh. Cần tập replay người chơi có đánh dấu đúng/sai độc lập, gồm nước chuẩn bị, ăn bù, chiếu hết và bẫy. Tính số cảnh báo sai chia cho tổng cảnh báo đã kiểm duyệt. Không dùng kết quả test kỹ thuật để suy ra độ chính xác tư vấn.
