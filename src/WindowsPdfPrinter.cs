using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using static Paperline.Localization;

namespace Paperline;

internal static partial class WindowsPdfPrinter
{
    private const uint LocalAndConnectedPrinters = 0x00000006;
    private const uint CachedPrinterLevel = 4;
    private const int HorizontalPixels = 8, VerticalPixels = 10, HorizontalDpi = 88, VerticalDpi = 90;
    private const int PhysicalWidth = 110, PhysicalHeight = 111, PhysicalLeft = 112, PhysicalTop = 113;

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
        var (device, duplex, monochrome) = OpenPrintDevice(options);
        CheckPrint(device != 0);
        try
        {
            var pages = options.Pages?.Order().ToArray() ?? Enumerable.Range(0, file.Info.PageCount).ToArray();
            return PrintPages(device, file, name, pages, options.Copies, options.Scaling, duplex, monochrome);
        }
        finally { DeleteDC(device); }
    }

    private static bool PrintPages(nint device, PdfFile file, string name, int[] pages, int copies,
        PrintScaling scaling, bool duplex, bool monochrome)
    {
        var dpiX = GetDeviceCaps(device, HorizontalDpi);
        var dpiY = GetDeviceCaps(device, VerticalDpi);
        var sheet = GetPrintSheet(device, dpiX, dpiY);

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
                    var placement = sheet.Place(size, scaling);
                    var region = new PixelRect(ToPrintPixels((placement.X - sheet.Margins.Left) * dpiX / 72),
                        ToPrintPixels((placement.Y - sheet.Margins.Top) * dpiY / 72),
                        Math.Max(1, ToPrintPixels(placement.Width * dpiX / 72)),
                        Math.Max(1, ToPrintPixels(placement.Height * dpiY / 72)));
                    session.Read(document =>
                    {
                        var vector = file.Info.CanPrintHighQuality && (!file.HasForms || !document.NeedsFormRendering(page));
                        if (!vector || !document.RenderToPrinter(page, device, region, monochrome))
                        {
                            var dpi = Math.Min(file.Info.CanPrintHighQuality ? 300 : 150, Math.Min(dpiX, dpiY));
                            var bitmap = document.Render(page, placement.Width / size.Width * dpi / 72, 0, 0, 1,
                                printing: true, monochrome: monochrome);
                            DrawBitmap(device, region, bitmap);
                        }
                        return true;
                    });
                    CheckPrint(EndPage(device) > 0);
                }
                // Begin each collated copy on a new sheet.
                if (duplex && pages.Length % 2 != 0 && copy + 1 < copies)
                {
                    CheckPrint(StartPage(device) > 0);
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

    private static PrintSheet GetPrintSheet(nint device, int dpiX, int dpiY)
    {
        var width = GetDeviceCaps(device, HorizontalPixels);
        var height = GetDeviceCaps(device, VerticalPixels);
        CheckPrint(width > 0 && height > 0 && dpiX > 0 && dpiY > 0);
        var left = Math.Max(0, GetDeviceCaps(device, PhysicalLeft));
        var top = Math.Max(0, GetDeviceCaps(device, PhysicalTop));
        var paperWidth = Math.Max(width + left, GetDeviceCaps(device, PhysicalWidth));
        var paperHeight = Math.Max(height + top, GetDeviceCaps(device, PhysicalHeight));
        return new PrintSheet(new PageSize(paperWidth * 72d / dpiX, paperHeight * 72d / dpiY),
            new Thickness(left * 72d / dpiX, top * 72d / dpiY,
                (paperWidth - width - left) * 72d / dpiX, (paperHeight - height - top) * 72d / dpiY));
    }

    private static int ToPrintPixels(double pixels) =>
        (int)Math.Clamp(Math.Round(pixels), -int.MaxValue / 2, int.MaxValue / 2);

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
