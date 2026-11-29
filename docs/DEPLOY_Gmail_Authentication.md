# Cấu hình Gmail trên Azure

BE dùng Gmail SMTP STARTTLS và ASP.NET Core Identity. Không cần website riêng cho trang reset. Không có migration mới: dùng `hero_chess.user_account.email_confirmed` đã có từ migration 11.

## 1. Chuẩn bị

- Email gửi: `vokhoa2004vg@gmail.com`, mật khẩu ứng dụng Google đã tạo.
- Chỉ nhập mật khẩu trên VM, không gửi chat, đưa lên GitHub hoặc in log.
- Cập nhật Unity theo [hướng dẫn API](UNITY_Email_Authentication.md) trước khi bật bắt buộc xác minh tài khoản mới.
- VM cần kết nối **ra** `smtp.gmail.com:587`. Không mở cổng vào 587.

## 2. Sửa env trên VM

SSH vào Azure, chạy:

```bash
chmod 600 ~/herochess.env
date -u +%Y-%m-%dT%H:%M:%SZ
nano ~/herochess.env
```

Thêm/sửa đúng một dòng cho mỗi biến, không để trùng khóa:

```dotenv
AccountEmail__Enabled=true
AccountEmail__Host=smtp.gmail.com
AccountEmail__Port=587
AccountEmail__Sender=vokhoa2004vg@gmail.com
AccountEmail__Password=THAY_BANG_MAT_KHAU_UNG_DUNG_GOOGLE
AccountEmail__PublicOrigin=https://herochessbe.eastasia.cloudapp.azure.com
AccountEmail__RequireConfirmedAfter=THAY_BANG_THOI_GIAN_UTC_VUA_LAY
```

- Thay Password bằng mật khẩu ứng dụng, bỏ khoảng trắng giữa các nhóm ký tự. Không dùng mật khẩu Gmail thường.
- Thay RequireConfirmedAfter bằng kết quả `date` ở trên, ví dụ định dạng `2026-11-29T00:10:00Z`.
- **Giữ nguyên mốc này qua các lần deploy sau**. Tăng mốc sẽ vô tình miễn xác minh cho tài khoản chưa xác minh tạo trước mốc mới.
- Nano: `Ctrl+O`, Enter để lưu, `Ctrl+X` để thoát.
- Nếu Unity chưa sẵn sàng thì để `AccountEmail__Enabled=false`. Không bật true với cấu hình placeholder.

## 3. Áp dụng

Khi code đã lên GitHub, chạy lại workflow deploy hiện có. Workflow tạo lại `hc-api` với `--env-file /home/azureuser/herochess.env` và giữ volume Data Protection `hc-keys`.

`docker restart hc-api` không đọc lại env file. Không xóa container thủ công nếu chưa chuẩn bị đủ lệnh tạo lại.

```bash
curl -fsS https://herochessbe.eastasia.cloudapp.azure.com/health/ready
```

Health không kiểm tra SMTP. Đăng ký một email test có thể nhận thư, bấm xác minh, đăng nhập và thử quên mật khẩu. Không dùng email nhận bịa để thử gửi mail.

## 4. Kiểm tra sau deploy

1. Email sai định dạng trả 400. Đăng ký hợp lệ nhận email xác minh.
2. Người mới chưa xác minh chưa login được, xác minh xong login được.
3. Gửi liên tục nhận 429 và Retry-After.
4. Quên mật khẩu với email đã xác minh nhận link, đặt mật khẩu mới thành công.
5. Mật khẩu cũ, refresh token cũ và link reset đã dùng không còn hiệu lực. Access token cũ có thể còn hạn.
6. Tài khoản cũ trước mốc vẫn login. Muốn reset phải xác minh email trước.

SMTP lỗi trả 503 chung. Log chỉ ghi loại lỗi, không ghi recipient, nội dung thư hoặc mật khẩu. Không in toàn bộ env/container environment để chẩn đoán.

## Đổi địa chỉ gửi

Sửa Sender/Password và host/port nếu đổi dịch vụ, rồi tạo lại container. Không đổi dữ liệu người chơi hoặc mốc rollout. PublicOrigin là HTTPS origin chính thức, không kèm đường dẫn.

Giới hạn hiện tại: SMTP chờ tối đa 15 giây, chưa có hàng đợi thư bền vững hoặc tự retry. Nhà cung cấp lỗi thì người chơi gửi lại. Gmail có hạn mức riêng, cần theo dõi khi vận hành.
