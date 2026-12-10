using System.Text.Json.Nodes;
using AWFace.Api.Domain;
using NpgsqlTypes;

namespace AWFace.Api.Data;

/// <summary>Etapa de documento da jornada LIVENESS_FACE_BUREAU_DOCUMENT (1.2.0).</summary>
public sealed partial class AwfaceRepository
{
    /// <summary>
    /// Coloca a jornada em AWAITING_DOCUMENT com o prazo do Tenant e guarda o webhook, que só sai ao final da etapa.
    /// </summary>
    public async Task<DateTimeOffset> HoldForDocumentAsync(Guid journeyId, JsonObject pendingCallback, int captureMinutes, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            update awface_liveness_journey
            set status = cast('AWAITING_DOCUMENT' as journey_status),
                document_deadline_at = now() + make_interval(mins => @minutes),
                document_type = null,
                document_completed_at = null,
                pending_callback = cast(@pending_callback as jsonb),
                updated_at = now()
            where id = @id
              and document_outcome is null
            returning document_deadline_at
            """;
        command.Parameters.AddWithValue("id", journeyId);
        command.Parameters.AddWithValue("minutes", captureMinutes);
        command.Parameters.AddWithValue("pending_callback", NpgsqlDbType.Jsonb, SerializePayload(pendingCallback));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DateTime deadline
            ? new DateTimeOffset(DateTime.SpecifyKind(deadline, DateTimeKind.Utc))
            : value is DateTimeOffset offset ? offset : DateTimeOffset.UtcNow.AddMinutes(captureMinutes);
    }

    /// <summary>
    /// Encerra a etapa de documento e enfileira o webhook retido na mesma transação.
    /// Só a primeira chamada vence (envio, recusa ou vencimento do prazo); as demais devolvem <c>false</c>.
    /// </summary>
    public async Task<bool> FinalizeDocumentStepAsync(
        Guid journeyId,
        DocumentOutcome outcome,
        DocumentType? documentType,
        CancellationToken cancellationToken,
        DocumentSource? source = null,
        DocumentLayout? layout = null)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        string? pendingCallback = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                update awface_liveness_journey
                set status = cast('COMPLETED' as journey_status),
                    document_outcome = @outcome,
                    document_type = @document_type,
                    document_source = @document_source,
                    document_layout = @document_layout,
                    document_completed_at = now(),
                    updated_at = now()
                where id = @id
                  and status = cast('AWAITING_DOCUMENT' as journey_status)
                  and document_outcome is null
                returning pending_callback::text
                """;
            command.Parameters.AddWithValue("id", journeyId);
            command.Parameters.AddWithValue("outcome", outcome.ToString());
            command.Parameters.AddWithValue("document_type", (object?)documentType?.ToString() ?? DBNull.Value);
            command.Parameters.AddWithValue("document_source", (object?)source?.ToString() ?? DBNull.Value);
            command.Parameters.AddWithValue("document_layout", (object?)layout?.ToString() ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.CloseAsync();
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            pendingCallback = reader.IsDBNull(0) ? null : reader.GetString(0);
        }

        if (!string.IsNullOrWhiteSpace(pendingCallback) && JsonNode.Parse(pendingCallback) is JsonObject payload)
        {
            var eventId = Guid.NewGuid();
            payload["eventId"] = eventId.ToString();
            payload["documentCaptured"] = outcome == DocumentOutcome.CAPTURED;
            payload["documentOutcome"] = outcome.ToString();
            payload["documentType"] = documentType?.ToString();
            // 1.4.0: CAMERA ou PDF; SINGLE_PAGE quando as duas faces vieram na mesma página (não há verso separado)
            payload["documentSource"] = source?.ToString();
            payload["documentLayout"] = layout?.ToString();
            // 1.3.0: risco médio com a Mesa habilitada no Tenant entra em revisão; o host aguarda journey.review_completed.
            // 1.5.0: o risco alto também (a Mesa pode liberar nova tentativa); sem documento (recusa ou prazo) não entra.
            payload["review"] = await StartReviewIfEligibleAsync(connection, transaction, journeyId, cancellationToken, outcome);

            await using var outboxCommand = connection.CreateCommand();
            outboxCommand.Transaction = transaction;
            outboxCommand.CommandText = """
                insert into awface_callback_outbox (
                    id, journey_id, event_key, payload, status, attempts, next_attempt_at, created_at, updated_at
                )
                values (@id, @journey_id, @event_key, cast(@payload as jsonb), 'PENDING', 0, now(), now(), now())
                on conflict (event_key) do nothing
                """;
            outboxCommand.Parameters.AddWithValue("id", eventId);
            outboxCommand.Parameters.AddWithValue("journey_id", journeyId);
            outboxCommand.Parameters.AddWithValue("event_key", $"document:{journeyId:N}");
            outboxCommand.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, SerializePayload(payload));
            await outboxCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>1.4.0: medidas de qualidade das fotos do documento (frente e verso), para a Mesa.</summary>
    public async Task SetDocumentQualityAsync(Guid journeyId, JsonObject quality, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "update awface_liveness_journey set document_quality = cast(@quality as jsonb) where id = @id";
        command.Parameters.AddWithValue("id", journeyId);
        command.Parameters.AddWithValue("quality", NpgsqlDbType.Jsonb, quality.ToJsonString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>1.4.0: medidas de qualidade gravadas no envio pela câmera (nulo para PDF ou jornadas anteriores).</summary>
    public async Task<string?> GetDocumentQualityAsync(Guid journeyId, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "select document_quality::text from awface_liveness_journey where id = @id";
        command.Parameters.AddWithValue("id", journeyId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    /// <summary>Jornadas com prazo de documento vencido e etapa ainda aberta.</summary>
    public async Task<IReadOnlyList<Guid>> ListExpiredDocumentStepsAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select id
            from awface_liveness_journey
            where document_deadline_at is not null
              and document_outcome is null
              and document_deadline_at < now()
            order by document_deadline_at
            limit @limit
            """;
        command.Parameters.AddWithValue("limit", limit);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
