using AWFace.Api.Contracts;
using AWFace.Api.Data;
using AWFace.Api.Domain;
using AWFace.Api.Security;
using AWFace.Api.Services;

namespace AWFace.Api.Endpoints;

/// <summary>
/// Mesa de Verificação (1.3.0). <c>/api/awface/review</c>: fila, detalhe, veredito e indicadores, para usuários do
/// AWFace (Bearer) ou para a Mesa externa de um Tenant (X-AWFace-Integration-Token). <c>/api/awface/journeys/{id}/review/reopen</c>:
/// reabertura pedida pelo host.
/// </summary>
public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/awface/review")
            .WithTags("AWFace Mesa de Verificação")
            .AddEndpointFilter<ReviewAccessFilter>();

        group.MapGet("/pending", async (
            Guid? tenantId,
            DateTimeOffset? since,
            int? limit,
            string? cpf,
            HttpContext httpContext,
            VerificationDeskService desk,
            CancellationToken cancellationToken) =>
        {
            var items = await desk.ListPendingAsync(ReviewAccessFilter.Scope(httpContext), tenantId, since, limit, cancellationToken, cpf);
            return items is null
                ? Results.BadRequest(new[] { new { field = "cpf", message = "Informe o CPF completo (11 dígitos)." } })
                : Results.Ok(items);
        });

        group.MapGet("/indicators", async (
            DateTimeOffset? from,
            DateTimeOffset? to,
            HttpContext httpContext,
            VerificationDeskService desk,
            CancellationToken cancellationToken) =>
            Results.Ok(await desk.GetIndicatorsAsync(ReviewAccessFilter.Scope(httpContext), from, to, cancellationToken)));

        group.MapGet("/{journeyId:guid}", async (
            Guid journeyId,
            HttpContext httpContext,
            VerificationDeskService desk,
            CancellationToken cancellationToken) =>
            ToResult(await desk.GetDetailAsync(ReviewAccessFilter.Scope(httpContext), journeyId, cancellationToken)));

        group.MapPost("/{journeyId:guid}/verdict", async (
            Guid journeyId,
            ReviewVerdictRequest request,
            HttpContext httpContext,
            VerificationDeskService desk,
            CancellationToken cancellationToken) =>
            ToResult(await desk.DecideAsync(ReviewAccessFilter.Scope(httpContext), journeyId, request, cancellationToken)));

        // Reabertura pelo host do Tenant (mesmo token de integração das demais chamadas do host).
        app.MapPost("/api/awface/journeys/{journeyId:guid}/review/reopen", async (
            Guid journeyId,
            ReviewReopenRequest? request,
            HttpContext httpContext,
            AwfaceRepository repository,
            VerificationDeskService desk,
            CancellationToken cancellationToken) =>
        {
            var token = httpContext.Request.Headers[ReviewAccessFilter.IntegrationTokenHeader].ToString();
            var tenant = string.IsNullOrWhiteSpace(token) ? null : await repository.GetTenantByTokenAsync(token.Trim(), cancellationToken);
            if (tenant is null || tenant.Status != TenantStatus.ACTIVE)
            {
                return EndpointAccess.Unauthorized("Token de integração ausente ou inválido.");
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null || journey.Tenant.Id != tenant.Id)
            {
                return Results.NotFound();
            }

            return ToResult(await desk.ReopenAsync(journey, request?.Reason, request?.Round, cancellationToken));
        }).WithTags("AWFace Mesa de Verificação");

        return app;
    }

    private static IResult ToResult<T>(DeskResult<T> result)
    {
        if (result.NotFound)
        {
            return Results.NotFound(new { message = "Jornada não encontrada na Mesa de Verificação." });
        }

        if (result.Errors is { Count: > 0 })
        {
            return Results.BadRequest(result.Errors);
        }

        if (result.Conflict is not null)
        {
            return Results.Conflict(new { message = result.Conflict });
        }

        return Results.Ok(result.Value);
    }
}
