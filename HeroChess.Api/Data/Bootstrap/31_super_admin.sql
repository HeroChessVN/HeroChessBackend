BEGIN;
ALTER TABLE hero_chess.admin_permission ADD COLUMN IF NOT EXISTS is_super_admin boolean NOT NULL DEFAULT false;
CREATE UNIQUE INDEX IF NOT EXISTS ux_admin_single_owner ON hero_chess.admin_permission(is_super_admin) WHERE is_super_admin;

CREATE TABLE IF NOT EXISTS hero_chess.gameplay_parameter_policy (
    id integer PRIMARY KEY CHECK (id = 1),
    policy jsonb NOT NULL CHECK (jsonb_typeof(policy) = 'object'),
    revision integer NOT NULL CHECK (revision > 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by uuid REFERENCES hero_chess.user_account(id)
);
REVOKE ALL ON hero_chess.gameplay_parameter_policy FROM PUBLIC;
DO $$ DECLARE role_name text;
BEGIN
    FOREACH role_name IN ARRAY ARRAY['anon','authenticated'] LOOP
        IF EXISTS (SELECT FROM pg_roles WHERE rolname=role_name) THEN
            EXECUTE format('REVOKE ALL ON hero_chess.gameplay_parameter_policy FROM %I', role_name);
        END IF;
    END LOOP;
END $$;
INSERT INTO hero_chess.gameplay_parameter_policy(id,policy,revision)
SELECT 1,g.parameter_policy,1 FROM hero_chess.game_release g JOIN hero_chess.ruleset r ON g.ruleset_id=r.id
WHERE g.status='published' AND r.is_active ON CONFLICT (id) DO NOTHING;
COMMIT;
