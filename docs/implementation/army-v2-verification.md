# Army v2 — kiểm chứng BE và Admin

Ngày 11/12/2026. Phạm vi: BE/Admin; Unity nhận tài liệu tích hợp riêng.

## Luồng đã chạy qua HTTP

Test ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies tạo DB riêng, khởi động API thật trong TestServer và kiểm các bước:

- Người chơi không có quyền tạo release; hai request lưu cùng revision chỉ một request thành công.
- Validation cấu hình trả lỗi theo trường. Publish nháp hợp lệ; client chưa khai khả năng Army v2 nhận 426.
- Lưu đội nháp thiếu quân/skill; nháp không được queue. Đội trùng vị trí bị từ chối.
- Tạo đội 6 và 7 quân, có Tốt lặp Hero. Ghép Ranked, chọn đội, giữ ẩn catalog theo quyền participant.
- Publish bản mới trong lúc selecting. Vé chờ cũ chuyển release_changed; trận đã tạo tiếp tục dùng catalog, SP, thời gian và yêu cầu phiên bản client riêng.
- Xác nhận hai đội, tạo 13 pieceId riêng; kết thúc bằng đầu hàng, lịch sử đủ đội hình, settlement có dấu hoàn tất.
- Copy hai đội sang release mới, bố trí rồi lưu ready. Bot mirror đội 6 quân thành bàn 12 quân.
- Custom dùng release hiện hành; publish tiếp, rematch bị từ chối khi chưa có đội hợp lệ của release mới. Sau copy/ready, rematch lưu đúng ruleset và thời gian mới.

Test này kiểm luồng/API và bảo toàn phiên bản, không thay kiểm thử client Unity.

## UI Admin đã kiểm với BE và PostgreSQL cục bộ

- Đăng nhập tài khoản Admin dùng riêng trong DB tạm; tạo nháp từ màn Phiên bản luật.
- Nhập miền tối đa 1.000.000: nhận lỗi theo trường, hiển thị bằng tiếng Việt. Sửa miền về hợp lệ và lưu thành công.
- Sửa hai SP, lưu một Hero không làm mất SP chưa lưu của Hero còn lại. Không được publish khi còn SP chưa lưu.
- Publish có xác nhận; bản đã phát hành khóa chỉnh sửa. Xem ở viewport desktop và 390px không tràn trang ngang; bảng tự cuộn ngang.
- Trần SP đổi thành 12 trong release thử nghiệm. Mở form Hero nhận đúng max=12, nhập 1.000.000 bị chặn với thông báo “tối đa 12 SP”.
- Đã sửa regex HTML của tên phiên bản và tiêu đề header phát hiện khi chạy trình duyệt thật.

Ảnh/script của lần kiểm tra nằm tại artifacts/army-v2-completion-20261211. DB, các tiến trình ứng dụng thử và browser session đã được dọn. Không publish vào DB game.

## Đo thuật toán bằng đồng hồ thật

Máy đo: 12 logical CPU; Microsoft Windows NT 10.0.26300.0; .NET 10.0.12. Một process, lần lượt từng request. Mỗi thế có 5 mẫu mỗi cấp bot và 3 mẫu Lam Sơn. p95 dưới đây là ước lượng từ số mẫu nhỏ, không phải kết quả tải đồng thời hoặc số người chơi tối đa.

| Thế cờ | Easy p95 (ms) | Medium p95 (ms) | Hard p95 (ms) | Lam Sơn p95 (ms) | Hard: độ sâu hoàn tất thấp nhất |
|---|---:|---:|---:|---:|---:|
| 6 đấu 6 | 0.5 | 6.0 | 6.1 | 73.4 | 2 |
| 20 đấu 6 | 0.9 | 24.0 | 57.4 | 192.4 | 2 |
| 20 đấu 20 | 2.7 | 68.6 | 207.2 | 1010.4 | 1 |
| Trao đổi quân | 0.2 | 4.6 | 10.2 | 44.9 | 2 |
| Đang bị chiếu | 0.1 | 2.2 | 3.7 | 14.0 | 2 |
| Kỹ năng sẵn sàng | 4.2 | 9.1 | 14.7 | 115.8 | 2 |
| 149 hành động | 2.4 | 64.4 | 40.7 | 41.5 | 2 |

Ngân sách hiện tại: Easy 50ms/32 node, Medium 100ms/64 node, Hard 200ms/256 node; Lam Sơn mềm 1 giây cho toàn chuỗi, timeout hoàn tất 2 giây. Thời gian thực tế có thể vượt mốc mềm do hoàn tất bước đang chạy.

Hard tìm 2 ply chọn lọc nhưng trả kết quả độ sâu đã hoàn thành khi hết ngân sách; trên thế nhiều quân có thể chỉ hoàn tất 1 ply. Không tăng budget, depth hoặc trọng số chỉ dựa vào smoke benchmark này. Trước thay đổi profile cần đo trên phần cứng server, nhiều mẫu và tập thế chiến thuật có kết quả kỳ vọng.

Mỗi nước bot trong benchmark được đưa qua bộ luật để kiểm hợp lệ, kiểm node không vượt giới hạn và bàn gốc không bị thay đổi. Forecast kiểm có 1–5 hành động và không sửa snapshot gốc. Dữ liệu chi tiết gồm p50/p95, node, độ sâu hoàn tất và số lần hết ngân sách nằm trong search-benchmark.json của thư mục artifact trên. Forecast hiện chưa trả telemetry node nên báo cáo không tự suy ra số node của Lam Sơn.

## Giới hạn của bằng chứng

Đây là kiểm chứng cục bộ bằng dữ liệu tạo riêng. Còn cần tích hợp với Unity đã sửa, smoke test trên staging và diễn tập backup/restore dữ liệu thực được ẩn danh. Chưa kiểm tải nhiều process/replica hoặc cân bằng SP dài hạn giữa người chơi.
