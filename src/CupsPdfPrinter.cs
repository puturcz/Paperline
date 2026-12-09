using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SkiaSharp;
using static Paperline.Localization;

namespace Paperline;

internal static partial class CupsPdfPrinter
{
    internal static async Task<(string[] Printers, string? Default)> GetPrintersAsync()
    {
        var result = await RunAsync("lpstat", ["-e"]);
        CheckCups(result);
        var printers = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (printers.Length == 0) return (printers, null);

        var defaultResult = await RunAsync("lpstat", ["-d"]);
        const string prefix = "system default destination: ";
        var preferred = defaultResult.Output.Trim();
        var defaultPrinter = defaultResult.ExitCode == 0 && preferred.StartsWith(prefix, StringComparison.Ordinal)
            ? preferred[prefix.Length..] : null;
        return (printers, printers.FirstOrDefault(printer => printer == defaultPrinter));
    }

    internal static async Task PrintAsync(PdfFile file, string name, PdfPrintOptions options)
    {
        var arguments = new List<string>
        {
            "-d", options.Printer, "-t", name, "-n", options.Copies.ToString(CultureInfo.InvariantCulture)
        };
        foreach (var (key, value) in options.Overrides)
        {
            arguments.AddRange(["-o", $"{key}={value}"]);
            if (key is "Duplex" or "JCLDuplex" && StandardSides(value) is { } sides)
                arguments.AddRange(["-o", $"sides={sides}"]);
            if (key == "PageSize")
                arguments.AddRange(["-o", $"media={value}"]);
            if (key == "Orientation" && value is "Portrait" or "Landscape")
                arguments.AddRange(["-o", value == "Landscape" ? "orientation-requested=4" : "orientation-requested=3"]);
        }
        if (options.Color != PrintColorMode.PrinterDefault && !options.Overrides.ContainsKey("print-color-mode"))
            arguments.AddRange(["-o", options.Color == PrintColorMode.Monochrome ? "print-color-mode=monochrome" : "print-color-mode=color"]);
        var scaling = options.Scaling switch
        {
            PrintScaling.Fit => "fit",
            PrintScaling.Shrink => "auto-fit",
            PrintScaling.ActualSize => "none",
            _ => null
        };
        if (scaling is not null)
        {
            arguments.AddRange(["-o", $"print-scaling={scaling}", "-o",
                scaling == "fit" ? "fit-to-page=true" : "fit-to-page=false"]);
        }
        if (options.PageRanges.Length > 0) arguments.AddRange(["-P", options.PageRanges]);
        arguments.Add("-");

        var monochrome = options.Color == PrintColorMode.Monochrome;
        var needsMonochromePages = monochrome && !options.Overrides.Keys.Any(IsColorKey);
        if (!file.Info.Encrypted && !needsMonochromePages)
        {
            using var input = new MemoryStream(file.Bytes, writable: false);
            CheckCups(await RunAsync("lp", arguments, input));
            return;
        }

        // Submit rendered pages for encrypted files or if the queue does not advertise monochrome.
        var directory = Directory.CreateTempSubdirectory("Paperline-print-");
        try
        {
            var path = Path.Combine(directory.FullName, "pages.pdf");
            await using var raster = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            await Task.Run(() => WriteRasterPdf(file, raster, monochrome));
            raster.Position = 0;
            CheckCups(await RunAsync("lp", arguments, raster));
        }
        finally { directory.Delete(); }
    }

    private static void WriteRasterPdf(PdfFile file, Stream output, bool monochrome)
    {
        using var session = new PdfDocument.ReadSession(file);
        using var pdf = SKDocument.CreatePdf(output);
        if (pdf is null) throw new PdfException(Translate("PrintJobFailed"));

        var scale = (file.Info.CanPrintHighQuality ? 300 : 150) / 72d;
        for (var page = 0; page < file.Info.PageCount; page++)
        {
            var size = file.PageSizes[page];
            var image = session.Read(document => document.Render(page, scale, 0, 0, 1, printing: true, monochrome: monochrome));
            using var bitmap = new SKBitmap(image.PixelWidth, image.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
            Marshal.Copy(image.Pixels, 0, bitmap.GetPixels(), image.Pixels.Length);
            var canvas = pdf.BeginPage((float)size.Width, (float)size.Height);
            canvas.DrawBitmap(bitmap, new SKRect(0, 0, (float)size.Width, (float)size.Height));
            pdf.EndPage();
        }
        pdf.Close();
    }

    private sealed record CupsResult(int ExitCode, string Output, string Error);

    private static async Task<CupsResult> RunAsync(string command, IEnumerable<string> arguments, Stream? input = null,
        CancellationToken cancellation = default)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        if (input is null) start.Environment["LC_ALL"] = "C";

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 2)
        {
            throw new PdfException(Translate("PrintCupsMissing"));
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(input is null ? 25 : 120));
        var token = deadline.Token;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        try
        {
            if (input is not null)
            {
                await input.CopyToAsync(process.StandardInput.BaseStream, token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(token);
            return new CupsResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new PdfException(Translate("PrintTimeout"));
        }
        catch (IOException) when (process.HasExited && process.ExitCode != 0)
        {
            return new CupsResult(process.ExitCode, await output, await error);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }
    }

    private static void CheckCups(CupsResult result)
    {
        if (result.ExitCode == 0) return;
        var detail = result.Error.Trim();
        throw new PdfException(detail.Length == 0 ? Translate("PrintJobFailed") :
            Translate("PrintJobFailed") + Environment.NewLine + detail);
    }
}
