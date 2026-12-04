using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using UglyToad.PdfPig.Rendering.Skia;
using UglyToad.PdfPig.Tokens;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using ParsingOptions = UglyToad.PdfPig.ParsingOptions;

namespace Paperline;

internal sealed class PdfVectorRenderer(PdfFile file) : IDisposable
{
    private PigDocument? _document;
    private bool _canOpen = true;

    internal VectorPage? ReadPage(int index, CancellationToken cancellation)
    {
        if (!_canOpen) return null;
        cancellation.ThrowIfCancellationRequested();
        try
        {
            if (file.HasForms && PdfDocument.Read(file, document => document.NeedsFormRendering(index))) return null;
            if (_document is null)
            {
                _document = PigDocument.Open(file.Bytes, new ParsingOptions
                {
                    UseLenientParsing = true,
                    Password = file.Password ?? string.Empty,
                    FilterProvider = SkiaRenderingParsingOptions.Instance.FilterProvider
                });
                // PdfPig's vector renderer does not apply the visibility settings of PDF layers.
                if (_document.NumberOfPages != file.Info.PageCount
                    || _document.Structure.Catalog.CatalogDictionary.ContainsKey(NameToken.Create("OCProperties")))
                {
                    _canOpen = false;
                    return null;
                }
                _document.AddSkiaPageFactory();
            }

            var size = _document.GetPageSize(index + 1);
            var expected = file.PageSizes[index];
            if (Math.Abs(size.Width - expected.Width) > 0.1 || Math.Abs(size.Height - expected.Height) > 0.1)
                return null;

            var picture = _document.GetPageAsSKPicture(index + 1, cancellation);
            return new VectorPage(picture, expected);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (_document is null) _canOpen = false;
            Debug.WriteLine($"PDF vector rendering failed for page {index + 1}: {exception.Message}");
            return null;
        }
    }

    public void Dispose() => _document?.Dispose();
}

internal sealed class VectorPage(SKPicture picture, PageSize size) : IDisposable
{
    private readonly object _gate = new();
    private SKPicture? _picture = picture;

    internal void Draw(SKCanvas canvas, Rect bounds)
    {
        // The compositor can draw while the UI thread recycles a page.
        lock (_gate)
        {
            if (_picture is not { } current) return;
            var save = canvas.Save();
            try
            {
                canvas.ClipRect(new SKRect((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom));
                canvas.Translate((float)bounds.X, (float)bounds.Y);
                canvas.Scale((float)(bounds.Width / size.Width), (float)(bounds.Height / size.Height));
                canvas.DrawPicture(current);
            }
            finally { canvas.RestoreToCount(save); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _picture?.Dispose();
            _picture = null;
        }
    }
}

internal sealed class VectorPageDraw(VectorPage page, Rect bounds) : ICustomDrawOperation
{
    private VectorPage Page { get; } = page;
    public Rect Bounds { get; } = bounds;
    public bool HitTest(Point point) => Bounds.Contains(point);

    public bool Equals(ICustomDrawOperation? other) =>
        other is VectorPageDraw draw && ReferenceEquals(Page, draw.Page) && Bounds == draw.Bounds;

    public void Render(ImmediateDrawingContext context)
    {
        if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature) return;
        using var lease = feature.Lease();
        Page.Draw(lease.SkCanvas, Bounds);
    }

    public void Dispose() { }
}
