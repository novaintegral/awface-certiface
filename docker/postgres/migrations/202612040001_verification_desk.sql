-- 202612040001_verification_desk
-- Mesa de Verificação no AWFace (1.3.0): revisão das jornadas de risco médio por Tenant, veredito, histórico de
-- revisões, auditoria de acesso às evidências e papéis dos usuários (ADMIN, SUPERVISOR, ANALYST) com Tenants atribuídos.
-- Mantido em sincronia com backend/AWFace.Api/Data/MigrationSql.cs (VerificationDesk). Idempotente.

alter table awface_tenant
    add column if not exists review_enabled boolean not null default false;

alter table awface_liveness_journey
    add column if not exists review_action_required boolean not null default false,
    add column if not exists review_status varchar(16),
    add column if not exists review_round integer not null default 0,
    add column if not exists review_started_at timestamptz,
    add column if not exists review_decided_at timestamptz;

alter table awface_liveness_journey
    drop constraint if exists ck_awface_journey_review_status;

alter table awface_liveness_journey
    add constraint ck_awface_journey_review_status check (review_status is null or review_status in ('PENDING', 'APPROVED', 'REJECTED'));

create table if not exists awface_journey_review (
    id uuid primary key default gen_random_uuid(),
    journey_id uuid not null references awface_liveness_journey(id),
    tenant_id uuid not null references awface_tenant(id),
    round integer not null,
    started_at timestamptz not null default now(),
    reopen_reason varchar(200),
    verdict varchar(16) check (verdict is null or verdict in ('APPROVED', 'REJECTED')),
    action varchar(16) check (action is null or action in ('RELEASE', 'AUTO_SIGN')),
    analyst_name varchar(150),
    analyst_user_id uuid references awface_admin_user(id),
    analyst_origin varchar(16) check (analyst_origin is null or analyst_origin in ('ADMIN', 'INTEGRATION')),
    justification varchar(1000),
    decided_at timestamptz,
    unique (journey_id, round)
);

create index if not exists ix_awface_journey_review_pending
    on awface_journey_review (tenant_id, started_at)
    where decided_at is null;

create index if not exists ix_awface_journey_review_decided
    on awface_journey_review (tenant_id, decided_at)
    where decided_at is not null;

create table if not exists awface_review_access_log (
    id uuid primary key default gen_random_uuid(),
    journey_id uuid not null references awface_liveness_journey(id),
    tenant_id uuid not null references awface_tenant(id),
    accessor varchar(255) not null,
    accessor_origin varchar(16) not null check (accessor_origin in ('ADMIN', 'INTEGRATION')),
    accessed_at timestamptz not null default now()
);

create index if not exists ix_awface_review_access_log_journey
    on awface_review_access_log (journey_id, accessed_at desc);

alter table awface_admin_user
    add column if not exists role varchar(16) not null default 'ADMIN',
    add column if not exists display_name varchar(150);

alter table awface_admin_user
    drop constraint if exists ck_awface_admin_user_role;

alter table awface_admin_user
    add constraint ck_awface_admin_user_role check (role in ('ADMIN', 'SUPERVISOR', 'ANALYST'));

create table if not exists awface_admin_user_tenant (
    user_id uuid not null references awface_admin_user(id) on delete cascade,
    tenant_id uuid not null references awface_tenant(id) on delete cascade,
    primary key (user_id, tenant_id)
);
