namespace AWFace.Api.Domain;

/// <summary>Situação da revisão da jornada pela Mesa de Verificação (1.3.0).</summary>
public enum ReviewStatus
{
    PENDING,
    APPROVED,
    REJECTED
}

/// <summary>Veredito do analista.</summary>
public enum ReviewVerdict
{
    APPROVED,
    REJECTED
}

/// <summary>
/// Ação escolhida pela Mesa na aprovação, quando o host pede (reviewActionRequired). O AWFace não a interpreta:
/// repassa ao host, que libera a assinatura (RELEASE) ou assina pelo signatário (AUTO_SIGN).
/// </summary>
public enum ReviewAction
{
    RELEASE,
    AUTO_SIGN,

    /// <summary>
    /// 1.5.0: alto risco. O host já bloqueou a assinatura; a Mesa libera o signatário para uma nova tentativa (nova
    /// jornada de prova de vida). Só existe na aprovação de jornada com risco alto.
    /// </summary>
    UNBLOCK
}

/// <summary>1.5.0: para que serve a revisão — liberar a assinatura (risco médio) ou uma nova tentativa (risco alto).</summary>
public static class ReviewPurpose
{
    public const string RELEASE = "RELEASE";
    public const string UNBLOCK = "UNBLOCK";
}

/// <summary>Papel do usuário do AWFace. ADMIN vê todos os Tenants; os demais, só os atribuídos.</summary>
public enum AdminRole
{
    ADMIN,
    SUPERVISOR,
    ANALYST
}

/// <summary>Quem acessa a Mesa: usuário do AWFace ou integração do Tenant (Mesa externa).</summary>
public enum ReviewOrigin
{
    ADMIN,
    INTEGRATION
}

/// <summary>Escopo de quem acessa a Mesa: todos os Tenants (ADMIN) ou os Tenants atribuídos.</summary>
public sealed record ReviewScope(
    ReviewOrigin Origin,
    bool AllTenants,
    IReadOnlyCollection<Guid> TenantIds,
    string Accessor,
    Guid? UserId,
    string? DisplayName,
    AdminRole? Role
)
{
    public bool Allows(Guid tenantId) => AllTenants || TenantIds.Contains(tenantId);

    /// <summary>Supervisor e administrador veem indicadores e o histórico de todos os analistas.</summary>
    public bool IsSupervisor => Origin == ReviewOrigin.INTEGRATION || Role is AdminRole.ADMIN or AdminRole.SUPERVISOR;
}

/// <summary>Jornada na fila da Mesa.</summary>
public sealed record ReviewQueueItem(
    Guid JourneyId,
    Guid TenantId,
    string TenantName,
    string ExternalClientId,
    int Round,
    DateTimeOffset StartedAt,
    RiskLevel? RiskLevel,
    int? RiskScore,
    bool DocumentCaptured,
    bool ActionRequired,
    string? FullName = null,
    string? Cpf = null
);

/// <summary>Uma rodada de revisão da jornada (a reabertura cria a próxima).</summary>
public sealed record JourneyReviewRound(
    int Round,
    DateTimeOffset StartedAt,
    string? ReopenReason,
    ReviewVerdict? Verdict,
    ReviewAction? Action,
    string? AnalystName,
    ReviewOrigin? AnalystOrigin,
    string? Justification,
    DateTimeOffset? DecidedAt
);

/// <summary>Indicadores da Mesa por Tenant no período.</summary>
public sealed record ReviewIndicators(
    Guid TenantId,
    string TenantName,
    int Pending,
    int Approved,
    int Rejected,
    double? AverageDecisionMinutes
);

/// <summary>Decisões por analista no período.</summary>
public sealed record ReviewAnalystIndicators(
    string AnalystName,
    int Approved,
    int Rejected,
    double? AverageDecisionMinutes
);
