# Nâng cấp bot server

**Cập nhật 14/12/2026.** Bản này mặc định dùng thuật toán mới cho trận mới chọn Easy, Medium hoặc Hard khi máy chủ không cấu hình danh sách thay thế. Trận đã lưu dùng cấu hình trong snapshot. Các mục bên dưới ghi nhận kết quả từng đợt thử, gồm cả những mục tiêu chưa đạt tại thời điểm đo.

## Mã đã triển khai

- `guided-v1 / bounded-v2` cho Easy, lấy mẫu 50/30/15/5 từ tối đa bốn nước có điểm gần nhau.
- `guarded-v1 / bounded-v2` cho Medium, kiểm tra hai đòn ăn nguy hiểm và một cách ăn lại mỗi đòn.
- `tactical-v5 / bounded-v4` cho Hard mới, tăng dần 1–3 ply, tối đa 256 node và 400 ms mềm. Alpha-beta trên tập chọn lọc, mở rộng trao đổi tối đa hai ply và 32 node phụ trong trần chung. Hard `bounded-v2` đã lưu vẫn giữ 200 ms.
- Hard chấm 12 gốc như Medium trước khi chọn nhánh sâu. Trên bàn có ít nhất 36 quân còn sống, xét sâu ba gốc và tối đa bốn phản ứng. Trên bàn nhỏ hơn dùng bốn gốc và tối đa sáu phản ứng. Mỗi lượt tiếp tục của bot xét tối đa ba ứng viên. Khi bị chiếu, mở danh sách lên 12 cách thoát để tránh kết luận sai từ quá ít cách phòng thủ.
- Kiểm tra trao đổi trực tiếp cho các gốc triển vọng của Hard. Nếu có tổn thất vật chất đã xác nhận, không cho nhánh chọn lọc nâng điểm vượt cận an toàn ấy trừ khi chứng minh được kết quả terminal. Điều chỉnh này được thêm sau khi đối kháng phát hiện bản tìm kiếm sâu ban đầu quá lạc quan. Nó có thể bỏ qua một số kế hoạch hy sinh dài hạn.
- Xen nước có khả năng chiếu với nước ăn trước khi cắt beam. Hình học chỉ dùng xếp hạng, mọi nước được chọn vẫn phải qua Simulate và luật thật.
- Đánh giá pha giá trị class với SP, vị trí, cơ động, an toàn Tướng, trói và chi phí dùng skill. Xếp mục tiêu phòng thủ trước khi mô phỏng. Chống lặp và đảo chiều có xét lịch sử Undo.
- Tái sử dụng danh sách nước hợp lệ và kết quả kiểm tra chiếu của cùng một đối tượng bàn cờ trong một lần chọn nước. Cache không dùng chung giữa trận, không dùng khóa thế lặp rút gọn và hết vòng chọn nước thì được giải phóng.
- Giữ nguyên bộ đọc và thuật toán của profile cũ. Cả ba profile mới đều tải lịch sử. Timer search của worker loại phần đọc snapshot đội hình/lịch sử khỏi thời gian chọn nước.

Code chính nằm ở `HeroChess.Api/Services/BotEngine.Upgraded.cs`. Các bộ kiểm tra nằm trong `BotUpgradeTests.cs`, `BotLevelFlowTests.cs` và `BotUpgradeEvaluationTests.cs`.

## Mặc định cho trận mới từ 14/12/2026

BE local mặc định bật cả ba cấp mới khi client gửi độ khó. Trận cũ tiếp tục dùng cấu hình đã chốt. Các mục nghiệm thu bên dưới ghi kết quả tại thời điểm từng thử nghiệm.

Đo trước khi bật mặc định với API trong tiến trình, PostgreSQL 18 tạm trên máy local, một worker, mỗi mức 20 lệnh Ranked. Hard dùng bounded-v4, tối đa 3 ply, 256 node, 400 ms mềm.

| Trận Hard đồng thời | Ranked p95 lần 1 / lần 2 (ms) | Bot lâu nhất kể cả chờ lần 1 / lần 2 (ms) |
|---:|---:|---:|
| 0 | 51,4 / 19,7 | — |
| 1 | 40,5 / 27,1 | 522 / 362 |
| 2 | 43,2 / 36,3 | 933 / 783 |
| 4 | 30,9 / 63,3 | 1.524 / 2.080 |
| 8 | 64,0 / 101,0 | 3.382 / 3.650 |

[Lần 1 chạy riêng](../../output/bot-load400-default/mixed-load.json), [lần 2 trong bộ test đầy đủ](../../output/bot-load400-default/mixed-load-repeat.json). Cả hai lần đều chọn cùng thuật toán Hard. Thử theo vòng, chờ các bot hoàn tất trước vòng tiếp theo. Chưa xác định sức chứa Azure. Chưa phát hành.

### Kiểm thử sau khi bật mặc định

Bộ luật đạt 476/476, bộ API đạt 413/413 gồm bốn benchmark. Web thử nghiệm đạt 52/52, Admin Web đạt 13/13. Cả hai web build thành công.

[180 trận đổi màu](../../output/bot-load400-default/self-play.json) dùng ngân sách node và đồng hồ mô phỏng. Mỗi kèo có 30 thế, mỗi thế chơi hai màu. Điểm tính theo 1 cho thắng, 0,5 cho hòa.

| Kèo | Thắng | Hòa | Thua | Điểm |
|---|---:|---:|---:|---:|
| Medium gặp Easy | 43 | 11 | 6 | 80,8% |
| Hard mới gặp Medium | 30 | 20 | 10 | 66,7% |
| Hard mới gặp Hard cũ | 38 | 16 | 6 | 76,7% |

[Đo ngưỡng dừng bằng đồng hồ thật](../../output/bot-load400-default/cutoffs.json) trên 80 thế cho thấy Hard bounded-v4 hoàn tất 3 ply ở 79 thế và 2 ply ở một thế. Tỷ lệ này chỉ áp dụng cho mẫu đã đo.

[500 trận kiểm tra bố trận](../../output/bot-load400-default/army-balance.json) có 227 Đỏ thắng, 101 hòa, 172 Đen thắng. Trận ngắn nhất có 3 hành động. Mẫu vẫn dùng Xe 7 SP, Mã 4 SP và không có kỹ năng chỉ huy.

## Ghi đè cấu hình

Có thể chỉ định các cấp dùng thuật toán mới trong `MatchRuntime` rồi khởi động lại API. Ví dụ sau tương đương cấu hình mặc định.

```json
{
  "UpgradedBotDifficulties": ["easy", "medium", "hard"]
}
```

Hoặc đặt biến môi trường `MatchRuntime__UpgradedBotDifficulties__0=hard` để chỉ thử Hard. Giá trị hợp lệ là easy, medium, hard viết thường. Khách phải gửi difficulty trong yêu cầu tạo trận bot. Khách không gửi difficulty vẫn nhận legacy.

Mặc định danh sách trống. Ticket mới ghi profile được chọn tại thời điểm tạo. Khi bật Hard mới, ticket dùng bounded-v4 với 400 ms. Easy và Medium vẫn dùng bounded-v2 với 50/100 ms. Các trận và ticket đã có tiếp tục giữ profile cũ. Không cần migration DB. Nếu ngừng cấp profile mới, xóa danh sách trên rồi restart, vẫn giữ binary đọc được bounded-v2/v3/v4 để hoàn tất trận đã tạo.

## Chạy đánh giá dài

Chạy từ thư mục gốc, sau khi build Release. Bộ đánh giá được báo Skip trong CI thường để không làm tăng mạnh thời gian chạy.

```powershell
$env:HERO_CHESS_BOT_EVALUATION = "1"
$env:HERO_CHESS_BOT_EVALUATION_OUT = Join-Path (Get-Location) "output/bot-upgrade/evaluation"
dotnet test tests/HeroChess.IntegrationTests -c Release --filter FullyQualifiedName~BotUpgradeEvaluationTests
Remove-Item Env:HERO_CHESS_BOT_EVALUATION
Remove-Item Env:HERO_CHESS_BOT_EVALUATION_OUT
```

Đặt `HERO_CHESS_BOT_EVALUATION_PAIR=hard` để chạy riêng hai cặp có Hard. `HERO_CHESS_BOT_EVALUATION_SEEDS` thay số thế mỗi cặp, mặc định 30, mỗi thế hai ván. Các lần chạy ít mẫu chỉ dùng phát hiện lỗi sớm.

Đặt `HERO_CHESS_BOT_EVALUATION_LATENCY_ONLY=1` để chỉ đo latency khi kiểm tra tối ưu giữ nguyên quyết định ở cùng trần node.

Để đo tải hỗn hợp, cũng đặt `HERO_CHESS_TEST_DB` tới PostgreSQL thử nghiệm riêng rồi chạy filter `FullyQualifiedName~Measure_ranked_commands_with_upgraded_bot_load`. Test dùng API in-process và một worker, tạo Ranked cùng 0/1/2/4/8 trận Hard mới. Mỗi mức chạy 20 vòng, ghi `mixed-load.json`.

`latency.json` ghi 50 mẫu sau làm nóng cho mỗi cấp trên ba loại bàn. `self-play.json` ghi tăng dần kết quả ba cặp đối kháng, mỗi cặp 30 thế và hai ván đổi bên điều khiển. Đối kháng dùng đồng hồ cố định để so thuật toán ở cùng trần node, đo latency dùng đồng hồ thật. Phần đối kháng sinh thế xuất phát bằng nước đi hợp lệ trên đội hình 16–16 và 20–20. Đây chưa phải bộ đề chiến thuật do người chơi gán đáp án thủ công.

## Hạn chế nghiệm thu cần theo dõi

Các thế đối kháng chạy tối đa bốn luồng độc lập, mỗi luồng dùng engine và bàn riêng. Đo latency thực hiện tuần tự trước phần đối kháng.

Tìm kiếm vẫn chọn lọc nên có thể bỏ sót phản ứng ngoài beam. Các trọng số mới chưa phải Elo được hiệu chuẩn. Giới hạn milliseconds là mốc dừng mềm, thao tác sinh nước, kiểm luật hoặc chấm điểm đang chạy có thể vượt mốc đó.

Không tự bật trên production trước khi kiểm tra kết quả đối kháng và tải Ranked cùng bot. Cần đo tải hỗn hợp trên môi trường tương đương Azure, các con số local không cho biết sức chứa server. Lam Sơn và replay tiếp tục dùng thuật toán hiện hành.

## Kết quả kiểm tra local trước đây với bounded-v2

Các số liệu đối kháng và latency dưới đây được đo ở Hard bounded-v2, ngân sách 200 ms. Chưa dùng chúng để kết luận chất lượng hay độ trễ của Hard bounded-v3 400 ms. Thay đổi lần này chỉ tăng thời gian mềm của Hard mới, giữ 256 node, tối đa 3 ply và toàn bộ thông số Easy/Medium.

Toàn solution qua 869 test, không có ca thất bại. Hai bài đánh giá dài được báo Skip trong lượt hồi quy và đã chạy riêng. Bằng chứng hồi quy sau tối ưu cache ở `output/bot-upgrade/cached/`.

| Cặp đối kháng | Ván | Điểm của bên đứng trước | Tỷ lệ điểm |
|---|---:|---:|---:|
| Medium mới – Easy mới | 60 | 50,5 | 84,2% |
| Hard mới – Medium mới | 60 | 35,5 | 59,2% |
| Hard mới – Hard v4 | 60 | 43 | 71,7% |

Mỗi cặp dùng 30 thế và hai ván đổi bên. Đây là điểm đối kháng trên thế sinh tự động, hòa tính nửa điểm. Không quy đổi thành Elo hoặc tỷ lệ thắng. Medium–Easy ở `output/bot-upgrade/acceptance/self-play.json`; hai cặp Hard ở `output/bot-upgrade/hard-acceptance/self-play.json`. Hard thắng/hòa/thua lần lượt 28/15/17 trước Medium và 32/22/6 trước v4.

Sau tối ưu cache, 24 ván đối chứng dùng cùng seed có kết quả và số hành động trùng khớp trước tối ưu. Bằng chứng ở `output/bot-upgrade/cached-validation/equivalence.json`. Cache chỉ tái dùng phép tính trên cùng đối tượng bàn trong một lần chọn nước.

| Bàn benchmark | Easy p95 (ms) | Medium p95 (ms) | Hard p95 (ms) | Hard hoàn tất ít nhất 2 ply |
|---|---:|---:|---:|---:|
| Trao đổi quân | 12,7 | 13,1 | 9,3 | 50/50 |
| Khai cuộc 16–16 | 52,4 | 78,2 | 204,9 | 46/50 |
| Đội hình 20–20 cố định | 44,6 | 75,3 | 202,7 | 42/50 |

Mỗi ô dùng 50 mẫu sau làm nóng, một process trên máy local. Bàn 20–20 là một đội hình cố định, không đại diện mọi tổ hợp quân. Chi tiết ở `output/bot-upgrade/cached-validation/latency.json`.

**Cổng phát hành còn chưa đạt** — Hard đạt 59,2% trước Medium, thấp hơn mục tiêu 60%. Tỷ lệ hoàn tất ít nhất 2 ply trên bàn 20–20 là 84%, thấp hơn mục tiêu 90%. Vì vậy danh sách `UpgradedBotDifficulties` mặc định vẫn trống. Mã mới dùng để thử nghiệm có kiểm soát, chưa bật mặc định hoặc deploy production. Cần đối chiếu thêm trên môi trường tương đương Azure trước khi phát hành.

Smoke tải hỗn hợp đã qua, một worker và 20 lệnh Ranked mỗi mức tải.

| Trận bot | Ranked p95 (ms) | Thời gian chờ hoàn tất nước bot lớn nhất (ms) |
|---|---:|---:|
| 0 | 72,4 | — |
| 1 | 60,7 | 377,3 |
| 2 | 47,6 | 529,2 |
| 4 | 70,5 | 1.010,4 |
| 8 | 47,2 | 1.892,3 |

Thời gian hoàn tất bot gồm cả hàng đợi và ghi trận. Đây là tải theo vòng, đợi nhóm bot xong trước vòng tiếp theo. Harness tạo lại ván bot đã kết thúc và chọn skill hợp lệ khi người chơi không còn nước thường. Có ảnh hưởng JIT và làm nóng nên không kết luận Ranked nhanh hơn khi thêm bot hoặc suy ra số người chơi tối đa. Bằng chứng ở `output/bot-upgrade/cached-validation/mixed-load.json` và `mixed-final.trx`.

## Kiểm tra Hard bounded-v3 400 ms

Đã qua 75 test liên quan và một lượt benchmark latency riêng. Test đồng hồ giả tại 300 ms xác nhận bounded-v2 dừng còn bounded-v3 tiếp tục tìm kiếm. Kiểm tra giới hạn 256 node, tối đa 3 ply, đọc lại profile cũ và thông số Easy/Medium đều qua.

| Bàn | Hard p95 (ms), 50 mẫu | Độ sâu chính hoàn tất |
|---|---:|---|
| Trao đổi quân | 7,3 | 2 ply ở 50/50 mẫu |
| Khai cuộc 16–16 | 239,4 | 3 ply ở 50/50 mẫu |
| Đội hình 20–20 cố định | 107,7 | 2 ply ở 50/50 mẫu |

400 ms là mốc dừng mềm, bot có thể hoàn tất sớm hoặc dừng vì trần node/phần mở rộng. Không bảo đảm mọi thế đều đạt 3 ply. Các kết quả đối kháng ở phần trên dùng đồng hồ đóng băng, chỉ so theo trần node. Bằng chứng lần đổi ngân sách ở `output/bot-hard-400ms/`.

Đã chạy lại 300 ván bằng đồng hồ thật, có đối chứng Hard 200 ms và cặp đấu trực tiếp 400–200 ms. Hard 400 ms đạt 60,0% điểm trước Medium, 68,3% trước Hard cũ và 50,0% trước Hard 200 ms. Mức tăng so với bản 200 ms lần lượt là 0,83 và 2,50 điểm phần trăm trước hai đối thủ chung. Thời gian Choose trung bình tăng khoảng 32,6%. Xem [báo cáo đối kháng 400 ms](bot-hard-400ms-evaluation-vi.md) để đọc phương pháp, kết quả và giới hạn. Chưa đo lại tải API hỗn hợp cho profile 400 ms. Chưa bật mặc định hoặc deploy.

## Đánh giá Hard ngày 14/12/2026 · bounded-v4

Cả hai bản dùng 256 node, 400 ms mềm và tối đa 3 ply chính. Bản mới giới hạn tìm kiếm ăn tiếp ở 12 node trong vòng 2 ply và 32 node cộng dồn trong vòng 3 ply. Khi hết phần tìm kiếm ăn thêm, bot có thể dùng điểm thế hiện tại nếu Tướng an toàn. Nếu bị chiếu, bot xét riêng tối đa hai lượt giải chiếu bổ sung trong ngân sách chung. Nếu chưa giải quyết được, bot bỏ vòng đang xét và giữ kết quả vòng đã hoàn thành. Có ghi nguyên nhân dừng và số node mở rộng.

| Phép đo bằng đồng hồ thật | bounded-v3 | bounded-v4 |
|---|---:|---:|
| Đạt 3 ply trên cùng 80 thế | 37/80 (46,25%) | 76/80 (95%) |
| Thời gian trung bình trên 80 thế | 137,88 ms | 186,35 ms |
| Số node trung bình trên 80 thế | 73,80 | 100,65 |
| Đạt 3 ply trong 12 ván | 153/558 (27,42%) | 320/559 (57,25%) |
| Thời gian trung bình trong ván | 208,58 ms | 287,65 ms |
| Phân vị 95 trong ván | 402,24 ms | 404,33 ms |

80 thế dùng quân cơ bản, 16 hoặc 20 quân mỗi bên, sau 2–11 nước ngẫu nhiên hợp lệ. 43 lượt dừng sớm của v3 gồm 17 lượt chạm độ sâu giải chiếu, 11 lượt hết node giải chiếu, 13 lượt hết node mở rộng và 2 lượt hết thời gian. V4 còn 3 lượt hết giờ và 1 lượt chạm độ sâu giải chiếu.

Trong 6 cặp đảo màu, v4 thắng 5, hòa 4, thua 3, đạt 7/12 điểm. Mẫu nhỏ, chưa kiểm tra đầy đủ đặc tính và kỹ năng. Các ván đi theo những nhánh khác nhau và chạy song song tối đa bốn ván. Kết quả 95% chỉ áp dụng cho tập 80 thế. Thời gian trung bình trong ván tăng gần 38%. Giữ ở chế độ thử nghiệm, ưu tiên giảm thời gian mỗi lượt rồi đo lại đối kháng và tải hỗn hợp.

76 kiểm thử bot đã đạt, gồm hồi quy khi chạm giới hạn ăn tiếp. Chạy lại phép đo trong một cửa sổ PowerShell mới ở thư mục repo sau khi restore dự án.

```powershell
$env:HERO_CHESS_BOT_EVALUATION="1"
$env:HERO_CHESS_BOT_EVALUATION_REAL_CLOCK="1"
$env:HERO_CHESS_BOT_EVALUATION_OUT="$PWD/output/bot-cutoffs"
$env:HERO_CHESS_BOT_EVALUATION_COMPARE_SEARCH="1"
$env:HERO_CHESS_BOT_EVALUATION_SEEDS="6"
dotnet test tests/HeroChess.IntegrationTests -c Release --no-restore --filter "FullyQualifiedName~Measure_hard_cutoffs|FullyQualifiedName~Measure_latency_and_paired_self_play"
```

Kết quả nằm trong `output/bot-cutoffs/cutoffs.json` và `output/bot-cutoffs/self-play.json`. Thời gian và kết quả có thể thay đổi theo tải máy.
