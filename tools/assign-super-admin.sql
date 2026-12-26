-- Manual, one-time production step. Never run from application bootstrap.
BEGIN;
DO $owner$
DECLARE owner_id uuid;
BEGIN
    SELECT id INTO STRICT owner_id FROM hero_chess.user_account
    WHERE lower(email)='adminherochessvn@gmail.com' AND role='admin'
      AND status='active' AND admin_deleted_at IS NULL FOR UPDATE;
    LOCK TABLE hero_chess.admin_permission IN SHARE ROW EXCLUSIVE MODE;
    IF EXISTS (SELECT FROM hero_chess.admin_permission WHERE is_super_admin AND admin_user_id<>owner_id)
    THEN RAISE EXCEPTION 'Another Super Admin exists'; END IF;
    IF EXISTS (SELECT FROM hero_chess.admin_permission WHERE is_super_admin) THEN RETURN; END IF;
    INSERT INTO hero_chess.admin_permission(admin_user_id,permissions,is_super_admin)
    VALUES(owner_id,ARRAY['*'],true)
    ON CONFLICT(admin_user_id) DO UPDATE SET is_super_admin=true,updated_at=now(),updated_by=NULL;
    UPDATE hero_chess.user_account SET security_stamp=gen_random_uuid()::text WHERE id=owner_id;
    INSERT INTO hero_chess.admin_audit_log(actor_user_id,action,entity_type,entity_id,before_data,after_data,reason)
    VALUES(owner_id,'admin.owner.bootstrap','admin',owner_id::text,'{"isSuperAdmin":false}','{"isSuperAdmin":true}',
           'Manual DB bootstrap by ' || session_user || ' (actor ID denotes designated account)');
END $owner$;
COMMIT;
