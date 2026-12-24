# Unity · Bố trận, Lê Lai và quyền đi trước

## Nhận đúng phiên bản

- Sau khi nâng BE, tạo và phát hành bản luật mới từ Admin Web để bật thay đổi. Dùng bản nháp để kiểm tra cấu hình trước khi phát hành. Không sửa bản luật đã phát hành.
- Khi xếp đội, đọc GET /api/v1/catalog và kiểm tra ruleset.config.armyRulesVersion. Giá trị 2 bật luật mới. armyDeploymentVersion vẫn là 3 (bốn hàng). Khi đang trong trận, lấy catalog với matchId, dùng state.armyRulesVersion trong snapshot. Thiếu cờ hoặc nhỏ hơn 2 thì giữ luật cũ. Không dùng bản mới nhất để dựng lại replay cũ.
- Khi đổi phiên bản, tải lại catalog và kiểm tra lại đội. Dùng chức năng sao chép đội cũ sang bản hiện hành nếu nhận RULESET_UNAVAILABLE. Không tự sửa đội đã khóa.

## Người chơi mới và cập nhật phiên bản

- Bản web thử nghiệm gửi X-HeroChess-Client-Version 3.0.0 và X-HeroChess-Capabilities army-v2. Unity gửi đúng phiên bản build thực tế. Chỉ tăng phiên bản tối thiểu sau khi đã kiểm tra client. Khi nhận HTTP 426, đề nghị người chơi cập nhật và dừng gửi lại yêu cầu cũ.
- Sau đăng nhập, tải GET /api/v1/catalog và GET /api/v1/lineups. Với luật mới, server tạo sẵn một đội cho tài khoản mới. Hiển thị đội nhận được, tránh tự tạo lần hai. Đọc isOwned từ catalog kể cả khi người chơi chưa từng mua Hero.
- Với catalog chuẩn, người mới sở hữu 17 Hero. Đội đầu gồm 16 quân, 45 SP và Khiên, Thành, Rào. Khi Admin đổi SP, giới hạn hoặc Hero miễn phí, số quân và chi phí có thể thay đổi. Không kiểm tra cứng 16 quân hay 45 SP trên Unity.
- Tài khoản cũ được cấp bù Hero thiếu. Giữ các đội đã lưu. Kiểm tra lại quyền sở hữu sau khi tải lại catalog. Thử Trần Bình Trọng (Tượng), Lê Lai (Sĩ), Lý Văn Bưu (Mã) với ba mẫu ở mục 19 của docs/TODO.md.

## Xếp đội

Đọc classes[].minCount và maxCount theo code, không gán cứng giới hạn vào prefab. Tọa độ gửi lên luôn nhìn từ phía người xếp, x từ 0 đến 8, y từ 0 đến 3. BE tự xoay cho Đen.

| Hệ | Mặc định | Vị trí | Trường cấu hình |
|---|---|---|---|
| GENERAL | 1 | (4,0) | Cố định |
| ADVISOR | 2 | (3,0) và (5,0) | Cố định |
| ROOK | 0–3 | y = 0,1 | maxRooks |
| CANNON | 0–4 | y = 0,1,2 | maxCannons |
| HORSE | 0–6 | y = 0,1,2 | maxHorses |
| ELEPHANT | 0–6 | y = 0,1,2 | maxElephants |
| SOLDIER | 3–9 | y = 3, phải có (4,3) | minSoldiers, maxSoldiers |

Chỉ tô ô còn trống, chừa tâm cung (4,1). Không thêm xem trước nước đi. Chỉ Tốt được lặp Hero và nhân vật. Đọc minArmyPieces, maxArmyPieces, minMajorAndSupportPieces và ruleset.setupBudget. Mặc định 10–20 quân, ít nhất 2 Xe/Pháo/Mã/Tượng cộng lại và tối đa 50 SP. Giới hạn là trần, số Hero khác nhau mà người chơi sở hữu có thể thấp hơn.

Hiển thị CLASS_COUNT_<HỆ> kèm giới hạn từ catalog. Với INVALID_DEPLOYMENT, PALACE_CENTER_OCCUPIED, GENERAL_SCREEN_REQUIRED, DUPLICATE_HERO, DUPLICATE_CHARACTER, đánh dấu quân hoặc vị trí cần sửa. INVALID_OPENING khi ghép hai đội cần cho phép chọn lại theo phản hồi máy chủ.

## Lê Lai

Với le_lai.swap_general, dùng tọa độ toàn bàn trong state. Cả hai quân phải đứng ở hai điểm khác nhau trong tập (3,0), (5,0), (4,1), (3,2), (5,2) của Đỏ. Đen dùng cùng x và y thay bằng 9 − y. Cho đổi ngang, dọc, chéo giữa các điểm đó, bỏ qua quân trung gian. Tướng lúc xuất phát ở giữa cạnh nên chưa thể đổi. Tắt nút và giải thích khi sai điểm. Giữ kiểm tra lượt, trói, hồi chiêu và an toàn Tướng. Khi bị từ chối, dùng lại snapshot, không tự đổi vị trí, trừ lượt hoặc đặt hồi chiêu.

## Lượt đầu và đồng hồ

- Giữ màu đã nhận. Chủ phòng riêng vẫn là Đỏ. Không lộ đội đối phương khi chưa khóa xong. Sau khi cả hai xác nhận, BE tính SP thực dùng của từng bên từ đội đã khóa.
- Ranked và Custom chỉ cho Đen đi trước khi SP Đỏ trừ SP Đen lớn hơn 3. Ví dụ 50/47 → Đỏ, 50/46 → Đen, 46/50 → Đỏ. Đấu Bot vẫn người chơi đi trước.
- Lấy sideToMove từ snapshot active, kể cả sau chọn lại, reconnect hoặc kết thúc đếm ngược. Chỉ cho thao tác khi tới lượt và đã hết thời gian chờ mở trận. Dùng deadlineAt từ BE. Không suy ra lượt từ màu, chỉ số chẵn lẻ hay SP của các quân còn sống.
- Khi phát lại, bước start chứa stateAfter.sideToMove. Các bước tiếp theo dùng actorSide và snapshot tương ứng. Thử hai tài khoản với cả hai mức chênh 3 và 4, kiểm tra đồng hồ, mất kết nối, xem lại và đối chiếu màu người đi đầu.
