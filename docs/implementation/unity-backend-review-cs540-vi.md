# HeroChess · Đối chiếu Unity với Backend và việc cần sửa

**Mốc kiểm tra** — Unity Version Control `cs:540` trên `/main/Thien`, Unity client `2.0.0`. Backend [a8f7b27 trên master](https://github.com/HeroChessVN/HeroChessBackend/tree/a8f7b272fd58d114d9119bf444c1a965bc2e217a). Đây là bản rà soát source, chưa chạy Unity, chưa tái hiện trên hai máy. Chưa xác nhận cấu hình release đang chạy trên production.

Đường dẫn Unity tính từ `Assets/HeroChess/Scripts/Runtime/`. Các file `HeroChessOnlineDemo.*.cs` và `HeroChessApi.cs` nằm trong `Backend/`. Số dòng theo cs:540. Khi đổi nhánh, tìm theo tên hàm. Nhánh Tân có cs:537 khóa ba vị trí xuất phát của Tướng và Sĩ. Đã thấy logic này trong cs:540. Cần kiểm tra lại trên nhánh thực sự dùng để build.

**Thứ tự làm** — U01–U03 trước demo. U04–U07 sửa xử lý dữ liệu và thông báo. U08–U09 là điều kiện phát hành hoặc tính năng tùy chọn. Không cần thay đổi luật để xử lý các mục này.

## P1 · Có thể làm gián đoạn demo hoặc khiến người chơi xác nhận sai

### [ ] U01 · Khách phòng riêng có đội hợp lệ nhưng không có đội để chọn

**Tái hiện.** Tài khoản B có đội sẵn sàng trên server. Đăng nhập B trên máy mới, chưa bấm “Mang vào trận”. Vào phòng của A. A đã chọn đội và bấm bắt đầu. Thử lại với B vừa bỏ chọn tất cả đội.

**Nguyên nhân.** BE kiểm tra đội hợp lệ của cả hai người trong `HeroChess.Api/Services/MatchmakingService.cs` dòng 217–241. Danh sách mang vào trận lại lưu riêng trên máy bằng PlayerPrefs trong `Formation/FormationRepository.cs` dòng 171–185. Chủ phòng qua `PrepareRoomMatch`, khách vào theo `JoinRoomFromLobby` và `ApplyRoom` trong `HeroChessOnlineDemo.PlayerApis.cs` dòng 251–272, 473–489, 531–552, 596–617. Khách có thể vào bước chọn đội với danh sách rỗng. `HeroChessOnlineDemo.MatchContext.cs` dòng 109–118 chỉ tự lấy đội thay thế khi luật trận khác luật sảnh. `Matchmaking/MatchFoundController.cs` dòng 175–188 hướng dẫn hủy trận.

**Sửa phía Unity.** Khi khách chưa chọn đội, hiện cảnh báo ngay trong phòng và tận dụng nút Chuẩn bị đội hình. Nếu đã đến màn chọn đội, cho mở danh sách các đội sẵn sàng của đúng ruleset trận khi danh sách cục bộ rỗng. Phân biệt đang tải, lỗi mạng, có đội nhưng chưa chọn, và thật sự không có đội. Không tự xác nhận, không tự ghi đè danh sách đã chọn.

**Đạt khi** B chọn được đội hợp lệ trong thời gian còn lại mà không cần A tạo lại phòng. Thử thêm tái đấu, đổi máy và trường hợp chỉ còn bản nháp. Khi chỉ có bản nháp, BE vẫn phải chặn.

### [ ] U02 · Giá xác nhận mua có thể khác số Xu thực trừ

**Tái hiện.** Mở hộp mua Hero giá 100 Xu. Giữ hộp mở, đổi giá trên Admin thành 150 Xu rồi xác nhận với ví đủ tiền. Lặp lại khi giảm giá, khi ví chỉ còn 120 Xu và với bàn cờ, bộ quân. Dùng tài khoản và dữ liệu thử.

**Nguyên nhân.** `Formation/HeroShopScreen.cs` dòng 746–756, 923–948, 1030–1043 giữ giá lúc mở hộp để tính số dư dự kiến và thông báo thiếu Xu. `HeroChessOnlineDemo.AuthoredUI.cs` dòng 209–238, 293–312, 369–391 gửi ID và khóa chống mua lặp. BE xử lý theo giá hiện tại trong `ShopService.cs` dòng 42–53, 83–94, 126 trở đi. Các DTO mua hàng trong `HeroChess.Contracts/ApiContracts.cs` có `charged` và `coinBalance`. Giao diện kết quả chưa dùng `charged` để đối chiếu.

**Unity làm ngay.** Làm mới giá trước khi mua. Nếu giá vừa thay đổi, hiển thị giá mới và yêu cầu xác nhận lại. Khi thành công hiển thị số Xu thực trừ và số dư BE trả về. Khi thiếu Xu lấy giá mới từ phản hồi nếu có, nếu thiếu thì tải lại cửa hàng. Không tính số dư cuối từ giá cũ.

**Cần BE phối hợp để bảo đảm tuyệt đối.** Tải lại giá vẫn có khoảng thời gian giữa đọc và mua. Đề xuất bổ sung giá đã xác nhận vào yêu cầu và kiểm tra trong giao dịch trước khi trừ ví. Nếu giá đổi, trả lỗi kèm giá mới. Đây là đề xuất API mới. Khi gửi lại giao dịch đã thành công bằng khóa cũ phải nhận biên nhận cũ. Không thu thêm Xu.

**Đạt khi** giá đổi không dẫn đến mua âm thầm với giá cao hơn. Lịch sử mua, thông báo và số dư khớp nhau. Thử mất phản hồi sau khi đã trừ ví.

### [ ] U03 · Báo đã tải lại danh mục dù hủy chọn đội hoặc tải dữ liệu thất bại

**Tái hiện.** Cho BE trả `409 CONTENT_VERSION_CHANGED` khi xác nhận đội. Lần đầu giả lập DELETE selection bị timeout. Lần sau cho DELETE thành công nhưng GET catalog hoặc lineups thất bại.

**Nguyên nhân.** `HeroChessOnlineDemo.cs` dòng 906–916 gọi `CancelMatch` rồi `RefreshFormationCatalog`, sau đó luôn báo đã tải lại nếu phiên đăng nhập chưa đổi. `CancelMatch` dòng 932–956 chỉ dọn trận trong callback thành công. `HeroChessOnlineDemo.AuthoredUI.cs` dòng 835–838 không chuyển kết quả từ `RefreshGameRelease` về nơi gọi. BE yêu cầu hủy lựa chọn cũ trong `MatchSelectionService.cs` dòng 81 và 182.

**Sửa phía Unity.** Trả kết quả từng bước. Nếu mất phản hồi hủy thì đọc lại trạng thái trước khi tiếp tục. Nếu trận còn chọn đội, cho thử hủy lại. Nếu đã hủy, chỉ báo đã tải mới sau khi cả catalog và lineups cùng đúng phiên bản. Dùng callback sẵn có của `RefreshGameRelease`. Không gửi lại xác nhận với dữ liệu cũ.

**Đạt khi** mỗi tình huống có thông báo đúng, có đường thử lại, không treo trạng thái bận và không tác động đến trận khác vừa mở.

## P2 · Validation, phục hồi và trải nghiệm

### [ ] U04 · Kỹ năng phe thiếu điều kiện vẫn có thể qua kiểm tra cục bộ

- `HeroChessOnlineDemo.AuthoredUI.cs` dòng 943–945, 1708–1749 đọc `minNonSoldierFactionHeroes`. Khi thiếu trường, `Number` trả 0 và `ValidateFactionSkills` trả chuỗi rỗng. `UI/GuideScreen.cs` dòng 41 lại ghi cố định 5.
- BE `FactionSkillEligibility.cs` dòng 18–33 yêu cầu số nguyên từ 1 đến 11. `LineupValidator.cs` kiểm điều kiện khi lưu. Đây là lệch xử lý metadata bất thường, chưa có bằng chứng catalog thật bị hỏng.
- Chỉ kiểm tra bắt buộc khi đã chọn kỹ năng phe. Thiếu, sai kiểu hoặc ngoài miền thì chặn trang bị, báo dữ liệu không hợp lệ và cho tải lại. Kỹ năng chung vẫn dùng bình thường. Hướng dẫn lấy ngưỡng từ kỹ năng được chọn hoặc hướng người chơi xem mô tả từng phe.
- Thử thiếu trường, 0, 12, chuỗi "5", ngưỡng 4 có 3 và 4 Hero cùng phe. Tốt không được tính. Kiểm cả lưu nháp và lưu sẵn sàng.

### [ ] U05 · Mã quà chưa giải thích đầy đủ phần thưởng bị bỏ qua và lỗi

- BE `AdminGiftCodeService.cs` dòng 250–308 trả danh sách Hero thực nhận và `rewards.skippedHeroIds`. Nếu toàn bộ Hero đã sở hữu và không có Xu, mã gói không bị tiêu thụ.
- `HeroChessOnlineDemo.PlayerApis.cs` dòng 377–403 đã hiển thị đúng phần thực nhận nhưng chưa giải thích phần bỏ qua. `HeroChessApi.cs` dòng 716–724 thiếu thông báo riêng cho một số mã.
- Thêm dòng “Đã sở hữu 1 tướng nên không nhận lại” khi danh sách bỏ qua có phần tử. Với `NO_REWARDS_AVAILABLE` báo đã có tất cả tướng và mã chưa bị dùng. Với `GIFT_CODE_NOT_ELIGIBLE` báo mã không dành cho tài khoản này. Với `GIFT_REWARD_UNAVAILABLE` báo phần thưởng tạm không khả dụng. Xử lý thêm `INVALID_GIFT_CODE` và `COIN_BALANCE_OVERFLOW`.
- Thử gói gồm Xu, một Hero mới, một Hero đã có. Sau đó thử gói toàn Hero trùng, không có Xu. Kiểm số dư, kho và trạng thái đổi mã.

### [ ] U06 · Replay tự thử lại vô hạn nếu server liên tục bận

- `HeroChessOnlineDemo.Replay.cs` dòng 662–707, `LoadReplayAnalysis`. Nhánh 429 có chờ Retry-After và dừng khi đóng replay, nhưng không tăng bộ đếm thất bại. Giới hạn ba lần chỉ áp dụng cho lỗi mạng và 5xx. BE có thể trả `REPLAY_ANALYSIS_BUSY` trong `MatchReadService.ReplayAnalysis.cs` dòng 76.
- Đề xuất giới hạn số lần 429 liên tiếp trên cùng trang. Hết giới hạn thì giữ các trang đã có, cho xem lại trận bình thường và hiện nút Thử lại. Đọc thành công thì đặt lại bộ đếm. Tiếp tục tôn trọng Retry-After.
- Thử 429 liên tục, 429 rồi 200, đóng replay khi đang đợi và chuyển sang trận khác. Không để kết quả trận trước ghi vào màn mới.

### [ ] U07 · Chuẩn hóa việc thử mua lại cosmetic sau timeout

- `HeroChessOnlineDemo.AuthoredUI.cs` dòng 223, 304, 380. Hero giữ khóa khi HTTP 408, bàn cờ và bộ quân lại xóa. `ClearPlayerApis` trong `HeroChessOnlineDemo.PlayerApis.cs` dòng 630 trở đi xóa khóa Hero, chưa thấy dọn cặp ID và khóa mua cosmetic tại đây.
- Áp dụng cùng quy tắc cho cả ba loại. Giữ khóa khi chưa biết kết quả, gồm lỗi mạng, 408, 429 và 5xx. Dọn khóa khi đã có kết quả chắc chắn hoặc khi đổi tài khoản. Không coi đây là bằng chứng bị trừ tiền hai lần. BE còn kiểm tra quyền sở hữu và khóa theo người chơi.
- Giả lập server đã xử lý nhưng client nhận 408. Lần thử lại cùng giao dịch phải dùng cùng khóa. Đăng nhập B mua cùng món phải dùng khóa mới.

## Điều kiện phát hành và phần tùy chọn

- **U08 · Nền tảng build.** `ProjectSettings/ProjectSettings.asset` dòng 150, 843–857 khai báo phiên bản 2.0.0 và `HEROCHESS_ARMY_V2` cho Standalone và WebGL. `HeroChessApi.cs` dòng 26–36, 271, 510–514 phụ thuộc define này để gửi hai header. Với bản PC hiện tại đã có define. Nếu build Android hoặc iOS, kiểm tra build profile thực tế trước khi bật hỗ trợ. Thiếu header hoặc phiên bản thấp hơn mức tối thiểu có thể nhận 426 từ `GameplayClientCompatibility.cs`. Không tự nâng phiên bản tối thiểu chỉ để thử.
- **U09 · Changelog tùy chọn.** Unity đã đọc `GET /api/v1/game-release` để đồng bộ luật. Chưa thấy lời gọi `GET /api/v1/game-releases/changelog` hoặc hiển thị `changelogTitle`, `changelogBody` trong source C#. Chỉ cần bổ sung nếu scope yêu cầu người chơi xem lịch sử cập nhật. Không chặn demo luật mới.

## Đã có xử lý trong source, cần giữ khi merge

| Luồng | Điểm đã đối chiếu | Nơi kiểm tra |
|---|---|---|
| Đội hình | Đọc giới hạn từ catalog, phân biệt nháp và sẵn sàng, Tốt chặn cột 5, cấm giữa cung, có kiểm trùng Hero và nhân vật. Trần Xe 3 không bắt buộc có Xe. Unity khóa thêm ba ô Tướng/Sĩ với quân khác kể cả nháp. BE có thể cho nháp thiếu quân, nhưng đội sẵn sàng vẫn phải đúng vị trí. | `Formation/ArmyDeploymentRules.cs`, `HeroChessOnlineDemo.AuthoredUI.cs` ↔ `ArmyDeployment.cs` |
| Ranked, Custom và Bot | Có kiểm đội trước ghép, xử lý đổi luật, khóa lựa chọn, nhận trạng thái của server và tách catalog trận khỏi sảnh. Xem riêng U01 và U03. | `HeroChessOnlineDemo.cs`, `HeroChessOnlineDemo.MatchContext.cs` ↔ `MatchmakingService.cs`, `MatchSelectionService.cs` |
| Lượt đầu, Lê Lai | Đọc sideToMove. Luật mới kiểm hai điểm góc hoặc tâm cung theo màu, không yêu cầu đứng cạnh nhau. Luật cũ theo snapshot. | `HeroChessOnlineDemo.HeroSkills.cs` dòng 55–75, `HeroChessOnlineDemo.cs` dòng 1337, 1448 ↔ `AdvisorHeroSkills.cs` |
| Lam Sơn | Kích hoạt vẫn được đi quân. Có khóa kỹ năng khác, đọc supportTurns, cooldownStartedAtTurn, hiện nguy cơ và gợi ý ăn. Thời gian tính theo chênh lệch turnIndex chung, gồm lượt kích hoạt. | `HeroChessOnlineDemo.CommandSkills.cs` dòng 683–706, 1057–1094 ↔ `MatchTurnRules.cs` |
| Phiên, kết nối và kết quả | Có refresh phiên, xử lý 426, WS ticket, board-ready, đọc trạng thái lại, phân biệt hòa giới hạn hành động và luật cũ. | `HeroChessApi.cs`, `HeroChessOnlineDemo.Connection.cs`, `HeroChessOnlineDemo.cs` |
| Ví, hồ sơ, bảng xếp hạng và replay | Có luồng làm mới sở hữu, xử lý kết quả quà, lịch sử và phân tích replay theo trang 6 nước. Cần xác nhận UI, dữ liệu và đồng hồ bằng build thật. | `HeroChessOnlineDemo.PlayerApis.cs`, `HeroChessOnlineDemo.Replay.cs`, `Backend/ReplayAnalysis.cs` |

## Checklist chạy trên bản build của nhóm

Dùng hai tài khoản thử, hai client, BE thử nghiệm. Khi báo lỗi ghi changeset, phiên bản client, rulesetId, matchId, màu, bước, kết quả thực và mã lỗi. Không chụp token. Các mục dưới đây chưa chạy trong lần rà soát này.

- [ ] Tài khoản mới có đội Starter và Hero đúng quyền sở hữu. Thử bấm Mang vào trận, đổi máy và thử U01.
- [ ] Với luật mặc định, thử 9/10/20/21 quân, tổng nhóm hỗ trợ 1/2, ngân sách 50/51 SP. Tách dữ liệu để mỗi lần chỉ sai một điều kiện. Mã/Tượng được đặt hàng 3 khi luật mới, Xe bị chặn.
- [ ] Ranked và Custom thử Đỏ 50 – Đen 47, Đỏ đi trước. Đỏ 50 – Đen 46, Đen đi trước. Đỏ 46 – Đen 50, Đỏ đi trước. Kiểm cả màu bàn, quyền bấm và đồng hồ sau reconnect.
- [ ] Lê Lai ở cột 4 hàng 1, Tướng cột 5 hàng 1. Luật mới chặn. Di chuyển Tướng đến tâm cung và tạo thế an toàn, lúc đó cho đổi. Thử hai màu, bị giữ chân và trường hợp đổi xong tự chiếu.
- [ ] Ghép hai đội tạo khai cuộc sai. Khi nhận INVALID_OPENING, cả hai bên chọn lại được, không tính Elo hoặc Xu. Hủy rồi ghép lại. Không dùng trường hợp chiếu hết sau nước đầu để thay cho thế sai ngay lúc mở.
- [ ] Lam Sơn chỉ hiện gợi ý cho chủ sở hữu. Thử reconnect ngay sau kích hoạt, đi quân, chờ hết hiệu lực, so với turnIndex và kiểm cooldown. Thử bot, undo và mở lại replay.
- [ ] Mất mạng khi vào bàn, gửi nước và kết thúc trận. Kiểm tra không áp dụng hai lần, đồng hồ và kết quả thống nhất. Mở lịch sử, bảng xếp hạng, kiểm lại Xu và Elo. Thử đổi tài khoản khi còn yêu cầu tải cũ.
- [ ] Chạy U02–U07 với dữ liệu thử. Đổi phiên bản luật trong lúc giữ trận cũ, xác nhận trận cũ dùng snapshot cũ, trận mới dùng luật mới. Thử 426 trên client không tương thích.

**Phạm vi kết luận.** Đã đối chiếu tĩnh các luồng Unity giao tiếp với BE. Chưa kiểm chứng từng prefab, model, animation, cấu hình Inspector, build thiết bị, độ trễ hoặc kết nối thật. Test EditMode có sẵn trong `Assets/HeroChess/Tests/EditMode/Editor/HeroChessLogicTests.cs` bao gồm giới hạn hệ quân, ô dành riêng và điểm đổi chỗ Lê Lai. Không đánh dấu các test này đã qua chỉ từ việc đọc source.
