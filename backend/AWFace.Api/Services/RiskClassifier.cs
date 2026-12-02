using System.Globalization;
using System.Text.Json;
using AWFace.Api.Domain;

namespace AWFace.Api.Services;

/// <summary>Resultado padronizado de uma resposta do provedor (1.2.0).</summary>
public sealed record RiskOutcome(LivenessResult? LivenessResult, int? Score, RiskLevel? RiskLevel)
{
    public static readonly RiskOutcome Empty = new(null, null, null);
}

/// <summary>
/// Traduz a resposta do provedor para o resultado padronizado: <see cref="LivenessResult"/> pelo código e
/// <see cref="RiskLevel"/> pelo score do bureau de faces, usando as faixas copiadas para a jornada no lançamento.
/// Sem variante na jornada (o Tenant não pediu classificação), o nível de risco fica nulo.
/// </summary>
public static class RiskClassifier
{
    public static RiskOutcome Evaluate(JourneySession journey, JsonElement providerResult, double codId)
    {
        var livenessResult = ProviderCatalog.ToLivenessResult(journey.Provider, codId);
        if (livenessResult != LivenessResult.PASSED)
        {
            return new RiskOutcome(livenessResult, null, null);
        }

        var score = ExtractBureauScore(providerResult);
        RiskLevel? riskLevel = null;
        if (score is not null && journey.RiskBands is { Count: > 0 } bands)
        {
            riskLevel = bands.FirstOrDefault(b => b.Score == score.Value)?.Level;
        }

        return new RiskOutcome(livenessResult, score, riskLevel);
    }

    /// <summary>Score do bureau de faces da Certiface: <c>certifaceID.score</c> (número ou texto).</summary>
    public static int? ExtractBureauScore(JsonElement providerResult)
    {
        if (providerResult.ValueKind != JsonValueKind.Object
            || !TryGetPropertyIgnoreCase(providerResult, "certifaceID", out var certifaceId)
            || certifaceId.ValueKind != JsonValueKind.Object
            || !TryGetPropertyIgnoreCase(certifaceId, "score", out var score))
        {
            return null;
        }

        return score.ValueKind switch
        {
            JsonValueKind.Number when score.TryGetDouble(out var value) => (int)Math.Round(value),
            JsonValueKind.String when double.TryParse(score.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => (int)Math.Round(value),
            _ => null
        };
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
