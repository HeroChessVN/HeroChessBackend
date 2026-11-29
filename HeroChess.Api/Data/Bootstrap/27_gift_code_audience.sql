-- Additive upgrade. Existing gift codes retain their rewards, dates and redemption history.
BEGIN;
SET LOCAL lock_timeout='5s';
SELECT pg_advisory_xact_lock(hashtext('hero_chess_gift_code_audience'));
ALTER TABLE hero_chess.gift_code ALTER COLUMN max_redemptions DROP NOT NULL;
ALTER TABLE hero_chess.gift_code ADD COLUMN IF NOT EXISTS audience text NOT NULL DEFAULT 'all' CHECK(audience IN('all','selected'));
ALTER TABLE hero_chess.gift_code ADD COLUMN IF NOT EXISTS usage_mode text NOT NULL DEFAULT 'per_player' CHECK(usage_mode IN('per_player','single_use'));
ALTER TABLE hero_chess.gift_code ADD COLUMN IF NOT EXISTS reward_coins integer NOT NULL DEFAULT 0 CHECK(reward_coins>=0);
ALTER TABLE hero_chess.gift_code DROP CONSTRAINT IF EXISTS gift_code_reward_kind_check;
ALTER TABLE hero_chess.gift_code DROP CONSTRAINT IF EXISTS ck_gift_code_reward;
ALTER TABLE hero_chess.gift_code ADD CONSTRAINT gift_code_reward_kind_check CHECK(reward_kind IN('coin','hero','cosmetic','bundle'));
ALTER TABLE hero_chess.gift_code ADD CONSTRAINT ck_gift_code_reward CHECK(
 (reward_kind='coin' AND reward_hero_id IS NULL AND reward_cosmetic_id IS NULL)
 OR (reward_kind='hero' AND reward_hero_id IS NOT NULL AND reward_cosmetic_id IS NULL)
 OR (reward_kind='cosmetic' AND reward_cosmetic_id IS NOT NULL AND reward_hero_id IS NULL)
 OR (reward_kind='bundle' AND reward_quantity=1 AND reward_hero_id IS NULL AND reward_cosmetic_id IS NULL));
ALTER TABLE hero_chess.gift_code_redemption ADD COLUMN IF NOT EXISTS rewards jsonb NOT NULL DEFAULT '{}'::jsonb CHECK(jsonb_typeof(rewards)='object');
DO $unique_codes$
BEGIN
 IF EXISTS(SELECT 1 FROM hero_chess.gift_code GROUP BY upper(btrim(code)) HAVING count(*)>1) THEN
  RAISE EXCEPTION 'Gift codes differ only by case/whitespace. Review them before applying this migration.';
 END IF;
END
$unique_codes$;
CREATE UNIQUE INDEX IF NOT EXISTS uq_gift_code_normalized ON hero_chess.gift_code(upper(btrim(code)));
CREATE TABLE IF NOT EXISTS hero_chess.gift_code_recipient(
 gift_code_id uuid NOT NULL REFERENCES hero_chess.gift_code(id) ON DELETE CASCADE,
 player_id uuid NOT NULL REFERENCES hero_chess.user_account(id) ON DELETE CASCADE,
 PRIMARY KEY(gift_code_id,player_id)
);
ALTER TABLE hero_chess.gift_code_recipient ENABLE ROW LEVEL SECURITY;
CREATE TABLE IF NOT EXISTS hero_chess.gift_code_reward_hero(
 gift_code_id uuid NOT NULL REFERENCES hero_chess.gift_code(id) ON DELETE CASCADE,
 hero_id uuid NOT NULL REFERENCES hero_chess.hero(id),
 PRIMARY KEY(gift_code_id,hero_id)
);
ALTER TABLE hero_chess.gift_code_reward_hero ENABLE ROW LEVEL SECURITY;
REVOKE ALL ON hero_chess.gift_code_recipient FROM PUBLIC;
REVOKE ALL ON hero_chess.gift_code_reward_hero FROM PUBLIC;
DO $roles$
DECLARE r text;
BEGIN
 FOREACH r IN ARRAY ARRAY['anon','authenticated'] LOOP
  IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname=r) THEN
   EXECUTE format('REVOKE ALL ON hero_chess.gift_code_recipient FROM %I',r);
   EXECUTE format('REVOKE ALL ON hero_chess.gift_code_reward_hero FROM %I',r);
  END IF;
 END LOOP;
END
$roles$;
COMMIT;
