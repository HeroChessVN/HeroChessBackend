# Unity – Army v2 và luật triển khai bốn hàng v3

Cập nhật 13/12/2026. Bản BE mới áp dụng bốn hàng ngay trên ruleset Army v2 hiện hành. Không cần tạo Game Release, sửa DB hay nâng minClientVersion. ID ruleset và tên release có thể giữ nguyên sau deploy.

- Tải lại GET `/api/v1/catalog` khi mở builder và sau khi kết nối lại, kể cả khi không có sự kiện release_changed. Không dùng riêng rulesetId làm khóa cache. Đọc lại GET `/api/v1/lineups` cùng lúc, bỏ cache tọa độ cũ. Nếu có bản nháp chưa đồng bộ, hỏi người chơi trước khi tải lại.
- Đội đã lưu trên ruleset hiện hành tự dùng được. BE trả Tốt cũ ở y=3 cùng cột, giữ nguyên ID và revision. Khi người chơi lưu lại, DB ghi tọa độ mới. Không cộng thêm 1 lần nữa ở Unity. Tốt chưa đặt vẫn có hai tọa độ null. Không tự dời Pháo hoặc quân khác.
- Gửi Tốt ở y=2 khi lưu theo luật bốn hàng sẽ nhận HTTP 422 INVALID_LINEUP. Hiện lỗi tại ô tương ứng rồi cho sửa. Client Unity chỉ hỗ trợ ba hàng cần cập nhật builder dù vẫn đạt phiên bản tối thiểu.
- Với trận đã tạo trước deploy, đọc catalog và lineups kèm matchId. Tôn trọng cấu hình snapshot, kể cả khi hai catalog có cùng rulesetId. Không đổi vị trí trong trận đang chơi hoặc replay.

## Chuyển sang bốn hàng

- Trong `Runtime/Formation/ArmyDeploymentRules.cs`, đọc `ruleset.config.armyDeploymentVersion` từ catalog của trận hoặc builder. Với v3, hiển thị 36 giao điểm (9 × 4). Giữ 27 giao điểm cho v2. Cập nhật vùng thả, ô gợi ý, kiểm tra đội hình, nút tự xếp và nội dung báo lỗi.
- Mẫu 16 quân v3 có hàng 1 là Xe, Mã, Tượng, Sĩ, Tướng, Sĩ, Tượng, Mã, Xe. Hàng 2 trống. Pháo ở cột 2 và 8 hàng 3. Tốt tại cột 1, 3, 5, 7, 9 hàng 4. Kiểm tra quyền sở hữu và SP trước khi lưu.
- Giữ schemaVersion và armyVersion bằng 2 cho cấu trúc dữ liệu động. Giữ header capability army-v2. Gửi phiên bản build thực đáp ứng minClientVersion hiện có. Bản cũ vẫn dùng luật đã chốt của trận cũ.
- Kiểm thử lưu nháp, sao chép đội cũ, bỏ Tốt giữa, đặt Xe sai hàng 3, đổi Pháo giữa ba hàng rồi xác nhận Ranked, Bot và Custom. Khi vào trận v3, Tốt Đỏ có y=3 và Tốt Đen có y=6.

Cần cập nhật cả màn xây dựng đội hình và thao tác chọn đội trước trận trên Unity.

## Môi trường đang chạy

- BE thật: https://herochessbe.eastasia.cloudapp.azure.com — API prefix `/api/v1`.
- Frontend 2D để đối chiếu thao tác/response: https://herochessbe.eastasia.cloudapp.azure.com/react/.
- Mốc triển khai ngày 11/12/2026: `army-v2-2026.12.11`, schemaVersion 2, minClientVersion 2.0.0. Luôn đọc GET `/api/v1/game-release` để lấy bản đang áp dụng, không hardcode release/ruleset ID.
- BE Azure và DB thật đã nâng cấp theo yêu cầu người dùng. Unity cũ chưa hỗ trợ Army v2 sẽ bị chặn ở API gameplay yêu cầu capability/version. Chỉ gửi header sau khi đã thực hiện các thay đổi dưới đây.
- Dữ liệu tài khoản, Xu, sở hữu, đội và lịch sử cũ được giữ nguyên. Đội cũ phải sao chép/bố trí rồi lưu ready theo luật mới để chơi trận mới. Giao dịch/Ranked trên API này dùng dữ liệu thật; kiểm tự động tạo nhiều tài khoản/trận cần môi trường riêng.

Ưu tiên tích hợp: DTO/header → builder nháp/ready/copy → chọn đội và dựng snapshot động → Ranked/Bot/Custom → đồng hồ/reconnect/release → replay. BE không yêu cầu Unity tự tính nước đi bot hoặc tự quyết định kết quả trận.

## 1. Những màn và file cần rà

Các đường dẫn tính từ Assets/HeroChess/Scripts/Runtime trong project Unity.

| Khu vực | File hiện có | Thay đổi cần thực hiện |
|---|---|---|
| Dữ liệu đội hình | Formation/FormationData.cs | Danh sách entry 0–20, số thứ tự entry, Hero/cosmetic, tọa độ nullable; rulesetId, armyVersion, isDraft, revision, validationErrors. |
| Editor | Formation/FormationEditorController.cs và UI liên quan | Thêm/bỏ quân, chọn vị trí, lưu nháp/sẵn sàng, sao chép đội cũ; bỏ giả định đủ 16 ô theo class. |
| Danh sách và chọn đội | Formation/FormationCard.cs, FormationHeroSlot.cs, FormationSlotLayout.cs và Matchmaking/FormationSelectionUI.cs | Hiện đủ tối đa 20 quân và vị trí thực; chỉ cho đội server báo hợp lệ, đúng ruleset của trận. |
| Gọi API/phiên | Backend/HeroChessApi.cs | Header capability/version, DTO mới, lỗi theo từng entry, 426 yêu cầu cập nhật. |
| Queue/selection/socket | Backend/HeroChessOnlineDemo.cs, HeroChessOnlineDemo.AuthoredUI.cs | Catalog theo trận, phiên bản release, queue bị hủy, reconnect đúng snapshot. |
| Bàn cờ | Các presenter/actor đọc snapshot | Dựng số quân động bằng pieceId và position server; không suy class/vị trí từ thứ tự 16 slot. |
| Replay | Backend/HeroChessOnlineDemo.Replay.cs, UI/ReplayScreen.cs | Snapshot động; nút phân tích sau trận qua endpoint replay mới. |

Tên file chỉ là điểm cần kiểm tra, không bắt buộc tách thêm file hoặc viết lại toàn bộ UI.

## 2. Quy ước dữ liệu và bố trí

- Bàn có x=0..8, y=0..9. Đội hình lưu ở hướng Đỏ: y=0 là hàng sát người chơi, y=2 là hàng 3.
- Tướng đúng (4,0); Sĩ đúng (3,0) và (5,0).
- V3 cho phép Xe/Mã/Tượng ở y=0..1, Pháo ở y=0..2 và Tốt ở y=3. Bắt buộc có Tốt tại (4,3) khi lưu sẵn sàng. V2 giữ Pháo ở y=0..1 và Tốt ở y=2 với Tốt giữa tại (4,2).
- Không trùng giao điểm. Quân chưa đặt trong nháp gửi cả startX và startY bằng null, không gửi -1.
- Khi vào bên Đen, BE xoay vị trí thành (8-x,9-y). Unity dựng từ snapshot trận, không xoay dữ liệu lần hai.
- API vẫn dùng tên slotNo trong entries để tương thích. Ở armyVersion=2, đây là số thứ tự duy nhất 1..20, không còn quy định class. DB dùng cột entry_no. Slot kỹ năng vẫn 1..3.
- Trong trận dùng pieceId riêng của từng quân. Không dùng heroId làm khóa actor: nhiều Tốt được dùng cùng Hero.

| Class | Tối thiểu | Tối đa |
|---|---:|---:|
| GENERAL | 1 | 1 |
| ADVISOR | 2 | 2 |
| ELEPHANT | 0 | 4 |
| ROOK | 0 | 3 |
| CANNON | 0 | 4 |
| HORSE | 0 | 4 |
| SOLDIER | 3 | 7 |
| Tổng quân | 6 | 20 |

Ngân sách mặc định 50 SP, lấy giá trị thực từ server. Mỗi Tốt tính SP riêng. Không lặp Hero/nhân vật lịch sử giữa các entry, trừ trường hợp các entry lặp đều là Tốt. Không bắt buộc hai người phải chọn đội khác nhau.

## 3. Khởi động và xác định client tương thích

GET /api/v1/game-release trả null trước khi có release đầu tiên; sau đó trả id, rulesetId, version, schemaVersion, minClientVersion, configuration, changelogTitle, changelogBody, publishedAt.

Client đã thực sự hỗ trợ Army v2 gửi các header sau khi gọi API gameplay:

~~~http
X-HeroChess-Capabilities: army-v2
X-HeroChess-Client-Version: 2.0.0
Authorization: Bearer <access-token>
~~~

2.0.0 chỉ là ví dụ; dùng phiên bản build thực tế, phải so được theo System.Version của BE và đạt minClientVersion. Không thêm capability vào client cũ chỉ để vượt chặn.

Khi nhận HTTP 426 / CLIENT_UPDATE_REQUIRED: hiển thị yêu cầu cập nhật, không gửi lặp lệnh. Trận đã tạo kiểm theo yêu cầu client của release riêng; release mới không tự nâng yêu cầu của trận cũ.

## 4. Catalog và đội hình

Ngoài trận: GET /catalog và GET /lineups dưới prefix /api/v1. Catalog trả ruleset.config.armyDeploymentVersion bằng 2 hoặc 3 để chọn vùng triển khai.

Khi selecting hoặc reconnect vào trận: tải GET /catalog?matchId=<id> và GET /lineups?matchId=<id>. Chỉ participant được đọc ngữ cảnh này; server trả catalog và đội hình theo ruleset trận dù release đã hết active. Không lấy catalog hiện hành để ghi đè selection đang diễn ra.

Dùng armyVersion trên từng LineupDto để đọc đội 16 quân cũ hoặc entry động mới; không suy phiên bản của toàn bộ đội đã lưu từ catalog hiện hành. Response có isDraft, isValid, totalSp, budget, revision và validationErrors. isValid=false có thể do đội thuộc release cũ; hiển thị lý do và thao tác sao chép khi ngoài trận.

Tạo/sửa dùng POST /lineups hoặc PUT /lineups/<id>. PUT bắt buộc expectedRevision:

~~~json
{
  "name": "Đội thử nghiệm",
  "rulesetId": "<ruleset-id>",
  "expectedRevision": 3,
  "isDraft": true,
  "entries": [
    {"slotNo": 1, "heroId": "<general-id>", "cosmeticId": null, "startX": 4, "startY": 0},
    {"slotNo": 2, "heroId": "<hero-id>", "cosmeticId": null, "startX": null, "startY": null}
  ],
  "skills": [{"slotNo": 1, "skillId": "<skill-id>"}]
}
~~~

Đây là ví dụ nháp chưa hoàn tất, không dùng được để vào trận. Nháp được thiếu quân/skill/vị trí nhưng các thao tác lưu thông thường vẫn kiểm ownership, trùng quân, trùng vị trí, SP và giới hạn tối đa. Sẵn sàng cần đủ điều kiện và 3 skill khác nhau; tối đa 1 skill phe, yêu cầu 5 Hero không phải Tốt cùng phe. Tốt không cần cùng cosmetic.

Chỉ dùng thao tác sao chép khi muốn tạo bản mới, ví dụ chuyển từ ruleset khác. POST /lineups/<id>/copy-to-current không có body: giữ đội gốc, tạo đội nháp mới, khi đích là v3, đội v1 lấy vị trí chuẩn theo slot, đội v2 chuyển Tốt đã đặt từ y=2 lên y=3 cùng cột, giữ nguyên các vị trí khác và các ô chưa đặt. Đội v3 giữ nguyên vị trí. Bản sao có thể vẫn chứa Hero bị tắt hoặc vượt budget mới: phải cho xem/bỏ/thay quân và hiển thị lỗi; không coi copy thành công là ready. Lưu lại ID/revision mới từ response.

Lỗi 409 STALE_REVISION: tải lại dữ liệu, không tự ghi đè. Hiển thị lỗi 422 INVALID_LINEUP theo danh sách details, gắn slotNo vào đúng entry. Các mã thường gặp: POSITION_REQUIRED, INCOMPLETE_POSITION, INVALID_DEPLOYMENT, DUPLICATE_POSITION, GENERAL_SCREEN_REQUIRED, CLASS_COUNT_*, DUPLICATE_HERO, DUPLICATE_CHARACTER, SP_BUDGET_EXCEEDED, HERO_SP_OUT_OF_RANGE, HERO_NOT_OWNED, SKILL_UNAVAILABLE, FACTION_REQUIREMENT_NOT_MET.

## 5. Thay đổi release, queue và trận

- Thông báo WebSocket: type=game.release_changed, payload là metadata release công khai. Socket dùng luồng ticket hiện có POST /ws-ticket rồi /ws/v1; không đưa Bearer token lên query string.
- Thông báo chỉ là tín hiệu: GET /game-release để xác nhận, sau đó nạp catalog/lineups đồng bộ. Có GET dự phòng khi reconnect hoặc trở về sảnh, đề xuất 30 giây khi ở sảnh; không tăng tần suất poll state trận.
- Nếu hai lần tải gặp publish liên tiếp, kiểm rulesetId catalog khớp release mới trước khi gán UI.
- Vé queue của release cũ có thể trả status=release_changed. Dừng tìm, báo luật đã đổi, tải lại đội hình; người chơi kiểm/sao chép đội rồi tìm lại.
- Selecting và active giữ cấu hình lúc tạo; không reset đồng hồ hoặc đổi SP theo thông báo release mới. Thời gian chọn đội lấy selectionExpiresAt và serverNow của API selection (kèm rulesetId), thời gian lượt theo turnDeadlineAt/serverNow; không tự hardcode 90/120 giây.
- Hai bên không được xem đội hình đối phương trước khi trận bắt đầu; giữ luồng lộ command skill theo API selection. Không suy dữ liệu bị ẩn là đội rỗng rồi ghi ngược lên server.
- INVALID_OPENING: BE không start nếu Tướng đang bị chiếu hoặc Đỏ không có hành động hợp lệ. Mở lại chọn/xác nhận đội, hiện thông báo bố trí cần sửa. Không coi đây là thua hoặc trừ Elo.
- Custom/rematch tạo trận mới theo release hiện hành và cần đội hợp lệ; không dùng lại snapshot đội cũ như một đội đã tự động hợp lệ.

## 6. Bàn cờ, bot, kết thúc

- Tạo/hủy actor theo danh sách pieces và pieceId. Kiểm đủ 6..20 quân mỗi bên, 40 toàn bàn. Dùng class/heroId/position/side từ snapshot; không index theo 16 quân mặc định.
- Bot do BE phản chiếu thành phần và vị trí đội người chơi. Unity không tạo lại đội bot hoặc tính nước đi.
- Giới hạn mặc định 150 hành động tổng hai bên. Release mới hết giới hạn thì hòa; kết quả kết thúc trực tiếp của hành động cuối được ưu tiên. Snapshot cũ vẫn có thể dùng policy so SP. Dùng result/endReason server, không tự chốt kết quả.
- Board cosmetic/bộ quân vẫn là ngoại hình. Không biến lựa chọn UI trong builder thành ràng buộc Hero hoặc SP mới.

## 7. Lam Sơn và phân tích replay

BR-FAC-10 · Đọc parameters.supportTurns trong kỹ năng của trận. Với cấu hình 5/15/3, hỗ trợ kéo dài 5 lượt chung kể cả lượt kích hoạt, hồi 15 lượt và dùng tối đa 3 lần. Giữ bên đi và hạn chót, cập nhật version, cho đi hoặc ăn quân ngay. Chỉ người kích hoạt xem được gợi ý. Khi kết nối lại, lấy trạng thái mới nhất từ server.

BR-FAC-09 · Trận cũ có state.forecastReview vẫn hiện nút kết thúc dự báo. Không tự đổi snapshot cũ theo luật mới. Không dùng mô tả ở Admin để quyết định giao diện trong trận.

Phân tích sau trận dùng API đã có trên GitHub, tiếp tục được BE hợp nhất:

~~~http
GET /api/v1/matches/<id>/replay/<sequence>/analysis
~~~

Chỉ participant của trận completed được gọi. Hiện hỗ trợ move và active di chuyển Quang Trung; command skill/active khác có thể trả REPLAY_ACTION_UNSUPPORTED. Không gọi tự động cho mọi nước khi mở replay; chỉ tính khi người dùng yêu cầu.

Response: played và recommended chứa score nullable, variation, escapedCapture, threatenedPieceIds, completed; bên ngoài có comparedOptions, nodes, budgetExhausted, profileVersion. Mỗi variation step có side, action, pieceId, heroName, from, to, capturedPieceIds.

profile hiện tại selective-replay-three-ply-v1: xét một số nước ứng viên, phản ứng đối phương và nước tiếp theo; trần 180 node, ngân sách mềm 500 ms. Đây là best-found trong phạm vi đã xét, không khẳng định tối ưu hoặc xác suất thắng. Khi completed=false / score=null, không tự thay thành 0 hoặc kết luận nước đi kém. Xử lý busy/rate-limit bằng thông báo thử lại theo Retry-After.

Khi đổi nước/trận/phiên hoặc đóng màn, bỏ kết quả request cũ. Không dùng endpoint này làm gợi ý trực tiếp trong Ranked đang chơi.

## 8. Changelog và thông số

GET /game-releases/changelog trả tối đa 100 release đã phát hành, mới trước. Dựng màn cập nhật từ version, publishedAt, changelogTitle, changelogBody; render plain text hoặc định dạng đã xử lý an toàn. Chưa có phân trang.

Configuration gồm setupBudget, heroSpMaximum, turnSeconds, actionLimit, queueSeconds, selectionSeconds, eloWindow, eloKFactor, winnerCoinReward, drawCoinReward. Các giá trị đổi trên Admin có hiệu lực sau publish. Client hiển thị thông tin, BE vẫn tính và xác thực luật.

## 9. Checklist bàn giao Unity

1. Lưu nháp trống, thiếu skill/vị trí; lưu ready đúng 6/16/20 quân. Lỗi không làm mất nội dung đang chỉnh.
2. Chặn quân sai vùng/trùng ô, thiếu Tốt chắn, thừa class, trùng nhân vật, vượt SP hoặc không sở hữu.
3. Đội cũ được xem/copy, giữ ID cũ; bản copy dùng ID/revision mới và không tự ready.
4. Ranked/Bot/Custom/rematch đi hết luồng với hai đội khác số quân và vị trí; snapshot và actor khớp, gồm Tốt lặp Hero.
5. Publish khi đang queue, selecting, active, reconnect và sửa nháp. Trận đã tạo giữ luật; lần tìm/ván mới dùng luật mới.
6. Client cũ nhận yêu cầu update; client đủ phiên bản vào được trận. Không tự khai capability khi chưa hỗ trợ.
7. Khai cuộc không hợp lệ quay lại chọn; hết action limit đúng policy và settlement chỉ một lần.
8. Replay 40 quân, tua/Undo, phân tích nước hợp lệ, unsupported/busy, đổi nước trong lúc chờ; không có hint trong trận active.
9. Nhận socket và thử socket mất kết nối để xác nhận GET dự phòng; đồng hồ lấy serverNow/deadline.

Trước bàn giao cần build và chạy Editor/thiết bị thực, kiểm API staging tương thích. Army v2 đã được phát hành với frontend 2D trước Unity theo lựa chọn người dùng; đây không phải bằng chứng Unity đã hỗ trợ. Không bật capability để vượt chặn trên client 16 quân chưa sửa. Các lần phát hành tiếp theo phải kiểm tương thích với các client thực tế được phép sử dụng.
