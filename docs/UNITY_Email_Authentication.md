# Xác minh email và quên mật khẩu cho Unity

Base URL: `https://herochessbe.eastasia.cloudapp.azure.com`. Dùng link email, không dùng OTP ngắn. Đợt này chỉ sửa BE.

## Luồng Unity

1. Trim email, kiểm tra định dạng ở UI rồi gửi BE. Không trim mật khẩu.
2. Đăng ký thành công: hiện “Đã tạo tài khoản. Hãy mở email và bấm xác minh trước khi đăng nhập.” Không tự coi đăng ký là đã login.
3. Thêm nút **Gửi lại email xác minh** và **Tôi đã xác minh / Đăng nhập**. Người chơi xác minh trong trình duyệt, quay lại game login. Không cần deep link.
4. Thêm **Quên mật khẩu**: nhập email, gọi API, hiện thông báo chung. Email dẫn đến trang đặt mật khẩu do BE phục vụ, sau đó quay lại game login.
5. Không lưu mật khẩu/reset code/link vào PlayerPrefs hoặc log. Không tự retry gửi mail liên tục.

## API không cần bearer

| Method | Route | JSON | Thành công |
|---|---|---|---|
| POST | `/api/v1/auth/register` | `{ "email": "player@example.com", "password": "Example123" }` | 200, tài khoản tạo và bước gửi thư đã hoàn tất |
| POST | `/api/v1/auth/resendConfirmationEmail` | `{ "email": "player@example.com" }` | 200, thông báo chung |
| POST | `/api/v1/auth/login?useCookies=false` | `{ "email": "player@example.com", "password": "Example123" }` | Token như trước |
| POST | `/api/v1/auth/forgotPassword` | `{ "email": "player@example.com" }` | 200, thông báo chung |
| POST | `/api/v1/auth/resetPassword` | `{ "email": "player@example.com", "resetCode": "<email token>", "newPassword": "Changed123" }` | 200, không tự login |

`GET /api/v1/auth/confirmEmail?...` dùng bởi link trong email. Unity không tự tạo link. Trang `/account/reset-password.html` nhận token ở fragment `#...`, xử lý nhập mật khẩu và gọi `/resetPassword`. Unity không cần tự làm trang web reset hoặc màn nhập OTP.

## Lỗi và thông báo

- `400`: ValidationProblem của Identity có `errors`. Email phải hợp lệ, tối đa 254 ký tự, không có khoảng trắng đầu/cuối. Mật khẩu tối thiểu 8 ký tự, có chữ hoa, chữ thường, chữ số.
- `401` login với `detail: "NotAllowed"`: có thể là tài khoản mới chưa xác minh. Cho mở hướng dẫn và gửi lại. Không gán mọi 401 thành chưa xác minh; `Failed` có thể là sai thông tin hoặc tài khoản bị chặn.
- `429`: đếm ngược theo header `Retry-After`, khóa nút gửi lại ít nhất 60 giây.
- `503`, `code: "EMAIL_DELIVERY_FAILED"`: dịch vụ gửi thư lỗi. Tài khoản có thể đã tạo trước khi gửi thư lỗi; cho gửi lại xác minh sau thời gian chờ thay vì đăng ký nhiều lần.

Thông báo chung cho resend/forgot, kể cả email không tồn tại:

> Nếu email phù hợp với tài khoản, hướng dẫn sẽ được gửi. Vui lòng kiểm tra cả thư rác.

Identity chỉ gửi thư khôi phục khi email **đã xác minh**. Người chơi chưa xác minh dùng nút gửi lại xác minh trước, rồi thực hiện quên mật khẩu.

## Quy ước BE

Lỗi đăng nhập giữ HTTP 401 và `detail` của Identity, đồng thời bổ sung `code`, `message` tiếng Việt và `requestId`. Hiển thị `message` ngay tại form đăng nhập; không gọi refresh-token để xử lý 401 của chính endpoint login. Sai mật khẩu và email chưa đăng ký đều trả `INVALID_CREDENTIALS` với cùng thông báo “Email hoặc mật khẩu không đúng. Vui lòng kiểm tra lại.” Không phân biệt hai trường hợp này trên UI. `LOGIN_NOT_ALLOWED` gợi ý xác minh email; `ACCOUNT_LOCKED` thông báo tài khoản tạm khóa; `TWO_FACTOR_REQUIRED` yêu cầu xác thực hai bước. Không biến mọi HTTP 401 của API khác thành lỗi sai mật khẩu.

- Tài khoản từ mốc `AccountEmail:RequireConfirmedAfter` phải xác minh trước login. Tài khoản cũ hơn vẫn login, không tự đánh dấu email đã xác minh.
- Link xác minh và reset có hạn 30 phút. Reset thành công làm reset token và refresh token cũ không còn hợp lệ.
- Access token đã cấp có thể còn hiệu lực đến khi hết hạn. Không tuyên bố thu hồi tức thì toàn bộ phiên.
- Quota chung register/resend/forgot: 1 yêu cầu/email/phút, 5/IP/phút, 60/toàn API process/giờ, ngoài quota auth hiện có. Áp dụng trước tìm tài khoản. Quota ở RAM và reset khi restart.
- BE không trả SMTP credentials hoặc email token cho Unity.
