using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private async Task ShowPrintPreviewAsync()
    {
        if (_activeTab is not { } tab) return;
        if (!tab.File.Info.CanPrint)
        {
            await MessageAsync(Translate("PrintPreview"), Translate("PrintRestricted"));
            return;
        }

        var preview = new PrintPreviewWindow(tab.File, tab.Name, _page)
        {
            Icon = Icon,
            Width = Math.Clamp(Bounds.Width - 48, 650, 1140),
            Height = Math.Clamp(Bounds.Height - 54, 390, 860)
        };
        if (await preview.ShowDialog<bool>(this)) _status = Translate("PrintSent");
    }
}
