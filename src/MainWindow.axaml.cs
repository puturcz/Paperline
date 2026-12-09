using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow : Window
{
    private bool _busy;
    private bool _canClose;
    private string _status = "";

    public MainWindow() : this([]) { }

    internal MainWindow(IReadOnlyList<string> startupPaths)
    {
        InitializeComponent();
        BindCommands();
        UpdateCommands();

        if (startupPaths.Count > 0)
            Opened += async (_, _) => await CommandAsync(() => OpenPathsAsync(startupPaths));
    }

    private void BindCommands()
    {
        OpenButton.Click += async (_, _) => await CommandAsync(OpenPdfAsync);
        EmptyOpenButton.Click += async (_, _) => await CommandAsync(OpenPdfAsync);
        SaveButton.Click += async (_, _) => await CommandAsync(async () => { await SavePdfAsync(); });
        SaveAsButton.Click += async (_, _) => await CommandAsync(async () => { await SavePdfAsync(chooseLocation: true); });
        PrintButton.Click += async (_, _) => await CommandAsync(ShowPrintPreviewAsync);
        EmptyNewButton.Click += async (_, _) => await CommandAsync(NewPdfAsync);
        NewMenu.Click += async (_, _) => await CommandAsync(NewPdfAsync);
        CombineMenu.Click += async (_, _) => await CommandAsync(CombineAsync);
        CloseMenu.Click += async (_, _) => await CommandAsync(CloseActiveTabAsync);
        SystemThemeMenu.Click += (_, _) => SetTheme(ThemeVariant.Default);
        LightThemeMenu.Click += (_, _) => SetTheme(ThemeVariant.Light);
        DarkThemeMenu.Click += (_, _) => SetTheme(ThemeVariant.Dark);
        SystemLanguageMenu.Click += async (_, _) => await ChangeLanguageAsync(LanguageChoice.System);
        EnglishLanguageMenu.Click += async (_, _) => await ChangeLanguageAsync(LanguageChoice.English);
        CzechLanguageMenu.Click += async (_, _) => await ChangeLanguageAsync(LanguageChoice.Czech);
        UpdateLanguageMenu();
        ShortcutsMenu.Click += async (_, _) => await CommandAsync(ShowShortcutsAsync);
        AboutMenu.Click += async (_, _) => await CommandAsync(ShowAboutAsync);
        NoticesMenu.Click += async (_, _) => await CommandAsync(ShowNoticesAsync);
        UndoButton.Click += (_, _) => StepThroughHistory(-1);
        RedoButton.Click += (_, _) => StepThroughHistory(1);
        HistoryButton.Click += async (_, _) => await CommandAsync(ShowHistoryAsync);

        PreviousPageButton.Click += (_, _) => GoTo(_page - 1);
        NextPageButton.Click += (_, _) => GoTo(_page + 1);
        PageNumberInput.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (int.TryParse(PageNumberInput.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && number >= 1 && number <= _file?.Info.PageCount)
                GoTo(number - 1);
            UpdatePageNumber();
            PageStack.Focus();
            e.Handled = true;
        };
        PageNumberInput.LostFocus += (_, _) => UpdatePageNumber();
        FitPageButton.Click += (_, _) => SetZoom(ZoomMode.FitPage);
        FitWidthButton.Click += (_, _) => SetZoom(ZoomMode.FitWidth);
        PageLayoutButton.Click += (_, _) => TogglePageLayout();
        ActualSizeButton.Click += (_, _) => SetZoom(ZoomMode.Manual, 1);
        ZoomOutButton.Click += (_, _) => SetZoom(ZoomMode.Manual, _zoom / 1.2);
        ZoomInButton.Click += (_, _) => SetZoom(ZoomMode.Manual, _zoom * 1.2);

        BindReader();
        BindTabs();
        BindPanels();
        BindEditing();
        BindSearch();
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += (_, _) => _ = RunAutomaticUpdatesAsync();
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            _updateLifetime.Cancel();
            _activeTab = null;
            _tabs.Clear();
            _searchCancellation?.Cancel();
            EndGesture();
            ClearThumbnails();
            ResetReader();
        };
    }

    private async Task CommandAsync(Func<Task> action)
    {
        if (_busy) return;
        StopPanning();
        _busy = true;
        UpdateCommands();
        try { await action(); }
        catch (Exception exception)
        {
            await MessageAsync("Paperline PDF", exception.Message);
        }
        finally
        {
            _busy = false;
            UpdateCommands();
            ScheduleUpdateRestart();
        }
    }

    private void LoadRevision(int page, bool preservePosition = false, ScrollAnchor? restoredPosition = null)
    {
        var tab = _activeTab!;
        var target = Math.Clamp(page, 0, tab.File.Info.PageCount - 1);
        var anchor = restoredPosition ?? (preservePosition ? CaptureScrollAnchor() : PageStart(target));
        tab.Page = target;
        ClearSelection();
        ClearMatches();
        ResetReader();
        RefreshPageList();
        UpdateCommands();
        ScheduleReaderLayout(anchor);
    }

    private void UpdateCommands()
    {
        var tab = _activeTab;
        var hasFile = tab is not null;
        var available = hasFile && !_busy;
        var info = tab?.File.Info;
        Title = tab is null ? "Paperline PDF" : $"{tab.Caption} – Paperline PDF";
        TabBar.IsVisible = _tabs.Count > 0;
        PdfTabs.IsEnabled = !_busy;
        DocumentButtons.IsVisible = hasFile;
        EmptyState.IsVisible = !hasFile;
        ReaderFooter.IsVisible = hasFile;
        DocumentScroll.IsVisible = hasFile;

        OpenButton.IsEnabled = EmptyOpenButton.IsEnabled = EmptyNewButton.IsEnabled = !_busy;
        NewMenu.IsEnabled = CombineMenu.IsEnabled = !_busy;
        SaveButton.IsEnabled = SaveAsButton.IsEnabled = CloseMenu.IsEnabled = available;
        PrintButton.IsEnabled = available;
        PagesButton.IsEnabled = ToolsButton.IsEnabled = HistoryButton.IsEnabled = available;
        SearchButton.IsEnabled = available;
        UndoButton.IsEnabled = available && tab!.HistoryIndex > 0;
        RedoButton.IsEnabled = available && tab!.HistoryIndex + 1 < tab.History.Count;
        ToolTip.SetTip(SaveButton, tab?.Target is null ? Translate("SaveChooseTip") : Translate("SaveTip"));
        PreviousPageButton.IsEnabled = available && _page > 0;
        NextPageButton.IsEnabled = available && _page + 1 < info!.PageCount;
        PageNumberInput.IsEnabled = available;
        PageLayoutButton.IsEnabled = available && info!.PageCount > 1;
        PageLayoutButton.Classes.Set("active", info?.PageCount > 1 && tab?.TwoPageView == true);
        PageTotal.Text = info is null ? "" : Translate("PageTotal", info.PageCount);
        UpdatePageNumber();
        UpdateToolCommands(available, info);
        DoneToolButton.IsVisible = _tool != EditTool.Read;
        ActivityText.Text = _status.Length > 0 ? _status : ToolInstruction(_tool);
        ToolTip.SetTip(ActivityText, ActivityText.Text);
    }

    private void UpdatePageNumber() =>
        PageNumberInput.Text = (_page + 1).ToString(CultureInfo.InvariantCulture);

    private void SetTheme(ThemeVariant theme)
    {
        Application.Current!.RequestedThemeVariant = theme;
        SystemThemeMenu.IsChecked = theme == ThemeVariant.Default;
        LightThemeMenu.IsChecked = theme == ThemeVariant.Light;
        DarkThemeMenu.IsChecked = theme == ThemeVariant.Dark;
    }

    private async Task ChangeLanguageAsync(LanguageChoice choice)
    {
        await CommandAsync(() =>
        {
            Localization.Current.Select(choice);
            _status = "";
            foreach (var (index, page) in _visiblePages) NamePdfPage(page.View, index);
            if (PagesPanel.IsVisible && _showOutline) SelectNavigationTab(outline: true);
            if (_pendingQuery is null) UpdateMatchCount();
            else MatchCount.Text = Translate("Searching");
            return Task.CompletedTask;
        });
        UpdateLanguageMenu();
    }

    private void UpdateLanguageMenu()
    {
        var choice = Localization.Current.Choice;
        SystemLanguageMenu.IsChecked = choice == LanguageChoice.System;
        EnglishLanguageMenu.IsChecked = choice == LanguageChoice.English;
        CzechLanguageMenu.IsChecked = choice == LanguageChoice.Czech;
        UpdateAboutMenu();
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_canClose) return;
        if (_busy)
        {
            e.Cancel = true;
            return;
        }
        if (!_tabs.Any(tab => tab.HasUnsavedChanges)) return;

        e.Cancel = true;
        var leave = false;
        await CommandAsync(async () => { leave = await MayCloseAllTabsAsync(); });
        if (!leave) return;
        _canClose = true;
        Close();
    }

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        var control = (e.KeyModifiers & KeyModifiers.Control) != 0;
        var shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        var inputFocused = FocusManager?.GetFocusedElement() is TextBox;
        if (!inputFocused && e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && StartPanning())
        {
            e.Handled = true;
            return;
        }
        if (control)
        {
            switch (e.Key)
            {
                case Key.O: e.Handled = true; await CommandAsync(OpenPdfAsync); return;
                case Key.N: e.Handled = true; await CommandAsync(NewPdfAsync); return;
                case Key.S: e.Handled = true; await CommandAsync(async () => { await SavePdfAsync(chooseLocation: shift); }); return;
                case Key.P: e.Handled = true; await CommandAsync(ShowPrintPreviewAsync); return;
                case Key.F: e.Handled = true; ShowSearch(); return;
                case Key.H: e.Handled = true; await CommandAsync(ShowHistoryAsync); return;
                case Key.W: e.Handled = true; await CommandAsync(CloseActiveTabAsync); return;
                case Key.Tab: CycleTab(shift ? -1 : 1); break;
                case Key.Z when !inputFocused:
                    StepThroughHistory(shift ? 1 : -1);
                    break;
                case Key.Y when !inputFocused: StepThroughHistory(1); break;
                case Key.C when !inputFocused && _selectionText.Length > 0:
                    e.Handled = true;
                    if (Clipboard is not null) await Clipboard.SetTextAsync(_selectionText);
                    return;
                case Key.D0 or Key.NumPad0: SetZoom(ZoomMode.Manual); break;
                case Key.OemPlus or Key.Add: SetZoom(ZoomMode.Manual, _zoom * 1.2); break;
                case Key.OemMinus or Key.Subtract: SetZoom(ZoomMode.Manual, _zoom / 1.2); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_tool != EditTool.Read) SetTool(EditTool.Read);
            else if (SearchBar.IsVisible) CloseSearch();
            else return;
            e.Handled = true;
        }
        else if (!inputFocused && _file is not null && e.Key is Key.PageUp or Key.PageDown)
        {
            ScrollScreen(e.Key == Key.PageDown ? 1 : -1);
            e.Handled = true;
        }
    }

    private Task ShowShortcutsAsync() => MessageAsync(Translate("Shortcuts"), Translate("ShortcutsHelp"));
}
