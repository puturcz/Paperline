using System.Globalization;
using System.Runtime.InteropServices;
using static Paperline.Localization;

namespace Paperline;

internal static partial class WindowsPdfPrinter
{
    private const string PaperKey = "paper", OrientationKey = "orientation", SidesKey = "sides";
    private const uint CopyDeviceMode = 2, PromptDeviceMode = 4, MergeDeviceMode = 8;
    private const uint ModeOrientation = 1, ModePaperSize = 2, ModePaperLength = 4, ModePaperWidth = 8,
        ModeScale = 0x10, ModeCopies = 0x100, ModeColor = 0x800, ModeDuplex = 0x1000, ModeFormName = 0x10000;
    private const ushort Papers = 2, PaperSizes = 3, Duplex = 7, PaperNames = 16, ColorDevice = 32;
    private const short OneSided = 1, LongEdge = 2, ShortEdge = 3;
    private const short MonochromePrint = 1, ColorPrint = 2;

    internal static PrinterSettings GetSettings(string name)
    {
        CheckPrint(OpenPrinter(name, out var printer, 0));
        try { return ReadSettings(name, ReadPort(printer), ReadDeviceMode(printer, name)); }
        finally { ClosePrinter(printer); }
    }

    internal static unsafe PrinterSettings? ShowProperties(nint owner, string name, byte[] deviceMode,
        IReadOnlyDictionary<string, string> overrides, PrintColorMode color)
    {
        CheckPrint(OpenPrinter(name, out var printer, 0));
        try
        {
            var mode = CurrentDeviceMode(printer, name, deviceMode);
            if (mode.Length == 0) throw new PdfException(Translate("PrintPropertiesFailed"));
            fixed (byte* bytes = mode)
            {
                var pointer = (nint)bytes;
                ApplyOverrides((PrinterMode*)bytes, overrides);
                ApplyColor((PrinterMode*)bytes, color);
                var result = DocumentProperties(owner, printer, name, pointer, pointer, MergeDeviceMode | CopyDeviceMode | PromptDeviceMode);
                if (result == 2) return null;
                if (result != 1) throw new PdfException(Translate("PrintPropertiesFailed"));
            }
            return ReadSettings(name, ReadPort(printer), mode);
        }
        finally { ClosePrinter(printer); }
    }

    internal static PrintSheet GetPreviewSheet(PdfPrintOptions options)
    {
        var (device, _, _) = OpenPrintDevice(options);
        CheckPrint(device != 0);
        try { return GetPrintSheet(device, GetDeviceCaps(device, HorizontalDpi), GetDeviceCaps(device, VerticalDpi)); }
        finally { DeleteDC(device); }
    }

    private static unsafe (nint Device, bool Duplex, bool Monochrome) OpenPrintDevice(PdfPrintOptions options)
    {
        var name = options.Printer;
        CheckPrint(OpenPrinter(name, out var printer, 0));
        try
        {
            var mode = CurrentDeviceMode(printer, name, options.DeviceMode);
            if (mode.Length == 0) return (CreateDC(null, name, 0, 0), false, options.Color == PrintColorMode.Monochrome);
            fixed (byte* bytes = mode)
            {
                var data = (PrinterMode*)bytes;
                ApplyOverrides(data, options.Overrides);
                ApplyColor(data, options.Color);
                if ((data->Fields & ModeCopies) != 0) data->Copies = 1;
                if (options.Scaling != PrintScaling.PrinterDefault && (data->Fields & ModeScale) != 0) data->Scale = 100;
                var pointer = (nint)bytes;
                CheckPrint(DocumentProperties(0, printer, name, pointer, pointer, MergeDeviceMode | CopyDeviceMode) == 1);
                var duplex = (data->Fields & ModeDuplex) != 0 && data->Duplex is LongEdge or ShortEdge;
                var monochrome = options.Color == PrintColorMode.Monochrome ||
                    ((data->Fields & ModeColor) != 0 && data->Color == MonochromePrint);
                return (CreateDC(null, name, 0, pointer), duplex, monochrome);
            }
        }
        finally { ClosePrinter(printer); }
    }

    private static unsafe byte[] ReadDeviceMode(nint printer, string name)
    {
        var length = DocumentProperties(0, printer, name, 0, 0, 0);
        if (length < sizeof(PrinterMode)) return [];
        var mode = new byte[length];
        fixed (byte* bytes = mode)
        {
            CheckPrint(DocumentProperties(0, printer, name, (nint)bytes, 0, CopyDeviceMode) == 1);
            return ((PrinterMode*)bytes)->Size >= sizeof(PrinterMode) ? mode : [];
        }
    }

    private static byte[] CurrentDeviceMode(nint printer, string name, byte[]? selected)
    {
        var current = ReadDeviceMode(printer, name);
        return selected is { Length: > 0 } && selected.Length == current.Length ? (byte[])selected.Clone() : current;
    }

    private static unsafe void ApplyOverrides(PrinterMode* mode, IReadOnlyDictionary<string, string> overrides)
    {
        if (ReadChoice(overrides, PaperKey) is { } paper)
        {
            mode->Fields = (mode->Fields | ModePaperSize) & ~(ModePaperLength | ModePaperWidth | ModeFormName);
            mode->PaperSize = paper;
        }
        if (ReadChoice(overrides, OrientationKey) is short orientation && orientation is 1 or 2)
        {
            mode->Fields |= ModeOrientation;
            mode->Orientation = orientation;
        }
        if (ReadChoice(overrides, SidesKey) is short sides && sides is OneSided or LongEdge or ShortEdge)
        {
            mode->Fields |= ModeDuplex;
            mode->Duplex = sides;
        }
    }

    private static short? ReadChoice(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && short.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    private static unsafe void ApplyColor(PrinterMode* mode, PrintColorMode color)
    {
        if (color == PrintColorMode.PrinterDefault || (mode->Fields & ModeColor) == 0) return;
        mode->Color = color == PrintColorMode.Monochrome ? MonochromePrint : ColorPrint;
    }

    private static unsafe PrinterSettings ReadSettings(string printer, string? port, byte[] mode)
    {
        if (mode.Length == 0) return new PrinterSettings([]);
        var options = new List<PrinterOption>();
        PrinterColorSettings color;
        fixed (byte* bytes = mode)
        {
            var data = (PrinterMode*)bytes;
            var media = ReadPaperSizes(printer, port, (nint)bytes);
            if (media.Length > 0)
                options.Add(new(PaperKey, Translate("PrintPaperSize"), media,
                    (data->Fields & ModePaperSize) != 0 ? Code(data->PaperSize) : null));
            if ((data->Fields & ModeOrientation) != 0)
                options.Add(new(OrientationKey, Translate("PrintOrientation"),
                    [new("1", Translate("PrintPortrait"), Landscape: false), new("2", Translate("PrintLandscape"), Landscape: true)],
                    Code(data->Orientation)));
            var sides = DeviceCapabilities(printer, port, Duplex, 0, (nint)bytes) == 1
                ? new[] { Choice(OneSided, "PrintOneSided"), Choice(LongEdge, "PrintLongEdge", true), Choice(ShortEdge, "PrintShortEdge", true) }
                : new[] { Choice(OneSided, "PrintOneSided") };
            options.Add(new(SidesKey, Translate("PrintSides"), sides, Code(data->Duplex == 0 ? OneSided : data->Duplex)));
            var supportsColor = DeviceCapabilities(printer, port, ColorDevice, 0, (nint)bytes) != 0;
            color = new PrinterColorSettings(supportsColor,
                !supportsColor || ((data->Fields & ModeColor) != 0 && data->Color == MonochromePrint));
        }
        return new PrinterSettings(options.ToArray(), mode, color);
    }

    private static unsafe PrinterChoice[] ReadPaperSizes(string printer, string? port, nint mode)
    {
        const int charsPerName = 64;
        var count = DeviceCapabilities(printer, port, Papers, 0, mode);
        if (count is <= 0 or > 2048 || DeviceCapabilities(printer, port, PaperNames, 0, mode) != count) return [];
        var ids = new short[count];
        var labels = new char[count * charsPerName];
        var sizes = new int[count * 2];
        var hasSizes = DeviceCapabilities(printer, port, PaperSizes, 0, mode) == count;
        fixed (short* codes = ids)
        fixed (char* names = labels)
        fixed (int* dimensions = sizes)
        {
            if (DeviceCapabilities(printer, port, Papers, (nint)codes, mode) != count ||
                DeviceCapabilities(printer, port, PaperNames, (nint)names, mode) != count) return [];
            hasSizes = hasSizes && DeviceCapabilities(printer, port, PaperSizes, (nint)dimensions, mode) == count;
        }
        return ids.Select((id, index) => new PrinterChoice(Code(id),
                new string(labels, index * charsPerName, charsPerName).Split('\0', 2)[0].Trim(),
                hasSizes && sizes[index * 2] > 0 && sizes[index * 2 + 1] > 0
                    ? new PrintSheet(new PageSize(sizes[index * 2] * 72d / 254, sizes[index * 2 + 1] * 72d / 254)) : null))
            .Where(item => item.Label.Length > 0).DistinctBy(item => item.Value).ToArray();
    }

    private static PrinterChoice Choice(short value, string label, bool duplex = false) => new(Code(value), Translate(label), Duplex: duplex);

    private static string Code(short value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? ReadPort(nint printer)
    {
        // PRINTER_INFO_5 begins with the printer name and the port name.
        GetPrinter(printer, 5, 0, 0, out var length);
        if (length < IntPtr.Size * 2) return null;
        var buffer = Marshal.AllocHGlobal(length);
        try { return GetPrinter(printer, 5, buffer, length, out _) ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, IntPtr.Size)) : null; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PrinterMode
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public short Orientation, PaperSize, PaperLength, PaperWidth, Scale, Copies, Source, Quality, Color, Duplex;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string name, out nint printer, nint defaults);

    [DllImport("winspool.drv")] private static extern bool ClosePrinter(nint printer);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", ExactSpelling = true)]
    private static extern bool GetPrinter(nint printer, uint level, nint buffer, int bytes, out int needed);

    [DllImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DeviceCapabilities(string printer, string? port, ushort capability, nint output, nint mode);

    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DocumentProperties(nint owner, nint printer, string name, nint output, nint input, uint mode);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDC(string? driver, string printer, nint output, nint mode);
}
