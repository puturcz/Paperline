using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using static Paperline.Localization;

namespace Paperline;

internal sealed record PdfPrintOptions(string Printer, int[]? Pages, string PageRanges, int Copies);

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

        var printer = new ComboBox
        {
            Name = "PrintPrinterChoice",
            ItemsSource = printers,
            SelectedItem = defaultPrinter ?? printers[0],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var pages = new TextBox { Name = "PrintPages", Watermark = Translate("PrintAllPages") };
        var copies = new NumericUpDown
        {
            Minimum = 1, Maximum = 999, Increment = 1, Value = 1,
            FormatString = "0", ParsingNumberStyle = NumberStyles.Integer
        };
        AutomationProperties.SetName(printer, Translate("PrintPrinter"));
        AutomationProperties.SetName(pages, Translate("Pages"));
        AutomationProperties.SetName(copies, Translate("PrintCopies"));

        var error = DialogText("");
        error.IsVisible = false;
        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                DialogText(Translate("PrintPrinter")), printer,
                DialogText(Translate("Pages")), pages, DialogText(Translate("PageRangeHint", file.Info.PageCount)),
                DialogText(Translate("PrintCopies")), copies, error
            }
        };
        var cancel = DialogButton(Translate("Cancel"));
        var print = DialogButton(Translate("Print"), primary: true);
        var dialog = Dialog(Translate("Print"), content, cancel, print);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close();
        print.Click += (_, _) =>
        {
            try
            {
                var input = pages.Text?.Trim() ?? "";
                var selectedPages = input.Length == 0 ? null : ParsePages(input, file.Info.PageCount);
                var range = string.Concat(input.Replace('–', '-').Where(character => !char.IsWhiteSpace(character)));
                if (printer.SelectedItem is string destination && copies.Value is { } count)
                    dialog.Close(new PdfPrintOptions(destination, selectedPages, range, (int)count));
            }
            catch (PdfException exception)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
                pages.Focus();
            }
        };

        var options = await dialog.ShowDialog<PdfPrintOptions?>(owner);
        if (options is null) return false;
        if (OperatingSystem.IsWindows())
            return await Task.Run(() => WindowsPdfPrinter.Print(file, name, options));
        await CupsPdfPrinter.PrintAsync(file, name, options);
        return true;
    }
}
