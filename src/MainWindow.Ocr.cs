using Avalonia.Automation;
using Avalonia.Controls;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private async Task RecognizeTextAsync()
    {
        if (_file is not { Info.CanEdit: true } file) return;
        var scope = new ComboBox
        {
            ItemsSource = new[] { Translate("OcrCurrentPage", _page + 1), Translate("OcrAllPages") },
            SelectedIndex = 0
        };
        AutomationProperties.SetName(scope, Translate("OcrScope"));
        var cancel = DialogButton(Translate("Cancel"));
        var start = DialogButton(Translate("OcrStart"), primary: true);
        var options = Dialog(Translate("OcrTitle"), new StackPanel
        {
            Spacing = 9,
            Children = { DialogText(Translate("OcrHelp")), scope }
        }, cancel, start);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => options.Close();
        start.Click += (_, _) => options.Close(scope.SelectedIndex);
        if (await options.ShowDialog<int?>(this) is not int selection) return;

        var first = selection == 0 ? _page : 0;
        var count = selection == 0 ? 1 : file.Info.PageCount;
        var recognized = await RunOcrAsync(file, first, count);
        if (recognized is null) return;
        if (recognized.Count == 0)
        {
            _status = Translate("OcrNoText");
            return;
        }

        var action = recognized.Count == 1 ? new UiMessage("OcrTextAddedOne") : new UiMessage("OcrTextAdded", recognized.Count);
        await ApplyEditAsync(action, (document, page) =>
        {
            document.AddOcrLayers(recognized);
            return page;
        }, includePageInHistory: false);
    }

    private async Task<IReadOnlyList<OcrPage>?> RunOcrAsync(PdfFile file, int first, int count)
    {
        using var cancellation = new CancellationTokenSource();
        var status = DialogText(Translate("OcrWorking", 1, count));
        var progress = new ProgressBar { Height = 8, Maximum = count };
        AutomationProperties.SetName(progress, Translate("OcrProgress"));
        var cancel = DialogButton(Translate("Cancel"));
        var window = Dialog(Translate("OcrTitle"), new StackPanel
        {
            Spacing = 12,
            Children = { status, progress }
        }, cancel);
        cancel.IsCancel = true;
        var finished = false;
        void CancelScan()
        {
            cancellation.Cancel();
            cancel.IsEnabled = false;
            status.Text = Translate("OcrCancelling");
        }
        cancel.Click += (_, _) => CancelScan();
        window.Closing += (_, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            CancelScan();
        };
        var report = new Progress<int>(done =>
        {
            if (finished || cancellation.IsCancellationRequested) return;
            progress.Value = done;
            status.Text = Translate("OcrWorking", Math.Min(done + 1, count), count);
        });
        var lifetime = window.ShowDialog(this);
        try
        {
            return await Task.Run(() => PdfOcr.Scan(file, first, count, report, cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _status = Translate("OcrCancelled");
            return null;
        }
        finally
        {
            finished = true;
            window.Close();
            await lifetime;
        }
    }
}
