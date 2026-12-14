# Khôi phục ruleset ngày 14/12/2026

Đã thao tác trực tiếp Supabase project rvcvlobhtoqiojwqywoy theo yêu cầu dọn bản thử và quay về luật chuẩn.

- Kích hoạt lại army-v2-2026.12.11, ruleset 38abd626-8e14-4a75-94e9-84720081454b. Ngân sách 50 SP, 90 giây/lượt, giới hạn 150 hành động.
- Vô hiệu hóa local-p006-b. local-p006-a tiếp tục không active.
- Xóa nháp local-p006-b2 và ruleset 112a1934-6a91-4026-bf5c-1e596ba970ce sau khi xác nhận không có đội hình hoặc trận tham chiếu.
- Giữ local-p006-a và local-p006-b đã published. Chúng có 10 đội hình và 3 trận tham chiếu. Không sửa snapshot của các trận.
- Bản sao đầy đủ 4 release và 4 ruleset trước thao tác ở output/game-release-cleanup-20261214-backup.json. Đã đọc lại để xác minh số bản ghi trước khi xóa. Đây là tệp local, cần giữ để phục hồi nếu cần.
- Thay đổi chạy trong một transaction, lấy khóa hero_chess_release_publish, kiểm lại trạng thái nháp/revision, chỉ cho một ruleset active.
- Sau commit, API production /api/v1/game-release trả army-v2-2026.12.11 với setupBudget 50, turnSeconds 90, actionLimit 150.
- Do đổi trực tiếp DB, client đang mở cần tải lại catalog/ruleset. Đội hình thuộc bản không active cần sao chép sang bản hiện hành qua chức năng copy của game khi muốn dùng cho trận mới.

Army v2 có 6–20 quân, bắt buộc 1 Tướng, 2 Sĩ, 3–7 Tốt. Các class khác tùy chọn trong giới hạn hiện tại. Kiểm tại HeroChess.Rules/ArmyDeployment.cs và nhánh schemaVersion >= 2 của LineupValidator. Mẫu truyền thống gồm 16 quân, không phải số tối thiểu của Army v2.

