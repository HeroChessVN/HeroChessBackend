BEGIN;

CREATE TABLE IF NOT EXISTS hero_chess.player_login_event (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    player_id uuid NOT NULL REFERENCES hero_chess.user_account(id) ON DELETE CASCADE,
    occurred_at timestamptz NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_player_login_event_occurred_at
    ON hero_chess.player_login_event (occurred_at);

CREATE TABLE IF NOT EXISTS hero_chess.player_login_coverage (
    singleton boolean PRIMARY KEY CHECK (singleton),
    tracked_from timestamptz NOT NULL
);

INSERT INTO hero_chess.player_login_coverage (singleton, tracked_from)
VALUES (true, clock_timestamp()) ON CONFLICT (singleton) DO NOTHING;

COMMIT;
