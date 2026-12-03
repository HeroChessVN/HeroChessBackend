# Thông báo khi phiên chơi bị thay thế

BE cho phép một phiên Player hợp lệ tại một thời điểm. Đăng nhập thành công mới nhất giữ quyền chơi. Máy cũ nhận `401 SESSION_REPLACED` khi gọi REST, hoặc lỗi `SESSION_REPLACED` khi subscribe/gửi lệnh qua WebSocket. Refresh token cũ bị từ chối.

Unity xử lý chung cho REST và WebSocket:

1. Khi nhận code `SESSION_REPLACED`, dừng polling, gửi lệnh, reconnect và refresh tự động.
2. Đóng socket, xóa access/refresh token của máy hiện tại.
3. Hiện thông báo: **Tài khoản đã đăng nhập trên thiết bị khác. Mỗi tài khoản chỉ được chơi trên một thiết bị tại một thời điểm. Vui lòng đăng nhập lại.**
4. Nút “Đăng nhập lại” đưa về màn hình login. Không tự dùng mật khẩu đã lưu để đăng nhập ngầm.
5. Sau đăng nhập, dùng luồng tìm trận hiện có/reconnect; không tự tạo trận mới. Trận và đồng hồ không được reset.

Với code `PLAYER_BUSY`, thay bản dịch hardcode hiện tại bằng: **Mỗi tài khoản chỉ được tham gia một phòng, lượt ghép hoặc trận đấu tại một thời điểm. Hãy quay lại phiên đang chơi hoặc kết thúc phòng/trận hiện tại trước khi ghép trận mới.**

Kiểm tra bằng hai máy: A đăng nhập và vào trận; B đăng nhập cùng tài khoản; A gửi lệnh bị từ chối, B có thể reconnect. Thử đăng nhập sai trên B: A vẫn dùng được. Thử refresh trên máy đang giữ phiên: vẫn dùng được. Chạy cả đường HTTP lẫn WebSocket.

Backend không thay đổi source Unity. Cần cập nhật Unity để hiện đúng thông báo vì client hiện có ánh xạ lỗi riêng.
