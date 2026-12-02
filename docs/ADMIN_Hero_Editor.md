# Quản lý Hero

## Tạo và sửa

- `GET /api/v1/admin/hero-options` (quyền HeroRead) trả `characters:[{id,code,name}]` và `modelKeys:[string]`. Nhân vật lấy từ `historical_character`; model lấy từ danh sách đã duyệt `HeroChess.Api/Data/hero-models.json` đóng gói trong BE.
- `POST /api/v1/admin/heroes`: chọn `classCode` từ `/admin/chess-classes`, truyền `characterId` cho hero không phải Tốt. Các biến thể của cùng nhân vật phải chọn **cùng UUID nhân vật lịch sử**. Tốt có thể không có `characterId`. Muốn thêm nhân vật chưa có, cần bổ sung danh mục lịch sử trước, không tạo hero không liên kết để lách điều kiện.
- Hero mới mặc định `isEnabled=false`, `isInShop=false`. Model mới phải có trong bản Unity sẽ phát hành và được thêm vào danh sách BE trước khi bật. BE đối chiếu tên/asset key với danh sách model đã duyệt; không kiểm tra được bản EXE cũ trên máy người chơi.
- `PATCH /api/v1/admin/heroes/{id}` hỗ trợ `setupPoints`, `isStarter`, `isInShop` ngoài các trường trước đây. Có thể bổ sung `characterId` cho hero chưa có liên kết; không thay danh tính đã gắn hoặc class hiện có bằng form sửa.
- Mọi lần tạo/sửa cần `reason` từ 1 đến 500 ký tự. Audit chứa SP, trạng thái starter/bán/bật, liên kết nhân vật và asset trước/sau.
- SP là số nguyên 0–32767 cho GENERAL, 1–32767 cho lớp khác. Không tự cắt số vượt giới hạn. Tăng SP có thể làm đội hình đã lưu không hợp lệ; trận đang chơi vẫn dùng SP snapshot.
- `isStarter` áp dụng khi tạo tài khoản mới, không tự cấp/thu quân ở tài khoản cũ. `isInShop` là trạng thái bán; `isEnabled=false` chặn dùng hero trong đội hình mới và mua. Hai cờ có ý nghĩa khác nhau.

## Xóa giá trị

`null`/không gửi `description` hoặc `assetKey` nghĩa là giữ nguyên. Gửi `""` (hoặc chuỗi chỉ có khoảng trắng) để xóa giá trị. Khi xóa asset của hero đang bật, tên phải vẫn tìm được model; nếu không, tắt hero trước. BE trả 422 `HERO_MODEL_REQUIRED` thay vì cho mở bán hero không có model được duyệt.

## Trạng thái skill

`GET /admin/skills` xác định LIVE bằng trạng thái bật và `CommandSkillRegistry.IsRegistered`, không dùng danh sách implementation key viết cứng. Phần skill/skin riêng trong chi tiết Hero đã bỏ; màn Kỹ năng tiếp tục quản lý timer riêng.

## Triển khai

Deploy BE trước rồi AdminWeb. Không có SQL/schema mới và không sửa source Unity. Các bản ghi hiện có không bị thay đổi khi deploy. Danh sách model này được đối chiếu với `Resources/HeroChessModels.asset`; cập nhật danh sách khi phát hành Unity có thêm/bỏ model, không chỉ vì đã import một file FBX vào project.
