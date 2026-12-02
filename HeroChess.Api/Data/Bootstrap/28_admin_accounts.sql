-- Preserve audit/Gift Code authorship when an administrator account is removed.
ALTER TABLE hero_chess.user_account ADD COLUMN IF NOT EXISTS admin_deleted_at timestamptz;
