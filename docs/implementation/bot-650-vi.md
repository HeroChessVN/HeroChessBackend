# HeroChess · Đối kháng bot và cân bằng bố trận

Ngày 14/12/2026 · Chạy local ở chế độ Release, .NET 10.0.12, tối đa 4 ván song song. Mỗi ván thắng tính 1 điểm, hòa 0,5, thua 0. Mọi lượt đều kiểm tra trần node và yêu cầu bộ mô phỏng luật chấp nhận hành động. Kết quả áp dụng cho các bản bot và đội hình dưới đây.

## 1. So sánh sức mạnh · 150 ván

Mỗi cặp đấu trên 25 thế, đổi bên bot và giữ nguyên thế xuất phát. Dùng 16 hoặc 20 quân cơ bản mỗi bên sau 2–11 nước ngẫu nhiên hợp lệ. Bài đo này dùng các thế thử thuật toán, không kiểm tra sở hữu hay đội hình của tài khoản. Đồng hồ thật chạy trong lúc chọn nước.

| Bot được chấm | Đối thủ | Thắng | Hòa | Thua | Điểm | Tỷ lệ điểm | Khoảng 95% |
|---|---|---:|---:|---:|---:|---:|---:|
| Medium mới | Easy mới | 38 | 9 | 3 | 42,5/50 | 85% | 76,1–93,9% |
| Hard mới | Medium mới | 32 | 8 | 10 | 36/50 | 72% | 61,5–82,5% |
| Hard mới | Hard mặc định | 32 | 10 | 8 | 37/50 | 74% | 61,9–86,1% |

Cả hai cặp cấp liền nhau đều vượt mục tiêu 55% điểm. Tổng cộng 12.821 lượt, 117 ván chiếu hết, 27 hòa vì giới hạn lượt và 6 ván hết hành động hợp lệ.

| Bot | Profile | Số lượt | Trung bình | Phân vị 95 |
|---|---|---:|---:|---:|
| Easy mới | guided-v1 | 1.923 | 26 ms | 52 ms |
| Medium mới | guarded-v1 | 4.172 | 62 ms | 103 ms |
| Hard mới | tactical-v5 / bounded-v4 | 4.492 | 342 ms | 408 ms |
| Hard mặc định | tactical-v4 | 2.234 | 95 ms | 163 ms |

Hard mới đạt 3 ply chính ở 1.676/4.492 lượt (37,3%). Mốc 400 ms là giới hạn mềm. Kết quả này chưa đạt mục tiêu trung bình 250 ms. Thời gian đo trong hàm chọn nước không bao gồm HTTP, DB, hàng đợi hay đồng bộ Unity. Cần đánh giá tải khi chạy cùng Ranked trước khi bật mặc định.

## 2. Cân bằng bố trận · 500 ván

Cả hai phía dùng Medium guarded-v1, tối đa 64 node mỗi lượt. Đồng hồ tìm kiếm được cố định để loại ảnh hưởng của tải CPU. Mỗi nhóm có 50 bố trí, mỗi bố trí chơi hai ván. Ở ván sau, đổi màu hai đội và xoay từng quân 180°. Đỏ luôn đi trước. Hòa khi chạm 150 lượt mà chưa phân thắng bại.

| Đội | Tướng | Sĩ | Tượng | Xe | Mã | Pháo | Tốt | SP |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Truyền thống | 1 | 2 | 2 | 2 | 2 | 2 | 5 | 45 |
| 3 Xe | 1 | 2 | 2 | 3 | 2 | 1 | 4 | 45 |
| 4 Pháo | 1 | 2 | 2 | 1 | 1 | 4 | 4 | 45 |
| 4 Mã | 1 | 2 | 1 | 2 | 4 | 1 | 5 | 45 |
| 7 Tốt | 1 | 2 | 1 | 2 | 2 | 2 | 7 | 45 |

SP theo catalog cơ bản trong repo, lần lượt 0, 1, 2, 7, 4, 6, 1 theo thứ tự các cột. Mỗi bên qua ArmyDeployment.Validate với ngân sách 50 và tối đa 10 SP mỗi quân. Kiểm tra thêm cả hai Tướng an toàn và Đỏ có nước đi hợp lệ. Bố trí truyền thống giữ nguyên. Các đội còn lại xáo vị trí ở hai hàng sau, Pháo ở hàng 3 và Tốt ở hàng 4 với một Tốt giữa. Hai đội 3 Xe trong cùng một ván được xếp độc lập.

Phép đo dùng quân cơ bản, không dùng Trait hay Command Skill. Bên truyền thống có lợi thế hoặc bất lợi từ cách xếp cố định so với cách xếp ngẫu nhiên. Không thể quy toàn bộ chênh lệch điểm cho giá SP hay số lượng của riêng một loại quân.

### Kết quả theo đội và màu

Mỗi dòng có 100 ván. Cột A tính cho đội đứng trước dù đi Đỏ hay Đen. Cột Đỏ tính cho bên đi trước dù dùng đội nào.

| A gặp B | A thắng / hòa / thua | Điểm A | Khoảng 95% A | Đỏ thắng / hòa / thua | Điểm Đỏ | Khoảng 95% Đỏ |
|---|---|---:|---:|---|---:|---:|
| Truyền thống gặp 3 Xe | 30 / 17 / 53 | 38,5% | 28,8–48,2% | 46 / 17 / 37 | 54,5% | 46,4–62,6% |
| Truyền thống gặp 4 Pháo | 34 / 27 / 39 | 47,5% | 39,3–55,7% | 51 / 27 / 22 | 64,5% | 56,4–72,6% |
| 3 Xe gặp 4 Mã | 48 / 11 / 41 | 53,5% | 44,0–63,0% | 49 / 11 / 40 | 54,5% | 45,0–64,0% |
| 4 Pháo gặp 7 Tốt | 47 / 18 / 35 | 56% | 46,5–65,5% | 44 / 18 / 38 | 53% | 44,3–61,7% |
| 3 Xe gặp 3 Xe | 47 / 7 / 46 | 50,5% | 39,9–61,1% | 54 / 7 / 39 | 57,5% | 48,9–66,1% |

Đỏ thắng 244, hòa 80, thua 176, đạt 284/500 điểm (56,8%, khoảng 95% từ 53,0 đến 60,6%). Tỷ lệ thắng riêng là 48,8%. Có 29.714 lượt, 419 ván chiếu hết, 80 hòa vì giới hạn lượt và 1 ván hết hành động hợp lệ.

Khoảng 95% dùng trung bình điểm của từng cặp đảo màu làm một quan sát, lấy trung bình cộng trừ hệ số t nhân sai số chuẩn mẫu. Có 25 cặp mỗi kèo sức mạnh, 50 cặp mỗi kèo bố trận và 250 cặp khi gộp bố trận. Đây là ước lượng cho tập bố trí được lấy mẫu, chưa hiệu chỉnh cho nhiều phép so sánh.

### Phát hiện cần theo dõi

- Đỏ có dấu hiệu lợi thế, rõ nhất ở nhóm truyền thống gặp 4 Pháo. Cả hai đội đều đạt điểm cao hơn khi cầm Đỏ trong nhóm này. Đội truyền thống đạt 31/50 điểm khi đi trước và 16,5/50 khi đi sau.
- 3 Xe đạt 61,5% điểm trước truyền thống nhưng chỉ đạt 53,5% trước 4 Mã. Chưa đủ căn cứ tăng SP Xe hoặc giảm giới hạn quân.
- 13/500 ván kết thúc ngay nước đầu. Trong cả 13 thế, Pháo Đỏ đi từ hàng 3 đến hàng cuối đối phương và chiếu hết. Khi trang bị Khiên, Thành, Rào rồi phát lại cùng nước, Medium bên Đen tìm và thực hiện được hành động hợp lệ ở cả 13 thế. Chỉ phát lại nước đầu và nước đáp, chưa đấu lại toàn bộ với kỹ năng. Bỏ cả hai ván của mỗi cặp có chiếu hết ngay nước đầu, Đỏ vẫn đạt 268/474 điểm (56,5%).
- Ưu tiên kiểm tra lại nhóm truyền thống gặp 4 Pháo với kỹ năng và thế do người chơi chọn trước khi đổi luật hoặc giá. Chưa cần tăng độ sâu bot.

## 3. Kiểm chứng

Đã kiểm đủ 325 cặp đảo màu. Đợt sức mạnh dùng cùng mã băm thế đầu theo seed ở cả ba kèo. Đợt bố trận xoay vị trí và đổi màu, giữ định danh quân. 78 kiểm thử bot liên quan đã đạt, gồm kiểm tra bố trí và phát lại 13 thế trong [BotUpgradeEvaluationTests.cs](../../tests/HeroChess.IntegrationTests/BotUpgradeEvaluationTests.cs).

Dữ liệu gốc lưu local trong [self-play.json](../../output/bot-strength150/self-play.json) và [army-balance.json](../../output/bot-balance500/army-balance.json). Git bỏ qua các tệp kết quả này. Để chạy lại, dùng PowerShell mới từ thư mục gốc đã restore. Các lệnh dưới ghi ra thư mục khác để giữ bằng chứng ban đầu.

```powershell
$env:HERO_CHESS_BOT_EVALUATION="1"
$env:HERO_CHESS_BOT_EVALUATION_REAL_CLOCK="1"
$env:HERO_CHESS_BOT_EVALUATION_SEEDS="25"
$env:HERO_CHESS_BOT_EVALUATION_OUT="$PWD/output/bot-strength150-repeat"
dotnet test tests/HeroChess.IntegrationTests -c Release --no-restore --filter "FullyQualifiedName~Measure_latency_and_paired_self_play"
$env:HERO_CHESS_BOT_EVALUATION_REAL_CLOCK="0"
$env:HERO_CHESS_BOT_EVALUATION_OUT="$PWD/output/bot-balance500-repeat"
dotnet test tests/HeroChess.IntegrationTests -c Release --no-restore --filter "FullyQualifiedName~Measure_army_balance"
```

Đồng hồ thật chịu ảnh hưởng tải máy nên chạy lại có thể cho kết quả khác.

## 4. Đối chứng sau BR-DEP-11 ngày 14/12/2026

Chạy lại riêng 500 trận Medium với cùng 250 cặp đảo màu và giữ trống ô giữa cung khi xếp đội. Đỏ thắng 227, hòa 101, thua 172, đạt 55,5% điểm. Trận ngắn nhất có 3 hành động. Số trận kết thúc ngay nước đầu giảm từ 13/500 xuống 0/500 trong mẫu này.

Mẫu dùng quân cơ bản, không trang bị kỹ năng chỉ huy và giữ giá thử nghiệm Xe 7 SP, Mã 4 SP để so với lần trước. Kết quả chưa bao quát mọi bố trí, giá mới hoặc hành vi cố tình nhường thắng. [Dữ liệu đối chứng lưu local](../../output/bot-dep11-500/army-balance.json).
