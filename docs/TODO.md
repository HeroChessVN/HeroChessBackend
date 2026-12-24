# HeroChess · Hàng đợi phát triển

[Replay và CI](TODO-replay.md) · Đã triển khai local. 969 lượt kiểm thử chức năng và 1 benchmark đạt. Còn đo cảnh báo sai trên replay đã được đánh giá độc lập.

Cập nhật 24/12/2026. Chủ trì kỹ thuật là Codex. Thứ tự từ trên xuống. Chỉ đánh dấu xong khi có minh chứng. Thay đổi đang thử nghiệm giữ ở local cho đến khi được duyệt phát hành.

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
| 16 | Đã triển khai local, chờ Unity | Cấu hình giới hạn từng hệ quân trong Admin, mở rộng bố trận và cập nhật Lê Lai | Kiểm tra cấu hình, vị trí, kỹ năng và cân bằng đội hình. |
| 17 | Đã triển khai local, theo dõi cân bằng | Quyền đi trước trong Ranked và Custom Room | Chênh tối đa 3 SP thì Đỏ đi trước. Chênh trên 3 SP thì đội ít SP đi trước. |
| 18 | BE và web đã sửa local, chờ Unity | Rà soát luật, phiên bản client, thống kê và gợi ý xếp đội | Xem các mục còn mở bên dưới. |
| 19 | Đã triển khai local, chưa phát hành | Starter Hero và đội hình mẫu | Người mới có đội sẵn. Người cũ được cấp bù Hero còn thiếu. |

## 18 · Rà soát trước phát hành

Kiểm tra local đạt 486 test luật, 433 test tích hợp, 61 test web và 28 test Admin. Hai web build thành công. Bộ .NET thường loại Category=Benchmark. Đã chạy riêng 6 ván ở mục 19.

- [x] Giới hạn khi lưu và phát hành, kể cả nháp cũ. Số quân tối thiểu 10–14, tối đa 16–20, tổng Xe/Pháo/Mã/Tượng tối thiểu 2–5 và ngân sách 40–60 SP. Mặc định 10/20/2/50. Chặn cấu hình 8 quân, 0 hỗ trợ.
- [x] Kiểm tra riêng bộ Starter khi phát hành luật mới và khi Admin đổi trạng thái cấp miễn phí hoặc bật/tắt Hero trong phiên bản mới. Lỗi INVALID_STARTER_ARMY hủy giao dịch.
- [ ] Unity đọc giới hạn từng hệ, cho Mã/Tượng đặt hàng 3, áp dụng luật Lê Lai và lượt đầu theo snapshot. Thử reconnect và đồng hồ trên hai máy theo [hướng dẫn Unity](implementation/unity-army-initiative-vi.md).
- [x] Nháp kế thừa minClientVersion của bản hiện hành. Admin cảnh báo khi hạ phiên bản.
- [ ] Web thử nghiệm gửi 3.0.0. Đã thử HTTP 426 với client thiếu thông tin hoặc quá cũ. Chờ Unity tương thích trước khi tăng phiên bản tối thiểu trên máy chủ thật.
- [x] Thống kê nước đầu ở tổng quan, lịch sử Hero và chi tiết Admin chỉ tính di chuyển, dùng kỹ năng Hero, kỹ năng chỉ huy hoặc kết thúc lượt. Loại trận đầu hàng trước hành động chơi đầu tiên.
- [x] Gợi ý xếp đội trên web chừa hai Sĩ khác nhân vật khi chọn Tướng. Gợi ý lỗi sẽ giữ nguyên đội đang chỉnh và hiện lý do.
- [x] Test HTTP mô phỏng snapshot lỗi, nhận INVALID_OPENING, mở khóa hai bên, giữ kín đội đối thủ, chọn và khóa lại rồi xác nhận Đen đi trước theo SP.
- [ ] Nếu cần thử đủ 6 Mã thật, bổ sung nhân vật thứ sáu có model và đủ điều kiện phát hành. Hiện có 5 Mã khác nhân vật. Giữ nguyên luật không lặp Mã.

## 19 · Bộ Starter Hero

Bản army-sp-2026.12.14.v2 đã đối chiếu trước đó có 14 Hero khởi đầu. Khi phát hành lần đầu từ luật cũ lên armyRulesVersion 2, BE bật cờ Starter cho ba Hero dưới đây. Các lần phát hành tiếp theo tôn trọng lựa chọn của Admin. Chỉ triển khai ở mã nguồn local, chưa thay đổi Supabase.

| Phe | Giữ nguyên | Cấp thêm | Mục đích |
|---|---|---|---|
| Trần | Trần Thánh Tông, Mạc Đĩnh Chi, Trần Quốc Toản, Trần Khánh Dư | Trần Bình Trọng · Tượng · 3 SP | Thử đội 3 Tượng và đặc tính đi chéo |
| Hậu Lê | Nguyễn Trãi, Lê Khôi, Lê Sát, Nguyễn Xí | Lê Lai · Sĩ · 2 SP | Học đổi chỗ đúng điểm trong cung |
| Tây Sơn | Nguyễn Nhạc bản Tướng, Lê Văn Hưng, Nguyễn Văn Tuyết, Trần Quang Diệu | Lý Văn Bưu · Mã · 3 SP | Thử đội 3 Mã và Hịch Xuất Quân |

Giữ Nguyễn Bỉnh Khiêm và Lính nhà Trần. Tổng 17 Hero trong bộ sưu tập. Mỗi đội chọn tối đa một kỹ năng phe. Không cần cấp thêm Tốt vì Tốt được lặp và không tính vào điều kiện phe.

### Ba đội mẫu sau khi áp dụng đề xuất

Đội gốc 45 SP dùng Khiên, Thành, Rào theo vị trí truyền thống. Hàng 1 từ trái sang phải gồm Trần Khánh Dư, Trần Quốc Toản, Lê Khôi, Mạc Đĩnh Chi, Trần Thánh Tông, Nguyễn Trãi, Lê Văn Hưng, Lê Sát, Trần Quang Diệu. Hàng 2 trống. Hàng 3 đặt Nguyễn Xí cột 2 và Nguyễn Văn Tuyết cột 8. Hàng 4 đặt Lính nhà Trần ở cột 1, 3, 5, 7, 9. Mỗi mẫu dưới đây bắt đầu lại từ đội gốc, dùng Khiên, Rào và một kỹ năng phe.

| Mẫu | Thay đổi | Quân | SP | Kỹ năng phe |
|---|---|---:|---:|---|
| Trần | Thêm Trần Bình Trọng tại cột 4 hàng 3 | 17 | 48 | Bạch Đằng Trận Pháp |
| Hậu Lê | Thay Mạc Đĩnh Chi bằng Lê Lai | 16 | 46 | Lam Sơn Quân Lược |
| Tây Sơn | Thay Trần Thánh Tông bằng Nguyễn Nhạc, bỏ Tốt cột 9, thêm Lý Văn Bưu cột 6 hàng 3 | 16 | 47 | Hịch Xuất Quân |

- [x] Cấp 17 Hero theo catalog chuẩn. Giữ giá cửa hàng 200, 200 và 100 Xu. Chỉ bổ sung quyền sở hữu thiếu, giữ nguồn mua cũ, không tự hoàn Xu và không thu hồi khi bỏ cờ Starter.
- [x] Đăng ký tạo sẵn đội hợp lệ trong cùng giao dịch. Nếu đội gốc không phù hợp giới hạn hoặc SP, tìm đội thay thế từ Hero Starter đang bật và ba kỹ năng chung. Không ghi đè đội của tài khoản cũ.
- [x] Kiểm tra trên PostgreSQL tạm với catalog sản phẩm, gồm trường hợp người chơi đã mua Lê Lai. Thử bỏ Tốt cuối cùng lúc phát hành và khi sửa Hero. Cả hai đều bị từ chối.
- [x] Lưu, khóa, bắt đầu trận Bot và xác nhận kỹ năng phe trong snapshot cho cả ba mẫu 48/46/47 SP. Xem ArmyV2HttpFlowTests.cs và GameReleaseMigrationTests.cs.

- [x] Hạ ngân sách xuống 40 SP trên bản luật kế tiếp, đăng ký tài khoản khác và kiểm tra đội thay thế hợp lệ trong ngân sách.
- [x] Đã thử 6 ván Medium đấu Medium, mỗi cặp đảo màu một lần. Dùng snapshot ba đội từ trận Bot trên PostgreSQL tạm, gồm Trait và bộ xử lý kỹ năng của API. Luật đi trước theo Ranked. Cả ba đội chênh tối đa 2 SP nên Đỏ luôn đi trước.

| Đội A | Đội B | Thắng khi A cầm Đỏ | Thắng khi B cầm Đỏ |
|---|---|---|---|
| Trần | Hậu Lê | Hậu Lê | Trần |
| Trần | Tây Sơn | Tây Sơn | Trần |
| Hậu Lê | Tây Sơn | Tây Sơn | Tây Sơn |

Trần thắng 2/4, Hậu Lê 1/4, Tây Sơn 3/4. Đen thắng 5/6. Mỗi cặp chỉ có hai ván với cùng bố trí, chưa đủ căn cứ đổi SP hoặc kỹ năng. Để chạy lại trên DB test riêng, đặt HERO_CHESS_BOT_EVALUATION=1, HERO_CHESS_BOT_EVALUATION_REAL_CLOCK=1 và lọc ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies. Kết quả ghi vào starter-factions.json trong thư mục đầu ra benchmark.

Khi nghiệm thu hãy dùng catalog sản phẩm. Script 03_seed_dev_only.sql đánh dấu Trần Bình Trọng là Hero thử nghiệm và cấp thêm quân giả. Test HTTP khôi phục cờ sản phẩm cho Hero này trong DB tạm. Test cấp bù dùng bộ cài thật, không nạp dữ liệu dev.

## 16 · Bố trận và Lê Lai

- [x] Giữ 10–20 quân mỗi bên, tối đa 50 SP, tối thiểu 2 quân thuộc nhóm Xe, Pháo, Mã, Tượng. Giữ 1 Tướng và 2 Sĩ cố định, ô giữa cung trống, Tốt chắn cột 5 hàng 4 và kiểm tra khai cuộc.
- [x] Cho Admin chỉnh giới hạn từng hệ quân trong phiên bản luật. Giữ cố định 1 Tướng và 2 Sĩ. Kiểm tra số nguyên, miền giá trị, tối thiểu không vượt tối đa và khả năng lập đội hợp lệ trước khi phát hành. Trận cũ tiếp tục dùng cấu hình đã lưu.
- [x] Mặc định Xe tối đa 3 ở hàng 1–2. Pháo tối đa 4, Mã và Tượng tối đa 6 mỗi loại ở hàng 1–3. Tốt 3–9 ở hàng 4. Giữ luật di chuyển từng Hero trong trận.
- [x] Giữ luật cấm trùng Hero và nhân vật lịch sử, kể cả biến thể khác hệ. Chỉ Tốt được lặp như hiện tại. Không thêm ngoại lệ cho quân cơ bản. Kiểm tra catalog và SP trước khi thử đội 6 Mã hoặc 6 Tượng.
- [x] BR-ADV-04, phương án C cho Lê Lai. Hai quân phải ở hai điểm khác nhau trong tập bốn góc và tâm cung nhà. Cho đổi ngang, dọc hoặc chéo, bỏ qua vật cản trung gian. Giữ kiểm tra trói, hồi chiêu và an toàn Tướng. Kiểm thử cả hai màu, lỗi không mất lượt hoặc hồi chiêu, bot và replay cũ.
- [x] Đồng bộ BE, Admin Web, /frontend, tài liệu luật và hướng dẫn Unity. Giữ hiển thị ô đặt hợp lệ. Không thêm tính năng xem trước nước đi khi bố trận.
- [x] Đo đối kháng mô phỏng đảo màu với 6 Mã, 6 Tượng và 9 Tốt có Hịch Xuất Quân trước khi điều chỉnh SP.

## 17 · Quyền đi trước theo chênh lệch SP

- [x] Chỉ áp dụng cho Ranked và Custom Room. Giữ phân màu hiện tại trong cả hai chế độ. Ranked dựa trên lịch sử màu, Custom Room để chủ phòng cầm Đỏ. Đấu Bot vẫn để người chơi đi trước.
- [x] Khi cả hai đã khóa đội, BE tính tổng SP thực dùng từ snapshot từng đội. Nếu `abs(SP_Đỏ - SP_Đen) <= 3` thì Đỏ đi trước. Chỉ khi chênh lệch lớn hơn 3 SP thì đội ít SP đi trước. Không công khai lựa chọn của đối thủ trước khi khóa.
- [x] Đặt `SideToMove` trước khi kiểm tra khai cuộc và tính lại khi chọn lại đội. Kiểm tra đồng hồ, reconnect, replay, lịch sử, thống kê bên đi trước và giao diện khi Đen đi trước. Giữ luật của trận cũ.
- [x] Thử cả hai chế độ và đảo màu. Đỏ 50, Đen 47 thì Đỏ đi trước. Đỏ 50, Đen 46 thì Đen đi trước. Kiểm tra thêm chênh 0, 1, 2 và trên 4 SP.
- [x] Đo đối kháng mẫu so với luật Đỏ luôn đi trước. Theo dõi điểm bên đi trước, điểm đội ít SP, chiếu hết sớm và việc cố tình tăng chênh lệch từ 3 lên 4 SP để giành lượt. Phân biệt lịch sử màu với lịch sử đi trước thực tế.

### Nghiệm thu local 16–17

- [Hướng dẫn Unity](implementation/unity-army-initiative-vi.md) và [BR-ADV-04](implementation/business-rules-si-vi.md). Chưa sửa Unity, chưa phát hành. Sau khi client tương thích, phát hành bản luật mới trong Admin để bật `armyRulesVersion = 2`. Trận cũ giữ luật cũ.
- Miền Admin cho trần từng hệ gồm Xe 2–4, Pháo 2–5, Mã và Tượng 2–8. Số Tốt tối thiểu 1–5, tối đa 5–9. Giới hạn mỗi hệ không bảo đảm catalog có đủ nhân vật. Khi phát hành, BE kiểm tra ít nhất một cách chọn đủ quân trong ngân sách, có tính trùng nhân vật giữa các hệ.
- [Kiểm thử bố trận](../tests/HeroChess.Rules.Tests/ArmyDeploymentTests.cs) · [Lê Lai](../tests/HeroChess.Rules.Tests/AdvisorHeroSkillsTests.cs) · [Luồng API](../tests/HeroChess.IntegrationTests/ArmyV2HttpFlowTests.cs) · [Đối kháng](../tests/HeroChess.IntegrationTests/BotUpgradeEvaluationTests.cs).
- Thống kê Admin lấy bên thực hiện hành động chơi đầu tiên. Lịch sử màu Ranked vẫn tính theo màu đã gán. Tổng quan hiện đếm cả đầu hàng ngay, cần sửa theo mục 18.

#### Kết quả kiểm tra ngày 24/12/2026

- BE qua 486 test luật và 432 test tích hợp/chức năng với PostgreSQL tạm. Sau khi bổ sung kiểm tra Đen đi đầu trong Ranked, đổi trần Mã/Tốt khi đang chọn đội và bot dùng Lê Lai theo snapshot, chạy lại nhóm liên quan đạt 8/8 (có trùng bộ trên). Admin Web 28/28, frontend 60/60, cả hai build thành công.
- CompareArmyInitiative chạy 32 trận Medium, mỗi luật 16 trận. Đội truyền thống 45 SP đối đầu lần lượt 6 Mã (49), 6 Tượng (47), 8 Tốt (48) và 9 Tốt (49). Mỗi nhóm có hai seed và đảo màu. Tính 1 điểm thắng, 0,5 điểm hòa. Không có trận kết thúc ngay nước đầu, trận ngắn nhất 56 hành động.

| Luật | Điểm bên đi trước | Điểm đội ít SP |
|---|---:|---:|
| Đỏ luôn đi trước | 2,5/16 (15,6%) | 9,5/16 (59,4%) |
| Chênh trên 3 SP | 6/16 (37,5%) | 10/16 (62,5%) |

Chỉ 4/16 cặp so sánh đổi lượt đầu. Đen thắng cả 4 khi được đi trước, nhưng đã thắng 3 và hòa 1 khi đi sau ở chính các thế đó. Đổi người đi trước làm thay đổi kết quả đúng một cặp từ hòa thành Đen thắng. Chênh 3 SP giữ nguyên lượt trong cả 4 trận 8 Tốt. Không thể quy mọi chiến thắng cho luật mới.

Giới hạn mẫu: dùng giá cơ bản, bỏ Trait, giả lập đã đủ điều kiện trang bị Hịch Xuất Quân cho đội 8/9 Tốt, không đo số lần bot kích hoạt. Seed SQL chỉ có 5 Mã, Mã thứ sáu là dữ liệu thử. Một số seed có thể cho cùng thế trận, nhất là khi đủ 9 Tốt. Không dùng mẫu nhỏ này để sửa SP.

- [ ] Sau khi có catalog thực tế đủ Hero và Unity tương thích, thử lại đội có Trait, đối chiếu thêm các cặp chỉ thay 1 SP ở bên yếu để đo động cơ cố ý giảm SP giành lượt. Chạy thử reconnect thực trên Unity.
- Chạy lại bằng PowerShell với `$env:HERO_CHESS_BOT_EVALUATION='1'` rồi `dotnet test tests/HeroChess.IntegrationTests -c Debug --filter FullyQualifiedName~CompareArmyInitiative`. Kết quả mặc định ở `%TEMP%/herochess-bot-evaluation/army-initiative.json`.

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
