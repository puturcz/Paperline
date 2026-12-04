using Avalonia;

namespace Paperline;

public sealed partial class MainWindow
{
    private const int PreviewSize = 1024;
    private const int RenderPadding = 256;
    private bool _renderingPages;
    private VisiblePage? _renderingPage;
    private CancellationTokenSource? _renderCancellation;

    private readonly record struct RasterRegion(PixelSize PageSize, PixelRect Area)
    {
        internal PageBox OnPage => new((double)Area.X / PageSize.Width, (double)Area.Y / PageSize.Height,
            (double)Area.Right / PageSize.Width, (double)Area.Bottom / PageSize.Height);
    }

    private sealed record RenderWork(VisiblePage Page, RasterRegion? Region);

    private RenderWork? NextRenderWork()
    {
        var offset = DocumentScroll.Offset;
        var viewport = new Rect(new Point(offset.X, offset.Y), DocumentScroll.Viewport);
        RenderWork? closest = null;
        var minDistance = double.PositiveInfinity;
        foreach (var page in _visiblePages.Values)
        {
            var bounds = _pageBounds[page.View.Page];
            var region = page.UsesBitmap ? DetailRegion(bounds, viewport, page.Detail) : null;
            if (page.Prepared && region is null) continue;
            var x = Math.Max(0, Math.Max(viewport.Left - bounds.Right, bounds.Left - viewport.Right));
            var y = Math.Max(0, Math.Max(viewport.Top - bounds.Bottom, bounds.Top - viewport.Bottom));
            var distance = x + y;
            if (distance >= minDistance) continue;
            closest = new RenderWork(page, region);
            minDistance = distance;
        }
        return closest;
    }

    private RasterRegion? DetailRegion(Rect page, Rect viewport, RasterRegion? drawn)
    {
        var visible = page.Intersect(viewport);
        if (visible.Width <= 0 || visible.Height <= 0) return null;

        // Render the visible area and a buffer at screen resolution, even when the page is huge.
        var density = Math.Min(Math.Max(1, RenderScaling), 4096 / Math.Max(visible.Width, visible.Height));
        density = Math.Min(density, Math.Sqrt(10_000_000 / (visible.Width * visible.Height)));
        var pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(page.Width * density)),
            Math.Max(1, (int)Math.Ceiling(page.Height * density)));
        var scaleX = pixels.Width / page.Width;
        var scaleY = pixels.Height / page.Height;
        var left = (int)Math.Floor((visible.Left - page.Left) * scaleX);
        var top = (int)Math.Floor((visible.Top - page.Top) * scaleY);
        var right = (int)Math.Ceiling((visible.Right - page.Left) * scaleX);
        var bottom = (int)Math.Ceiling((visible.Bottom - page.Top) * scaleY);
        if (drawn is { } existing && existing.PageSize == pixels && existing.Area.X <= left && existing.Area.Y <= top
            && existing.Area.Right >= Math.Min(right, pixels.Width) && existing.Area.Bottom >= Math.Min(bottom, pixels.Height))
            return null;

        left = Math.Max(0, left - RenderPadding);
        top = Math.Max(0, top - RenderPadding);
        right = Math.Min(pixels.Width, right + RenderPadding);
        bottom = Math.Min(pixels.Height, bottom + RenderPadding);
        return new RasterRegion(pixels, new PixelRect(left, top, right - left, bottom - top));
    }

    private static (VectorPage? Vector, PageImage? Image) RenderPage(PdfFile file, PdfVectorRenderer renderer,
        int index, RasterRegion? region, CancellationToken cancellation)
    {
        if (region is { } detail)
            return (null, PdfDocument.Read(file, document => document.RenderRegion(index, detail.PageSize, detail.Area)));

        var vector = renderer.ReadPage(index, cancellation);
        if (vector is not null) return (vector, null);
        cancellation.ThrowIfCancellationRequested();
        return (null, PdfDocument.Read(file, document => document.Render(index, 0, PreviewSize, PreviewSize, 1)));
    }

    private async Task RenderVisiblePagesAsync()
    {
        if (_renderingPages) return;
        _renderingPages = true;
        PdfFile? renderedFile = null;
        PdfVectorRenderer? renderer = null;
        try
        {
            while (_file is { } file && NextRenderWork() is { } work)
            {
                if (!ReferenceEquals(file, renderedFile))
                {
                    renderer?.Dispose();
                    renderer = new PdfVectorRenderer(file);
                    renderedFile = file;
                }
                var page = work.Page;
                var index = page.View.Page;
                using var cancellation = new CancellationTokenSource();
                _renderingPage = page;
                _renderCancellation = cancellation;
                (VectorPage? Vector, PageImage? Image) artwork = default;
                string? error = null;
                try
                {
                    artwork = await Task.Run(() => RenderPage(file, renderer!, index, work.Region, cancellation.Token),
                        cancellation.Token);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { continue; }
                catch (Exception exception) { error = exception.Message; }
                finally
                {
                    _renderingPage = null;
                    _renderCancellation = null;
                }

                if (!ReferenceEquals(file, _file) || !_visiblePages.TryGetValue(index, out var current)
                    || !ReferenceEquals(current, page))
                {
                    artwork.Vector?.Dispose();
                    continue;
                }

                if (work.Region is { } region)
                {
                    page.Detail = region;
                    if (artwork.Image is { } image) page.View.SetDetail(image, region.OnPage);
                }
                else
                {
                    page.Prepared = true;
                    if (artwork.Vector is { } vector) page.View.SetVector(vector);
                    else if (artwork.Image is { } image)
                    {
                        page.UsesBitmap = true;
                        page.View.SetImage(image);
                    }
                }
                if (index == _page && error is not null)
                {
                    _status = error;
                    UpdateCommands();
                }
            }
        }
        finally
        {
            renderer?.Dispose();
            _renderingPages = false;
        }
    }
}
