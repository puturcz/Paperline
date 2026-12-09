namespace Paperline;

internal enum PrintScaling { PrinterDefault, Fit, Shrink, ActualSize }

internal sealed record PrinterChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

internal sealed record PrinterOption(string Key, string Label, PrinterChoice[] Choices, string? Default,
    bool Advanced = false);

internal sealed record PrinterSettings(PrinterOption[] Options, byte[]? DeviceMode = null);

internal sealed record PdfPrintOptions(string Printer, int[]? Pages, string PageRanges, int Copies,
    PrintScaling Scaling, IReadOnlyDictionary<string, string> Overrides, byte[]? DeviceMode);
