namespace AWFace.Api.Domain;

/// <summary>Provedor de biometria facial. Cada provedor tem seu catálogo de scores e códigos (ver <see cref="ProviderCatalog"/>).</summary>
public enum BiometricProvider
{
    CERTIFACE
}

/// <summary>Nível de risco padronizado, igual para qualquer provedor.</summary>
public enum RiskLevel
{
    LOW,
    MEDIUM,
    HIGH
}

/// <summary>Resultado padronizado da prova de vida, igual para qualquer provedor.</summary>
public enum LivenessResult
{
    PASSED,
    FAILED,
    SPOOF_SUSPECTED
}

/// <summary>Um score do provedor e o nível de risco que ele representa numa variante.</summary>
public sealed record RiskBand(int Score, RiskLevel Level);

/// <summary>
/// Variante de faixas de risco de um Tenant para um provedor (ex.: "padrao", "restrito").
/// Cada score do catálogo do provedor aparece exatamente uma vez.
/// </summary>
public sealed record RiskVariant(
    Guid Id,
    BiometricProvider Provider,
    string Name,
    IReadOnlyList<RiskBand> Bands,
    DateTimeOffset UpdatedAt
)
{
    public RiskLevel? Classify(int score) => Bands.FirstOrDefault(b => b.Score == score)?.Level;
}

/// <summary>
/// O que cada provedor devolve: scores possíveis e como os códigos viram <see cref="LivenessResult"/>.
/// Usado para validar a cobertura das variantes e para padronizar o resultado.
/// </summary>
public static class ProviderCatalog
{
    /// <summary>Certiface: scores exatos do bureau de faces, de 0 a 1000 de 100 em 100.</summary>
    public static readonly IReadOnlyList<int> CertifaceScores = Enumerable.Range(0, 11).Select(i => i * 100).ToArray();

    public static IReadOnlyList<int> Scores(BiometricProvider provider) => provider switch
    {
        BiometricProvider.CERTIFACE => CertifaceScores,
        _ => []
    };

    /// <summary>Certiface: 200 e 1.0 → PASSED; 300.1 → FAILED; 300.2 → SPOOF_SUSPECTED; demais → nulo (desconhecido).</summary>
    public static LivenessResult? ToLivenessResult(BiometricProvider provider, double codId) => provider switch
    {
        BiometricProvider.CERTIFACE => codId switch
        {
            200d or 1.0d => LivenessResult.PASSED,
            300.1d => LivenessResult.FAILED,
            300.2d => LivenessResult.SPOOF_SUSPECTED,
            _ => null
        },
        _ => null
    };

    public static bool TryParseProvider(string? value, out BiometricProvider provider)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            provider = BiometricProvider.CERTIFACE;
            return true;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out provider) && Enum.IsDefined(provider);
    }

    /// <summary>Problemas de cobertura da variante: scores faltando, repetidos ou fora do catálogo. Vazio = completa.</summary>
    public static IReadOnlyList<string> ValidateCoverage(BiometricProvider provider, IReadOnlyList<RiskBand> bands)
    {
        var problems = new List<string>();
        var catalog = Scores(provider).ToHashSet();

        var repeated = bands.GroupBy(b => b.Score).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(s => s).ToList();
        if (repeated.Count > 0)
        {
            problems.Add($"Scores repetidos: {string.Join(", ", repeated)}.");
        }

        var unknown = bands.Select(b => b.Score).Where(s => !catalog.Contains(s)).Distinct().OrderBy(s => s).ToList();
        if (unknown.Count > 0)
        {
            problems.Add($"Scores fora do catálogo do provedor {provider}: {string.Join(", ", unknown)}.");
        }

        var missing = catalog.Where(s => bands.All(b => b.Score != s)).OrderBy(s => s).ToList();
        if (missing.Count > 0)
        {
            problems.Add($"Scores sem faixa: {string.Join(", ", missing)}.");
        }

        return problems;
    }

    /// <summary>Nomes de variante: letras minúsculas, números, hífen e sublinhado; até 40 caracteres.</summary>
    public static bool IsValidVariantName(string? name)
        => !string.IsNullOrWhiteSpace(name) && name.Length <= 40 && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');
}
