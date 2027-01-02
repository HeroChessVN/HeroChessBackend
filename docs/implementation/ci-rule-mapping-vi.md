# Tra cứu kiểm thử HeroChess theo luật và Report 5

Mở artifact của đúng commit. Tra mã ở `by-rule.csv`, lấy tên ca rồi tìm kết quả và file gốc trong `test-cases.csv`. Một ca có thể kiểm tra nhiều luật. Chỉ đếm ca ở bảng kết quả, vì bảng theo luật lặp lại cùng ca trên nhiều dòng.

## Nguồn và phiên bản

- Các mã gốc lấy từ HeroChess Business Rules Specification ngày 02/12/2026. Phần bổ sung lấy từ [đội hình và khai cuộc](unity-entry-count-vi.md), [Sĩ và Lê Lai](business-rules-si-vi.md), [Hero và SP](hero-workshop-sp-vi.md) và [chống dàn xếp](../TODO.md).
- BR-ARM-01 và BR-ARM-08 mô tả đội hình cố định cũ. Với đội hình mới, áp dụng cấu hình của phiên bản đã chọn. Mặc định có 10–20 quân, trong đó tổng Xe, Pháo, Mã và Tượng ít nhất là 2. BR-ARM-02 chỉ còn áp dụng phần cộng SP cho từng quân, kể cả từng Tốt.
- Với luật mới, Xe ở hàng 1–2, Pháo, Mã và Tượng ở hàng 1–3, Tốt ở hàng 4. Ô giữa cung phải trống khi xếp đội. Khi chơi, Sĩ có thể đi vào ô này.
- BR-ADV-04 quy định Lê Lai và Tướng phải ở góc hoặc tâm cung khi `armyRulesVersion = 2`. Trận cũ theo snapshot. Không dùng mô tả cũ của BR-HRO-07 để kết luận về trận mới.
- Không dùng BR-TRN-01 cũ để khẳng định Đỏ luôn đi trước. Trong Ranked và Custom theo luật mới, Đen đi trước nếu dùng ít hơn Đỏ trên 3 SP. Luật hòa ở giới hạn hành động và trợ giúp Lam Sơn mới cần tách khỏi cách so SP cũ và dự báo BR-FAC-09. Các ca tương thích cũ chỉ chứng minh hành vi của phiên bản đó.

## Các tình huống cần kiểm tra khi thay đổi luật

| Mã hoặc phạm vi | Tên ca hoặc hàm kiểm tra | Kết quả cần thấy |
|---|---|---|
| BR-DEP-11 đến 14, BR-OPN-05 | ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies | Từ chối ô cấm, thiếu quân, đội không đủ quân hỗ trợ và khai cuộc sai. Kiểm tra lại khi xác nhận đội. |
| BR-ARM-06 | OnlyDraftMayOmitDeploymentCoordinates | Lưu nháp được khi thiếu vị trí. Đội sẵn sàng báo POSITION_REQUIRED. |
| Trùng Hero | DuplicateAdvisorFailsEvenWithoutHistoricalIdentity | Báo DUPLICATE_HERO cho cả hai Sĩ có cùng HeroId dù thiếu mã nhân vật. BR-ARM-03 kiểm riêng việc trùng nhân vật lịch sử. |
| BR-ARM-04, BR-COS-02 | InvalidEquipmentCannotReplaceSavedArmy | HTTP 422 khi trùng kỹ năng, sai ô, cosmetic lạ hoặc chưa sở hữu. Giữ nguyên bản lưu. Mã BR được gán theo tham số. |
| BR-ARM-06, BR-ADM-04 | UnpublishedCatalogMismatchStopsConfirmation | HTTP 409 CONTENT_VERSION_CHANGED, trận chưa bắt đầu. |
| BR-ADV-04 | Invalid_swap_keeps_the_original_position | Thiếu Lê Lai hoặc mục tiêu, Tướng đã chết hoặc sai đối tượng đều bị từ chối. |
| BR-HRO-15, BR-EFF-05, BR-TRN-04 | QuangTrungCannotCaptureShieldedPieceOrJumpPastIt, QuangTrungRejectsBadTimingOrDiagonalDash | Chặn đi chéo, dùng khi đang hồi, ăn quân có Khiên hoặc nhảy qua quân chắn. |
| BR-TRN-04 | FinishedMatchRejectsMoveWithoutChangingBoard | MATCH_ENDED, bàn cờ không đổi. |
| BR-ADM-01, BR-ADM-03 | OnlyDesignatedOwnerCanNarrowPolicyAndDraftCannotOverrideIt, CheckDraftGuards | Kiểm quyền, phiên bản sai hoặc trùng, ghi chú trắng, SP âm hoặc vượt trần. Khi nhập cùng revision hai lần, một yêu cầu thành công và một yêu cầu nhận 409 STALE_REVISION. |
| BR-ADM-03 | CheckUnpublishableBalances | Không phát hành khi thiếu nhóm quân hỗ trợ, kỹ năng chưa được hỗ trợ hoặc thời gian không hợp lệ. |
| BR-HIS-01, quyền xem trận | ArmyV2HttpFlowPinsSelectingReleaseAndSettlesDifferentArmies | Kiểm nhật ký hành động, thứ tự và phân trang sau sequence. |
| Tương thích và phục hồi | OldSnapshotPreservesMatchIdentityAndInitializesEffectsOnce, EffectSurvivesCreationAndExpiresExactlyOnce | Đọc snapshot cũ giữ định danh, hiệu ứng được khởi tạo và hết hạn đúng một lần. |
| Replay và tiến trình nền | ImpossibleReplayMoveCannotProduceAdviceOrChangeSnapshot, WorkerRetriesAfterDependencyFailure | Nước sai không tạo gợi ý hoặc sửa snapshot. Hai worker tiếp tục thử khi phụ thuộc gặp lỗi. |

CheckDraftGuards và CheckUnpublishableBalances là các bước của ca Super Admin. Không cộng thêm số ca cho từng assertion. Mã BR trống có nghĩa là chưa xác nhận liên kết trực tiếp. Không tự cấp mã chính thức cho điều kiện mới.

## Cách đọc kết quả

- Backend CI chạy khi push vào master, ci/** hoặc mở PR vào master. Chạy Rules, API với PostgreSQL tạm, frontend, tests/web và benchmark nhanh. Khi chạy thủ công, bật `run_benchmarks` để chạy cả 7 benchmark. Sau khi các suite đạt, CI tự chạy HTTP, WebSocket, lịch sử xếp hạng và tải hỗn hợp. Smoke có log riêng, không cộng vào TRX.
- Admin Web CI chạy trên main, PR vào main hoặc chạy thủ công. Xem mã BR ở đầu tên ca trong `admin.xml`. Build gồm kiểm tra TypeScript. Đây là kiểm thử hàm của Admin, chưa thay thế thao tác trình duyệt hoặc kiểm thử Unity.
- [BusinessRules.psd1](../../tests/BusinessRules.psd1) nối tên test với mã luật. Khi đổi tên test, cập nhật liên kết cùng lần sửa. Xuất lại bằng `pwsh -File tests/Export-Evidence.ps1 -root artifacts/ci` sau khi có đủ các bộ kết quả. Script báo lỗi khi thiếu suite, ca bị bỏ qua, thất bại hoặc tham chiếu không còn tìm được.
- [report5-references.csv](../../tests/report5-references.csv) lấy từ HeroChess_Report5_Test_Report.xlsx. Đối chiếu `workbook-links.csv` theo CaseId. ReferenceOnly là liên kết theo tên hàm. ReviewVersion cần đối chiếu lại phiên bản, nhất là LINE_008 và dự báo cũ. SeparateEvidence cần minh chứng riêng. CLIE_004 cần kiểm tra giao diện hỗ trợ Lam Sơn trên bản Windows mới.
- RunnerCases đếm số bộ tham số khớp tên hàm và bộ lọc Parameter nếu có. Passed đếm kết quả đạt trong số đó. LU_010 tra ở Rules, các liên kết còn lại tra theo cột Suite. RelatedBR là mã của ca tự động liên quan. Chỉ công nhận kịch bản Excel đạt khi điều kiện, bước thực hiện và kết quả mong đợi khớp đúng lần chạy. Không cộng phần trăm coverage từ hai suite khác nhau.
