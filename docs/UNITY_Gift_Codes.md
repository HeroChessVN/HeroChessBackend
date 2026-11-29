# Gift Code — Unity và AdminWeb

## Quy tắc

- Quà mới là một gói **Coin và/hoặc nhiều hero khác nhau** (tối đa 50 hero). Hero đã sở hữu được bỏ qua, không đổi ra Coin; các hero còn lại và Coin vẫn được trao. Nếu tất cả hero đã sở hữu và gói không có Coin, trả `NO_REWARDS_AVAILABLE` và không tiêu mã.
- Đối tượng độc lập với giới hạn dùng: `audience=all` (tất cả) hoặc `selected` (các UUID được chỉ định).
- `usageMode=per_player`: mỗi tài khoản tối đa một lần; `maxRedemptions=null` là không giới hạn tổng lượt.
- `usageMode=single_use`: chỉ một lần nhận **thành công** trên toàn server. Nếu giới hạn đối tượng, chỉ người trong danh sách được tranh lượt này.
- `expiresAt=null`: không hết hạn. Nếu có, mã hết hiệu lực khi giờ server **bằng hoặc sau** thời điểm đó. `startsAt` có thể hẹn giờ.
- Bật/tắt mã là điều kiện riêng. Phần thưởng, đối tượng và kiểu dùng cố định sau khi tạo; có thể sửa thời hạn, tổng lượt (trừ mã một lần toàn server) và bật/tắt. Tạo mã mới nếu muốn đổi quà/đối tượng.
- Mã không phân biệt hoa thường; bỏ khoảng trắng hai đầu. Mã tự đặt gồm 3–64 chữ ASCII, số, `-`, `_`; để trống khi tạo để sinh ngẫu nhiên 12 ký tự.
- BE khóa mã và ví trong transaction; trao quà và ghi lịch sử cùng thành công hoặc cùng rollback. Request bị từ chối không tiêu mã.

## Unity: nhận quà

Đăng nhập bằng tài khoản Player đang hoạt động, dùng bearer token hiện có:

```http
POST /api/v1/gift-codes/redeem
Content-Type: application/json
Authorization: Bearer <access-token>

{"code":"HEROCHESSWELCOME"}
```

Ví dụ nhận gói Coin và hai hero (một hero đã sở hữu nên bị bỏ qua):

```json
{
  "code":"HEROCHESSWELCOME", "rewardKind":"bundle", "rewardQuantity":1,
  "heroId":null, "cosmeticId":null, "coinBalance":"1200",
  "rewards": {
    "coinAmount":200,
    "heroes":[{"heroId":"<UUID-hero-moi>","heroName":"Lê Lợi","heroCode":"le-loi-general"}],
    "skippedHeroIds":["<UUID-hero-da-so-huu>"]
  }
}
```

Unity đọc `rewards.coinAmount` và `rewards.heroes[]` để hiện quà **thực nhận**; `skippedHeroIds[]` là hero đã sở hữu. `rewardQuantity=1` là số gói, không phải số hero hoặc Coin. `coinBalance` là số dư thực tế. Sau thành công tải lại `/me` và danh sách hero sở hữu. Mã cũ `coin`/`hero` tiếp tục hoạt động và có thêm `rewards`; lịch sử trước khi nâng cấp có thể không có trường này, dùng các field cũ làm fallback. `cosmeticId` giữ tương thích cho mã cũ.

Giao diện: ô nhập mã, nút **Nhận quà**, trạng thái đang xử lý và popup kết quả. Khóa nút khi đang gửi; không cộng Coin hoặc thêm hero cục bộ trước khi BE chấp nhận. Không tự retry POST sau lỗi mạng: tải lại hồ sơ và cho người dùng bấm lại; nếu lần trước đã commit thì BE trả đã nhận/hết lượt và không trao trùng.

| HTTP / code | Thông báo gợi ý |
|---|---|
| 400 `CODE_REQUIRED`, `INVALID_GIFT_CODE` | Kiểm tra mã đã nhập |
| 404 `GIFT_CODE_NOT_FOUND` | Mã không tồn tại |
| 403 `GIFT_CODE_NOT_ELIGIBLE` | Mã không dành cho tài khoản này |
| 409 `GIFT_CODE_NOT_STARTED` | Mã chưa đến thời gian sử dụng |
| 409 `GIFT_CODE_EXPIRED` | Mã đã hết hạn |
| 409 `GIFT_CODE_INACTIVE` | Mã đã tắt |
| 409 `GIFT_CODE_EXHAUSTED` | Mã đã được sử dụng hết |
| 409 `GIFT_CODE_ALREADY_REDEEMED` | Tài khoản đã nhận quà từ mã này |
| 409 `NO_REWARDS_AVAILABLE` | Đã sở hữu toàn bộ hero, gói không có Coin; mã chưa bị tiêu |
| 409 `HERO_ALREADY_OWNED` | Đã sở hữu hero; mã chưa bị tiêu bởi lần thử này |
| 409 `GIFT_REWARD_UNAVAILABLE` | Phần thưởng hiện không khả dụng |
| 429 | Chờ theo `Retry-After` nếu có |

Điều kiện hết lượt được kiểm tra trước lịch sử cá nhân; mã một lần toàn server có thể trả `GIFT_CODE_EXHAUSTED` khi chính người đã nhận nhập lại.

## AdminWeb / API

Giữ các route `/api/v1/admin/gift-codes`, `/{id}`, `/{id}/redemptions`. GET dùng policy `admin-read:giftcode`; tạo/sửa và danh sách chọn người nhận dùng `admin-write:giftcode`, theo cơ chế permission miền `giftcode` hiện có. Endpoint chọn người nhận không yêu cầu quyền quản lý Player và không trả email/ví.

```http
GET /api/v1/admin/gift-codes/players?query=K7M2&sort=uid&limit=20
```

`sort=name|uid`, tìm theo tên hoặc UID, cursor từ `nextCursor`; mỗi trang 1–50 người. Trả `{items:[{playerId,displayName,uid}],nextCursor,total}`; chỉ gồm Player active, không gồm Admin. Đổi tìm kiếm/cách sắp xếp thì bỏ cursor cũ. Lưu `playerId` UUID, không dùng tên hay UID làm khóa quyền nhận.

Ví dụ tạo gói Coin và nhiều hero vĩnh viễn cho hai người:

```json
{
  "code":"QUADENBU", "rewardKind":"bundle", "rewardQuantity":1,
  "coinAmount":200, "rewardHeroIds":["<UUID-hero-1>","<UUID-hero-2>"],
  "rewardHeroId":null, "rewardCosmeticId":null,
  "audience":"selected", "playerIds":["<UUID-1>","<UUID-2>"],
  "usageMode":"per_player", "maxPerPlayer":1, "maxRedemptions":null,
  "startsAt":null, "expiresAt":null, "isActive":true,
  "reason":"Đền bù cho người chơi"
}
```

Tất cả người chơi: `audience=all`, `playerIds=[]`. Mã duy nhất toàn server: `usageMode=single_use`, server đặt `maxRedemptions=1`. Gói chỉ Coin dùng `rewardHeroIds=[]`; gói chỉ hero dùng `coinAmount=0`. Ít nhất phải có Coin > 0 hoặc một hero đang bật, không phải DEV/test fixture. UUID hero trùng được gộp, không trao bản sao. Các request cũ `coin`/`hero` vẫn được hỗ trợ.

Danh sách chỉ định giới hạn 200 người/mã; UUID trùng được gộp. Mã mở cho tất cả không có giới hạn số người nhận theo danh sách. Không có API công khai liệt kê mã hoặc người nhận.

PATCH `/{id}`: dùng các field cũ `isActive`, `expiresAt`, `maxRedemptions`, `maxPerPlayer=1`, `reason`. Để bỏ hết hạn gửi `clearExpiry=true` và không gửi `expiresAt`; bỏ giới hạn tổng gửi `clearMaxRedemptions=true` và không gửi `maxRedemptions`. Không đồng thời đặt và xóa một giới hạn. Không cho tổng lượt nhỏ hơn số lượt đã nhận; mã single-use không được tăng hoặc bỏ giới hạn một.

Response admin có `rewards:{coinAmount,heroes:[{heroId,heroName,heroCode}]}` là quà cấu hình. Lịch sử `/{id}/redemptions` có `rewards` là quà thực nhận và `skippedHeroIds`; tên hero được chụp tại thời điểm nhận. Response admin bổ sung `audience`, `usageMode`, `recipients:[{playerId,displayName,uid}]`; `maxRedemptions` nay nullable. Audit lưu thao tác và danh sách đối tượng. Lịch sử nhận cũ giữ nguyên; kể cả mã cũ từng cho nhiều lần, BE mới giới hạn một lần/tài khoản cho các lần nhận tiếp theo.

## Triển khai

1. Dùng BE đã có UID chữ-số và chạy SQL 26 nếu chưa có UID.
2. Với bootstrap tắt trên Azure, chạy **`HeroChess.Api/Data/Bootstrap/27_gift_code_audience.sql`** trong Supabase trước khi khởi động BE mới. Script thêm cột audience/usage/reward_coins, cho phép tổng lượt null, thêm bảng người nhận và danh sách hero trong gói với khóa ngoại và RLS; lịch sử thêm receipt JSON. Nếu đã chạy bản SQL 27 trước khi bổ sung gói nhiều hero, chạy lại **bản SQL 27 mới nhất** trước khi deploy BE. Nếu mã cũ trùng khi bỏ khoảng trắng/hoa thường, script báo lỗi và rollback để kiểm tra; không tự gộp/xóa mã cũ.
3. Deploy BE Azure và AdminWeb Vercel cùng hợp đồng mới. Bootstrap bật cũng tự chạy SQL 27; fresh installer đã có script.
4. Test nhận Coin + nhiều hero, bỏ qua hero đã có, mã không còn quà, mã chỉ định, mã một lần toàn server và mã hết hạn bằng tài khoản test trước khi phát mã thật.

Không sửa source Unity, không tạo mã hoặc phát Coin/hero trên production trong lượt triển khai source này.
