# Lam Sơn Quân Lược · Kế hoạch sửa và nghiệm thu

Mục tiêu là trận mới dùng hỗ trợ chiến thuật, Admin phản ánh đúng dữ liệu và trận cũ giữ nguyên luật. Chỉ đóng việc khi đã kiểm tra cả bản chạy.

## 1. Chốt dữ liệu trước khi sửa

- [ ] Đọc lại release đang active, catalog, các nháp và revision. Ở lần kiểm tra trước, army-sp-2026.12.26 và snapshot trận Bot mới đều có parameters rỗng. Không suy ra maxUses của trận chỉ từ team_skill.
- [ ] Lưu bản đối chiếu cấu hình, SP từng Hero, quyền phát hành, phiên bản client tối thiểu và thông số các kỹ năng. Chọn một trận review cũ làm mẫu kiểm tra hồi quy. Không ghi token hay dữ liệu người chơi vào Git.

## 2. Sửa Backend và Contracts

- [ ] ReleaseBalance.cs và GameReleaseService.PrepareDraftAsync dùng cùng quy tắc cho nháp sao chép từ active, nháp đầu tiên và nhập catalog. Chỉ sửa bản sao Lam Sơn. Với dữ liệu cũ thiếu trường, điền supportTurns 5, cooldownTurns 15, maxUses 3 và mô tả đúng. Giữ giá trị hợp lệ đã chỉnh, không sửa kỹ năng khác. Chạy lại không được làm thay đổi lần hai.
- [ ] Với nháp đã tồn tại, cho xem chênh lệch và chuyển riêng Lam Sơn khi lưu có kiểm revision và audit. Không bắt người dùng nhập lại toàn bộ danh mục hoặc bỏ chỉnh sửa SP.
- [ ] Kiểm tra khi lưu và trong PublishAsync trước khi đổi active. Chặn Lam Sơn bật mà thiếu cấu hình mới, sai kiểu, ngoài miền hoặc thiếu bộ đếm. Dùng miền hiện có, gồm supportTurns 1–15 và maxUses 1–10. Trả 422 với trường sai. Xung đột revision trả 409. Không sửa ngầm lúc phát hành.
- [ ] AdminCatalogService.SkillTiming và API đọc balance trả giá trị lưu thật, tách riêng đề xuất mặc định. Kiểm tra revision dựa trên dữ liệu thật. Lưu catalog bằng luồng có audit. Không ghi khi GET. Kiểm quyền trên API, giữ nguyên quyền Super Admin quản lý miền.
- [ ] Không chèn mặc định vào ReadAsync, MatchTurnRules, snapshot chọn đội, trạng thái trận hay replay. Xác minh dữ liệu từ release qua Freeze tới skillStates. Trận tạo trước khi đổi luật vẫn theo phiên bản đã ghim.

## 3. Sửa Admin Web

- [ ] SkillsPage.tsx và GameReleasesPage.tsx hiển thị riêng Danh mục, Bản nháp và Đang áp dụng. Nêu phiên bản, cơ chế, số lượt hỗ trợ, hồi chiêu và số lần dùng. Thiếu supportTurns trên bản cũ thì ghi “Dự báo cũ”, không hiển thị 5 như giá trị đã lưu.
- [ ] Hiện chênh lệch trước phát hành và cảnh báo nhập catalog có thể thay đổi SP. Cho cập nhật riêng Lam Sơn trong nháp cũ. Khi lỗi giữ dữ liệu, chỉ cách tải lại nếu có xung đột. Sau publish đọc lại active từ server.

## 4. Hồi quy và CI

- [ ] BE kiểm thử bằng PostgreSQL tạm từ release cũ có parameters rỗng. Tạo nháp không import → kiểm tra 5/15/3 → publish → tạo trận mới → kích hoạt → đi quân. Thêm nháp cũ, import, cấu hình tùy chỉnh, sai kiểu, thiếu trường, cạnh tranh revision, quyền, audit và không đổi SP ngoài dự kiến.
- [ ] Kiểm tra kích hoạt tăng version, giữ nguyên bên đi, hạn chót và số hành động. Không mở forecastReview. Chặn kỹ năng thứ hai, cho đi hoặc ăn, chuyển lượt đúng một lần. Kiểm không có nước thường, reconnect, hết hiệu lực, hồi chiêu, giới hạn sử dụng, riêng tư hai phía và replay cũ.
- [ ] Admin kiểm thử phân biệt thiếu trường với giá trị thật, so sánh ba nguồn, lỗi 409/422, quyền và làm mới. Cập nhật mapping test, hướng dẫn Unity và tài liệu luật cho hai cơ chế. Chạy toàn bộ suite, build và kiểm tra artifact hai repo.

## 5. Phát hành và nghiệm thu

- [ ] Khi triển khai, dùng GitHub cho BE và Admin. Kiểm cả CI, deploy, readiness và commit. Chưa chuyển luật nếu còn lỗi. Không deploy trực tiếp Azure.
- [ ] Tạo nháp từ active mới nhất. Không nhập toàn bộ catalog cho đợt sửa này. Đối chiếu 5/15/3 và so snapshot trước/sau. Dừng nếu có thay đổi ngoài Lam Sơn và metadata phiên bản. Phát hành qua Admin có audit.
- [ ] Đọc lại release active và snapshot trận mới. Chạy Bot và Custom hai máy trên tài khoản thử. Xác nhận không có nút kết thúc review, vẫn đi được, đối thủ không thấy gợi ý. Với 5 lượt chung, nếu kích hoạt ở t thì các lượt của mình thông thường là t, t+2, t+4. Kiểm lại trận cũ và lưu minh chứng.
- [ ] Nếu lỗi trước publish, bỏ qua nháp và giữ active. Sau publish, ngừng phát hành tiếp, kiểm tra tác động và phát hành bản sửa từ cấu hình đã lưu qua quy trình có kiểm tra. Không tái kích hoạt nhầm luật cũ, không chỉnh trực tiếp lịch sử. Nếu cần quay về cơ chế review phải có đường khôi phục đã thử tương thích với validation mới.
