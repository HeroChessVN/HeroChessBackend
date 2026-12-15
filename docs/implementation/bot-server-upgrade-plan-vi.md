# HeroChess | Kế hoạch nâng cấp bot trên server

**Trạng thái** — Đã triển khai profile thử nghiệm và các bộ kiểm tra. Theo dõi kết quả, giới hạn và cách bật trong [báo cáo triển khai](bot-upgrade-status-vi.md). Mốc đối chiếu BE `99b3a2e`. Các trọng số và ngưỡng dưới đây là mục tiêu thử nghiệm. Chỉ bật mặc định sau khi có số đo đạt yêu cầu.

## 1. Kết quả người chơi cần cảm nhận

| Cấp | Khi bàn cờ yên | Khi có giao tranh | Cách chọn nước mới |
|---|---|---|---|
| Easy | Đi đa dạng, biết đưa quân ra khỏi góc | Nhận ra cơ hội rõ ràng, đôi khi bỏ sót đòn phối hợp | Lấy mẫu có trọng số trong nhóm nước hợp lý sau mô phỏng nông |
| Medium | Phát triển quân, mở đường, hạn chế đi lui tới | Tránh mất Xe chỉ để ăn Tốt, biết bảo vệ quân có giá trị | Chấm một lượt đi và kiểm tra ngắn nguy cơ bị ăn lại |
| Hard | Cải thiện thế trận, tính được nước chuẩn bị | Xét phản công, chuỗi đổi quân, đòn phối hợp và kỹ năng của cả hai bên | Minimax chọn lọc, tăng dần độ sâu, cắt alpha-beta, tìm tiếp các trao đổi chưa rõ kết quả |

Một ply là hành động của một bên. Ví dụ Hard đi A, người chơi đáp B, Hard đi C là 3 ply. Muốn chọn A vì có thể ăn quân ở C, bot phải so cả các phản ứng khác B. Nếu một phản ứng đủ mạnh làm hỏng kế hoạch, điểm A phải giảm. Bot chỉ xét tập ứng viên trong ngân sách nên vẫn có thể bỏ sót.

**Phạm vi** — Chỉ backend và test. Server chọn hành động rồi kiểm luật khi ghi trận. Giữ tên easy/medium/hard, JSON action, luật Army v2, Elo, phần thưởng, Unity, Admin và DB hiện tại. Không thay thuật toán dự báo Lam Sơn hay chấm replay trong đợt này. Không thêm dịch vụ, mô hình học máy hoặc thư viện mới.

## 2. Đọc trước khi sửa

Đường dẫn dưới đây tính từ `HeroChess.Api/Services/`, trừ khi ghi khác.

| Điểm vào | Điều cần kiểm tra |
|---|---|
| MatchmakingService.cs → BotConfiguration.ForRequest | Chọn phiên bản khi tạo yêu cầu. Truy lần nữa tới dữ liệu participant đã lưu và kiểm cả ticket tạo trước lúc đổi bản. |
| BotConfiguration.cs → Read, Limits, Client | Read hiện dựa vào ForRequest. Đổi default có thể làm mất khả năng đọc bản cũ. Limits hiện chỉ căn cứ difficulty. |
| BotTurnScheduler.cs | Kiểm trận, phiên bản bàn, bên đi, deadline và ForecastReview. Nạp snapshot luật, đội hình, lịch sử rồi gọi Choose → Commit. Giữ nguyên kiểm tra xung đột lúc ghi. |
| BotEngine.cs → Choose, Simulate, Evaluate, ExchangeLoss | Clone, che bẫy ẩn, sinh nước, áp dụng move/hero_active/team_skill, chạy MatchTurnRules.AfterAction. Dùng lại luồng này. |
| BotEngine.Positional.cs → SearchPosition, PositionCandidates, PositionSkills, PositionScore, RepeatCost | Hard v4 và Forecast dùng chung logic. Kiểm tra cả BotEngine.Replay.cs trước khi thay helper. |
| BotSearchHistory.cs | Đọc tối đa 16 bản ghi, lấy tối đa 8 thế trên nhánh Undo đang dùng. Không đọc DB trong cây tìm kiếm. |
| BotWorkQueue.cs, BotTelemetry.cs, BotObservability.cs | Tách chi phí chờ hàng đợi, đọc dữ liệu, chọn nước và ghi kết quả. Search của scheduler hiện bao gồm cả một phần tải dữ liệu. |

### Mốc hiện tại

| Cấp | Strategy | Depth / width / nodes / ms mềm | Điểm yếu cần tái hiện |
|---|---|---|---|
| Easy | tactical-v1 | 0 / 16 / 32 / 50 | Bốc theo hash matchId, version, strategy từ nước thường và skill đã thử. Nước thường không được chấm. Width 16 không giới hạn tổng số nước thường ở đây. |
| Medium | tactical-v1 | 1 / 12 / 64 / 100 | Evaluate dùng giá trị quân theo hệ và Trait, Tốt tiến và chiếu. Chưa trừ nguy cơ ăn lại ở profile này. Candidates có thể bổ sung tới 8 skill ngoài nước thường. |
| Hard | tactical-v4 | 2 / 8 / 256 / 200 | Xét sâu tối đa 4 gốc tốt nhất, 2 phản ứng mỗi gốc. Đòn ăn quân được ước lượng riêng qua ExchangeLoss. Đợt xét sâu lọc nước ăn khỏi danh sách phản ứng thường. |

Theo [benchmark Army v2](army-v2-verification.md), thế 20–20 có p95 Easy 2,7 ms, Medium 68,6 ms, Hard 207,2 ms. Có mẫu Hard chỉ xong 1 ply. Mỗi cấp chỉ 5 mẫu/thế, chạy tuần tự trên máy local. Đo lại trước khi kết luận. Ưu tiên chất lượng trong cùng ngân sách, chưa tăng thời gian chờ của người chơi.

## 3. Quy ước chung cho các model

1. Mỗi quyết định dùng trạng thái đã Prepare trên bản sao, cùng ruleset và đội hình đóng băng của trận. Loại thông tin đối phương bị ẩn trước khi xếp nước, chấm điểm và so lịch sử. Không xóa Cọc công khai. Hai bàn chỉ khác bẫy ẩn phải cho cùng quyết định với cùng seed và đồng hồ thử nghiệm.
2. Tìm trước một hành động hợp lệ dự phòng. Nếu không có nước thường, kiểm tra FindLegalSkillAction. Phân biệt hết giờ, không còn hành động và yêu cầu bị hủy. CancellationToken phải dừng ngay tại điểm kiểm tra, không commit fallback khi hủy.
3. Một node mới là một lần thử Simulate, kể cả skill bị từ chối, phản ứng và ăn lại. Kiểm trước khi gọi, không vượt trần node. Ghi riêng chi phí sinh nước, tìm fallback, chấm tĩnh và truy vấn. Kiểm thời gian cả khi duyệt mục tiêu skill. Không dùng thời gian mềm làm bảo đảm tuyệt đối.
4. Tính điểm từ phía bot gốc. Thắng +1.000.000, thua −1.000.000, hòa 0 theo Result thật. Không cộng điểm vị trí, phạt lặp hoặc giá skill vào kết quả đã kết thúc. Điểm chưa kết thúc phải nằm trong ±100.000. Không tự kết luận hòa khi lặp hoặc chiếu hết khi hết danh sách chọn lọc.
5. Ưu tiên quyết định ổn định. Sắp hòa điểm theo loại hành động, tọa độ, slot và định danh ổn định. Chỉ Easy bốc có seed. Test cố định đồng hồ và ID. Khi chạy thật, số vòng hoàn thành có thể khác theo tải.
6. Dùng helper hiện có nếu giữ được hành vi cũ. Không đổi ý nghĩa hàm dùng chung một cách âm thầm. Tách logic mới ở mức hàm hoặc partial khi cần. Không nhân bản luật di chuyển, tính cooldown hay xử lý kết quả.

## 4. Giao việc và thứ tự ghép

| Mã | Model phụ trách | Phụ thuộc | Phạm vi chính và kết quả bàn giao |
|---|---|---|---|
| B0 | Đo lường | — | Khóa test cũ theo đúng profile, bổ sung bộ thế và kết quả gốc. |
| B1 | Tích hợp | B0 | Sở hữu BotConfiguration, Choose, scheduler, matchmaking, lịch sử và kiểm tra ngân sách. Mặc định vẫn dùng bản cũ. |
| B2 | Đánh giá thế cờ | B1 | Bộ xếp ứng viên, điểm tĩnh, kỹ năng và lặp cho bản mới, kèm test đối xứng hai màu. |
| B3 | Easy | B2 | Hàm chọn Easy và test riêng. |
| B4 | Medium | B2 | Hàm chọn Medium, kiểm tra ăn lại và test riêng. |
| B5 | Hard | B2 | Tìm kiếm nhiều vòng và test riêng. Không cần chờ B4 nếu dùng chung hợp đồng điểm của B2. |
| B6 | Kiểm chứng và phát hành | B3–B5 | So sánh chất lượng, tải hỗn hợp, hồi quy và quyết định bật từng cấp. |

B3–B5 có thể làm song song sau khi B2 chốt chữ ký. Chỉ B1 sửa điểm điều phối chung, ghép từng hàm đã có test vào Choose. Không để nhánh mới trả placeholder. Mỗi model đọc mục 2–3, phần việc của mình và mục 10. Mỗi PR ghi file đã sửa, lệnh chạy, kết quả, điểm chưa đạt và commit dùng làm mốc. Không deploy khi chỉ hoàn tất một PR thuật toán.

## 5. B0–B1 | Đóng băng hành vi và ngân sách

- Chạy bộ test hiện có ở Release. Lưu JSON benchmark ngoài source. Tạo fixture cố định cho hai màu, lưu action, kết quả, node, độ sâu, trạng thái hết ngân sách và hash snapshot trước/sau. Tách dữ liệu chỉnh trọng số khỏi dữ liệu nghiệm thu theo thế gốc, kể cả bản lật màu.
- Giữ `capture_sp_v1`, tactical-v1 cho cả ba cấp và tactical-v2/v3/v4 của Hard với bounded-v1 như hiện hành. Đọc JSON legacy đúng định dạng cũ. Từ chối tổ hợp lạ. Test round-trip Read → Client và chạy tiếp trận cũ sau restart.
- Dùng `guided-v1` (Easy), `guarded-v1` (Medium), `tactical-v5` (Hard). Easy/Medium dùng `bounded-v2`, Hard mới dùng `bounded-v3` với 400 ms, 256 node và tối đa 3 ply. Hard `bounded-v2` đã lưu vẫn giữ 200 ms. Ánh xạ tường minh theo bộ difficulty, strategy, profile. Giữ rules-v1 nếu luật không đổi. Tách danh sách bản có thể đọc khỏi phiên bản mặc định cho trận mới. Không tự chuyển phiên bản trận đang chơi.
- Scheduler hiện gọi ForRequest("bot", "medium") cho legacy có trait. Ghim đường này vào Medium cũ. Mở rộng điều kiện tải history đang chỉ nhận PositionalStrategy cho ba profile mới. Đo thêm chi phí DB, nếu quá cao thì thí nghiệm Easy không đọc lịch sử và báo đánh đổi trước khi bật.
- Kiểm tra test `Hard_avoids_the_poisoned_capture_that_medium_takes` và `Legacy_and_invalid_config_are_not_silently_relabelled`. Dùng profile cũ rõ ràng cho kỳ vọng cũ, thêm test độc lập cho default mới. Không xóa assertion chỉ để test xanh.

| Profile thử | Số gốc tối đa | Độ sâu chính | Trần node | Thời gian mềm |
|---|---:|---:|---:|---:|
| Easy | 8 | 1 | 32 | 50 ms |
| Medium | 12 | 1 + kiểm tra trao đổi cục bộ | 64 | 100 ms |
| Hard | 12 sau khi đối kháng phát hiện beam 8 bỏ sót lựa chọn Medium tìm được | 1 → 2 → 3 khi đủ tài nguyên | 256 | 400 ms |

Width tính trên hành động hợp lệ khác nhau. Node tính cả lần thử sai. CompletedDepth báo vòng chính hoàn tất, không tính các lượt ăn lại bổ sung. Dùng đồng hồ giả ép hết ngân sách trước gốc đầu, giữa hai gốc, trong phản ứng và trong nhánh ăn lại. Fallback chưa chấm báo depth 0.

## 6. B2 | Chất lượng ứng viên và hàm điểm

### 6.1. Chọn đúng nước trước khi tìm sâu

Sinh nước thường hợp lệ một lần cho mỗi trạng thái khi có thể, tận dụng replies từ Simulate. Xếp trước nước kết thúc có lợi đã xác nhận, thoát chiếu, ăn quân có lợi, cứu quân đang bị đe dọa và chiếu có căn cứ. Không mô phỏng toàn bộ 90 ô đặt công trình chỉ để xếp thứ tự.

Với 8 chỗ, thử 2 nước chiến thuật, 2 nước phòng thủ, 2 nước phát triển từ các quân khác nhau và tối đa 2 skill có mục tiêu. Chỗ trống chuyển sang nhóm còn lại. Khi đang bị chiếu ưu tiên mọi cách thoát hợp lệ trong ngân sách, kể cả skill ngoài hạn mức thông thường. Loại trùng theo hành động thực tế. Không để ba đích của cùng một Xe chiếm hết danh sách khi còn lựa chọn ngang giá.

### 6.2. Điểm tĩnh thử nghiệm

Tính cho mỗi bên rồi lấy điểm bot trừ điểm đối thủ. Thử từng thay đổi riêng để biết yếu tố nào hữu ích.

| Thành phần | Giá trị khởi đầu | Mục đích |
|---|---|---|
| Quân còn sống | Giá trị hệ quân + một khoản thưởng theo Trait | Dùng chung cho bot, Lam Sơn và phân tích replay. Đổi SP trong catalog không đổi giá trị chiến thuật. |
| Giá trị class | Xe 900, Pháo 450, Mã 400, Tượng 200, Sĩ 200, Tốt 100. Tướng 10.000, thắng thua theo Result | Điểm nội bộ để thử nghiệm, không đổi giá SP trong DB. Kiểm riêng hero có trait mạnh. |
| Vị trí | Dựa vào PositionValue, chặn tổng mỗi bên trong ±60 | Mở đường cho Xe, phát triển Mã, đưa Tốt qua sông. Tránh thưởng hai lần cùng một bước tiến. |
| Cơ động | +1 mỗi 2 nước hợp lệ, tối đa 20 | Phân biệt quân bị kẹt với quân có nhiều lựa chọn. Dùng lại danh sách đã sinh. |
| An toàn Tướng | −35 nếu đang bị chiếu, +2 mỗi ô thoát an toàn, tối đa +8 | Kiểm cả đường thoát bị cản. Chiếu chưa đồng nghĩa thắng. |
| Hiệu ứng | Khởi đầu bằng mức phạt trói của PositionScore, tối đa 20 mỗi quân | Tính theo thời hạn thật. Không tự gán điểm chỉ vì skill đã bật. |

Phạt ở cạnh đi, không cộng vào giá trị quân. Thử giữ chi phí team skill 18, hero active 8. Lặp thế trong 8 snapshot phạt 16 mỗi lần, tối đa 48 như v4. Thử thêm phạt 12 khi chính quân vừa đi quay về ô cũ ở lượt kế của nó, không cộng dồn với phạt lặp mà lấy mức lớn hơn. Bỏ phạt đảo chiều khi cứu quân, thoát chiếu, ăn có lợi hoặc bị bắt buộc. So nhánh giả lập và lịch sử thật, tránh đếm trùng snapshot gốc. Không dùng PositionKey rút gọn để cache kết quả tìm kiếm.

### 6.3. Kỹ năng phải giải quyết được tình huống

| Kỹ năng | Dấu hiệu nên xét | Kiểm sau mô phỏng |
|---|---|---|
| Khiên | Quân đang có nguy cơ mất hoặc cần giữ để chặn chiếu | Đòn ăn có thực sự bị ngăn, còn cách cứu tốt hơn không? |
| Thành, Rào | Ô nằm trên đường tấn công hoặc chặn lối vào quan trọng | Sinh lại đòn ăn và đường thoát. Kiểm trường hợp vô tình tạo ngòi cho Pháo hoặc chặn Xe nhà. |
| Cọc, bẫy sông | Có đường vượt sông đối phương đang dùng | Phân biệt vật cản công khai và bẫy ẩn. Không cho bên phản ứng biết bẫy kín qua xếp hạng. |
| Rally | Có Tốt hưởng lợi thật | So độ cơ động, khả năng tiến và nguy cơ mất Tốt trước/sau. |
| Hero active | Cứu Tướng, thoát kẹt, ăn quân hoặc tạo đòn phối hợp | Dùng HeroCandidates và ApplyHeroSkill, kiểm cooldown, hiệu ứng và quyền đi tiếp theo state. |

Kiểm danh sách ImplementationKey thực tế trước khi hứa bot sử dụng một skill. SkillCandidates hiện chỉ liệt kê Khiên, Thành, Rào, Trap và Rally cho team skill. Không tự thêm Lam Sơn vào cây tìm kiếm hay gọi Forecast từ Choose. Với kỹ năng chỉ có lợi ở lượt sau, dùng test có thế đối chứng khi không bật. So với nước thường tốt nhất, không thưởng theo tên skill.

## 7. B3 | Easy biết chơi nhưng vẫn dễ thắng

1. Lấy tối đa 8 ứng viên đa dạng. Dùng điểm vật chất, vị trí đơn giản và nguy cơ bị ăn ngay từ replies. Không sinh cây phản công.
2. Nếu đã thấy nước thắng ngay, chọn nó. Bỏ nước thua ngay nếu có lựa chọn khác. Trong thế yên loại skill không tạo lợi ích khi có nước thường an toàn. Luôn giữ cách cứu duy nhất.
3. Trừ một nửa giá trị quân lớn nhất có thể bị ăn ngay làm ước lượng rủi ro. Giữ tối đa 4 nước cách nước tốt nhất không quá 150 điểm. Bốc theo trọng số 50/30/15/5 theo thứ hạng, chuẩn hóa theo số nước còn lại. Dùng lại hash matchId, version, strategy.
4. Test cùng seed ra cùng nước, nhiều seed tạo ít nhất hai lựa chọn trên thế ngang nhau, không chọn nước thua ngay đã phát hiện. Kiểm riêng thế có duy nhất một skill hợp lệ. Nếu quá mạnh, chỉnh độ rộng vùng lấy mẫu trước khi thay điểm.

## 8. B4 | Medium biết tính thiệt hơn

1. Chấm tối đa 12 gốc theo B2. Ưu tiên hoàn tất lượt chấm nông trước khi dùng node còn lại kiểm tra đổi quân. Mỗi gốc có ước lượng rủi ro từ replies.
2. Với tối đa 4 gốc triển vọng, thử tối đa 2 đòn ăn nguy hiểm nhất của đối phương và 1 cách ăn lại hợp lệ cho mỗi đòn. Ưu tiên đòn ăn quân vừa đi và đòn ăn quân giá trị cao ở chỗ khác. Dùng Simulate để xử lý Khiên, trói và cản đường.
3. Điểm cuối = điểm nông − tổn thất ròng lớn nhất còn lại sau khi mình đáp trả. Với mỗi đòn, lấy giá trị quân mình mất trừ giá trị thu hồi được, chặn dưới ở 0. Lấy mức lớn nhất giữa các đòn, kể cả ước lượng bảo thủ cho đòn chưa thử. Thay ước lượng cũ khi đã có kết quả, không trừ hai lần. Kết quả kết thúc thật được xét trước phép tính vật chất.
4. Ví dụ đơn giản theo thang class, Xe ăn Tốt được 100 nhưng bị Xe địch ăn lại mất 900, không thể bắt lại thì lỗ 800. Nếu mình bắt lại được Xe địch, phần mất ròng của lượt phản công bằng 0. Với Hero có Trait, dùng cả phần thưởng của quân bị ăn khi tính chênh lệch.
5. Test bỏ mồi Tốt có bảo vệ, nhận đổi quân có lời, phát triển khi yên, không tự chặn đường thoát và tránh đảo Xe khi có lựa chọn tương đương. Khi cắt giữa lượt kiểm tra, dùng bảng điểm nông có phạt rủi ro nhất quán.

## 9. B5 | Hard tính được nước chuẩn bị

1. **Vòng 1** — Chấm tối đa 12 gốc, giữ đánh giá an toàn khi hết giờ tương tự Medium. Không dùng toàn bộ ngân sách để xét ăn lại ở gốc đầu tiên. Khi đi sâu, trừ chi phí hành động và lặp của bot, cộng chi phí tương ứng của đối thủ đúng một lần mỗi cạnh. Nếu lá có Result, dùng thẳng điểm kết thúc.
2. **Vòng 2** — Giữ tối đa 4 gốc, xét tối đa 6 phản ứng mỗi gốc, gồm cả nước ăn, phản chiếu, cứu quân và skill nếu hợp lệ. Bàn có ít nhất 36 quân dùng 3 gốc và 4 phản ứng. Lấy điểm thấp nhất mà đối thủ có thể ép cho từng gốc, rồi chọn gốc có điểm cao nhất. Không trừ ExchangeLoss lần nữa vào đòn đã mô phỏng. Các lần đối kháng cho thấy cần giữ cận an toàn từ tổn thất trực tiếp đã kiểm tra khi beam bỏ sót đòn ăn, chi tiết trong báo cáo triển khai.
3. **Vòng 3** — Khi còn ngân sách, dùng cùng tập gốc và phản ứng, xét thêm tối đa 3 cách tiếp tục của bot trên mỗi nhánh. Khi bị chiếu, mở beam lên 12 cách thoát. Ưu tiên nước tốt nhất của vòng trước. Tính MAX/MIN theo SideToMove thật. Alpha-beta dừng nhánh khi đã đủ chứng minh nhánh không thể cải thiện lựa chọn. Không dùng điểm cận như điểm chính xác để phá hòa.
4. **Ổn định trao đổi (quiescence)** — Ở lá còn đòn ăn đáng kể, thử tối đa 2 đòn ăn mỗi bước, tối đa 2 ply bổ sung và tổng 32 node trong trần 256. Chỉ dùng điểm đứng yên khi không bị chiếu. Nếu bị chiếu, xét cả né, chặn hoặc dùng skill. Nếu chưa đủ tài nguyên để đánh giá an toàn, trả về vòng hoàn chỉnh trước. Không tính phần mở rộng vào CompletedDepth.
5. **Quản lý dừng** — Giữ kết quả sau mỗi vòng hoàn tất, kể cả nhánh đã cắt hợp lệ bằng alpha-beta. Không thay bằng kết quả vòng dở. Nếu vòng 1 dở, chọn tốt nhất đã xác thực hoặc fallback và báo depth 0. Nếu danh sách chọn lọc rỗng, kiểm phương án hợp lệ khác trước khi trả về điểm tĩnh. Không tự tạo Result.
6. **Tối ưu sau đo** — Tránh sinh lại cùng danh sách nước đối thủ cho PositionMoves và PositionSkills. Đo chi phí Clone, JSON, sinh target và GenerateLegalActions trước khi tối ưu tiếp. Chỉ cân nhắc bảng chuyển vị khi có số đo trùng thế và khóa đầy đủ luật, lượt, cooldown, hiệu ứng, lịch sử, thông tin quan sát. Chưa đưa vào đợt đầu.

Test bắt buộc có một thế A–B–C thu lợi, một thế gần giống nhưng B khác làm A thất bại, một đòn chiếu bằng skill, một chuỗi đổi quân vượt chân trời 2 ply và thế bị ép lùi. So với minimax vét cạn trên cây nhỏ cùng tập ứng viên khi tắt mở rộng, xác nhận cắt nhánh không đổi nước tối ưu. Không cam kết mọi bàn 20–20 đều đạt 3 ply.

## 10. B6 | Nghiệm thu và phát hành

### Ma trận kiểm thử

| Nhóm | Phép kiểm và điều kiện |
|---|---|
| Luật | 6–6, 6–20, 20–6, 20–20, thiếu class, nhiều quân cùng class, Tướng bị chiếu, chỉ còn skill, lượt sát giới hạn ruleset. 100% action trả ra qua luật thật, không sửa snapshot gốc. |
| Chất lượng | Tối thiểu 24 thế gốc chia đều 4 nhóm khai cuộc, đổi quân, kỹ năng, tàn cuộc. Thử cả hai màu. Giữ riêng ít nhất 8 thế để nghiệm thu. Đặt trước tập kết quả chấp nhận hoặc hành vi cấm, không ép một tọa độ khi có nhiều đáp án. |
| Lặp và skill | Tái hiện Xe đảo chiều dù người chơi đi quân khác, Khiên vào Xe an toàn, Thành giữa bàn không chặn gì. Có thế đối chứng buộc lùi, cần Khiên và cần Thành. Medium và Hard phải qua cả hai chiều của từng cặp. |
| Tích hợp | Undo, hủy job, version cũ, quá hạn, ForecastReview, worker chạy trùng, restart và profile cũ. Không commit hai lần, không đổi trạng thái trận đã kết thúc, không lộ thông tin ẩn. |
| Hồi quy | Chạy BotDifficultyTests, BotPositionalTests, AsymmetricBotTests, BotLevelFlowTests, BotUndoFlowTests, BotQueueTests, BotWorkerCapacityTests, Forecast*, Replay* và toàn solution. Báo riêng test bị skip cùng lý do. |

### Đo lực chơi và độ trễ

- So Medium mới với Easy mới, Hard mới với Medium mới, Hard mới với Hard v4. Chạy mỗi cặp ít nhất 30 thế khởi đầu độc lập, mỗi thế 2 ván đổi màu và giữ cùng đội hình theo màu. Dùng seed cố định, cả đội hình giống và khác nhau. Không tính hai lần một thế chỉ vì lật màu. Chạy ngoài CI nhanh.
- Điểm đối kháng = (thắng + 0,5 × hòa) / tổng ván hợp lệ. Mục tiêu thử nghiệm ≥ 60% cho cấp trên so với cấp dưới, ≥ 55% cho Hard mới so với v4. Ghi thắng/hòa/thua, lỗi, hết giờ và kết quả theo cặp đổi màu. Nếu kết quả sát ngưỡng hoặc khác biệt không rõ, tăng mẫu trước khi kết luận. Không quy đổi thành Elo. Ván lỗi phải điều tra riêng.
- Cùng máy, bản Release, cùng fixture và cấu hình worker. Làm nóng rồi đo ít nhất 50 lượt mỗi cấp/thế, báo p50/p95, node, depth 0/1/2/3, số lần cắt giờ, queue và CPU. Đề xuất p95 Choose không vượt 1,15 lần ngân sách mềm, Hard hoàn tất ≥ 2 ply trên ít nhất 90% mẫu 20–20 không kết thúc sớm. Nếu không đạt, giảm nhánh phụ rồi đo lại.
- Trên môi trường thử, chạy cùng tải Ranked làm mốc rồi thêm lần lượt 1, 2, 4, 8 trận bot hoạt động với nhịp đi cố định. So p95 lệnh Ranked, hàng đợi và tỷ lệ hết lượt. Dừng tăng tải nếu hàng đợi tăng liên tục hoặc p95 Ranked xấu hơn 10% so với mốc. Không suy ra số người tối đa từ benchmark đơn luồng.

### Lệnh chạy từ thư mục gốc trong PowerShell

```powershell
dotnet test tests/HeroChess.IntegrationTests -c Release --filter "FullyQualifiedName~Bot|FullyQualifiedName~Forecast|FullyQualifiedName~Replay"
$env:HERO_CHESS_BENCHMARK_OUT = Join-Path $env:TEMP "herochess-search-$((git rev-parse --short HEAD)).json"
dotnet test tests/HeroChess.IntegrationTests -c Release --filter "FullyQualifiedName~ArmyV2SearchBenchmarkTests"
Remove-Item Env:HERO_CHESS_BENCHMARK_OUT
dotnet test HeroChessBackend.slnx -c Release
```

Benchmark hiện có chỉ là kiểm tra nhanh. B0/B6 cần bổ sung chế độ nhiều mẫu và đối kháng riêng, lưu tên profile, seed, commit và môi trường. Đổi tên artifact nếu chạy nhiều lần trên cùng commit. Không đưa ngưỡng thời gian thực vào test logic dùng đồng hồ giả.

### Bật và quay lui

1. Phát hành bản đọc được cả hai thế hệ trên mọi worker trước, vẫn tạo trận bằng cấu hình cũ. Kiểm ticket, participant, khởi động lại worker và lịch sử trận trên môi trường thử.
2. Chỉ bật profile mới cho trận mới đã qua nghiệm thu, lần lượt Easy, Medium, Hard. Theo dõi theo phiên bản. Nếu default vẫn là legacy do client bỏ trống difficulty, ghi rõ trong báo cáo và kiểm request thực tế trước khi kết luận bot mới đã chạy.
3. Khi phát hiện lỗi luật, mất khả năng đọc trận, worker bỏ lượt hoặc tải vượt ngưỡng, ngừng cấp profile mới. Giữ worker hiểu phiên bản mới cho các trận đã đóng băng. Không hạ về bản không đọc được profile đang tồn tại. Nếu chính thuật toán mới lỗi, tạm ngừng tạo trận bị ảnh hưởng và sửa đường xử lý có kiểm thử, không sửa trực tiếp JSON lịch sử.
4. Bàn giao bảng so sánh từng cấp, kết quả test, bằng chứng benchmark, hạn chế còn lại và đề nghị bật hoặc giữ bản cũ. Thay đổi production là bước riêng sau phê duyệt.
