using AWFace.Api.Data;
using AWFace.Api.Domain;

namespace AWFace.Api.Security;

/// <summary>
/// Exige um token de usuário válido no header <c>Authorization: Bearer</c> e um usuário ativo (qualquer papel).
/// O usuário é relido a cada requisição: desativação e mudança de papel valem na hora.
/// </summary>
public sealed class AdminAuthorizationFilter : IEndpointFilter
{
    public const string AdminEmailItem = "awface.admin.email";
    public const string AdminUserItem = "awface.admin.user";

    private readonly SignedTokenService _tokens;
    private readonly AwfaceRepository _repository;

    public AdminAuthorizationFilter(SignedTokenService tokens, AwfaceRepository repository)
    {
        _tokens = tokens;
        _repository = repository;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var user = await AuthenticateAsync(httpContext, _tokens, _repository, httpContext.RequestAborted);
        if (user is null)
        {
            return EndpointAccess.Unauthorized("Sessão administrativa ausente ou expirada.");
        }

        httpContext.Items[AdminEmailItem] = user.Email;
        httpContext.Items[AdminUserItem] = user;
        return await next(context);
    }

    internal static async Task<AdminUser?> AuthenticateAsync(
        HttpContext httpContext,
        SignedTokenService tokens,
        AwfaceRepository repository,
        CancellationToken cancellationToken)
    {
        var email = tokens.Validate(EndpointAccess.GetBearerToken(httpContext), SignedTokenService.AdminPurpose);
        if (email is null)
        {
            return null;
        }

        var user = await repository.GetAdminByEmailAsync(email, cancellationToken);
        return user is { Active: true } ? user : null;
    }
}

/// <summary>Restringe o cadastro (Tenants, variantes, usuários) ao papel ADMIN. Usar depois de <see cref="AdminAuthorizationFilter"/>.</summary>
public sealed class AdminRoleFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.Items[AdminAuthorizationFilter.AdminUserItem] is not AdminUser { Role: AdminRole.ADMIN })
        {
            return EndpointAccess.Forbidden("Somente administradores podem acessar o cadastro.");
        }

        return await next(context);
    }
}

/// <summary>
/// Acesso à Mesa de Verificação: usuário do AWFace (Bearer; ADMIN vê todos os Tenants, SUPERVISOR e ANALYST os
/// atribuídos) ou integração de um Tenant (header X-AWFace-Integration-Token; Mesa externa, só aquele Tenant).
/// </summary>
public sealed class ReviewAccessFilter : IEndpointFilter
{
    public const string ScopeItem = "awface.review.scope";
    public const string IntegrationTokenHeader = "X-AWFace-Integration-Token";

    private readonly SignedTokenService _tokens;
    private readonly AwfaceRepository _repository;

    public ReviewAccessFilter(SignedTokenService tokens, AwfaceRepository repository)
    {
        _tokens = tokens;
        _repository = repository;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var cancellationToken = httpContext.RequestAborted;
        ReviewScope? scope = null;

        var integrationToken = httpContext.Request.Headers[IntegrationTokenHeader].ToString();
        if (!string.IsNullOrWhiteSpace(integrationToken))
        {
            var tenant = await _repository.GetTenantByTokenAsync(integrationToken.Trim(), cancellationToken);
            if (tenant is null || tenant.Status != TenantStatus.ACTIVE)
            {
                return EndpointAccess.Unauthorized("Token de integração ausente ou inválido.");
            }

            if (!tenant.ReviewEnabled)
            {
                return EndpointAccess.Forbidden("A Mesa de Verificação não está habilitada para este Tenant.");
            }

            scope = new ReviewScope(ReviewOrigin.INTEGRATION, false, [tenant.Id], $"integration:{tenant.Name}", null, null, null);
        }
        else
        {
            var user = await AdminAuthorizationFilter.AuthenticateAsync(httpContext, _tokens, _repository, cancellationToken);
            if (user is null)
            {
                return EndpointAccess.Unauthorized("Sessão ausente ou expirada.");
            }

            scope = new ReviewScope(
                ReviewOrigin.ADMIN,
                user.Role == AdminRole.ADMIN,
                user.TenantIds,
                user.Email,
                user.Id,
                user.DisplayName,
                user.Role);
        }

        httpContext.Items[ScopeItem] = scope;
        return await next(context);
    }

    public static ReviewScope Scope(HttpContext httpContext) =>
        httpContext.Items[ScopeItem] as ReviewScope ?? throw new InvalidOperationException("Escopo da Mesa ausente.");
}

public static class EndpointAccess
{
    public const string JourneyTokenHeader = "X-AWFace-Journey-Token";

    public static string? GetBearerToken(HttpContext httpContext)
    {
        var authorization = httpContext.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        return authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            ? authorization[scheme.Length..].Trim()
            : null;
    }

    /// <summary>Verifica se o token de sessão da jornada enviado pelo navegador pertence à jornada informada.</summary>
    public static bool IsJourneyAuthorized(HttpContext httpContext, SignedTokenService tokens, Guid journeyId)
    {
        var token = httpContext.Request.Headers[JourneyTokenHeader].ToString();
        var subject = tokens.Validate(token, SignedTokenService.JourneyPurpose);
        return subject is not null && Guid.TryParse(subject, out var tokenJourneyId) && tokenJourneyId == journeyId;
    }

    public static IResult Unauthorized(string message)
    {
        return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Não autorizado", detail: message);
    }

    public static IResult Forbidden(string message)
    {
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Acesso negado", detail: message);
    }

    public static IResult JourneyUnauthorized()
    {
        return Unauthorized("Sessão da jornada ausente, inválida ou expirada. Solicite um novo link de acesso.");
    }
}
