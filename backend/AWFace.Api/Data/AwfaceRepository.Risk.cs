using System.Text.Json;
using AWFace.Api.Domain;
using Npgsql;
using NpgsqlTypes;

namespace AWFace.Api.Data;

/// <summary>
/// Persistência das variantes de faixas de risco (1.2.0): por Tenant e provedor de biometria.
/// </summary>
public sealed partial class AwfaceRepository
{
    public static readonly IReadOnlyList<string> DefaultRiskVariantNames = ["padrao", "restrito"];

    public async Task<IReadOnlyList<RiskVariant>> ListRiskVariantsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select v.id, v.provider, v.name, v.updated_at, b.score, b.risk_level
            from awface_risk_variant v
            left join awface_risk_band b on b.variant_id = v.id
            where v.tenant_id = @tenant_id
            order by v.provider, v.name, b.score
            """;
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var variants = new List<RiskVariant>();
        RiskVariant? current = null;
        List<RiskBand>? bands = null;

        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetGuid(0);
            if (current is null || current.Id != id)
            {
                bands = [];
                current = new RiskVariant(
                    id,
                    Enum.Parse<BiometricProvider>(reader.GetString(1)),
                    reader.GetString(2),
                    bands,
                    reader.GetFieldValue<DateTimeOffset>(3));
                variants.Add(current);
            }

            if (!reader.IsDBNull(4))
            {
                bands!.Add(new RiskBand(reader.GetInt32(4), Enum.Parse<RiskLevel>(reader.GetString(5))));
            }
        }

        return variants;
    }

    public async Task<RiskVariant?> GetRiskVariantAsync(Guid tenantId, BiometricProvider provider, string name, CancellationToken cancellationToken)
    {
        var variants = await ListRiskVariantsAsync(tenantId, cancellationToken);
        return variants.FirstOrDefault(v => v.Provider == provider && v.Name == name);
    }

    /// <summary>Cria ou substitui as faixas de uma variante (todas de uma vez, numa transação).</summary>
    public async Task<RiskVariant> UpsertRiskVariantAsync(
        Guid tenantId,
        BiometricProvider provider,
        string name,
        IReadOnlyList<RiskBand> bands,
        CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        Guid variantId;
        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                insert into awface_risk_variant (tenant_id, provider, name)
                values (@tenant_id, @provider, @name)
                on conflict (tenant_id, provider, name) do update set updated_at = now()
                returning id
                """;
            upsert.Parameters.AddWithValue("tenant_id", tenantId);
            upsert.Parameters.AddWithValue("provider", provider.ToString());
            upsert.Parameters.AddWithValue("name", name);
            variantId = (Guid)(await upsert.ExecuteScalarAsync(cancellationToken))!;
        }

        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "delete from awface_risk_band where variant_id = @variant_id";
            delete.Parameters.AddWithValue("variant_id", variantId);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var band in bands)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "insert into awface_risk_band (variant_id, score, risk_level) values (@variant_id, @score, @risk_level)";
            insert.Parameters.AddWithValue("variant_id", variantId);
            insert.Parameters.AddWithValue("score", band.Score);
            insert.Parameters.AddWithValue("risk_level", band.Level.ToString());
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return await GetRiskVariantAsync(tenantId, provider, name, cancellationToken)
            ?? throw new InvalidOperationException("Variante de risco gravada, mas não encontrada.");
    }

    public async Task<bool> DeleteRiskVariantAsync(Guid tenantId, BiometricProvider provider, string name, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "delete from awface_risk_variant where tenant_id = @tenant_id and provider = @provider and name = @name";
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("provider", provider.ToString());
        command.Parameters.AddWithValue("name", name);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>Variantes "padrao" e "restrito" da Certiface para um Tenant recém-criado (não sobrescreve as existentes).</summary>
    public async Task EnsureDefaultRiskVariantsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var existing = await ListRiskVariantsAsync(tenantId, cancellationToken);
        foreach (var name in DefaultRiskVariantNames)
        {
            if (existing.Any(v => v.Provider == BiometricProvider.CERTIFACE && v.Name == name))
            {
                continue;
            }

            await UpsertRiskVariantAsync(tenantId, BiometricProvider.CERTIFACE, name, DefaultCertifaceBands(name), cancellationToken);
        }
    }

    /// <summary>
    /// Faixas padrão da Certiface: 100–300 LOW; 0 e 500–700 MEDIUM; 800–1000 HIGH; o 400 é LOW em "padrao" e MEDIUM em "restrito".
    /// </summary>
    public static IReadOnlyList<RiskBand> DefaultCertifaceBands(string variantName) =>
        ProviderCatalog.CertifaceScores.Select(score => new RiskBand(score, score switch
        {
            >= 800 => RiskLevel.HIGH,
            0 => RiskLevel.MEDIUM,
            <= 300 => RiskLevel.LOW,
            400 when variantName == "padrao" => RiskLevel.LOW,
            _ => RiskLevel.MEDIUM
        })).ToList();

    /// <summary>Grava o resultado padronizado da jornada (livenessResult, score e nível de risco).</summary>
    public async Task SetJourneyRiskOutcomeAsync(Guid journeyId, LivenessResult? livenessResult, int? score, RiskLevel? riskLevel, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            update awface_liveness_journey
            set liveness_result = @liveness_result, risk_score = @risk_score, risk_level = @risk_level, updated_at = now()
            where id = @id
            """;
        command.Parameters.AddWithValue("id", journeyId);
        command.Parameters.AddWithValue("liveness_result", (object?)livenessResult?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("risk_score", (object?)score ?? DBNull.Value);
        command.Parameters.AddWithValue("risk_level", (object?)riskLevel?.ToString() ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Faixas copiadas para a jornada no lançamento: a classificação usa a regra vigente quando a jornada foi criada.</summary>
    internal static string SerializeBands(IReadOnlyList<RiskBand> bands)
        => JsonSerializer.Serialize(bands.Select(b => new { score = b.Score, level = b.Level.ToString() }), JsonOptions);

    internal static IReadOnlyList<RiskBand> DeserializeBands(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(item => new RiskBand(item.GetProperty("score").GetInt32(), Enum.Parse<RiskLevel>(item.GetProperty("level").GetString()!)))
            .ToList();
    }
}
