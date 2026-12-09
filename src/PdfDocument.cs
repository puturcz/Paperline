using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static Paperline.PdfNative;
using static Paperline.Localization;

namespace Paperline;

internal sealed class PdfException(string message) : Exception(message);
internal sealed class PdfPasswordException() : Exception(Translate("PdfRequiresPassword"));

internal record PdfInfo(int PageCount, uint Permissions, bool Encrypted)
{
    internal bool CanEdit => (Permissions & 0x8) != 0;
    internal bool CanCopy => (Permissions & 0x10) != 0;
    internal bool CanAnnotate => (Permissions & 0x20) != 0;
    internal bool CanOrganize => (Permissions & 0x408) != 0;
    internal bool CanPrint => !Encrypted || (Permissions & 0x4) != 0;
    internal bool CanPrintHighQuality => !Encrypted || (Permissions & 0x800) != 0;
}

internal sealed record PdfFile(byte[] Bytes, string? Password, PdfInfo Info, PageSize[] PageSizes, bool HasForms);
internal record struct PageSize(double Width, double Height);
internal record struct PagePoint(double X, double Y);
internal record struct PageBox(double Left, double Top, double Right, double Bottom)
{
    internal static PageBox Between(PagePoint a, PagePoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
}

internal sealed record PageImage(byte[] Pixels, int PixelWidth, int PixelHeight)
{
    internal PageImage InGrayscale()
    {
        var pixels = new byte[Pixels.Length];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            var gray = (byte)((29 * Pixels[index] + 150 * Pixels[index + 1] + 77 * Pixels[index + 2] + 128) >> 8);
            pixels[index] = pixels[index + 1] = pixels[index + 2] = gray;
            pixels[index + 3] = Pixels[index + 3];
        }
        return new PageImage(pixels, PixelWidth, PixelHeight);
    }
}
internal sealed record TextSelection(string Text, PageBox[] Boxes);
internal sealed record TextTarget(int ObjectIndex, string Text, PdfTextFormat Format);
internal sealed record SearchHit(int Page, PageBox[] Boxes);
internal sealed record OutlineEntry(string Title, int Page, int Depth);
internal sealed record PageLink(int Page, Uri? Uri);

internal sealed unsafe partial class PdfDocument : IDisposable
{
    private const int CoordinateScale = 100_000;
    private const int Bgra = 4;
    private const int RenderAnnotations = 1;
    private const int RenderLcdText = 2;
    private const int RenderGrayscale = 8;
    private const int RenderPrinting = 0x800;
    private const int TextObject = 1;
    private const int NoteAnnotation = 1;
    private const int HighlightAnnotation = 9;
    private const int InkAnnotation = 15;
    private const int WidgetAnnotation = 20;
    private const int PrintAnnotation = 4;
    private const int AcroForm = 1;
    internal const int SearchLimit = 10_000;
    internal const double MaxDisplaySize = 24_000;

    // PDFium requires callers to serialize all native calls, even for different documents.
    private static readonly object NativeLock = new();
    private static readonly Lazy<byte[]> EditingFont = new(() =>
    {
        using var font = typeof(PdfDocument).Assembly.GetManifestResourceStream("Paperline.Assets.NotoSans-Regular.ttf")!;
        using var data = new MemoryStream();
        font.CopyTo(data);
        return data.ToArray();
    });

    private readonly nint _handle;
    private GCHandle _pin;

    static PdfDocument() => FPDF_InitLibrary();

    private PdfDocument(byte[]? bytes, string? password)
    {
        if (bytes is null)
        {
            _handle = FPDF_CreateNewDocument();
            if (_handle == 0) throw new PdfException(Translate("PdfCreateFailed"));
            return;
        }

        _pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        _handle = FPDF_LoadMemDocument64(_pin.AddrOfPinnedObject(), (nuint)bytes.Length, password);
        if (_handle != 0) return;

        var error = FPDF_GetLastError();
        _pin.Free();
        if (error == 4) throw new PdfPasswordException();
        throw new PdfException(Translate(error == 5 ? "UnsupportedSecurity" : "PdfOpenFailed"));
    }

    public void Dispose()
    {
        FPDF_CloseDocument(_handle);
        if (_pin.IsAllocated) _pin.Free();
    }

    private PdfInfo Info => new(FPDF_GetPageCount(_handle), FPDF_GetDocPermissions(_handle),
        FPDF_GetSecurityHandlerRevision(_handle) >= 0);

    internal static PdfFile Open(byte[] bytes, string? password)
    {
        lock (NativeLock)
        {
            using var document = new PdfDocument(bytes, password);
            var info = document.Info;
            if (info.PageCount < 1) throw new PdfException(Translate("PdfEmpty"));
            return new PdfFile(bytes, password, info, document.ReadPageSizes(info.PageCount),
                FPDF_GetFormType(document._handle) != 0);
        }
    }

    private PageSize[] ReadPageSizes(int count)
    {
        var sizes = new PageSize[count];
        for (var index = 0; index < count; index++)
        {
            var valid = FPDF_GetPageSizeByIndexF(_handle, index, out var size) != 0
                && float.IsFinite(size.Width) && float.IsFinite(size.Height) && size.Width > 0 && size.Height > 0;
            sizes[index] = valid ? new PageSize(size.Width, size.Height) : new PageSize(595.276, 841.89);
        }
        return sizes;
    }

    internal static T Read<T>(PdfFile file, Func<PdfDocument, T> operation)
    {
        lock (NativeLock)
        {
            using var document = new PdfDocument(file.Bytes, file.Password);
            return operation(document);
        }
    }

    internal sealed class ReadSession : IDisposable
    {
        private readonly PdfDocument _document;

        internal ReadSession(PdfFile file)
        {
            lock (NativeLock) _document = new PdfDocument(file.Bytes, file.Password);
        }

        internal T Read<T>(Func<PdfDocument, T> operation)
        {
            lock (NativeLock) return operation(_document);
        }

        public void Dispose()
        {
            lock (NativeLock) _document.Dispose();
        }
    }

    internal static (PdfFile File, int Page) Edit(PdfFile original, Func<PdfDocument, int> edit)
    {
        return Read(original, document =>
        {
            var page = edit(document);
            var edited = Open(document.Serialize(), original.Password);
            if (original.Info.Encrypted && !edited.Info.Encrypted)
                throw new PdfException(Translate("CouldNotKeepProtection"));
            return (edited, page);
        });
    }

    internal static PdfFile Create(Action<PdfDocument> initialize)
    {
        lock (NativeLock)
        {
            using var document = new PdfDocument(null, null);
            initialize(document);
            return Open(document.Serialize(), null);
        }
    }

    private T WithPage<T>(int index, Func<nint, T> action)
    {
        var page = FPDF_LoadPage(_handle, index);
        if (page == 0) throw new PdfException(Translate("PageLoadFailed", index + 1));
        try { return action(page); }
        finally { FPDF_ClosePage(page); }
    }

    private T WithText<T>(int index, Func<nint, nint, T> action)
    {
        return WithPage(index, page =>
        {
            var text = FPDFText_LoadPage(page);
            if (text == 0) throw new PdfException(Translate("PageTextReadFailed"));
            try { return action(page, text); }
            finally { FPDFText_ClosePage(text); }
        });
    }

    internal PageImage Render(int index, double scale, double maxWidth, double maxHeight, double density,
        bool printing = false, bool monochrome = false) =>
        WithPage(index, page => RenderPageImage(page, scale, maxWidth, maxHeight, density, printing, monochrome));

    private PageImage RenderPageImage(nint page, double scale, double maxWidth, double maxHeight, double density,
        bool printing = false, bool monochrome = false)
    {
        double width = FPDF_GetPageWidthF(page);
        double height = FPDF_GetPageHeightF(page);
        if (width <= 0 || height <= 0 || !double.IsFinite(width + height))
            throw new PdfException(Translate("InvalidPageSize"));

        var layout = scale > 0 ? scale : Math.Min(maxWidth / width, maxHeight / height);
        layout = Math.Min(layout, MaxDisplaySize / Math.Max(width, height));
        var raster = Math.Min(layout * density, 5200 / Math.Max(width, height));
        raster = Math.Min(raster, Math.Sqrt(15_000_000 / (width * height)));
        var pixelWidth = Math.Max(1, (int)Math.Round(width * raster));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * raster));
        return RenderBitmap(page, new Avalonia.PixelSize(pixelWidth, pixelHeight),
            new Avalonia.PixelRect(0, 0, pixelWidth, pixelHeight), printing, monochrome);
    }

    internal bool RenderToPrinter(int index, nint printer, Avalonia.PixelRect region, bool monochrome) =>
        WithPage(index, page => FPDF_RenderPage(printer, page, region.X, region.Y, region.Width, region.Height, 0,
            RenderAnnotations | RenderPrinting | (monochrome ? RenderGrayscale : 0)) != 0);

    internal PageImage RenderRegion(int index, Avalonia.PixelSize pageSize, Avalonia.PixelRect area) =>
        WithPage(index, page => RenderBitmap(page, pageSize, area));

    internal bool NeedsFormRendering(int index) => FPDF_GetFormType(_handle) != AcroForm || WithPage(index, page =>
    {
        var count = FPDFPage_GetAnnotCount(page);
        for (var item = 0; item < count; item++)
        {
            var annotation = FPDFPage_GetAnnot(page, item);
            if (annotation == 0) continue;
            var subtype = FPDFAnnot_GetSubtype(annotation);
            FPDFPage_CloseAnnot(annotation);
            if (subtype == WidgetAnnotation) return true;
        }
        return false;
    });

    private PageImage RenderBitmap(nint page, Avalonia.PixelSize pageSize, Avalonia.PixelRect area,
        bool printing = false, bool monochrome = false)
    {
        var stride = checked(area.Width * 4);
        var pixels = new byte[checked(stride * area.Height)];
        fixed (byte* data = pixels)
        {
            var bitmap = FPDFBitmap_CreateEx(area.Width, area.Height, Bgra, (nint)data, stride);
            if (bitmap == 0) throw new PdfException(Translate("PageRenderFailed"));
            try
            {
                FPDFBitmap_FillRect(bitmap, 0, 0, area.Width, area.Height, 0xFFFFFFFF);
                var flags = RenderAnnotations | (printing ? RenderPrinting : RenderLcdText) | (monochrome ? RenderGrayscale : 0);
                FPDF_RenderPageBitmap(bitmap, page, -area.X, -area.Y, pageSize.Width, pageSize.Height, 0, flags);
                DrawWidgets(bitmap, page, pageSize, area, flags);
            }
            finally { FPDFBitmap_Destroy(bitmap); }
        }
        return new PageImage(pixels, area.Width, area.Height);
    }

    private void DrawWidgets(nint bitmap, nint page, Avalonia.PixelSize pageSize, Avalonia.PixelRect area, int flags)
    {
        if (FPDF_GetFormType(_handle) == 0) return;
        var callbacks = new FormInfo { Version = 1 };
        var form = FPDFDOC_InitFormFillEnvironment(_handle, &callbacks);
        if (form == 0) return;
        FORM_OnAfterLoadPage(page, form);
        try { FPDF_FFLDraw(form, bitmap, page, -area.X, -area.Y, pageSize.Width, pageSize.Height, 0, flags); }
        finally
        {
            FORM_OnBeforeClosePage(page, form);
            FPDFDOC_ExitFormFillEnvironment(form);
        }
    }

    internal TextSelection SelectText(int index, PagePoint from, PagePoint to)
    {
        return WithText(index, (page, text) =>
        {
            var start = CharacterAt(page, text, from, 8);
            var end = CharacterAt(page, text, to, 8);
            if (start < 0 || end < 0) return new TextSelection("", []);
            var first = Math.Min(start, end);
            var count = Math.Abs(end - start) + 1;
            var boxes = GetTextBoxes(text, first, count).Select(rect => ToView(page, rect)).ToArray();
            return new TextSelection(ReadText(text, first, count), boxes);
        });
    }

    internal static List<SearchHit> Find(PdfFile file, string query, CancellationToken cancellation)
    {
        var matches = new List<SearchHit>();
        // Yield the global native lock after each page so viewing and editing stay responsive.
        PdfDocument document;
        lock (NativeLock)
        {
            document = new PdfDocument(file.Bytes, file.Password);
        }
        try
        {
            for (var index = 0; index < file.Info.PageCount && matches.Count < SearchLimit; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                lock (NativeLock)
                {
                    document.WithText(index, (page, text) =>
                    {
                        fixed (char* value = query)
                        {
                            var search = FPDFText_FindStart(text, value, 0, 0);
                            if (search == 0) return 0;
                            try
                            {
                                while (matches.Count < SearchLimit && FPDFText_FindNext(search) != 0)
                                {
                                    cancellation.ThrowIfCancellationRequested();
                                    var boxes = GetTextBoxes(text, FPDFText_GetSchResultIndex(search),
                                        FPDFText_GetSchCount(search)).Select(rect => ToView(page, rect)).ToArray();
                                    matches.Add(new SearchHit(index, boxes));
                                }
                            }
                            finally { FPDFText_FindClose(search); }
                        }
                        return 0;
                    });
                }
            }
        }
        finally
        {
            lock (NativeLock) document.Dispose();
        }
        return matches;
    }

    internal string ExtractText()
    {
        var result = new StringBuilder();
        for (var index = 0; index < Info.PageCount; index++)
        {
            if (index > 0) result.Append("\n\f\n");
            result.Append(WithText(index, (_, text) => ReadText(text, 0, FPDFText_CountChars(text))));
        }
        return result.ToString();
    }

    private static string ReadText(nint text, int start, int count)
    {
        if (count < 1) return "";
        var buffer = new char[checked(count * 2 + 1)];
        fixed (char* destination = buffer)
        {
            var length = FPDFText_GetText(text, start, count, destination);
            return new string(destination, 0, Math.Max(0, length - 1));
        }
    }

    private static Rect[] GetTextBoxes(nint text, int start, int count)
    {
        var boxes = new List<Rect>();
        var length = FPDFText_CountRects(text, start, count);
        for (var index = 0; index < length; index++)
        {
            if (FPDFText_GetRect(text, index, out var left, out var top, out var right, out var bottom) != 0)
                boxes.Add(new Rect((float)left, (float)top, (float)right, (float)bottom));
        }
        return boxes.ToArray();
    }

    private static int CharacterAt(nint page, nint text, PagePoint point, double tolerance)
    {
        var position = ToPdf(page, point);
        return FPDFText_GetCharIndexAtPos(text, position.X, position.Y, tolerance, tolerance);
    }

    private static PagePoint ToPdf(nint page, PagePoint point)
    {
        FPDF_DeviceToPage(page, 0, 0, CoordinateScale, CoordinateScale, 0,
            (int)Math.Round(point.X * CoordinateScale), (int)Math.Round(point.Y * CoordinateScale), out var x, out var y);
        return new PagePoint(x, y);
    }

    private static PagePoint ToView(nint page, double x, double y)
    {
        FPDF_PageToDevice(page, 0, 0, CoordinateScale, CoordinateScale, 0, x, y, out var viewX, out var viewY);
        return new PagePoint((double)viewX / CoordinateScale, (double)viewY / CoordinateScale);
    }

    private static PageBox ToView(nint page, Rect box) =>
        PageBox.Between(ToView(page, box.Left, box.Top), ToView(page, box.Right, box.Bottom));

    private static void Check(bool success, string messageKey)
    {
        if (!success) throw new PdfException(Translate(messageKey));
    }

    private byte[] Serialize()
    {
        using var output = new MemoryStream();
        var state = GCHandle.Alloc(output);
        try
        {
            var writer = new FileWriter { Version = 1, WriteBlock = &WriteBlock, State = GCHandle.ToIntPtr(state) };
            const uint FullSave = 2;
            Check(FPDF_SaveAsCopy(_handle, &writer, FullSave) != 0, "PdfSaveFailed");
            return output.ToArray();
        }
        finally { state.Free(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(FileWriter* writer, nint data, uint length)
    {
        try
        {
            var stream = (MemoryStream)GCHandle.FromIntPtr(writer->State).Target!;
            stream.Write(new ReadOnlySpan<byte>((void*)data, checked((int)length)));
            return 1;
        }
        catch { return 0; }
    }
}
