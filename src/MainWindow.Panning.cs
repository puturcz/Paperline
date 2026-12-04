using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Paperline;

public sealed partial class MainWindow
{
    private readonly Cursor _panCursor = new(StandardCursorType.Hand);
    private bool _panArmed;
    private IPointer? _panPointer;
    private Point _panStart;
    private Vector _panOffset;

    private void BindPanning()
    {
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.Space || !_panArmed) return;
            StopPanning();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => StopPanning();
        DocumentScroll.AddHandler(PointerPressedEvent, OnPanPressed, RoutingStrategies.Tunnel);
        DocumentScroll.AddHandler(PointerMovedEvent, OnPanMoved, RoutingStrategies.Tunnel);
        DocumentScroll.AddHandler(PointerReleasedEvent, OnPanReleased, RoutingStrategies.Tunnel);
        DocumentScroll.PointerCaptureLost += (_, _) => EndPanDrag();
    }

    private bool StartPanning()
    {
        if (_file is null || _busy || (!PageStack.IsPointerOver && !PageStack.IsKeyboardFocusWithin)) return false;
        if (_panArmed) return true;
        EndGesture();
        _panArmed = true;
        UpdatePanCursor();
        return true;
    }

    private void StopPanning()
    {
        if (!_panArmed) return;
        _panArmed = false;
        EndPanDrag();
        UpdatePanCursor();
    }

    private void EndPanDrag()
    {
        var pointer = _panPointer;
        _panPointer = null;
        if (pointer?.Captured == DocumentScroll) pointer.Capture(null);
    }

    private void UpdatePanCursor()
    {
        DocumentScroll.Cursor = _panArmed ? _panCursor : null;
        foreach (var page in _visiblePages.Values)
        {
            page.View.Cursor = ToolCursor;
            if (_panArmed) page.View.SetBaselineGuide(null);
        }
    }

    private void OnPanPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_panArmed || _busy || e.Pointer.Type != PointerType.Mouse
            || e.GetCurrentPoint(DocumentScroll).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || e.Source is not Visual source || (source != PageStack && !PageStack.IsVisualAncestorOf(source))) return;
        _panPointer = e.Pointer;
        _panStart = e.GetPosition(DocumentScroll);
        _panOffset = DocumentScroll.Offset;
        _programmaticOffset = null;
        _wheelTravel = 0;
        e.Pointer.Capture(DocumentScroll);
        e.Handled = true;
    }

    private void OnPanMoved(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _panPointer)) return;
        DocumentScroll.Offset = _panOffset - (e.GetPosition(DocumentScroll) - _panStart);
        e.Handled = true;
    }

    private void OnPanReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _panPointer) || e.InitialPressMouseButton != MouseButton.Left) return;
        EndPanDrag();
        e.Handled = true;
    }
}
