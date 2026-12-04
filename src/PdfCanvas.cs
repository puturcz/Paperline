using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Paperline;

public sealed class PdfCanvas : Control
{
    private static readonly IBrush SelectedTextBrush = new SolidColorBrush(Color.FromArgb(86, 93, 93, 229));
    private static readonly IBrush SearchBrush = new SolidColorBrush(Color.FromArgb(166, 255, 202, 64));
    private static readonly IBrush GestureBrush = new SolidColorBrush(Color.FromArgb(61, 93, 73, 193));
    private static readonly Pen GestureOutline = new(new SolidColorBrush(Color.FromArgb(205, 87, 68, 190)), 1.4);
    private static readonly Pen BaselinePen = new(new SolidColorBrush(Color.FromRgb(87, 68, 190)), 1, DashStyle.Dash);
    private static readonly Pen InkPen = new(new SolidColorBrush(Color.FromRgb(73, 62, 174)), 2.8,
        lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private WriteableBitmap? _bitmap;
    private VectorPage? _vector;
    private (WriteableBitmap Bitmap, PageBox Box)? _detail;
    private IReadOnlyList<PageBox> _selection = [];
    private IReadOnlyList<PageBox> _matches = [];
    private PageBox? _gesture;
    private IReadOnlyList<PagePoint>? _ink;
    private double? _baselineGuide;
    internal int Page { get; init; }
    internal Task<double[]>? TextBaselines { get; set; }

    internal void SetBaselineGuide(double? baseline)
    {
        if (_baselineGuide == baseline) return;
        _baselineGuide = baseline;
        InvalidateVisual();
    }

    internal void SetImage(PageImage? page)
    {
        var bitmap = page is null ? null : ToBitmap(page);
        ClearArtwork();
        _bitmap = bitmap;
        InvalidateVisual();
    }

    internal void SetVector(VectorPage vector)
    {
        ClearArtwork();
        _vector = vector;
        InvalidateVisual();
    }

    internal void SetDetail(PageImage image, PageBox box)
    {
        var bitmap = ToBitmap(image);
        _detail?.Bitmap.Dispose();
        _detail = (bitmap, box);
        InvalidateVisual();
    }

    private void ClearArtwork()
    {
        _bitmap?.Dispose();
        _detail?.Bitmap.Dispose();
        _vector?.Dispose();
        _bitmap = null;
        _detail = null;
        _vector = null;
    }

    internal void SetMarks(IReadOnlyList<PageBox> selection, IReadOnlyList<PageBox> matches)
    {
        _selection = selection;
        _matches = matches;
        InvalidateVisual();
    }

    internal void SetGesture(PageBox? box, IReadOnlyList<PagePoint>? ink)
    {
        _gesture = box;
        _ink = ink;
        InvalidateVisual();
    }

    internal PagePoint Position(Point point) => new(Math.Clamp(point.X / Math.Max(1, Bounds.Width), 0, 1),
        Math.Clamp(point.Y / Math.Max(1, Bounds.Height), 0, 1));

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (_vector is { } vector) context.Custom(new VectorPageDraw(vector, new Rect(Bounds.Size)));
        else if (_bitmap is { } bitmap) context.DrawImage(bitmap, new Rect(Bounds.Size));
        if (_detail is { } detail) context.DrawImage(detail.Bitmap, ViewRect(detail.Box));
        foreach (var match in _matches) context.DrawRectangle(SearchBrush, null, ViewRect(match));
        foreach (var selection in _selection) context.DrawRectangle(SelectedTextBrush, null, ViewRect(selection));
        if (_baselineGuide is double line)
        {
            var y = line * Bounds.Height;
            context.DrawLine(BaselinePen, new Point(0, y), new Point(Bounds.Width, y));
        }
        if (_gesture is PageBox box) context.DrawRectangle(GestureBrush, GestureOutline, ViewRect(box));
        if (_ink is not { Count: > 1 }) return;

        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            stream.BeginFigure(ViewPoint(_ink[0]), false);
            for (var index = 1; index < _ink.Count; index++) stream.LineTo(ViewPoint(_ink[index]));
            stream.EndFigure(false);
        }
        context.DrawGeometry(null, InkPen, geometry);
    }

    private Point ViewPoint(PagePoint point) => new(point.X * Bounds.Width, point.Y * Bounds.Height);
    private Rect ViewRect(PageBox box) =>
        new(ViewPoint(new PagePoint(box.Left, box.Top)), ViewPoint(new PagePoint(box.Right, box.Bottom)));

    internal static WriteableBitmap ToBitmap(PageImage page)
    {
        var bitmap = new WriteableBitmap(new PixelSize(page.PixelWidth, page.PixelHeight), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var rowBytes = page.PixelWidth * 4;
        if (rowBytes == buffer.RowBytes)
        {
            Marshal.Copy(page.Pixels, 0, buffer.Address, page.Pixels.Length);
        }
        else
        {
            for (var row = 0; row < page.PixelHeight; row++)
                Marshal.Copy(page.Pixels, row * rowBytes, buffer.Address + row * buffer.RowBytes, rowBytes);
        }
        return bitmap;
    }
}

public sealed class Thumbnail(int page) : INotifyPropertyChanged
{
    public int Page { get; } = page;
    public int Number => Page + 1;
    public Bitmap? Bitmap { get; private set; }
    internal bool Loading { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetBitmap(Bitmap? image)
    {
        var old = Bitmap;
        Bitmap = image;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Bitmap)));
        old?.Dispose();
    }
}

public sealed record BookmarkRow(string Title, int Page, Thickness Indent);
