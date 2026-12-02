using System.Security.Cryptography;
using System.Text;
using AWFace.Api.Configuration;
using AWFace.Api.Contracts;
using AWFace.Api.Data;
using AWFace.Api.Domain;
using AWFace.Api.Security;
using AWFace.Api.Services;
using Microsoft.Extensions.Options;

namespace AWFace.Api.Endpoints;

public static class JourneyLaunchEndpoints
{
    public const string PublicRateLimitPolicy = "journey-public";
    private static readonly TimeSpan LaunchTokenLifetime = TimeSpan.FromMinutes(20);

    public static IEndpointRouteBuilder MapJourneyLaunchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/awface/journey-launches").WithTags("AWFace Journey Launches");

        group.MapPost("/", async (
            JourneyLaunchRequest request,
            HttpContext httpContext,
            AwfaceRepository repository,
            IOptions<AwfaceOptions> options,
            CancellationToken cancellationToken) =>
        {
            var startRequest = ToStartRequest(request);
            var errors = JourneyValidator.Validate(startRequest);
            if (errors.Count > 0)
            {
                return Results.BadRequest(errors);
            }

            var tenant = await repository.GetTenantByTokenAsync(request.IntegrationToken, cancellationToken);
            if (tenant is null)
            {
                return Results.BadRequest(new[] { new { field = "integrationToken", message = "Token de integração não encontrado." } });
            }

            if (tenant.Status != TenantStatus.ACTIVE)
            {
                return Results.BadRequest(new[] { new { field = "integrationToken", message = "Tenant bloqueado ou cancelado." } });
            }

            if (!tenant.Credentials.Any(item => item.JourneyType == request.JourneyType))
            {
                return Results.BadRequest(new[] { new { field = "journeyType", message = "Tipo de jornada não habilitado para este tenant." } });
            }

            // 1.2.0: provedor de biometria e variante de faixas de risco
            var configuration = await ResolveRiskConfigurationAsync(tenant, request, repository, cancellationToken);
            if (configuration.Error is not null)
            {
                return Results.UnprocessableEntity(configuration.Error);
            }

            var launchToken = CreateLaunchToken();
            var launchTokenHash = HashLaunchToken(launchToken);
            var expiresAt = DateTimeOffset.UtcNow.Add(LaunchTokenLifetime);
            var userAgent = httpContext.Request.Headers.UserAgent.ToString();

            var journey = await repository.CreateJourneyLaunchAsync(
                tenant,
                request,
                launchTokenHash,
                expiresAt,
                options.Value.LivenessEngine,
                userAgent,
                cancellationToken,
                configuration.Provider,
                configuration.Variant
            );

            return Results.Ok(new JourneyLaunchResponse(
                journey.Id,
                launchToken,
                BuildLaunchUrl(options.Value.FrontendBaseUrl, launchToken),
                expiresAt
            ));
        });

        group.MapPost("/{launchToken}/consume", async (
            string launchToken,
            AwfaceRepository repository,
            SignedTokenService tokens,
            IOptions<AwfaceOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(launchToken))
            {
                return Results.BadRequest(new { message = "Token de lançamento não informado." });
            }

            var journey = await repository.ConsumeJourneyLaunchAsync(HashLaunchToken(launchToken), cancellationToken);
            if (journey is null)
            {
                return Results.NotFound(new { message = "Token de lançamento inválido ou expirado." });
            }

            var sessionToken = tokens.Issue(
                SignedTokenService.JourneyPurpose,
                journey.Id.ToString(),
                TimeSpan.FromMinutes(Math.Clamp(options.Value.Security.JourneyTokenLifetimeMinutes, 10, 1440))
            );
            return Results.Ok(new JourneyLaunchResolveResponse(JourneySessionResponse.From(journey, sessionToken)));
        }).RequireRateLimiting(PublicRateLimitPolicy);

        return app;
    }

    /// <summary>
    /// Confere se o Tenant pode atender o provedor e a variante pedidos. O provedor precisa de credencial para o tipo
    /// de jornada; a variante precisa existir para o provedor e cobrir todo o catálogo de scores.
    /// </summary>
    internal static async Task<RiskConfiguration> ResolveRiskConfigurationAsync(
        Tenant tenant,
        JourneyLaunchRequest request,
        AwfaceRepository repository,
        CancellationToken cancellationToken)
    {
        if (!ProviderCatalog.TryParseProvider(request.Provider, out var provider))
        {
            return RiskConfiguration.Fail("PROVIDER_NOT_CONFIGURED", $"Provedor de biometria '{request.Provider}' não é suportado.");
        }

        if (!tenant.Credentials.Any(item => item.JourneyType == request.JourneyType && item.Provider == provider))
        {
            return RiskConfiguration.Fail("PROVIDER_NOT_CONFIGURED", $"O Tenant não tem credenciais do provedor {provider} para a jornada {request.JourneyType}.");
        }

        if (string.IsNullOrWhiteSpace(request.RiskVariant))
        {
            return new RiskConfiguration(provider, null, null);
        }

        var variant = await repository.GetRiskVariantAsync(tenant.Id, provider, request.RiskVariant.Trim().ToLowerInvariant(), cancellationToken);
        if (variant is null)
        {
            return RiskConfiguration.Fail("RISK_VARIANT_NOT_FOUND", $"A variante de faixas de risco '{request.RiskVariant}' não existe para o provedor {provider} neste Tenant.");
        }

        var problems = ProviderCatalog.ValidateCoverage(provider, variant.Bands);
        if (problems.Count > 0)
        {
            return RiskConfiguration.Fail("PROVIDER_NOT_CONFIGURED", $"A variante '{variant.Name}' do provedor {provider} está incompleta: {string.Join(" ", problems)}");
        }

        return new RiskConfiguration(provider, variant, null);
    }

    internal sealed record RiskConfiguration(BiometricProvider Provider, RiskVariant? Variant, JourneyLaunchConfigurationError? Error)
    {
        public static RiskConfiguration Fail(string code, string message)
            => new(BiometricProvider.CERTIFACE, null, new JourneyLaunchConfigurationError(code, message));
    }

    private static JourneyStartRequest ToStartRequest(JourneyLaunchRequest request)
    {
        return new JourneyStartRequest(
            request.IntegrationToken,
            request.JourneyType,
            request.Cpf,
            request.FullName,
            request.BirthDate,
            request.ExternalClientId
        );
    }

    private static string CreateLaunchToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashLaunchToken(string launchToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(launchToken));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string BuildLaunchUrl(string frontendBaseUrl, string launchToken)
    {
        var normalizedBaseUrl = frontendBaseUrl.TrimEnd('/');
        return $"{normalizedBaseUrl}/#/journey-launch?token={Uri.EscapeDataString(launchToken)}";
    }
}
