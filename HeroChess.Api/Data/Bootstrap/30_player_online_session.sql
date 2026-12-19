BEGIN;
SET LOCAL lock_timeout = '3s';
CREATE TABLE IF NOT EXISTS hero_chess.player_online_session (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    player_id uuid NOT NULL REFERENCES hero_chess.user_account(id) ON DELETE CASCADE,
    connected_at timestamptz NOT NULL,
    disconnected_at timestamptz NOT NULL CHECK (disconnected_at >= connected_at)
);
CREATE INDEX IF NOT EXISTS ix_online_session_end ON hero_chess.player_online_session (disconnected_at);
COMMIT;
