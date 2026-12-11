-- Schema upgrade only; publishing a release is a separate administrator action.
BEGIN;
SET LOCAL search_path = hero_chess, pg_catalog;
SELECT pg_advisory_xact_lock(hashtext('hero_chess_release_prepare_v1'));

CREATE TABLE IF NOT EXISTS game_release (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
 version varchar(80) NOT NULL UNIQUE,
 revision integer NOT NULL DEFAULT 1 CHECK (revision > 0),
 ruleset_id uuid NOT NULL UNIQUE REFERENCES ruleset(id),
 status varchar(16) NOT NULL DEFAULT 'draft' CHECK (status IN ('draft','published')),
 runtime_config jsonb NOT NULL CHECK (jsonb_typeof(runtime_config) = 'object'),
 parameter_policy jsonb NOT NULL CHECK (jsonb_typeof(parameter_policy) = 'object'),
 balance_snapshot jsonb NOT NULL CHECK (jsonb_typeof(balance_snapshot) = 'object'),
 changelog_title text NOT NULL DEFAULT '',
 changelog_body text NOT NULL DEFAULT '',
 schema_version integer NOT NULL DEFAULT 1 CHECK (schema_version > 0),
 min_client_version varchar(80) NOT NULL,
 created_by uuid REFERENCES user_account(id),
 created_at timestamptz NOT NULL DEFAULT now(),
 published_by uuid REFERENCES user_account(id),
 published_at timestamptz,
 CHECK ((status = 'draft' AND published_at IS NULL) OR (status = 'published' AND published_at IS NOT NULL))
);

-- Rename only the entry ordinal; lineup_slot remains the legacy 16-slot reference.
DO $$ BEGIN
 IF EXISTS (SELECT FROM information_schema.columns WHERE table_schema='hero_chess' AND table_name='lineup_entry' AND column_name='slot_no') THEN
  ALTER TABLE lineup_entry RENAME COLUMN slot_no TO entry_no;
 END IF;
END $$;
ALTER TABLE lineup ADD COLUMN IF NOT EXISTS is_draft boolean NOT NULL DEFAULT false;
ALTER TABLE lineup_entry ADD COLUMN IF NOT EXISTS start_x smallint;
ALTER TABLE lineup_entry ADD COLUMN IF NOT EXISTS start_y smallint;
-- Only fill entries with no coordinates; never silently overwrite a partly migrated row.
UPDATE lineup_entry e SET start_x = s.start_x, start_y = s.start_y
FROM lineup_slot s WHERE s.slot_no = e.entry_no AND s.class_code = e.class_code
 AND e.start_x IS NULL AND e.start_y IS NULL
 AND EXISTS (SELECT FROM lineup l WHERE l.id=e.lineup_id AND NOT l.is_draft
  AND NOT EXISTS (SELECT FROM game_release r WHERE r.ruleset_id=l.ruleset_id));

DO $$ BEGIN
 IF EXISTS (SELECT FROM lineup_entry WHERE (start_x IS NULL) <> (start_y IS NULL)) THEN
  RAISE EXCEPTION 'Partially populated deployment coordinates require inspection';
 END IF;
 IF NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid='hero_chess.lineup_entry'::regclass AND conname='ck_entry_coordinates') THEN
  ALTER TABLE lineup_entry ADD CONSTRAINT ck_entry_coordinates CHECK (
   (start_x IS NULL AND start_y IS NULL) OR
   (start_x IS NOT NULL AND start_y IS NOT NULL AND start_x BETWEEN 0 AND 8 AND start_y BETWEEN 0 AND 9));
 END IF;
END $$;
CREATE UNIQUE INDEX IF NOT EXISTS uq_lineup_deployment ON lineup_entry(lineup_id,start_x,start_y)
 WHERE start_x IS NOT NULL AND start_y IS NOT NULL;

-- Existing application roles must not expose draft balance/policy via direct database APIs.
REVOKE ALL ON game_release FROM PUBLIC;
DO $$ DECLARE role_name text; BEGIN
 FOREACH role_name IN ARRAY ARRAY['anon','authenticated'] LOOP
  IF EXISTS (SELECT FROM pg_roles WHERE rolname=role_name) THEN
   EXECUTE format('REVOKE ALL ON hero_chess.game_release FROM %I',role_name);
  END IF;
 END LOOP;
END $$;
-- The API retains slotNo for compatibility; the stored entry_no is not a class slot.
DO $$ DECLARE constraint_name text; BEGIN
 FOR constraint_name IN SELECT conname FROM pg_constraint
  WHERE conrelid='hero_chess.lineup_entry'::regclass AND confrelid='hero_chess.lineup_slot'::regclass LOOP
  EXECUTE format('ALTER TABLE hero_chess.lineup_entry DROP CONSTRAINT %I', constraint_name);
 END LOOP;
 IF NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid='hero_chess.lineup_entry'::regclass AND conname='ck_entry_number') THEN
  ALTER TABLE lineup_entry ADD CONSTRAINT ck_entry_number CHECK (entry_no BETWEEN 1 AND 20);
 END IF;
END $$;
CREATE OR REPLACE FUNCTION hero_chess.protect_published_release() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, hero_chess AS $$
BEGIN
 IF OLD.status='published' THEN RAISE EXCEPTION 'Published release is immutable'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS protect_published_release ON game_release;
CREATE TRIGGER protect_published_release BEFORE UPDATE OR DELETE ON game_release
 FOR EACH ROW EXECUTE FUNCTION hero_chess.protect_published_release();
CREATE OR REPLACE FUNCTION hero_chess.protect_published_ruleset() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, hero_chess AS $$
BEGIN
 IF EXISTS (SELECT FROM hero_chess.game_release WHERE ruleset_id=OLD.id AND status='published') THEN
  IF TG_OP='DELETE' OR (to_jsonb(OLD)-'is_active') IS DISTINCT FROM (to_jsonb(NEW)-'is_active') THEN
   RAISE EXCEPTION 'Published ruleset is immutable';
  END IF;
 END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS protect_published_ruleset ON ruleset;
CREATE TRIGGER protect_published_ruleset BEFORE UPDATE OR DELETE ON ruleset
 FOR EACH ROW EXECUTE FUNCTION hero_chess.protect_published_ruleset();
COMMIT;
