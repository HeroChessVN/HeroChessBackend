# Unity • Đội hình động, sao chép đội và kết quả trận

## Phân biệt phiên bản

Trong Assets/HeroChess/Scripts/Runtime, tách hai thông tin đang bị so sánh trực tiếp.

| Nguồn | Giá trị hiện tại | Cách dùng |
|---|---|---|
| GET /api/v1/catalog → armyVersion | 2 | Cấu trúc dữ liệu của đội mới. Dùng cùng giá trị với armyVersion của đội đã lưu theo luật này. |
| GET /api/v1/catalog → ruleset.config.armyDeploymentVersion | 3 | Luật bố trí bốn hàng. Phiên bản 2 dùng ba hàng. |
| GET /api/v1/lineups → từng đội → armyVersion | 2 | Dữ liệu danh sách entries động, dùng được với cả hai cách bố trí. |
| ruleset.id và rulesetId | GUID | Phải khớp khi sửa và chọn đội. |

### Dữ liệu mẫu từ GET /api/v1/catalog

Đây là trích đoạn minh họa sau khi BE mới được phát hành. Các ứng dụng đang kết nối BE cũ có thể chưa nhận được các trường mới.

```json
{
  "armyVersion": 2,
  "ruleset": { "setupBudget": 50, "config": { "armyDeploymentVersion": 3 } },
  "slots": [],
  "classes": [
    { "code": "SOLDIER", "minCount": 3, "maxCount": 7 },
    { "code": "ROOK", "minCount": 0, "maxCount": 3 }
  ]
}
```

- Với schema 2, đọc minCount và maxCount theo từng class. slots rỗng là hợp lệ. requiredCount có thể null hoặc vắng mặt. Khai báo kiểu int? khi đọc các trường số tùy chọn. Tổng SP bằng tổng heroes[].setupPoints của từng quân đã chọn, kể cả từng Tốt lặp lại. Dùng ruleset.setupBudget làm trần.
- Khi BE cũ chưa trả armyVersion nhưng armyDeploymentVersion là 2 hoặc 3, vẫn dùng schema 2 và giới hạn ở cuối tài liệu. Chỉ mở giao diện cố định khi armyVersion = 1, không có phiên bản bố trí động và có đủ 16 slot. Nếu thiếu catalog, hai phiên bản mâu thuẫn hoặc gặp phiên bản lạ, khóa lưu và yêu cầu tải lại.
- Giữ DeploymentArmyVersion = 2 cho schema. Gửi X-HeroChess-Capabilities = army-v2 và X-HeroChess-Client-Version theo bản cài thực tế. HTTP 426 yêu cầu cập nhật ứng dụng.
- Khi nhận game.release_changed, tải lại catalog và đội hình ở sảnh. Giữ nội dung chưa lưu cho đến khi người chơi đồng ý chuyển. Trận đã tạo dùng /catalog?matchId=... và /lineups?matchId=... của chính trận đó.

## Các điểm cần sửa

1. Backend/HeroChessOnlineDemo.AuthoredUI.cs — tách CurrentFormationArmyVersion khỏi phiên bản bố trí. Khi catalog có deployment 2 hoặc 3, tạo đội mới với schema 2. Sửa các phép so sánh ở tạo, sửa, sao chép, xem trước và lưu. Khi chọn trong trận, lấy catalog và danh sách đội theo cùng matchId để giữ luật đã chốt.
2. Formation/FormationData.cs, FormationRepository.cs, FormationEditorController.Army.cs và FormationEditorController.cs — dùng Entries.Count cho đội động. Không dùng SlotCount, heroIds.Length hoặc đủ 16 ô để bật lưu hay ra trận. Giữ 16 làm mẫu truyền thống. Cập nhật hướng dẫn cũ trong UI/GuideScreen.cs.
3. Formation/ArmyDeploymentRules.cs và màn hình bàn xếp quân — truyền phiên bản bố trí vào kiểm tra ô và vẽ đủ hàng. Tọa độ tính từ 0 phía người chơi. Tướng (4,0), Sĩ (3,0) và (5,0). Bản 3 đặt Tốt ở y=3, bắt buộc (4,3), Pháo ở y=0..2, Xe/Mã/Tượng ở y=0..1. Bản 2 giữ Tốt y=2, chắn (4,2), Pháo y=0..1. Không tự đổi tọa độ trận cũ.
4. Backend/FormationLineupContract.cs — POST /api/v1/lineups hoặc PUT /api/v1/lineups/{id} gửi rulesetId hiện hành, name, isDraft, entries và skills. PUT kèm expectedRevision. Chỉ gửi quân đã chọn với slotNo duy nhất từ 1 đến 20, heroId, startX và startY. Không chèn quân rỗng cho đủ 16. Mỗi skill có slotNo và skillId.
5. Chỉ cho chọn đội khi isValid=true, isDraft=false và đúng ruleset. Khi HTTP 422 INVALID_LINEUP, đọc từng details[].code và message. RULESET_UNAVAILABLE yêu cầu tải lại catalog và danh sách đội. Với đội cũ, cho người chơi chọn POST /api/v1/lineups/{id}/copy-to-current, mở bản nháp trả về, sửa rồi lưu sẵn sàng. Không tự ghi đè đội cũ.

### Kiểm tra khi chuyển từ ba hàng sang bốn hàng

- Trong `HeroChessOnlineDemo.AuthoredUI.cs`, đọc `CurrentFormationArmyVersion` từ `catalog.armyVersion`. Truyền riêng `ruleset.config.armyDeploymentVersion` cho trình xếp quân. Không đổi hằng schema thành 3. Khi xem trước đội 6–16 quân, không suy đoán phiên bản bằng cách tìm slot lớn hơn 16.
- Trong `FormationLineupContract.cs`, giữ `armyVersion = 2` khi tạo, lưu và sao chép đội động. Khi xem trận cũ, dùng phiên bản bố trí của catalog gắn với trận đó.
- Thay hằng `Ranks = 3` trong `ArmyDeploymentRules.cs` bằng số hàng theo phiên bản bố trí. Dùng cùng giá trị cho số nút, vòng lặp và vị trí hiển thị trong `FormationEditorController.Army.cs` và `ArmyFormationPreview.cs`. Khi đổi phiên bản, tạo lại lưới 9 × 3 hoặc 9 × 4. Bàn chơi vẫn có 9 × 10 giao điểm.
- Thử Pháo tại (1,2) và Tốt tại (4,3) trên bản 3. Kiểm tra cả thao tác kéo thả, tự xếp, lưu và tải lại. Bản 2 phải từ chối hai vị trí này cho các quân tương ứng.

## BR-DEP-11 · Giữ trống ô giữa cung

Ở bố trí bốn hàng, khóa cột 5 hàng 2 theo góc nhìn của từng người chơi. Tọa độ gửi lên BE là (4,1) cho cả hai bên. Khi đổi sang bàn chung, vị trí tương ứng là (4,1) của Đỏ và (4,8) của Đen. Tốt ở cột 5 hàng 4 vẫn bắt buộc.

Trong ArmyDeploymentRules.cs, loại ô này khỏi vùng đặt, gợi ý tự xếp và thao tác chuyển quân. Kiểm tra cả khi lưu nháp và sẵn sàng. Nếu BE trả PALACE_CENTER_OCCUPIED, đánh dấu quân theo slotNo và báo “Để trống ô giữa cung ngay trước Tướng”. Cho phép bỏ vị trí của quân đó để lưu nháp hoặc chuyển sang ô khác trước khi ra trận. Đội cũ cần sửa nếu có quân chắn ô này. Không áp dụng vào nước đi trong trận, trận ba hàng hoặc replay.

## BR-OPN-05 · Trận chưa bắt đầu

Nếu BE trả INVALID_OPENING, hai bên chưa bắt đầu trận. Tải lại selection, cho phép chọn lại hoặc hủy. Khi hủy hay hết thời gian chọn đội, hiển thị trạng thái đã hủy. Không hiển thị thắng, thua, hòa, Xu thưởng hay thay đổi Elo. EloBefore có thể đã được ghi lúc ghép cặp. Chỉ hiển thị mức thay đổi khi có cả EloBefore và EloAfter.

## Chọn đội, bot và kết quả

- Khi chọn đội trong PvP, chỉ hiện kỹ năng chỉ huy đối thủ sau khi cả hai xác nhận. Không dùng danh sách quân rỗng của đối thủ để kết luận đội không hợp lệ.
- Khi tạo vé đấu máy, gửi `mode = bot` và `difficulty` là `easy`, `medium` hoặc `hard`. Bỏ qua độ khó sẽ dùng bot tương thích client cũ. Bot chạy trên máy chủ. Với nhiều trận, thời gian nhận phản hồi có thể dài hơn ngân sách tính nước.
- Trong `HeroChessOnlineDemo.cs`, lấy thắng, thua, hòa từ `result`. Cả `no_legal_actions` và `stalemate` đều hiển thị “Không còn hành động hợp lệ”. Đến lượt mà hết mọi hành động hợp lệ thì bên đó thua. Kiểm tra cả kỹ năng hợp lệ trước khi kết luận hết hành động.
- Hiển thị `action_limit_draw` là “Hòa do đạt giới hạn hành động”. Giữ `action_limit_sp` để đọc lịch sử cũ. Trận `cancelled` hiển thị “Đã hủy” ngay cả khi lý do là hết giờ chọn đội.

## Gửi lệnh và xử lý khi mất kết nối

Mỗi thao tác mới tạo một `commandId` bằng `Guid.NewGuid()`. Lấy `expectedVersion` từ trạng thái trận gần nhất do máy chủ trả về. Giữ nguyên ID và nội dung nếu cần gửi lại vì chưa nhận được phản hồi.

- HTTP 400 `INVALID_COMMAND` khi ID là UUID rỗng hoặc phiên bản âm. Kiểm tra dữ liệu lệnh trước khi gửi.
- HTTP 409 `COMMAND_ID_CONFLICT` khi dùng lại ID cho nội dung khác. Tải trạng thái trận và lịch sử trước khi cho thao tác mới.
- HTTP 409 `STALE_STATE` hoặc `TURN_DEADLINE_PASSED` yêu cầu đồng bộ lại bàn cờ và lượt hiện tại. Không tự gửi lại nước cũ với phiên bản mới.

Khi thử bằng hai client, ngắt kết nối sau khi gửi lệnh rồi kết nối lại. Đối chiếu hai bàn cờ và lịch sử để xác nhận chỉ có một hành động được ghi nhận.

## Tình huống cần phản hồi trên UI

| Tình huống | Hành vi |
|---|---|
| PUT gửi ruleset mới cho ID đội cũ | Với payload hợp lệ, BE trả 409 RULESET_MISMATCH. Đề nghị sao chép. Dùng ID và revision của bản sao cho lần lưu tiếp theo. |
| STALE_REVISION | Tải lại đội, cho người chơi xem bản mới trước khi tiếp tục sửa. |
| Đổi Hero | Xóa cosmeticId của quân vừa đổi, xóa startX và startY để đặt lại. Giữ slotNo. Không gỡ bộ quân hay bàn cờ của tài khoản. |
| Kỹ năng đã bị gỡ khỏi teamSkills | Đánh dấu ô bị lỗi và yêu cầu bỏ hoặc thay, kể cả khi lưu nháp. Đội sẵn sàng cần đủ 3 kỹ năng hợp lệ. BE trả SKILL_UNAVAILABLE nếu gửi ID cũ. |
| SP_BUDGET_EXCEEDED | Hiển thị một thông báo kèm SP đã dùng và ngân sách từ catalog. |
| action_limit_draw | Hiển thị “Hòa do đạt giới hạn hành động”. Đọc giới hạn của trận thay vì gắn cố định 150. |
| action_limit_sp | Trận cũ xét SP còn lại. Đọc result hoặc outcome để phân biệt thắng, thua, hòa. Không suy ra kết quả từ mã lý do. |

## Kiểm thử trên máy

| Thao tác | Kết quả |
|---|---|
| Catalog schema 2, bố trí 3, slots rỗng | Vẫn mở được đội hình động, vẽ bốn hàng |
| Bố trí có phiên bản lạ | Khóa lưu và yêu cầu cập nhật, không ép 16 quân |
| Sao chép đội sau khi đổi luật | ID mới ở trạng thái nháp, đội cũ giữ nguyên |
| Đổi Hero có skin, bỏ một kỹ năng đã bị gỡ | ID cosmetic cũ không gửi lại, có thể lưu nháp |
| Lưu nháp chỉ Tướng và hai Sĩ | Lưu được, chưa thể vào trận |
| Lưu sẵn sàng cùng ba quân dù đủ kỹ năng | Bị chặn, báo thiếu Tốt và chưa đủ 6 quân |
| Đủ 6 quân nhưng chỉ có 2 Tốt | Bị chặn theo CLASS_COUNT_SOLDIER |
| 1 Tướng, 2 Sĩ, 3 Tốt đúng vị trí, 3 kỹ năng khác nhau hợp lệ | Lưu sẵn sàng được nếu sở hữu đủ Hero và trong ngân sách |
| Thêm Xe thành 7 quân, đổi vị trí, tải lại | Đúng 7 quân, không yêu cầu đủ 16 |
| Quá 20 quân kể cả nháp | ENTRY_COUNT |
| Bản 3 đặt Xe, Mã, Tượng hoặc Pháo tại (4,1) | Chặn cả lưu nháp và sẵn sàng. Chuyển quân ra ô hợp lệ thì lưu được |
| Mở trận cũ dùng bố trí 2 | Vẫn thấy ba hàng và Tốt ở hàng 3. Không áp dụng BR-DEP-11 |
| Xem lại trận hết hành động | Hiện đúng bên thắng và thua. Không tự gán hòa |
| Đội sẵn sàng thiếu Tốt chắn | GENERAL_SCREEN_REQUIRED nếu không có Tốt ở ô bắt buộc |
| Đội 6 quân gặp đội 7 quân | Khi hai bên xác nhận, bàn có 13 quân nếu khai cuộc hợp lệ |

Giới hạn từng loại là 1 Tướng, 2 Sĩ, 3–7 Tốt, tối đa 3 Xe và tối đa 4 mỗi loại Mã, Pháo, Tượng. Đọc SP từ catalog. Ba kỹ năng chỉ huy có tối đa một kỹ năng phe và phải đạt điều kiện của kỹ năng đó. BE kiểm tra lại khi vào trận.
