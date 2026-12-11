# Army v2 — triển khai Azure và DB thật ngày 11/12/2026

Người dùng chọn nâng BE Azure và DB thật để dùng frontend 2D với dữ liệu thật. Không thay Unity và không triển khai Admin Web hosting trong bước này.

## Truy cập và phiên bản

- Frontend: https://herochessbe.eastasia.cloudapp.azure.com/react/
- API release: https://herochessbe.eastasia.cloudapp.azure.com/api/v1/game-release
- Release: `army-v2-2026.12.11`, publish lúc 13:45:38 giờ Việt Nam.
- Release ID: `ada4d830-706b-4cbe-8a53-0594a632c64b`.
- Ruleset ID: `38abd626-8e14-4a75-94e9-84720081454b`.
- schemaVersion 2; minClientVersion 2.0.0; capability army-v2.
- Cấu hình: 50 SP, trần Hero 10 SP, lượt 90 giây, giới hạn 150 hành động, chờ queue/chọn đội 120 giây, Elo window 200, K=32, thưởng thắng 10 Xu/hòa 5 Xu.

Đăng nhập bằng tài khoản game hiện có. Giao dịch và Ranked ghi vào dữ liệu thật. Đội cũ được giữ, cần sao chép và bố trí theo luật mới trước khi lưu sẵn sàng. Unity cũ cần cập nhật hợp đồng Army v2 để tạo đội/trận mới.

## Trình tự đã thực hiện

1. Sao lưu schema hero_chess bằng PostgreSQL 17.12; khôi phục thành công vào PostgreSQL staging riêng trên VM. Không dùng SMTP hoặc cấp fixture vào production.
2. Chạy migration 29 hai lần trên bản sao; đối chiếu fingerprint dữ liệu nghiệp vụ. Validate catalog: 43 Hero bật, 6 Command Skill có handler. Publish thử bằng GameReleaseService. Chạy HTTP tạo tài khoản chỉ trên bản sao, đội 6 quân, Hard mirror 12 quân, đi quân, bot phản hồi, đầu hàng, settlement và replay.
3. Kiểm không còn trận selecting/active; dừng BE cũ trước DDL, giữ container/image cũ và các volume keys/avatars. Tạo backup cuối sau khi dừng BE.
4. Chạy migration 29 trên DB thật; validate và publish qua ReleaseOps gọi service hiện có bằng Admin được phép quản lý luật. Bootstrap và development fixture tắt khi khởi động production.
5. Bật image BE mới, giữ nguyên keys/avatars, env SMTP và kết nối DB thật. Readiness báo database connected.
6. Cố định search_path của hai trigger mới theo cảnh báo DB advisor; chạy lại migration idempotent từ source đã sửa. Advisor không còn cảnh báo hai trigger này. Cảnh báo search_path của hàm cũ touch_updated_at còn tồn tại; không đổi hàm cũ ngoài phạm vi đợt này. [Giải thích cảnh báo](https://supabase.com/docs/guides/database/database-linter?lint=0011_function_search_path_mutable).

## Đối chiếu dữ liệu

15 nhóm dữ liệu nghiệp vụ có cùng số dòng và fingerprint trước/sau cutover: user_account 43, player_hero 1134, player_wallet 38, player_rating 38, lineup 47, lineup_entry 752, game_match 628, match_participant 1256, match_state 506, match_action 6153, coin_transaction 173; board/piece ownership và loadout cũng giữ nguyên. Fingerprint lineup bỏ trường is_draft mới; entry chuẩn hóa tên ordinal và bỏ tọa độ backfill mới trước so sánh. Không dùng cách bỏ cột này cho snapshot/lịch sử giao dịch.

Các thay đổi dự kiến gồm schema, tọa độ backfill, release/ruleset và audit publish. Không tạo người dùng test, không tự cộng Xu/Hero, không sửa mật khẩu tài khoản thật.

## Build, backup và kiểm tra

- Image: herochess-api:army-v2-20261211; config ID `d3c0c9a20faa82a9ec6e0c7ede3fd9b1067d4beecf85c9ec0fc4cdff614824b4`.
- Archive image SHA-256: `c062df5882f52ddcb753060fc56911759c89940fed611a77efd2f39f7298e6ba`.
- Migration lúc cutover SHA-256: `3c3e2093e536e391da93be46ad6a38b6b95d74186ebb353ae1ad37df0282e74b`.
- Migration sau cố định search_path SHA-256: `c70ce70f7f05ca56ac54574de032917a4f207736c962efc8160402f5c16a6fe8`. Source đã có sửa này; image hiện chạy chứa bản SQL trước đó nhưng production tắt bootstrap, phần sửa DB được áp dụng riêng qua ReleaseOps.
- Backup cuối trên VM: `/home/azureuser/army-v2-backups-20261211/hero-chess-20261211T062520Z.dump`, 5.385.240 byte; SHA-256 `17b61004a2a0694f58d0997dc7af69fa7e5d92bc597c382811257b039cb29205`; pg_restore đọc được 302 mục. Backup/env có quyền riêng tư, không đưa vào Git.
- BE cũ được giữ ở container đã dừng `hc-api-pre-armyv2-20261211` và tag `herochess-api:pre-armyv2-20261211`. Hai container rehearsal đã dừng để trả RAM; không xóa backup/volume.
- Full API/policy/integration suite 374/374 đạt trên DB test riêng sau cập nhật System.Text.Json 10.0.16. Frontend 46/46 đạt, build đạt. Rules 468/468 và Admin 13/13/build đã kiểm trong bước hoàn thiện trước.
- Public HTTP: health/ready, game-release và /react/ trả 200; me không đăng nhập trả 401. Browser thật tải được màn đăng nhập, không có console error/warning. Luồng có đăng nhập đã kiểm trên bản sao; không tự đăng nhập tài khoản thật khi chưa có mật khẩu từ người dùng.

Artifact cục bộ: `artifacts/army-v2-production-20261211`; ảnh browser: `output/playwright/azure-army-v2-login.png`. Cutover trực tiếp lần đầu lấy working tree trên nền commit c4b9efb3870c8fbccaf1ba597c6c5fa444b6e18d, lúc đó chưa commit/push; không gắn nhãn commit đó như toàn bộ source đã triển khai. Lần đồng bộ tiếp theo commit đầy đủ source và triển khai qua GitHub Actions; SHA và kết quả của lần đó lấy từ workflow run tương ứng.

## Vận hành tiếp

Không khởi động binary cũ trên schema đã đổi entry_no. Ưu tiên sửa tiến lên; restore chỉ theo quy trình đã diễn tập và phải xét dữ liệu phát sinh sau backup. Không dùng runner Development hoặc bật bootstrap fixture trên DB thật.

Dockerfile đã build frontend trước khi publish API, nên lần build/deploy tiếp theo sẽ chứa /react/. Cần commit đúng toàn bộ thay đổi trước khi dùng pipeline GitHub; không deploy lại commit master cũ đang giả định 16 quân.

Chưa kết luận sức chứa server, cân bằng SP, nghiệm thu Unity hoặc email end-to-end từ kết quả này.
