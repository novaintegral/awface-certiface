using System.Text.Json;
using AWFace.Api.Contracts;
using AWFace.Api.Configuration;
using AWFace.Api.Data;
using AWFace.Api.Domain;
using AWFace.Api.Security;
using AWFace.Api.Services;
using Microsoft.Extensions.Options;

namespace AWFace.Api.Endpoints;

public static class JourneyEndpoints
{
    public static IEndpointRouteBuilder MapJourneyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/awface/journeys").WithTags("AWFace Journeys");

        group.MapPost("/", async (
            JourneyStartRequest request,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            IOptions<AwfaceOptions> options,
            CancellationToken cancellationToken) =>
        {
            var errors = JourneyValidator.Validate(request);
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

            var userAgent = httpContext.Request.Headers.UserAgent.ToString();
            var journey = await repository.CreateJourneyAsync(
                tenant,
                request,
                options.Value.LivenessEngine,
                userAgent,
                cancellationToken
            );
            var sessionToken = tokens.Issue(
                SignedTokenService.JourneyPurpose,
                journey.Id.ToString(),
                TimeSpan.FromMinutes(Math.Clamp(options.Value.Security.JourneyTokenLifetimeMinutes, 10, 1440))
            );
            return Results.Ok(JourneySessionResponse.From(journey, sessionToken));
        }).RequireRateLimiting(JourneyLaunchEndpoints.PublicRateLimitPolicy);

        group.MapPost("/{journeyId:guid}/consent", async (
            Guid journeyId,
            ConsentRequest request,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var updated = await repository.RegisterConsentAsync(
                journeyId,
                request.Decision,
                httpContext.Request.Headers.UserAgent.ToString(),
                httpContext.Connection.RemoteIpAddress?.ToString(),
                cancellationToken
            );

            return updated is null ? Results.NotFound() : Results.Ok(JourneySessionResponse.From(updated));
        });

        group.MapPost("/{journeyId:guid}/appkey", async (
            Guid journeyId,
            bool? force,
            HttpContext httpContext,
            AwfaceRepository repository,
            CertifaceClient certiface,
            SignedTokenService tokens,
            IOptions<AwfaceOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var appkeyLifetime = TimeSpan.FromMinutes(Math.Max(1, options.Value.LivenessAppkeyLifetimeMinutes));
            var reusableAppkey = force == true
                ? null
                : await repository.GetReusableAppkeyAsync(journeyId, appkeyLifetime, cancellationToken);
            if (!string.IsNullOrWhiteSpace(reusableAppkey))
            {
                await repository.ReactivateJourneyAppkeyAsync(journeyId, cancellationToken);
                return Results.Ok(new AppkeyResponse(reusableAppkey));
            }

            var hasAcceptedConsent = journey.ConsentAt is not null
                || await repository.HasAcceptedConsentAsync(journeyId, cancellationToken);
            if (!CanIssueAppkey(journey, hasAcceptedConsent))
            {
                return Results.BadRequest(new { message = "A jornada precisa estar ativa e com consentimento aceito antes da criação da appkey." });
            }

            try
            {
                var appkey = await certiface.CreateAppkeyAsync(journey, cancellationToken);
                await repository.SetJourneyAppkeyAsync(journeyId, appkey, cancellationToken);
                return Results.Ok(new AppkeyResponse(appkey));
            }
            catch (CertifaceProviderException exception)
            {
                return Results.Json(
                    new
                    {
                        message = "Não foi possível obter a appkey na Certiface.",
                        providerOperation = exception.Operation,
                        providerStatus = exception.StatusCode
                    },
                    statusCode: StatusCodes.Status502BadGateway
                );
            }
        });

        group.MapGet("/{journeyId:guid}/completion", async (
            Guid journeyId,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            IOptions<AwfaceOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            if (journey.Status == JourneyStatus.AWAITING_DOCUMENT && journey.DocumentOutcome is null)
            {
                return Results.Ok(new
                {
                    status = "AWAITING_DOCUMENT",
                    message = journey.Tenant.DocumentCaptureMode == DocumentCaptureMode.PDF
                        ? "Prova de vida concluída. Envie o documento em PDF (frente e verso)."
                        : "Prova de vida concluída. Envie a foto do documento (frente e verso).",
                    documentDeadlineAt = journey.DocumentDeadlineAt,
                    documentCaptureMode = journey.Tenant.DocumentCaptureMode.ToString()
                });
            }

            // 1.5.0: a CNH não foi enviada (recusa do titular ou prazo vencido): a prova de vida foi interrompida e não pode
            // ser retomada
            if (journey.DocumentOutcome is DocumentOutcome.DECLINED or DocumentOutcome.TIMEOUT)
            {
                return Results.Ok(new
                {
                    status = "FAILED",
                    message = journey.DocumentOutcome == DocumentOutcome.TIMEOUT
                        ? "O prazo para enviar a CNH terminou e a prova de vida foi interrompida. Para assinar, inicie uma nova prova de vida."
                        : "Prova de vida interrompida. Para assinar, inicie uma nova prova de vida quando estiver com a CNH."
                });
            }

            var currentSubmission = string.IsNullOrWhiteSpace(journey.Appkey)
                ? null
                : await repository.GetLivenessSubmissionAsync(journey.Appkey, cancellationToken);
            var callback = await repository.GetLatestCallbackOutboxAsync(journeyId, currentSubmission?.SubmittedAt, cancellationToken);

            if (callback is null)
            {
                return Results.Ok(new
                {
                    status = "PENDING",
                    message = IsBlockedLivenessSubmission(currentSubmission)
                        ? "Usuário bloqueado pelo provedor de liveness. Aguardando a confirmação final da validação."
                        : "A prova de vida foi enviada e está em processo de validação."
                });
            }

            if (journey.Status == JourneyStatus.FAILED)
            {
                return Results.Ok(new
                {
                    status = "FAILED",
                    callbackStatus = callback.LastResponseStatus,
                    message = "O provedor informou erro ao concluir a prova de vida.",
                    deliveredAt = callback.DeliveredAt
                });
            }

            return callback.State switch
            {
                CallbackOutboxState.DELIVERED => Results.Ok(new
                {
                    status = "SUCCESS",
                    callbackStatus = callback.LastResponseStatus,
                    message = "",
                    deliveredAt = callback.DeliveredAt
                }),
                CallbackOutboxState.FAILED => Results.Ok(new
                {
                    status = "FAILED",
                    callbackStatus = callback.LastResponseStatus,
                    message = "A prova de vida foi concluída, mas não foi possível comunicar o sistema de origem.",
                    deliveredAt = (DateTimeOffset?)null
                }),
                _ when callback.Attempts >= Math.Max(1, options.Value.Webhook.DeferCompletionAfterAttempts) => Results.Ok(new
                {
                    status = "DEFERRED",
                    callbackStatus = callback.LastResponseStatus,
                    message = "Sua prova de vida foi concluída. O resultado será enviado automaticamente ao sistema de origem.",
                    deliveredAt = (DateTimeOffset?)null
                }),
                _ => Results.Ok(new
                {
                    status = "PENDING",
                    message = "A prova de vida foi concluída e o resultado está sendo enviado ao sistema de origem."
                })
            };
        });

        group.MapGet("/{journeyId:guid}/tenant-logo", async (
            Guid journeyId,
            AwfaceRepository repository,
            CancellationToken cancellationToken) =>
        {
            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var logo = ParseImageBase64(journey.Tenant.LogoBase64);
            if (logo is null)
            {
                return Results.NotFound();
            }

            return Results.File(logo.Value.Bytes, logo.Value.ContentType);
        });

        group.MapGet("/{journeyId:guid}/result", async (
            Guid journeyId,
            HttpContext httpContext,
            AwfaceRepository repository,
            CertifaceClient certiface,
            CancellationToken cancellationToken) =>
        {
            var authorization = await AuthorizeHostJourneyAsync(journeyId, httpContext, repository, cancellationToken);
            if (authorization.Result is not null)
            {
                return authorization.Result;
            }

            var journey = authorization.Journey!;
            if (string.IsNullOrWhiteSpace(journey.Appkey))
            {
                return Results.BadRequest(new { message = "A jornada ainda não possui appkey para consulta do resultado." });
            }

            try
            {
                using var document = await certiface.GetDocumentResultAsync(journey.Appkey, cancellationToken);
                return Results.Content(document.RootElement.GetRawText(), "application/json");
            }
            catch (CertifaceProviderException exception)
            {
                return Results.Json(
                    new
                    {
                        message = "Não foi possível consultar o resultado da prova de vida na Certiface.",
                        providerOperation = exception.Operation,
                        providerStatus = exception.StatusCode
                    },
                    statusCode: StatusCodes.Status502BadGateway
                );
            }
        });

        group.MapGet("/{journeyId:guid}/face-image", async (
            Guid journeyId,
            HttpContext httpContext,
            AwfaceRepository repository,
            FaceAssetStorage faceStorage,
            CancellationToken cancellationToken) =>
        {
            var authorization = await AuthorizeHostJourneyAsync(journeyId, httpContext, repository, cancellationToken);
            if (authorization.Result is not null)
            {
                return authorization.Result;
            }

            var faceAsset = await repository.GetJourneyFaceAssetAsync(journeyId, "FRONTAL", cancellationToken);
            if (faceAsset is null)
            {
                return Results.NotFound(new { message = "Imagem da face não encontrada para esta jornada." });
            }

            var faceContent = await faceStorage.ReadAsync(faceAsset.StorageKey, faceAsset.ContentType, cancellationToken);
            if (faceContent is null)
            {
                return Results.NotFound(new { message = "Arquivo da imagem da face não encontrado no storage AWFace." });
            }

            var imageBase64 = Convert.ToBase64String(faceContent.Bytes);
            return Results.Ok(new
            {
                journeyId = faceAsset.JourneyId,
                assetType = faceAsset.AssetType,
                contentType = faceAsset.ContentType,
                imageBase64,
                encoding = "base64",
                sha256 = faceAsset.Sha256,
                sizeBytes = faceAsset.SizeBytes,
                encryptionAlgorithm = faceAsset.EncryptionAlgorithm,
                createdAt = faceAsset.CreatedAt
            });
        });

        group.MapGet("/{journeyId:guid}/face-image/file", async (
            Guid journeyId,
            HttpContext httpContext,
            AwfaceRepository repository,
            FaceAssetStorage faceStorage,
            CancellationToken cancellationToken) =>
        {
            var authorization = await AuthorizeHostJourneyAsync(journeyId, httpContext, repository, cancellationToken);
            if (authorization.Result is not null)
            {
                return authorization.Result;
            }

            var faceAsset = await repository.GetJourneyFaceAssetAsync(journeyId, "FRONTAL", cancellationToken);
            if (faceAsset is null)
            {
                return Results.NotFound(new { message = "Imagem da face não encontrada para esta jornada." });
            }

            var faceContent = await faceStorage.ReadAsync(faceAsset.StorageKey, faceAsset.ContentType, cancellationToken);
            if (faceContent is null)
            {
                return Results.NotFound(new { message = "Arquivo da imagem da face não encontrado no storage AWFace." });
            }

            var extension = faceAsset.ContentType == "image/png" ? "png" : "jpg";
            return Results.File(
                faceContent.Bytes,
                faceAsset.ContentType,
                $"{journeyId:N}-frontal.{extension}"
            );
        });

        // ------------------------------------------------------------ Etapa de documento (1.2.0)

        group.MapPost("/{journeyId:guid}/document", async (
            Guid journeyId,
            DocumentUploadRequest request,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            FaceAssetStorage storage,
            DocumentCaptureService documents,
            DocumentQualityAnalyzer quality,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var closed = DocumentStepClosed(journey) ?? ModeNotAllowed(journey, DocumentSource.CAMERA);
            if (closed is not null)
            {
                return closed;
            }

            var errors = new List<object>();
            if (request.DocumentType != DocumentType.CNH)
            {
                errors.Add(new { field = "documentType", message = OnlyCnhMessage });
            }

            var front = FaceAssetStorage.TryDecodeUserImage(request.Front, DocumentCaptureService.MaxImageBytes);
            if (front is null)
            {
                errors.Add(new { field = "front", message = "Envie a foto da frente do documento (JPEG ou PNG, até 6 MB)." });
            }

            var back = FaceAssetStorage.TryDecodeUserImage(request.Back, DocumentCaptureService.MaxImageBytes);
            if (back is null)
            {
                errors.Add(new { field = "back", message = "Envie a foto do verso do documento (JPEG ou PNG, até 6 MB)." });
            }

            if (errors.Count > 0)
            {
                return Results.BadRequest(errors);
            }

            // 1.4.0: a foto ilegível (foco, luz, reflexo, resolução) é recusada; o usuário fotografa de novo aquele lado
            var frontQuality = quality.Analyze(front!);
            var backQuality = quality.Analyze(back!);
            if (quality.Enabled)
            {
                foreach (var (side, report) in new[] { ("front", frontQuality), ("back", backQuality) })
                {
                    if (!report.Accepted)
                    {
                        return Results.Json(
                            new
                            {
                                code = "DOCUMENT_QUALITY",
                                side,
                                reasons = report.Reasons,
                                message = DocumentQualityAnalyzer.MessageFor(report.Reasons[0]) +
                                          (side == "front" ? " (frente do documento)" : " (verso do documento)")
                            },
                            statusCode: StatusCodes.Status422UnprocessableEntity);
                    }
                }
            }

            await repository.SetDocumentQualityAsync(
                journey.Id,
                new System.Text.Json.Nodes.JsonObject
                {
                    ["front"] = System.Text.Json.JsonSerializer.SerializeToNode(frontQuality, QualityJson),
                    ["back"] = System.Text.Json.JsonSerializer.SerializeToNode(backQuality, QualityJson)
                },
                cancellationToken);

            var frontAsset = await storage.SaveImageAsync(journey.Tenant.Id, journey.Id, "document-front", front!, cancellationToken);
            var backAsset = await storage.SaveImageAsync(journey.Tenant.Id, journey.Id, "document-back", back!, cancellationToken);
            await repository.UpsertJourneyFaceAssetAsync(journey.Id, journey.Tenant.Id, DocumentCaptureService.FrontAssetType, frontAsset, cancellationToken);
            await repository.UpsertJourneyFaceAssetAsync(journey.Id, journey.Tenant.Id, DocumentCaptureService.BackAssetType, backAsset, cancellationToken);

            if (!await documents.FinalizeAsync(
                    journey.Id, DocumentOutcome.CAPTURED, request.DocumentType, cancellationToken, DocumentSource.CAMERA, DocumentLayout.FRONT_BACK))
            {
                return DocumentStepAlreadyClosed();
            }

            return Results.Ok(new { status = "CAPTURED", documentType = request.DocumentType!.Value.ToString() });
        });

        // 1.4.0: documento em PDF (1 página com as duas faces, 1 arquivo com 2 páginas ou 2 arquivos de 1 página)
        group.MapPost("/{journeyId:guid}/document/pdf", async (
            Guid journeyId,
            DocumentPdfUploadRequest request,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            FaceAssetStorage storage,
            DocumentPdfConverter converter,
            DocumentCaptureService documents,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var closed = DocumentStepClosed(journey) ?? ModeNotAllowed(journey, DocumentSource.PDF);
            if (closed is not null)
            {
                return closed;
            }

            if (request.DocumentType != DocumentType.CNH)
            {
                return Results.BadRequest(new[] { new { field = "documentType", message = OnlyCnhMessage } });
            }

            var files = new List<byte[]>();
            foreach (var file in request.Files ?? [])
            {
                var bytes = DecodePdf(file);
                if (bytes is null)
                {
                    return Results.BadRequest(new[] { new { field = "files", message = "Envie arquivos PDF de até 5 MB." } });
                }

                files.Add(bytes);
            }

            var converted = await converter.ConvertAsync(files, cancellationToken);
            if (!converted.Succeeded)
            {
                return Results.BadRequest(new[] { new { field = "files", message = converted.Error } });
            }

            var frontAsset = await storage.SaveImageAsync(journey.Tenant.Id, journey.Id, "document-front", converted.Front!, cancellationToken);
            await repository.UpsertJourneyFaceAssetAsync(journey.Id, journey.Tenant.Id, DocumentCaptureService.FrontAssetType, frontAsset, cancellationToken);
            if (converted.Back is not null)
            {
                var backAsset = await storage.SaveImageAsync(journey.Tenant.Id, journey.Id, "document-back", converted.Back, cancellationToken);
                await repository.UpsertJourneyFaceAssetAsync(journey.Id, journey.Tenant.Id, DocumentCaptureService.BackAssetType, backAsset, cancellationToken);
            }

            for (var index = 0; index < files.Count; index++)
            {
                var pdfAsset = await storage.SavePdfAsync(journey.Tenant.Id, journey.Id, $"document-pdf-{index + 1}", files[index], cancellationToken);
                await repository.UpsertJourneyFaceAssetAsync(
                    journey.Id,
                    journey.Tenant.Id,
                    index == 0 ? DocumentCaptureService.PdfAssetType : DocumentCaptureService.SecondPdfAssetType,
                    pdfAsset,
                    cancellationToken);
            }

            if (!await documents.FinalizeAsync(
                    journey.Id, DocumentOutcome.CAPTURED, request.DocumentType, cancellationToken, DocumentSource.PDF, converted.Layout))
            {
                return DocumentStepAlreadyClosed();
            }

            return Results.Ok(new
            {
                status = "CAPTURED",
                documentType = request.DocumentType.Value.ToString(),
                documentSource = DocumentSource.PDF.ToString(),
                documentLayout = converted.Layout!.Value.ToString()
            });
        });

        group.MapPost("/{journeyId:guid}/document/decline", async (
            Guid journeyId,
            HttpContext httpContext,
            AwfaceRepository repository,
            SignedTokenService tokens,
            DocumentCaptureService documents,
            CancellationToken cancellationToken) =>
        {
            if (!EndpointAccess.IsJourneyAuthorized(httpContext, tokens, journeyId))
            {
                return EndpointAccess.JourneyUnauthorized();
            }

            var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
            if (journey is null)
            {
                return Results.NotFound();
            }

            var closed = DocumentStepClosed(journey);
            if (closed is not null)
            {
                return closed;
            }

            return await documents.FinalizeAsync(journey.Id, DocumentOutcome.DECLINED, null, cancellationToken)
                ? Results.Ok(new { status = "DECLINED" })
                : DocumentStepAlreadyClosed();
        });

        group.MapGet("/{journeyId:guid}/document-image", async (
            Guid journeyId,
            string? side,
            HttpContext httpContext,
            AwfaceRepository repository,
            FaceAssetStorage storage,
            CancellationToken cancellationToken) =>
        {
            var authorization = await AuthorizeHostJourneyAsync(journeyId, httpContext, repository, cancellationToken);
            if (authorization.Result is not null)
            {
                return authorization.Result;
            }

            var assetType = side?.Trim().ToUpperInvariant() switch
            {
                null or "" or "FRONT" => DocumentCaptureService.FrontAssetType,
                "BACK" => DocumentCaptureService.BackAssetType,
                _ => null
            };
            if (assetType is null)
            {
                return Results.BadRequest(new { message = "Informe side=FRONT ou side=BACK." });
            }

            if (assetType == DocumentCaptureService.BackAssetType && authorization.Journey!.DocumentLayout == DocumentLayout.SINGLE_PAGE)
            {
                return Results.NotFound(new
                {
                    code = "DOCUMENT_SINGLE_PAGE",
                    message = "O documento foi enviado em uma única página com as duas faces: use side=FRONT."
                });
            }

            var asset = await repository.GetJourneyFaceAssetAsync(journeyId, assetType, cancellationToken);
            if (asset is null)
            {
                return Results.NotFound(new { message = "Foto do documento não encontrada para esta jornada." });
            }

            var content = await storage.ReadAsync(asset.StorageKey, asset.ContentType, cancellationToken);
            if (content is null)
            {
                return Results.NotFound(new { message = "Arquivo da foto do documento não encontrado no storage AWFace." });
            }

            var journey = authorization.Journey!;
            return Results.Ok(new
            {
                journeyId = asset.JourneyId,
                assetType = asset.AssetType,
                documentType = journey.DocumentType?.ToString(),
                documentSource = journey.DocumentSource?.ToString(),
                documentLayout = journey.DocumentLayout?.ToString(),
                contentType = asset.ContentType,
                imageBase64 = Convert.ToBase64String(content.Bytes),
                encoding = "base64",
                sha256 = asset.Sha256,
                sizeBytes = asset.SizeBytes,
                encryptionAlgorithm = asset.EncryptionAlgorithm,
                createdAt = asset.CreatedAt
            });
        });

        return app;
    }

    /// <summary>1.5.0: só a CNH é aceita (o RG continua no histórico das jornadas anteriores).</summary>
    private const string OnlyCnhMessage = "Envie a CNH (física ou digital). O RG não é aceito.";

    private static readonly System.Text.Json.JsonSerializerOptions QualityJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>1.4.0: o modo do Tenant não aceita esta forma de envio (câmera ou PDF).</summary>
    private static IResult? ModeNotAllowed(JourneySession journey, DocumentSource source)
    {
        var allowed = journey.Tenant.DocumentCaptureMode switch
        {
            DocumentCaptureMode.CAMERA => source == DocumentSource.CAMERA,
            DocumentCaptureMode.PDF => source == DocumentSource.PDF,
            _ => true
        };

        return allowed
            ? null
            : Results.Conflict(new
            {
                code = "DOCUMENT_MODE_NOT_ALLOWED",
                message = journey.Tenant.DocumentCaptureMode == DocumentCaptureMode.PDF
                    ? "Envie o documento em PDF."
                    : "Envie a foto do documento pela câmera.",
                documentCaptureMode = journey.Tenant.DocumentCaptureMode.ToString()
            });
    }

    /// <summary>PDF em base64 (com ou sem prefixo data:), até o limite do conversor.</summary>
    private static byte[]? DecodePdf(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > (DocumentPdfConverter.MaxPdfBytes / 3 * 4) + 1024)
        {
            return null;
        }

        var value = base64.Trim();
        var comma = value.IndexOf(',');
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
        {
            value = value[(comma + 1)..];
        }

        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length <= DocumentPdfConverter.MaxPdfBytes && DocumentPdfConverter.IsPdf(bytes) ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Etapa de documento fechada ou vencida: 409/410 com código para a tela tratar.</summary>
    private static IResult? DocumentStepClosed(JourneySession journey)
    {
        if (journey.DocumentDeadlineAt is null)
        {
            return Results.Conflict(new { code = "DOCUMENT_NOT_REQUIRED", message = "Esta jornada não pede foto do documento." });
        }

        if (journey.Status != JourneyStatus.AWAITING_DOCUMENT || journey.DocumentOutcome is not null)
        {
            return DocumentStepAlreadyClosed();
        }

        if (journey.DocumentDeadlineAt is { } deadline && deadline <= DateTimeOffset.UtcNow)
        {
            return Results.Json(
                new { code = "DOCUMENT_TIMEOUT", message = "O prazo para enviar o documento terminou." },
                statusCode: StatusCodes.Status410Gone);
        }

        return null;
    }

    private static IResult DocumentStepAlreadyClosed() =>
        Results.Conflict(new { code = "DOCUMENT_STEP_CLOSED", message = "A etapa de documento desta jornada já foi encerrada." });

    private static bool IsBlockedLivenessSubmission(LivenessSubmission? submission)
    {
        if (submission is null)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(submission.ProviderResponseJson);
            return TryGetCodId(document.RootElement, out var codId) && codId == 300.2d;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetCodId(JsonElement response, out double codId)
    {
        codId = 0;
        if (!response.TryGetProperty("codID", out var codIdElement))
        {
            return false;
        }

        return codIdElement.ValueKind switch
        {
            JsonValueKind.Number => codIdElement.TryGetDouble(out codId),
            JsonValueKind.String => double.TryParse(
                codIdElement.GetString(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out codId
            ),
            _ => false
        };
    }

    private static bool CanIssueAppkey(JourneySession journey, bool hasAcceptedConsent)
    {
        return hasAcceptedConsent
            && journey.Status is not JourneyStatus.CONSENT_REFUSED
            && journey.Status is not JourneyStatus.COMPLETED
            && journey.Status is not JourneyStatus.AWAITING_DOCUMENT;
    }

    private static async Task<HostJourneyAuthorization> AuthorizeHostJourneyAsync(
        Guid journeyId,
        HttpContext httpContext,
        AwfaceRepository repository,
        CancellationToken cancellationToken)
    {
        var integrationToken = GetIntegrationToken(httpContext);
        if (string.IsNullOrWhiteSpace(integrationToken))
        {
            return new HostJourneyAuthorization(null, EndpointAccess.Unauthorized("Token de integração ausente ou inválido."));
        }

        var tenant = await repository.GetTenantByTokenAsync(integrationToken, cancellationToken);
        if (tenant is null || tenant.Status != TenantStatus.ACTIVE)
        {
            return new HostJourneyAuthorization(null, EndpointAccess.Unauthorized("Token de integração ausente ou inválido."));
        }

        var journey = await repository.GetJourneyByIdAsync(journeyId, cancellationToken);
        if (journey is null)
        {
            return new HostJourneyAuthorization(null, Results.NotFound());
        }

        if (journey.Tenant.Id != tenant.Id)
        {
            return new HostJourneyAuthorization(null, EndpointAccess.Forbidden("A jornada pertence a outro Tenant."));
        }

        return new HostJourneyAuthorization(journey, null);
    }

    private static string? GetIntegrationToken(HttpContext httpContext)
    {
        if (httpContext.Request.Headers.TryGetValue("X-AWFace-Integration-Token", out var headerValue))
        {
            return headerValue.ToString();
        }

        if (httpContext.Request.Query.TryGetValue("integrationToken", out var queryValue))
        {
            return queryValue.ToString();
        }

        return null;
    }

    private static ParsedImage? ParseImageBase64(string? value)
    {
        var logo = value?.Trim();
        if (string.IsNullOrWhiteSpace(logo))
        {
            return null;
        }

        var contentType = "image/png";
        var base64 = logo;
        const string dataPrefix = "data:";
        if (logo.StartsWith(dataPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var commaIndex = logo.IndexOf(',');
            if (commaIndex < 0)
            {
                return null;
            }

            var metadata = logo[dataPrefix.Length..commaIndex];
            var semicolonIndex = metadata.IndexOf(';');
            contentType = semicolonIndex > 0 ? metadata[..semicolonIndex] : metadata;
            base64 = logo[(commaIndex + 1)..];
        }

        try
        {
            return new ParsedImage(Convert.FromBase64String(base64), contentType);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed record HostJourneyAuthorization(JourneySession? Journey, IResult? Result);
    private readonly record struct ParsedImage(byte[] Bytes, string ContentType);
}
