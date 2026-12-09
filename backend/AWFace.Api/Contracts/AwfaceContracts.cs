using System.Text.Json.Serialization;
using AWFace.Api.Domain;

namespace AWFace.Api.Contracts;

public sealed record AdminLoginRequest(string Email, string Password);

public sealed record AdminLoginResponse(bool Authenticated, string AccessToken, DateTimeOffset ExpiresAt, string Email, AdminRole Role = AdminRole.ADMIN, string? DisplayName = null);

/// <summary>
/// Credencial do provedor recebida do admin. <see cref="ProviderPass"/> vazio mantém a senha já cadastrada.
/// </summary>
public sealed record TenantCredentialDto(
    JourneyType JourneyType,
    string ProviderUser,
    string? ProviderPass
);

/// <summary>
/// Cadastro de Tenant. Segredos vazios (<c>providerPass</c>, <c>callbackOAuthClientSecret</c>) mantêm o valor atual.
/// </summary>
public sealed record TenantUpsertRequest(
    Guid? Id,
    string Name,
    string? IntegrationToken,
    TenantStatus Status,
    string TermsUrl,
    string PrivacyUrl,
    string? LogoBase64,
    string? Theme,
    string? PrimaryColor,
    string? SecondaryColor,
    string CallbackUrl,
    string SecureCallbackToken,
    bool CallbackOAuthEnabled,
    string? CallbackOAuthTokenUrl,
    string? CallbackOAuthClientId,
    string? CallbackOAuthClientSecret,
    IReadOnlyList<TenantCredentialDto> Credentials,
    int? DocumentCaptureMinutes = null,
    bool? ReviewEnabled = null,
    DocumentCaptureMode? DocumentCaptureMode = null
);

public sealed record TenantStatusRequest(TenantStatus Status);

/// <summary>Credencial devolvida ao admin: a senha do provedor nunca sai da API.</summary>
public sealed record TenantCredentialAdminDto(
    JourneyType JourneyType,
    string ProviderUser,
    bool HasProviderPass
);

/// <summary>Tenant devolvido ao admin autenticado, sem senhas do provedor nem client secret OAuth.</summary>
public sealed record TenantAdminResponse(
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
    bool HasCallbackOAuthClientSecret,
    IReadOnlyList<TenantCredentialAdminDto> Credentials,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int DocumentCaptureMinutes,
    bool ReviewEnabled,
    DocumentCaptureMode DocumentCaptureMode
)
{
    public static TenantAdminResponse From(Tenant tenant) => new(
        tenant.Id,
        tenant.Name,
        tenant.IntegrationToken,
        tenant.Status,
        tenant.TermsUrl,
        tenant.PrivacyUrl,
        tenant.LogoBase64,
        tenant.Theme,
        tenant.PrimaryColor,
        tenant.SecondaryColor,
        tenant.CallbackUrl,
        tenant.SecureCallbackToken,
        tenant.CallbackOAuthEnabled,
        tenant.CallbackOAuthTokenUrl,
        tenant.CallbackOAuthClientId,
        !string.IsNullOrWhiteSpace(tenant.CallbackOAuthClientSecret),
        tenant.Credentials
            .Select(item => new TenantCredentialAdminDto(item.JourneyType, item.ProviderUser, !string.IsNullOrWhiteSpace(item.ProviderPass)))
            .ToList(),
        tenant.CreatedAt,
        tenant.UpdatedAt,
        tenant.DocumentCaptureMinutes,
        tenant.ReviewEnabled,
        tenant.DocumentCaptureMode
    );
}

public sealed record JourneyStartRequest(
    string IntegrationToken,
    JourneyType JourneyType,
    string Cpf,
    string FullName,
    DateOnly BirthDate,
    string ExternalClientId
);

/// <summary>
/// Lançamento de jornada pelo sistema do Tenant. <see cref="Provider"/> (padrão CERTIFACE) e <see cref="RiskVariant"/>
/// (variante de faixas de risco do Tenant) foram incluídos na 1.2.0; sem <see cref="RiskVariant"/> não há classificação de risco.
/// </summary>
public sealed record JourneyLaunchRequest(
    string IntegrationToken,
    JourneyType JourneyType,
    string Cpf,
    string FullName,
    DateOnly BirthDate,
    string ExternalClientId,
    string? HostReference,
    object? Metadata,
    string? Provider = null,
    string? RiskVariant = null,
    bool? ReviewActionRequired = null
);

/// <summary>Erro de configuração do Tenant para a jornada pedida (HTTP 422).</summary>
public sealed record JourneyLaunchConfigurationError(string Code, string Message);

/// <summary>Faixa de risco (score do provedor → nível) usada na administração das variantes.</summary>
public sealed record RiskBandDto(int Score, RiskLevel RiskLevel);

public sealed record RiskVariantUpsertRequest(IReadOnlyList<RiskBandDto> Bands);

public sealed record RiskVariantResponse(
    BiometricProvider Provider,
    string Name,
    IReadOnlyList<RiskBandDto> Bands,
    bool Complete,
    IReadOnlyList<string> Problems,
    DateTimeOffset UpdatedAt
)
{
    public static RiskVariantResponse From(RiskVariant variant)
    {
        var problems = ProviderCatalog.ValidateCoverage(variant.Provider, variant.Bands);
        return new RiskVariantResponse(
            variant.Provider,
            variant.Name,
            variant.Bands.OrderBy(b => b.Score).Select(b => new RiskBandDto(b.Score, b.Level)).ToList(),
            problems.Count == 0,
            problems,
            variant.UpdatedAt);
    }
}

/// <summary>Catálogo do provedor para a tela de administração: scores possíveis.</summary>
public sealed record ProviderCatalogResponse(BiometricProvider Provider, IReadOnlyList<int> Scores);

public sealed record JourneyLaunchResponse(
    Guid JourneyId,
    string LaunchToken,
    string LaunchUrl,
    DateTimeOffset ExpiresAt
);

/// <summary>Dados públicos do Tenant necessários para a experiência do usuário final.</summary>
public sealed record JourneyTenantPublicDto(
    Guid Id,
    string Name,
    string TermsUrl,
    string PrivacyUrl,
    string Theme,
    string PrimaryColor,
    string SecondaryColor
);

public sealed record JourneySubjectPublicDto(string FullName);

/// <summary>
/// Sessão da jornada devolvida ao navegador. Não contém CPF, data de nascimento,
/// credenciais do provedor nem segredos de webhook do Tenant.
/// </summary>
public sealed record JourneySessionResponse(
    Guid Id,
    JourneyTenantPublicDto Tenant,
    JourneyType JourneyType,
    LivenessEngine LivenessEngine,
    JourneySubjectPublicDto Subject,
    JourneyStatus Status,
    DateTimeOffset? ConsentAt,
    DateTimeOffset? RefusalAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? SessionToken,
    DateTimeOffset? SessionTokenExpiresAt,
    DateTimeOffset? DocumentDeadlineAt
)
{
    public static JourneySessionResponse From(JourneySession journey, Security.IssuedToken? sessionToken = null) => new(
        journey.Id,
        new JourneyTenantPublicDto(
            journey.Tenant.Id,
            journey.Tenant.Name,
            journey.Tenant.TermsUrl,
            journey.Tenant.PrivacyUrl,
            journey.Tenant.Theme,
            journey.Tenant.PrimaryColor,
            journey.Tenant.SecondaryColor
        ),
        journey.JourneyType,
        journey.LivenessEngine,
        new JourneySubjectPublicDto(journey.Subject.FullName),
        journey.Status,
        journey.ConsentAt,
        journey.RefusalAt,
        journey.CreatedAt,
        journey.UpdatedAt,
        sessionToken?.Token,
        sessionToken?.ExpiresAt,
        journey.DocumentOutcome is null ? journey.DocumentDeadlineAt : null
    );
}

/// <summary>Fotos do documento enviadas pelo usuário (1.2.0). Imagens JPEG ou PNG em base64, até 6 MB cada (o nginx aceita até 25 MB por requisição).</summary>
public sealed record DocumentUploadRequest(DocumentType? DocumentType, string? Front, string? Back);

/// <summary>1.4.0: documento em PDF — 1 ou 2 arquivos em base64 (com ou sem prefixo data:).</summary>
public sealed record DocumentPdfUploadRequest(DocumentType? DocumentType, IReadOnlyList<string>? Files);

public sealed record JourneyLaunchResolveResponse(JourneySessionResponse Session);

public sealed record ConsentRequest(ConsentDecision Decision);

public sealed record AppkeyResponse(string Appkey);

public sealed record CertifaceCredentialResponse(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("expires")] string Expires
);
