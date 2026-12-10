using System.Text.Json.Nodes;
using AWFace.Api.Domain;
using Npgsql;
using NpgsqlTypes;

namespace AWFace.Api.Data;

/// <summary>
/// Mesa de Verificação (1.3.0): fila de revisão por Tenant, veredito, reabertura pelo host, auditoria de acesso às
/// evidências, indicadores e usuários com papel e Tenants atribuídos.
/// </summary>
public sealed partial class AwfaceRepository
{
    // ---------------------------------------------------------------- Fila e rodadas de revisão

    /// <summary>
    /// Abre a primeira rodada de revisão dentro da transação que encerra a jornada. Devolve o bloco "review" do webhook
    /// de conclusão: status PENDING quando o Tenant tem a Mesa habilitada e a prova de vida foi aprovada com risco médio
    /// (purpose RELEASE: liberar a assinatura) ou alto (1.5.0, purpose UNBLOCK: o host bloqueia e a Mesa pode liberar
    /// uma nova tentativa). Sem revisão quando o documento não foi enviado — recusa do titular ou prazo vencido: a prova de
    /// vida foi interrompida.
    /// </summary>
    internal static async Task<JsonObject?> StartReviewIfEligibleAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid journeyId,
        CancellationToken cancellationToken,
        DocumentOutcome? documentOutcome = null)
    {
        if (documentOutcome is DocumentOutcome.DECLINED or DocumentOutcome.TIMEOUT)
        {
            return null;
        }

        Guid tenantId;
        bool actionRequired;
        string riskLevel;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                update awface_liveness_journey j
                set review_status = 'PENDING',
                    review_round = 1,
                    review_started_at = now(),
                    review_decided_at = null,
                    updated_at = now()
                from awface_tenant t
                where j.id = @id
                  and t.id = j.tenant_id
                  and t.review_enabled
                  and j.review_status is null
                  and j.liveness_result = 'PASSED'
                  and j.risk_level in ('MEDIUM', 'HIGH')
                returning j.tenant_id, j.review_action_required, j.risk_level
                """;
            command.Parameters.AddWithValue("id", journeyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            tenantId = reader.GetGuid(0);
            actionRequired = reader.GetBoolean(1);
            riskLevel = reader.GetString(2);
        }

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                insert into awface_journey_review (journey_id, tenant_id, round, started_at)
                values (@journey_id, @tenant_id, 1, now())
                on conflict (journey_id, round) do nothing
                """;
            insert.Parameters.AddWithValue("journey_id", journeyId);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        return new JsonObject
        {
            ["status"] = ReviewStatus.PENDING.ToString(),
            ["round"] = 1,
            // Alto risco: a Mesa não escolhe ação de liberação; ela decide se libera uma nova tentativa
            ["actionRequired"] = actionRequired && riskLevel == nameof(RiskLevel.MEDIUM),
            ["purpose"] = riskLevel == nameof(RiskLevel.HIGH) ? ReviewPurpose.UNBLOCK : ReviewPurpose.RELEASE
        };
    }

    /// <summary>Jornadas aguardando a Mesa no escopo de quem consulta, mais antigas primeiro.</summary>
    public async Task<IReadOnlyList<ReviewQueueItem>> ListPendingReviewsAsync(
        ReviewScope scope,
        Guid? tenantId,
        DateTimeOffset? since,
        int limit,
        CancellationToken cancellationToken,
        string? cpf = null)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select r.journey_id, r.tenant_id, t.name, j.external_client_id, r.round, r.started_at,
                   j.risk_level, j.risk_score, coalesce(j.document_outcome = 'CAPTURED', false), j.review_action_required,
                   j.full_name_ciphertext, j.cpf_ciphertext
            from awface_journey_review r
            join awface_liveness_journey j on j.id = r.journey_id and j.review_round = r.round
            join awface_tenant t on t.id = r.tenant_id
            where r.decided_at is null
              and j.review_status = 'PENDING'
              and (@all_tenants or r.tenant_id = any(@tenant_ids))
              and (@tenant_id is null or r.tenant_id = @tenant_id)
              and (@since is null or r.started_at >= @since)
              and (@cpf_hash is null or j.cpf_hash = @cpf_hash)
            order by r.started_at
            limit @limit
            """;
        AddScopeParameters(command, scope);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = (object?)tenantId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("since", NpgsqlDbType.TimestampTz) { Value = (object?)since ?? DBNull.Value });
        command.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 500));
        // Busca por CPF pelo hash (o CPF fica cifrado no banco): só CPF completo, sem busca parcial.
        command.Parameters.Add(new NpgsqlParameter("cpf_hash", NpgsqlDbType.Text) { Value = cpf is null ? DBNull.Value : _protector.Hash(cpf) });

        var items = new List<ReviewQueueItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new ReviewQueueItem(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : Enum.Parse<RiskLevel>(reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetBoolean(8),
                reader.GetBoolean(9),
                reader.IsDBNull(10) ? null : _protector.Unprotect(reader.GetString(10)),
                reader.IsDBNull(11) ? null : FormatCpf(_protector.Unprotect(reader.GetString(11)))));
        }

        return items;
    }

    /// <summary>CPF completo formatado para a fila (123.456.789-01).</summary>
    private static string? FormatCpf(string? cpf)
    {
        var digits = new string((cpf ?? string.Empty).Where(char.IsDigit).ToArray());
        return digits.Length == 11 ? $"{digits[..3]}.{digits.Substring(3, 3)}.{digits.Substring(6, 3)}-{digits[9..]}" : cpf;
    }

    /// <summary>Rodadas de revisão da jornada, da primeira à atual.</summary>
    public async Task<IReadOnlyList<JourneyReviewRound>> ListReviewRoundsAsync(Guid journeyId, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select round, started_at, reopen_reason, verdict, action, analyst_name, analyst_origin, justification, decided_at
            from awface_journey_review
            where journey_id = @journey_id
            order by round
            """;
        command.Parameters.AddWithValue("journey_id", journeyId);
        var rounds = new List<JourneyReviewRound>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rounds.Add(new JourneyReviewRound(
                reader.GetInt32(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : Enum.Parse<ReviewVerdict>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : Enum.Parse<ReviewAction>(reader.GetString(4)),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : Enum.Parse<ReviewOrigin>(reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return rounds;
    }

    /// <summary>
    /// Registra o veredito da rodada atual e enfileira o webhook journey.review_completed na mesma transação.
    /// Só o primeiro veredito da rodada vale; os demais devolvem <c>false</c> (conflito).
    /// </summary>
    public async Task<bool> DecideReviewAsync(
        Guid journeyId,
        int round,
        ReviewVerdict verdict,
        ReviewAction? action,
        string analystName,
        Guid? analystUserId,
        ReviewOrigin origin,
        string? justification,
        DateTimeOffset decidedAt,
        Guid eventId,
        JsonObject payload,
        CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                update awface_journey_review
                set verdict = @verdict,
                    action = @action,
                    analyst_name = @analyst_name,
                    analyst_user_id = @analyst_user_id,
                    analyst_origin = @analyst_origin,
                    justification = @justification,
                    decided_at = @decided_at
                where journey_id = @journey_id
                  and round = @round
                  and decided_at is null
                """;
            command.Parameters.AddWithValue("journey_id", journeyId);
            command.Parameters.AddWithValue("round", round);
            command.Parameters.AddWithValue("verdict", verdict.ToString());
            command.Parameters.AddWithValue("action", (object?)action?.ToString() ?? DBNull.Value);
            command.Parameters.AddWithValue("analyst_name", analystName);
            command.Parameters.Add(new NpgsqlParameter("analyst_user_id", NpgsqlDbType.Uuid) { Value = (object?)analystUserId ?? DBNull.Value });
            command.Parameters.AddWithValue("analyst_origin", origin.ToString());
            command.Parameters.AddWithValue("justification", (object?)justification ?? DBNull.Value);
            command.Parameters.AddWithValue("decided_at", decidedAt);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        await using (var journey = connection.CreateCommand())
        {
            journey.Transaction = transaction;
            journey.CommandText = """
                update awface_liveness_journey
                set review_status = @verdict,
                    review_decided_at = @decided_at,
                    updated_at = now()
                where id = @journey_id
                  and review_round = @round
                  and review_status = 'PENDING'
                """;
            journey.Parameters.AddWithValue("journey_id", journeyId);
            journey.Parameters.AddWithValue("round", round);
            journey.Parameters.AddWithValue("verdict", verdict.ToString());
            journey.Parameters.AddWithValue("decided_at", decidedAt);
            if (await journey.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        payload["eventId"] = eventId.ToString();
        await using (var outbox = connection.CreateCommand())
        {
            outbox.Transaction = transaction;
            outbox.CommandText = """
                insert into awface_callback_outbox (
                    id, journey_id, event_key, payload, status, attempts, next_attempt_at, created_at, updated_at
                )
                values (@id, @journey_id, @event_key, cast(@payload as jsonb), 'PENDING', 0, now(), now(), now())
                on conflict (event_key) do nothing
                """;
            outbox.Parameters.AddWithValue("id", eventId);
            outbox.Parameters.AddWithValue("journey_id", journeyId);
            outbox.Parameters.AddWithValue("event_key", $"review:{journeyId:N}:{round}");
            outbox.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, SerializePayload(payload));
            await outbox.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Reabre a revisão aprovada a pedido do host (ex.: prazo de assinatura vencido): nova rodada PENDING com as mesmas
    /// evidências. Devolve a nova rodada, ou nulo quando a jornada não está aprovada pela Mesa.
    /// </summary>
    public async Task<int?> ReopenReviewAsync(Guid journeyId, string? reason, int? approvedRound, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        int round;
        Guid tenantId;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                update awface_liveness_journey
                set review_status = 'PENDING',
                    review_round = review_round + 1,
                    review_started_at = now(),
                    review_decided_at = null,
                    updated_at = now()
                where id = @id
                  and review_status = 'APPROVED'
                  and (@round is null or review_round = @round)
                returning review_round, tenant_id
                """;
            command.Parameters.AddWithValue("id", journeyId);
            command.Parameters.AddWithValue("round", NpgsqlDbType.Integer, (object?)approvedRound ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                await reader.CloseAsync();
                await transaction.RollbackAsync(cancellationToken);
                return null;
            }

            round = reader.GetInt32(0);
            tenantId = reader.GetGuid(1);
        }

        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                insert into awface_journey_review (journey_id, tenant_id, round, started_at, reopen_reason)
                values (@journey_id, @tenant_id, @round, now(), @reason)
                """;
            insert.Parameters.AddWithValue("journey_id", journeyId);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("round", round);
            insert.Parameters.AddWithValue("reason", (object?)reason ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return round;
    }

    /// <summary>Auditoria de acesso às evidências (face e documento) pela Mesa.</summary>
    public async Task LogReviewAccessAsync(Guid journeyId, Guid tenantId, ReviewScope scope, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into awface_review_access_log (journey_id, tenant_id, accessor, accessor_origin, accessed_at)
            values (@journey_id, @tenant_id, @accessor, @origin, now())
            """;
        command.Parameters.AddWithValue("journey_id", journeyId);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("accessor", scope.Accessor);
        command.Parameters.AddWithValue("origin", scope.Origin.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- Indicadores

    /// <summary>Pendências atuais e decisões do período por Tenant, no escopo de quem consulta.</summary>
    public async Task<IReadOnlyList<ReviewIndicators>> GetReviewIndicatorsAsync(
        ReviewScope scope,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select t.id, t.name,
                   count(*) filter (where r.decided_at is null),
                   count(*) filter (where r.verdict = 'APPROVED' and r.decided_at between @from and @to),
                   count(*) filter (where r.verdict = 'REJECTED' and r.decided_at between @from and @to),
                   avg(extract(epoch from (r.decided_at - r.started_at)) / 60.0)
                       filter (where r.decided_at between @from and @to)
            from awface_journey_review r
            join awface_tenant t on t.id = r.tenant_id
            where (@all_tenants or r.tenant_id = any(@tenant_ids))
            group by t.id, t.name
            order by t.name
            """;
        AddScopeParameters(command, scope);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        var items = new List<ReviewIndicators>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new ReviewIndicators(
                reader.GetGuid(0),
                reader.GetString(1),
                (int)reader.GetInt64(2),
                (int)reader.GetInt64(3),
                (int)reader.GetInt64(4),
                reader.IsDBNull(5) ? null : Math.Round(Convert.ToDouble(reader.GetValue(5)), 1)));
        }

        return items;
    }

    /// <summary>Decisões do período por analista, no escopo de quem consulta.</summary>
    public async Task<IReadOnlyList<ReviewAnalystIndicators>> GetReviewAnalystIndicatorsAsync(
        ReviewScope scope,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select r.analyst_name,
                   count(*) filter (where r.verdict = 'APPROVED'),
                   count(*) filter (where r.verdict = 'REJECTED'),
                   avg(extract(epoch from (r.decided_at - r.started_at)) / 60.0)
            from awface_journey_review r
            where r.decided_at between @from and @to
              and r.analyst_name is not null
              and (@all_tenants or r.tenant_id = any(@tenant_ids))
            group by r.analyst_name
            order by r.analyst_name
            """;
        AddScopeParameters(command, scope);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        var items = new List<ReviewAnalystIndicators>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new ReviewAnalystIndicators(
                reader.GetString(0),
                (int)reader.GetInt64(1),
                (int)reader.GetInt64(2),
                reader.IsDBNull(3) ? null : Math.Round(Convert.ToDouble(reader.GetValue(3)), 1)));
        }

        return items;
    }

    private static void AddScopeParameters(NpgsqlCommand command, ReviewScope scope)
    {
        command.Parameters.AddWithValue("all_tenants", scope.AllTenants);
        command.Parameters.Add(new NpgsqlParameter("tenant_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = scope.TenantIds.ToArray() });
    }

    // ---------------------------------------------------------------- Usuários (papel e Tenants)

    public async Task<IReadOnlyList<AdminUser>> ListAdminsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        var users = new List<AdminUser>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                select id, email, password_hash, active, role, display_name
                from awface_admin_user
                order by lower(email)
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                users.Add(ReadAdmin(reader));
            }
        }

        for (var i = 0; i < users.Count; i++)
        {
            users[i] = users[i] with { TenantIds = await ListAdminTenantsAsync(connection, users[i].Id, cancellationToken) };
        }

        return users;
    }

    public async Task<AdminUser?> GetAdminByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        AdminUser? user;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                select id, email, password_hash, active, role, display_name
                from awface_admin_user
                where id = @id
                """;
            command.Parameters.AddWithValue("id", id);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            user = await reader.ReadAsync(cancellationToken) ? ReadAdmin(reader) : null;
        }

        return user is null ? null : user with { TenantIds = await ListAdminTenantsAsync(connection, user.Id, cancellationToken) };
    }

    /// <summary>Cria ou atualiza o usuário; <paramref name="passwordHash"/> nulo mantém a senha atual.</summary>
    public async Task<AdminUser> UpsertAdminAsync(
        Guid? id,
        string email,
        string? displayName,
        AdminRole role,
        bool active,
        string? passwordHash,
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = id ?? Guid.NewGuid();

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = id is null
                ? """
                  insert into awface_admin_user (id, email, password_hash, active, role, display_name, created_at, updated_at)
                  values (@id, @email, @password_hash, @active, @role, @display_name, now(), now())
                  """
                : """
                  update awface_admin_user
                  set email = @email,
                      password_hash = coalesce(@password_hash, password_hash),
                      active = @active,
                      role = @role,
                      display_name = @display_name,
                      updated_at = now()
                  where id = @id
                  """;
            command.Parameters.AddWithValue("id", userId);
            command.Parameters.AddWithValue("email", email.Trim().ToLowerInvariant());
            command.Parameters.Add(new NpgsqlParameter("password_hash", NpgsqlDbType.Text) { Value = (object?)passwordHash ?? DBNull.Value });
            command.Parameters.AddWithValue("active", active);
            command.Parameters.AddWithValue("role", role.ToString());
            command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Varchar) { Value = (object?)displayName ?? DBNull.Value });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "delete from awface_admin_user_tenant where user_id = @user_id";
            delete.Parameters.AddWithValue("user_id", userId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var tenantId in role == AdminRole.ADMIN ? Enumerable.Empty<Guid>() : tenantIds.Distinct())
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "insert into awface_admin_user_tenant (user_id, tenant_id) values (@user_id, @tenant_id)";
            insert.Parameters.AddWithValue("user_id", userId);
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return await GetAdminByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("Usuário salvo, mas não encontrado.");
    }

    /// <summary>Quantos administradores ativos existem, sem contar <paramref name="exceptId"/>.</summary>
    public async Task<int> CountActiveAdminsAsync(Guid? exceptId, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*) from awface_admin_user
            where active and role = 'ADMIN' and (@except_id is null or id <> @except_id)
            """;
        command.Parameters.Add(new NpgsqlParameter("except_id", NpgsqlDbType.Uuid) { Value = (object?)exceptId ?? DBNull.Value });
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static AdminUser ReadAdmin(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3))
        {
            Role = Enum.Parse<AdminRole>(reader.GetString(4)),
            DisplayName = reader.IsDBNull(5) ? null : reader.GetString(5)
        };

    private static async Task<IReadOnlyList<Guid>> ListAdminTenantsAsync(NpgsqlConnection connection, Guid userId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select tenant_id from awface_admin_user_tenant where user_id = @user_id";
        command.Parameters.AddWithValue("user_id", userId);
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
