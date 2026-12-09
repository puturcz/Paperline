using System.Runtime.InteropServices;
using System.Globalization;
using static Paperline.Localization;

namespace Paperline;

internal static partial class CupsPdfPrinter
{
    internal static async Task<PrinterSettings> GetSettingsAsync(string printer, CancellationToken cancellation)
    {
        PrinterOption[] ppd;
        try
        {
            var result = await RunAsync("lpoptions", ["-p", printer, "-l"], cancellation: cancellation);
            ppd = result.ExitCode == 0 ? ParseOptions(result.Output) : [];
        }
        catch (PdfException) { ppd = []; }

        var options = ppd.Length > 0
            ? ppd.ToList()
            : (await Task.Run(() => ReadIppOptions(printer), cancellation).WaitAsync(cancellation)).ToList();
        if (!options.Any(option => option.Key is "Orientation" or "orientation-requested"))
            options.Add(new("orientation-requested", Translate("PrintOrientation"),
                new[] { "3", "4", "5", "6" }.Select(value => new PrinterChoice(value, ChoiceLabel("orientation-requested", value))).ToArray(), null));
        return new PrinterSettings(options.ToArray());
    }

    internal static PrinterOption[] ParseOptions(string listing)
    {
        var options = new List<PrinterOption>();
        foreach (var line in listing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0) continue;
            var header = line[..separator].Split('/', 2, StringSplitOptions.TrimEntries);
            var key = header[0];
            if (key.Length == 0 || !key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ||
                key is "PageRegion" or "print-scaling" or "fit-to-page" or "copies" or "page-ranges") continue;

            var choices = new List<PrinterChoice>();
            string? selected = null;
            var values = line[(separator + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var marked in values)
            {
                var value = marked.TrimStart('*');
                if (value.Length == 0 || value.Equals("Custom", StringComparison.OrdinalIgnoreCase) ||
                    value.StartsWith("Custom.", StringComparison.OrdinalIgnoreCase) ||
                    value.Any(character => character is '=' or '{' or '}')) continue;
                choices.Add(new(value, ChoiceLabel(key, value)));
                if (marked[0] == '*') selected = value;
            }
            if (choices.Count == 0) continue;
            var main = MainLabel(key);
            var label = main ?? (header.Length > 1 && header[1].Length > 0 ? header[1] : key);
            options.Add(new(key, label, choices.DistinctBy(choice => choice.Value).ToArray(), selected, Advanced: main is null));
        }
        return options.DistinctBy(option => option.Key).ToArray();
    }

    private static string? MainLabel(string key) => key switch
    {
        "PageSize" or "media" => Translate("PrintPaperSize"),
        "Orientation" or "orientation-requested" => Translate("PrintOrientation"),
        "Duplex" or "JCLDuplex" or "sides" => Translate("PrintSides"),
        _ => null
    };

    private static string ChoiceLabel(string key, string value)
    {
        if (key == "orientation-requested")
        {
            return value switch
            {
                "3" => Translate("PrintPortrait"), "4" => Translate("PrintLandscape"),
                "5" => Translate("PrintReverseLandscape"), "6" => Translate("PrintReversePortrait"), _ => value
            };
        }
        if (key == "Orientation")
        {
            if (value.Equals("Portrait", StringComparison.OrdinalIgnoreCase)) return Translate("PrintPortrait");
            if (value.Equals("Landscape", StringComparison.OrdinalIgnoreCase)) return Translate("PrintLandscape");
        }
        if (key is "Duplex" or "JCLDuplex" or "sides")
        {
            return StandardSides(value) switch
            {
                "one-sided" => Translate("PrintOneSided"),
                "two-sided-long-edge" => Translate("PrintLongEdge"),
                "two-sided-short-edge" => Translate("PrintShortEdge"),
                _ => value
            };
        }
        if (key == "print-quality")
        {
            return value switch { "3" => Translate("PrintDraft"), "4" => Translate("PrintNormal"), "5" => Translate("PrintHighQuality"), _ => value };
        }
        return value;
    }

    private static string? StandardSides(string value) => value.ToLowerInvariant() switch
    {
        "none" or "off" or "false" or "simplex" or "one-sided" => "one-sided",
        "duplexnotumble" or "two-sided-long-edge" => "two-sided-long-edge",
        "duplextumble" or "two-sided-short-edge" => "two-sided-short-edge",
        _ => null
    };

    // Queues with no PPD can still report their supported settings through IPP.
    private static unsafe PrinterOption[] ReadIppOptions(string printer)
    {
        if (!OperatingSystem.IsLinux()) return [];
        try
        {
            var parts = printer.Split('/', 2);
            var destination = cupsGetNamedDest(0, parts[0], parts.Length == 2 ? parts[1] : null);
            if (destination == 0) return [];
            try
            {
                var resource = stackalloc byte[1024];
                var http = cupsConnectDest(destination, 0, 2500, 0, resource, 1024, 0, 0);
                if (http == 0) return [];
                try
                {
                    httpSetTimeout(http, 3, 0, 0);
                    var info = cupsCopyDestInfo(http, destination);
                    if (info == 0) return [];
                    try { return ReadIppChoices(http, destination, info); }
                    finally { cupsFreeDestInfo(info); }
                }
                finally { httpClose(http); }
            }
            finally { cupsFreeDests(1, destination); }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) { return []; }
    }

    private static PrinterOption[] ReadIppChoices(nint http, nint destination, nint info)
    {
        (string Key, string Label)[] attributes =
        [
            ("media", "PrintPaperSize"), ("orientation-requested", "PrintOrientation"), ("sides", "PrintSides"),
            ("media-source", "PrintPaperSource"), ("media-type", "PrintPaperType"), ("output-bin", "PrintOutputBin"),
            ("printer-resolution", "PrintResolution"), ("print-quality", "PrintQuality"), ("print-color-mode", "PrintColorMode"),
            ("number-up", "PrintPagesPerSheet")
        ];
        var options = new List<PrinterOption>();
        var defaults = Marshal.PtrToStructure<CupsDestination>(destination);
        foreach (var (key, label) in attributes)
        {
            var supported = cupsFindDestSupported(http, destination, info, key);
            if (supported == 0) continue;
            var choices = Enumerable.Range(0, Math.Clamp(ippGetCount(supported), 0, 2048))
                .Select(index => ReadIppValue(supported, index)).OfType<string>()
                .Distinct().Select(value => new PrinterChoice(value, ChoiceLabel(key, value))).ToArray();
            if (choices.Length == 0) continue;
            var selected = Marshal.PtrToStringUTF8(cupsGetOption(key, defaults.OptionCount, defaults.Options)) ??
                ReadIppValue(cupsFindDestDefault(http, destination, info, key), 0);
            options.Add(new(key, Translate(label), choices, selected, Advanced: MainLabel(key) is null));
        }
        return options.ToArray();
    }

    private static string? ReadIppValue(nint attribute, int index)
    {
        if (attribute == 0) return null;
        switch (ippGetValueTag(attribute))
        {
            case 0x21 or 0x23: // integer and enum
                return ippGetInteger(attribute, index).ToString(CultureInfo.InvariantCulture);
            case 0x32: // resolution
                var x = ippGetResolution(attribute, index, out var y, out var units);
                var unit = units == 4 ? "dpcm" : "dpi";
                return x == y ? $"{x}{unit}" : $"{x}x{y}{unit}";
            default:
                return Marshal.PtrToStringUTF8(ippGetString(attribute, index, 0));
        }
    }

    private const string CupsLibrary = "libcups.so.2";

    [StructLayout(LayoutKind.Sequential)]
    private struct CupsDestination
    {
        public nint Name, Instance;
        public int IsDefault, OptionCount;
        public nint Options;
    }

    [DllImport(CupsLibrary)] private static extern nint cupsGetNamedDest(nint http,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string? instance);
    [DllImport(CupsLibrary)] private static extern unsafe nint cupsConnectDest(nint destination, uint flags, int milliseconds,
        nint cancel, byte* resource, nuint resourceSize, nint callback, nint context);
    [DllImport(CupsLibrary)] private static extern void httpSetTimeout(nint http, double seconds, nint callback, nint context);
    [DllImport(CupsLibrary)] private static extern nint cupsCopyDestInfo(nint http, nint destination);
    [DllImport(CupsLibrary)] private static extern nint cupsFindDestSupported(nint http, nint destination, nint info,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string option);
    [DllImport(CupsLibrary)] private static extern nint cupsFindDestDefault(nint http, nint destination, nint info,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string option);
    [DllImport(CupsLibrary)] private static extern nint cupsGetOption([MarshalAs(UnmanagedType.LPUTF8Str)] string option,
        int count, nint options);
    [DllImport(CupsLibrary)] private static extern int ippGetCount(nint attribute);
    [DllImport(CupsLibrary)] private static extern int ippGetValueTag(nint attribute);
    [DllImport(CupsLibrary)] private static extern int ippGetInteger(nint attribute, int index);
    [DllImport(CupsLibrary)] private static extern nint ippGetString(nint attribute, int index, nint language);
    [DllImport(CupsLibrary)] private static extern int ippGetResolution(nint attribute, int index, out int y, out int units);
    [DllImport(CupsLibrary)] private static extern void cupsFreeDestInfo(nint info);
    [DllImport(CupsLibrary)] private static extern void cupsFreeDests(int count, nint destinations);
    [DllImport(CupsLibrary)] private static extern void httpClose(nint http);
}
