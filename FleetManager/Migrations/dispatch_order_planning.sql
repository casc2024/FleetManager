-- Additive, transactional upgrade for order planning.
-- Executed under the existing workspace transaction/lock, without historical assignment backfill.

-- dispatch_mobile_notifications.sql
-- Run after dispatch_v45.sql and dispatch_v47.sql. Additive and repeatable.
CREATE TABLE IF NOT EXISTS dispatch.mobile_push_subscription (
  id_subscription bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  id_job bigint NOT NULL REFERENCES dispatch.job(id_job) ON DELETE CASCADE,
  installation_id uuid NOT NULL,
  session_id varchar(64) NOT NULL,
  registration_token text NOT NULL,
  platform varchar(7) NOT NULL CHECK (platform IN ('android','ios')),
  last_change_id bigint NOT NULL DEFAULT 0,
  token_hash varchar(64) NOT NULL,
  updated_at timestamptz NOT NULL DEFAULT now(),
  next_attempt_at timestamptz NOT NULL DEFAULT now(),
  failure_count integer NOT NULL DEFAULT 0,
  disabled boolean NOT NULL DEFAULT false,
  UNIQUE(id_job, installation_id),
  CHECK(length(registration_token) BETWEEN 20 AND 4096),
  CHECK(session_id ~ '^[0-9a-f]{64}$')
);
CREATE INDEX IF NOT EXISTS ix_mobile_push_due ON dispatch.mobile_push_subscription(next_attempt_at) WHERE NOT disabled;

-- dispatch_assignment_notifications.sql
-- Apply after dispatch_mobile_notifications.sql and Dispatch workspace migrations.
CREATE TABLE IF NOT EXISTS dispatch.driver_pairing (
 token_hash char(64) PRIMARY KEY, id_driver bigint NOT NULL REFERENCES dispatch.driver(id_driver),
 expires_at timestamptz NOT NULL, consumed_at timestamptz, created_by text NOT NULL
);
CREATE TABLE IF NOT EXISTS dispatch.driver_device (
 id_device uuid PRIMARY KEY, installation_id uuid NOT NULL, id_driver bigint NOT NULL REFERENCES dispatch.driver(id_driver),
 credential_hash char(64) NOT NULL UNIQUE, platform text NOT NULL CHECK(platform IN ('android','ios','web')),
 registration_token text, created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 updated_at timestamptz NOT NULL DEFAULT clock_timestamp(), revoked_at timestamptz
);
ALTER TABLE dispatch.driver_device DROP CONSTRAINT IF EXISTS driver_device_platform_check;
ALTER TABLE dispatch.driver_device ADD CONSTRAINT driver_device_platform_check CHECK(platform IN ('android','ios','web'));
CREATE UNIQUE INDEX IF NOT EXISTS ux_driver_active_installation ON dispatch.driver_device(installation_id) WHERE revoked_at IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_driver_push_target ON dispatch.driver_device(registration_token) WHERE revoked_at IS NULL AND registration_token IS NOT NULL;
CREATE TABLE IF NOT EXISTS dispatch.driver_assignment_event (
 id_event bigserial PRIMARY KEY, id_job bigint NOT NULL REFERENCES dispatch.job(id_job) ON DELETE CASCADE,
 id_driver bigint NOT NULL REFERENCES dispatch.driver(id_driver), revision integer NOT NULL,
 assigned_by text NOT NULL DEFAULT '',
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(), UNIQUE(id_job,revision)
);
ALTER TABLE dispatch.driver_assignment_event ADD COLUMN IF NOT EXISTS assigned_by text NOT NULL DEFAULT '';
CREATE TABLE IF NOT EXISTS dispatch.driver_assignment_delivery (
 id_event bigint NOT NULL REFERENCES dispatch.driver_assignment_event(id_event) ON DELETE CASCADE,
 id_device uuid NOT NULL REFERENCES dispatch.driver_device(id_device), delivered_at timestamptz,
 attempts integer NOT NULL DEFAULT 0, next_attempt_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(id_event,id_device)
);
CREATE INDEX IF NOT EXISTS ix_driver_assignment_events ON dispatch.driver_assignment_event(id_driver,id_job);
CREATE INDEX IF NOT EXISTS ix_driver_job_feed ON dispatch.job(id_driver,id_job);
CREATE TABLE IF NOT EXISTS dispatch.web_notification (
 id_notification bigserial PRIMARY KEY, id_job bigint NOT NULL REFERENCES dispatch.job(id_job) ON DELETE CASCADE,
 id_driver bigint NOT NULL REFERENCES dispatch.driver(id_driver), recipient text NOT NULL,
 kind text NOT NULL, assignment_revision integer NOT NULL DEFAULT 0, created_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
ALTER TABLE dispatch.web_notification ADD COLUMN IF NOT EXISTS assignment_revision integer NOT NULL DEFAULT 0;
ALTER TABLE dispatch.web_notification DROP CONSTRAINT IF EXISTS web_notification_id_job_kind_key;
CREATE UNIQUE INDEX IF NOT EXISTS ux_web_assignment_acceptance ON dispatch.web_notification(id_job,kind,assignment_revision);
CREATE TABLE IF NOT EXISTS dispatch.web_notification_read (
 id_notification bigint NOT NULL REFERENCES dispatch.web_notification(id_notification) ON DELETE CASCADE,
 username text NOT NULL, read_at timestamptz NOT NULL DEFAULT clock_timestamp(), PRIMARY KEY(id_notification,username)
);
CREATE OR REPLACE FUNCTION dispatch.notify_assignment_changes() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.data->>'status'='Assigned' AND
    (TG_OP='INSERT' OR OLD.data->>'status' IS DISTINCT FROM 'Assigned' OR OLD.id_driver IS DISTINCT FROM NEW.id_driver) THEN
   INSERT INTO dispatch.driver_assignment_event(id_job,id_driver,revision,assigned_by) VALUES(NEW.id_job,NEW.id_driver,NEW.revision,NEW.updated_by) ON CONFLICT DO NOTHING;
 END IF;
 IF TG_OP='UPDATE' AND OLD.data->>'status'='Assigned' AND NEW.data->>'status'='Accepted' THEN
   INSERT INTO dispatch.web_notification(id_job,id_driver,recipient,kind,assignment_revision)
     VALUES(NEW.id_job,NEW.id_driver,
       COALESCE((SELECT NULLIF(e.assigned_by,'') FROM dispatch.driver_assignment_event e WHERE e.id_job=NEW.id_job AND e.id_driver=NEW.id_driver ORDER BY e.revision DESC LIMIT 1),NEW.created_by),
       'job_accepted',COALESCE((SELECT max(e.revision) FROM dispatch.driver_assignment_event e WHERE e.id_job=NEW.id_job AND e.id_driver=NEW.id_driver),0)) ON CONFLICT DO NOTHING;
 END IF;
 RETURN NEW;
END $$;
DROP TRIGGER IF EXISTS strata_assignment_notifications ON dispatch.job;
CREATE TRIGGER strata_assignment_notifications AFTER INSERT OR UPDATE ON dispatch.job
 FOR EACH ROW EXECUTE FUNCTION dispatch.notify_assignment_changes();

-- dispatch_business_rules_v1.sql
-- Apply after dispatch_v47.sql, dispatch_assignment_notifications.sql.
-- No historical assignment is silently released. Existing active work remains usable.
ALTER TABLE dispatch.job ALTER COLUMN id_driver DROP NOT NULL;
CREATE TABLE IF NOT EXISTS dispatch.driver_otp(
 id_challenge uuid PRIMARY KEY,
 id_driver bigint REFERENCES dispatch.driver(id_driver),
 phone_hash char(64) NOT NULL,ip_hash char(64) NOT NULL,
 code_hash char(64) NOT NULL,attempts integer NOT NULL DEFAULT 0,
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),expires_at timestamptz NOT NULL,
 consumed_at timestamptz
);
CREATE INDEX IF NOT EXISTS ix_driver_otp_throttle ON dispatch.driver_otp(phone_hash,created_at);
CREATE TABLE IF NOT EXISTS dispatch.planned_load(
 id_load bigserial PRIMARY KEY,
 id_job bigint NOT NULL REFERENCES dispatch.job(id_job) ON DELETE CASCADE,
 sequence integer NOT NULL CHECK(sequence>0),
 id_ticket bigint UNIQUE REFERENCES dispatch.ticket(id_ticket),
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(id_job,sequence)
);
CREATE OR REPLACE FUNCTION dispatch.notify_assignment_changes() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NEW.id_driver IS NOT NULL AND NEW.data->>'status'='Sent' AND NEW.data->>'releasedAt' IS NOT NULL
 AND (TG_OP='INSERT' OR OLD.data->>'status' IS DISTINCT FROM 'Sent' OR OLD.data->>'releaseVersion' IS DISTINCT FROM NEW.data->>'releaseVersion') THEN
  INSERT INTO dispatch.driver_assignment_event(id_job,id_driver,revision,assigned_by)
   VALUES(NEW.id_job,NEW.id_driver,NEW.revision,NEW.updated_by) ON CONFLICT DO NOTHING;
 END IF;
 IF TG_OP='UPDATE' AND OLD.data->>'status'='Sent' AND NEW.data->>'status'='Accepted' AND NEW.updated_by LIKE 'driver:%' THEN
  INSERT INTO dispatch.web_notification(id_job,id_driver,recipient,kind,assignment_revision)
   VALUES(NEW.id_job,NEW.id_driver,COALESCE(NULLIF(NEW.data->>'releasedBy',''),NEW.created_by),'job_accepted',COALESCE((NEW.data->>'releaseVersion')::integer,0)) ON CONFLICT DO NOTHING;
 END IF;
 RETURN NEW;
END $$;
