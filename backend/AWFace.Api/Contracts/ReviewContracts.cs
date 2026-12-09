using AWFace.Api.Domain;

namespace AWFace.Api.Contracts;

/// <summary>Veredito da Mesa. <see cref="Action"/> é obrigatória na aprovação quando a jornada pede a escolha da Mesa.</summary>
public sealed record ReviewVerdictRequest(
    ReviewVerdict? Verdict,
    ReviewAction? Action,
    string? Analyst,
    string? Justification
);

/// <summary>Reabertura pedida pelo host (ex.: prazo de assinatura vencido sem assinatura).</summary>
/// <summary>Reabertura pedida pelo host. <paramref name="Round"/>: rodada aprovada que o host está reabrindo (recomendado: torna a chamada idempotente).</summary>
public sealed record ReviewReopenRequest(string? Reason, int? Round = null);

public sealed record ReviewQueueItemResponse(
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
    string? FullName,
    string? Cpf
)
{
    public static ReviewQueueItemResponse From(ReviewQueueItem item) => new(
        item.JourneyId, item.TenantId, item.TenantName, item.ExternalClientId, item.Round, item.StartedAt,
        item.RiskLevel, item.RiskScore, item.DocumentCaptured, item.ActionRequired, item.FullName, item.Cpf);
}

public sealed record ReviewImageResponse(string ContentType, string ImageBase64);

/// <summary>Detalhe da jornada para o analista: dados do titular, risco, documento, imagens e rodadas de revisão.</summary>
public sealed record ReviewDetailResponse(
    Guid JourneyId,
    Guid TenantId,
    string TenantName,
    string ExternalClientId,
    string FullName,
    string Cpf,
    DateOnly BirthDate,
    BiometricProvider Provider,
    string? RiskVariant,
    LivenessResult? LivenessResult,
    RiskLevel? RiskLevel,
    int? RiskScore,
    DocumentOutcome? DocumentOutcome,
    DocumentType? DocumentType,
    ReviewStatus? ReviewStatus,
    int ReviewRound,
    bool ActionRequired,
    DateTimeOffset CreatedAt,
    ReviewImageResponse? Face,
    ReviewImageResponse? DocumentFront,
    ReviewImageResponse? DocumentBack,
    IReadOnlyList<JourneyReviewRound> Rounds,
    DocumentSource? DocumentSource = null,
    DocumentLayout? DocumentLayout = null,
    System.Text.Json.JsonElement? DocumentQuality = null
);

public sealed record ReviewVerdictResponse(
    Guid JourneyId,
    int Round,
    ReviewVerdict Verdict,
    ReviewAction? Action,
    string Analyst,
    string? Justification,
    DateTimeOffset DecidedAt
);

public sealed record ReviewReopenResponse(Guid JourneyId, int Round, ReviewStatus ReviewStatus);

public sealed record ReviewIndicatorsResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<ReviewIndicators> Tenants,
    IReadOnlyList<ReviewAnalystIndicators> Analysts
);

/// <summary>Cadastro de usuário. <see cref="Password"/> vazia mantém a senha atual (obrigatória na criação).</summary>
public sealed record AdminUserUpsertRequest(
    Guid? Id,
    string Email,
    string? DisplayName,
    AdminRole Role,
    bool Active,
    string? Password,
    IReadOnlyList<Guid>? TenantIds
);

public sealed record AdminUserResponse(
    Guid Id,
    string Email,
    string? DisplayName,
    AdminRole Role,
    bool Active,
    IReadOnlyList<Guid> TenantIds
)
{
    public static AdminUserResponse From(AdminUser user) =>
        new(user.Id, user.Email, user.DisplayName, user.Role, user.Active, user.TenantIds);
}

public sealed record AdminMeResponse(string Email, string? DisplayName, AdminRole Role, IReadOnlyList<Guid> TenantIds);
