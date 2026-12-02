# Quản lý tài khoản Admin

Mục **Tài khoản Admin** hỗ trợ tạo, xem danh sách, sửa tên/email/trạng thái, phân quyền, đặt mật khẩu mới và xóa tài khoản khác. Các thao tác ghi yêu cầu quyền `admin` hoặc `*`. API chỉ tác động tài khoản Admin, không dùng để sửa Player.

| API | Nội dung |
| --- | --- |
| `GET /api/v1/admin/accounts` | Danh sách tài khoản chưa bị xóa |
| `POST /api/v1/admin/accounts` | Tạo: `email`, `displayName`, `password`, `permissions` |
| `PUT /api/v1/admin/accounts/{id}` | Sửa: `email`, `displayName`, `status` (`active`/`disabled`), `reason` |
| `PUT /api/v1/admin/accounts/{id}/permissions` | Thay danh sách `permissions` |
| `PUT /api/v1/admin/accounts/{id}/password` | Đặt mật khẩu: `newPassword`, `reason`; thành công trả `204` |
| `DELETE /api/v1/admin/accounts/{id}?reason=...` | Xóa mềm; thành công trả `204` |

Tên tối đa 80 ký tự. Email phải hợp lệ, duy nhất. Mật khẩu tuân theo Identity: ít nhất 8 ký tự, có chữ hoa, chữ thường và chữ số. Lý do sửa/đổi mật khẩu/xóa bắt buộc, tối đa 500 ký tự.

- Xóa chính tài khoản đang đăng nhập trả `409 CANNOT_DELETE_SELF`; giao diện vô hiệu hóa nút này.
- Xóa mềm đặt `admin_deleted_at`, khóa đăng nhập, xóa thông tin email đăng nhập và mật khẩu, thu hồi phiên cũ. Email có thể được dùng lại cho tài khoản mới. UUID và lịch sử thao tác/Gift Code do tài khoản tạo được giữ nguyên.
- Không có thao tác khôi phục tài khoản đã xóa. Sửa, đổi mật khẩu hoặc phân quyền cho tài khoản đã xóa trả `404 ADMIN_NOT_FOUND`.
- Đổi mật khẩu, email đăng nhập hoặc trạng thái làm phiên cũ mất hiệu lực, kể cả sau khi mở khóa lại. Khi tự đổi mật khẩu/email/trạng thái, AdminWeb đưa người dùng về đăng nhập.
- Mật khẩu, hash, mã đặt lại và security stamp không được ghi vào audit hay trả về API. Audit lưu hành động, người thực hiện, tài khoản đích và lý do.

## Triển khai

SQL: `HeroChess.Api/Data/Bootstrap/28_admin_accounts.sql`. Script chỉ thêm một cột nullable, chạy lại được. Nếu bootstrap bật, API tự chạy trước khi nhận request. Nếu bootstrap tắt, chạy SQL này **trước khi khởi động BE mới**. Bộ cài DB mới đã bao gồm thay đổi.

Deploy BE rồi AdminWeb. Không cần thay đổi Unity. Tài khoản cũ được giữ nguyên và chưa bị đánh dấu xóa.
