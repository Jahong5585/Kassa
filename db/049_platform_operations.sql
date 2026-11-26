BEGIN;

CREATE TABLE platform_team_roles (
 issuer text NOT NULL, subject text NOT NULL,
 role text NOT NULL CHECK (role IN ('support','administrator','release')),
 PRIMARY KEY(issuer,subject,role),
 FOREIGN KEY(issuer,subject) REFERENCES platform_staff
);
INSERT INTO platform_team_roles SELECT issuer,subject,
 CASE WHEN can_write THEN 'administrator' ELSE 'support' END FROM platform_staff;

ALTER TABLE organizations ADD COLUMN suspended_at timestamptz;
ALTER TABLE stores ADD COLUMN suspended_at timestamptz;
ALTER TABLE register_device_bindings ADD COLUMN platform_revoked_by text;
ALTER TABLE register_device_bindings DROP CONSTRAINT IF EXISTS register_device_bindings_check;
ALTER TABLE register_device_bindings ADD CONSTRAINT binding_revoke_actor CHECK (
 (revoked_at IS NULL AND revoked_by IS NULL AND platform_revoked_by IS NULL AND revoked_reason IS NULL) OR
 (revoked_at IS NOT NULL AND (revoked_by IS NOT NULL OR platform_revoked_by IS NOT NULL) AND revoked_reason IS NOT NULL));
-- Existing duplicate bindings must be reviewed explicitly before migration.
CREATE UNIQUE INDEX one_live_device_per_register
 ON register_device_bindings(org_id,store_id,register_id) WHERE revoked_at IS NULL;

CREATE TABLE platform_audit (
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 occurred_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 issuer text NOT NULL, subject text NOT NULL, action text NOT NULL,
 org_id uuid, store_id uuid, register_id uuid, device_id uuid,
 result text NOT NULL, reason text, request_id text
);
CREATE INDEX platform_audit_scope_time ON platform_audit(store_id,occurred_at DESC);
-- Preserve existing platform history in the unified read model.
INSERT INTO platform_audit(occurred_at,issuer,subject,action,org_id,store_id,result,reason)
 SELECT occurred_at,issuer,subject,action,org_id,store_id,'succeeded',reason FROM platform_store_events;
CREATE FUNCTION platform_mirror_store_event() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  INSERT INTO platform_audit(occurred_at,issuer,subject,action,org_id,store_id,result,reason)
   VALUES(NEW.occurred_at,NEW.issuer,NEW.subject,NEW.action,NEW.org_id,NEW.store_id,'succeeded',NEW.reason);
  RETURN NEW;
 END $$;
CREATE TRIGGER platform_store_event_audit AFTER INSERT ON platform_store_events
 FOR EACH ROW EXECUTE FUNCTION platform_mirror_store_event();
CREATE TABLE platform_support_grants (
 id uuid PRIMARY KEY, issuer text NOT NULL, subject text NOT NULL,
 org_id uuid NOT NULL, store_id uuid NOT NULL, ticket text NOT NULL,
 expires_at timestamptz NOT NULL, revoked_at timestamptz, version int NOT NULL DEFAULT 1,
 FOREIGN KEY(org_id,store_id) REFERENCES stores
);
CREATE TABLE platform_device_health (
 org_id uuid NOT NULL, store_id uuid NOT NULL, register_id uuid NOT NULL, device_id uuid NOT NULL,
 platform text NOT NULL CHECK(platform IN ('Desktop','Android')),
 client_version text NOT NULL, received_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 pending_count int NOT NULL CHECK(pending_count>=0), oldest_pending_at timestamptz,
 error_code text, request_id text, update_error text,
 PRIMARY KEY(org_id,store_id,register_id,device_id),
 FOREIGN KEY(org_id,store_id,register_id) REFERENCES registers
);
CREATE TABLE platform_incidents (
 id uuid PRIMARY KEY, org_id uuid, store_id uuid, register_id uuid, device_id uuid,
 kind text NOT NULL, opened_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 last_signal_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 resolved_at timestamptz, acknowledged_at timestamptz
);
CREATE UNIQUE INDEX platform_incident_dedup ON platform_incidents
 (kind,coalesce(store_id,'00000000-0000-0000-0000-000000000000'),coalesce(register_id,'00000000-0000-0000-0000-000000000000'),coalesce(device_id,'00000000-0000-0000-0000-000000000000'))
 WHERE resolved_at IS NULL;
CREATE TABLE platform_backup_checks (
 id uuid PRIMARY KEY, kind text NOT NULL CHECK(kind IN ('backup','restore')),
 succeeded boolean NOT NULL, completed_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 checked_database text NOT NULL, checksum text NOT NULL, error_code text
);
-- Trusted backup jobs report without storing a developer's OIDC token or bypassing MFA.
DO $$ BEGIN
 IF NOT EXISTS(SELECT FROM pg_roles WHERE rolname='kasa_backup_reporter') THEN
  CREATE ROLE kasa_backup_reporter NOLOGIN;
 END IF;
END $$;
CREATE FUNCTION record_platform_backup(p_kind text,p_succeeded boolean,p_database text,p_checksum text,p_error text DEFAULT NULL)
 RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 DECLARE result_id uuid := gen_random_uuid();
 BEGIN
  IF p_kind IS NULL OR p_kind NOT IN ('backup','restore') OR p_succeeded IS NULL OR
    p_database IS NULL OR length(p_database) NOT BETWEEN 1 AND 120 OR
    p_checksum IS NULL OR p_checksum !~ '^[0-9a-fA-F]{64}$' OR
    p_error IS NOT NULL AND (length(p_error)>100 OR p_error ~ '[[:cntrl:]]') THEN
   RAISE EXCEPTION 'invalid_backup_result' USING ERRCODE='22023';
  END IF;
  INSERT INTO public.platform_backup_checks(id,kind,succeeded,checked_database,checksum,error_code)
    VALUES(result_id,p_kind,p_succeeded,p_database,lower(p_checksum),p_error);
  INSERT INTO public.platform_audit(issuer,subject,action,result,reason)
    VALUES('database-job',session_user,'backup.'||p_kind,
      CASE WHEN p_succeeded THEN 'succeeded' ELSE 'failed' END,'Результат задания резервного копирования');
  RETURN result_id;
 END $$;
REVOKE ALL ON FUNCTION record_platform_backup(text,boolean,text,text,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION record_platform_backup(text,boolean,text,text,text) TO kasa_backup_reporter;
CREATE TABLE platform_invites (
 id uuid PRIMARY KEY, supplier_id uuid NOT NULL REFERENCES trade_suppliers,
 token_digest bytea NOT NULL, expires_at timestamptz NOT NULL, consumed_at timestamptz
);
CREATE TABLE common_products (
 id uuid PRIMARY KEY, name text NOT NULL, unit text NOT NULL CHECK(unit IN ('piece','kg')),
 requires_expiry boolean NOT NULL, revision int NOT NULL DEFAULT 1,
 merged_into uuid REFERENCES common_products, CHECK(id<>merged_into)
);
CREATE TABLE common_barcodes (
 code text PRIMARY KEY, product_id uuid NOT NULL REFERENCES common_products
);
CREATE TABLE common_proposals (
 id uuid PRIMARY KEY, org_id uuid NOT NULL, store_id uuid NOT NULL,
 name text NOT NULL, barcode text NOT NULL, unit text NOT NULL CHECK(unit IN ('piece','kg')),
 requires_expiry boolean NOT NULL, status text NOT NULL DEFAULT 'pending'
 CHECK(status IN ('pending','approved','rejected')), revision int NOT NULL DEFAULT 1,
 FOREIGN KEY(org_id,store_id) REFERENCES stores
);
CREATE TABLE platform_releases (
 id uuid PRIMARY KEY, platform text NOT NULL CHECK(platform IN ('Desktop','Android')),
 version text NOT NULL, file_name text NOT NULL, sha256 text NOT NULL,
 signature text NOT NULL, signer_key_id text NOT NULL, api_min int NOT NULL, api_max int NOT NULL,
 changes text NOT NULL, channel text NOT NULL DEFAULT 'draft' CHECK(channel IN ('draft','test','groups','stopped')),
 revision int NOT NULL DEFAULT 1, created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 UNIQUE(platform,version), CHECK(api_min>0 AND api_max>=api_min)
);
CREATE TABLE platform_release_groups (
 release_id uuid NOT NULL REFERENCES platform_releases, org_id uuid NOT NULL, store_id uuid NOT NULL,
 PRIMARY KEY(release_id,org_id,store_id), FOREIGN KEY(org_id,store_id) REFERENCES stores
);

CREATE VIEW platform_register_cards AS
 SELECT r.org_id, r.store_id, r.id, r.name, r.active,
 b.id AS binding_id,b.device_id,b.device_name,b.version AS binding_version,
 b.last_seen_at AS binding_last_seen,h.platform,h.client_version,h.received_at AS telemetry_at,
 h.pending_count,h.oldest_pending_at,h.error_code,h.request_id,h.update_error,
 sh.id AS shift_id,sh.opened_at,
 CASE WHEN b.id IS NULL THEN 'free' ELSE 'occupied' END AS occupancy,
 CASE WHEN sh.id IS NULL THEN 'closed' ELSE 'open' END AS shift_status,
 CASE WHEN h.received_at IS NULL OR h.received_at < statement_timestamp()-interval '5 minutes'
 THEN 'Нет свежих данных' ELSE 'Актуально' END AS freshness
 FROM registers r
 LEFT JOIN register_device_bindings b ON (b.org_id,b.store_id,b.register_id)=(r.org_id,r.store_id,r.id) AND b.revoked_at IS NULL
 LEFT JOIN LATERAL (SELECT * FROM platform_device_health x WHERE
 (x.org_id,x.store_id,x.register_id)=(r.org_id,r.store_id,r.id) AND (b.device_id IS NULL OR x.device_id=b.device_id)
 ORDER BY x.received_at DESC LIMIT 1) h ON true
 LEFT JOIN shifts sh ON (sh.org_id,sh.store_id,sh.register_id)=(r.org_id,r.store_id,r.id) AND sh.closed_at IS NULL;

GRANT SELECT,INSERT,UPDATE ON platform_team_roles,platform_support_grants,platform_device_health,
 platform_incidents,platform_backup_checks,platform_invites,common_products,common_barcodes,common_proposals,
 platform_releases,platform_release_groups TO kasa_api;
GRANT SELECT,INSERT ON platform_audit TO kasa_api;
GRANT USAGE,SELECT ON SEQUENCE platform_audit_id_seq TO kasa_api;
GRANT SELECT ON platform_register_cards TO kasa_api;
GRANT UPDATE(suspended_at) ON organizations,stores TO kasa_api;
GRANT UPDATE(platform_revoked_by) ON register_device_bindings TO kasa_api;
GRANT UPDATE(active) ON trade_suppliers,trade_supplier_accounts TO kasa_api;
-- Temp tables contain technical signal IDs only, and live for one transaction.
DO $$ BEGIN EXECUTE format('GRANT TEMPORARY ON DATABASE %I TO kasa_api',current_database()); END $$;
GRANT DELETE ON platform_release_groups TO kasa_api;
CREATE TABLE platform_access_requests(
 id uuid PRIMARY KEY,org_id uuid NOT NULL,store_id uuid NOT NULL,
 ticket text NOT NULL,requested_by text NOT NULL,created_at timestamptz NOT NULL DEFAULT statement_timestamp(),
 used_at timestamptz,FOREIGN KEY(org_id,store_id) REFERENCES stores
);
GRANT SELECT,INSERT,UPDATE ON platform_access_requests TO kasa_api;
CREATE TABLE platform_register_transfers(
 org_id uuid NOT NULL,store_id uuid NOT NULL,register_id uuid NOT NULL,
 device_id uuid NOT NULL,expires_at timestamptz NOT NULL,consumed_at timestamptz,
 PRIMARY KEY(org_id,store_id,register_id), FOREIGN KEY(org_id,store_id,register_id) REFERENCES registers
);
GRANT SELECT,INSERT,UPDATE ON platform_register_transfers TO kasa_api;

COMMIT;
