-- 202612080001_document_pdf
-- Documento (1.4.0): modo de envio por Tenant (CAMERA, PDF ou CAMERA_OR_PDF), origem (CAMERA/PDF) e disposição
-- (FRONT_BACK/SINGLE_PAGE) do documento enviado e métricas de qualidade da foto.
-- Mantido em sincronia com backend/AWFace.Api/Data/MigrationSql.cs (DocumentPdf). Idempotente.

alter table awface_tenant
    add column if not exists document_capture_mode varchar(16) not null default 'CAMERA';

alter table awface_tenant
    drop constraint if exists ck_awface_tenant_document_capture_mode;

alter table awface_tenant
    add constraint ck_awface_tenant_document_capture_mode check (document_capture_mode in ('CAMERA', 'PDF', 'CAMERA_OR_PDF'));

alter table awface_liveness_journey
    add column if not exists document_source varchar(8),
    add column if not exists document_layout varchar(16),
    add column if not exists document_quality jsonb;

alter table awface_liveness_journey
    drop constraint if exists ck_awface_journey_document_source;

alter table awface_liveness_journey
    add constraint ck_awface_journey_document_source check (document_source is null or document_source in ('CAMERA', 'PDF'));

alter table awface_liveness_journey
    drop constraint if exists ck_awface_journey_document_layout;

alter table awface_liveness_journey
    add constraint ck_awface_journey_document_layout check (document_layout is null or document_layout in ('FRONT_BACK', 'SINGLE_PAGE'));
