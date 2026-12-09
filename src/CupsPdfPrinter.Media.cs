using System.Runtime.InteropServices;
using Avalonia;

namespace Paperline;

internal static partial class CupsPdfPrinter
{
    private static PrintSheet? PaperByName(string name)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var result = pwgMediaForPWG(name);
                if (result == 0) result = pwgMediaForPPD(name);
                if (result != 0)
                {
                    var size = Marshal.PtrToStructure<PwgMedia>(result);
                    return new PrintSheet(new PageSize(Points(size.Width), Points(size.Height)));
                }
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) { }
        }

        return name.Split('.')[0].ToUpperInvariant() switch
        {
            "A3" => new PrintSheet(new PageSize(Points(29700), Points(42000))),
            "A4" => new PrintSheet(new PageSize(Points(21000), Points(29700))),
            "A5" => new PrintSheet(new PageSize(Points(14800), Points(21000))),
            "LETTER" => new PrintSheet(new PageSize(612, 792)),
            "LEGAL" => new PrintSheet(new PageSize(612, 1008)),
            "TABLOID" or "LEDGER" => new PrintSheet(new PageSize(792, 1224)),
            _ => null
        };
    }

    private static PrintSheet? ReadIppPaper(nint http, nint destination, nint info, string name)
    {
        if (cupsGetDestMediaByName(http, destination, info, name, 0, out var paper) == 0 ||
            paper.Width <= 0 || paper.Height <= 0) return null;
        return new PrintSheet(new PageSize(Points(paper.Width), Points(paper.Height)),
            new Thickness(Points(Math.Max(0, paper.Left)), Points(Math.Max(0, paper.Top)),
                Points(Math.Max(0, paper.Right)), Points(Math.Max(0, paper.Bottom))));
    }

    private static double Points(int hundredthsOfMillimeter) => hundredthsOfMillimeter * 72d / 2540;

    [StructLayout(LayoutKind.Sequential)]
    private struct PwgMedia
    {
        public nint Pwg, Legacy, Ppd;
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct CupsPaper
    {
        public fixed byte Name[128];
        public int Width, Height, Bottom, Left, Right, Top;
    }

    [DllImport(CupsLibrary)] private static extern nint pwgMediaForPWG([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(CupsLibrary)] private static extern nint pwgMediaForPPD([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(CupsLibrary)] private static extern int cupsGetDestMediaByName(nint http, nint destination, nint info,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint flags, out CupsPaper size);
}
