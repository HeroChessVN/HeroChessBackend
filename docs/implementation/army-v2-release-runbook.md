# Army v2 — trình tự đưa lên staging và phát hành

## Điều kiện trước khi làm

BE/Admin có build và kiểm thử đạt; client được dùng phải hỗ trợ Army v2. Unity tích hợp theo docs/integration/Unity_ArmyV2_Integration_VI.md; frontend 2D tại `/react/` đã hỗ trợ. Chốt phiên bản client tối thiểu theo build thực tế. Đọc lại diff SQL và thay đổi release trước khi thao tác.

Không dùng thông số/fixture test trong production. Nếu chọn phát hành với frontend 2D trước Unity, phải chấp nhận Unity cũ bị chặn và thông báo yêu cầu cập nhật. Người dùng đã chọn phương án này ngày 11/12/2026; xem [biên bản thực hiện](army-v2-production-20261211.md). Các lệnh runner local chỉ tạo DB riêng, không phải hướng dẫn kết nối production.

## Diễn tập trên bản sao

1. Tạo backup PostgreSQL bằng công cụ vận hành hiện có. Khôi phục sang DB staging riêng; không thử restore đè dữ liệu game đang dùng.
2. Ghi số dòng và các giá trị đối chiếu: user_account, player_hero, player_wallet, player_rating, lineup/lineup_entry, game_match, match_participant, match_action, coin_transaction. Ghi fingerprint snapshot/replay mẫu trước nâng cấp.
3. Chạy bản BE mới với đúng connection staging và cấu hình bootstrap. Migration 29_game_release_prepare.sql có transaction, backfill vị trí cũ, đổi cột entry_no, bỏ FK cố định slot/class; không tự publish.
4. Khởi động lại BE lần hai để kiểm bootstrap chạy lại. So các số liệu ở bước 2; đọc lại snapshot trận cũ và kiểm kết quả cũ không đổi. Bộ test hiện có đã kiểm cài mới/nâng schema/chạy lại trên DB tạo riêng; vẫn phải diễn tập bằng bản sao staging.
5. Khởi động Admin, tạo nháp, kiểm tất cả cấu hình/miền và minClientVersion. Nếu đã sửa Hero/trait/skill/phe trong catalog, chọn nhập catalog vào nháp; thao tác này thay toàn bộ balance của nháp gồm SP riêng. Xem catalog/diff và nội dung changelog.
6. Chạy smoke test với client mới: draft/ready, 6/16/20 quân, Ranked/Bot/Custom/rematch, publish khi queue/selecting/active, reconnect, action limit và settlement. Không suy số người đồng thời từ benchmark đơn lẻ.

## Chuyển lần đầu

1. Dùng cơ chế vận hành hiện có để khóa tạo trận mới/bảo trì ngắn; chờ selecting/active cũ kết thúc hoặc hủy hợp lệ. API publish đầu tiên trả CUTOVER_MATCHES_REMAIN nếu vẫn có trận cũ mở.
2. Backup và nâng schema theo quy trình đã diễn tập. Ngừng backend cũ trước khi đổi nghĩa entry; không chạy backend cũ cùng schema mới.
3. Triển khai BE và client tương thích; kiểm đường quản trị phát hành. Nếu Admin Web hosting chưa cập nhật, công cụ ReleaseOps chỉ dùng qua quyền vận hành SSH/DB và vẫn gọi cùng service kiểm tra/audit/publish, với Admin được phép quản lý luật. Không sửa JSON/status published bằng SQL để thay quy trình.
4. Admin tạo/kiểm nháp và phát hành. Backend đổi active ruleset, lưu balance/policy/changelog/audit trong transaction; bản published không được sửa trực tiếp.
5. Mở tạo trận, kiểm GET game-release, sự kiện game.release_changed, client cũ nhận 426 và client mới tạo được đội/trận. Kiểm các log lỗi, deadline, settlement và đối chiếu ví/Elo.

## Các lần đổi luật sau

Tạo nháp mới từ bản hiện hành; không chỉnh bản published. Giá trị và miền của nháp phải cùng hợp lệ; Hero đang bật không được vượt trần SP. Mỗi lần lưu có expectedRevision để chống ghi đè.

Publish hủy vé chờ cũ; selecting/active giữ release và deadline lúc tạo. Custom/rematch mới dùng release mới và kiểm lại đội. Người chơi giữ đội cũ và copy thành nháp; không tự xóa quân hoặc tự đổi SP của snapshot trận.

## Khi có lỗi

- Lỗi cấu hình/balance: dừng tạo trận mới nếu ảnh hưởng luật hoặc dữ liệu; tạo bản nháp sửa giá trị rồi publish bản mới. Giữ changelog và audit đúng thực tế. Không sửa status/revision/JSONB của bản published bằng SQL để né trigger.
- Lỗi code: đưa bản sửa đã kiểm đọc được schema mới. Không hạ về binary cũ còn đọc slot_no hoặc giả định 16 quân.
- Phục hồi DB chỉ theo bản backup và quy trình đã thử; cân nhắc dữ liệu phát sinh sau backup. Không tự drop schema hoặc ghi đè dữ liệu đang chơi từ bộ test.

Sau phát hành lưu commit/build, thời điểm backup/migration/publish, releaseId/rulesetId, CI run và evidence. Cập nhật BR/API/report testing theo kết quả chạy thật, không ghi các bước chưa chạy là Pass.
