# Plan cấu hình hồi chiêu và thời hạn kỹ năng bằng DB

Ngày lập: 22/11/2026.

Trạng thái 22/11/2026: đã triển khai local BE, SQL 23, demo Unity, frontend và ba tài liệu Word Hero/Skill; tiếp nối và giữ các thay đổi Lam Sơn/chống dò bẫy có sẵn. Chưa commit, push, deploy hoặc áp SQL 23 lên Supabase production. Các mục mô tả “hiện tại” bên dưới là kết quả khảo sát trước triển khai.

Kiểm chứng local: 457 test Rules pass; toàn bộ 176 test integration pass trên PostgreSQL 18 tạm, thêm một test migration từ chối drift pass (177 ca đã kiểm chứng); 33 test frontend pass và Vite build thành công. Unity Runtime C# biên dịch thành công, chưa thử Play Mode. Script cài DB mới chạy thành công; SQL 23 áp đúng số, chạy lại giữ tuning tùy chỉnh và seed/startup không reset về số cũ. Ba file Word đã cập nhật mục lục, xuất PDF bằng Word và kiểm tra bố cục.

Rollout còn lại: áp SQL 22 theo hướng dẫn Lam Sơn trước API, deploy BE/client tương thích V1/V2, rồi mới chạy thủ công `HeroChess.Api/Data/Bootstrap/23_skill_timers.sql`. Không chạy lại SQL 19/seed cũ để áp mức CD mới. Test Unity Play Mode và smoke production sau phát hành vẫn cần thực hiện.

## 1. Mục tiêu đã chốt

CD và thời hạn đều tính bằng **lượt chung tiếp theo, không tính lượt kích hoạt**. Một hành động kết thúc lượt của bất kỳ bên nào làm thời gian tiến một lượt. Timer mới tạo không giảm khi kết thúc chính hành động tạo ra nó; timer cũ vẫn giảm bình thường.

Sau khi dùng skill CD 13, ACK vẫn còn 13. Hiệu ứng thời hạn 6 vẫn còn 6 và có hiệu lực trong sáu lượt hành động tiếp theo. Nó mất sau hành động cuối cùng được hưởng hiệu lực, trước khi bên tiếp theo được phép hành động.

Các tham số cân bằng phải sửa được trên Supabase. Catalog phục vụ xem và chọn đội hình; khi trận bắt đầu, cấu hình được snapshot. Trong trận, server, bot và client đọc snapshot của trận thay vì lấy catalog mới.

## 2. Kết quả rà soát hiện trạng

Đã đối chiếu Supabase HeroChessVN và code local:

- Có sáu Command/Faction skill đang bật: Thành, Rào, Khiên, Bạch Đằng Trận Pháp, Lam Sơn Quân Lược và Hịch Xuất Quân.
- Cả sáu đã có `team_skill.cooldown_turns`; `team_skill.parameters` hiện đều là `{}`.
- Cả bốn Hero skill chủ động đã có `hero_trait.parameters.cooldownTurns`: Quang Trung 3, THĐ hệ Tượng 5, Lê Lai 8 và Trần Thủ Độ 6. THĐ có `durationTurns:3`; Trần Thủ Độ có `durationTurns:2`.
- Quang Trung vẫn áp CD từ `SkillKeys.QuangTrungCooldownTurns = 3`, bỏ qua tham số DB. Ba Hero skill còn lại đã có đường đọc parameters; THĐ vẫn có fallback cũ.
- Thành/Rào/Khiên/Hịch đang tạo thời hạn bằng các số trong handler. Bẫy Trần dùng `TurnIndex + 6`; khi trúng bẫy, engine tạo khóa chân 5 để sau lần tick đầu còn 4.
- `FrozenSkill.Parameters`, `SkillState.Parameters`, `FrozenPiece.TraitParameters` và DTO catalog đã tồn tại. Nhưng `FrozenSkillSnapshot`/`CommandSkillContext` chưa truyền parameters đến handler.
- Unity còn câu mô tả thời hạn viết cứng trong `DurationCopy`. Số đang hồi của Hero skill đã đọc từ state.

**Lựa chọn dữ liệu:** dùng các cột `parameters` JSONB đã có. Không cần tạo thêm cột duration/CD trùng thông tin. DB vẫn lưu đầy đủ các giá trị; khác biệt là sửa khóa JSON trong Supabase thay vì một cột scalar mới.

## 3. Bảng cân bằng sẽ áp dụng

Toàn bộ số dưới đây dùng quy ước mới ở mục 1.

| Kỹ năng | CD DB/code hiện tại | CD mới | Thời hạn mới |
|---|---:|---:|---|
| Thành | 14 | 13 | Công trình 6 lượt chung tiếp theo |
| Rào | 10 | 9 | Công trình 4 lượt chung tiếp theo |
| Khiên — Command skill | 14 | 13 | Khiên 4 lượt chung tiếp theo |
| Bạch Đằng Trận Pháp | 8 | 7 | Bẫy 6; khóa chân 4 lượt chung tiếp theo |
| Lam Sơn Quân Lược | 16 | 15 | Không có buff thời hạn; thời gian xem dùng deadline gốc |
| Hịch Xuất Quân | 12 | 11 | Buff Tốt 6 lượt chung tiếp theo |
| Lê Lai cứu chúa | 8 | 7 | Đổi chỗ tức thời |
| Trấn Quốc Hộ Quân | 6 | 5 | Khiên Tướng 2 lượt chung tiếp theo |
| Bạch Đằng Giang — THĐ hệ Tượng | 5 | 5 | Cọc công khai 3 lượt chung tiếp theo |
| Hành Quân Thần Tốc — Quang Trung | 3 | 7 | Di chuyển tức thời |

Giảm CD chẵn một đơn vị khi đổi quy ước giữ mốc sớm nhất dùng lại như trước. Quang Trung 3→7 là điều chỉnh sức mạnh riêng: dùng ở lượt riêng thứ nhất, sớm nhất lượt riêng thứ năm mới dùng lại.

Hiệu lực thực tế cần kiểm tra:

- Hịch 6 bao phủ ba lượt tiếp theo của người dùng, thay vì hai.
- Khiên Command 4 bảo vệ qua hai lượt địch và còn trong các lượt mình xen giữa.
- Khiên Trần Thủ Độ 2 bảo vệ một lượt địch rồi còn trong lượt mình kế tiếp; không thành hai lượt địch.
- Cọc THĐ 3 có thể tồn tại qua hai lượt địch thay vì một. Đây là tăng sức mạnh dù CD 5 không đổi.
- Khóa chân giữ bốn lượt sau nước trúng bẫy, tương ứng hai lượt tiếp theo của bên có quân bị khóa. Bỏ số bù kỹ thuật 5.

Các trait nội tại/di chuyển không có timer giữ nguyên. Bốn handler cũ Vạn Cọc/Phản Kỳ/Phá Trận/Binh Lâm không nằm trong catalog đang bật; giữ khả năng đọc lịch sử và rà đường lifecycle chung, không tự mở bán/bật lại hay đặt CD mới cho chúng. DEV skill và bản Command Cọc đã tắt giữ trạng thái tắt.

## 4. Cấu hình DB và cách chỉnh về sau

### 4.1. Command/Faction skill

CD chỉ lấy từ `team_skill.cooldown_turns`. Thời hạn chỉ lấy từ `team_skill.parameters`:

| `implementation_key` | `cooldown_turns` | `parameters` cần có |
|---|---:|---|
| `thanh` | 13 | `{"durationTurns":6}` |
| `rao` | 9 | `{"durationTurns":4}` |
| `khien` | 13 | `{"durationTurns":4}` |
| `bach_dang_tran_phap` | 7 | `{"durationTurns":6,"rootDurationTurns":4}` |
| `lam_son_quan_luoc` | 15 | `{}`; giữ các khóa khác nếu có |
| `hich_xuat_quan` | 11 | `{"durationTurns":6}` |

`durationTurns` của bẫy là thời hạn bẫy chưa kích hoạt; `rootDurationTurns` là thời hạn khóa chân sau khi trúng. Hai giá trị độc lập. Khóa chân không biến mất chỉ vì bẫy gốc đã hết hạn hoặc bị tiêu thụ.

### 4.2. Hero skill

Đọc trực tiếp các khóa đã có trong `hero_trait.parameters`:

| `implementation_key` | Các giá trị cần ghi |
|---|---|
| `quang_trung.special_move` | `cooldownTurns:7`; giữ minSteps/maxSteps và các giới hạn di chuyển hiện tại |
| `tran_hung_dao_tuong.coc` | `cooldownTurns:5`, `durationTurns:3` |
| `le_lai.swap_general` | `cooldownTurns:7` |
| `tran_thu_do.general_shield` | `cooldownTurns:5`, `durationTurns:2` |

Không thêm `durationTurns` giả cho kỹ năng tức thời. Không đổi SP, điều kiện phe, số ô chọn, giới hạn di chuyển hay chính sách phần thưởng.

Ví dụ sau rollout: sửa Hịch thành `parameters.durationTurns = 8` thì trận mới sử dụng tám lượt hiệu lực; không cần build lại BE/Unity. Giữ các khóa JSON khác khi sửa. Thay số trong description không thay gameplay; UI lấy số từ cấu hình thay vì phân tích câu chữ.

### 4.3. Validation

- Timer áp dụng cho kỹ năng đang bật phải là số nguyên dương; từ chối null, số thực, chuỗi, boolean, số âm và số gây tràn khi tính mốc hết hạn.
- V2 thiếu khóa bắt buộc phải báo lỗi cấu hình có kiểm soát trước khi chốt đội hình/bắt đầu trận; không âm thầm dùng số hardcode.
- Không tiêu lượt, CD hoặc lượt dùng khi action bị từ chối do cấu hình sai.
- Giữ kiểm tra CD lớn hơn thời hạn Khiên của Trần Thủ Độ và thời hạn tối thiểu hiện có, trừ khi có quyết định đổi luật riêng.
- Giữ các kiểm tra chống chồng Khiên, một Cọc đang hoạt động của mỗi THĐ, không cộng dồn khoảng cách Tốt thành nhiều lần và giới hạn mục tiêu hiện tại. Không dùng việc đổi timer để reset quy tắc này.
- Kiểm tra các đường sửa CD admin đang có bằng cùng quy tắc hợp lệ. Đợt này cấu hình parameters được chỉnh trong Supabase; không cần xây thêm màn hình admin.

## 5. Truyền cấu hình từ DB tới engine

Luồng cần hoàn chỉnh:

`DB → catalog/validation → FrozenLineup → GameState → dispatcher/hero handler → hiệu ứng thực tế`.

1. Mở rộng đường `FrozenSkillSnapshot`/`CommandSkillContext` để handler nhận parameters đã snapshot; không nhận tham số cân bằng từ action của client.
2. Bổ sung CD cấu hình vào `SkillState` để snapshot `/state` có cả `cooldownTurns` và `cooldownRemaining`. Parameters đã có được giữ nguyên.
3. Khởi tạo hai giá trị cấu hình từ `FrozenSkill`, không lấy catalog hiện tại khi người chơi dùng skill.
4. Factory tạo snapshot cho dispatcher phải lấy đúng cấu hình frozen. Rà mọi caller: command thật, bot simulation, forecast và `FindLegalSkillAction`; không để đường kiểm tra legal mặc định CD về 0 làm skill bị coi là sai cấu hình.
5. Thành/Rào/Khiên/Hịch đọc `durationTurns`; bẫy đọc cả `durationTurns` và `rootDurationTurns`.
6. Bẫy phải lưu thời hạn khóa chân đã chốt khi được đặt, để lúc trúng bẫy engine không dùng số 4/5 viết cứng hoặc đọc lại DB.
7. Quang Trung đọc CD trong `piece.TraitParameters`. THĐ và hai Sĩ tiếp tục dùng snapshot tương tự, nhưng bỏ fallback hardcode trên đường V2.
8. Không thay việc Quang Trung bắt đầu trận với skill sẵn sàng. CD mới áp dụng khi sử dụng skill.

`CatalogVersionService` đã hash parameters/CD. Kiểm chứng thay đổi timer thật sự làm content version đổi; không thay thuật toán hash chỉ để ghi tên phiên bản mới.

## 6. Cách xử lý timer mới

Giữ lifecycle ở đầu lượt để hết hiệu lực trước khi sinh legal actions. Không chuyển toàn bộ hệ thống sang một lifecycle khác.

### Mốc bắt đầu

- Ghi mốc `TurnIndex` khi đặt/reset CD hoặc tạo hiệu ứng/công trình.
- Ở lần chuyển ngay sau hành động tạo timer, giữ nguyên timer mới. Những timer cũ của cả hai bên vẫn giảm một.
- Từ hành động tiếp theo, giảm mỗi lần chuyển lượt. Timer về 0 thì hết hiệu lực trước khi người tiếp theo hành động.
- Dùng `TurnIndex`, không dùng `Version` hoặc `SequenceNo`: dùng Lam Sơn và chốt review tạo hai bản ghi version nhưng chỉ một lượt chơi.
- Mốc bắt đầu và số còn lại phải được clone, serialize và phục hồi trong Undo/reconnect/recovery.
- Dùng một điều kiện xác định timer mới trong lifecycle chung; không rải cộng một ở các handler.

Mốc hết hạn bẫy tính sao cho sau ACK còn đúng `durationTurns`; bản V2 của bẫy tồn tại sáu lượt tiếp theo sẽ hết trước lượt thứ bảy. Không nhầm lifetime bẫy với lifetime khóa chân được tạo sau này.

### Lam Sơn

- Khi kích hoạt, đặt CD và mốc bắt đầu nhưng chưa tick hay chuyển lượt.
- GET forecast, thu gọn UI, tải lại và reconnect không tick timer.
- Khi Đi/hết giờ chốt review: lượt kích hoạt kết thúc, CD mới vẫn nguyên số; timer cũ tiến đúng một lượt.
- Bot dùng Lam Sơn hoàn tất ngay nhưng vẫn theo cùng quy ước timer.
- Deadline lượt, idempotency và cuộc đua Đi/hết giờ giữ đúng hành vi đã triển khai.

### Debuff, timeout và hành động lỗi

- Nước đi trúng bẫy tạo khóa chân đúng 4, có mốc tạo riêng; không giảm ngay ở lần kết thúc nước trúng.
- Timeout thật vẫn làm tiến lượt và timer cũ. Timeout chốt review không tạo hai lần tick hoặc phạt AFK như timeout thông thường.
- Action lỗi và retry cùng commandId không tạo/tick timer. Chuyển quyền hoặc vô hiệu hóa một effect cũ không làm nó thành effect mới để được miễn tick lại.

### An toàn Tướng khi Khiên hết hạn

Khiên thời hạn chẵn theo V2 có thể hết đúng khi chuyển sang lượt địch. Preview và server phải cùng kiểm tra an toàn Tướng sau các hiệu ứng công khai hết hạn ở cuối nước định đi; không cho một nước chỉ an toàn nhờ Khiên rồi tự để Tướng bị chiếu ngay khi Khiên rụng. Nước không hợp lệ theo thông tin công khai bị từ chối trước commit, không thêm kiểu thua mới. Hậu quả do bẫy ẩn cắt ngang đường đi vẫn theo luật thua đã chốt, không dùng từ chối action để dò bẫy. Đưa cả tình huống này vào kiểm tra bot và forecast.

## 7. Giữ trận đang chơi và replay đúng luật cũ

Không đổi semantics của snapshot cũ chỉ vì deploy code mới.

- Dùng `ruleset.config.skillTimingVersion`: thiếu khóa là V1; sau rollout đặt 2 cho trận mới. Tận dụng Config đã được copy vào `RulesetSnapshot`.
- Lưu `GameState.skillTimingVersion`, mặc định 1 khi deserialize snapshot cũ. Khi Start trận mới, copy từ ruleset snapshot của chính trận đó, không đọc ruleset live.
- V1 giữ cách tick, fallback cấu hình cũ và CD Quang Trung 3 thực tế đã dùng trước rollout. V2 dùng timer/config mới. Đây là nhánh tương thích phục vụ dữ liệu đang tồn tại.
- Trận active giữ toàn bộ config frozen, kể cả khi DB bị chỉnh giữa trận. Undo, bot và forecast dùng timing version của state/snapshot tương ứng.
- Trận còn selecting nhưng catalog hoặc timing version đã thay đổi phải bị chặn xác nhận và được hướng dẫn tạo lại trận; không trộn ruleset V1 với catalog V2. Dùng cơ chế content-version hiện có và kiểm tra timing version khi xác nhận.
- Clone và đường nâng cấp schema hiện có phải giữ nguyên `ForecastReview` cùng các field cũ. Không reset timer hoặc ProcessedTurns khi nâng cấp dữ liệu.
- GET replay hiển thị snapshot đã lưu, không chạy lại lịch sử bằng catalog hoặc timer mới.

## 8. API và Unity/frontend

Catalog giữ shape hiện có:

- Hero: `hero.trait.parameters.cooldownTurns`, `durationTurns` khi có.
- Team skill: `teamSkills[].cooldownTurns`, `teamSkills[].parameters.durationTurns`, `rootDurationTurns` khi có.

Trong trận:

- CD/thời hạn cấu hình lấy từ metadata frozen trong state. Số đang hồi từ `cooldownRemaining` hoặc trait state hiện có; số hiệu lực còn lại từ effect/obstacle/snare thực tế.
- Bổ sung `skillTimingVersion` và CD cấu hình vào state theo cách tương thích cộng thêm field; không tạo API v2 chỉ vì thêm metadata.
- Unity bỏ fallback mô tả 4/6 lượt trong `DurationCopy`, đọc `parameters` và ghi rõ “lượt chung tiếp theo”. Hero skill bỏ số riêng trong tooltip nếu có.
- Tách nhãn “Hồi chiêu” và “Hiệu lực”; CD 13 và Khiên 4 là hai giá trị khác nhau. Không tự trừ một để khớp UI cũ.
- Thiếu metadata không tự đoán số: tải lại dữ liệu hoặc hiển thị chưa có cấu hình; khả năng dùng skill vẫn do BE xác nhận.
- Counter chỉ tiến khi nhận state authoritative. Đồng hồ 90 giây không tự làm timer theo lượt giảm.
- Danh sách đội hình dùng catalog mới; bàn đang chơi dùng state frozen, kể cả sau khi catalog được làm mới.
- Giữ lọc bẫy ẩn trong state, forecast và replay. Thêm mốc timer không được làm lộ bẫy đối phương.
- `/frontend` cập nhật tooltip/counter theo cùng contract để tiếp tục dùng làm trang test; không xây thêm màn quản trị timer.

## 9. Phạm vi file

| Nhóm | File/đường cần chạm | Mục đích |
|---|---|---|
| Timer runtime | `HeroChess.Rules/GameModels.cs`, `TurnLifecycle.cs`, `StateSchemaUpgrade.cs` | Metadata mốc tạo, timing version, clone/compatibility và tick chung |
| Truyền config | `Skills/CommandSkillDispatcher.cs`, `Skills/ICommandSkillHandler.cs` | Frozen snapshot/context/factory nhận parameters và CD cấu hình |
| Command skill | `Skills/ThanhHandler.cs`, `RaoHandler.cs`, `KhienHandler.cs`, `FactionSkillHandler.cs` | Thời hạn đọc từ snapshot; bẫy mang config khóa chân |
| Hero skill | `Skills/BachDangGiang.cs`, `AdvisorHeroSkills.cs`, `SkillKeys.cs`, `XiangqiRulesEngine.cs` | CD Quang Trung đọc DB/frozen, root không bù 5, mốc tạo timer |
| Effect cũ | `HeroChess.Rules/Effects/EffectInstance.cs`, `EffectFactory.cs`, các handler cũ còn được gọi | Lưu/clone mốc tạo và không reset khi chuyển quyền |
| Tạo/chốt trận | `HeroChess.Api/Services/MatchSelectionService.cs`, `MatchmakingService.cs`, đường tạo custom match | Snapshot timing/config nhất quán; validation trước start |
| Lượt và mô phỏng | `MatchTurnRules.cs`, `MatchCommandService.cs`, `BotEngine.cs`, `MatchReadService.cs` | Player/bot/forecast/timeout/Undo/review cùng semantics |
| Kiểm tra cấu hình | `LineupValidator.cs`, `AdminCatalogService.cs`, `CatalogVersionService.cs` | Không cho config lỗi vào trận; content version đổi đúng |
| API | `HeroChess.Contracts/ApiContracts.cs`, controller/projection nếu cần | Rà shape metadata; chỉ sửa DTO nếu có field thật sự còn thiếu |
| DB | Script mới dự kiến `23_skill_timers.sql`; seed, fresh installer, csproj/bootstrap | Cấu hình timers mới và version; bảo toàn chỉnh sửa về sau |
| Unity | `HeroChessOnlineDemo.cs`, `.HeroSkills.cs`, `.CommandSkills.cs`, các tooltip hiệu ứng/HUD liên quan | Bỏ số viết cứng, đọc cấu hình và số còn lại |
| Trang test | `frontend/src/Match.jsx`, helper/tooltip liên quan | Hiển thị đúng cấu hình frozen và counter |
| Test | Rules tests và IntegrationTests timer/skill/bot/forecast/undo/recovery | Chứng minh cùng một luật ở mọi đường thực thi |
| Tài liệu | `docs/api.md`, handoff Unity liên quan, `docs/defense/01_Hero_and_Skills_VI.docx`, bản EN và file mẫu Hero Trait | Đổi bảng CD, giải thích thời hạn và nguồn cấu hình |

Rà tài liệu Bot Algorithms nếu có mô tả timer cụ thể; chỉ cập nhật đoạn liên quan. Các tài liệu Elo/Coin và bản sao lưu không thuộc thay đổi timer.

## 10. Migration và thứ tự phát hành

1. Hoàn thiện code đọc cả V1/V2 và chạy test local trên PostgreSQL tạm. Giữ ruleset production ở V1 trong lúc chuẩn bị.
2. Chuẩn bị migration theo đúng thứ tự sau SQL 22. Sao lưu các dòng catalog/timing config liên quan trước khi thay, không cần dữ liệu người chơi.
3. Migration gộp JSON bằng khóa, giữ minSteps/maxSteps, eligibility, tên và mô tả do người dùng chỉnh. Kiểm tra đủ sáu team skill và bốn Hero skill trước khi cập nhật, dùng transaction để tránh áp một nửa.
4. Cập nhật CD/thời hạn theo bảng; không chạy lại các seed cũ để cân bằng production. Xử lý mô tả chứa số cũ có mục tiêu, giữ phần nội dung lịch sử và câu chữ khác.
5. Script phải chạy lại an toàn: nhận diện trạng thái đã áp dụng; nếu dữ liệu lệch ngoài giá trị cũ/mới dự kiến thì dừng báo rõ. Không để re-run ghi đè số đã được cân bằng thủ công sau này.
6. Backfill/seed/bootstrap cũ phải được rà để startup không đổi lại Quang Trung thành 3 hoặc ghi đè tham số mới. Dữ liệu mẫu cho fresh install dùng cấu hình mới; DB đã có dữ liệu không tự chạy lại phép cân bằng mỗi lần startup.
7. Deploy BE tương thích trước, hoàn thiện client đọc metadata và nhận biết V1/V2. Trên production, cập nhật catalog mới và `ruleset.config.skillTimingVersion = 2` trong cùng transaction, sau khi code/client đã sẵn sàng. Không mở một khoảng tạo trận V1 bằng metadata V2. Fresh install khởi tạo catalog và ruleset V2 cùng nhau.
8. Kiểm tra live chỉ đọc sau rollout: catalog có đủ keys/giá trị, tạo trận mới dùng V2, trận V1 đang chạy giữ nguyên. Kiểm tra mốc selecting cắt qua thời điểm đổi catalog bằng lỗi có kiểm soát.
9. Khi rollback, trước tiên cho trận mới quay về profile V1 bằng cấu hình đã lưu và khôi phục catalog cần thiết. BE hiện tại tiếp tục phục vụ các trận V2 còn active. Chỉ thay bằng image không hiểu V2 sau khi các trận V2 đã kết thúc.

Kiểm tra timing version/catalog ở Select/Confirm còn bảo vệ việc tạo trận đồng thời với transaction rollout: nếu các lần đọc ruleset và catalog rơi ở hai phía mốc cập nhật, không cho xác nhận snapshot lai. Nếu môi trường phát hành bắt buộc tách backfill và bật V2, phải có khoảng ngừng tạo/chốt trận mới được kiểm soát; không coi hai lần chạy SQL rời nhau là rollout nguyên tử. Không sửa state của trận active để “đồng bộ” catalog.

## 11. Các kiểm tra bắt buộc

### Cấu hình

- Đổi CD Quang Trung trên DB test: catalog và trận mới dùng đúng giá trị, không còn phụ thuộc hằng 3/7 của code.
- Đổi duration Hịch 6→8, root duration 4→2 và lifetime bẫy 6→8 độc lập: engine và UI metadata cùng thay đổi.
- DB thay đổi khi trận active: trận cũ giữ config, trận mới nhận config mới.
- Null/thiếu/sai kiểu/âm/0/tràn số bị từ chối trước start hoặc action, không tạo state nửa chừng.
- Restart API, chạy bootstrap và chạy lại migration không ghi đè chỉnh sửa hợp lệ đã lưu.

### Lượt và hiệu lực

- Sau cast, CD/effect/obstacle mới giữ nguyên; timer cũ của cả hai bên vẫn giảm đúng một.
- Hịch 6 có đúng ba lượt mình hưởng buff, sau đó hết; không cộng dồn tầm đi khi có nhiều effect cùng mã.
- Khiên 4/2, Cọc 3, bẫy 6 và root 4 hết đúng trước lượt kế tiếp, theo các ví dụ mục 3.
- Tướng đang có Khiên đi vào ô bị địch khống chế đúng nước Khiên sắp rụng: preview/server cùng loại nước tự chiếu sau hết hạn công khai; vẫn giữ hậu quả bẫy ẩn đã chốt.
- Root sau nước trúng còn đúng 4, giữ đủ hai lượt bên bị khóa; không có bước 5→4 giả nữa.
- Đặt timer CD 1 và duration 1 trên DB test để bắt lỗi lệch một; thêm trường hợp chẵn/lẻ và kiểm tra mốc có thể dùng lại.
- Mỗi skill được thử khi người dùng ở phe Red và Black.

### Luồng đặc biệt

- Lam Sơn activate/Đi/timeout/retry/GET không tạo tick dư; private forecast dùng đúng post-finalization state và timing version.
- Manual confirm chạy đua với timeout chỉ chốt một lượt.
- Undo trước/sau lượt bot khôi phục config, mốc timer, version và nhánh forecast đúng; không sống lại timer hết hạn ngoài snapshot được khôi phục.
- Reconnect và worker recovery không tick timer lần hai; background timeout thật vẫn tiến timer.
- Player command, bot simulation, forecast và legal-skill fallback cho cùng kết quả với cùng state.
- Các snapshot V1 cũ, kể cả đang review Lam Sơn, tiếp tục chạy; replay cũ đọc được sau rollout.
- UI lấy cùng số từ BE, không tự giảm mỗi giây; bẫy ẩn vẫn không bị lộ qua mốc thời gian hoặc placement.

## 12. Thứ tự triển khai và tiêu chí hoàn thành

Triển khai theo các phần: (1) contract/config validation và snapshot; (2) timer V2 + tương thích V1; (3) handler/bot/forecast/recovery; (4) migration/seed; (5) Unity/frontend; (6) test và docs.

Hoàn thành khi có thể chỉnh CD và thời hạn của cả mười skill trong DB, trận mới dùng đúng, trận đang chơi giữ luật đã chốt, mọi timer mới giữ nguyên sau ACK và các test biên/luồng đặc biệt pass. Tài liệu VI/EN phải khớp bảng đã chốt. Kiểm thử giao diện trong Unity Editor và kiểm tra live sau deploy được ghi riêng, không suy ra từ việc biên dịch thành công.

Rủi ro cân bằng cần theo dõi sau phát hành: Hịch có thêm một lượt mình tận dụng; Cọc công khai có thêm một lượt địch có thể đi qua. Không đánh đồng việc các CD giữ nhịp cũ với việc tổng sức mạnh mọi skill không đổi.
