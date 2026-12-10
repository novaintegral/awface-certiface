-- 202612090001_high_risk_review
-- Mesa de Verificação (1.5.0): o risco alto também entra em revisão; o veredito aceita a ação UNBLOCK (liberar nova
-- tentativa). Mantido em sincronia com backend/AWFace.Api/Data/MigrationSql.cs (HighRiskReview). Idempotente.

alter table awface_journey_review
    drop constraint if exists awface_journey_review_action_check;

alter table awface_journey_review
    drop constraint if exists ck_awface_journey_review_action;

alter table awface_journey_review
    add constraint ck_awface_journey_review_action check (action is null or action in ('RELEASE', 'AUTO_SIGN', 'UNBLOCK'));
