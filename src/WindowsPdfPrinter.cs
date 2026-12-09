using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using static Paperline.Localization;

namespace Paperline;

internal static class WindowsPdfPrinter
{
    private const uint LocalAndConnectedPrinters = 0x00000006;
    private const uint CachedPrinterLevel = 4;
    private const uint CopyDeviceMode = 2, MergeDeviceMode = 8, DeviceModeCopies = 0x100;
    private const int HorizontalPixels = 8, VerticalPixels = 10, HorizontalDpi = 88, VerticalDpi = 90;

    internal static (string[] Printers, string? Default) GetPrinters()
    {
        var empty = EnumPrinters(LocalAndConnectedPrinters, 0, CachedPrinterLevel, 0, 0, out var bytes, out _);
        if (empty && bytes == 0) return ([], null);
        if (bytes <= 0) throw new PdfException(Translate("PrintPrinterListFailed"));

        var buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            if (!EnumPrinters(LocalAndConnectedPrinters, 0, CachedPrinterLevel, buffer, bytes, out _, out var count))
                throw new PdfException(Translate("PrintPrinterListFailed"));
            var printers = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
            var entrySize = Marshal.SizeOf<PrinterInfo>();
            for (var index = 0; index < count; index++)
            {
                var entry = Marshal.PtrToStructure<PrinterInfo>(buffer + index * entrySize);
                if (Marshal.PtrToStringUni(entry.Name) is { Length: > 0 } name) printers.Add(name);
            }
            return (printers.ToArray(), ReadDefaultPrinter());
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string? ReadDefaultPrinter()
    {
        var length = 0;
        GetDefaultPrinter(null, ref length);
        if (length <= 0) return null;
        var name = new StringBuilder(length);
        return GetDefaultPrinter(name, ref length) ? name.ToString() : null;
    }

    internal static bool Print(PdfFile file, string name, PdfPrintOptions options)
    {
        var device = OpenPrintDevice(options.Printer);
        CheckPrint(device != 0);
        try
        {
            var pages = options.Pages?.Order().ToArray() ?? Enumerable.Range(0, file.Info.PageCount).ToArray();
            return PrintPages(device, file, name, pages, options.Copies);
        }
        finally { DeleteDC(device); }
    }

    private static unsafe nint OpenPrintDevice(string name)
    {
        CheckPrint(OpenPrinter(name, out var printer, 0));
        try
        {
            var bytes = DocumentProperties(0, printer, name, 0, 0, 0);
            if (bytes < sizeof(PrinterMode)) return CreateDC(null, name, 0, 0);

            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                CheckPrint(DocumentProperties(0, printer, name, buffer, 0, CopyDeviceMode) == 1);
                var mode = (PrinterMode*)buffer;
                if (mode->Size >= sizeof(PrinterMode) && (mode->Fields & DeviceModeCopies) != 0)
                {
                    // Paperline collates the selected pages itself.
                    mode->Copies = 1;
                    CheckPrint(DocumentProperties(0, printer, name, buffer, buffer, MergeDeviceMode | CopyDeviceMode) == 1);
                }
                return CreateDC(null, name, 0, buffer);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { ClosePrinter(printer); }
    }

    private static bool PrintPages(nint device, PdfFile file, string name, int[] pages, int copies)
    {
        var width = GetDeviceCaps(device, HorizontalPixels);
        var height = GetDeviceCaps(device, VerticalPixels);
        var dpiX = GetDeviceCaps(device, HorizontalDpi);
        var dpiY = GetDeviceCaps(device, VerticalDpi);
        CheckPrint(width > 0 && height > 0 && dpiX > 0 && dpiY > 0);

        using var session = new PdfDocument.ReadSession(file);
        var job = new DocumentInfo { Size = Marshal.SizeOf<DocumentInfo>(), Name = name };
        var jobId = StartDoc(device, ref job);
        if (jobId == -3 || (jobId <= 0 && Marshal.GetLastPInvokeError() == 1223)) return false;
        CheckPrint(jobId > 0);
        try
        {
            for (var copy = 0; copy < copies; copy++)
            {
                foreach (var page in pages)
                {
                    CheckPrint(StartPage(device) > 0);
                    var size = file.PageSizes[page];
                    var scale = Math.Min(1, Math.Min(width * 72d / (size.Width * dpiX), height * 72d / (size.Height * dpiY)));
                    var pageWidth = Math.Clamp((int)Math.Round(size.Width * scale * dpiX / 72), 1, width);
                    var pageHeight = Math.Clamp((int)Math.Round(size.Height * scale * dpiY / 72), 1, height);
                    var region = new PixelRect((width - pageWidth) / 2, (height - pageHeight) / 2, pageWidth, pageHeight);
                    session.Read(document =>
                    {
                        var vector = file.Info.CanPrintHighQuality && (!file.HasForms || !document.NeedsFormRendering(page));
                        if (!vector || !document.RenderToPrinter(page, device, region))
                        {
                            var dpi = Math.Min(file.Info.CanPrintHighQuality ? 300 : 150, Math.Min(dpiX, dpiY));
                            var bitmap = document.Render(page, scale * dpi / 72, 0, 0, 1, printing: true);
                            DrawBitmap(device, region, bitmap);
                        }
                        return true;
                    });
                    CheckPrint(EndPage(device) > 0);
                }
            }
            CheckPrint(EndDoc(device) > 0);
            return true;
        }
        catch
        {
            AbortDoc(device);
            throw;
        }
    }

    private static unsafe void DrawBitmap(nint device, PixelRect region, PageImage image)
    {
        var header = new BitmapInfo
        {
            Size = (uint)sizeof(BitmapInfo),
            Width = image.PixelWidth,
            Height = -image.PixelHeight,
            Planes = 1,
            BitCount = 32
        };
        fixed (byte* pixels = image.Pixels)
        {
            CheckPrint(StretchDIBits(device, region.X, region.Y, region.Width, region.Height, 0, 0,
                image.PixelWidth, image.PixelHeight, pixels, ref header, 0, 0x00CC0020) > 0);
        }
    }

    private static void CheckPrint(bool succeeded)
    {
        if (!succeeded) throw new PdfException(Translate("PrintJobFailed"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo
    {
        public nint Name, Server;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PrinterMode
    {
        public fixed char DeviceName[32];
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public short Orientation, PaperSize, PaperLength, PaperWidth, Scale, Copies;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocumentInfo
    {
        public int Size;
        public string Name;
        public string? Output, DataType;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int PixelsPerMeterX, PixelsPerMeterY;
        public uint ColorsUsed, ImportantColors;
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", ExactSpelling = true)]
    private static extern bool EnumPrinters(uint flags, nint name, uint level, nint buffer, int bytes, out int needed, out int count);

    [DllImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetDefaultPrinter(StringBuilder? name, ref int length);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string name, out nint printer, nint defaults);

    [DllImport("winspool.drv")] private static extern bool ClosePrinter(nint printer);

    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DocumentProperties(nint owner, nint printer, string name, nint output, nint input, uint mode);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDC(string? driver, string printer, nint output, nint mode);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(nint device, int index);

    [DllImport("gdi32.dll", EntryPoint = "StartDocW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDoc(nint device, ref DocumentInfo job);

    [DllImport("gdi32.dll")] private static extern int StartPage(nint device);
    [DllImport("gdi32.dll")] private static extern int EndPage(nint device);
    [DllImport("gdi32.dll")] private static extern int EndDoc(nint device);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(nint device);
    [DllImport("gdi32.dll")] private static extern int DeleteDC(nint device);

    [DllImport("gdi32.dll")]
    private static extern unsafe int StretchDIBits(nint device, int x, int y, int width, int height,
        int sourceX, int sourceY, int sourceWidth, int sourceHeight, byte* bits, ref BitmapInfo info, uint usage, uint raster);
}
