using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private enum EditTool { Read, ReplaceText, AddText, CopyFormat, AddImage, Highlight, Pen, Note, RemoveMarkup }
    private EditTool _tool;
    private Dictionary<EditTool, Button> _toolButtons = [];
    private readonly Cursor _textCursor = new(StandardCursorType.Ibeam);
    private readonly Cursor _crossCursor = new(StandardCursorType.Cross);
    private PdfCanvas? _gestureView;
    private IPointer? _gesturePointer;
    private PagePoint? _gestureStart;
    private Point _screenStart;
    private List<PagePoint>? _ink;
    private byte[]? _imageToPlace;
    private string _selectionText = "";
    private IReadOnlyList<PageBox> _selectionBoxes = [];
    private int _selectionPage = -1;

    private void BindEditing()
    {
        _toolButtons = new Dictionary<EditTool, Button>
        {
            [EditTool.ReplaceText] = ReplaceTextButton,
            [EditTool.AddText] = AddTextButton,
            [EditTool.CopyFormat] = CopyFormatButton,
            [EditTool.AddImage] = AddImageButton,
            [EditTool.Highlight] = HighlightButton,
            [EditTool.Pen] = PenButton,
            [EditTool.Note] = NoteButton,
            [EditTool.RemoveMarkup] = RemoveMarkupButton
        };
        foreach (var (tool, button) in _toolButtons)
        {
            if (tool == EditTool.AddImage) continue;
            button.Click += (_, _) => SetTool(_tool == tool ? EditTool.Read : tool);
        }

        AddImageButton.Click += async (_, _) => await CommandAsync(ChooseImageAsync);
        OcrButton.Click += async (_, _) => await CommandAsync(RecognizeTextAsync);
        DoneToolButton.Click += (_, _) => SetTool(EditTool.Read);
        RotateLeftButton.Click += async (_, _) => await CommandAsync(() => RotateAsync(-1));
        RotateRightButton.Click += async (_, _) => await CommandAsync(() => RotateAsync(1));
        MovePageButton.Click += async (_, _) => await CommandAsync(MovePageAsync);
        InsertPageButton.Click += async (_, _) => await CommandAsync(() => ApplyEditAsync(new("BlankPageInserted"), (document, page) =>
        {
            document.InsertBlank(page + 1, page);
            return page + 1;
        }));
        DeletePageButton.Click += async (_, _) => await CommandAsync(() => ApplyEditAsync(new("PageDeleted"), (document, page) =>
        {
            document.Delete(page);
            return page;
        }));
        AppendButton.Click += async (_, _) => await CommandAsync(AppendAsync);
        ExtractButton.Click += async (_, _) => await CommandAsync(ExtractAsync);
        ExportImageButton.Click += async (_, _) => await CommandAsync(ExportPngAsync);
        ExportTextButton.Click += async (_, _) => await CommandAsync(ExportTextAsync);
    }

    private Cursor ToolCursor => _panArmed ? _panCursor
        : _tool is EditTool.Read or EditTool.ReplaceText ? _textCursor : _crossCursor;

    private void BindPageInput(PdfCanvas view)
    {
        view.Cursor = ToolCursor;
        view.PointerPressed += OnPagePressed;
        view.PointerMoved += OnPageMoved;
        view.PointerExited += (_, _) => view.SetBaselineGuide(null);
        view.PointerReleased += OnPageReleased;
        view.PointerCaptureLost += (_, _) =>
        {
            if (ReferenceEquals(_gestureView, view)) EndGesture();
        };
    }

    private void UpdateToolCommands(bool available, PdfInfo? info)
    {
        var editable = available && info?.CanEdit == true;
        var annotate = available && info?.CanAnnotate == true;
        var organize = available && info?.CanOrganize == true;
        var copy = available && info?.CanCopy == true;
        ReplaceTextButton.IsEnabled = AddTextButton.IsEnabled = AddImageButton.IsEnabled = CopyFormatButton.IsEnabled = OcrButton.IsEnabled = editable;
        SnapTextLines.IsEnabled = editable;
        HighlightButton.IsEnabled = PenButton.IsEnabled = NoteButton.IsEnabled = RemoveMarkupButton.IsEnabled = annotate;
        RotateLeftButton.IsEnabled = RotateRightButton.IsEnabled = InsertPageButton.IsEnabled = AppendButton.IsEnabled = organize;
        MovePageButton.IsEnabled = DeletePageButton.IsEnabled = organize && info!.PageCount > 1;
        ExtractButton.IsEnabled = ExportTextButton.IsEnabled = ExportImageButton.IsEnabled = copy;
    }

    private void SetTool(EditTool tool, byte[]? image = null)
    {
        _tool = tool;
        _imageToPlace = image;
        SnapTextLines.IsVisible = tool == EditTool.AddText;
        _status = "";
        ClearSelection();
        foreach (var (mode, button) in _toolButtons) button.Classes.Set("active", mode == tool);

        foreach (var page in _visiblePages.Values)
        {
            page.View.Cursor = ToolCursor;
            page.View.SetBaselineGuide(null);
        }
        UpdateCommands();
        if (_file is not null) PageStack.Focus();
    }

    private static string ToolInstruction(EditTool tool) => tool switch
    {
        EditTool.ReplaceText => Translate("ReplaceTextInstruction"),
        EditTool.AddText => Translate("AddTextInstruction"),
        EditTool.CopyFormat => Translate("CopyTextFormatInstruction"),
        EditTool.AddImage => Translate("AddImageInstruction"),
        EditTool.Highlight => Translate("HighlightInstruction"),
        EditTool.Pen => Translate("PenInstruction"),
        EditTool.Note => Translate("NoteInstruction"),
        EditTool.RemoveMarkup => Translate("RemoveMarkupInstruction"),
        _ => ""
    };

    private void ClearSelection()
    {
        _selectionText = "";
        _selectionBoxes = [];
        _selectionPage = -1;
        EndGesture();
        RefreshMarks();
    }

    private void EndGesture()
    {
        var view = _gestureView;
        var pointer = _gesturePointer;
        _gestureView = null;
        _gesturePointer = null;
        _gestureStart = null;
        _ink = null;
        view?.SetGesture(null, null);
        view?.SetBaselineGuide(null);
        if (view is not null && pointer?.Captured == view) pointer.Capture(null);
    }

    private void OnPagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not PdfCanvas view || _file is null || _busy
            || e.GetCurrentPoint(view).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        ClearSelection();
        ActivatePage(view.Page);
        view.Focus();
        _gestureView = view;
        _gesturePointer = e.Pointer;
        _screenStart = e.GetPosition(view);
        _gestureStart = view.Position(_screenStart);
        if (_tool == EditTool.Pen) _ink = [_gestureStart.Value];
        e.Pointer.Capture(view);
        e.Handled = true;
    }

    private void OnPageMoved(object? sender, PointerEventArgs e)
    {
        if (sender is PdfCanvas canvas) UpdateBaselineGuide(canvas, e);
        if (_gestureView is not { } view || !ReferenceEquals(sender, view)
            || !ReferenceEquals(e.Pointer, _gesturePointer) || _gestureStart is not PagePoint start) return;
        var screen = e.GetPosition(view);
        var end = view.Position(screen);
        if (_ink is not null)
        {
            var last = _ink[^1];
            var x = (last.X - end.X) * view.Bounds.Width;
            var y = (last.Y - end.Y) * view.Bounds.Height;
            if (_ink.Count < 6000 && x * x + y * y > 1.5)
            {
                _ink.Add(end);
                view.SetGesture(null, _ink);
            }
        }
        else if (_tool is EditTool.Read or EditTool.Highlight or EditTool.AddImage && MovedFromStart(screen))
        {
            var box = PageBox.Between(start, end);
            if (box.Bottom - box.Top < 0.006) box.Bottom = Math.Min(1, box.Top + 0.006);
            view.SetGesture(box, null);
        }
    }

    private async void OnPageReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_gestureView is not { } view || !ReferenceEquals(sender, view)
            || !ReferenceEquals(e.Pointer, _gesturePointer)
            || e.InitialPressMouseButton != MouseButton.Left
            || _gestureStart is not PagePoint start || _file is not { } current) return;
        var screen = e.GetPosition(view);
        var end = view.Position(screen);
        var moved = MovedFromStart(screen);
        var ink = _ink;
        var mode = _tool;
        var page = view.Page;
        var snapText = ShouldSnapText(e.KeyModifiers);
        ActivatePage(page);
        EndGesture();
        e.Handled = true;
        await CommandAsync(async () =>
        {
            switch (mode)
            {
                case EditTool.Read:
                    if (moved) await SelectTextAsync(current, page, start, end);
                    else await FollowPageClickAsync(current, page, start);
                    break;
                case EditTool.ReplaceText: await ReplaceTextAsync(current, page, start); break;
                case EditTool.AddText: await AddTextAsync(current, view, start, snapText); break;
                case EditTool.CopyFormat: await CopyTextFormatAsync(current, page, start); break;
                case EditTool.AddImage: await PlaceImageAsync(start, end, moved); break;
                case EditTool.Highlight when moved:
                    await ApplyEditAsync(new("HighlightAdded"), (document, index) =>
                    {
                        document.Highlight(index, start, end);
                        return index;
                    });
                    break;
                case EditTool.Pen when moved && ink is not null:
                    if (ink[^1] != end) ink.Add(end);
                    if (ink.Count < 2) return;
                    await ApplyEditAsync(new("PenStrokeAdded"), (document, index) =>
                    {
                        document.DrawInk(index, ink);
                        return index;
                    });
                    break;
                case EditTool.Note: await AddNoteAsync(start); break;
                case EditTool.RemoveMarkup:
                    await ApplyEditAsync(new("MarkupRemoved"), (document, index) =>
                    {
                        document.RemoveMarkup(index, start);
                        return index;
                    });
                    break;
            }
        });
    }

    private bool MovedFromStart(Point position) =>
        Math.Abs(position.X - _screenStart.X) + Math.Abs(position.Y - _screenStart.Y) > 3;

    private async Task SelectTextAsync(PdfFile file, int page, PagePoint start, PagePoint end)
    {
        if (!file.Info.CanCopy)
        {
            _status = Translate("CannotCopyText");
            return;
        }
        var selected = await Task.Run(() => PdfDocument.Read(file, document => document.SelectText(page, start, end)));
        _selectionText = selected.Text;
        _selectionBoxes = selected.Boxes;
        _selectionPage = page;
        _status = _selectionText.Length > 0 ? Translate("CopySelectionTip") : Translate("SelectTextTip");
        RefreshMarks();
    }

    private async Task FollowPageClickAsync(PdfFile file, int page, PagePoint position)
    {
        var content = await Task.Run(() => PdfDocument.Read(file, document =>
            (Note: document.NoteAt(page, position), Link: document.LinkAt(page, position))));
        if (content.Note is { } note)
        {
            await MessageAsync(Translate("PdfNote"), string.IsNullOrWhiteSpace(note) ? Translate("EmptyNote") : note);
        }
        else if (content.Link is { } link)
        {
            if (link.Uri is not null)
            {
                await Launcher.LaunchUriAsync(link.Uri);
            }
            else if (link.Page >= 0)
            {
                // This command finishes after the click handler returns.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => GoTo(link.Page));
            }
        }
    }

    private async Task ReplaceTextAsync(PdfFile file, int page, PagePoint point)
    {
        var target = await Task.Run(() => PdfDocument.Read(file, document => document.TextAt(page, point)));
        if (target is null)
        {
            _status = Translate("SelectVisibleText");
            return;
        }
        var response = await TextEditorAsync(target.Text, target.Format, multiline: false);
        if (response is null || (response.Text == target.Text && response.Format == target.Format)) return;
        await ApplyEditAsync(new("TextReplaced"), (document, index) =>
        {
            document.ReplaceText(index, target, response.Text.Replace('\t', ' '), response.Format);
            return index;
        });
    }

    private async Task AddNoteAsync(PagePoint position)
    {
        var response = await PromptAsync(Translate("AddANote"), Translate("NoteText"), multiline: true, submit: Translate("AddNote"));
        if (response is null || string.IsNullOrWhiteSpace(response.Text)) return;
        await ApplyEditAsync(new("NoteAdded"), (document, index) =>
        {
            document.AddNote(index, position, response.Text);
            return index;
        });
    }

    private async Task ChooseImageAsync()
    {
        var files = await PickFilesAsync(Translate("ChooseImage"), ImageType);
        if (files.Count == 0) return;
        await using var stream = await files[0].OpenReadAsync();
        var bytes = await ReadBytesAsync(stream, 64, "ImageTooLarge");
        SetTool(EditTool.AddImage, bytes);
    }

    private async Task PlaceImageAsync(PagePoint start, PagePoint end, bool moved)
    {
        if (_imageToPlace is not { } image) return;
        var box = PageBox.Between(start, end);
        if (!moved || box.Right - box.Left < 0.012 || box.Bottom - box.Top < 0.012)
        {
            var x = Math.Min(0.65, start.X);
            var y = Math.Min(0.73, start.Y);
            box = new PageBox(x, y, x + 0.35, y + 0.27);
        }
        await ApplyEditAsync(new("ImageAdded"), (document, index) =>
        {
            document.AddImage(index, box, image);
            return index;
        });
        SetTool(EditTool.Read);
        _status = Translate("ImageAdded");
    }

    private Task RotateAsync(int direction) => ApplyEditAsync(new("PageRotated"), (document, index) =>
    {
        document.Rotate(index, direction);
        return index;
    });

    private async Task MovePageAsync()
    {
        if (_file is not { } file) return;
        var response = await PromptAsync(Translate("MovePage"), Translate("MovePageTo", _page + 1),
            (_page + 1).ToString(CultureInfo.InvariantCulture), hint: Translate("PositionHint", file.Info.PageCount), submit: Translate("Move"));
        if (response is null) return;
        if (!int.TryParse(response.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var destination)
            || destination < 1 || destination > file.Info.PageCount)
            throw new PdfException(Translate("InvalidPageNumber", file.Info.PageCount));
        if (destination == _page + 1) return;
        await ApplyEditAsync(new("PageMoved", destination), (document, index) =>
        {
            document.Move(index, destination - 1);
            return destination - 1;
        }, includePageInHistory: false);
    }
}
