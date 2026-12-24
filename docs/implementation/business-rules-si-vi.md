# Luật Sĩ trong Hero Chess

**Sĩ phải xuất phát ở hai góc sau của cung. Trong trận, mỗi nước đi được xét từ vị trí hiện tại của quân.** Vì vậy sau khi đổi chỗ với Tướng, Lê Lai có thể đứng ở ô mà người chơi không được chọn khi xếp đội.

## Cách đọc bàn cờ

Nhìn từ phía người chơi, cột đánh số 1–9 từ trái sang phải, hàng 1 sát người chơi. Cung nhà gồm cột 4–6 và hàng 1–3. Tọa độ trong ví dụ viết theo thứ tự (cột, hàng). Khi xây đội, BE đánh số từ 0 nên (5, 1) tương ứng với `(x=4, y=0)`.

| Vị trí trong cung | Cột 4 | Cột 5 | Cột 6 |
|---|---|---|---|
| Hàng 3, phía sông | A | B | A |
| Hàng 2 | B | A | B |
| Hàng 1, phía người chơi | A · Sĩ | B · Tướng | A · Sĩ |

A và B minh họa hai nhóm ô nối với nhau bằng bước chéo. Đi chéo một bước từ A sẽ đến A, từ B sẽ đến B. Đây là hệ quả của cách đi chéo. Máy chủ không lưu nhãn A hoặc B.

## Quy tắc nghiệp vụ

| Mã | Tình huống | Xử lý |
|---|---|---|
| BR-ADV-01 | Xây đội hình bốn hàng | Đội sẵn sàng có đúng hai Sĩ tại (4, 1) và (6, 1), Tướng tại (5, 1). Bản nháp có thể thiếu Sĩ. Sai số lượng trả `CLASS_COUNT_ADVISOR`, đặt Sĩ sai ô trả `INVALID_DEPLOYMENT`. BR-DEP-11 cấm bố trí quân ở giữa cung (5, 2) khi xây đội. |
| BR-ADV-02 | Nước đi thường của Sĩ | Đi chéo đúng một giao điểm trong cung nhà, kể cả khi ăn quân. Ô đến phải trống hoặc có quân địch được phép ăn. Sĩ có thể vào giữa cung trong trận. Áp dụng cả với Lê Lai khi đi thường. |
| BR-ADV-03 | Sĩ có đặc tính `advisor.king_step` | Nguyễn Nhạc và Nguyễn Lữ bản Sĩ có thể đi một bước ngang, dọc hoặc chéo trong cung. Đặc tính thay đổi nước đi thường, không cần kích hoạt thêm. Lê Lợi là Tướng có cách đi tương tự qua `general.king_move`. Chọn Lê Lợi không thay đổi cách đi của Sĩ bên cạnh. |
| BR-ADV-04 | Lê Lai cứu chúa | Đến lượt mình, chọn Lê Lai và Tướng đồng minh còn sống. Với `armyRulesVersion = 2`, cả hai phải đứng ở hai điểm A khác nhau trong cung nhà (bốn góc hoặc tâm). Trận cũ cho phép cả A và B. Hai quân phải còn sống, không bị giữ chân và kỹ năng phải sẵn sàng. Hai quân đổi chỗ trực tiếp, không cần đứng cạnh nhau hoặc có đường đi trống. Thành công tính một hành động, chuyển lượt và áp dụng hồi chiêu theo cấu hình đã chốt cho trận. |
| BR-ADV-05 | Sau khi đổi chỗ | Lê Lai đứng ở ô cũ của Tướng và tiếp tục đi chéo từ đó. Tướng đứng ở ô cũ của Lê Lai và giữ cách đi của chính mình. Hai quân giữ nguyên danh tính và đặc tính. |
| BR-ADV-06 | An toàn của Tướng | Mọi nước đi và kỹ năng phải để Tướng mình an toàn khi kết thúc lượt, kể cả khi hiệu ứng hết hạn. Nếu đang bị chiếu, hành động phải giải được chiếu. Không được để hai Tướng nhìn thẳng nhau trên cột trống. Đổi chỗ không an toàn trả `KING_IN_CHECK`, giữ nguyên bàn cờ, lượt và hồi chiêu. |

## Ví dụ để demo

1. **Xếp đội.** Thử đặt Lê Lai ở (5, 2). Máy chủ từ chối vì Sĩ sai vị trí xuất phát. Đặt lại ở (4, 1). Trong trận, Lê Lai có thể đi chéo tới (5, 2) nếu hợp lệ.
2. **Đổi chỗ.** Từ thế Lê Lai (4, 1), Tướng (5, 1), yêu cầu đổi bị từ chối vì Tướng ở điểm B. Khi Tướng đã tới (5, 2) và cả hai an toàn, đổi chỗ thành công. Lê Lai tới tâm cung, Tướng tới (4, 1). Lê Lai cũng có thể đổi ngang hoặc dọc giữa hai góc nếu Tướng an toàn.
3. **Đổi chỗ vào đường chiếu.** Trở lại thế trước khi đổi. Đặt Xe địch ở (4, 6) với đường dọc thông tới (4, 1). Đổi chỗ sẽ đưa Tướng vào tầm Xe, nên máy chủ từ chối. Người chơi vẫn được chọn nước khác.
4. **Các nhánh lỗi khác.** Chọn sai mục tiêu hoặc có quân ngoài cung trả `INVALID_TARGET`. Một trong hai quân bị giữ chân trả `PIECE_ROOTED`. Kỹ năng còn hồi chiêu trả `SKILL_ON_COOLDOWN`.

## Đối chiếu mã nguồn

- [Bố trí quân](../../HeroChess.Rules/ArmyDeployment.cs) · [Nước thường](../../HeroChess.Rules/XiangqiRulesEngine.cs) · [Đặc tính đi tám hướng](../../HeroChess.Rules/MovementHandlers.cs)
- [Điều kiện đổi chỗ](../../HeroChess.Rules/Skills/AdvisorHeroSkills.cs) · [Kiểm tra an toàn trước khi chuyển lượt](../../HeroChess.Api/Services/MatchTurnRules.cs)
- [Test nước đi](../../tests/HeroChess.Rules.Tests/XiangqiRulesEngineTests.cs) · [Test kỹ năng Sĩ](../../tests/HeroChess.Rules.Tests/AdvisorHeroSkillsTests.cs) · [Test từ chối đổi chỗ khi Tướng bị chiếu](../../tests/HeroChess.IntegrationTests/AdvisorTraitFlowTests.cs)
