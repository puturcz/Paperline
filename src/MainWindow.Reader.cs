using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private enum ZoomMode { FitPage, FitWidth, Manual }
    private const double ActualScale = 96d / 72;
    private const double MaximumZoom = 10;
    private const double MaximumPageSize = 1_000_000;
    private const double ReaderMargin = 26;
    private const double PageGap = 22;
    private const double WheelStep = 42;
    private const long WheelPauseMilliseconds = 240;
    private static readonly BoxShadows PageShadow = BoxShadows.Parse("0 4 22 0 #2724343C");

    private readonly record struct ScrollAnchor(int Page, double PageY, double ViewY, double? PageX = null,
        double ViewX = 0, bool RevealPage = false);

    private sealed class VisiblePage(Border sheet, PdfCanvas view)
    {
        internal Border Sheet { get; } = sheet;
        internal PdfCanvas View { get; } = view;
        internal bool Prepared { get; set; }
        internal bool UsesBitmap { get; set; }
        internal RasterRegion? Detail { get; set; }
    }

    private readonly Dictionary<int, VisiblePage> _visiblePages = [];
    private Rect[] _pageBounds = [];
    private double[] _rowBottoms = [];
    private int _columns = 1;
    private ZoomMode _zoomMode = ZoomMode.FitWidth;
    private double _zoom = 1;
    private bool _layoutPending;
    private ScrollAnchor? _layoutAnchor;
    private Vector? _programmaticOffset;
    private long _lastWheelTime;
    private double _wheelTravel;
    private int _wheelDirection;

    private void BindReader()
    {
        DocumentScroll.SizeChanged += (_, _) => ScheduleReaderLayout();
        DocumentScroll.ScrollChanged += OnReaderScrolled;
        DocumentScroll.AddHandler(PointerWheelChangedEvent, OnDocumentWheel, RoutingStrategies.Tunnel);
        BindPanning();
    }

    private void ResetReader()
    {
        StopPanning();
        _renderCancellation?.Cancel();
        foreach (var page in _visiblePages.Values)
            page.View.SetImage(null);
        _visiblePages.Clear();
        PageStack.Children.Clear();
        _pageBounds = [];
        _rowBottoms = [];
        _layoutAnchor = null;
        _programmaticOffset = null;
        _wheelTravel = 0;
        PageStack.Width = PageStack.Height = 0;
    }

    private void ScheduleReaderLayout(ScrollAnchor? anchor = null)
    {
        if (_file is null) return;
        if (anchor.HasValue) _layoutAnchor = anchor;
        if (_layoutPending) return;
        _layoutPending = true;
        Dispatcher.UIThread.Post(LayoutReader, DispatcherPriority.Loaded);
    }

    private void LayoutReader()
    {
        try
        {
            if (_file is not { } file || DocumentScroll.Bounds.Width <= 0 || DocumentScroll.Bounds.Height <= 0)
                return;

            var anchor = _layoutAnchor ?? CaptureScrollAnchor();
            _layoutAnchor = null;

            // Reserve room for scrollbars so their appearance never changes the scale.
            var width = Math.Max(1, DocumentScroll.Bounds.Width - 16);
            var height = Math.Max(1, DocumentScroll.Bounds.Height - 16);
            _columns = _activeTab!.TwoPageView && file.PageSizes.Length > 1 ? 2 : 1;
            var leftWidth = 0d;
            var rightWidth = 0d;
            var tallest = 0d;
            for (var index = 0; index < file.PageSizes.Length; index++)
            {
                var size = file.PageSizes[index];
                if (index % _columns == 0) leftWidth = Math.Max(leftWidth, size.Width);
                else rightWidth = Math.Max(rightWidth, size.Width);
                tallest = Math.Max(tallest, size.Height);
            }
            var gutter = _columns == 2 ? PageGap : 0;
            var fitWidth = Math.Max(1, width - ReaderMargin * 2 - gutter) / (leftWidth + rightWidth);
            var scale = _zoomMode switch
            {
                ZoomMode.Manual => _zoom * ActualScale,
                ZoomMode.FitWidth => fitWidth,
                _ => Math.Min(fitWidth, Math.Max(1, height - ReaderMargin * 2) / tallest)
            };
            scale = Math.Min(scale, Math.Min(MaximumZoom * ActualScale,
                MaximumPageSize / Math.Max(tallest, Math.Max(leftWidth, rightWidth))));
            var pagesWidth = (leftWidth + rightWidth) * scale + gutter;
            var stackWidth = Math.Max(width, pagesWidth + ReaderMargin * 2);
            var innerEdge = (stackWidth - pagesWidth) / 2 + leftWidth * scale;
            var top = ReaderMargin;
            _pageBounds = new Rect[file.PageSizes.Length];
            _rowBottoms = new double[(_pageBounds.Length + _columns - 1) / _columns];
            for (var row = 0; row < _rowBottoms.Length; row++)
            {
                var rowHeight = 0d;
                for (var column = 0; column < _columns; column++)
                {
                    var index = row * _columns + column;
                    if (index >= _pageBounds.Length) break;
                    var size = file.PageSizes[index];
                    var pageWidth = Math.Max(1, size.Width * scale);
                    var pageHeight = Math.Max(1, size.Height * scale);
                    var x = _columns == 1 ? (stackWidth - pageWidth) / 2
                        : column == 0 ? innerEdge - pageWidth : innerEdge + gutter;
                    _pageBounds[index] = new Rect(x, top, pageWidth, pageHeight);
                    rowHeight = Math.Max(rowHeight, pageHeight);
                }
                _rowBottoms[row] = top + rowHeight;
                top = _rowBottoms[row] + PageGap;
            }

            PageStack.Width = stackWidth;
            PageStack.Height = top - PageGap + ReaderMargin;
            foreach (var (index, page) in _visiblePages)
                PlaceSheet(page, _pageBounds[index]);

            _zoom = scale / ActualScale;
            ActualSizeButton.Content = $"{Math.Max(1, Math.Round(_zoom * 100))}%";
            FitPageButton.Classes.Set("active", _zoomMode == ZoomMode.FitPage);
            FitWidthButton.Classes.Set("active", _zoomMode == ZoomMode.FitWidth);

            DocumentScroll.UpdateLayout();
            ScrollToAnchor(anchor);
            UpdateVisiblePages();
        }
        finally { _layoutPending = false; }
    }

    private ScrollAnchor CaptureScrollAnchor(int? pageIndex = null)
    {
        if (_pageBounds.Length == 0) return PageStart(_page);
        var contentY = DocumentScroll.Offset.Y;
        var first = RowAt(contentY) * _columns;
        var page = pageIndex ?? (_page >= first && _page < first + _columns ? _page : first);
        var bounds = _pageBounds[page];
        var y = Math.Clamp(contentY, bounds.Top, bounds.Bottom);
        return new ScrollAnchor(page, (y - bounds.Top) / bounds.Height, y - contentY);
    }

    private ScrollAnchor CaptureCursorAnchor(Point pivot)
    {
        if (_pageBounds.Length == 0) return PageStart(_page);
        var origin = StackOrigin();
        var content = pivot - origin;
        var page = RowAt(content.Y) * _columns;
        if (_columns == 2 && page + 1 < _pageBounds.Length
            && content.X > (_pageBounds[page].Right + _pageBounds[page + 1].Left) / 2) page++;
        var bounds = _pageBounds[page];
        var x = Math.Clamp(content.X, bounds.Left, bounds.Right);
        var y = Math.Clamp(content.Y, bounds.Top, bounds.Bottom);
        return new ScrollAnchor(page, (y - bounds.Top) / bounds.Height, y + origin.Y,
            (x - bounds.Left) / bounds.Width, x + origin.X);
    }

    private static ScrollAnchor PageStart(int page) => new(page, 0, page == 0 ? ReaderMargin : 12, RevealPage: true);

    private Point StackOrigin() => PageStack.TranslatePoint(default, DocumentScroll)
        ?? new Point(-DocumentScroll.Offset.X, -DocumentScroll.Offset.Y);

    private void ScrollToAnchor(ScrollAnchor anchor)
    {
        var bounds = _pageBounds[Math.Clamp(anchor.Page, 0, _pageBounds.Length - 1)];
        var offset = DocumentScroll.Offset;
        var origin = StackOrigin();
        var x = anchor.PageX is double fractionX
            ? offset.X + origin.X + bounds.Left + fractionX * bounds.Width - anchor.ViewX : offset.X;
        if (anchor.RevealPage && (bounds.Right + origin.X <= 0 || bounds.Left + origin.X >= DocumentScroll.Viewport.Width))
            x = offset.X + origin.X + bounds.Left - ReaderMargin;
        var y = offset.Y + origin.Y + bounds.Top + anchor.PageY * bounds.Height - anchor.ViewY;
        PositionReader(new Vector(x, y));
    }

    private void PositionReader(Vector offset)
    {
        var extent = DocumentScroll.Extent;
        var viewport = DocumentScroll.Viewport;
        var x = Math.Clamp(offset.X, 0, Math.Max(0, extent.Width - viewport.Width));
        var y = Math.Clamp(offset.Y, 0, Math.Max(0, extent.Height - viewport.Height));
        _programmaticOffset = new Vector(x, y);
        _wheelTravel = 0;
        DocumentScroll.Offset = new Vector(x, y);
    }

    private int RowAt(double y)
    {
        var first = 0;
        var last = _rowBottoms.Length - 1;
        while (first < last)
        {
            var middle = (first + last) / 2;
            if (_rowBottoms[middle] < y) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    private void OnReaderScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (_layoutPending || _pageBounds.Length == 0) return;
        var offset = DocumentScroll.Offset;
        if (!_busy && (e.OffsetDelta.Y != 0 || (_columns == 2 && e.OffsetDelta.X != 0))
            && (_programmaticOffset is not Vector positioned || (positioned - offset).Length > 0.75))
        {
            _programmaticOffset = null;
            var height = DocumentScroll.Viewport.Height;
            var atEnd = offset.Y > 0 && offset.Y + height >= PageStack.Height - 1;
            var first = (atEnd ? _rowBottoms.Length - 1 : RowAt(offset.Y + Math.Min(height / 3, 140))) * _columns;
            var last = Math.Min(_pageBounds.Length - 1, first + _columns - 1);
            var page = _page >= first && _page <= last ? _page : first;
            var viewport = new Rect(new Point(offset.X, offset.Y), DocumentScroll.Viewport);
            if (!_pageBounds[page].Intersects(viewport))
            {
                var other = page == first ? last : first;
                if (_pageBounds[other].Intersects(viewport)) page = other;
            }
            ActivatePage(page);
        }
        UpdateVisiblePages();
    }

    private void ActivatePage(int page)
    {
        if (_activeTab is not { } tab || tab.Page == page) return;
        tab.Page = page;
        SyncPageList();
        UpdateCommands();
    }

    private void GoTo(int page)
    {
        if (_busy || _file is null) return;
        var target = Math.Clamp(page, 0, _file.Info.PageCount - 1);
        var anchor = _columns == 2 && target < _pageBounds.Length && target / _columns == _page / _columns
            && _pageBounds[target].Bottom > DocumentScroll.Offset.Y
            ? CaptureScrollAnchor(target) with { RevealPage = true } : PageStart(target);
        _status = "";
        ClearSelection();
        ActivatePage(target);
        if (_layoutPending || _pageBounds.Length == 0) ScheduleReaderLayout(anchor);
        else ScrollToAnchor(anchor);
    }

    private void TogglePageLayout()
    {
        if (_busy || _activeTab is not { } tab) return;
        var anchor = CaptureScrollAnchor(_page) with { RevealPage = true };
        tab.TwoPageView = !tab.TwoPageView;
        UpdateCommands();
        ScheduleReaderLayout(anchor);
    }

    private void SetZoom(ZoomMode mode, double zoom = 1, ScrollAnchor? anchor = null)
    {
        if (_file is null || _busy) return;
        _zoomMode = mode;
        _zoom = Math.Clamp(zoom, 0.1, MaximumZoom);
        ScheduleReaderLayout(anchor);
    }

    private void OnDocumentWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_file is null || _busy || e.Delta.Y == 0) return;
        if ((e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            _wheelTravel = 0;
            var anchor = CaptureCursorAnchor(e.GetPosition(DocumentScroll));
            SetZoom(ZoomMode.Manual, _zoom * Math.Pow(1.2, e.Delta.Y), anchor);
            e.Handled = true;
            return;
        }
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0 || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
        {
            _wheelTravel = 0;
            return;
        }

        var time = Environment.TickCount64;
        var direction = Math.Sign(e.Delta.Y);
        if (time - _lastWheelTime > WheelPauseMilliseconds || direction != _wheelDirection)
            _wheelTravel = 0;
        _lastWheelTime = time;
        _wheelDirection = direction;

        // A wheel notch and a fractional touchpad gesture use the same units.
        // The first few units stay precise while sustained movement ramps up.
        var units = Math.Abs(e.Delta.Y);
        var multiplier = Math.Min(18, Math.Pow(1.36, Math.Max(0, _wheelTravel - 2)));
        _wheelTravel = Math.Min(16, _wheelTravel + units);

        var offset = DocumentScroll.Offset;
        var viewportHeight = DocumentScroll.Viewport.Height;
        var maxY = Math.Max(0, DocumentScroll.Extent.Height - viewportHeight);
        var distance = Math.Min(units * WheelStep * multiplier, Math.Max(WheelStep, viewportHeight * 2));
        var target = Math.Clamp(offset.Y - direction * distance, 0, maxY);
        if (target <= 0 || target >= maxY) _wheelTravel = 0;
        if (target == offset.Y) return;

        _programmaticOffset = null;
        DocumentScroll.Offset = new Vector(offset.X - WheelStep * e.Delta.X, target);
        e.Handled = true;
    }

    private void ScrollScreen(int direction)
    {
        if (_busy) return;
        _wheelTravel = 0;
        _programmaticOffset = null;
        DocumentScroll.Offset += new Vector(0, direction * DocumentScroll.Viewport.Height * 0.9);
    }

    private void UpdateVisiblePages()
    {
        if (_pageBounds.Length == 0 || DocumentScroll.Viewport.Height <= 0) return;

        var top = DocumentScroll.Offset.Y;
        var height = DocumentScroll.Viewport.Height;
        var first = RowAt(Math.Max(0, top - height / 2)) * _columns;
        var last = Math.Min(_pageBounds.Length - 1, (RowAt(top + height * 1.5) + 1) * _columns - 1);
        foreach (var index in _visiblePages.Keys.Where(index => index < first || index > last).ToArray())
        {
            var page = _visiblePages[index];
            if (ReferenceEquals(page.View, _gestureView)) EndGesture();
            if (ReferenceEquals(page, _renderingPage)) _renderCancellation?.Cancel();
            PageStack.Children.Remove(page.Sheet);
            page.View.SetImage(null);
            _visiblePages.Remove(index);
        }

        for (var index = first; index <= last; index++)
        {
            if (_visiblePages.ContainsKey(index)) continue;
            var view = new PdfCanvas { Page = index, Focusable = true };
            NamePdfPage(view, index);
            BindPageInput(view);
            var sheet = new Border { Background = Brushes.White, BoxShadow = PageShadow, Child = view };
            var page = new VisiblePage(sheet, view);
            _visiblePages.Add(index, page);
            PlaceSheet(page, _pageBounds[index]);
            PageStack.Children.Add(sheet);
            RefreshMarks(view);
        }
        _ = RenderVisiblePagesAsync();
    }

    private static void NamePdfPage(PdfCanvas view, int index) =>
        AutomationProperties.SetName(view, Translate("PdfPage", index + 1));

    private static void PlaceSheet(VisiblePage page, Rect bounds)
    {
        Canvas.SetLeft(page.Sheet, bounds.Left);
        Canvas.SetTop(page.Sheet, bounds.Top);
        page.Sheet.Width = bounds.Width;
        page.Sheet.Height = bounds.Height;
    }

}
