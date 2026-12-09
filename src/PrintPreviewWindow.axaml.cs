using Avalonia.Controls;
using Avalonia.Media.Imaging;
using static Paperline.Localization;

namespace Paperline;

internal sealed partial class PrintPreviewWindow : Window
{
    private readonly PdfFile _file;
    private readonly string _name;
    private readonly CancellationTokenSource _lifetime = new();
    private int _page;
    private int _renderRevision;
    private bool _closed;
    private bool _rendering;
    private bool _printing;
    private PageImage? _pageImage;
    private WriteableBitmap? _bitmap;
    private WriteableBitmap? _grayscaleBitmap;

    internal PrintPreviewWindow(PdfFile file, string name, int page)
    {
        _file = file;
        _name = name;
        _page = page;
        InitializeComponent();
        DocumentName.Text = name;
        InitializePrintSettings();
        Opened += async (_, _) => await Task.WhenAll(ShowPageAsync(page), LoadPrintersAsync());
        Previous.Click += async (_, _) => await MovePageAsync(-1);
        Next.Click += async (_, _) => await MovePageAsync(1);
        CancelPreview.Click += (_, _) => Close();
        SendToPrinter.Click += async (_, _) => await PrintAsync();
        Closing += (_, args) => args.Cancel = _printing;
        Closed += (_, _) =>
        {
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            ClearImage();
        };
    }

    private Task MovePageAsync(int direction) =>
        AdjacentPage(direction) is int target ? ShowPageAsync(target) : Task.CompletedTask;

    private int? AdjacentPage(int direction)
    {
        if (_selectedPages is not { } pages)
        {
            var target = _page + direction;
            return target >= 0 && target < _file.Info.PageCount ? target : null;
        }
        var index = Array.BinarySearch(pages, _page) + direction;
        return index >= 0 && index < pages.Length ? pages[index] : null;
    }

    private async Task ShowPageAsync(int page)
    {
        var revision = ++_renderRevision;
        _page = page;
        _rendering = true;
        PageLabel.Text = Translate("PrintPageOf", page + 1, _file.Info.PageCount);
        ClearImage();
        UpdateButtons();
        PreviewMessage.Text = Translate("PrintRendering");
        PreviewMessage.IsVisible = true;
        try
        {
            var image = await Task.Run(() => PdfDocument.Read(_file,
                document => document.Render(page, 0, 1500, 1500, 1, printing: true)));
            if (_closed || revision != _renderRevision) return;
            _pageImage = image;
            UpdateSheet();
            PreviewMessage.IsVisible = false;
        }
        catch (Exception exception)
        {
            if (!_closed && revision == _renderRevision) PreviewMessage.Text = exception.Message;
        }
        finally
        {
            if (!_closed && revision == _renderRevision)
            {
                _rendering = false;
                UpdateButtons();
            }
        }
    }

    private void UpdateSheet()
    {
        var page = _file.PageSizes[_page];
        var choices = _deviceControls.Select(control => control.Input.SelectedItem).OfType<PrinterChoice>().ToArray();
        var guess = choices.Select(choice => choice.Paper).OfType<PrintSheet>().FirstOrDefault(
            _settings.DefaultPaper ?? new PrintSheet(page));
        if (choices.FirstOrDefault(choice => choice.Landscape is not null)?.Landscape is bool landscape)
            guess = guess.InOrientation(landscape);
        var reversed = choices.Any(choice => choice.Reverse);
        if (reversed) guess = guess.Reversed();
        var duplex = choices.Any(choice => choice.Duplex);
        var pagePosition = _selectedPages is null ? _page : Array.BinarySearch(_selectedPages, _page);
        SheetSideLabel.IsVisible = duplex && pagePosition >= 0;
        if (SheetSideLabel.IsVisible) SheetSideLabel.Text = Translate(pagePosition % 2 == 0 ? "PrintFront" : "PrintBack");

        Bitmap? bitmap = null;
        if (_pageImage is { } image)
        {
            var grayscale = SelectedColor == PrintColorMode.Monochrome ||
                (SelectedColor == PrintColorMode.PrinterDefault && _settings.Color?.DefaultMonochrome == true);
            bitmap = grayscale
                ? _grayscaleBitmap ??= PdfCanvas.ToBitmap(image.InGrayscale())
                : _bitmap ??= PdfCanvas.ToBitmap(image);
        }
        PreviewSheet.Update(bitmap, _measuredSheet ?? guess, page, SelectedScaling, reversed);
    }

    private async Task PrintAsync()
    {
        if (_printing || _inProperties || BuildPrintOptions() is not { } options || !_rangeValid || _readingPrinter) return;
        _printing = true;
        UpdateButtons();
        PrintMessage.Text = Translate("PrintPreparing");
        PrintMessage.IsVisible = true;
        var sent = false;
        try
        {
            if (OperatingSystem.IsWindows())
                sent = await Task.Run(() => WindowsPdfPrinter.Print(_file, _name, options));
            else
            {
                await CupsPdfPrinter.PrintAsync(_file, _name, options);
                sent = true;
            }
            PrintMessage.IsVisible = false;
        }
        catch (Exception exception)
        {
            PrintMessage.Text = exception.Message;
        }
        finally
        {
            _printing = false;
            UpdateButtons();
        }
        if (sent) Close(true);
    }

    private void UpdateButtons()
    {
        var available = !_printing && !_inProperties;
        SettingsScroller.IsEnabled = available;
        Previous.IsEnabled = available && !_rendering && AdjacentPage(-1) is not null;
        Next.IsEnabled = available && !_rendering && AdjacentPage(1) is not null;
        SendToPrinter.IsEnabled = available && !_rendering && _pageImage is not null && _rangeValid &&
            !_readingPrinter && _printer.SelectedItem is string;
        CancelPreview.IsEnabled = !_printing;
    }

    private void ClearImage()
    {
        var page = _file.PageSizes[_page];
        PreviewSheet.Update(null, new PrintSheet(page), page, PrintScaling.Fit);
        _bitmap?.Dispose();
        _grayscaleBitmap?.Dispose();
        _bitmap = _grayscaleBitmap = null;
        _pageImage = null;
    }
}
