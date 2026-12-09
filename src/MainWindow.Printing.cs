using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private async Task ShowPrintPreviewAsync()
    {
        if (_activeTab is not { } tab) return;
        var file = tab.File;
        if (!file.Info.CanPrint)
        {
            await MessageAsync(Translate("PrintPreview"), Translate("PrintRestricted"));
            return;
        }

        var preview = new PrintPreviewWindow(file, tab.Name, _page,
            owner => PrintPdfAsync(owner, file, tab.Name))
        {
            Icon = Icon,
            Width = Math.Clamp(Bounds.Width - 48, 380, 780),
            Height = Math.Clamp(Bounds.Height - 54, 360, 840)
        };
        if (await preview.ShowDialog<bool>(this)) _status = Translate("PrintSent");
    }

    private async Task<bool> PrintPdfAsync(Window owner, PdfFile file, string name)
    {
        var (printers, defaultPrinter) = OperatingSystem.IsWindows()
            ? await Task.Run(WindowsPdfPrinter.GetPrinters)
            : OperatingSystem.IsLinux()
                ? await CupsPdfPrinter.GetPrintersAsync()
                : throw new PdfException(Translate("PrintUnavailable"));
        if (printers.Length == 0) throw new PdfException(Translate("PrintNoPrinters"));

        var options = await ChoosePrintOptionsAsync(owner, file.Info.PageCount, printers, defaultPrinter);
        if (options is null) return false;
        if (OperatingSystem.IsWindows())
            return await Task.Run(() => WindowsPdfPrinter.Print(file, name, options));
        await CupsPdfPrinter.PrintAsync(file, name, options);
        return true;
    }

    private async Task<PdfPrintOptions?> ChoosePrintOptionsAsync(Window owner, int pageCount, string[] printers, string? defaultPrinter)
    {
        var preferred = printers.FirstOrDefault(name => string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase));
        var printer = new ComboBox
        {
            Name = "PrintPrinterChoice",
            ItemsSource = printers,
            SelectedItem = preferred ?? printers[0],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var pages = new TextBox { Name = "PrintPages", Watermark = Translate("PrintAllPages") };
        var copies = new NumericUpDown
        {
            Minimum = 1, Maximum = 999, Increment = 1, Value = 1,
            FormatString = "0", ParsingNumberStyle = NumberStyles.Integer
        };
        var scaling = new ComboBox
        {
            ItemsSource = new[]
            {
                Translate("PrintPrinterDefault"), Translate("PrintFit"), Translate("PrintShrink"), Translate("PrintActualSize")
            },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var fields = new StackPanel { Spacing = 9 };
        var advancedFields = new StackPanel { Spacing = 9 };
        var advanced = new Expander
        {
            Header = Translate("PrintMoreSettings"),
            Content = advancedFields,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsVisible = false
        };
        var properties = DialogButton(Translate("PrintProperties"));
        properties.IsVisible = false;
        var notice = DialogText("");
        notice.Classes.Add("muted");
        notice.IsVisible = false;
        var error = DialogText("");
        error.IsVisible = false;
        var content = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                PrintField("PrintPrinter", printer),
                PrintField("Pages", pages), DialogText(Translate("PageRangeHint", pageCount)),
                PrintField("PrintCopies", copies), notice, fields,
                PrintField("PrintScaling", scaling), properties, advanced, error
            }
        };
        var cancel = DialogButton(Translate("Cancel"));
        var print = DialogButton(Translate("Print"), primary: true);
        var dialog = Dialog(Translate("Print"), new ScrollViewer
        {
            MaxHeight = Math.Max(230, owner.Bounds.Height - 110),
            Content = content
        }, cancel, print);
        dialog.Width = Math.Clamp(owner.Bounds.Width, 420, 560);
        print.IsEnabled = false;

        using var lifetime = new CancellationTokenSource();
        CancellationTokenSource? loading = null;
        var settings = new PrinterSettings([]);
        var controls = new List<(PrinterOption Option, ComboBox Input)>();

        Dictionary<string, string> SelectedOverrides()
        {
            var overrides = new Dictionary<string, string>();
            foreach (var (option, input) in controls)
            {
                if (input.SelectedItem is PrinterChoice { Value.Length: > 0 } choice && choice.Value != option.Default)
                    overrides[option.Key] = choice.Value;
            }
            return overrides;
        }

        void ShowSettings(PrinterSettings loaded)
        {
            settings = loaded;
            controls.Clear();
            fields.Children.Clear();
            advancedFields.Children.Clear();
            foreach (var option in loaded.Options)
            {
                var current = option.Choices.FirstOrDefault(choice => choice.Value == option.Default);
                var available = current is null
                    ? option.Choices.Prepend(new PrinterChoice("", Translate("PrintPrinterDefault"))).ToArray()
                    : option.Choices;
                var input = new ComboBox
                {
                    ItemsSource = available, SelectedItem = current ?? available[0],
                    IsEnabled = available.Length > 1, HorizontalAlignment = HorizontalAlignment.Stretch
                };
                controls.Add((option, input));
                var panel = option.Advanced ? advancedFields : fields;
                panel.Children.Add(LabeledPrintField(option.Label, input));
            }
            properties.IsVisible = OperatingSystem.IsWindows() && loaded.DeviceMode is not null;
            advanced.IsVisible = advancedFields.Children.Count > 0;
        }

        async Task LoadPrinterAsync()
        {
            if (printer.SelectedItem is not string destination) return;
            loading?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            loading = request;
            print.IsEnabled = false;
            ShowSettings(new PrinterSettings([]));
            notice.Text = Translate("PrintReadingSettings");
            notice.IsVisible = true;
            try
            {
                var loaded = OperatingSystem.IsWindows()
                    ? await Task.Run(() => WindowsPdfPrinter.GetSettings(destination), request.Token)
                    : await CupsPdfPrinter.GetSettingsAsync(destination, request.Token);
                if (request.IsCancellationRequested) return;
                ShowSettings(loaded);
                notice.IsVisible = false;
            }
            catch (Exception) when (request.IsCancellationRequested) { }
            catch (Exception)
            {
                notice.Text = Translate("PrintSettingsUnavailable");
            }
            finally
            {
                if (ReferenceEquals(loading, request)) loading = null;
                if (!request.IsCancellationRequested) print.IsEnabled = true;
            }
        }

        properties.Click += async (_, _) =>
        {
            if (printer.SelectedItem is not string destination || settings.DeviceMode is not { } mode ||
                dialog.TryGetPlatformHandle() is not { Handle: not 0 } handle) return;
            try
            {
                error.IsVisible = false;
                var overrides = SelectedOverrides();
                properties.IsEnabled = print.IsEnabled = false;
                await Task.Yield();
                if (lifetime.IsCancellationRequested) return;
                if (WindowsPdfPrinter.ShowProperties(handle.Handle, destination, mode, overrides) is { } changed)
                    ShowSettings(changed);
            }
            catch (Exception exception)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
            }
            finally
            {
                if (!lifetime.IsCancellationRequested) properties.IsEnabled = print.IsEnabled = true;
            }
        };
        dialog.Opened += async (_, _) => await LoadPrinterAsync();
        printer.SelectionChanged += async (_, _) => await LoadPrinterAsync();
        dialog.Closed += (_, _) => lifetime.Cancel();
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close();
        print.Click += (_, _) =>
        {
            try
            {
                var input = pages.Text?.Trim() ?? "";
                var selectedPages = input.Length == 0 ? null : ParsePages(input, pageCount);
                var range = string.Concat(input.Replace('–', '-').Where(character => !char.IsWhiteSpace(character)));
                if (printer.SelectedItem is string destination && copies.Value is { } count)
                    dialog.Close(new PdfPrintOptions(destination, selectedPages, range, (int)count,
                        (PrintScaling)scaling.SelectedIndex, SelectedOverrides(), settings.DeviceMode));
            }
            catch (PdfException exception)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
                pages.Focus();
            }
        };

        return await dialog.ShowDialog<PdfPrintOptions?>(owner);
    }

    private static Control PrintField(string label, Control input) => LabeledPrintField(Translate(label), input);

    private static Control LabeledPrintField(string label, Control input)
    {
        AutomationProperties.SetName(input, label);
        return new StackPanel { Spacing = 4, Children = { DialogText(label), input } };
    }
}
