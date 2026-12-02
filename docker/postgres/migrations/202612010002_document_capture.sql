-- 202612010002_document_capture
-- Captura de documento (RG/CNH) após a prova de vida: status AWAITING_DOCUMENT, prazo por Tenant e webhook retido.
-- Mantido em sincronia com backend/AWFace.Api/Data/MigrationSql.cs (DocumentCapture). Idempotente.
-- Requer PostgreSQL 12+ (alter type ... add value dentro de transação).

alter type journey_status add value if not exists 'AWAITING_DOCUMENT';

alter table awface_tenant
    add column if not exists document_capture_minutes integer not null default 15;

alter table awface_tenant
    drop constraint if exists ck_awface_tenant_document_capture_minutes;

alter table awface_tenant
    add constraint ck_awface_tenant_document_capture_minutes check (document_capture_minutes between 5 and 60);

alter table awface_liveness_journey
    add column if not exists document_deadline_at timestamptz,
    add column if not exists document_outcome varchar(16),
    add column if not exists document_type varchar(8),
    add column if not exists document_completed_at timestamptz,
    add column if not exists pending_callback jsonb;

alter table awface_liveness_journey
    drop constraint if exists ck_awface_journey_document_outcome;

alter table awface_liveness_journey
    add constraint ck_awface_journey_document_outcome check (document_outcome is null or document_outcome in ('CAPTURED', 'DECLINED', 'TIMEOUT'));

alter table awface_liveness_journey
    drop constraint if exists ck_awface_journey_document_type;

alter table awface_liveness_journey
    add constraint ck_awface_journey_document_type check (document_type is null or document_type in ('RG', 'CNH'));

create index if not exists ix_awface_journey_document_deadline
    on awface_liveness_journey (document_deadline_at)
    where document_deadline_at is not null and document_outcome is null;
