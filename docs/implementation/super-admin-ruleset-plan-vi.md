# HeroChess — Một Super Admin và giới hạn thông số luật

**Phạm vi** PostgreSQL, Backend và Admin Web. Giữ nguyên API công khai, Unity, luật đang chạy và trạng thái các trận. Kiểm tra trạng thái cấp quyền từng môi trường theo mục 5.

**Tài khoản được chỉ định** `adminherochessvn@gmail.com`. Chỉ tra email khi thiết lập lần đầu ở production. Sau đó dùng ID tài khoản. Không cấp quyền theo email khi đăng nhập, khi khởi động lại hay khi có tài khoản mới trùng email.

## 1. Kết quả mong muốn

Ví dụ Xe tối đa đang là 3. BE cho phép cấu hình từ 2 đến 4. Super Admin thu hẹp khoảng này xuống 2–3. Admin có quyền Luật chơi có thể chọn 2 hoặc 3 trong bản nháp. Người chơi vẫn có thể xếp 0 Xe. Số 2 là mức thấp nhất Admin được đặt cho **trần số Xe**.

| Thao tác | Super Admin duy nhất | Admin toàn quyền (*) | Admin phân quyền |
|---|---|---|---|
| Xem luật và phạm vi cho phép | Có | Có | Theo quyền đọc luật |
| Tạo, sửa nháp, chỉnh SP và phát hành | Có | Có | Theo quyền ghi luật |
| Sửa Min, Max, Step dùng chung | Có | Không | Không |
| Thay đổi giới hạn kỹ thuật | Không | Không | Không |
| Quản lý Admin thường | Có | Có | Theo quyền quản lý tài khoản |
| Đổi thông tin và mật khẩu Super Admin | Chỉ tự chỉnh sau khi xác thực lại | Không | Không |
| Cấp, thu hồi quyền Super Admin, khóa hoặc xóa tài khoản này trên web | Không | Không | Không |

Giữ quyền phát hành hiện tại. Không thêm bước duyệt bản nháp. Cả Super Admin cũng phải lưu giới hạn và lưu phiên bản bằng hai thao tác riêng.

## 2. Thứ tự triển khai

### P0 — Chuẩn bị dữ liệu và bảo vệ tài khoản

- [ ] Kiểm kê tài khoản Admin, trạng thái, ID, dòng quyền bị thiếu, phiên bản đang chạy, chính sách và nháp hiện có. Sao lưu dữ liệu liên quan. Nếu email chỉ định không khớp đúng một Admin đang hoạt động, dừng thiết lập và báo lỗi. Không tự tạo tài khoản hay chọn người thay thế.
- [x] Thêm `admin_permission.is_super_admin boolean NOT NULL DEFAULT false` và unique partial index cho các dòng có cờ true. Cập nhật `AdminEntities.cs`, `AppDbContext.cs` và SQL trong `HeroChess.Api/Data/Bootstrap`. Không thêm quyền này vào danh sách checkbox hoặc wildcard.
- [ ] Tách thao tác gán quyền production khỏi migration dùng chung. Trong một transaction, khóa dòng liên quan, xác nhận ID, giữ nguyên quyền cũ, gán cờ và ghi audit. Nếu đã đúng thì bỏ qua, nếu có chủ khác thì dừng. Xác nhận sau commit có đúng một Super Admin hoạt động. Môi trường test dùng tài khoản riêng.
- [x] Trong `Auth/AccountPolicies.cs`, kiểm tra quyền đặc biệt trực tiếp từ DB với tài khoản Admin còn hoạt động. Cả wildcard lẫn cơ chế cũ coi dòng quyền bị thiếu là toàn quyền đều không được cấp quyền đặc biệt. Super Admin có đủ quyền nghiệp vụ. Không dựa vào cờ do client gửi.
- [x] Trong `AdminAccountService.cs`, chặn đổi quyền, khóa, xóa, đổi email hoặc đặt lại mật khẩu Super Admin từ người khác. Rà cả các đường quản lý người chơi, tài khoản chung và khôi phục mật khẩu. Chặn tự hạ quyền hoặc vô hiệu hóa tài khoản duy nhất. Luồng tự sửa nhạy cảm phải xác thực lại, thu hồi phiên cũ sau khi đổi thông tin xác thực.
- [x] Unique index chỉ đảm bảo tối đa một người. Bảo vệ người cuối cùng ở mọi đường ghi của ứng dụng. Nếu mất truy cập, ưu tiên khôi phục chính tài khoản đó. Chuyển chủ chỉ qua thủ tục vận hành được phê duyệt, trong một transaction có kiểm tra trước/sau, thu hồi phiên và audit. Không mở API chuyển chủ thông thường.

### P1 — Tách chính sách dùng chung khỏi bản nháp

- [x] Tạo bảng một dòng `hero_chess.gameplay_parameter_policy` với khóa cố định, chính sách JSONB, revision, thời điểm và ID người cập nhật. Khởi tạo một lần từ chính sách bản đang hoạt động, dùng logic `Policies` hiện có để bổ sung các khóa cũ còn thiếu. Đối chiếu giới hạn kỹ thuật và báo lỗi nếu không hợp lệ. Không ghi đè khi chạy lại migration.
- [x] Giữ `game_release.parameter_policy` làm bản sao theo phiên bản. Bản đã phát hành giữ nguyên lịch sử. Bản nháp đọc chính sách chung mới nhất khi mở, hiển thị riêng các giá trị đã lệch. Không tự đổi giá trị hoặc xóa nháp.
- [x] Thêm GET và PUT `/api/v1/admin/game-releases/parameter-policy`. GET theo quyền đọc luật. PUT chỉ cho Super Admin, nhận toàn bộ chính sách, revision kỳ vọng và lý do thay đổi. Giữ GET `parameter-limits` cho giới hạn kỹ thuật. Ghi audit trước/sau cùng transaction.
- [x] Dùng lại `GameplayParameterDefaults` và `GameplayConfigurationValidation`. Kiểm tra đủ khóa, đúng kiểu nguyên, Min ≤ Max trong khung kỹ thuật, Step ≥ 1. Giá trị phải khớp bước tính từ Min. Giữ kiểm tra liên trường, danh sách K Elo và điều kiện đội hình khởi đầu. Từ chối miền không có lựa chọn hợp lệ.
- [x] Cho xem trước các giá trị hiện hành và nháp bị ảnh hưởng trước khi siết giới hạn. Luật đang chạy được giữ tới lần phát hành tiếp theo dù nằm ngoài miền mới. Cho phép tạo nháp từ bản đó để sửa. Không cho lưu cấu hình sai hoặc phát hành khi chưa sửa.
- [x] Sửa `GameReleaseService.CreateAsync`, `UpdateAsync` và luồng publish. Hiện UpdateAsync kiểm tra và lưu cả chính sách do client gửi, publish dùng chính sách của nháp. Thay bằng đọc chính sách chung từ DB trong transaction. Khi phát hành, kiểm tra lại và lưu snapshot chính sách thực sự áp dụng. Không cho import catalog, chỉnh SP hoặc đường ghi khác thay chính sách.
- [x] Tận dụng `LockPublicationAsync` với cùng thứ tự khóa cho đổi chính sách, lưu nháp và publish. Tách revision chính sách và revision nháp. Nếu chính sách đổi sau khi mở form, trả 409 yêu cầu tải lại rồi xác nhận. Trả 403 khi thiếu quyền, 422 kèm tên trường khi giá trị sai. Client cũ gửi chính sách giống DB thì có thể bỏ qua trong giai đoạn chuyển đổi, gửi khác phải từ chối. Không chấp nhận âm thầm ghi đè.

### P2 — Admin Web

- [x] Bổ sung GET `/api/v1/admin/me` trả quyền của chính Admin và `isSuperAdmin`. Cập nhật `AuthContext.tsx` và `lib/permissions.ts` để bỏ phụ thuộc vào GET danh sách tài khoản. Khi chưa tải được quyền, khóa thao tác ghi và cho tải lại.
- [x] `AdminAccountsPage.tsx` hiển thị nhãn Super Admin, khóa thao tác bị cấm. Không có checkbox cấp quyền đặc biệt. Dữ liệu danh sách chỉ dùng hiển thị.
- [x] `GameReleasesPage.tsx` tách tab **Phiên bản luật** và **Giới hạn thông số**. Tab đầu hiển thị giá trị đang chạy, giá trị nháp, phạm vi và bước tăng chỉ đọc. Chỉ gửi giá trị nháp, metadata và revision. Ghi rõ ví dụ “Người chơi được xếp 0–3 Xe”.
- [x] Tab giới hạn chỉ Super Admin được chỉnh. Hiển thị khung kỹ thuật, Min, Max, Step, lý do, bản so sánh và cảnh báo nháp bị ảnh hưởng. Nút “Lưu giới hạn” riêng. Sau khi lưu, tải lại chính sách, giữ dữ liệu nháp đang nhập và đánh dấu từng ô cần sửa. Hiển thị thay đổi trong nhật ký.

## 3. Kiểm thử bắt buộc trước khi phát hành

| Ca | Thao tác | Kết quả cần đạt |
|---|---|---|
| SA-01 | Chạy khởi tạo hai lần, thử sai email, trùng chủ và hai yêu cầu đồng thời | Không nhân đôi, không tự thay chủ, lỗi thì rollback |
| SA-02 | Admin *, Admin quản lý tài khoản, Admin luật, tài khoản thiếu dòng quyền gọi PUT chính sách | 403, dữ liệu giữ nguyên |
| SA-03 | Admin khác thử đổi email, mật khẩu, quyền, khóa và xóa chủ qua từng API liên quan | Bị chặn, chủ vẫn đăng nhập được |
| SA-04 | Gửi cờ Super Admin khi tạo/sửa tài khoản, thử tự xóa chủ | Không phát sinh quyền mới, không mất chủ |
| POL-01 | Thu hẹp trần Xe từ 2–4 xuống 2–3 khi có nháp 4 Xe | Luật đang chạy giữ nguyên, nháp báo lỗi, sửa về 3 mới phát hành được |
| POL-02 | Gửi đồng thời trần 4 và miền 2–4 qua API nháp khi miền chung là 2–3 | Từ chối, cả nháp và chính sách đều giữ nguyên |
| POL-03 | Min lớn hơn Max, bước 0, vượt giới hạn kỹ thuật, K sai, thiếu khóa | 422 và lỗi đúng trường |
| POL-04 | Hai tab sửa cùng lúc hoặc publish trong khi đổi miền | Không ghi đè thay đổi mới, snapshot khớp chính sách lúc publish |
| POL-05 | Xem lại phiên bản cũ, trận đang chơi và API Unity sau khi chỉ lưu miền | Không đổi luật hoặc snapshot lịch sử |
| UI-01 | Đăng nhập lần lượt các cấp quyền, kể cả Admin luật không được xem danh sách tài khoản | Đúng tab, đúng nút, không lộ quyền ghi lúc tải lỗi |
| AUD-01 | Đổi miền thành công và thử thao tác bị từ chối | Truy được người, thời điểm, kết quả, lý do và thay đổi, không lưu mật khẩu/token |

## 4. Hướng dẫn vận hành khi được phép phát hành

- Migration nằm tại `HeroChess.Api/Data/Bootstrap/31_super_admin.sql`. Nếu bootstrap bị tắt, cần chạy thủ công trước khi khởi động BE mới. DB cài mới đã tích hợp migration trong `00_install_fresh_database.sql`. Khi chưa có bản phát hành, API dùng giới hạn mặc định ở revision 1.
- Script **riêng** `tools/assign-super-admin.sql` chỉ chạy sau khi xác nhận đúng DB, ID, email và trạng thái tài khoản. Nếu đã có chủ khác, script dừng. Script đổi security stamp, chủ cần đăng nhập lại. Không tự động chọn người thay thế khi đổi email.
- Kiểm tra bằng GET `/api/v1/admin/me`. Chỉ chủ trả về `isSuperAdmin=true`. Không suy ra trạng thái này từ dấu *.
- Kiểm tra GET `/api/v1/admin/game-releases/parameter-policy`. Lưu giới hạn gửi `expectedRevision`, `policy`, `reason`. Lưu nháp và phát hành gửi `expectedRevision` của nháp và `expectedPolicyRevision` của giới hạn. Client cũ thiếu revision giới hạn chỉ dùng được ở revision 1. Khi gặp 409, đọc lại cả hai trước khi xác nhận.
- Tra thay đổi thành công trong Nhật ký thao tác theo `release.policy.update`, tra từ chối 403 trong log BE theo mã truy vết. Không ghi nội dung yêu cầu chứa mật khẩu.
- Kiểm thử local dùng PostgreSQL 18 và email giả. Hai yêu cầu cập nhật cùng revision đã cho đúng một thành công và một 409. Thử tạo chủ thứ hai bị PostgreSQL chặn. Playwright đã kiểm tra hai cấp quyền với API giả lập và việc hạ trần Xe từ 4 xuống 3.

## 5. Triển khai và khôi phục

1. Chạy migration và kiểm thử trên DB thử nghiệm. Chạy toàn bộ test BE, kiểm thử phân quyền và build Admin Web.
2. Trước khi chuyển production, tạm ngừng ghi quản trị liên quan. Sao lưu, áp dụng schema bổ sung, khởi tạo chính sách và triển khai BE. Đảm bảo không còn instance BE cũ có thể ghi trước khi gán chủ.
3. Gán đúng tài khoản đã chỉ định, xác minh số lượng và quyền, cập nhật Admin Web. Kiểm tra bằng phiên Super Admin và Admin thường, đối chiếu audit và phiên bản đang hoạt động. Mở lại ghi khi đạt. Không publish luật để thử trên production.
4. Nếu lỗi, giữ khóa ghi quản trị liên quan, giữ dữ liệu và nhật ký, phục hồi cấu hình đã sao lưu khi cần. Không mở lại BE cũ có thể sửa miền qua nháp hoặc sửa tài khoản chủ. Chỉ mở lại sau khi kiểm tra đủ các ràng buộc.

**Điều kiện hoàn tất** Có đúng một Super Admin hoạt động theo ID đã xác nhận, Admin thường không đổi được miền bằng bất kỳ API nào, luật đã phát hành giữ nguyên, kiểm thử đạt và có bằng chứng audit.
