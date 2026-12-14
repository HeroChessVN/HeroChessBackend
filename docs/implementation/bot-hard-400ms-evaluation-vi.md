# Đối kháng Hard 200 ms và 400 ms bằng đồng hồ thật

Đã hoàn tất 300 ván local, không có lỗi trong bài chạy. Nâng lên 400 ms giúp hoàn tất thêm vòng tìm kiếm, nhưng lợi thế điểm đối kháng quan sát được còn nhỏ. Khi hai bản đấu trực tiếp, mỗi bên cùng đạt 30/60 điểm.

Hai bản đều dùng tactical-v5, tối đa 256 node, 3 ply, cùng số ứng viên và cùng hàm điểm. Bản 200 ms dùng bounded-v2, bản 400 ms dùng bounded-v3. Medium giữ guarded-v1, 64 node, 100 ms. Đối thủ Hard cũ là tactical-v4/bounded-v1 với 200 ms.

Mỗi cặp dùng 30 thế, mỗi thế hai ván đổi bên, tổng cộng 60 ván. Bộ đo kiểm tra hash bàn xuất phát giống nhau giữa các cấu hình, chuẩn hóa ID quân và giữ seed 0–29. Hai nguồn thế là bàn cơ bản 16–16 và một đội hình 20–20 cố định, được đi ngẫu nhiên hợp lệ 2–11 hành động trước khi bắt đầu đối kháng. Các ván không trang bị Hero Trait hoặc Command Skill. Luật giới hạn 150 hành động rồi hòa.

Tất cả ván trong lượt này dùng TimeProvider.System. Tối đa bốn ván được tính song song trong một process .NET Release. Mỗi implementation được làm nóng trước đối kháng. Mỗi nước được đưa qua bộ luật để kiểm hợp lệ và kiểm node không vượt giới hạn. Đây là kiểm tra engine, không đi qua API, DB hoặc hàng đợi worker.

Các kết quả đối kháng trước đó dùng FrozenClock để so chiến thuật ở cùng trần node. Chúng không đo được ảnh hưởng của mốc 200/400 ms. Vì vậy lượt này chạy lại cả bản 200 ms làm đối chứng, thay vì lấy điểm cũ làm mốc.

Điểm đối kháng bằng (số thắng + 0,5 × số hòa) / số ván. Đây không phải tỷ lệ thắng hoặc Elo.

| Bên được tính điểm | Đối thủ | Thắng | Hòa | Thua | Điểm / 60 | Tỷ lệ điểm |
|---|---|---:|---:|---:|---:|---:|
| Hard mới 200 ms | Medium mới | 25 | 21 | 14 | 35,5 | 59,17% |
| Hard mới 400 ms | Medium mới | 26 | 20 | 14 | 36 | 60,00% |
| Hard mới 200 ms | Hard cũ v4 | 29 | 21 | 10 | 39,5 | 65,83% |
| Hard mới 400 ms | Hard cũ v4 | 31 | 20 | 9 | 41 | 68,33% |
| Hard mới 400 ms | Hard mới 200 ms | 17 | 26 | 17 | 30 | 50,00% |

So với 200 ms, bản 400 ms tăng 0,83 điểm phần trăm trước Medium và 2,50 điểm phần trăm trước Hard cũ. Trước Medium, có 9 thế cải thiện điểm, 10 thế giảm và 11 thế giữ nguyên. Trước Hard cũ, có 12 thế cải thiện, 7 thế giảm và 11 thế giữ nguyên. Lợi ích không đồng đều giữa các thế.

Các số thời gian dưới đây tổng hợp tất cả lượt Choose trong đối kháng, theo profile. Hai bản có thể tạo ra diễn biến và số lượt khác nhau, nên đây không phải phép đo hai cấu hình trên từng vị trí hoàn toàn trùng nhau.

| Chỉ số | Hard mới 200 ms | Hard mới 400 ms |
|---|---:|---:|
| Số lượt tính | 8.912 | 8.975 |
| Trung bình | 162,79 ms | 215,84 ms |
| Trung vị | 200,10 ms | 209,50 ms |
| p95 | 203,51 ms | 400,88 ms |
| Lớn nhất | 264,55 ms | 420,68 ms |
| CompletedDepth = 3 | 10,29% | 24,65% |

Thời gian trung bình tăng khoảng 32,6%, tương đương 53,05 ms mỗi lượt trên bộ đo. Tỷ lệ CompletedDepth = 3 tăng 14,36 điểm phần trăm. Mốc 400 ms là giới hạn mềm, một thao tác kiểm luật đang chạy có thể hoàn tất sau mốc đó.

Tăng thời gian không tăng trần 256 node, độ sâu chính 3 ply hoặc độ rộng nhánh. Phần mở rộng còn giới hạn hai ply và 32 node. Trong code, nếu phần mở rộng dừng khi Tướng vẫn đang bị chiếu, vòng tìm kiếm có thể không được công nhận hoàn tất và engine giữ kết quả vòng trước. Vì vậy thêm thời gian không bảo đảm mọi lượt đều xét sâu hơn hoặc chọn tốt hơn.

Kết quả này cho thấy mức tăng nhỏ trước các đối thủ chung và hòa điểm khi đấu trực tiếp. Chưa có cơ sở từ lượt chạy này để khẳng định 400 ms mạnh hơn ổn định. Kết quả phụ thuộc tải máy, việc cắt giờ, bộ thế và giới hạn của hàm đánh giá. Cần phân biệt các số này với ván có đầy đủ Hero Trait, Command Skill hoặc tải API thực tế.

Cấu hình Hard vẫn giữ 400 ms, 256 node và tối đa 3 ply theo yêu cầu. Không thay đổi thuật toán, kích hoạt mặc định, push code, deploy Azure hoặc sửa DB production trong đợt đo này.

Bằng chứng nằm trong [thư mục kết quả](../../output/bot-hard-400ms-real-clock/). File [self-play.json](../../output/bot-hard-400ms-real-clock/self-play.json) chứa từng ván và số đo từng lượt, [summary.json](../../output/bot-hard-400ms-real-clock/summary.json) chứa bảng tổng hợp, [real-clock-tournament.trx](../../output/bot-hard-400ms-real-clock/real-clock-tournament.trx) ghi kết quả test. Có thể tính lại và kiểm tra bàn xuất phát bằng [summarize.ps1](../../output/bot-hard-400ms-real-clock/summarize.ps1).

Lệnh chạy từ thư mục gốc được lưu dưới đây.

```powershell
$env:HERO_CHESS_BOT_EVALUATION = "1"
$env:HERO_CHESS_BOT_EVALUATION_LATENCY_ONLY = "0"
$env:HERO_CHESS_BOT_EVALUATION_REAL_CLOCK = "1"
$env:HERO_CHESS_BOT_EVALUATION_COMPARE_BUDGETS = "1"
$env:HERO_CHESS_BOT_EVALUATION_PAIR = "hard"
$env:HERO_CHESS_BOT_EVALUATION_SEEDS = "30"
$env:HERO_CHESS_BOT_EVALUATION_OUT = Join-Path (Get-Location) "output/bot-hard-400ms-real-clock"
dotnet test tests/HeroChess.IntegrationTests -c Release --filter FullyQualifiedName~BotUpgradeEvaluationTests
if ($LASTEXITCODE -ne 0) { throw "Tournament failed. Inspect the test log before summarizing." }
& "./output/bot-hard-400ms-real-clock/summarize.ps1"
```
