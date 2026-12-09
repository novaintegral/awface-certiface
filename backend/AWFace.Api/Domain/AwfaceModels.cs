namespace AWFace.Api.Domain;

public enum TenantStatus
{
    ACTIVE,
    BLOCKED,
    CANCELLED
}

public enum JourneyType
{
    LIVENESS,
    LIVENESS_FACE_BUREAU,
    LIVENESS_FACE_BUREAU_DOCUMENT
}

public enum LivenessEngine
{
    V9,
    V10
}

public enum JourneyStatus
{
    CREATED,
    CONSENT_ACCEPTED,
    CONSENT_REFUSED,
    APPKEY_CREATED,
    LIVENESS_STARTED,
    COMPLETED,
    FAILED,

    /// <summary>1.2.0: prova de vida aprovada, aguardando a foto do documento (jornada LIVENESS_FACE_BUREAU_DOCUMENT).</summary>
    AWAITING_DOCUMENT
}

/// <summary>Como terminou a etapa de documento (1.2.0).</summary>
public enum DocumentOutcome
{
    CAPTURED,
    DECLINED,
    TIMEOUT
}

/// <summary>1.4.0: como o Tenant aceita o documento — foto pela câmera, PDF ou os dois.</summary>
public enum DocumentCaptureMode
{
    CAMERA,
    PDF,
    CAMERA_OR_PDF
}

/// <summary>1.4.0: origem do documento enviado.</summary>
public enum DocumentSource
{
    CAMERA,
    PDF
}

/// <summary>1.4.0: FRONT_BACK (frente e verso separados) ou SINGLE_PAGE (as duas faces na mesma página do PDF).</summary>
public enum DocumentLayout
{
    FRONT_BACK,
    SINGLE_PAGE
}

/// <summary>Tipo de documento aceito na captura (1.2.0).</summary>
public enum DocumentType
{
    RG,
    CNH
}

public enum ConsentDecision
{
    ACCEPTED,
    REFUSED
}

public sealed record TenantCredential(
    Guid Id,
    JourneyType JourneyType,
    string ProviderUser,
    string ProviderPass
)
{
    /// <summary>Provedor de biometria da credencial (1.2.0). As credenciais anteriores são da Certiface.</summary>
    public BiometricProvider Provider { get; init; } = BiometricProvider.CERTIFACE;
}

public sealed record Tenant(
    Guid Id,
    string Name,
    string IntegrationToken,
    TenantStatus Status,
    string TermsUrl,
    string PrivacyUrl,
    string? LogoBase64,
    string Theme,
    string PrimaryColor,
    string SecondaryColor,
    string CallbackUrl,
    string SecureCallbackToken,
    bool CallbackOAuthEnabled,
    string? CallbackOAuthTokenUrl,
    string? CallbackOAuthClientId,
    string? CallbackOAuthClientSecret,
    IReadOnlyList<TenantCredential> Credentials,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
)
{
    public const int DefaultDocumentCaptureMinutes = 15;
    public const int MinDocumentCaptureMinutes = 5;
    public const int MaxDocumentCaptureMinutes = 60;

    /// <summary>Prazo para enviar o documento após a prova de vida aprovada (1.2.0).</summary>
    public int DocumentCaptureMinutes { get; init; } = DefaultDocumentCaptureMinutes;

    /// <summary>Mesa de Verificação habilitada (1.3.0): o risco médio entra em revisão antes do resultado final.</summary>
    public bool ReviewEnabled { get; init; }

    /// <summary>1.4.0: foto pela câmera, PDF ou os dois.</summary>
    public DocumentCaptureMode DocumentCaptureMode { get; init; } = DocumentCaptureMode.CAMERA;
}

public sealed record JourneySubject(
    string Cpf,
    string FullName,
    DateOnly BirthDate,
    string ExternalClientId
);

public sealed record JourneySession(
    Guid Id,
    Tenant Tenant,
    JourneyType JourneyType,
    LivenessEngine LivenessEngine,
    JourneySubject Subject,
    JourneyStatus Status,
    string? Appkey,
    DateTimeOffset? ConsentAt,
    DateTimeOffset? RefusalAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
)
{
    /// <summary>Provedor de biometria da jornada (1.2.0).</summary>
    public BiometricProvider Provider { get; init; } = BiometricProvider.CERTIFACE;

    /// <summary>Variante de faixas de risco pedida no lançamento; nula quando o Tenant não pediu classificação.</summary>
    public string? RiskVariant { get; init; }

    /// <summary>Faixas da variante copiadas no lançamento.</summary>
    public IReadOnlyList<RiskBand>? RiskBands { get; init; }

    /// <summary>Resultado padronizado, preenchido quando o provedor responde.</summary>
    public LivenessResult? LivenessResult { get; init; }

    /// <summary>Nível de risco padronizado, preenchido quando há score e variante.</summary>
    public RiskLevel? RiskLevel { get; init; }

    public int? RiskScore { get; init; }

    /// <summary>Prazo da etapa de documento; preenchido quando a jornada entra em AWAITING_DOCUMENT.</summary>
    public DateTimeOffset? DocumentDeadlineAt { get; init; }

    public DocumentOutcome? DocumentOutcome { get; init; }

    public DocumentType? DocumentType { get; init; }

    /// <summary>1.4.0: origem do documento enviado (câmera ou PDF).</summary>
    public DocumentSource? DocumentSource { get; init; }

    /// <summary>1.4.0: frente e verso separados ou as duas faces na mesma página.</summary>
    public DocumentLayout? DocumentLayout { get; init; }

    /// <summary>O host pediu que a Mesa escolha a ação (RELEASE ou AUTO_SIGN) ao aprovar (1.3.0).</summary>
    public bool ReviewActionRequired { get; init; }

    /// <summary>Situação da revisão pela Mesa; nula quando a jornada não passou pela Mesa.</summary>
    public ReviewStatus? ReviewStatus { get; init; }

    /// <summary>Rodada atual da revisão (1 na primeira; cada reabertura soma 1).</summary>
    public int ReviewRound { get; init; }
}

public enum CallbackOutboxState
{
    PENDING,
    SENDING,
    DELIVERED,
    FAILED
}

/// <summary>Item da fila de entrega do webhook ao Tenant (padrão outbox).</summary>
public sealed record CallbackOutboxStatus(
    Guid Id,
    CallbackOutboxState State,
    int Attempts,
    int? LastResponseStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt
);

public sealed record CallbackOutboxItem(
    Guid Id,
    Guid JourneyId,
    Guid EventId,
    string PayloadJson,
    int Attempts
);

public sealed record AdminUser(
    Guid Id,
    string Email,
    string PasswordHash,
    bool Active
)
{
    /// <summary>Papel (1.3.0). Usuários anteriores são ADMIN.</summary>
    public AdminRole Role { get; init; } = AdminRole.ADMIN;

    public string? DisplayName { get; init; }

    /// <summary>Tenants atribuídos (SUPERVISOR e ANALYST). ADMIN vê todos.</summary>
    public IReadOnlyList<Guid> TenantIds { get; init; } = [];
}

public sealed record JourneyFaceAsset(
    Guid JourneyId,
    string AssetType,
    string StorageKey,
    string ContentType,
    string Sha256,
    long SizeBytes,
    string EncryptionAlgorithm,
    DateTimeOffset CreatedAt
);

public sealed record LivenessSubmission(
    string Appkey,
    LivenessEngine LivenessEngine,
    string ProviderResponseJson,
    string? DeviceLocationJson,
    DateTimeOffset SubmittedAt
);
