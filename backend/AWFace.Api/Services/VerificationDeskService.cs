using System.Text.Json.Nodes;
using AWFace.Api.Contracts;
using AWFace.Api.Data;
using AWFace.Api.Domain;

namespace AWFace.Api.Services;

/// <summary>Resultado de uma operação da Mesa: valor, erros de validação (400), não encontrado (404) ou conflito (409).</summary>
public sealed record DeskResult<T>(T? Value, IReadOnlyList<object>? Errors = null, bool NotFound = false, string? Conflict = null)
{
    public static DeskResult<T> Ok(T value) => new(value);
    public static DeskResult<T> Invalid(params object[] errors) => new(default, errors);
    public static DeskResult<T> Missing() => new(default, NotFound: true);
    public static DeskResult<T> Busy(string message) => new(default, Conflict: message);
}

/// <summary>
/// Mesa de Verificação (1.3.0). Revisa as jornadas de risco médio dos Tenants com a Mesa habilitada e devolve ao host um
/// veredito (journey.review_completed). O AWFace decide sobre a identidade; o que fazer com o veredito (liberar,
/// assinar, bloquear) é do host.
/// </summary>
public sealed class VerificationDeskService
{
    public const int MaxAnalystLength = 150;
    public const int MaxJustificationLength = 1000;
    public const int MaxReopenReasonLength = 200;

    private readonly AwfaceRepository _repository;
    private readonly FaceAssetStorage _storage;
    private readonly CallbackOutboxSignal _signal;
    private readonly ILogger<VerificationDeskService> _logger;

    public VerificationDeskService(
        AwfaceRepository repository,
        FaceAssetStorage storage,
        CallbackOutboxSignal signal,
        ILogger<VerificationDeskService> logger)
    {
        _repository = repository;
        _storage = storage;
        _signal = signal;
        _logger = logger;
    }

    /// <summary>
    /// Fila da Mesa no escopo do usuário. <paramref name="cpf"/> (opcional, 11 dígitos, com ou sem máscara) filtra pelo
    /// titular; CPF incompleto devolve <c>null</c> (400 no endpoint).
    /// </summary>
    public async Task<IReadOnlyList<ReviewQueueItemResponse>?> ListPendingAsync(
        ReviewScope scope, Guid? tenantId, DateTimeOffset? since, int? limit, CancellationToken cancellationToken, string? cpf = null)
    {
        string? digits = null;
        if (!string.IsNullOrWhiteSpace(cpf))
        {
            digits = JourneyValidator.DigitsOnly(cpf);
            if (digits.Length != 11)
            {
                return null;
            }
        }

        var items = await _repository.ListPendingReviewsAsync(scope, tenantId, since, limit ?? 100, cancellationToken, digits);
        return items.Select(ReviewQueueItemResponse.From).ToList();
    }

    /// <summary>Detalhe da jornada com as evidências. Todo acesso fica registrado (awface_review_access_log).</summary>
    public async Task<DeskResult<ReviewDetailResponse>> GetDetailAsync(ReviewScope scope, Guid journeyId, CancellationToken cancellationToken)
    {
        var journey = await _repository.GetJourneyByIdAsync(journeyId, cancellationToken);
        if (journey is null || journey.ReviewStatus is null || !scope.Allows(journey.Tenant.Id))
        {
            // Jornada de outro Tenant responde como inexistente, para não revelar jornadas fora do escopo.
            return DeskResult<ReviewDetailResponse>.Missing();
        }

        await _repository.LogReviewAccessAsync(journey.Id, journey.Tenant.Id, scope, cancellationToken);

        var detail = new ReviewDetailResponse(
            journey.Id,
            journey.Tenant.Id,
            journey.Tenant.Name,
            journey.Subject.ExternalClientId,
            journey.Subject.FullName,
            journey.Subject.Cpf,
            journey.Subject.BirthDate,
            journey.Provider,
            journey.RiskVariant,
            journey.LivenessResult,
            journey.RiskLevel,
            journey.RiskScore,
            journey.DocumentOutcome,
            journey.DocumentType,
            journey.ReviewStatus,
            journey.ReviewRound,
            journey.ReviewActionRequired,
            journey.CreatedAt,
            await ReadImageAsync(journey.Id, "FRONTAL", cancellationToken),
            await ReadImageAsync(journey.Id, DocumentCaptureService.FrontAssetType, cancellationToken),
            await ReadImageAsync(journey.Id, DocumentCaptureService.BackAssetType, cancellationToken),
            await _repository.ListReviewRoundsAsync(journey.Id, cancellationToken),
            journey.DocumentSource,
            journey.DocumentLayout,
            await _repository.GetDocumentQualityAsync(journey.Id, cancellationToken) is { } quality
                ? System.Text.Json.JsonDocument.Parse(quality).RootElement.Clone()
                : null);

        return DeskResult<ReviewDetailResponse>.Ok(detail);
    }

    /// <summary>Registra o veredito da rodada atual e enfileira journey.review_completed para o host.</summary>
    public async Task<DeskResult<ReviewVerdictResponse>> DecideAsync(
        ReviewScope scope, Guid journeyId, ReviewVerdictRequest request, CancellationToken cancellationToken)
    {
        var journey = await _repository.GetJourneyByIdAsync(journeyId, cancellationToken);
        if (journey is null || journey.ReviewStatus is null || !scope.Allows(journey.Tenant.Id))
        {
            return DeskResult<ReviewVerdictResponse>.Missing();
        }

        var errors = new List<object>();
        var justification = string.IsNullOrWhiteSpace(request.Justification) ? null : request.Justification.Trim();
        var analyst = scope.Origin == ReviewOrigin.INTEGRATION
            ? request.Analyst?.Trim()
            : (string.IsNullOrWhiteSpace(scope.DisplayName) ? scope.Accessor : scope.DisplayName.Trim());

        if (request.Verdict is null)
        {
            errors.Add(new { field = "verdict", message = "Informe o veredito: APPROVED ou REJECTED." });
        }

        if (string.IsNullOrWhiteSpace(analyst) || analyst.Length > MaxAnalystLength)
        {
            errors.Add(new { field = "analyst", message = $"Informe o analista (até {MaxAnalystLength} caracteres)." });
        }

        if (request.Verdict == ReviewVerdict.REJECTED && justification is null)
        {
            errors.Add(new { field = "justification", message = "Informe a justificativa da reprovação." });
        }

        if (justification?.Length > MaxJustificationLength)
        {
            errors.Add(new { field = "justification", message = $"A justificativa deve ter até {MaxJustificationLength} caracteres." });
        }

        // 1.5.0: no risco alto, aprovar = liberar nova tentativa (UNBLOCK); a escolha RELEASE/AUTO_SIGN não se aplica
        var highRisk = journey.RiskLevel == RiskLevel.HIGH;
        var action = request.Verdict != ReviewVerdict.APPROVED
            ? null
            : highRisk ? ReviewAction.UNBLOCK : journey.ReviewActionRequired ? request.Action : null;
        if (!highRisk && action == ReviewAction.UNBLOCK)
        {
            errors.Add(new { field = "action", message = "UNBLOCK só se aplica a jornadas de risco alto." });
        }
        else if (request.Verdict == ReviewVerdict.APPROVED && !highRisk && journey.ReviewActionRequired && action is null)
        {
            errors.Add(new { field = "action", message = "Esta jornada pede a escolha da Mesa: informe RELEASE (liberar) ou AUTO_SIGN (assinar)." });
        }

        if (errors.Count > 0)
        {
            return DeskResult<ReviewVerdictResponse>.Invalid(errors.ToArray());
        }

        if (journey.ReviewStatus != ReviewStatus.PENDING)
        {
            return DeskResult<ReviewVerdictResponse>.Busy("A revisão desta jornada já foi decidida.");
        }

        var verdict = request.Verdict!.Value;
        var decidedAt = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();
        var payload = new JsonObject
        {
            ["event"] = TenantCallbackPayloadFactory.ReviewCompletedEvent,
            ["journeyId"] = journey.Id.ToString(),
            ["tenantId"] = journey.Tenant.Id.ToString(),
            ["idExternoCliente"] = journey.Subject.ExternalClientId,
            ["appkey"] = journey.Appkey,
            ["riskLevel"] = journey.RiskLevel?.ToString(),
            ["review"] = new JsonObject
            {
                ["purpose"] = highRisk ? ReviewPurpose.UNBLOCK : ReviewPurpose.RELEASE,
                ["status"] = verdict.ToString(),
                ["round"] = journey.ReviewRound,
                ["verdict"] = verdict.ToString(),
                ["action"] = action?.ToString(),
                ["analyst"] = analyst,
                ["analystOrigin"] = scope.Origin.ToString(),
                ["justification"] = justification,
                ["decidedAt"] = decidedAt.ToString("O")
            }
        };

        var decided = await _repository.DecideReviewAsync(
            journey.Id, journey.ReviewRound, verdict, action, analyst!, scope.UserId, scope.Origin, justification,
            decidedAt, eventId, payload, cancellationToken);
        if (!decided)
        {
            return DeskResult<ReviewVerdictResponse>.Busy("A revisão desta jornada já foi decidida.");
        }

        _signal.Notify();
        _logger.LogInformation(
            "Mesa de Verificação: JourneyId {JourneyId} rodada {Round} {Verdict} por {Accessor} ({Origin}); webhook enfileirado.",
            journey.Id, journey.ReviewRound, verdict, scope.Accessor, scope.Origin);

        return DeskResult<ReviewVerdictResponse>.Ok(
            new ReviewVerdictResponse(journey.Id, journey.ReviewRound, verdict, action, analyst!, justification, decidedAt));
    }

    /// <summary>
    /// Reabertura pedida pelo host do Tenant: nova rodada com as mesmas evidências. Com <paramref name="approvedRound"/>, a
    /// chamada é idempotente: se aquela rodada já foi reaberta (a jornada está PENDING na rodada seguinte), devolve a rodada
    /// atual sem abrir outra; se a rodada aprovada não for a informada, responde 409.
    /// </summary>
    public async Task<DeskResult<ReviewReopenResponse>> ReopenAsync(JourneySession journey, string? reason, int? approvedRound, CancellationToken cancellationToken)
    {
        if (approvedRound is not null && journey.ReviewStatus == ReviewStatus.PENDING && journey.ReviewRound == approvedRound + 1)
        {
            return DeskResult<ReviewReopenResponse>.Ok(new ReviewReopenResponse(journey.Id, journey.ReviewRound, ReviewStatus.PENDING));
        }

        if (approvedRound is not null && journey.ReviewRound != approvedRound)
        {
            return DeskResult<ReviewReopenResponse>.Busy($"A rodada {approvedRound} não é a rodada atual da revisão ({journey.ReviewRound}).");
        }

        var normalized = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (normalized?.Length > MaxReopenReasonLength)
        {
            return DeskResult<ReviewReopenResponse>.Invalid(new { field = "reason", message = $"O motivo deve ter até {MaxReopenReasonLength} caracteres." });
        }

        var round = await _repository.ReopenReviewAsync(journey.Id, normalized, approvedRound, cancellationToken);
        if (round is null)
        {
            return DeskResult<ReviewReopenResponse>.Busy("Só uma revisão aprovada pela Mesa pode ser reaberta.");
        }

        _logger.LogInformation("Mesa de Verificação: JourneyId {JourneyId} reaberta pelo host (rodada {Round}).", journey.Id, round);
        return DeskResult<ReviewReopenResponse>.Ok(new ReviewReopenResponse(journey.Id, round.Value, ReviewStatus.PENDING));
    }

    public async Task<ReviewIndicatorsResponse> GetIndicatorsAsync(
        ReviewScope scope, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        var end = to ?? DateTimeOffset.UtcNow;
        var start = from ?? end.AddDays(-30);
        var tenants = await _repository.GetReviewIndicatorsAsync(scope, start, end, cancellationToken);
        var analysts = scope.IsSupervisor
            ? await _repository.GetReviewAnalystIndicatorsAsync(scope, start, end, cancellationToken)
            : Array.Empty<ReviewAnalystIndicators>();
        return new ReviewIndicatorsResponse(start, end, tenants, analysts);
    }

    private async Task<ReviewImageResponse?> ReadImageAsync(Guid journeyId, string assetType, CancellationToken cancellationToken)
    {
        var asset = await _repository.GetJourneyFaceAssetAsync(journeyId, assetType, cancellationToken);
        if (asset is null)
        {
            return null;
        }

        var content = await _storage.ReadAsync(asset.StorageKey, asset.ContentType, cancellationToken);
        return content is null ? null : new ReviewImageResponse(content.ContentType, Convert.ToBase64String(content.Bytes));
    }
}
