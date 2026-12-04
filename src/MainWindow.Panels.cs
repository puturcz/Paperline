using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private Thumbnail[] _thumbnails = [];
    private readonly Queue<Thumbnail> _thumbnailCache = new();
    private bool _syncingPages;
    private bool _showOutline;
    private PdfFile? _outlineFile;
    private CancellationTokenSource? _searchCancellation;
    private List<SearchHit> _hits = [];
    private int _matchIndex = -1;
    private string? _searchedQuery;
    private string? _pendingQuery;

    private void BindPanels()
    {
        PagesButton.Click += (_, _) => ShowPages(!PagesPanel.IsVisible);
        ClosePagesButton.Click += (_, _) => ShowPages(false);
        ToolsButton.Click += (_, _) => ShowTools(!ToolsPanel.IsVisible);
        CloseToolsButton.Click += (_, _) => ShowTools(false);
        ThumbnailsButton.Click += (_, _) => SelectNavigationTab(outline: false);
        OutlineButton.Click += (_, _) => SelectNavigationTab(outline: true);
        PageList.SelectionChanged += (_, _) =>
        {
            if (!_syncingPages && PageList.SelectedItem is Thumbnail selected) GoTo(selected.Page);
        };
        PageList.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < _thumbnails.Length)
                _ = LoadThumbnailAsync(_thumbnails[e.Index]);
        };
        OutlineList.SelectionChanged += (_, _) =>
        {
            if (OutlineList.SelectedItem is BookmarkRow bookmark && bookmark.Page >= 0)
                GoTo(bookmark.Page);
        };
    }

    private void ShowPages(bool show)
    {
        PagesPanel.IsVisible = show;
        PagesButton.Classes.Set("active", show);
        if (show)
        {
            SelectNavigationTab(_showOutline);
            SyncPageList();
        }
    }

    private void ShowTools(bool show)
    {
        ToolsPanel.IsVisible = show;
        ToolsButton.Classes.Set("active", show);
    }

    private void RefreshPageList()
    {
        ClearThumbnails();
        _thumbnails = _file is null ? [] : Enumerable.Range(0, _file.Info.PageCount).Select(page => new Thumbnail(page)).ToArray();
        _syncingPages = true;
        PageList.ItemsSource = _thumbnails;
        OutlineList.ItemsSource = null;
        _outlineFile = null;
        _syncingPages = false;
        if (PagesPanel.IsVisible) SelectNavigationTab(_showOutline);
        SyncPageList();
    }

    private void SyncPageList()
    {
        _syncingPages = true;
        PageList.SelectedIndex = _thumbnails.Length > 0 ? _page : -1;
        _syncingPages = false;
        if (!PagesPanel.IsVisible || _showOutline || PageList.SelectedIndex < 0) return;
        var index = _page;
        Dispatcher.UIThread.Post(() =>
        {
            if (PagesPanel.IsVisible && !_showOutline && index == _page && index < _thumbnails.Length)
            {
                PageList.ScrollIntoView(index);
                for (var candidate = Math.Max(0, index - 3); candidate < Math.Min(_thumbnails.Length, index + 4); candidate++)
                    _ = LoadThumbnailAsync(_thumbnails[candidate]);
            }
        }, DispatcherPriority.Loaded);
    }

    private void ClearThumbnails()
    {
        while (_thumbnailCache.TryDequeue(out var thumbnail)) thumbnail.SetBitmap(null);
    }

    private async Task LoadThumbnailAsync(Thumbnail thumbnail)
    {
        if (_file is not { } file || !PagesPanel.IsVisible || _showOutline || thumbnail.Loading || thumbnail.Bitmap is not null) return;
        thumbnail.Loading = true;
        try
        {
            await Task.Delay(150);
            if (!ReferenceEquals(file, _file) || !IsCurrentThumbnail(thumbnail) || !PagesPanel.IsVisible || _showOutline) return;
            var result = await Task.Run(() => PdfDocument.Read(file, document => document.Render(thumbnail.Page, 0, 107, 137, 1)));
            if (!ReferenceEquals(file, _file) || !IsCurrentThumbnail(thumbnail)) return;
            thumbnail.SetBitmap(PdfCanvas.ToBitmap(result));
            _thumbnailCache.Enqueue(thumbnail);
            if (_thumbnailCache.Count > 72) _thumbnailCache.Dequeue().SetBitmap(null);
        }
        catch (PdfException) { }
        finally { thumbnail.Loading = false; }
    }

    private bool IsCurrentThumbnail(Thumbnail thumbnail) =>
        thumbnail.Page < _thumbnails.Length && ReferenceEquals(thumbnail, _thumbnails[thumbnail.Page]);

    private async void SelectNavigationTab(bool outline)
    {
        _showOutline = outline;
        PageList.IsVisible = !outline;
        OutlineList.IsVisible = outline;
        ThumbnailsButton.Classes.Set("active", !outline);
        OutlineButton.Classes.Set("active", outline);
        OutlineEmpty.IsVisible = false;
        if (!outline)
        {
            SyncPageList();
            return;
        }

        if (_file is not { } file) return;
        try
        {
            if (!ReferenceEquals(_outlineFile, file))
            {
                var rows = await Task.Run(() => PdfDocument.Read(file, document => document.ReadOutline()));
                if (!ReferenceEquals(file, _file)) return;
                OutlineList.ItemsSource = rows.Select(row =>
                    new BookmarkRow(row.Title, row.Page, new Thickness(Math.Min(row.Depth, 7) * 11, 3, 0, 3))).ToArray();
                _outlineFile = file;
            }
            OutlineEmpty.Text = Translate("NoBookmarks");
            OutlineEmpty.IsVisible = _showOutline && OutlineList.ItemCount == 0;
        }
        catch (PdfException exception)
        {
            if (!ReferenceEquals(file, _file)) return;
            OutlineEmpty.Text = exception.Message;
            OutlineEmpty.IsVisible = _showOutline;
        }
    }

    private void BindSearch()
    {
        SearchButton.Click += (_, _) =>
        {
            if (SearchBar.IsVisible) CloseSearch();
            else ShowSearch();
        };
        CloseSearchButton.Click += (_, _) => CloseSearch();
        SearchInput.TextChanged += (_, _) =>
        {
            var query = SearchInput.Text?.Trim();
            if (query != _searchedQuery && query != _pendingQuery) ClearMatches();
        };
        SearchInput.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchAsync((e.KeyModifiers & KeyModifiers.Shift) != 0 ? -1 : 1);
        };
        FindButton.Click += async (_, _) => await SearchAsync(1);
        PreviousMatchButton.Click += async (_, _) => await SearchAsync(-1);
        NextMatchButton.Click += async (_, _) => await SearchAsync(1);
    }

    private void ShowSearch()
    {
        if (_file is null || _busy) return;
        SearchBar.IsVisible = true;
        SearchButton.Classes.Set("active", true);
        SearchInput.Focus();
        SearchInput.SelectAll();
        UpdateMatchCount();
    }

    private void CloseSearch()
    {
        SearchBar.IsVisible = false;
        SearchButton.Classes.Set("active", false);
        SearchInput.Text = "";
        ClearMatches();
    }

    private void ClearMatches()
    {
        _searchCancellation?.Cancel();
        _hits.Clear();
        _matchIndex = -1;
        _searchedQuery = null;
        _pendingQuery = null;
        UpdateMatchCount();
        RefreshMarks();
    }

    private async Task SearchAsync(int direction)
    {
        if (_file is not { } file || _busy) return;
        var query = SearchInput.Text?.Trim() ?? "";
        if (query.Length == 0 || query == _pendingQuery) return;
        if (query == _searchedQuery)
        {
            if (_hits.Count > 0) ShowMatch((_matchIndex + direction + _hits.Count) % _hits.Count);
            return;
        }

        _searchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        _pendingQuery = query;
        var token = cancellation.Token;
        MatchCount.Text = Translate("Searching");
        try
        {
            var hits = await Task.Run(() => PdfDocument.Find(file, query, token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(file, _file)) return;
            _hits = hits;
            _searchedQuery = query;
            if (_hits.Count == 0)
            {
                UpdateMatchCount();
                return;
            }
            var start = direction > 0 ? _hits.FindIndex(hit => hit.Page >= _page) : _hits.FindLastIndex(hit => hit.Page <= _page);
            ShowMatch(start >= 0 ? start : direction > 0 ? 0 : _hits.Count - 1);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested)
            {
                MatchCount.Text = Translate("UnableToFind");
                ToolTip.SetTip(MatchCount, exception.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
            {
                _searchCancellation = null;
                _pendingQuery = null;
            }
        }
    }

    private void ShowMatch(int index)
    {
        if (_busy) return;
        _matchIndex = index;
        var match = _hits[index];
        ClearSelection();
        UpdateMatchCount();
        ActivatePage(match.Page);
        if (_layoutPending)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_matchIndex == index && ReferenceEquals(_hits[index], match)) RevealMatch(match);
            }, DispatcherPriority.Loaded);
        }
        else RevealMatch(match);
    }

    private void UpdateMatchCount()
    {
        MatchCount.Text = _matchIndex >= 0
            ? $"{_matchIndex + 1:N0} / {_hits.Count:N0}{(_hits.Count == PdfDocument.SearchLimit ? "+" : "")}"
            : _searchedQuery is null ? "" : "0 matches";
        ToolTip.SetTip(MatchCount, null);
        PreviousMatchButton.IsEnabled = NextMatchButton.IsEnabled = _hits.Count > 0;
    }

    private void RefreshMarks()
    {
        foreach (var page in _visiblePages.Values)
            RefreshMarks(page.View);
    }

    private void RefreshMarks(PdfCanvas view) => view.SetMarks(
        view.Page == _selectionPage ? _selectionBoxes : [],
        _matchIndex >= 0 && _hits[_matchIndex].Page == view.Page ? _hits[_matchIndex].Boxes : []);

    private void RevealMatch(SearchHit match)
    {
        if (match.Page >= _pageBounds.Length)
        {
            ScheduleReaderLayout(PageStart(match.Page));
            return;
        }
        if (match.Boxes.Length == 0)
        {
            ScrollToAnchor(PageStart(match.Page));
            return;
        }
        var box = match.Boxes[0];
        var page = _pageBounds[match.Page];
        var left = page.Left + box.Left * page.Width;
        var right = page.Left + box.Right * page.Width;
        var top = page.Top + box.Top * page.Height;
        var bottom = page.Top + box.Bottom * page.Height;
        var current = DocumentScroll.Offset;
        var viewport = DocumentScroll.Viewport;
        var x = left < current.X || right > current.X + viewport.Width ? left - 30 : current.X;
        var y = top < current.Y || bottom > current.Y + viewport.Height ? top - viewport.Height * 0.18 : current.Y;
        PositionReader(new Vector(x, y));
    }
}
