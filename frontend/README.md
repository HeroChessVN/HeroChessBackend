# Hero Chess — frontend test 2D

Frontend React nằm trong `frontend/`, dùng BE và luật thật. Quân hiển thị bằng tên/ký hiệu; không dùng model, animation hoặc asset Unity.

## Chơi với DB thật trên Azure

Mở **https://herochessbe.eastasia.cloudapp.azure.com/react/** và đăng nhập tài khoản game hiện có. Không cần chạy Docker, BE local hoặc Vite. Nếu chưa có tài khoản, đăng ký và xác thực email theo màn hình.

BE Azure và DB Supabase thật đã nâng lên `army-v2-2026.12.11` ngày 11/12/2026. Frontend được đóng gói trong cùng image BE và gọi API cùng địa chỉ. Mua hàng dùng Xu thật của tài khoản; Ranked cập nhật Elo và lịch sử thật.

Đội hình cũ vẫn giữ nguyên. Vào Đội hình, sao chép sang luật mới, bố trí quân và chọn đủ kỹ năng, sau đó lưu sẵn sàng để chơi. Bản local mặc định cần 10–20 quân trong 50 SP, trong đó có ít nhất 2 Xe, Pháo, Mã hoặc Tượng cộng lại. Đội ít hơn có thể lưu nháp. Giao diện đọc các giới hạn từ catalog của BE. Dùng hai profile/trình duyệt riêng nếu thử Ranked hoặc Custom với hai tài khoản.

Unity cũ chưa hỗ trợ Army v2 cần được cập nhật theo tài liệu tích hợp; dùng frontend 2D này để thử trước. Không dùng tài khoản/mật khẩu fixture local bên dưới cho Azure.

## Chạy nhanh trên DB local riêng

Cần Docker Desktop đang chạy, .NET 10 và Node.js.

Từ thư mục repo:

```powershell
powershell -ExecutionPolicy Bypass -File frontend/start-local.ps1
```

Hoặc từ `frontend/`: `npm run test:local`.

Mở **http://127.0.0.1:5014/react/** khi terminal báo Ready.

| Tài khoản local | Mật khẩu |
|---|---|
| player1@herochess.local | HeroTest2026! |
| player2@herochess.local | HeroTest2026! |
| web-admin@herochess.local | HeroTest2026! |

Đây là thông tin test công khai chỉ dành cho môi trường loopback của runner. Admin dùng với Admin Web/API, không phải tài khoản chơi trận.

Runner thực hiện:

- Build frontend vào `HeroChess.Api/wwwroot/react` và build/chạy BE trên `127.0.0.1:5014`.
- Dùng container có nhãn riêng `herochess-web-test`, PostgreSQL ở `127.0.0.1:55438`, volume `herochess-web-test-data`. Không đọc `.env` dự án, không kết nối Azure/Supabase.
- Bootstrap schema/catalog/fixture Development; tắt skill placeholder chưa có handler. Bật Hero Trait và ba skill phe đã có handler.
- Runner chỉ khởi tạo `web-test-army-v3` khi DB local chưa có release. BE mới tự áp dụng bốn hàng với release Army v2 sẵn có. Đội cùng ruleset dùng được ngay, không cần tạo bản sao.
- Tạo hai player và một admin nếu chưa có. Player mới nhận 100.000 Xu, Hero starter và fixture; Hero khác có thể mua ở cửa hàng. Không đăng nhập lại player mỗi lần chạy để tránh đá phiên đang test.
- Gift Code local `WEBTEST100`: nhận 100 Xu, mỗi player một lần.
- SMTP tắt trong runner này: thử màn đăng ký/gửi lại/quên mật khẩu được, nhưng không nhận thư thật. Để kiểm email end-to-end cần API có SMTP hợp lệ.

Dừng bằng Ctrl+C ở terminal chạy. Nếu đang chạy nền:

```powershell
powershell -ExecutionPolicy Bypass -File frontend/stop-local.ps1
```

Lệnh dừng kiểm đúng tiến trình/container do runner tạo và giữ nguyên volume. Khởi chạy lại vẫn còn tài khoản, đội hình, trận và giao dịch test. Không xóa volume nếu muốn giữ dữ liệu.

## Thử các luồng chính

1. Đăng nhập player1 → Đội hình. Đội gợi ý 6 quân đã điền sẵn; có thể chọn gợi ý 16 quân. Chọn Thêm quân, chọn Hero, rồi bấm giao điểm để đặt/chuyển vị trí. Chọn Bỏ vị trí nếu cần giải phóng ô trước khi đổi chỗ.
2. Chọn 3 kỹ năng khác nhau. Kỹ năng phe cần 5 Hero không phải Tốt cùng phe. Lưu nháp nếu chưa hoàn thiện; **Lưu sẵn sàng vào trận** để tham gia chơi.
3. Về Sảnh → chọn Dễ/Trung bình/Khó → Bắt đầu trận bot → chọn đội → xác nhận. Bot phản chiếu đội và vị trí. Bấm quân rồi ô sáng để đi.
4. Trong trận: dùng Command Skill, năng lực Hero, xem Lam Sơn, kết thúc lượt dự báo, đầu hàng; đấu Bot có hoàn tác theo điều kiện BE. Mọi lệnh mang commandId và expectedVersion, retry lệnh chưa xác nhận dùng cùng mã.
5. Ranked/Custom: đăng nhập player2 trong **trình duyệt hoặc profile/ẩn danh riêng**, tạo đội ready. Hai bên tìm Ranked hoặc một bên tạo phòng rồi bên kia nhập mã. Chủ phòng bấm Bắt đầu trận. Hai bên chọn/xác nhận; đội hình đối thủ được giữ kín trước khi bắt đầu.
6. Sau trận mở Lịch sử → Chi tiết → Replay. Tua/phát/xoay bàn; chọn nước rồi bấm Phân tích. Phân tích chỉ cho participant sau trận, hiện hỗ trợ move và kỹ năng di chuyển Quang Trung; unsupported/busy/rate-limit hiển thị lỗi từ BE.
7. Cửa hàng: mua Hero, bàn cờ, bộ quân; trang bị cosmetic theo tài khoản; xem Hero đã sở hữu/lịch sử mua Hero; đổi Gift Code do Admin tạo. Model cosmetic không được tải trong bản test.
8. Hồ sơ ở Sảnh: đổi tên, giới thiệu, mã avatar/khung, tải ảnh. Xếp hạng cho xem hồ sơ công khai và lịch sử/replay theo quyền server. Tài khoản có đổi mật khẩu.
9. Luật & cập nhật hiển thị cấu hình và changelog đã publish. Event WebSocket báo thay đổi; GET dự phòng mỗi 30 giây/khi focus. Builder đang chỉnh giữ catalog cũ và khóa lưu khi release đổi; người dùng xác nhận mở builder mới. Trận đang chọn/chơi dùng catalog theo matchId.

Đội cũ được xem và sao chép sang luật hiện hành; bản gốc không mất. Đội nháp/không hợp lệ không được chọn để vào trận.

## Dùng API đang chạy của bạn

Frontend dev mặc định trỏ **http://127.0.0.1:5012**, không tự trỏ Azure:

```powershell
cd frontend
npm ci
$env:HERO_CHESS_API_URL = 'http://127.0.0.1:5014'
npm run dev
```

Mở URL `/react/` mà Vite in ra (thường `http://127.0.0.1:5173/react/`). Khởi động lại Vite khi đổi API URL. Proxy gồm API, WebSocket, avatar và trang email. Nếu trỏ tới API khác, mọi thao tác sẽ ghi vào DB mà API đó dùng.

Client khai capability `army-v2`, version `2.0.0`; bản release đòi version cao hơn sẽ trả 426. Không lấy minClientVersion server rồi tự giả mạo version để vượt chặn.

## Vùng triển khai

Trang gốc của BE và /index.html chuyển sang /react/. Catalog schema 2 trả slots rỗng và giới hạn minCount, maxCount từng hệ. Chỉ mở editor 16 ô khi catalog xác nhận schema 1, không có deployment động và đủ 16 slot. Nếu gặp phiên bản chưa hỗ trợ, editor khóa lưu. Với đội thuộc ruleset khác, chọn **Sao chép sang luật mới** rồi sửa bản nháp. Xem [hướng dẫn tích hợp](../docs/implementation/unity-entry-count-vi.md).

Đọc `ruleset.config.armyDeploymentVersion` từ catalog. V2 dùng ba hàng. V3 dùng bốn hàng, Tốt ở hàng 4 với một Tốt bắt buộc tại cột 5. Pháo dùng hàng 1–3, Xe/Mã/Tượng dùng hàng 1–2. Đội mới ưu tiên mẫu 16 quân truyền thống khi đủ Hero, SP và kỹ năng, nếu thiếu dùng mẫu 6 quân. Sau khi deploy BE, tải lại trang để lấy catalog mới. Tốt cũ được chuyển khi đọc và ghi lại khi lưu. Trận cũ giữ nguyên snapshot.

## Build và kiểm thử

```powershell
npm test --prefix frontend
npm run build --prefix frontend
```

Build cập nhật bundle mà ASP.NET phục vụ ở `/react/`. Console cũ ở `/` vẫn giữ nguyên. Token test lưu trong sessionStorage; API client refresh một lần dùng chung khi nhiều request hết hạn, phiên bị thu hồi yêu cầu đăng nhập lại.

Bản này nhằm kiểm luồng chức năng, không thay nghiệm thu Unity, hiệu ứng/asset, cân bằng gameplay, kiểm tải hoặc kiểm SMTP thật. Lịch sử mua hiện dùng endpoint lịch sử Hero có sẵn; không tự dựng lịch sử cosmetic không có trong API.

## Kiểm chứng bản cập nhật ngày 11/12/2026

- Frontend: 46/46 test đạt; production build đạt. BE build phục vụ runner: 0 warning / 0 error.
- UI thật trên localhost: lưu đội 7 quân và nháp trống; Hard mirror 14 quân, đi quân, bot phản hồi, đầu hàng và phân tích replay; Custom và Ranked hai tài khoản với 7 đấu 6; mua Hero/bàn cờ/bộ quân, trang bị, đổi WEBTEST100 và xem release.
- Đã kiểm builder ở desktop/390px, tab cửa hàng bằng bàn phím, đăng xuất/đăng nhập, sảnh không bị khóa sau trận; dừng/chạy lại runner giữ DB và phiên player.
- Player1 đã dùng WEBTEST100 trong lần kiểm; player2 hoặc tài khoản mới còn có thể đổi theo giới hạn mỗi người một lần. Có sẵn đội ready 7 quân của player1, ready 6 quân và một nháp trống của player2.
- Ảnh và script kiểm UI: artifacts/frontend-army-v2-20261211. Các script chứa dữ liệu local cố định và một số bước cần trạng thái/phiên tương ứng; không coi là bộ CI độc lập.
- Không xác nhận đã nghiệm thu từng Hero/skill, SMTP thật, thiết bị Unity hoặc tải đồng thời. Khi kiểm bắt gặp bug gameplay, lưu matchId và bước lệnh để đối chiếu BE.
