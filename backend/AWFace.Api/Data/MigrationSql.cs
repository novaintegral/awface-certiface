namespace AWFace.Api.Data;

/// <summary>
/// SQL das migrations da 1.1.0. Mantido em sincronia com
/// docker/postgres/migrations/202610270001_security_reliability.sql.
/// </summary>
public static class MigrationSql
{
    public const string SecurityReliabilityId = "202610270001_security_reliability";
    public const string SecurityReliabilityDescription =
        "Usuários administradores, outbox de webhooks com retentativa e deduplicação de requisições do SDK.";

    public const string SecurityReliability = """
        create table if not exists awface_admin_user (
            id uuid primary key default gen_random_uuid(),
            email varchar(255) not null unique,
            password_hash text not null,
            active boolean not null default true,
            created_at timestamptz not null default now(),
            updated_at timestamptz not null default now()
        );

        create table if not exists awface_callback_outbox (
            id uuid primary key,
            journey_id uuid not null references awface_liveness_journey(id),
            event_key text not null unique,
            payload jsonb not null,
            status varchar(16) not null default 'PENDING'
                check (status in ('PENDING', 'SENDING', 'DELIVERED', 'FAILED')),
            attempts integer not null default 0,
            next_attempt_at timestamptz not null default now(),
            locked_until timestamptz,
            last_response_status integer,
            last_error text,
            delivered_at timestamptz,
            created_at timestamptz not null default now(),
            updated_at timestamptz not null default now()
        );

        create index if not exists ix_awface_callback_outbox_due
            on awface_callback_outbox (status, next_attempt_at);

        create index if not exists ix_awface_callback_outbox_journey
            on awface_callback_outbox (journey_id, created_at desc);

        alter table awface_callback_delivery
            add column if not exists outbox_id uuid references awface_callback_outbox(id);

        create table if not exists awface_sdk_request (
            request_key text primary key,
            journey_id uuid not null references awface_liveness_journey(id),
            appkey text not null,
            operation varchar(40) not null,
            status varchar(16) not null check (status in ('PROCESSING', 'COMPLETED')),
            response_status integer,
            response_content_type text,
            response_body text,
            created_at timestamptz not null default now(),
            updated_at timestamptz not null default now()
        );

        create index if not exists ix_awface_sdk_request_updated_at
            on awface_sdk_request (updated_at);
        """;

    public const string RiskVariantsId = "202612010001_risk_variants";
    public const string RiskVariantsDescription =
        "Provedor de biometria nas credenciais e jornadas; variantes de faixas de risco por Tenant e provedor.";

    /// <summary>
    /// Mantido em sincronia com docker/postgres/migrations/202612010001_risk_variants.sql.
    /// Cria as variantes "padrao" e "restrito" da Certiface para os Tenants existentes.
    /// </summary>
    public const string RiskVariants = """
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
        """;

    public const string DocumentCaptureId = "202612010002_document_capture";
    public const string DocumentCaptureDescription =
        "Captura de documento (RG/CNH) após a prova de vida: status AWAITING_DOCUMENT, prazo por Tenant e webhook retido.";

    /// <summary>
    /// 1.2.0 - Jornada LIVENESS_FACE_BUREAU_DOCUMENT: após o PASSED a jornada aguarda o documento até
    /// <c>document_deadline_at</c> (prazo do Tenant, 5 a 60 min, padrão 15). O webhook fica em <c>pending_callback</c>
    /// e só é enfileirado no envio do documento, na recusa ou no vencimento do prazo.
    /// O novo valor do enum não é usado nesta mesma transação (exigência do PostgreSQL 12+).
    /// </summary>
    public const string DocumentCapture = """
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
        """;
}
