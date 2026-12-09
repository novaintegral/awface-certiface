using AWFace.Api.Data;
using AWFace.Api.Domain;

namespace AWFace.Api.Services;

/// <summary>
/// Encerra a etapa de documento (1.2.0) e acorda o despachante de webhooks.
/// Envio, recusa e vencimento do prazo passam por aqui; só o primeiro vale.
/// </summary>
public sealed class DocumentCaptureService
{
    /// <summary>Tamanho máximo de cada foto do documento (frente ou verso).</summary>
    public const int MaxImageBytes = 6 * 1024 * 1024;

    public const string FrontAssetType = "DOCUMENT_FRONT";
    public const string BackAssetType = "DOCUMENT_BACK";

    /// <summary>1.4.0: PDFs originais (1º e 2º arquivo), guardados para auditoria.</summary>
    public const string PdfAssetType = "DOCUMENT_PDF_1";
    public const string SecondPdfAssetType = "DOCUMENT_PDF_2";

    private readonly AwfaceRepository _repository;
    private readonly CallbackOutboxSignal _signal;
    private readonly ILogger<DocumentCaptureService> _logger;

    public DocumentCaptureService(AwfaceRepository repository, CallbackOutboxSignal signal, ILogger<DocumentCaptureService> logger)
    {
        _repository = repository;
        _signal = signal;
        _logger = logger;
    }

    public async Task<bool> FinalizeAsync(
        Guid journeyId,
        DocumentOutcome outcome,
        DocumentType? documentType,
        CancellationToken cancellationToken,
        DocumentSource? source = null,
        DocumentLayout? layout = null)
    {
        var finalized = await _repository.FinalizeDocumentStepAsync(journeyId, outcome, documentType, cancellationToken, source, layout);
        if (finalized)
        {
            _signal.Notify();
            _logger.LogInformation(
                "Etapa de documento da JourneyId {JourneyId} encerrada como {Outcome}; webhook enfileirado.",
                journeyId,
                outcome);
        }

        return finalized;
    }
}

/// <summary>Encerra como TIMEOUT as etapas de documento com prazo vencido (verificação a cada 30 s).</summary>
public sealed class DocumentDeadlineWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DocumentDeadlineWorker> _logger;

    public DocumentDeadlineWorker(IServiceScopeFactory scopeFactory, ILogger<DocumentDeadlineWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<AwfaceRepository>();
                var service = scope.ServiceProvider.GetRequiredService<DocumentCaptureService>();
                foreach (var journeyId in await repository.ListExpiredDocumentStepsAsync(50, stoppingToken))
                {
                    await service.FinalizeAsync(journeyId, DocumentOutcome.TIMEOUT, null, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Falha ao encerrar etapas de documento vencidas.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
