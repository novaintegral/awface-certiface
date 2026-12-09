using System.Runtime.InteropServices;
using AWFace.Api.Domain;
using Docnet.Core;
using Docnet.Core.Models;
using SkiaSharp;

namespace AWFace.Api.Services;

/// <summary>
/// 1.4.0 - Documento enviado em PDF: valida os arquivos e converte cada página em JPEG, para a Mesa e a API do Host
/// continuarem recebendo imagens. Aceita (D3) 1 arquivo de 1 página (as duas faces na mesma página), 1 arquivo de 2
/// páginas (frente e verso) ou 2 arquivos de 1 página.
/// </summary>
public sealed class DocumentPdfConverter
{
    public const int MaxPdfBytes = 5 * 1024 * 1024;
    public const int MaxFiles = 2;

    private const int MaxShortSide = 1414;
    private const int MaxLongSide = 2000;
    private const int JpegQuality = 88;

    /// <summary>O PDFium não é reentrante: uma conversão por vez (também limita a memória).</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ILogger<DocumentPdfConverter> _logger;

    public DocumentPdfConverter(ILogger<DocumentPdfConverter> logger)
    {
        _logger = logger;
    }

    /// <summary>Converte os PDFs; em caso de recusa, <see cref="DocumentPdfResult.Error"/> traz o motivo para o usuário.</summary>
    public async Task<DocumentPdfResult> ConvertAsync(IReadOnlyList<byte[]> files, CancellationToken cancellationToken)
    {
        if (files.Count is < 1 or > MaxFiles)
        {
            return DocumentPdfResult.Fail("Envie 1 ou 2 arquivos PDF.");
        }

        foreach (var file in files)
        {
            if (file.Length > MaxPdfBytes)
            {
                return DocumentPdfResult.Fail("Cada PDF pode ter no máximo 5 MB.");
            }

            if (!IsPdf(file))
            {
                return DocumentPdfResult.Fail("O arquivo enviado não é um PDF válido.");
            }
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            var pages = new List<byte[]>();
            for (var index = 0; index < files.Count; index++)
            {
                var rendered = RenderPages(files[index], files.Count == 1 ? 2 : 1, out var error);
                if (rendered is null)
                {
                    return DocumentPdfResult.Fail(files.Count == 1 ? error! : $"{index + 1}º arquivo: {error}");
                }

                pages.AddRange(rendered);
            }

            return pages.Count == 1
                ? DocumentPdfResult.Ok(pages[0], null, DocumentLayout.SINGLE_PAGE)
                : DocumentPdfResult.Ok(pages[0], pages[1], DocumentLayout.FRONT_BACK);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Assinatura %PDF- nos primeiros bytes (alguns geradores põem bytes antes do cabeçalho).</summary>
    public static bool IsPdf(ReadOnlySpan<byte> bytes)
    {
        var head = bytes[..Math.Min(bytes.Length, 1024)];
        return head.IndexOf("%PDF-"u8) >= 0;
    }

    private List<byte[]>? RenderPages(byte[] pdf, int maxPages, out string? error)
    {
        error = null;
        try
        {
            using var document = DocLib.Instance.GetDocReader(pdf, new PageDimensions(MaxShortSide, MaxLongSide));
            var count = document.GetPageCount();
            if (count < 1)
            {
                error = "O PDF não tem páginas.";
                return null;
            }

            if (count > maxPages)
            {
                error = maxPages == 1
                    ? "Cada arquivo deve ter só 1 página (frente em um arquivo, verso no outro)."
                    : "O PDF deve ter 1 página (frente e verso juntos) ou 2 páginas (frente e verso).";
                return null;
            }

            var pages = new List<byte[]>(count);
            for (var page = 0; page < count; page++)
            {
                using var reader = document.GetPageReader(page);
                var jpeg = ToJpeg(reader.GetImage(), reader.GetPageWidth(), reader.GetPageHeight(), out var blank);
                if (blank)
                {
                    error = count == 1 ? "A página do PDF está em branco." : $"A {page + 1}ª página do PDF está em branco.";
                    return null;
                }

                pages.Add(jpeg);
            }

            return pages;
        }
        catch (Exception exception)
        {
            // Senha, arquivo corrompido ou formato que o PDFium não abre
            _logger.LogWarning(exception, "PDF do documento recusado: não foi possível abrir.");
            error = "Não foi possível abrir o PDF. Envie um PDF sem senha.";
            return null;
        }
    }

    /// <summary>
    /// A página vem do PDFium em BGRA com fundo transparente: compõe sobre branco e codifica em JPEG.
    /// <paramref name="blank"/>: quase todos os pixels brancos (página vazia).
    /// </summary>
    private static byte[] ToJpeg(byte[] bgra, int width, int height, out bool blank)
    {
        using var source = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        Marshal.Copy(bgra, 0, source.GetPixels(), Math.Min(bgra.Length, source.ByteCount));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.White);
        using (var page = SKImage.FromBitmap(source))
        {
            surface.Canvas.DrawImage(page, 0, 0, SKSamplingOptions.Default);
        }

        surface.Canvas.Flush();

        using var image = surface.Snapshot();
        blank = IsBlank(bgra);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return data.ToArray();
    }

    /// <summary>Página vazia: menos de 0,5% dos pixels com tinta (não transparentes e não quase brancos).</summary>
    private static bool IsBlank(byte[] bgra)
    {
        long inked = 0, sampled = 0;
        for (var i = 0; i + 3 < bgra.Length; i += 4 * 7)
        {
            sampled++;
            var alpha = bgra[i + 3];
            if (alpha > 32 && (bgra[i] < 230 || bgra[i + 1] < 230 || bgra[i + 2] < 230))
            {
                inked++;
            }
        }

        return sampled == 0 || inked * 200 < sampled;
    }
}

public sealed record DocumentPdfResult(byte[]? Front, byte[]? Back, DocumentLayout? Layout, string? Error)
{
    public bool Succeeded => Error is null && Front is not null;

    public static DocumentPdfResult Ok(byte[] front, byte[]? back, DocumentLayout layout) => new(front, back, layout, null);

    public static DocumentPdfResult Fail(string error) => new(null, null, null, error);
}
