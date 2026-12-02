-- 202612010001_risk_variants
-- Provedor de biometria nas credenciais e jornadas; variantes de faixas de risco por Tenant e provedor.
-- Mantido em sincronia com backend/AWFace.Api/Data/MigrationSql.cs (RiskVariants). Idempotente.

alter table awface_tenant_liveness_credential
    add column if not exists provider varchar(32) not null default 'CERTIFACE';

create table if not exists awface_risk_variant (
    id uuid primary key default gen_random_uuid(),
    tenant_id uuid not null references awface_tenant(id),
    provider varchar(32) not null,
    name varchar(40) not null,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now(),
    unique (tenant_id, provider, name)
);

create table if not exists awface_risk_band (
    variant_id uuid not null references awface_risk_variant(id) on delete cascade,
    score integer not null,
    risk_level varchar(8) not null check (risk_level in ('LOW', 'MEDIUM', 'HIGH')),
    primary key (variant_id, score)
);

alter table awface_liveness_journey
    add column if not exists provider varchar(32),
    add column if not exists risk_variant varchar(40),
    add column if not exists risk_bands jsonb,
    add column if not exists liveness_result varchar(20),
    add column if not exists risk_level varchar(8),
    add column if not exists risk_score integer;

insert into awface_risk_variant (tenant_id, provider, name)
select t.id, 'CERTIFACE', v.name
from awface_tenant t
cross join (values ('padrao'), ('restrito')) as v(name)
on conflict (tenant_id, provider, name) do nothing;

insert into awface_risk_band (variant_id, score, risk_level)
select rv.id, s.score,
       case
           when s.score >= 800 then 'HIGH'
           when s.score = 0 then 'MEDIUM'
           when s.score <= 300 then 'LOW'
           when s.score = 400 and rv.name = 'padrao' then 'LOW'
           else 'MEDIUM'
       end
from awface_risk_variant rv
cross join generate_series(0, 1000, 100) as s(score)
where rv.provider = 'CERTIFACE' and rv.name in ('padrao', 'restrito')
on conflict (variant_id, score) do nothing;
