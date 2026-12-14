# Hero Chess · Nhân vật, Trait và SP tự động

Bản local 14/12/2026 · Đối chiếu snapshot `army-sp-2026.12.14` có 43 Hero đang bật và 1 Hero tắt. Không ghi đè bản đã phát hành.

## Thao tác trên Admin Web

1. **Hero → Nhân vật lịch sử**. Tạo tên, mã và tiểu sử. Dùng lại cùng nhân vật cho các biến thể khác hệ. Mã không đổi sau khi lưu. Mỗi lần ghi cần lý do.
2. **Hero → Hero Trait**. Chọn một trong 13 cơ chế có sẵn hoặc sao chép Trait. Đặt tên, mã riêng, mô tả và điền các tham số mở cho cơ chế đó. Bản sao có ID riêng. Muốn đổi cơ chế, tạo bản khác.
3. **Hero → Thêm Hero**. Chọn nhân vật, hệ và Trait nếu có. SP tự điền theo hệ và Trait. Có thể nhập giá khác kèm lý do, hoặc chọn Dùng mức tự động để khôi phục kết quả công thức.
4. **Chưa có model**. Để Hero ở trạng thái tắt, lưu và xem lại trong Bảng SP. Không nhập khóa của nhân vật khác để lách điều kiện. Không dùng model thay thế. Khi đã có model, đội Unity đóng gói tài nguyên và cập nhật danh sách nhúng `HeroChess.Api/Data/hero-models.json` bên BE. Tên khớp model có thể dùng khi khóa trống. Nếu có khóa thì khóa phải khớp.
5. **Phát hành**. Bật Hero hợp lệ. Trong Phiên bản luật, tạo nháp, chọn Nhập catalog đang soạn, kiểm tra thay đổi, điều chỉnh SP riêng trong nháp nếu cần, rồi phát hành theo quy trình nhóm. Nhập lại catalog sẽ thay dữ liệu cân bằng nháp bằng dữ liệu đang soạn. Kiểm tra kỹ các SP đã chỉnh riêng trước khi nhập lại.
6. **Kiểm tra**. Đối chiếu Bảng SP và Nhật ký thao tác. Phiên bản đang chạy quyết định SP khi xếp đội. Giá mua bằng Xu vẫn lấy từ cửa hàng. Tiểu sử dùng chung đọc trực tiếp từ hồ sơ nhân vật.

## Quy tắc vận hành

| Mã | Điều kiện và xử lý |
|---|---|
| BR-HERO-01 | Nhân vật lịch sử có mã và tên riêng. Một nhân vật có thể có nhiều biến thể Hero. |
| BR-HERO-02 | Hero ngoài Tốt cần nhân vật hợp lệ. Đã gắn nhân vật thì không chuyển sang người khác. |
| BR-HERO-03 | Thiếu model thì chỉ được lưu tắt. Bật bị từ chối bằng HERO_MODEL_REQUIRED. Bản tắt không được đưa vào lần nhập hoặc phát hành mới. |
| BR-HERO-04 | Với hệ thống đã phát hành, Hero mới phải có trong snapshot hiện hành và đang bật để mua, cấp tài khoản mới, cấp tay hoặc nhận từ Gift Code. Dữ liệu cũ chưa có release dùng catalog trực tiếp. |
| BR-HERO-05 | Đội hình và trận tra Hero theo phiên bản luật. Không viết lại lịch sử sở hữu hoặc snapshot trận cũ khi đổi danh mục. |
| BR-HERO-06 | Tối đa một Trait cho một Hero. Mỗi Trait chỉ thuộc một Hero. Gỡ trước khi dùng lại hoặc sao chép để dùng cùng cơ chế. Server chặn sai hệ, sai loại, mã lạ và tham số thừa, thiếu hoặc sai miền. |
| BR-HERO-07 | Sửa Trait phải gửi revision hiện hành. Xóa nhân vật hoặc Trait chưa được tham chiếu bởi Hero hoặc snapshot. Thao tác ghi có lý do, người thực hiện và nhật ký. |

API dưới `/api/v1/admin` gồm GET `hero-workshop`, POST `characters` hoặc `hero-traits`, PUT và DELETE theo ID. DELETE cần lý do. POST `heroes` hoặc PATCH `heroes/{id}` nhận `traitId`. PATCH với `clearTrait=true` gỡ liên kết. Quản lý nội dung dùng quyền Hero, phát hành dùng quyền ruleset.

### Trait cấp 2

Admin điều chỉnh tham số của cơ chế có handler. Cơ chế mới cần lập trình và kiểm thử riêng. Tham số không xuất hiện trong form do engine quy định cố định. Ví dụ, không thể bật xuyên quân bằng cách thêm trường JSON tùy ý. Ba cơ chế Tượng đi chéo cho phép chỉnh tầm lần lượt 2–4, 2–4, 1–2 ô. Quang Trung cho phép 2–4 ô. Hồi chiêu và thời lượng dùng đơn vị lượt. Khiên cho Tướng cần thời lượng từ 2 và hồi chiêu lớn hơn thời lượng. Nội dung có hiệu lực trong trận phải đi qua snapshot.

## Tính SP và phát hành

| Thao tác | Cách xử lý |
|---|---|
| Tạo Hero hoặc thay, gỡ Trait | Form tự điền điểm. BE tự tính nếu không gửi `setupPoints` hoặc gửi null. Giá nhập tay trong cùng yêu cầu được ưu tiên sau khi kiểm tra giới hạn và lý do. |
| Đổi tham số của Trait đã gắn | Thay tầm, hồi chiêu hoặc thời lượng trong Hero Trait hoặc màn thời lượng sẽ tính lại SP của Hero trong catalog. Nhập lại mức thủ công sau khi chỉnh Trait nếu cần. |
| Sửa tên, mô tả, niêm yết hoặc gửi lại cùng Trait | Giữ nguyên SP đã chốt khi không yêu cầu đổi giá. |
| Tạo nháp phiên bản | Kế thừa bản đang hoạt động. Nhập catalog nếu muốn lấy nội dung đang soạn. Kiểm tra bảng thay đổi SP trước khi phát hành. |
| Lưu SP trong nháp | Yêu cầu lý do và revision hiện hành. Không đổi catalog hoặc trận ngay tại bước lưu. |
| Phát hành | Khóa các Hero liên quan, kiểm tra xung đột, đồng bộ SP của Hero có trong bản phát hành và SP nền của hệ quân, chuyển luật đang chạy trong cùng transaction. Giá Xu và snapshot cũ giữ nguyên. |

### Chuyển từ bản army-sp-2026.12.14

Bản nháp mới chuyển các mức mặc định cũ của Xe thường 7 → 8, Xe Hoành Sóc và Xe Lý Thường Kiệt 8 → 9, Mã thường 4 → 3 nếu còn dùng mức cũ. Pháo thường vẫn 6, Pháo Lý Thường Kiệt vẫn 7. Không tự sửa bản đã phát hành. Admin có thể đặt lại mức khác ngay trong nháp. Sau lần phát hành đầu theo công thức v1, tạo nháp tiếp theo giữ giá đã chốt. Không tự cộng điểm Trait lần thứ hai.

- Nếu chỉ cần đồng bộ bản đang hoạt động, tạo nháp mới, kiểm tra mức giá, điền thông tin phiên bản và phát hành. Nếu đã tạo Hero hoặc sửa Trait trong danh mục, cần nhập catalog trước khi chốt giá.
- `SP_BASELINE_REQUIRED` báo nháp tạo bằng BE cũ thiếu mốc so sánh. Ghi lại chỉnh sửa riêng của nháp rồi nhập lại catalog và kiểm tra lại các giá đó.
- `SP_CATALOG_CHANGED` báo Hero đã thay đổi khác với thông tin dự kiến. Hệ thống trả HTTP 409 kèm mã Hero, không ghi đè dữ liệu. So lại phần thay đổi, nhập lại catalog rồi áp lại giá riêng cần giữ.
- Mức ghi đè được nhận biết qua yêu cầu ghi SP cụ thể và lưu lý do trong nhật ký. Dữ liệu cũ không có dấu ghi đè riêng nên cần rà lại các mức chuyển đổi trong nháp đầu tiên.
- Công thức chỉ điều chỉnh Setup Point. Chỉ số này độc lập với giá mua Hero bằng Xu.

## Công thức SP v1

`SP thô = gốc + max(0, hiệu ứng + tầm + thời lượng + hồi chiêu − điều kiện)`

`SP tự động = min(SP thô, trần SP của phiên bản)`

- Gốc lấy theo hệ. Tướng 0, Sĩ 1, Tượng 2, Xe 8, Pháo 6, Mã 3, Tốt 1. Mỗi Tốt đều tính điểm. Không có Trait thì chỉ tính gốc.
- Trọng số là đề xuất thiết kế để nhóm rà soát. Mở thêm hướng đi thường cộng 1. Vượt sông hoặc tương tác với vật cản cộng 2. Tầm xa, đổi chỗ hoặc đặt cọc cộng 3. Điều kiện giới hạn mục tiêu, cần vật cản, cần tích hiệu ứng hoặc cấm lặp cự ly được trừ 1 theo mẫu. Trọng số cụ thể nằm trong `HeroBalance.Templates`.
- Tầm bằng số ô tối đa trừ tầm mặc định của mẫu. Thời lượng bằng chênh lệch so với mẫu, chặn trong khoảng −1 đến +2. Hồi chiêu 1–2 lượt cộng 1, 3–5 cộng 0, 6–8 trừ 1, từ 9 trừ 2. Không có trường tương ứng thì đóng góp 0.
- Ví dụ Dã Tượng ở tầm 4 được 2 + 3 − 1 = 4 SP. Đổi tầm thành 3 giảm 1 SP. Thay đổi này cập nhật SP trong catalog để nhập vào nháp.

### Đối chiếu 44 biến thể

Cột Δ gộp điều chỉnh tầm, thời lượng và hồi chiêu. Cột điều kiện là số phải trừ. Trần dùng để đối chiếu là 10 SP.

| Hero | Hệ | Cơ chế | Gốc | Hiệu ứng | Δ | Điều kiện | Bản đã phát hành | Tự động |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|
| Bui Thi Xuan (tắt) | ADVISOR | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Lê Lai | ADVISOR | `le_lai.swap_general` | 1 | 3 | -1 | 1 | 2 | 2 |
| Mạc Đĩnh Chi | ADVISOR | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Nguyễn Bỉnh Khiêm | ADVISOR | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Nguyễn Lữ | ADVISOR | `advisor.king_step` | 1 | 1 | 0 | 0 | 2 | 2 |
| Nguyễn Nhạc | ADVISOR | `advisor.king_step` | 1 | 1 | 0 | 0 | 2 | 2 |
| Nguyễn Trãi | ADVISOR | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Trần Nhật Duật | ADVISOR | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Trần Thủ Độ | ADVISOR | `tran_thu_do.general_shield` | 1 | 2 | 0 | 1 | 2 | 2 |
| Đinh Lễ | CANNON | — | 6 | 0 | 0 | 0 | 6 | 6 |
| Lý Thường Kiệt | CANNON | `cannon.ly_thuong_kiet` | 6 | 2 | 0 | 1 | 7 | 7 |
| Nguyễn Văn Lộc | CANNON | — | 6 | 0 | 0 | 0 | 6 | 6 |
| Nguyễn Văn Tuyết | CANNON | — | 6 | 0 | 0 | 0 | 6 | 6 |
| Nguyễn Xí | CANNON | — | 6 | 0 | 0 | 0 | 6 | 6 |
| Yết Kiêu | CANNON | — | 6 | 0 | 0 | 0 | 6 | 6 |
| Bùi Thị Xuân | ELEPHANT | `elephant.diagonal_range` | 2 | 1 | 0 | 0 | 3 | 3 |
| Dã Tượng | ELEPHANT | `elephant.alternating_distance` | 2 | 3 | 0 | 1 | 4 | 4 |
| Lê Khôi | ELEPHANT | — | 2 | 0 | 0 | 0 | 2 | 2 |
| Lê Văn Hưng | ELEPHANT | — | 2 | 0 | 0 | 0 | 2 | 2 |
| Phạm Văn Xảo | ELEPHANT | — | 2 | 0 | 0 | 0 | 2 | 2 |
| Trần Bình Trọng | ELEPHANT | `elephant.diagonal_range` | 2 | 1 | 0 | 0 | 3 | 3 |
| Trần Hưng Đạo | ELEPHANT | `tran_hung_dao_tuong.coc` | 2 | 3 | 0 | 1 | 4 | 4 |
| Trưng Nhị | ELEPHANT | `elephant.river_crossing` | 2 | 2 | 0 | 0 | 4 | 4 |
| Trưng Trắc | ELEPHANT | `elephant.river_crossing` | 2 | 2 | 0 | 0 | 4 | 4 |
| Lê Lợi | GENERAL | `general.king_move` | 0 | 1 | 0 | 0 | 1 | 1 |
| Nguyễn Lữ | GENERAL | — | 0 | 0 | 0 | 0 | 0 | 0 |
| Nguyễn Nhạc | GENERAL | — | 0 | 0 | 0 | 0 | 0 | 0 |
| Quang Trung | GENERAL | `quang_trung.special_move` | 0 | 3 | -1 | 0 | 2 | 2 |
| Trần Hưng Đạo | GENERAL | `general.orthogonal_range_1_no_palace` | 0 | 1 | 0 | 0 | 1 | 1 |
| Trần Thánh Tông | GENERAL | — | 0 | 0 | 0 | 0 | 0 | 0 |
| Lê Sát | HORSE | — | 3 | 0 | 0 | 0 | 3 | 3 |
| Lý Văn Bưu | HORSE | — | 3 | 0 | 0 | 0 | 3 | 3 |
| Trần Quang Khải | HORSE | — | 3 | 0 | 0 | 0 | 3 | 3 |
| Trần Quốc Toản | HORSE | — | 3 | 0 | 0 | 0 | 3 | 3 |
| Võ Đình Tú | HORSE | — | 3 | 0 | 0 | 0 | 3 | 3 |
| Lý Thường Kiệt | ROOK | `rook.ly_thuong_kiet` | 8 | 2 | 0 | 1 | 8 | 9 |
| Phạm Ngũ Lão | ROOK | `rook.hoanh_soc` | 8 | 2 | 0 | 1 | 8 | 9 |
| Trần Khánh Dư | ROOK | — | 8 | 0 | 0 | 0 | 8 | 8 |
| Trần Nguyên Hãn | ROOK | — | 8 | 0 | 0 | 0 | 8 | 8 |
| Trần Quang Diệu | ROOK | — | 8 | 0 | 0 | 0 | 8 | 8 |
| Võ Văn Dũng | ROOK | — | 8 | 0 | 0 | 0 | 8 | 8 |
| Lính nhà Lê | SOLDIER | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Lính nhà Tây Sơn | SOLDIER | — | 1 | 0 | 0 | 0 | 1 | 1 |
| Lính nhà Trần | SOLDIER | — | 1 | 0 | 0 | 0 | 1 | 1 |

**42/44 khớp.** Hai Xe cùng có gốc 8. Phạm Ngũ Lão được +2 cho khả năng xuyên một quân đồng minh và −1 vì cần tích hiệu ứng. Lý Thường Kiệt được +2 cho khả năng vượt vật cản và −1 vì phụ thuộc Thành hoặc Rào. Cả hai ra 9 SP. Bản đang hoạt động vẫn dùng 8 SP cho đến khi phát hành nháp mới.

## Kiểm tra độ nhạy bằng đối kháng

`BotUpgradeEvaluationTests.PriceTrial` dùng hai bên Medium, cùng thế truyền thống, một Xe bên thử có Trait. Bên chuẩn 45 SP, bên thử 45 hoặc 46 SP. Đảo màu cho mỗi mức, seed 101, thời gian mô phỏng, tối đa 150 hành động, không trang bị kỹ năng chỉ huy. Kết quả tính từ góc nhìn bên có Trait.

| Xe thử | SP | Khi cầm Đỏ | Khi cầm Đen |
|---|---:|---|---|
| Phạm Ngũ Lão | 8 | Thắng sau 87 hành động | Hòa sau 150 hành động |
| Phạm Ngũ Lão | 9 | Thua sau 76 hành động | Hòa sau 150 hành động |
| Lý Thường Kiệt | 8 | Thắng sau 87 hành động | Thua sau 87 hành động |
| Lý Thường Kiệt | 9 | Thua sau 76 hành động | Thua sau 87 hành động |

Khi đổi giá từ 8 sang 9, hai ván cầm Đỏ đổi kết quả. Bot còn dùng SP trong đánh giá, nên giá trị chiến thuật có thể thay đổi dù vị trí và kỹ năng giữ nguyên. Một thế khai cuộc và tám ván chưa đủ để chốt giá. Mức 9 SP xuất phát từ công thức. Tiếp tục theo dõi ở TODO 05. Chạy lại với `HERO_CHESS_BOT_EVALUATION=1` và bộ lọc `FullyQualifiedName~BotUpgradeEvaluationTests.PriceTrial`. Tệp kết quả là `price-trial.json` trong thư mục cấu hình bởi `HERO_CHESS_BOT_EVALUATION_OUT`.
