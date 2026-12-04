using Avalonia.Automation;
using Avalonia.Controls;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private const long HistoryBudget = 128L * 1024 * 1024;
    private const int HistoryLimit = 20;
    private sealed record Revision(PdfFile File, int Page, UiMessage Action, int? ActionPage = null);

    private void StepThroughHistory(int direction)
    {
        if (_busy || _activeTab is not { } tab) return;
        RestoreRevision(tab.HistoryIndex + direction, Translate(direction < 0 ? Translate("Undone") : Translate("Redone")));
    }

    private void RestoreRevision(int index, string status)
    {
        if (_activeTab is not { } tab || index < 0 || index >= tab.History.Count || index == tab.HistoryIndex) return;
        var current = tab.File;
        tab.History[tab.HistoryIndex] = tab.History[tab.HistoryIndex] with { Page = _page };
        tab.HistoryIndex = index;
        tab.RefreshCaption();
        var revision = tab.History[index];
        SetTool(EditTool.Read);
        _status = status;
        LoadRevision(revision.Page,
            preservePosition: revision.Page == _page && revision.File.Info.PageCount == current.Info.PageCount);
    }

    private async Task ApplyEditAsync(UiMessage action, Func<PdfDocument, int, int> edit, bool includePageInHistory = true)
    {
        if (_activeTab is not { } tab) return;
        var current = tab.File;
        var page = _page;
        var result = await Task.Run(() => PdfDocument.Edit(current, document => edit(document, page)));

        var history = tab.History;
        history[tab.HistoryIndex] = history[tab.HistoryIndex] with { Page = page };
        var next = tab.HistoryIndex + 1;
        history.RemoveRange(next, history.Count - next);
        history.Add(new Revision(result.File, result.Page, action, includePageInHistory ? result.Page + 1 : null));
        tab.HistoryIndex = next;

        var historySize = history.Take(tab.HistoryIndex).Sum(revision => (long)revision.File.Bytes.Length);
        while (tab.HistoryIndex > 1 && (tab.HistoryIndex > HistoryLimit || historySize > HistoryBudget))
        {
            historySize -= history[0].File.Bytes.Length;
            history.RemoveAt(0);
            tab.HistoryIndex--;
        }

        tab.RefreshCaption();
        _status = action.Text;
        LoadRevision(result.Page,
            preservePosition: page == result.Page && current.Info.PageCount == result.File.Info.PageCount);
    }

    private async Task ShowHistoryAsync()
    {
        if (_activeTab is not { } tab) return;
        var current = tab.History.Count - 1 - tab.HistoryIndex;
        var actions = tab.History.Select((revision, index) =>
        {
            var action = revision.Action.Text;
            if (revision.ActionPage is int page) action = Translate("ActionOnPage", action, page);
            return index == tab.HistoryIndex ? Translate("CurrentRevision", action) : action;
        }).Reverse().ToArray();
        var list = new ListBox
        {
            ItemsSource = actions,
            SelectedIndex = current,
            Height = Math.Clamp(actions.Length * 34 + 8, 92, 350)
        };
        AutomationProperties.SetName(list, Translate("DocumentVersions"));

        var cancel = DialogButton(Translate("Close"));
        var restore = DialogButton(Translate("RestoreVersion"), primary: true);
        restore.IsEnabled = false;
        var dialog = Dialog(Translate("ChangeHistory"), list, cancel, restore);
        dialog.Opened += (_, _) => list.ScrollIntoView(current);
        list.SelectionChanged += (_, _) => restore.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex != current;
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close();
        restore.Click += (_, _) => dialog.Close(actions.Length - 1 - list.SelectedIndex);

        if (await dialog.ShowDialog<int?>(this) is int target)
            RestoreRevision(target, Translate("VersionRestored"));
    }
}
