using RapidOcrNet;
using SkiaSharp;

namespace Paperline;

internal sealed record OcrLine(string Text, PagePoint TopLeft, PagePoint BottomLeft, PagePoint BottomRight);
internal sealed record OcrPage(int Index, IReadOnlyList<OcrLine> Lines);

internal static class PdfOcr
{
    private static readonly string[] ModelFiles =
    [
        "ch_PP-OCRv5_mobile_det.onnx",
        "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx",
        "latin_PP-OCRv5_rec_mobile_infer.onnx",
        "ppocrv5_latin_dict.txt"
    ];

    internal static IReadOnlyList<OcrPage> Scan(PdfFile file, int firstPage, int pageCount,
        IProgress<int> progress, CancellationToken cancellation)
    {
        var result = new List<OcrPage>();
        var folder = Path.Combine(Path.GetTempPath(), $"Paperline-OCR-{Guid.NewGuid():N}");
        try
        {
            using var pages = new PdfDocument.ReadSession(file);
            using var engine = new RapidOcr();
            var initialized = false;
            for (var index = firstPage; index < firstPage + pageCount; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var image = pages.Read(document => document.OcrImage(index));
                if (image is not null)
                {
                    if (!initialized)
                    {
                        Initialize(engine, folder, cancellation);
                        initialized = true;
                    }
                    var lines = Recognize(engine, image, cancellation);
                    if (lines.Count > 0) result.Add(new OcrPage(index, lines));
                }
                progress.Report(index - firstPage + 1);
            }
            cancellation.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            foreach (var name in ModelFiles) PortableExecutable.TryDelete(Path.Combine(folder, name));
            try { if (Directory.Exists(folder)) Directory.Delete(folder); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Initialize(RapidOcr engine, string folder, CancellationToken cancellation)
    {
        Directory.CreateDirectory(folder);
        foreach (var name in ModelFiles)
        {
            cancellation.ThrowIfCancellationRequested();
            using var model = typeof(PdfOcr).Assembly.GetManifestResourceStream($"Paperline.OcrModels.{name}")!;
            using var output = File.Create(Path.Combine(folder, name));
            model.CopyTo(output);
        }
        var paths = ModelFiles.Select(name => Path.Combine(folder, name)).ToArray();
        engine.InitModels(paths[0], paths[1], paths[2], paths[3], Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
    }

    private static unsafe List<OcrLine> Recognize(RapidOcr engine, PageImage image, CancellationToken cancellation)
    {
        var lines = new List<OcrLine>();
        var info = new SKImageInfo(image.PixelWidth, image.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        fixed (byte* pixels = image.Pixels)
        {
            using var bitmap = new SKBitmap();
            if (!bitmap.InstallPixels(info, (nint)pixels, image.PixelWidth * 4))
                throw new PdfException(Localization.Translate("PageRenderFailed"));
            var recognized = engine.Detect(bitmap, RapidOcrOptions.Default with { MaxSideLen = 2048 }, cancellation);
            foreach (var block in recognized.TextBlocks)
            {
                var value = block.Text.Trim().Replace('\0', ' ');
                var box = block.BoxPoints;
                if (string.IsNullOrWhiteSpace(value) || box.Length < 4) continue;
                PagePoint PointAt(int corner) => new(
                    Math.Clamp((double)box[corner].X / image.PixelWidth, 0, 1),
                    Math.Clamp((double)box[corner].Y / image.PixelHeight, 0, 1));
                lines.Add(new OcrLine(value, PointAt(0), PointAt(3), PointAt(2)));
            }
        }
        return lines;
    }
}
