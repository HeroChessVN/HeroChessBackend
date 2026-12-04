# Cosmetic prices in Admin Shop

Open **Cửa hàng → Cosmetic — Bàn cờ và bộ quân → Sửa giá**. Enter the new coin price and a reason (1–500 characters), then save. The list refreshes after a successful update; a failed save keeps the entered values for retry.

- `GET /api/v1/admin/shop/cosmetics`: lists board skins and piece sets, including disabled entries. Each row includes `id`, `kind` (`board` or `piece`), `code`, `name`, `coinPrice` and `isEnabled`.
- `PATCH /api/v1/admin/board-cosmetics/{id}/price`: updates a board skin price.
- `PATCH /api/v1/admin/piece-cosmetics/{id}/price`: updates a piece set price.

Both price endpoints accept `{ "coinPrice": "250", "reason": "Seasonal price adjustment" }`. Coin prices are integer strings from `0` to `9223372036854775807`; the `mac-dinh` board and piece set must stay free. The catalog requires Admin + ShopRead; writes require Admin + ShopWrite.

The price update and `price.update` audit entry commit together under a row lock. Audit entries identify the admin, cosmetic (`board_cosmetic` or `piece_cosmetic`), old price, new price, time and trimmed reason. View them in **Nhật ký thao tác**. Purchases use the stored price at purchase time; existing ownership is unchanged.

Deploy both the backend and HeroChessAdminWeb for this feature. No database migration or Unity change is required.

Regression check (disposable PostgreSQL only; see [tests/README.md](../tests/README.md)):

```powershell
dotnet test tests/HeroChess.IntegrationTests/HeroChess.IntegrationTests.csproj --filter FullyQualifiedName~Admin_cosmetic_prices_validate_audit_and_apply_to_purchases
```
