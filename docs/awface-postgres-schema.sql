CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE TYPE tenant_status AS ENUM ('ACTIVE', 'BLOCKED', 'CANCELLED');
CREATE TYPE journey_type AS ENUM ('LIVENESS', 'LIVENESS_FACE_BUREAU', 'LIVENESS_FACE_BUREAU_DOCUMENT');
CREATE TYPE journey_status AS ENUM (
  'CREATED',
  'CONSENT_ACCEPTED',
  'CONSENT_REFUSED',
  'APPKEY_CREATED',
  'LIVENESS_STARTED',
  'COMPLETED',
  'FAILED',
  'AWAITING_DOCUMENT'
);
CREATE TYPE consent_decision AS ENUM ('ACCEPTED', 'REFUSED');

CREATE TABLE awface_admin_user (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  email varchar(255) NOT NULL UNIQUE,
  password_hash text NOT NULL,
  active boolean NOT NULL DEFAULT true,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE awface_tenant (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  name varchar(180) NOT NULL,
  integration_token varchar(255) NOT NULL UNIQUE,
  status tenant_status NOT NULL DEFAULT 'ACTIVE',
  terms_url text NOT NULL,
  privacy_url text NOT NULL,
  logo_base64 text,
  theme text NOT NULL DEFAULT 'LIGHT',
  primary_color text NOT NULL DEFAULT '#007060',
  secondary_color text NOT NULL DEFAULT '#315f88',
  callback_url text NOT NULL,
  secure_callback_token text NOT NULL,
  callback_oauth_enabled boolean NOT NULL DEFAULT false,
  callback_oauth_token_url text,
  callback_oauth_client_id text,
  callback_oauth_client_secret_ciphertext text,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now(),
  cancelled_at timestamptz
);

CREATE TABLE awface_tenant_liveness_credential (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id uuid NOT NULL REFERENCES awface_tenant(id),
  journey_type journey_type NOT NULL,
  provider_user varchar(255) NOT NULL,
  provider_pass_ciphertext text NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (tenant_id, journey_type)
);

CREATE TABLE awface_liveness_journey (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id uuid NOT NULL REFERENCES awface_tenant(id),
  journey_type journey_type NOT NULL,
  liveness_engine varchar(3) NOT NULL DEFAULT 'V10' CHECK (liveness_engine IN ('V9', 'V10')),
  cpf_hash text NOT NULL,
  cpf_ciphertext text NOT NULL,
  full_name_ciphertext text NOT NULL,
  birth_date_ciphertext text NOT NULL,
  external_client_id varchar(255) NOT NULL,
  appkey text UNIQUE,
  appkey_created_at timestamptz,
  status journey_status NOT NULL DEFAULT 'CREATED',
  user_agent text,
  launch_token_hash text,
  launch_expires_at timestamptz,
  launch_consumed_at timestamptz,
  host_reference text,
  host_metadata jsonb,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now(),
  completed_at timestamptz
);

CREATE INDEX awface_liveness_journey_tenant_idx ON awface_liveness_journey (tenant_id, created_at DESC);
CREATE INDEX awface_liveness_journey_external_idx ON awface_liveness_journey (tenant_id, external_client_id);
CREATE INDEX awface_liveness_journey_appkey_idx ON awface_liveness_journey (appkey);
CREATE UNIQUE INDEX ux_awface_liveness_journey_launch_token_hash
  ON awface_liveness_journey (launch_token_hash)
  WHERE launch_token_hash IS NOT NULL;
CREATE INDEX ix_awface_liveness_journey_launch_expires_at
  ON awface_liveness_journey (launch_expires_at)
  WHERE launch_token_hash IS NOT NULL;

CREATE TABLE awface_liveness_appkey_history (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  appkey text NOT NULL UNIQUE,
  liveness_engine varchar(3) NOT NULL CHECK (liveness_engine IN ('V9', 'V10')),
  attempt integer NOT NULL,
  issued_at timestamptz NOT NULL DEFAULT now(),
  superseded_at timestamptz,
  UNIQUE (journey_id, attempt)
);

CREATE INDEX ix_awface_liveness_appkey_history_journey
  ON awface_liveness_appkey_history (journey_id, issued_at);

CREATE TABLE awface_liveness_submission (
  appkey text PRIMARY KEY,
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  liveness_engine varchar(3) NOT NULL CHECK (liveness_engine IN ('V9', 'V10')),
  provider_response jsonb NOT NULL,
  device_location jsonb,
  submitted_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_awface_liveness_submission_journey
  ON awface_liveness_submission (journey_id, submitted_at);

CREATE TABLE awface_provider_notification (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  appkey text NOT NULL,
  provider_status varchar(80) NOT NULL,
  attempts integer NOT NULL DEFAULT 1,
  processing_started_at timestamptz,
  processed_at timestamptz,
  last_error text,
  received_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (appkey)
);

CREATE TABLE awface_liveness_consent (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  decision consent_decision NOT NULL,
  decided_at timestamptz NOT NULL DEFAULT now(),
  ip_address inet,
  user_agent text
);

CREATE TABLE awface_liveness_result (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  provider_status varchar(80) NOT NULL,
  id_externo_cliente varchar(255),
  data_criacao_appkey timestamptz,
  bureau_payload jsonb,
  liveness_payload jsonb,
  location_latitude double precision,
  location_longitude double precision,
  location_accuracy double precision,
  location_captured_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE awface_liveness_face_asset (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  tenant_id uuid NOT NULL REFERENCES awface_tenant(id),
  asset_type text NOT NULL,
  storage_key text NOT NULL,
  content_type text NOT NULL,
  sha256 text NOT NULL,
  size_bytes bigint NOT NULL,
  encryption_algorithm text NOT NULL DEFAULT 'AES-256-GCM',
  created_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (journey_id, asset_type)
);

CREATE TABLE awface_callback_outbox (
  id uuid PRIMARY KEY,
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  event_key text NOT NULL UNIQUE,
  payload jsonb NOT NULL,
  status varchar(16) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING', 'SENDING', 'DELIVERED', 'FAILED')),
  attempts integer NOT NULL DEFAULT 0,
  next_attempt_at timestamptz NOT NULL DEFAULT now(),
  locked_until timestamptz,
  last_response_status integer,
  last_error text,
  delivered_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_awface_callback_outbox_due ON awface_callback_outbox (status, next_attempt_at);
CREATE INDEX ix_awface_callback_outbox_journey ON awface_callback_outbox (journey_id, created_at DESC);

CREATE TABLE awface_callback_delivery (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  outbox_id uuid REFERENCES awface_callback_outbox(id),
  target_url text NOT NULL,
  request_payload jsonb NOT NULL,
  response_status integer,
  response_body text,
  attempt integer NOT NULL DEFAULT 1,
  delivered_at timestamptz,
  created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE awface_sdk_request (
  request_key text PRIMARY KEY,
  journey_id uuid NOT NULL REFERENCES awface_liveness_journey(id),
  appkey text NOT NULL,
  operation varchar(40) NOT NULL,
  status varchar(16) NOT NULL CHECK (status IN ('PROCESSING', 'COMPLETED')),
  response_status integer,
  response_content_type text,
  response_body text,
  created_at timestamptz NOT NULL DEFAULT now(),
  updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_awface_sdk_request_updated_at ON awface_sdk_request (updated_at);

CREATE TABLE awface_schema_migration (
  id text PRIMARY KEY,
  description text NOT NULL,
  applied_at timestamptz NOT NULL DEFAULT now()
);
