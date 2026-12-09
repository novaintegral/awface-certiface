using AWFace.Api.Configuration;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace AWFace.Api.Services;

/// <summary>
/// 1.4.0 - Verificação da foto do documento no servidor (a tela faz a mesma conta antes de enviar): resolução, luz,
/// contraste, reflexo e nitidez. A imagem é convertida para tons de cinza e reduzida a <see cref="AnalysisWidth"/> px de
/// largura pela média de área (a tela faz a mesma redução, para os números baterem); nitidez é a menor variância das
/// segundas derivadas em x e em y (pega foco ruim e tremido).
/// </summary>
public sealed class DocumentQualityAnalyzer
{
    public const int AnalysisWidth = 320;

    private readonly DocumentQualityOptions _options;

    public DocumentQualityAnalyzer(IOptions<AwfaceOptions> options)
    {
        _options = options.Value.DocumentQuality;
    }

    public bool Enabled => _options.Enabled;

    public DocumentQualityReport Analyze(byte[] image)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image));
        using var bitmap = codec is null
            ? null
            : SKBitmap.Decode(codec, codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Unpremul));
        if (bitmap is null)
        {
            return new DocumentQualityReport(0, 0, 0, 0, 0, 0, ["UNREADABLE"]);
        }

        var full = new float[bitmap.Width * bitmap.Height];
        var pixels = bitmap.GetPixelSpan();
        for (int i = 0, p = 0; i < full.Length; i++, p += 4)
        {
            full[i] = (float)(0.299 * pixels[p] + 0.587 * pixels[p + 1] + 0.114 * pixels[p + 2]);
        }

        var (gray, width, height) = AreaDownscale(full, bitmap.Width, bitmap.Height, AnalysisWidth);

        double sum = 0, sumSq = 0, glare = 0;
        foreach (var value in gray)
        {
            sum += value;
            sumSq += value * value;
            if (value >= 250)
            {
                glare++;
            }
        }

        double sx = 0, sxSq = 0, sy = 0, sySq = 0;
        long n = 0;
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var i = y * width + x;
                var center = 2 * gray[i];
                double dxx = gray[i - 1] + gray[i + 1] - center;
                double dyy = gray[i - width] + gray[i + width] - center;
                sx += dxx;
                sxSq += dxx * dxx;
                sy += dyy;
                sySq += dyy * dyy;
                n++;
            }
        }

        var count = gray.Length;
        var mean = sum / count;
        var contrast = Math.Sqrt(Math.Max(0, sumSq / count - mean * mean));
        double Variance(double total, double totalSq) => n == 0 ? 0 : totalSq / n - Math.Pow(total / n, 2);
        var sharpness = Math.Min(Variance(sx, sxSq), Variance(sy, sySq));

        var reasons = new List<string>();
        var longSide = Math.Max(bitmap.Width, bitmap.Height);
        var shortSide = Math.Min(bitmap.Width, bitmap.Height);
        if (longSide < _options.MinLongSide || shortSide < _options.MinShortSide)
        {
            reasons.Add("LOW_RESOLUTION");
        }

        if (mean < _options.MinBrightness)
        {
            reasons.Add("DARK");
        }
        else if (mean > _options.MaxBrightness)
        {
            reasons.Add("OVEREXPOSED");
        }

        if (glare / count > _options.MaxGlare)
        {
            reasons.Add("GLARE");
        }

        if (contrast < _options.MinContrast)
        {
            reasons.Add("LOW_CONTRAST");
        }

        if (sharpness < _options.MinSharpness)
        {
            reasons.Add("BLURRY");
        }

        return new DocumentQualityReport(
            bitmap.Width,
            bitmap.Height,
            Math.Round(mean, 1),
            Math.Round(contrast, 1),
            Math.Round(glare / count, 4),
            Math.Round(sharpness, 1),
            reasons);
    }

    /// <summary>Redução pela média de área (cada pixel novo é a média do bloco de origem que ele cobre).</summary>
    internal static (float[] Gray, int Width, int Height) AreaDownscale(float[] source, int sourceWidth, int sourceHeight, int targetWidth)
    {
        var width = Math.Min(targetWidth, sourceWidth);
        var height = Math.Max(1, (int)Math.Round(sourceHeight * (width / (double)sourceWidth)));
        var result = new float[width * height];
        var factorX = sourceWidth / (double)width;
        var factorY = sourceHeight / (double)height;
        for (var y = 0; y < height; y++)
        {
            var y0 = (int)(y * factorY);
            var y1 = Math.Max(y0 + 1, Math.Min(sourceHeight, (int)((y + 1) * factorY)));
            for (var x = 0; x < width; x++)
            {
                var x0 = (int)(x * factorX);
                var x1 = Math.Max(x0 + 1, Math.Min(sourceWidth, (int)((x + 1) * factorX)));
                double total = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    var row = sy * sourceWidth;
                    for (var sx = x0; sx < x1; sx++)
                    {
                        total += source[row + sx];
                    }
                }

                result[y * width + x] = (float)(total / ((y1 - y0) * (x1 - x0)));
            }
        }

        return (result, width, height);
    }

    /// <summary>Mensagem para o usuário pelo primeiro motivo de recusa.</summary>
    public static string MessageFor(string reason) => reason switch
    {
        "LOW_RESOLUTION" => "A foto ficou pequena demais. Aproxime o documento e fotografe novamente.",
        "DARK" => "A foto ficou escura. Procure um local mais iluminado e fotografe novamente.",
        "OVEREXPOSED" => "A foto ficou clara demais. Afaste-se da luz direta e fotografe novamente.",
        "GLARE" => "Há reflexo no documento. Incline um pouco o celular, desligue o flash e fotografe novamente.",
        "LOW_CONTRAST" => "O documento não ficou legível. Coloque-o sobre uma superfície escura e lisa e fotografe novamente.",
        "BLURRY" => "A foto ficou sem foco. Segure firme e fotografe novamente.",
        _ => "Não foi possível ler a foto. Fotografe novamente."
    };
}

/// <summary>Medidas da foto do documento (gravadas na jornada para a Mesa) e motivos de recusa.</summary>
public sealed record DocumentQualityReport(
    int Width,
    int Height,
    double Brightness,
    double Contrast,
    double Glare,
    double Sharpness,
    IReadOnlyList<string> Reasons)
{
    public bool Accepted => Reasons.Count == 0;
}
