# Plan sửa Lam Sơn Quân Lược

> Cấu hình hiện hành ở mục 10: Lam Sơn dùng tám ứng viên gốc, bốn nhánh xét tiếp, hai phản ứng mỗi nhánh, 1.000 ms mềm và 256 lần thử so sánh cho năm bước. Bảo vệ hoàn thành vẫn là hai giây hợp tác. Các mục trước ghi lại thiết kế và kết quả ở những giai đoạn trước.

Trạng thái: phần BE đã triển khai local theo kế hoạch này. Chưa sửa Unity, commit, push hoặc deploy. Không cần migration DB.

Kiểm chứng ngày 14/11/2026: 392 test Rules và 45 test bot/API liên quan pass. Test API chạy trên PostgreSQL Docker tạm, không dùng Supabase. Bao gồm chuyển lượt/undo trong lúc tính, undo nhiều tầng trên cache hit và miss, quyền riêng tư, request trùng, cancellation, tham số lỗi, snapshot lỗi và rate limit. Chưa đo tải trên Azure 1 GB hoặc kiểm chứng giao diện Unity.

## 1. Mục tiêu và luật giữ nguyên

- Người dùng Lam Sơn nhận một chuỗi tối đa năm hành động: địch → mình → địch → mình → địch, cùng tối đa hai phương án nguy hiểm của địch ở bước đầu. Chuỗi có thể ngắn hơn khi hết ngân sách hoặc trận kết thúc.
- Đây là gợi ý chiến thuật theo thế cờ lúc kích hoạt, không phải biết chắc đối phương sẽ đi đâu.
- Dùng skill vẫn tốn một hành động, chuyển lượt và tính cooldown theo snapshot trận. Không hoàn lượt, không dùng lại skill khi tải lại dự đoán.
- Giữ điều kiện đội hình và tối đa một faction skill trong ba slot. Không đổi CD, ngưỡng phe, DB hoặc Unity trong phần triển khai BE này.

## 2. Nguyên nhân lỗi đang có

Trước khi sửa, `MatchReadService.ForecastAsync` đọc `MatchAction.StateAfter` của lần kích hoạt nhưng vẫn đòi version hiện tại bằng sequence kích hoạt. Đối thủ đi nhanh làm GET trả `409 STALE_STATE`, dù snapshot cần tính vẫn còn đầy đủ. BE đã bỏ điều kiện này.

Unity cũng có ba điểm loại kết quả cũ: điều kiện trước khi gọi `ReadSkillForecast`, điều kiện khi nhận phản hồi, và xóa `forecast` khi nhận snapshot khác version. Chỉ sửa BE sẽ chưa khắc phục hết việc không hiện kết quả.

Trước khi sửa, `BotEngine.Forecast` chọn tham lam tối đa sáu ứng viên hợp lệ mỗi bước trong ngân sách mềm 50 ms, chưa đánh giá ăn lại. BE đã dùng chung đánh giá đổi quân ngắn hạn với bot khó, dành chỗ cho nước phòng thủ và thêm trần 64 lần thử mô phỏng. Không được mô tả nó là minimax sâu hoặc tiên đoán hành vi cá nhân.

## 3. Giai đoạn một sửa độ tin cậy của API

### Nguồn dữ liệu và quyền truy cập

1. Giữ route `GET /api/v1/matches/{matchId}/forecast?version={activationSequence}` và xác thực tài khoản hiện tại.
2. Kiểm tra người gọi có participant trong trận, action ở sequence đó thuộc phe người gọi, là `team_skill`, và có sự kiện `team_skill.activated` với code `lam_son_quan_luoc`.
3. Bỏ điều kiện **bàn hiện tại phải bằng version kích hoạt**. Mô phỏng từ bản sao `action.StateAfter`, dùng ruleset và lineup đã đóng băng của trận; không đọc catalog mới để thay luật trận.
4. Nâng cấp schema snapshot qua đường nâng cấp hiện có trước khi mô phỏng. Dữ liệu lịch sử lỗi phải trả lỗi có kiểm soát, không ghi đè snapshot gốc.
5. Lọc bẫy ẩn của đối thủ trước khi sinh ứng viên, chấm điểm và tạo kết quả. Chỉ trả những thông tin người dùng skill được biết. Không gửi snapshot đầy đủ có bí mật trong response.

### Undo và cache

- Xét nhánh lịch sử hiện hành trước khi trả kết quả: action kích hoạt đã bị undo loại khỏi nhánh thì không được dùng để yêu cầu tính mới hoặc lấy cache. Có thể đi ngược lịch sử theo các sự kiện `match.undone.targetSequence`; không chỉ so sequence lớn nhỏ. Đặt giới hạn truy vấn hợp lý, kiểm tra trường hợp undo nhiều lần rồi đi lại.
- Kiểm tra quyền/action/nhánh trước đường trả cache để cache không bỏ qua kiểm tra undo. Cache vẫn dùng `(playerId, matchId, activationSequence)`, TTL hai phút, tối đa 128 mục như hiện tại.
- Hai phút là thời hạn cache, không phải thời hạn tự động thu hồi skill. Sau khi hết cache, yêu cầu hợp lệ có thể tính lại từ cùng snapshot.
- Giữ một suất tính và hàng chờ bốn. Hợp nhất yêu cầu trùng cùng khóa để không tính lặp; không giữ khóa command của trận trong lúc search.
- Hàng chờ đầy trả `429 FORECAST_BUSY`. Dùng rate limiter nền tảng giới hạn 30 yêu cầu/phút/người, vượt giới hạn trả `429 FORECAST_RATE_LIMITED`. Global concurrency limiter không thay thế giới hạn request của một người.
- Client ngắt kết nối thì dừng công việc qua CancellationToken; không ghi cache kết quả tính dở do hủy yêu cầu.

### Hợp đồng giữ tương thích

```json
{
  "version": 42,
  "prediction": {
    "variation": [],
    "threats": []
  }
}
```

- `version` tiếp tục là sequence của **lần kích hoạt**, không đổi sang version bàn hiện tại. GET `version=42` phải trả `version=42` kể cả bàn đã lên 43 hoặc 44.
- Mỗi mục giữ `side`, `action`, `from`, `pieceClass`, `pieceName`, `skillName`. Trường không áp dụng có thể null.
- `variation` dài 0–5 và `threats` dài 0–2 (quy ước hoàn thành hiện hành ở mục 8); không bịa cho đủ số lượng. Ghi “tối đa” trong mô tả. Mỗi bước sau được tính từ kết quả giả lập của bước trước.
- Bàn thay đổi thông thường không còn gây `409 STALE_STATE` tại endpoint này. Sai participant/action/code/nhánh dùng `404 FORECAST_NOT_FOUND` hoặc `MATCH_NOT_FOUND` theo quy ước che quyền truy cập hiện có.
- Không thay đổi quy tắc `409 STALE_STATE` của endpoint gửi command: command vẫn cần expectedVersion hiện tại.
- Nếu trận kết thúc nhưng action kích hoạt còn hợp lệ trên nhánh, vẫn cho chính người đã dùng xem lại dự đoán lịch sử. Không cho người còn lại xem vì trận đã kết thúc.

## 4. Giai đoạn hai cải thiện chất lượng dự đoán

Chỉ thực hiện sau khi giai đoạn một ổn định; không tăng độ sâu hoặc thời gian một cách mặc định.

1. Giới hạn năm hành động luân phiên và hai nguy cơ. Lấy thêm sự đa dạng trong sáu ứng viên: nước ăn, nước cứu quân bị dọa, nước giải chiếu và kỹ năng hợp lệ. Không để bốn nước ăn đầu lấp hết phương án phòng thủ. Giữ ngân sách toàn cục 64 lần thử mô phỏng và ngưỡng mềm 50 ms.
2. Với từng ứng viên, chấm thế cờ sau hành động và phạt tổn thất do phản ứng ăn lại hợp lệ. Tái sử dụng logic đánh giá đổi quân của bot khó ở nơi có thể dùng chung; không viết engine thứ hai hoặc gọi search bot khó đầy đủ ba lần.
3. Mỗi ply tối ưu cho bên đang đi tại ply đó. Phương án nguy hiểm vẫn là hành động hợp lệ của địch ở bước đầu có ăn quân, chiếu hoặc thắng; không cam kết luôn có hai phương án.
4. Ngân sách thời gian và node dùng chung cho toàn bộ lượt dự đoán, bao gồm bước kiểm tra ăn lại. Kiểm tra cancellation ở các vòng tính. Không coi 50 ms là deadline cứng vì một lần sinh nước có thể vượt mức đó.
5. Không dùng thông tin ẩn để chọn một nước hoặc gắn nhãn nguy hiểm. Không thay đổi state thật, cooldown, lượt hay kết quả khi chỉ đọc dự đoán.
6. Bổ sung test thế Pháo ăn Mã rồi bị Xe bắt lại; có phương án phòng thủ tốt hơn thì không ưu tiên nước lỗ chỉ vì điểm ăn trước mắt cao.

## 5. Kiểm chứng bắt buộc trước deploy

### API

- Kích hoạt ở 42, đối thủ đi lên 43 trước GET: trả 200 và `version=42`.
- Đối thủ đi trong lúc đang tính: kết quả vẫn dựa trên snapshot 42; không hủy vì version mới.
- Cache hit và cache miss đều kiểm tra participant và quyền kích hoạt; người còn lại/người ngoài không lấy được.
- Sai sequence, sequence của skill khác, thiếu tham số hoặc tham số không hợp lệ không khởi chạy search vô ích.
- Undo loại action kích hoạt, undo nhiều tầng, và đi tiếp ở nhánh mới: cache cũ không vượt qua kiểm tra nhánh.
- Request lặp không tiêu lượt/cooldown lần nữa. Hàng chờ đầy, cancellation và hết cache được xử lý đúng.
- Bẫy ẩn không xuất hiện trực tiếp hoặc làm thay đổi lựa chọn dựa trên thông tin bí mật; snapshot DB không bị sửa bởi GET.

### Thuật toán và tài nguyên

- Các bước trong chuỗi đều mô phỏng được nối tiếp từ snapshot gốc.
- Không trùng mục nguy cơ; 0–2 mục khi thế cờ không có đủ đe dọa.
- Ngắt budget vẫn trả danh sách hợp lệ, không sinh hành động không được kiểm tra.
- Đo số lần tính, cache hit, thời gian chờ/search và ảnh hưởng đến hàng chờ bot. Không ghi ID người/trận vào nhãn metrics.
- Chạy test Rules và nhóm bot/forecast; test DB dùng cơ sở dữ liệu tạm, không test ghi trên production.

## 6. File triển khai

- `HeroChess.Api/Services/MatchReadService.cs`: quyền đọc, nhánh undo, snapshot, cache và limiter.
- `HeroChess.Api/Services/BotEngine.cs`: đánh giá đổi quân và tập ứng viên forecast.
- `HeroChess.Api/Services/BotTelemetry.cs`: counter tính/cache và histogram queue/search.
- `HeroChess.Api/Controllers/MatchesController.cs`: kiểm tra query bắt buộc và số nguyên dương.
- `tests/HeroChess.IntegrationTests/ForecastApiTests.cs`, `ForecastAlgorithmTests.cs`: test race, phân quyền, undo, cancellation, rate limit và chất lượng; giữ các regression bot hiện có.
- `docs/api.md`: ý nghĩa version, giới hạn và lỗi của route forecast.

Deploy BE trước, xác nhận GET lịch sử trả được, rồi bên Unity áp dụng `UNITY_LAM_SON_HANDOFF_PROMPT.md`. Chưa tự commit, push hoặc deploy. Giới hạn xác minh nhánh là 256 undo; dữ liệu lỗi/vượt giới hạn trả 422 có kiểm soát, không trả cache chưa xác minh.

## 7. Luật bẫy Trần vừa được chốt riêng

- Đây là phần sửa luật đã được yêu cầu thực hiện, tách với plan Lam Sơn.
- Mọi quân dừng tại bẫy địch còn hiệu lực đầu tiên trên đường đi; Mã xét chân rồi ô đáp. Không ăn quân hoặc phá công trình ở phía sau bẫy.
- Ô bẫy đang có quân hoặc công trình chặn đứng trên đó thì bẫy tạm không kích hoạt; vẫn tồn tại đến hết hạn, có thể kích hoạt sau khi ô trống. Không xếp chồng hai quân.
- Bẫy chỉ bị tiêu khi thực sự kích hoạt. Bẫy mình và bẫy hết hạn không chặn quân. Khiên không miễn khóa chân.
- Giữ bốn lượt khóa sau lifecycle, sáu lượt tồn tại và CD theo cấu hình cũ; không sửa các số này.
- Nếu dừng sớm làm Tướng mình bị chiếu hoặc hai Tướng đối mặt: tính thua ngay với `endReason=river_snare`, theo quyết định người dùng.
- Bẫy vẫn ẩn trước khi kích hoạt: legal preview không trả sẵn tọa độ chặn. Khi commit, state và sự kiện `piece.moved.to` dùng tọa độ thực tế.

## 8. Thiết kế ưu tiên hoàn thành năm lượt dự đoán

### 8.1. Kết quả cần đạt

- Với trạng thái hợp lệ có thể tiếp tục chơi, response thành công có năm hành động luân phiên: địch 1 → mình 1 → địch 2 → mình 2 → địch 3.
- Chuỗi chỉ ngắn hơn khi trạng thái mô phỏng đã kết thúc, kể cả bắt Tướng, hết hành động hợp lệ hoặc chạm giới hạn hành động của ruleset. Nếu trạng thái đầu đã terminal, chuỗi rỗng là hợp lệ.
- Hết ngân sách đánh giá không phải lý do trả thành công với một chuỗi bị cắt. Yêu cầu bị hủy, dữ liệu lỗi hoặc vượt ngưỡng bảo vệ phải kết thúc theo đường lỗi tương ứng, không gắn nhãn một kết quả thiếu là hoàn chỉnh.
- Đây vẫn là greedy rollout có chọn lọc: chọn một hành động tốt tại mỗi bước rồi đi tiếp trên bản sao. Không triển khai cây minimax sâu năm ply và không bảo đảm đối thủ sẽ chọn các hành động này.

### 8.2. Sửa luồng hiện có, không dựng lại hai chuỗi

Không tạo một engine mới hoặc xây chuỗi hai lần. Tái sử dụng `OrderedMoves`, `Candidates`, `Simulate`, `Evaluate`, `ExchangeLoss`, `MatchTurnRules` và projection hiện có.

Tại từng ply:

1. Kiểm tra cancellation, ngưỡng bảo vệ và kết quả mô phỏng. Xác định bên thực sự đang đi từ state.
2. Tìm một hành động hợp lệ để bảo đảm có thể tiếp tục. Ưu tiên nước thường không chết tại Cọc công khai; phương án dự phòng ưu tiên nước đi yên trước nước ăn chưa được đánh giá đổi quân. Nếu không có nước thường, dùng `FindLegalSkillAction` và xác nhận lại bằng `Simulate` với dữ liệu frozen.
3. Giữ lại action và state sau mô phỏng hợp lệ này trước khi kiểm tra ngưỡng dừng phần đánh giá. Không dùng một nước chưa kiểm chứng hoặc một hành động pass giả để điền số lượng.
4. Chia phần thời gian và node đánh giá còn lại theo số ply còn phải hoàn thành. Xét thêm ứng viên, chấm `Evaluate - ExchangeLoss`, giữ phương án tốt nhất của ply hiện tại. Không tính lại phương án dự phòng nếu đã có state/replies của nó.
5. Khi hết phần thời gian hoặc node của ply, ngừng so sánh thêm; chọn phương án tốt nhất đã kiểm chứng và tiếp tục ply sau. Vòng ngoài không thoát chỉ vì hết ngân sách tối ưu.
6. Ghi `side`, `action` và `boardAfter` của phương án đã chọn. Bước sau bắt đầu từ chính state này; dừng nếu nó đã terminal.

`Simulate` đã xử lý skill với `reviewForecast=false`, nên một lần dùng Lam Sơn giả lập không mở review hoặc gọi forecast đệ quy. Giữ đường dùng skill và chuyển lượt chung này; không tính thao tác xác nhận UI thành một ply riêng.

Không kết luận hết nước chỉ vì tập ứng viên chọn lọc rỗng. Phải kiểm tra nước thường và skill hợp lệ qua nguồn luật đầy đủ. Nếu helper xác nhận một action nhưng không mô phỏng được với snapshot tương ứng, xử lý như dữ liệu/trạng thái không hợp lệ thay vì trả chuỗi thiếu.

### 8.3. Ngân sách đề xuất cho lần triển khai đầu

| Thông số | Đề xuất | Ý nghĩa |
|---|---|---|
| Độ dài chuỗi | 5 ply | Mục tiêu hoàn thành, trừ terminal |
| Thời gian đánh giá mềm | 250 ms cho toàn lần tính | Giới hạn so sánh thêm phương án; không phải cam kết HTTP trả trong 250 ms |
| Ngân sách mô phỏng được đếm | 128 lần | Dành ít nhất một suất hoàn thành cho từng ply chưa dựng; phần còn lại phục vụ ứng viên và kiểm tra ăn lại |
| Ứng viên được chấm | Tối đa 6/ply | Có cả phương án hợp lệ dự phòng; vẫn giữ đa dạng nước và skill |
| Kiểm tra ăn lại | Tối đa 2/ứng viên | Giữ heuristic hiện có, chỉ chạy khi phần ngân sách đánh giá cho phép |
| Ngưỡng bảo vệ toàn lần tính | 2.000 ms, cancellation hợp tác | Vượt ngưỡng thì trả lỗi có kiểm soát, không trả thành công với chuỗi bị cắt |

Phần dự phòng dùng để nối chuỗi, không cho các ply đầu tiêu hết vào `ExchangeLoss`. Thời gian sinh nước, clone và xử lý một action có thể vượt một lát cắt; sau đó giảm hoặc bỏ phần đánh giá thêm của các ply còn lại. Khi đã dùng hết 250 ms mềm, chỉ tiếp tục phần cần thiết để hoàn thành chuỗi hợp lệ.

128 là giới hạn bộ đếm mô phỏng của thuật toán, không phải 128 thao tác máy hoặc giới hạn toàn bộ công việc bên trong rules. Bộ sinh nước và helper tìm skill vẫn thực hiện các phép thử nội bộ. Với sáu ứng viên hợp lệ và hai phản ứng mỗi ứng viên, năm ply tương ứng khoảng 90 lần mô phỏng được đếm; ứng viên lỗi có thể dùng thêm ngân sách nên không cam kết chấm đủ sáu ở mọi ply.

Ngưỡng 2.000 ms chỉ được thực thi ở các điểm kiểm tra cancellation. Không mô tả nó là deadline cứng nếu một thao tác rules chưa có điểm hủy bên trong. Không dùng `Task.Run` rồi bỏ chờ để trả sớm trong khi phép tính vẫn tiếp tục chiếm CPU.

Các mốc này tập trung trong phần cấu hình nội bộ của forecast khi triển khai. Không đổi profile/budget của Easy, Medium, Hard; không thêm DB hoặc API quản trị chỉ để phục vụ lần nâng cấp này.

### 8.4. API, bảo mật và tài nguyên

- Giữ contract `version`, `prediction.initialBoard`, `prediction.variation`, `prediction.threats`. Không đổi ý nghĩa sequence của lần kích hoạt hoặc tạo endpoint mới.
- `variation` có năm mục khi tiếp tục được, hoặc ít hơn do terminal. Mọi `boardAfter` phải là kết quả xử lý đầy đủ action và lifecycle, không phải hình minh họa tự dựng.
- Giữ tối đa hai nguy cơ ở ply đầu, chống trùng trong danh sách đó; không lấy ngân sách dựng đủ chuỗi để cố điền thêm nguy cơ. Giữ nguyên việc danh sách nguy cơ có thể chứa nước đầu của chuỗi chính.
- Giữ lọc bẫy địch trước tìm kiếm, projection theo người xem và snapshot frozen. GET không sửa bàn thật, CD, đồng hồ hoặc quyền đi. Review và deadline của trận thật giữ nguyên dù forecast lỗi hoặc tính lâu.
- Giữ một suất tính/process, hàng chờ bốn, cache 128 mục trong hai phút, hợp nhất request trùng và các quota account/IP hiện có. Không tăng concurrency cùng lúc với ngân sách CPU.
- Dùng cancellation request hiện có cùng kiểm tra thời gian từ `TimeProvider` ở các điểm tính forecast; không tạo tác vụ nền bị bỏ chờ. Hủy do client tiếp tục theo đường cancellation hiện có. Hết ngưỡng bảo vệ nội bộ trả `503 FORECAST_TIMEOUT`; không lưu cache kết quả tính dở, luôn giải phóng suất tính.
- Dữ liệu lỗi tiếp tục dùng `422 INVALID_FORECAST_SNAPSHOT`. Không đổi lỗi dữ liệu thành một forecast rỗng thành công. Cache chỉ chứa chuỗi đã hoàn chỉnh hoặc kết thúc terminal hợp lệ.
- Cache đang là bộ nhớ trong process; tạo lại process khi deploy sẽ bỏ các kết quả ngắn của thuật toán cũ. Không cần đổi khóa cache, schema snapshot hay chạy SQL cho đợt này.
- Unity hiện đã duyệt mảng variation theo độ dài thực tế. Không sửa source Unity trong đợt BE này; tài liệu bàn giao ghi rõ trạng thái lỗi/retry và việc chuỗi ngắn hợp lệ phải có nguyên nhân terminal.

### 8.5. File và tài liệu cần cập nhật khi code

| File | Thay đổi |
|---|---|
| `HeroChess.Api/Services/BotEngine.cs` | Tách hoàn thành ply khỏi ngân sách so sánh; chia quota theo số ply còn lại; tái dùng state/replies đã mô phỏng |
| `HeroChess.Api/Services/MatchReadService.cs` | Cancellation bảo vệ phần tính, phân biệt timeout nội bộ/client hủy, cache chỉ kết quả hợp lệ |
| `HeroChess.Api/Services/BotTelemetry.cs` | Tái dùng search/queue histograms; thêm nhãn outcome hữu hạn cho timeout, không gắn player/match ID |
| `tests/HeroChess.IntegrationTests/ForecastAlgorithmTests.cs` | Đủ năm, hết ngân sách mềm, terminal, skill-only, an toàn nước đi và bẫy ẩn |
| `tests/HeroChess.IntegrationTests/ForecastApiTests.cs` | Timeout có kiểm soát, giải phóng limiter, không cache kết quả lỗi; giữ các test quyền/undo/cache |
| `docs/api.md`, `docs/UNITY_LAM_SON_HANDOFF_PROMPT.md` | 250 ms/128 và quy ước đủ chuỗi, ngoại lệ terminal, lỗi timeout |
| `docs/defense/05_Lam_Son_Quan_Luoc_VI.docx` | Thuật toán theo từng ply, ngân sách, độ phức tạp, giới hạn thời gian và điều kiện hoàn thành |
| Hero & Skills EN/VI; Bot Algorithms EN/VI; Report 4 khi được cập nhật | Đồng bộ phần mô tả forecast đang ghi 50 ms/64; không đổi các budget bot chơi thật |

Các DOCX và API hiện hành chỉ cập nhật sau khi thuật toán được triển khai và kiểm chứng; không ghi đề xuất này thành tính năng đã hoạt động.

### 8.6. Tiêu chí nghiệm thu

1. Thế cờ tiếp tục được sau mỗi bước: đúng năm action, đúng thứ tự bên đi cho cả người dùng skill là Đỏ lẫn Đen.
2. Ngưỡng mềm đã hết: vẫn hoàn thành năm bước hợp lệ bằng phương án đã kiểm chứng; không còn test chấp nhận forecast rỗng chỉ vì hết budget mềm.
3. Nhiều ứng viên không hợp lệ hoặc nhiều phản ứng ăn lại ở ply đầu: vẫn còn suất hoàn thành cho các ply cuối.
4. Chiếu hết, bắt Tướng hoặc chạm action limit ở bước 1–4: trả đúng số bước đến terminal, không thêm nước giả. Kiểm tra riêng trạng thái đầu đã terminal.
5. Chỉ còn skill hợp lệ: dùng skill để tiếp tục, kể cả Lam Sơn; không lặp cùng bên đi hoặc gọi forecast đệ quy.
6. Tái mô phỏng từng entry từ `initialBoard`: action được chấp nhận, `boardAfter` khớp projection và toàn bộ state đầu vào không đổi.
7. Giữ test tránh Pháo ăn Mã rồi mất Pháo, Khiên hết hạn, bẫy địch ẩn, Hero Trait và CD frozen; thay đổi forecast không làm đổi quyết định của ba profile bot.
8. Hủy request và timeout bảo vệ: không cache kết quả dở, không giữ suất tính, request sau vẫn xử lý được. Quyền truy cập, Undo và cache hit không bị bỏ qua.
9. Đo trên các thế đầu/trung/tàn cuộc: tỉ lệ đủ năm trong nhóm không terminal, số lần mô phỏng, search p50/p95/p99, queue wait và ảnh hưởng tới bot. Tách lượt ngắn do terminal khỏi lỗi thiếu chuỗi.
10. Kiểm tra local và tải hỗn hợp trước, sau đó mới đo Azure 1 GB. 250 ms và 128 là cấu hình khởi đầu cần đo, không phải số liệu hiệu năng đã đạt.

### 8.7. Trình tự triển khai

1. Viết test cho hành vi đủ năm và ngoại lệ terminal; test fake clock phải phân biệt ngưỡng mềm với cancellation bảo vệ.
2. Sửa riêng forecast và bảo vệ trong service; không viết lại `Choose` hoặc toàn bộ rules engine.
3. Chạy nhóm forecast/bot, hồi quy Rules và API, rồi đo CPU/queue trên API local.
4. Đồng bộ API, tài liệu Unity và phần thuật toán trong các tài liệu đã được yêu cầu cập nhật; giữ các nội dung khác.
5. Chỉ commit/push/deploy khi có yêu cầu triển khai tương ứng. Mục 8 đã được triển khai local; chưa đổi code production.

### 8.8. Kết quả kiểm chứng local ngày 28/11/2026

- 235 integration test và 457 Rules test pass; gồm đủ năm bước khi hết ngân sách mềm, cả hai phe, chỉ còn skill, terminal ở bước 1–4, timeout/cancellation, cache và Undo. Test tái mô phỏng kiểm tra từng `boardAfter` và xác nhận state đầu vào không đổi.
- Harness dùng đúng `BotEngine` hiện tại, Release, năm lần làm nóng và 30 lần đo cho mỗi thế cờ. Cả 90/90 lần có đủ năm bước; state đầu vào giữ nguyên.

| Thế cờ local | p50 | p95 | Cao nhất | Đủ năm |
|---|---:|---:|---:|---:|
| Khai cuộc 32 quân | 114,45 ms | 163,21 ms | 225,31 ms | 30/30 |
| Trung cuộc sau 16 hành động mô phỏng | 73,96 ms | 145,39 ms | 152,46 ms | 30/30 |
| Thế chiến thuật 6 quân | 6,91 ms | 26,16 ms | 29,73 ms | 30/30 |

Đây là thời gian gọi engine tuần tự trên máy local, có chiếu lọc/đóng gói JSON, không gồm HTTP/DB/hàng chờ. Chưa đo tải hỗn hợp hoặc VM Azure 1 GB; ba thế cờ và 30 mẫu mỗi nhóm chưa đủ kết luận p99 hoặc sức tải production. Kết quả đo không chứng minh chất lượng chiến thuật tối ưu.

Đã cập nhật API, hướng dẫn Unity và năm DOCX được yêu cầu. Các DOCX đã cập nhật mục lục, xuất PDF kiểm tra bố cục; giữ nguyên hình và nội dung ngoài phần forecast. Không có thay đổi source Unity hoặc SQL trong đợt này.

## 9. Chính sách chọn nước có đánh giá vị trí

Áp dụng cho Bot Hard mới qua `tactical-v4`; các trận đã chốt phiên bản cũ giữ nguyên. Lam Sơn dùng chung bộ chọn mới với ngân sách riêng. Không đổi luật, CD, SP, điều kiện hòa hoặc cấu trúc phản hồi Unity.

- Điểm cơ sở vẫn dùng SP × 100, tiến Tốt và chiếu. Bổ sung phát triển, hướng trung tâm, cơ động, đường thoát Tướng và bất lợi khóa chân.
- Dành chỗ cho nước không ăn của các quân khác nhau; lấy xen nước ăn và mục tiêu skill được ưu tiên. Khiên ưu tiên quân bị tấn công, Thành/Rào ưu tiên đường tấn công thẳng. Mô phỏng đầy đủ quyết định cách đặt có hợp lệ và có lợi hay không.
- Chi phí dùng kỹ năng: team skill 18, hero active 8 điểm heuristic. Đây là chi phí đánh giá nước đi, không phải tài nguyên gameplay mới.
- Phạt quay lại thế tương đương: 16 mỗi lần, tối đa 48 trong tám thế gần. Một truy vấn lấy tối đa mười sáu snapshot, đi theo nhánh Undo và dừng khi thiếu tổ tiên. Bẫy ẩn địch không tham gia phép so sánh. Nước lặp bắt buộc vẫn hợp lệ.
- Hard: tối đa tám ứng viên gốc; xét tiếp nửa tốt hơn, tối đa bốn, với hai phản ứng hợp lệ mỗi nhánh. Lam Sơn: bốn ứng viên gốc, tối đa hai nhánh xét tiếp, một phản ứng hợp lệ mỗi nhánh. Các đòn ăn đáp trả được xét qua thăm dò trao đổi và ăn lại có giới hạn; không tính lại như một thiệt hại không thể đáp trả.
- Vòng xét phản ứng chưa hoàn thành bị bỏ; dùng bảng xếp hạng nông đã hoàn tất. Giữ 200 ms mềm/256 lần thử cho Hard và 250 ms/128 lần thử so sánh cho Lam Sơn. Phần dự phòng có giới hạn vẫn kiểm chứng hành động khi hết phần so sánh. Bảo vệ hoàn thành Lam Sơn vẫn là hai giây hợp tác.
- Dự báo nối năm quyết định chọn lọc liên tiếp, bổ sung lịch sử mô phỏng để giảm đi qua lại; không mô tả là minimax sâu năm tầng hoặc bảo đảm nước tối ưu.

Kiểm chứng gồm khai cuộc yên tĩnh cho hai phe, tránh Khiên/Thành không cần thiết, dùng Khiên cứu quân bị khóa chân, Thành chặn đường chiếu, trao đổi Pháo bất lợi, hạn chế lặp nhưng giữ nước rút bắt buộc, lịch sử Undo, năm bước hợp lệ khi hết ngân sách mềm, terminal, cancellation và dữ liệu ẩn. Bằng chứng chạy và đo local được lưu riêng trong `artifacts/bot-positional-v4`; không suy diễn kết quả local thành sức tải Azure 1 GB.

Tài liệu thiết kế đồng bộ: `03_Bot_Algorithms_EN.docx`, `03_Bot_Algorithms_VI.docx`, `05_Lam_Son_Quan_Luoc_VI.docx` và `docs/api.md`. Không tự thay đổi kết quả manual hoặc số test case người dùng đã xác nhận trong Report 5.

### 9.1. Kiểm chứng local ngày 03/12/2026

572 Rules test và 338 API test pass trên PostgreSQL test tách biệt. Nhóm hồi quy chạy sau thay đổi cuối có 53 test pass. Một fixture phân quyền cũ đã được bổ sung security stamp hợp lệ để tiếp tục kiểm tra role từ DB; không đổi cơ chế bảo mật production.

Benchmark Release: năm lần làm nóng, ba mươi lần đo cho mỗi chế độ ở từng thế, dùng cùng engine và ba command skill Khiên/Thành/Rào. Tất cả 90 dự báo có đủ năm hành động, không thay đổi đầu vào; cả 90 quyết định Hard mới trong mẫu đo hoàn tất vòng hai ply chọn lọc.

| Thế cờ | Hard cũ p50 | Hard mới p50 | Hard mới p95 | Lam Sơn p50 | Lam Sơn p95 |
|---|---:|---:|---:|---:|---:|
| Khai cuộc 32 quân | 130,79 ms | 59,81 ms | 89,26 ms | 108,58 ms | 201,06 ms |
| Trung cuộc sau 16 hành động | 87,89 ms | 52,80 ms | 81,15 ms | 106,50 ms | 231,50 ms |
| Thế chiến thuật 6 quân | 8,67 ms | 6,82 ms | 11,08 ms | 13,53 ms | 18,11 ms |

Đo gọi engine tuần tự và kiểm chứng kết quả trên máy local; không gồm HTTP, DB hoặc hàng chờ. Mẫu ít, chưa đo tải hỗn hợp hoặc Azure 1 GB. Lượng cấp phát tích lũy trong `benchmark.json` là lưu lượng cấp phát cho GC, không phải RAM sống của mỗi lượt. Số liệu không chứng minh sức chơi tối ưu hoặc sức tải production. Chưa push/deploy; không cần SQL hoặc sửa Unity cho thay đổi này.

## 10. Mở rộng tập ứng viên Lam Sơn và ngân sách một giây

| Thông số | Trước | Hiện hành |
|---|---:|---:|
| Thời gian so sánh mềm cho cả chuỗi | 250 ms | 1.000 ms |
| Ngân sách lần thử so sánh | 128 | 256 |
| Ứng viên gốc hợp lệ mỗi bước | 4 | 8 |
| Nhánh được xét phản ứng | 2 | 4 |
| Phản ứng hợp lệ mỗi nhánh | 1 | 2 |
| Độ dài kết quả khi chưa terminal | 5 | 5 |
| Ngưỡng bảo vệ hoàn thành hợp tác | 2 giây | 2 giây |

Từng bước vẫn là tìm kiếm hai ply chọn lọc; năm bước đầu ra không phải cây minimax năm tầng. Ngân sách chia cho các bước còn lại. Kết quả được trả ngay khi tìm xong, không chờ đủ một giây. Phần dự phòng có giới hạn tiếp tục kiểm chứng hành động khi hết ngân sách so sánh.

Chỉ thay tham số gọi bộ chọn của forecast; không đổi bộ chọn chung hoặc cấu hình Bot Hard. Giữ một suất forecast, hàng chờ bốn, gộp yêu cầu trùng, cache riêng, kiểm tra Undo và lọc bẫy ẩn. Không có SQL, thay đổi luật hoặc cấu trúc API. Unity không cần sửa cho riêng ngân sách; phần giảm polling triển khai riêng theo `UNITY_STATE_SYNC_HANDOFF.md`.

Test mới có hai phía đối xứng: một nước ăn an toàn ở sau vị trí dành cho skill. Beam cũ bỏ sót cơ hội; beam mới chọn được. Các test hết ngân sách mềm dùng đồng hồ giả 1.100 ms, vẫn yêu cầu đủ năm hành động hợp lệ; bảo vệ hai giây, terminal, cancellation và skill-only giữ nguyên yêu cầu. Kiểm chứng và đo local lưu tại `artifacts/lam-son-1s`.

### 10.1. Kết quả kiểm chứng local

340 API test pass trên PostgreSQL test riêng. Hai test chất lượng cho hai phe cũng pass khi đồng hồ giả đã ở 600 ms, vượt ngân sách cũ nhưng nằm trong ngân sách mới. Kiểm chứng đối chứng với beam cũ thất bại đúng ở hai tình huống bỏ sót nước ăn an toàn.

Benchmark Release tuần tự, năm lần làm nóng và ba mươi lần đo cho mỗi thế:

| Thế cờ | p50 | p95 | Cao nhất | Đủ năm bước |
|---|---:|---:|---:|---:|
| Khai cuộc 32 quân | 230,81 ms | 353,44 ms | 362,59 ms | 30/30 |
| Trung cuộc sau 16 hành động | 249,24 ms | 334,80 ms | 365,78 ms | 30/30 |
| Thế chiến thuật 6 quân | 23,28 ms | 27,81 ms | 29,53 ms | 30/30 |

Đầu vào giữ nguyên trong mọi lần đo. Đây là gọi engine local, không gồm HTTP, DB hoặc hàng chờ; chưa đo tải Azure 1 GB. Ngân sách lớn hơn và tập ứng viên rộng hơn không bảo đảm mọi thế cờ đều chọn được nước tốt hơn hoặc luôn hoàn tất hai ply trước cutoff. Chưa commit/push/deploy.
