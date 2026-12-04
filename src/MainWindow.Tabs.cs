using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Paperline;

public sealed partial class MainWindow
{
    private sealed class DocumentTab(PdfFile file, string name, SaveTarget? target, UiMessage initialAction)
        : INotifyPropertyChanged
    {
        public string Name { get; private set; } = name;
        internal SaveTarget? Target { get; private set; } = target;
        private WeakReference<PdfFile>? _savedFile = target is null ? null : new(file);

        internal List<Revision> History { get; } = [new(file, 0, initialAction)];
        internal int HistoryIndex { get; set; }
        internal PdfFile File => History[HistoryIndex].File;
        public bool HasUnsavedChanges => _savedFile is null || !_savedFile.TryGetTarget(out var saved)
            || !ReferenceEquals(File, saved);
        internal int Page { get; set; }
        internal ZoomMode ZoomMode { get; set; } = ZoomMode.FitWidth;
        internal double Zoom { get; set; } = 1;
        internal bool TwoPageView { get; set; }
        internal ScrollAnchor? ViewPosition { get; set; }
        public string Caption => HasUnsavedChanges ? $"{Name} •" : Name;
        public string Location => Target?.LocalPath ?? Name;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void MarkSaved(SaveTarget destination, PdfFile revision)
        {
            Target = destination;
            Name = destination.Name;
            _savedFile = new(revision);
            RefreshCaption();
            PropertyChanged?.Invoke(this, new(nameof(Name)));
            PropertyChanged?.Invoke(this, new(nameof(Location)));
        }

        internal void RefreshCaption()
        {
            PropertyChanged?.Invoke(this, new(nameof(Caption)));
            PropertyChanged?.Invoke(this, new(nameof(HasUnsavedChanges)));
        }
    }

    private readonly ObservableCollection<DocumentTab> _tabs = [];
    private DocumentTab? _activeTab;
    private PdfFile? _file => _activeTab?.File;
    private string _fileName => _activeTab?.Name ?? "";
    private int _page => _activeTab?.Page ?? 0;

    private void BindTabs()
    {
        PdfTabs.ItemsSource = _tabs;
        PdfTabs.SelectionChanged += (_, _) =>
        {
            if (PdfTabs.SelectedItem is DocumentTab tab) SelectTab(tab);
        };
    }

    private void AddTab(PdfFile file, string name, SaveTarget? target = null, UiMessage? initialAction = null)
    {
        var action = initialAction ?? new UiMessage(target is null ? "CreatedBlankPdf" : "OpenedPdf");
        if (target is null)
        {
            var title = Path.GetFileNameWithoutExtension(name);
            for (var number = 2; _tabs.Any(tab => tab.Name == name); number++) name = $"{title} ({number}).pdf";
        }
        var tab = new DocumentTab(file, name, target, action);
        _tabs.Add(tab);
        SelectTab(tab);
    }

    private void SelectTab(DocumentTab? tab)
    {
        if (ReferenceEquals(_activeTab, tab)) return;
        if (_activeTab is { } previous)
        {
            previous.ZoomMode = _zoomMode;
            previous.Zoom = _zoom;
            previous.ViewPosition = _layoutAnchor ?? (_pageBounds.Length == 0 ? null
                : CaptureCursorAnchor(new Point(DocumentScroll.Viewport.Width / 2, 0)));
        }

        _activeTab = tab;
        PdfTabs.SelectedItem = tab;
        CloseSearch();
        SetTool(EditTool.Read);
        if (tab is null)
        {
            ShowPages(false);
            ShowTools(false);
            ResetReader();
            RefreshPageList();
            UpdateCommands();
            return;
        }

        _zoomMode = tab.ZoomMode;
        _zoom = tab.Zoom;
        LoadRevision(tab.Page, restoredPosition: tab.ViewPosition);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(tab, _activeTab)) PdfTabs.ScrollIntoView(tab);
        }, DispatcherPriority.Loaded);
    }

    private void CycleTab(int step)
    {
        if (_busy || _tabs.Count < 2) return;
        var next = (_tabs.IndexOf(_activeTab!) + step + _tabs.Count) % _tabs.Count;
        SelectTab(_tabs[next]);
    }

    private async void OnCloseTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DocumentTab tab }) await CommandAsync(() => CloseTabAsync(tab));
    }

    private Task CloseActiveTabAsync() => _activeTab is { } tab ? CloseTabAsync(tab) : Task.CompletedTask;

    private async Task CloseTabAsync(DocumentTab tab)
    {
        if (!await MayCloseTabAsync(tab)) return;
        if (ReferenceEquals(_activeTab, tab))
        {
            var index = _tabs.IndexOf(tab);
            SelectTab(_tabs.Count == 1 ? null : _tabs[index + (index == _tabs.Count - 1 ? -1 : 1)]);
        }
        _tabs.Remove(tab);
    }

    private async Task<bool> MayCloseAllTabsAsync()
    {
        foreach (var tab in _tabs)
        {
            if (!await MayCloseTabAsync(tab)) return false;
        }
        return true;
    }

    private async Task<bool> MayCloseTabAsync(DocumentTab tab)
    {
        if (!tab.HasUnsavedChanges) return true;
        return await AskToSaveAsync(tab) switch
        {
            SaveChoice.Discard => true,
            SaveChoice.Save => await SaveTabAsync(tab),
            _ => false
        };
    }
}
