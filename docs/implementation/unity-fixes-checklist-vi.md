# HeroChess • Danh sách sửa lỗi và kiểm thử Unity

Ưu tiên sửa **U01** trước khi thử lưu đội hình bốn hàng. Các đường dẫn Unity bên dưới tính từ `Assets/HeroChess/Scripts/Runtime/`. Số dòng dùng để tra cứu trên bản đã rà soát, ưu tiên tìm theo tên hàm khi code thay đổi.

| Mã | Ưu tiên | Việc cần làm | Trạng thái |
|---|---|---|---|
| U01 | P0 | Chặn ô giữa cung và báo đúng quân bị lỗi | Chờ sửa |
| U02 | P1 | Hiển thị lý do hòa khi chạm giới hạn hành động | Chờ sửa |
| U03 | P1 | Cập nhật hướng dẫn bố trận, Lam Sơn và thưởng | Chờ sửa |
| U04 | P2 | Xử lý phiên bản bố trận chưa hỗ trợ | Chờ sửa |
| T01–T08 | P1 | Kiểm thử tích hợp với BE | Chưa chạy trên Unity |

## U01 · Chặn ô giữa cung khi xếp đội hình

**Cách tái hiện.** Với bố trận phiên bản 3, chọn Xe, Mã, Tượng hoặc Pháo rồi đặt ở cột 5, hàng 2 tính từ phía mình. Unity đang coi ô này là hợp lệ. BE từ chối lưu với mã `PALACE_CENTER_OCCUPIED` theo BR-DEP-11.

**Vị trí sửa**

- `Formation/ArmyDeploymentRules.cs` dòng 41 và 95, hàm `CanPlace` và `Validate`.
- `Formation/FormationEditorController.Army.cs` dòng 271 tô ô hợp lệ. `Formation/FormationEditSession.cs` dòng 84–97 kiểm tra đặt và đổi chỗ. Hai nơi này đã gọi `CanPlace`, nên sửa điều kiện chung một lần.
- Đối chiếu [ArmyDeployment.cs](../../HeroChess.Rules/ArmyDeployment.cs) và [LineupValidator.cs](../../HeroChess.Api/Services/LineupValidator.cs).

**Cách sửa**

1. Dùng điều kiện chung `Version == 3 && x == 4 && y == 1` để nhận biết ô cấm. Tọa độ tính từ 0 theo phía người xếp đội. Dùng phiên bản bố trận `armyDeploymentVersion`, tách biệt với phiên bản dữ liệu `armyVersion`.
2. Trong `CanPlace`, loại ô này trước khi xét loại quân. Kiểm tra cả thao tác đổi chỗ để quân bị đổi cũng phải có đích hợp lệ.
3. Trong `Validate`, kiểm tra ô cấm trước khi trả lỗi chung `INVALID_DEPLOYMENT` cho các quân trên. Gắn `PALACE_CENTER_OCCUPIED` với `slotNo` của quân vi phạm. Áp dụng cả nháp và sẵn sàng. Mỗi quân chỉ hiện một lỗi vị trí cho tình huống này.
4. Khi BE trả cùng mã, đánh dấu quân và hiện “Hãy để trống ô giữa cung ngay trước Tướng (cột 5, hàng 2).” Giữ nội dung đang sửa để người chơi chuyển quân hoặc gỡ vị trí rồi lưu nháp.

| Ô trên cột 5 | Tọa độ | Bố trận phiên bản 3 |
|---|---|---|
| Hàng 1 | `(4,0)` | Tướng |
| Hàng 2 | `(4,1)` | Bắt buộc để trống |
| Hàng 3 | `(4,2)` | Có thể đặt Pháo |
| Hàng 4 | `(4,3)` | Phải có Tốt khi đội sẵn sàng |

**Nghiệm thu**

- [ ] Không tô sáng ô cấm. Không thể đặt trực tiếp hoặc đổi chỗ để quân lọt vào ô này.
- [ ] Đội cũ có quân ở ô cấm mở được để sửa. Sau khi chuyển quân sang ô hợp lệ, lưu và tải lại đúng vị trí.
- [ ] Bố trận phiên bản 2 vẫn dùng ba hàng. Nước đi trong trận và replay không chịu giới hạn đặt quân trước trận.

## U02 · Hiển thị lý do hòa

Trong `Backend/HeroChessOnlineDemo.cs`, hàm `PrettyReason` khoảng dòng 3573, thêm nhánh sau vào `switch`. Hiện tại nhánh mặc định trả nguyên mã tiếng Anh lên giao diện.

```csharp
case "action_limit_draw":
    return "Hòa do đạt giới hạn hành động";
```

Giữ `action_limit` và `action_limit_sp` cho trận cũ. Đọc kết quả từ `result` hoặc `outcome`. BE áp dụng chính sách của từng trận trong [MatchTurnRules.cs](../../HeroChess.Api/Services/MatchTurnRules.cs).

- [ ] Màn hình kết quả và replay hiện thông báo tiếng Việt khi nhận `action_limit_draw`.
- [ ] Replay cũ có `action_limit_sp` vẫn phân biệt thắng, thua và hòa.

## U03 · Cập nhật hướng dẫn trong game

Sửa `UI/GuideScreen.cs` khoảng dòng 43, 51, 76 và 85. Có thể dùng trực tiếp các câu sau.

| Mục | Nội dung đề xuất |
|---|---|
| Đặt quân bốn hàng | Để trống ô ngay trước Tướng ở cột 5, hàng 2. Đặt một Tốt ở cột 5, hàng 4. |
| Lam Sơn Quân Lược | Sau khi bật Lam Sơn, bạn vẫn đi quân trong lượt này. Trong thời gian hiệu lực, bạn có thể xem quân bị đe dọa, ô có rủi ro và gợi ý ăn quân có lợi. Ô không có cảnh báo vẫn có thể nguy hiểm. |
| Giới hạn hành động | Với luật hòa khi chạm giới hạn, nếu hai bên chưa phân thắng thua khi đạt giới hạn hành động của trận, ván đấu kết thúc hòa. |
| Đấu xếp hạng | Khi trận kết thúc, xem số Xu thực nhận và thay đổi Elo ở màn hình kết quả. |

- [ ] Bỏ các số cố định 150 hành động, 10 Xu thắng và 5 Xu hòa nếu không đọc được cấu hình tương ứng. Nếu hiển thị số trong trận, lấy theo phiên bản luật của trận đó.
- [ ] Thẻ kỹ năng trong trận cũ vẫn dùng mô tả dự báo nếu snapshot thiếu `supportTurns`. Giữ luồng hỗ trợ trực tiếp khi giá trị này dương.

## U04 · Phiên bản bố trận chưa hỗ trợ

`Formation/ArmyDeploymentRules.cs` dòng 18, hàm `VersionFrom`, đang quy mọi giá trị khác 2 về 3. Kiểm tra thêm nơi nhận catalog ở `Backend/HeroChessOnlineDemo.Connection.cs` dòng 117 và `CurrentFormationArmyVersion` trong `Backend/HeroChessOnlineDemo.AuthoredUI.cs`.

- [ ] Nhận 2 hoặc 3 thì dùng đúng vùng triển khai tương ứng. Giữ riêng cách đọc dữ liệu cũ thiếu trường phiên bản.
- [ ] Giả lập catalog có `armyDeploymentVersion = 4`. Khóa lưu và đăng ký đội theo phiên bản chưa hỗ trợ, giữ dữ liệu đang sửa và báo “Vui lòng cập nhật trò chơi để sử dụng luật bố trận mới.”
- [ ] Kiểm tra lại catalog sau cập nhật. Không tự đổi đội cũ thành đội 16 quân.

## T01–T08 · Kiểm thử tích hợp

Các mục sau cần chạy trên bản Unity kết nối BE thử nghiệm. Chỉ ghi nhận lỗi khi kết quả thực tế khác mong đợi. Dùng hai tài khoản cho PvP và phòng riêng.

| Đạt | Mã | Thao tác | Kết quả mong đợi |
|---|---|---|---|
| [ ] | T01 | Với luật mặc định, thử 9 quân, 10 quân gồm 1 Tướng + 2 Sĩ + 7 Tốt, rồi đổi 2 Tốt thành 2 Tượng khác nhân vật. Giữ đủ kỹ năng và đúng SP, vị trí. | Đội 9 quân chỉ lưu nháp. Đội 10 quân toàn Tướng, Sĩ, Tốt báo thiếu 2 quân hỗ trợ. Đội có 2 Tượng lưu sẵn sàng được. |
| [ ] | T02 | So sánh hai biến thể Tượng cùng cơ chế đi chéo, lần lượt có `maxSteps` bằng 2 và 4. Chọn thế cờ có đường đi trống. | Các ô được phép chọn khớp với `/legal-actions` của BE, kể cả khi có vật cản hoặc Tướng bị đe dọa. |
| [ ] | T03 | Đang chỉnh đội chưa lưu thì nhận `game.release_changed`. Mở lại sảnh và kiểm tra một trận tạo trước khi đổi luật. | Giữ nội dung chưa lưu đến khi người chơi xác nhận. Đội mới dùng SP và giới hạn mới. Trận cũ giữ nguyên cấu hình. |
| [ ] | T04 | Bật Lam Sơn, ngắt mạng rồi vào lại. Thử cả bên Đỏ và Đen. | Khôi phục đúng lượt còn lại, đúng hướng bàn cờ và chỉ hiện gợi ý cho người dùng kỹ năng. Không cho dùng thêm kỹ năng trong lượt kích hoạt. Lỗi tải gợi ý vẫn cho phép đi quân hợp lệ. |
| [ ] | T05 | Bắt đầu hoặc tái đấu phòng riêng khi một người thiếu đội hợp lệ. Sau đó chọn lại đội và thử tiếp. | Hiện đúng người cần sửa đội khi BE xác định được. Không vào bàn khi bị từ chối. Có thể bắt đầu sau khi cả hai đủ điều kiện. |
| [ ] | T06 | Thử khai cuộc bị BE trả `INVALID_OPENING`, sau đó đổi đội hoặc hủy. | Tải lại màn chọn đội. Nếu hủy trước khi bắt đầu, hiện “Đã hủy”, không hiển thị thắng thua, thưởng Xu hay biến động Elo. |
| [ ] | T07 | So sánh kết quả Ranked bình thường và trận ngắn được ghi nhận để Admin xem xét. | Hiển thị Xu và Elo theo dữ liệu BE sau khi chốt kết quả. Không tự suy ra bị phạt từ thời lượng trận. Chỉ tính chênh lệch Elo khi có cả `eloBefore` và `eloAfter`. |
| [ ] | T08 | Mở replay cũ và mới. Thử nước trung tính, nước có lỗi, phản hồi 429 và chuyển trận khi đang tải. | Đọc đúng luật từng trận. Nước trung tính không bị gán lỗi. Nước có bằng chứng hiển thị nhận xét và phương án thay thế nếu có. Tôn trọng `Retry-After`, bỏ phản hồi của trận trước. |

**Lưu ý cho T07.** [RankedFairPlay.cs](../../HeroChess.Api/Services/RankedFairPlay.cs) ghi nhận trường hợp đáng chú ý cho Admin. Việc ghi nhận này không tự động hủy thưởng hoặc Elo. [SettlementService.cs](../../HeroChess.Api/Services/SettlementService.cs) xử lý kết quả thực nhận.

Khi báo lỗi, ghi mã mục, phiên bản Unity, phiên bản luật, bước tái hiện, kết quả thực tế và ảnh hoặc mã lỗi BE. Với lỗi trong trận, thêm mã trận và màu quân.

### Tài liệu đối chiếu

- [Đội hình, chọn đội và kết quả trận](unity-entry-count-vi.md)
- [Lam Sơn Quân Lược](unity-lam-son-support-vi.md)
- [Phân tích replay](unity-replay-analysis-vi.md)
