using Avalonia.Controls;
using Avalonia.Media.Imaging;
using static Paperline.Localization;

namespace Paperline;

internal sealed partial class PrintPreviewWindow : Window
{
    private readonly PdfFile _file;
    private readonly Func<Window, Task<bool>> _submit;
    private int _page;
    private bool _closed;
    private bool _printing;
    private WriteableBitmap? _bitmap;

    internal PrintPreviewWindow(PdfFile file, string name, int page, Func<Window, Task<bool>> submit)
    {
        _file = file;
        _submit = submit;
        InitializeComponent();
        DocumentName.Text = name;
        Opened += async (_, _) => await ShowPageAsync(page);
        Previous.Click += async (_, _) => await ShowPageAsync(_page - 1);
        Next.Click += async (_, _) => await ShowPageAsync(_page + 1);
        CancelPreview.Click += (_, _) => Close();
        ChoosePrinter.Click += async (_, _) => await PrintAsync();
        Closing += (_, args) => args.Cancel = _printing;
        Closed += (_, _) =>
        {
            _closed = true;
            ClearImage();
        };
    }

    private async Task ShowPageAsync(int page)
    {
        _page = page;
        PageLabel.Text = Translate("PrintPageOf", page + 1, _file.Info.PageCount);
        Previous.IsEnabled = Next.IsEnabled = ChoosePrinter.IsEnabled = false;
        ClearImage();
        PreviewMessage.Text = Translate("PrintRendering");
        PreviewMessage.IsVisible = true;
        try
        {
            var image = await Task.Run(() => PdfDocument.Read(_file,
                document => document.Render(page, 0, 1300, 1300, 1, printing: true)));
            if (_closed) return;
            _bitmap = PdfCanvas.ToBitmap(image);
            PreviewImage.Source = _bitmap;
            PreviewMessage.IsVisible = false;
        }
        catch (Exception exception)
        {
            if (!_closed) PreviewMessage.Text = exception.Message;
        }
        finally
        {
            if (!_closed) UpdateButtons();
        }
    }

    private async Task PrintAsync()
    {
        _printing = true;
        UpdateButtons();
        PrintMessage.Text = Translate("PrintPreparing");
        PrintMessage.IsVisible = true;
        var sent = false;
        try
        {
            sent = await _submit(this);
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
        Previous.IsEnabled = !_printing && _page > 0;
        Next.IsEnabled = !_printing && _page + 1 < _file.Info.PageCount;
        ChoosePrinter.IsEnabled = !_printing && _bitmap is not null;
        CancelPreview.IsEnabled = !_printing;
    }

    private void ClearImage()
    {
        PreviewImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
