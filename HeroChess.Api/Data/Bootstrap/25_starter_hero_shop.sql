-- Run once against an existing catalogue; new installations already use these prices.
-- Preserve starter grants, ownership, enabled flags and any positive admin-configured prices.
UPDATE hero_chess.hero
SET coin_price = CASE WHEN coin_price = 0 THEN 100 ELSE coin_price END,
    is_in_shop = true
WHERE is_starter AND NOT is_test_fixture AND asset_key IS NOT NULL
  AND (coin_price = 0 OR NOT is_in_shop);
