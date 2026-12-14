# Army v2 — tình trạng triển khai

Cập nhật ngày 11/12/2026. BE Azure và DB Supabase thật đã nâng lên Army v2 theo yêu cầu người dùng; frontend 2D tại https://herochessbe.eastasia.cloudapp.azure.com/react/ sử dụng tài khoản và dữ liệu game thật. Admin đã kiểm build/cục bộ; không xác nhận đã triển khai Admin Web lên hosting. Unity chưa cập nhật.

## Backend đã triển khai

- Đội hình mặc định 10–20 quân, có ít nhất 2 quân thuộc nhóm Xe, Pháo, Mã, Tượng. Kiểm tra giới hạn từng class, tọa độ triển khai, Tốt chắn Tướng, SP từng quân, quyền sở hữu và điều kiện skill. Chặn trùng Hero/nhân vật lịch sử ngoài ngoại lệ Tốt.
- Lưu đội nháp thiếu quân/skill/vị trí; nháp không được vào trận. Copy đội cũ giữ nguyên bản gốc, chuyển Hero/skill và đặt Tướng/Sĩ để người chơi hoàn thiện.
- Migration 29 thêm game_release, is_draft, tọa độ nullable và đổi lineup_entry.slot_no thành entry_no, bỏ ràng buộc 16 slot cố định. API giữ tên slotNo; Army v2 dùng nó làm thứ tự entry, không suy class từ slot.
- API quản lý nháp, cấu hình, miền nghiệp vụ, trần SP, nhập catalog, đọc balance, changelog và publish. Metadata biên kỹ thuật dùng chung cho BE/Admin qua /admin/game-releases/parameter-limits.
- Validation số nguyên/miền/bước, K hợp lệ, thưởng hòa không vượt thưởng thắng. Trước publish kiểm SP, class, handler năng lực, timer và catalog cần thiết.
- Release published bất biến: cấu hình, policy và balance được chốt; revision chống ghi đè, audit và publish cùng transaction. Giá cửa hàng tiếp tục là giá đang áp dụng, không phải balance gameplay đã chốt.
- Trận mới lưu release, catalog, timer, Elo, thưởng và end policy. Selecting/active giữ bản đã tạo; queue cũ bị hủy khi publish. Luật mới hòa khi đạt giới hạn hành động; snapshot luật cũ giữ cách xử lý cũ.
- Kiểm khai cuộc an toàn trước khi start; nếu lỗi thì mở lại chọn đội, không tính Elo. Catalog/đội hình theo matchId chỉ dành cho participant, không lộ lựa chọn đối thủ trước xác nhận.
- Ranked, Bot mirror, Custom và rematch dùng đội hợp lệ theo phiên bản tương ứng. Client phải khai khả năng Army v2 và phiên bản đạt yêu cầu; trận cũ vẫn kiểm theo release đã chốt.
- Bot và Lam Sơn dùng bộ luật trên bàn có số quân động. Bot không tự dùng Lam Sơn. Phân tích replay sau trận dùng cùng profile 3 ply chọn lọc cho người/bot, chỉ participant, có quota/cache/ngân sách; không phải gợi ý trực tiếp trong Ranked.

## Admin đã triển khai

- Trang Phiên bản luật: tạo nháp, chỉnh giá trị/miền, SP, nhập catalog có xác nhận, đọc catalog và ghi changelog.
- Đối chiếu cấu hình/SP với bản hiện hành trước publish. Published khóa sửa. Chặn publish khi còn thay đổi chưa lưu.
- Lưu SP một Hero giữ nguyên SP chưa lưu của Hero khác. Có hủy chỉnh sửa và tải lại sau lỗi revision.
- Hiển thị lỗi cấu hình/balance theo trường hoặc tên Hero; không đổ JSON lỗi nội bộ ra giao diện. Form Hero lấy trần SP từ server, bỏ giới hạn 32767.
- Đã kiểm desktop và màn 390px: trang không tràn ngang, bảng tự cuộn.

## Kết quả kiểm chứng ngày 11/12/2026

| Kiểm tra | Kết quả |
|---|---|
| Integration trên PostgreSQL 17.12 tạm | 374/374 đạt, 0 skip |
| Rules | 468/468 đạt, 0 skip |
| Admin production build | Đạt |
| Admin tests | 13/13 đạt |
| HTTP Army v2 | Ranked 10 đấu 11, Bot mirror, Custom, rematch, privacy, revision, đổi release khi đang selecting, settlement |
| UI với BE/DB cục bộ | Tạo/sửa/publish, miền sai, nhiều SP chưa lưu, trần SP form Hero, desktop/mobile |
| Benchmark đồng hồ thật | 7 thế: tối thiểu, bất đối xứng, 40 quân, trao đổi, chiếu, kỹ năng, sát action limit |
| Git diff --check | Không có lỗi whitespace; Git có cảnh báo chuyển LF/CRLF |

TRX, benchmark JSON và ảnh UI: artifacts/army-v2-completion-20261211. Dữ liệu kiểm thử tạo riêng; container và tiến trình UI thử đã dọn. Chi tiết phương pháp và giới hạn: [army-v2-verification.md](army-v2-verification.md).

Hard tìm 2 ply chọn lọc nhưng có thể trả độ sâu 1 khi hết ngân sách. Ở thế 40 quân, p95 của lần đo nhỏ là khoảng 207 ms cho Hard và 1010 ms cho Lam Sơn. Đây không phải kết quả tải đồng thời hoặc cam kết số người chơi.

## Git và bàn giao Unity

- BE master đã nhận GitHub đến c4b9efb; Admin main đến 4a7ed3f. Conflict replay đã giải quyết bằng cách giữ endpoint /matches/{id}/replay/{sequence}/analysis của GitHub và bổ sung profileVersion/quota/cache.
- Bản sao và stash trước merge được giữ. Cutover đầu dùng working tree; bàn giao lên GitHub gồm BE, client 2D, tests và hướng dẫn Unity để các lần triển khai tiếp theo dùng đúng source qua GitHub Actions.
- Theo yêu cầu, không triển khai Unity. Các chỉnh Army v2 tự thêm trước đó đã gỡ có chọn lọc, có backup; không reset scene/prefab.
- Đội Unity thực hiện [hướng dẫn tích hợp](../integration/Unity_ArmyV2_Integration_VI.md). Kiểm cú pháp C# trước đây không thay nghiệm thu Unity Editor.

## Còn cần để nghiệm thu đầy đủ

1. Unity hoàn thành builder/snapshot/release/replay theo hợp đồng BE, kiểm với hai client thật.
2. Hoàn tất nghiệm thu Admin hosting và Unity với BE mới. Migration đã chạy hai lần trên bản sao DB thật được khôi phục từ backup; fingerprint dữ liệu nghiệp vụ giữ nguyên. Smoke test bản sao đã tạo đội, đấu Hard, đi quân, bot phản hồi, đầu hàng, settlement và replay.
3. Kiểm end-to-end với hai Unity client sau tích hợp, gồm reconnect và đổi release. Cutover BE/DB lần đầu đã hoàn thành; xem [biên bản triển khai](army-v2-production-20261211.md) và [runbook phát hành](army-v2-release-runbook.md).
4. Đo tải hỗn hợp Ranked/Bot trên phần cứng server và đánh giá cân bằng SP/skill bằng tập thế và trận thực tế. Chưa kết luận sức chứa server hoặc tối ưu chiến thuật.

Release thật: `army-v2-2026.12.11`, schemaVersion 2, minClientVersion 2.0.0. Dữ liệu cũ được giữ, đội cũ cần copy/bố trí theo luật mới; không tự chuyển thành đội ready.

## Frontend test 2D bổ sung ngày 11/12/2026

Đã nâng frontend React có sẵn để thử Army v2 qua BE thật: builder động/nháp/copy, chọn đội theo release của trận, bot/Ranked/Custom, skill/Lam Sơn, replay và phân tích, shop/cosmetic/Gift Code, hồ sơ và changelog. Đây là client test riêng, không thay phần tích hợp Unity còn lại.

Lệnh chạy, tài khoản và giới hạn nằm trong [frontend/README.md](../../frontend/README.md). Bản Azure dùng DB thật; runner tùy chọn vẫn dùng DB Docker local riêng. Build đạt, 46/46 test frontend đạt; đã kiểm UI cục bộ hai tài khoản với đội 7 đấu 6, Hard mirror, giao dịch/trang bị và replay. Không tạo tài khoản fixture hoặc tự cấp Xu/Hero vào production. SMTP/asset Unity/cân bằng/tải vẫn cần kiểm riêng.
