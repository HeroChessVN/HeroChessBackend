# Quản trị thời gian kỹ năng

AdminWeb có mục **Kỹ năng**, dùng quyền `hero` hiện có: đọc theo `HeroRead`, ghi theo `HeroWrite`. Hai tab Command/Faction Skill và Hero Trait. Trait không có bộ đếm được xem nhưng không sửa.

| Kỹ năng | Trường được sửa |
|---|---|
| Thành, Rào, Khiên | `cooldownTurns`, `durationTurns` |
| Bạch Đằng Trận Pháp | `cooldownTurns`, `durationTurns`, `rootDurationTurns` |
| Lam Sơn Quân Lược | `cooldownTurns` |
| Hịch xuất quân | `cooldownTurns`, `durationTurns` |
| Quang Trung — Hành Quân Thần Tốc | `cooldownTurns` |
| Trần Hưng Đạo — Bạch Đằng Giang | `cooldownTurns`, `durationTurns` |
| Lê Lai cứu chúa | `cooldownTurns` |
| Trấn Quốc Hộ Quân | `cooldownTurns`, `durationTurns` |

Đơn vị là **lượt chung**: mỗi bên hoàn tất lượt tính một lượt. Theo `skillTimingVersion=2`, bộ đếm mới tạo không giảm ngay tại lượt kích hoạt. Giá trị là số nguyên từ 1 đến 32767; Khiên Trần Thủ Độ tồn tại ít nhất 2 lượt và CD lớn hơn thời gian tồn tại, theo luật hiện hành. Skill khác không bị áp đặt quan hệ CD/thời hạn chung.

## API

`GET /api/v1/admin/skill-timings` trả danh sách:

```json
{
  "id":"<uuid>", "kind":"team", "code":"khien", "name":"Khiên",
  "factionCode":null, "heroes":[],
  "timers":[
    {"key":"cooldownTurns","label":"Hồi chiêu","value":13,"min":1,"max":32767},
    {"key":"durationTurns","label":"Thời gian tồn tại","value":4,"min":1,"max":32767}
  ],
  "revision":"<opaque revision>", "constraint":null
}
```

`PATCH /api/v1/admin/skill-timings/{kind}/{id}`, `kind=team|hero`:

```json
{"revision":"<revision từ GET>","values":{"cooldownTurns":15,"durationTurns":6},"reason":"Điều chỉnh cân bằng"}
```

Có thể gửi một phần trường hỗ trợ; trường còn lại giữ nguyên. Không gửi JSON tham số tùy ý. BE kiểm tra khóa, khoảng giá trị và cấu hình tổng thể kể cả skill đang tắt; lưu tham số và audit trong cùng transaction. Command CD lưu tại `team_skill.cooldown_turns`; thời hạn và khóa chân lưu trong `team_skill.parameters`. Hero CD/thời hạn lưu trong `hero_trait.parameters`. Tham số khác giữ nguyên. Trait dùng chung cho nhiều hero ảnh hưởng tất cả hero được liệt kê ở dòng đó.

Mỗi lần lưu cần lý do 1–500 ký tự. Audit action `skill.timing.update`, entity `team_skill` hoặc `hero_trait`, lưu bộ đếm trước/sau và revision. Không sửa description, tên hoặc luật hiệu ứng.

- 400 `INVALID_SKILL_TIMING`: trường không hỗ trợ, số không hợp lệ hoặc thiếu lý do.
- 400 `INVALID_SKILL_CONFIG`: tham số tổng thể không hợp lệ.
- 409 `SKILL_TIMING_CHANGED`: người khác đã sửa; tải lại và xem lại thay đổi.
- 409 `SKILL_TIMING_VERSION_REQUIRED`: ruleset chưa bật cách tính lượt phiên bản 2.
- 401/403: chưa đăng nhập hoặc thiếu quyền.
- 404 `SKILL_NOT_FOUND`: bản ghi không tồn tại.

## Áp dụng và triển khai

Thông số được snapshot **khi chốt đội hình vào trận**, không phải lúc bấm tìm trận. Trận đã đóng băng đội hình giữ nguyên; catalog và đội hình chốt sau khi lưu lấy thông số mới. Không sửa snapshot lịch sử hay ép cập nhật giữa trận.

Không cần migration/schema mới. Deploy BE trước rồi AdminWeb. Cần ruleset `skillTimingVersion=2` và các migration timer hiện có đã được áp dụng. Không sửa source Unity; Unity tiếp tục đọc catalog cho thông tin ngoài trận và snapshot/state cho thông tin trong trận.
