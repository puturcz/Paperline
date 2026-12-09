using Avalonia;

namespace Paperline;

internal enum PrintScaling { PrinterDefault, Fit, Shrink, ActualSize }
internal enum PrintColorMode { PrinterDefault, Color, Monochrome }

internal sealed record PrinterChoice(string Value, string Label, PrintSheet? Paper = null,
    bool? Landscape = null, bool Duplex = false, bool Reverse = false)
{
    public override string ToString() => Label;
}

internal sealed record PrinterOption(string Key, string Label, PrinterChoice[] Choices, string? Default,
    bool Advanced = false);

internal sealed record PrinterColorSettings(bool SupportsColor, bool DefaultMonochrome, string? DriverKey = null,
    string? ColorValue = null, string? MonochromeValue = null);

internal sealed record PrinterSettings(PrinterOption[] Options, byte[]? DeviceMode = null,
    PrinterColorSettings? Color = null, PrintSheet? DefaultPaper = null);

internal sealed record PdfPrintOptions(string Printer, int[]? Pages, string PageRanges, int Copies,
    PrintScaling Scaling, IReadOnlyDictionary<string, string> Overrides, byte[]? DeviceMode,
    PrintColorMode Color = PrintColorMode.PrinterDefault);

internal readonly record struct PrintSheet(PageSize Size, Thickness Margins = default)
{
    internal Rect PrintableArea => new(Margins.Left, Margins.Top,
        Math.Max(1, Size.Width - Margins.Left - Margins.Right),
        Math.Max(1, Size.Height - Margins.Top - Margins.Bottom));

    internal PrintSheet InOrientation(bool landscape)
    {
        if ((Size.Width > Size.Height) == landscape) return this;
        return new PrintSheet(new PageSize(Size.Height, Size.Width),
            new Thickness(Margins.Bottom, Margins.Left, Margins.Top, Margins.Right));
    }

    internal Rect Place(PageSize page, PrintScaling scaling)
    {
        var area = PrintableArea;
        var fit = Math.Min(area.Width / page.Width, area.Height / page.Height);
        var factor = scaling switch
        {
            PrintScaling.Fit => fit,
            PrintScaling.ActualSize => 1,
            _ => Math.Min(1, fit)
        };
        var width = page.Width * factor;
        var height = page.Height * factor;
        return new Rect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    internal PrintSheet Reversed() =>
        new(Size, new Thickness(Margins.Right, Margins.Bottom, Margins.Left, Margins.Top));
}
