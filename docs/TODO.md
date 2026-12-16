# HeroChess · Hàng đợi phát triển

[Replay và CI](TODO-replay.md) · Đã triển khai local. 969 lượt kiểm thử chức năng và 1 benchmark đạt. Còn đo cảnh báo sai trên replay đã được đánh giá độc lập.

Cập nhật 16/12/2026. Chủ trì kỹ thuật là Codex. Thứ tự từ trên xuống. Chỉ đánh dấu xong khi có minh chứng. Thay đổi đang thử nghiệm giữ ở local cho đến khi được duyệt phát hành.

| Thứ tự | Trạng thái | Việc cần làm | Điều kiện hoàn tất |
|---|---|---|---|
| 01 | Đã đo tải và bật mặc định trong mã nguồn | Nâng cấp bot server, ưu tiên Hard | Xem checklist bên dưới. Giữ giới hạn 400 ms mềm, 256 node, 3 ply chính. |
| 02 | Đã tính và đối chiếu | [SP 44 Hero](implementation/hero-workshop-sp-vi.md) | 42 mức khớp. Hai biến thể Xe tính tự động 9 SP. Bản đã phát hành vẫn là 8 SP. Đã chạy 8 ván đảo màu. |
| 03 | Đã viết và đối chiếu code | [Business Rule cho Sĩ](implementation/business-rules-si-vi.md) | BR-ADV-01–06 phân biệt bố trí, nước thường, đặc tính tám hướng và đổi chỗ. Có ví dụ sau đổi chỗ và kiểm tra an toàn Tướng. |
| 04 | Đã đo 500 ván cơ bản | Đo lợi thế đi trước | Ghép đội hợp lệ khác thành phần, đảo màu cùng seed, ghi thắng/hòa/thua, tỷ lệ điểm theo màu và khoảng bất định. |
| 05 | Xong giai đoạn 1 ở local | Tách giá trị chiến thuật khỏi SP | Dùng điểm hệ quân và Trait cho bot, replay và Lam Sơn. Test đổi SP và 20 ván đối kháng bên dưới. |
| 06 | Đã đọc code, chờ demo | Kiểm tra Unity xử lý INVALID_OPENING | Xác minh HTTP 422, thông báo, bỏ xác nhận hai bên, chọn lại và vào trận. Ghi hướng dẫn cho Unity nếu thiếu. |
| 07 | Xong local | SP tự động trong Admin | Tự điền khi tạo hoặc đổi Trait, cho ghi đè kèm lý do. Đồng bộ catalog trong giao dịch phát hành. Chặn ghi đè khi xung đột. |
| 08 | Đã có bản tra cứu | [Chức năng](features.html) | Liệt kê BE, Admin Web, Unity, có bộ lọc và nguồn kiểm tra. |
| 09 | Đã cập nhật theo đợt rà soát 10–11 | [Validation và ngoại lệ](validation.html) | Tra theo thao tác, dữ liệu sai, mã lỗi, phản hồi, cách phục hồi và nguồn. |
| 10 | Đã rà BE và Web, chờ demo Unity 4 hàng | Rà soát toàn bộ code và xử lý ngoại lệ | Kiểm BE, Admin, Unity theo luồng, tái hiện lỗi, phân mức, sửa nguyên nhân, thêm test hồi quy. Unity chỉ ghi hướng dẫn sửa theo phạm vi đã thống nhất. |
| 11 | Đã rà form và API, đã thử các biên quan trọng trên trình duyệt | Kiểm tra mọi tham số Admin có thể sửa | Lập danh sách trường theo màn hình và API, kiểu, min/max, null, định dạng, quan hệ chéo, quyền, trạng thái, đồng thời. Kiểm tra biên, gửi trực tiếp API, thông báo và dữ liệu sau lỗi. |
| 12 | Xong local | BR-DEP-12–14 | 10–20 quân, ít nhất 2 Xe/Pháo/Mã/Tượng cộng lại, cho phép thiếu khi lưu nháp. Áp dụng mọi chế độ. |
| 13 | Xong local | BR-HERO-01–07 | Quản lý nhân vật lịch sử và biến thể. Hero thiếu model chỉ ở Admin. Kiểm tra mua, cấp, tặng, đội hình, phát hành và snapshot cũ. |
| 14 | Xong local | Trait cấp 2 | Tạo, sao chép, chỉnh tham số có hỗ trợ, gán độc quyền theo hệ quân, gỡ, xóa khi không còn tham chiếu. |
| 15 | Đã kiểm thử local, chờ tích hợp Unity | Nghiệm thu | [Hướng dẫn Unity](implementation/unity-entry-count-vi.md) và [quy trình Admin](implementation/hero-workshop-sp-vi.md). Chưa push hoặc phát hành. |

## 02, 07, 12–15 · Kiểm tra ngày 14/12/2026

- [x] SP tự động. PostgreSQL tạm kiểm tra tạo, gán và gỡ Trait, đổi tham số, ghi đè, phát hành, bảo toàn snapshot và từ chối khi dữ liệu xung đột. Trên Chrome với API mô phỏng, Xe đổi giữa 8 và 9 SP, nhập tay 10 rồi khôi phục được giá tự động.
- [ ] Khi nhóm quyết định phát hành, tạo nháp mới để xem trước các mức 8/9/3. [Cách chuyển từ bản cũ và xử lý xung đột](implementation/hero-workshop-sp-vi.md).

- Rules 481 đạt, API 410 đạt với PostgreSQL tạm. Bộ mặc định bỏ qua 5 phép đo dài. Đã bật riêng PriceTrial và hoàn tất 8 ván. Chưa chạy lại các phép đo tải và đối kháng quy mô lớn.
- Frontend 53 và Admin Web 16 bài đạt, cả hai build thành công. Chrome với API giả lập đã tạo nhân vật và Trait, xem Hero thiếu model, chọn Trait và điền SP gợi ý.
- [ ] Nhóm Unity kiểm tra client trên bản tích hợp, kiểm tra model thật và chạy lại luồng Admin → nhập nháp → phát hành → mua → xếp đội trên môi trường thử. Chưa đụng dữ liệu thật.

## 01 · Bot

- [x] Hoàn thành 150 ván trên đồng hồ thật, 25 cặp đảo màu cho mỗi kèo Medium–Easy, Hard mới–Medium và Hard mới–Hard mặc định. Ngưỡng tham khảo cho hai cấp liền nhau là 55% điểm.

- [x] Có bản thử nghiệm Easy, Medium và Hard. [Kết quả 400 ms trước tối ưu](implementation/bot-hard-400ms-evaluation-vi.md).
- [x] Đo nguyên nhân dừng theo từng lượt trên cùng tập thế cờ bốn hàng.
- [x] Điều chỉnh tìm kiếm Hard, giữ khả năng giải chiếu, kiểm tra nước hợp lệ và tương thích snapshot.
- [x] So sánh trước và sau cùng ngân sách, kiểm thử hồi quy. Chỉ thêm bảng chuyển vị nếu đo được lợi ích.
- [ ] Giảm thời gian trung bình trong ván về mục tiêu 250 ms và đo lại độ sâu trên cùng ngân sách.
- [x] Đo tải cùng Ranked và bật mặc định ba cấp khi client chọn độ khó. [Kết quả thử local](implementation/bot-upgrade-status-vi.md).
- [ ] Mở rộng mẫu đối kháng có Hero Trait và Command Skill.
- [ ] Chốt kết quả, dọn file benchmark sinh tự động khỏi danh sách Git. Tách riêng quyết định push và bật bot trên server.

[Báo cáo 150 + 500 ván](implementation/bot-650-vi.md) · 78/78 kiểm thử đạt. Medium 85% điểm trước Easy, Hard mới 72% trước Medium và 74% trước Hard mặc định. Hard mới mất trung bình 342 ms mỗi lượt trong đợt này, còn vượt mục tiêu.

[Đợt thử trước, 12 ván](implementation/bot-upgrade-status-vi.md) · 76/76 test đạt. Trong 12 ván đảo màu, Hard mới thắng 5, hòa 4, thua 3. Tỷ lệ hoàn tất 3 ply tăng từ 27,42% lên 57,25%, thời gian trung bình tăng từ 209 lên 288 ms. Khi đo đợt này bot mới chưa được bật mặc định.

## 04 · Cân bằng đội hình

- [x] Chuẩn bị năm đội hình 45/50 SP, xác thực luật bốn hàng và kiểm tra xoay bàn khi đảo màu.
- [x] Đấu Medium với Medium, mỗi nhóm 50 cặp đảo màu. Đỏ luôn đi trước. Không dùng Trait và Command Skill để đo riêng bố trí quân.
- [x] Tổng hợp điểm theo màu và đội hình, khoảng bất định, lưu minh chứng.
- [x] Kiểm tra lại 13 thế chiếu hết ngay nước đầu. Khi có Khiên, Thành và Rào, Đen đáp trả hợp lệ ở cả 13 thế.
- [ ] Kiểm tra lại truyền thống gặp 4 Pháo với kỹ năng và bố trí do người chơi chọn trước khi cân nhắc chỉnh SP.

[Đợt cân bằng 500 ván](implementation/bot-650-vi.md) · Đỏ thắng 244, hòa 80, thua 176, đạt 56,8% điểm. Cao nhất ở nhóm truyền thống gặp 4 Pháo (64,5%). 3 Xe đạt 61,5% trước truyền thống.

## 05 · Kiểm tra giá trị chiến thuật ngày 15/12/2026

- [x] Dùng chung [TacticalValue](../HeroChess.Api/Services/BotEngine.Upgraded.cs) cho giá trị quân. Giữ cách tính vị trí và giới hạn tìm kiếm cũ. Các trọng số Trait là mức khởi đầu, chưa hiệu chỉnh theo từng giai đoạn ván đấu.
- [x] Repricing_a_rook_preserves_bot_moves_replay_scores_and_Lam_Son_advice đổi Xe 7 xuống 1 SP trên cùng một thế. Ba cấp bot giữ nguyên nước chọn, điểm replay và kết quả Lam Sơn không đổi.
- [x] PriceTrial chạy Medium với Xe Hoành Sóc và Xe Lý Thường Kiệt, 8 và 9 SP, đổi màu. Cả 4 cặp khớp kết quả và số hành động. Hoành Sóc 55 và 81, Lý Thường Kiệt 55 và 150. Không so toàn bộ lịch sử từng nước.
- [x] Measure_latency_and_paired_self_play với HERO_CHESS_BOT_EVALUATION=1 và HERO_CHESS_BOT_EVALUATION_SEEDS=2, đồng hồ cố định cho đối kháng. Thắng/hòa/thua lần lượt là Medium gặp Easy 3/0/1, Hard gặp Medium 3/1/0, Hard tactical-v5 gặp tactical-v4 3/0/1. Đây là kiểm tra hồi quy ngắn. Hai profile Hard cùng dùng điểm mới.

## 06 · Unity

HeroChessOnlineDemo.cs có xử lý INVALID_OPENING và tải lại lựa chọn. ArmyDeploymentRules.cs vẫn kiểm tra Tốt tại y = 2, trong khi BE bốn hàng dùng y = 3 tính từ phía người chơi. Cần đối chiếu [hướng dẫn tích hợp](integration/Unity_ArmyV2_Integration_VI.md) và chạy thử hai client sau khi đồng bộ.

## Theo dõi dàn xếp Ranked · Đã triển khai

- BR-ABU-01 tính theo hai tài khoản trong 24 giờ, kể cả đổi màu. Chỉ xét trận Ranked đã bắt đầu và hoàn tất.
- BR-ABU-02 và BR-ABU-03 đánh dấu trận thứ ba trở đi nếu cùng một người thắng ba trận ngắn hoặc cả hai hòa ba trận ngắn. Mỗi trận có tối đa 6 hành động theo `match_state.counted_actions`. Không cần liên tiếp. Cửa sổ tính lùi từ lúc kết thúc trận đang xét.
- BR-ABU-04 ưu tiên người đã gặp dưới hai lần trong 24 giờ khi có nhiều ứng viên phù hợp. Trong cùng nhóm ưu tiên, người chờ lâu hơn được ghép trước. Vẫn cho tái đấu nếu chỉ có một đối thủ.
- BR-ABU-05 lưu dấu tại `match_participant.stats.fairPlay` của bên Đỏ cho cả cặp khi chốt trận. Admin mở **Trận đấu → Chỉ hiện trận Ranked cần kiểm tra → Áp dụng bộ lọc** để xem trận và hai trận đối chiếu. API dùng `GET /api/v1/admin/matches?flaggedOnly=true` với quyền đọc phân tích.

Giữ nguyên Xu và Elo, không tự phạt. Trận cũ có thể làm căn cứ đối chiếu nhưng không được gắn cờ hồi tố. Cần theo dõi tỷ lệ cảnh báo nhầm trước khi cân nhắc chế tài. [Kiểm thử PostgreSQL](../tests/HeroChess.IntegrationTests/RankedFairPlayTests.cs).

## 08–09 · Phạm vi tra cứu

Đã thử tìm kiếm không dấu, lọc nhóm và tra mã lỗi. 54 mục chức năng và 124 endpoint trong controller. 502 mục validation gồm giải thích, cấu hình, trường nhập và tham chiếu mã lỗi có thể lặp theo nguồn. Chỉ mục tĩnh có thể thiếu lỗi sinh động. Số dòng tham chiếu có thể thay đổi khi cập nhật source.

## 10–11 · Rà soát ngày 14/12/2026

| Phạm vi | Điểm kiểm tra | Minh chứng |
|---|---|---|
| Lệnh trận, ghép trận, kết quả | ID lệnh, phiên bản, lượt, hết giờ, khai cuộc, hết hành động, hủy trước khi bắt đầu | ReviewRegressionTests, ArmyV2HttpFlowTests, RankedFairPlayTests |
| Xu, Elo và bộ sưu tập | Giao dịch lặp, quyền sở hữu, số dư sau cộng, lịch sử trận ngắn theo cặp | ApiFlowTests, AdminModuleTests, RankedFairPlayTests |
| Tài khoản và người chơi | Quyền rỗng, toàn quyền, tự khóa, tự bỏ quyền quản trị, lý do và số Xu | AdminAccountCrudTests, AdminModuleTests |
| Cửa hàng và Hero | Trần SP theo phiên bản, giá nguyên trong miền bigint, lô 1–200 Hero khác nhau | AdminModuleTests, format.test.ts, gameReleases.test.ts |
| Phiên bản, kỹ năng, Gift Code và báo cáo | Miền kỹ thuật, bước, K, thưởng hòa, số lượt dùng, thời gian UTC, lọc theo ngày | AdminModuleTests, gameReleases.test.ts, skillTimings.test.ts, giftCodes.test.ts |

Kiểm thử cục bộ trên PostgreSQL 18 tạm. Bộ hồi quy gồm 476 test luật và 409 test API. Lượt đầy đủ qua 413/413 test API, gồm 4 bài đo bot. Sau khi bổ sung chặn tự khóa tài khoản Admin, chạy lại 476 test luật và 409 test hồi quy API. Bốn bài đo bot được giữ từ lượt đầy đủ. Web thử nghiệm qua 52 test và Admin Web qua 16 test. Cả hai bản build đều thành công.

Đối kháng dùng ngân sách node và đồng hồ mô phỏng. Mỗi cặp 60 ván, đảo màu. Medium đạt 80,8% điểm trước Easy, Hard mới đạt 66,7% trước Medium và 76,7% trước Hard cũ. Trong 500 ván bố trận, Đỏ thắng 227, hòa 101, thua 172, đạt 55,5% điểm. Kịch bản vẫn dùng Xe 7 SP, Mã 4 SP. Cần đo riêng để đánh giá mức 8/3. Bài tải cục bộ với 8 bot đo p95 lệnh Ranked 104,8 ms và thời gian hoàn tất dài nhất của bot 3,30 giây. Các số liệu này chỉ mô tả máy thử.

Playwright trên bản build Admin với API giả xác nhận SP Xe 1.000.000 bị từ chối và 9 SP được phép lưu khi trần là 10. K bằng 20 và thưởng hòa lớn hơn thưởng thắng đều khóa lưu nháp. Sau khi điều chỉnh K thành 32 và thưởng hòa bằng thưởng thắng, nút lưu hoạt động. Ví có 500 Xu từ chối cộng 0 hoặc cộng thêm giá trị tối đa của bigint. Chưa thử thao tác ghi trên dữ liệu thật.

Còn cần thử hai client theo [hướng dẫn Unity](implementation/unity-entry-count-vi.md). Khi nghiệm thu thủ công, dùng tài khoản thử và dữ liệu tách biệt cho thao tác cấp Xu, cấp quyền và phát hành luật.
