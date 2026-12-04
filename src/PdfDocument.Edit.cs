using System.Text;
using SkiaSharp;
using static Paperline.PdfNative;
using static Paperline.Localization;

namespace Paperline;

internal sealed unsafe partial class PdfDocument
{
    internal TextTarget? TextAt(int index, PagePoint point)
    {
        return WithText<TextTarget?>(index, (page, text) =>
        {
            var obj = VisibleTextObjectAt(page, text, point);
            if (obj == 0) return null;
            var run = ObjectIndex(page, obj);
            if (run < 0) return null;
            var value = ReadObjectText(obj, text);
            return string.IsNullOrWhiteSpace(value) ? null : new TextTarget(run, value, ReadFormat(obj, index, run));
        });
    }

    internal PdfTextFormat? FormatAt(int index, PagePoint point) =>
        WithText<PdfTextFormat?>(index, (page, text) =>
        {
            var obj = VisibleTextObjectAt(page, text, point);
            return obj == 0 ? null : ReadFormat(obj, index, ObjectIndex(page, obj));
        });

    private static nint VisibleTextObjectAt(nint page, nint text, PagePoint point)
    {
        var index = CharacterAt(page, text, point, 5);
        var obj = index < 0 ? 0 : FPDFText_GetTextObject(text, index);
        return obj == 0 || FPDFTextObj_GetTextRenderMode(obj) is 3 or 7 ? 0 : obj;
    }

    private static int ObjectIndex(nint page, nint obj)
    {
        var count = FPDFPage_CountObjects(page);
        for (var index = 0; index < count; index++)
            if (FPDFPage_GetObject(page, index) == obj) return index;
        return -1;
    }

    private static PdfTextFormat ReadFormat(nint obj, int page, int run)
    {
        var fallback = PdfTextFormat.Default;
        var font = FPDFTextObj_GetFont(obj);
        var name = FontName(font);
        var flags = font == 0 ? 0 : Math.Max(0, FPDFFont_GetFlags(font));
        var weight = font == 0 ? 0 : FPDFFont_GetWeight(font);
        var family = (flags & 1) != 0 || name.Contains("Mono", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Courier", StringComparison.OrdinalIgnoreCase) ? PdfTextFamily.Mono
            : (flags & 2) != 0 || name.Contains("Times", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Serif", StringComparison.OrdinalIgnoreCase) ? PdfTextFamily.Serif : PdfTextFamily.Sans;
        var bold = weight >= 600 || (flags & 262144) != 0 || name.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        var italic = (flags & 64) != 0 || name.Contains("Italic", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        var size = FPDFTextObj_GetFontSize(obj, out var raw) != 0 && raw > 0 && float.IsFinite(raw) ? raw : fallback.Size;
        if (FPDFPageObj_GetMatrix(obj, out var matrix) != 0) size *= TextScale(matrix);
        var color = FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) != 0
            ? a << 24 | r << 16 | g << 8 | b : fallback.Color;
        if (name.Length > 7 && name[6] == '+') name = name[7..];
        return new PdfTextFormat(family, size, bold, italic, color, run < 0 || name.Length == 0 ? null : new(page, run, name));
    }

    private static string FontName(nint font)
    {
        if (font == 0) return "";
        const int length = 512;
        var buffer = stackalloc byte[length];
        var size = FPDFFont_GetBaseFontName(font, buffer, length);
        return size is > 1 and <= length ? Encoding.UTF8.GetString(buffer, (int)size - 1) : "";
    }

    private static float TextScale(Matrix matrix)
    {
        var scale = MathF.Sqrt(matrix.C * matrix.C + matrix.D * matrix.D);
        return scale > 0.0001f && float.IsFinite(scale) ? scale : 1;
    }

    internal double[] ReadTextBaselines(int index)
    {
        return WithText(index, (page, text) =>
        {
            var seen = new HashSet<nint>();
            var lines = new HashSet<double>();
            var width = FPDF_GetPageWidthF(page);
            var height = FPDF_GetPageHeightF(page);
            var count = FPDFText_CountChars(text);
            for (var character = 0; character < count; character++)
            {
                var obj = FPDFText_GetTextObject(text, character);
                if (obj == 0 || !seen.Add(obj) || FPDFTextObj_GetTextRenderMode(obj) is 3 or 7
                    || FPDFText_GetCharOrigin(text, character, out var x, out var y) == 0
                    || FPDFText_GetMatrix(text, character, out var matrix) == 0) continue;
                var origin = ToView(page, x, y);
                var along = ToView(page, x + matrix.A * 10, y + matrix.B * 10);
                var dx = Math.Abs(along.X - origin.X) * width;
                var dy = Math.Abs(along.Y - origin.Y) * height;
                if (origin.Y is > 0 and < 1 && dx > 0 && dy <= dx * .05) lines.Add(origin.Y);
            }
            return lines.Order().ToArray();
        });
    }

    internal void ReplaceText(int index, TextTarget target, string replacement, PdfTextFormat format)
    {
        WithPage(index, page =>
        {
            var obj = FPDFPage_GetObject(page, target.ObjectIndex);
            Check(obj != 0 && FPDFPageObj_GetType(obj) == TextObject, "SelectedTextMissing");

            if (replacement.Length == 0)
            {
                RemoveObject(page, obj);
            }
            else if (target.Format.SameFontStyle(format)
                && (replacement == target.Text || TrySetExistingText(page, obj, replacement)))
            {
                if (format.Size != target.Format.Size)
                {
                    Check(FPDFPageObj_GetMatrix(obj, out var matrix) != 0, "TextPositionReadFailed");
                    Check(FPDFTextObj_SetFontSize(obj, format.Size / TextScale(matrix)) != 0, "TextSizeSetFailed");
                }
                if (format.Color != target.Format.Color) SetTextColor(obj, format.Color);
            }
            else
            {
                Check(FPDFPageObj_GetMatrix(obj, out var matrix) != 0, "TextPositionReadFailed");
                var font = LoadEditFont(replacement, format);
                try
                {
                    var newObject = CreateText(font, format.Size / TextScale(matrix), replacement, matrix, format.Color);
                    var inserted = false;
                    try
                    {
                        RemoveObject(page, obj);
                        inserted = FPDFPage_InsertObjectAtIndex(page, newObject, (nuint)target.ObjectIndex) != 0;
                        Check(inserted, "TextReplacementFailed");
                    }
                    finally { if (!inserted) FPDFPageObj_Destroy(newObject); }
                }
                finally { FPDFFont_Close(font); }
            }

            GenerateContent(page);
            return 0;
        });
    }

    private static bool TrySetExistingText(nint page, nint obj, string replacement)
    {
        fixed (char* value = replacement)
        {
            if (FPDFText_SetText(obj, value) == 0) return false;
        }
        return TextMatches(page, obj, replacement);
    }

    private static bool TextMatches(nint page, nint obj, string value)
    {
        var text = FPDFText_LoadPage(page);
        if (text == 0) return false;
        try { return ReadObjectText(obj, text) == value; }
        finally { FPDFText_ClosePage(text); }
    }

    private static string ReadObjectText(nint obj, nint textPage)
    {
        var length = FPDFTextObj_GetText(obj, textPage, null, 0);
        if (length < 2) return "";
        var buffer = new char[length / 2];
        fixed (char* text = buffer)
        {
            FPDFTextObj_GetText(obj, textPage, text, length);
            return new string(text, 0, buffer.Length - 1);
        }
    }

    private static void RemoveObject(nint page, nint obj)
    {
        Check(FPDFPage_RemoveObject(page, obj) != 0, "TextRemovalFailed");
        FPDFPageObj_Destroy(obj);
    }

    internal void AddText(int index, PagePoint location, string text, PdfTextFormat format)
    {
        WithPage(index, page =>
        {
            var sample = format.Sample;
            if (sample is not null && sample.Page >= 0 && sample.Page < Info.PageCount && sample.Page != index)
            {
                WithPage(sample.Page, source =>
                {
                    AddTextLines(page, location, text, format, SampleFont(source, sample));
                    return 0;
                });
            }
            else AddTextLines(page, location, text, format, sample?.Page == index ? SampleFont(page, sample) : 0);
            return 0;
        });
    }

    private static nint SampleFont(nint source, PdfFontSample sample)
    {
        var obj = FPDFPage_GetObject(source, sample.ObjectIndex);
        if (obj == 0 || FPDFPageObj_GetType(obj) != TextObject) return 0;
        var font = FPDFTextObj_GetFont(obj);
        var name = FontName(font);
        if (name.Length > 7 && name[6] == '+') name = name[7..];
        return name.Equals(sample.Name, StringComparison.Ordinal) ? font : 0;
    }

    private void AddTextLines(nint page, PagePoint location, string text, PdfTextFormat format, nint sampleFont)
    {
        nint font = 0;
        try
        {
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            var lineHeight = format.Size * 1.25 / FPDF_GetPageHeightF(page);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (string.IsNullOrWhiteSpace(line)) continue;
                var position = location with { Y = location.Y + lineHeight * index };
                var matrix = DisplayMatrix(page, position, 1, 1);
                if (sampleFont != 0 && TryInsertSampleText(page, sampleFont, line, matrix, format)) continue;
                if (font == 0) font = LoadEditFont(text, format);
                InsertText(page, CreateText(font, format.Size, line, matrix, format.Color));
            }
            GenerateContent(page);
        }
        finally { if (font != 0) FPDFFont_Close(font); }
    }

    private bool TryInsertSampleText(nint page, nint font, string line, Matrix matrix, PdfTextFormat format)
    {
        nint obj;
        try { obj = CreateText(font, format.Size, line, matrix, format.Color); }
        catch (PdfException) { return false; }
        InsertText(page, obj);
        if (TextMatches(page, obj, line)) return true;
        RemoveObject(page, obj);
        return false;
    }

    private static void InsertText(nint page, nint obj)
    {
        if (FPDFPage_InsertObject(page, obj) != 0) return;
        FPDFPageObj_Destroy(obj);
        throw new PdfException(Translate("TextInsertFailed"));
    }

    private static readonly Dictionary<(PdfTextFamily, bool, bool), byte[]> TextFonts = [];

    private nint LoadEditFont(string text, PdfTextFormat format)
    {
        var printable = string.Concat(text.Where(character => character is not ('\r' or '\n')));
        if (printable.All(char.IsAscii))
        {
            var standard = FPDFText_LoadStandardFont(_handle, StandardFontName(format));
            if (standard != 0) return standard;
        }
        var key = (format.Family, format.Bold, format.Italic);
        if (!TextFonts.TryGetValue(key, out var data))
        {
            var family = format.Family.ToString();
            var variant = format.Bold ? format.Italic ? "BoldItalic" : "Bold" : format.Italic ? "Italic" : "Regular";
            using var stream = typeof(PdfDocument).Assembly.GetManifestResourceStream($"Paperline.Assets.Fonts.Liberation{family}-{variant}.ttf")!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            TextFonts[key] = data = buffer.ToArray();
        }
        var font = TryEmbedFont(data, printable);
        if (font != 0) return font;
        font = TryEmbedFont(EditingFont.Value, printable);
        if (font != 0) return font;
        throw new PdfException(Translate("EditingFontMissingCharacters"));
    }

    private static string StandardFontName(PdfTextFormat format) => format.Family switch
    {
        PdfTextFamily.Serif => format.Bold ? format.Italic ? "Times-BoldItalic" : "Times-Bold"
            : format.Italic ? "Times-Italic" : "Times-Roman",
        PdfTextFamily.Mono => "Courier" + StandardSuffix(format),
        _ => "Helvetica" + StandardSuffix(format)
    };

    private static string StandardSuffix(PdfTextFormat format) => format.Bold ? format.Italic ? "-BoldOblique" : "-Bold"
        : format.Italic ? "-Oblique" : "";

    private nint TryEmbedFont(byte[] data, string printable)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var typeface = SKTypeface.FromStream(stream);
        if (typeface is null || !typeface.ContainsGlyphs(printable)) return 0;
        fixed (byte* bytes = data)
            return FPDFText_LoadFont(_handle, bytes, (uint)data.Length, 2, 1);
    }

    private static void SetTextColor(nint obj, uint color) => Check(
        FPDFPageObj_SetFillColor(obj, color >> 16 & 255, color >> 8 & 255, color & 255, color >> 24) != 0, "TextColorFailed");

    private nint CreateText(nint font, float size, string text, Matrix matrix, uint color)
    {
        var obj = FPDFPageObj_CreateTextObj(_handle, font, size);
        Check(obj != 0, "TextObjectCreateFailed");
        try
        {
            fixed (char* value = text)
            {
                Check(FPDFText_SetText(obj, value) != 0, "TextEncodeFailed");
            }
            Check(FPDFPageObj_SetMatrix(obj, in matrix) != 0, "TextPlacementFailed");
            SetTextColor(obj, color);
            return obj;
        }
        catch
        {
            FPDFPageObj_Destroy(obj);
            throw;
        }
    }

    private static Matrix DisplayMatrix(nint page, PagePoint location, double width, double height)
    {
        var origin = ToPdf(page, location);
        var right = ToPdf(page, location with { X = location.X + 1 });
        var up = ToPdf(page, location with { Y = location.Y - 1 });
        var horizontal = width / FPDF_GetPageWidthF(page);
        var vertical = height / FPDF_GetPageHeightF(page);
        return new Matrix((float)((right.X - origin.X) * horizontal), (float)((right.Y - origin.Y) * horizontal),
            (float)((up.X - origin.X) * vertical), (float)((up.Y - origin.Y) * vertical), (float)origin.X, (float)origin.Y);
    }

    private static void GenerateContent(nint page) =>
        Check(FPDFPage_GenerateContent(page) != 0, "PageSaveFailed");

    internal void AddImage(int index, PageBox box, byte[] bytes)
    {
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        Check(codec is not null, "ImageOpenFailed");
        var dimensions = codec!.Info;
        Check(dimensions.Width > 0 && dimensions.Height > 0 && (long)dimensions.Width * dimensions.Height <= 32_000_000,
            "ImageDimensionsTooLarge");
        var info = new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var pixels = new SKBitmap(info);
        Check(codec.GetPixels(info, pixels.GetPixels()) == SKCodecResult.Success, "ImageDecodeFailed");

        WithPage(index, page =>
        {
            var pageWidth = FPDF_GetPageWidthF(page);
            var pageHeight = FPDF_GetPageHeightF(page);
            var width = (box.Right - box.Left) * pageWidth;
            var height = (box.Bottom - box.Top) * pageHeight;
            var scale = Math.Min(width / dimensions.Width, height / dimensions.Height);
            var imageWidth = dimensions.Width * scale;
            var imageHeight = dimensions.Height * scale;
            var bottomLeft = new PagePoint(box.Left + (width - imageWidth) / (2 * pageWidth),
                box.Top + (height + imageHeight) / (2 * pageHeight));
            var matrix = DisplayMatrix(page, bottomLeft, imageWidth, imageHeight);

            var bitmap = FPDFBitmap_CreateEx(info.Width, info.Height, Bgra, pixels.GetPixels(), pixels.RowBytes);
            Check(bitmap != 0, "ImageEmbedFailed");
            try
            {
                var obj = FPDFPageObj_NewImageObj(_handle);
                Check(obj != 0, "ImageObjectCreateFailed");
                if (FPDFImageObj_SetBitmap(0, 0, obj, bitmap) == 0 || FPDFPageObj_SetMatrix(obj, in matrix) == 0)
                {
                    FPDFPageObj_Destroy(obj);
                    throw new PdfException(Translate("ImagePositionFailed"));
                }
                Check(FPDFPage_InsertObject(page, obj) != 0, "ImageInsertFailed");
                GenerateContent(page);
            }
            finally { FPDFBitmap_Destroy(bitmap); }
            return 0;
        });
    }

    internal void Highlight(int index, PagePoint start, PagePoint end)
    {
        var selection = SelectText(index, start, end);
        WithAnnotation(index, HighlightAnnotation, (page, annot) =>
        {
            var rectangle = PageBox.Between(start, end);
            var minimumHeight = 8 / FPDF_GetPageHeightF(page);
            if (rectangle.Bottom - rectangle.Top < minimumHeight)
            {
                var middle = (rectangle.Top + rectangle.Bottom) / 2;
                rectangle.Top = Math.Max(0, middle - minimumHeight / 2);
                rectangle.Bottom = Math.Min(1, middle + minimumHeight / 2);
            }
            var boxes = selection.Boxes.Length > 0 ? selection.Boxes : [rectangle];
            var quads = new List<Quad>();
            foreach (var box in boxes)
            {
                quads.Add(new Quad(ToNative(page, box.Left, box.Top), ToNative(page, box.Right, box.Top),
                    ToNative(page, box.Left, box.Bottom), ToNative(page, box.Right, box.Bottom)));
            }
            var bounds = Enclose(quads.SelectMany(quad =>
                new[] { quad.TopLeft, quad.TopRight, quad.BottomLeft, quad.BottomRight }));
            Check(FPDFAnnot_SetRect(annot, bounds) != 0
                && FPDFAnnot_SetColor(annot, 0, 255, 213, 71, 150) != 0, "HighlightStyleFailed");
            foreach (var quad in quads)
                Check(FPDFAnnot_AppendAttachmentPoints(annot, quad) != 0, "HighlightPositionFailed");
        });
    }

    internal void DrawInk(int index, IReadOnlyList<PagePoint> stroke)
    {
        WithAnnotation(index, InkAnnotation, (page, annot) =>
        {
            var points = stroke.Select(point => ToNative(page, point.X, point.Y)).ToArray();
            var bounds = Enclose(points, 3);
            Check(FPDFAnnot_SetRect(annot, bounds) != 0 && FPDFAnnot_SetBorder(annot, 0, 0, 2) != 0
                && FPDFAnnot_SetColor(annot, 0, 73, 62, 174, 255) != 0, "StrokeStyleFailed");
            fixed (Point* path = points)
            {
                Check(FPDFAnnot_AddInkStroke(annot, path, (nuint)points.Length) >= 0, "StrokeAddFailed");
            }
        });
    }

    internal void AddNote(int index, PagePoint location, string note)
    {
        WithAnnotation(index, NoteAnnotation, (page, annot) =>
        {
            var width = Math.Min(1, 19 / FPDF_GetPageWidthF(page));
            var height = Math.Min(1, 19 / FPDF_GetPageHeightF(page));
            var left = Math.Min(location.X, 1 - width);
            var top = Math.Min(location.Y, 1 - height);
            var bounds = Enclose([ToNative(page, left, top), ToNative(page, left + width, top + height)]);
            Check(FPDFAnnot_SetRect(annot, bounds) != 0
                && FPDFAnnot_SetColor(annot, 0, 255, 213, 71, 255) != 0, "NotePositionFailed");
            fixed (char* value = note)
            {
                Check(FPDFAnnot_SetStringValue(annot, "Contents", value) != 0, "NoteSaveFailed");
            }
        });
    }

    private void WithAnnotation(int index, int type, Action<nint, nint> action)
    {
        WithPage(index, page =>
        {
            var annotation = FPDFPage_CreateAnnot(page, type);
            Check(annotation != 0, "AnnotationCreateFailed");
            try
            {
                Check(FPDFAnnot_SetFlags(annotation, PrintAnnotation) != 0, "AnnotationFlagsFailed");
                action(page, annotation);
            }
            finally { FPDFPage_CloseAnnot(annotation); }
            return 0;
        });
    }

    internal string? NoteAt(int index, PagePoint position)
    {
        return WithPage<string?>(index, page =>
        {
            var hit = AnnotationAt(page, position, notesOnly: true);
            if (hit < 0) return null;
            var annotation = FPDFPage_GetAnnot(page, hit);
            try
            {
                var length = FPDFAnnot_GetStringValue(annotation, "Contents", null, 0);
                if (length < 2) return "";
                var buffer = new char[length / 2];
                fixed (char* value = buffer)
                {
                    FPDFAnnot_GetStringValue(annotation, "Contents", value, length);
                    return new string(value, 0, buffer.Length - 1);
                }
            }
            finally { FPDFPage_CloseAnnot(annotation); }
        });
    }

    internal void RemoveMarkup(int index, PagePoint position)
    {
        WithPage(index, page =>
        {
            var hit = AnnotationAt(page, position, notesOnly: false);
            Check(hit >= 0, "PickAnnotationToRemove");
            Check(FPDFPage_RemoveAnnot(page, hit) != 0, "AnnotationRemoveFailed");
            return 0;
        });
    }

    private static int AnnotationAt(nint page, PagePoint position, bool notesOnly)
    {
        var point = ToPdf(page, position);
        for (var index = FPDFPage_GetAnnotCount(page) - 1; index >= 0; index--)
        {
            var annot = FPDFPage_GetAnnot(page, index);
            if (annot == 0) continue;
            try
            {
                var type = FPDFAnnot_GetSubtype(annot);
                var canRemove = type is NoteAnnotation or 3 or 4 or 5 or 6 or 7 or 8
                    or HighlightAnnotation or 10 or 11 or 12 or 13 or 14 or InkAnnotation;
                if (notesOnly ? type != NoteAnnotation : !canRemove) continue;
                if (FPDFAnnot_GetRect(annot, out var bounds) != 0 && point.X >= bounds.Left && point.X <= bounds.Right
                    && point.Y >= bounds.Bottom && point.Y <= bounds.Top)
                    return index;
            }
            finally { FPDFPage_CloseAnnot(annot); }
        }
        return -1;
    }

    private static Point ToNative(nint page, double x, double y)
    {
        var point = ToPdf(page, new PagePoint(x, y));
        return new Point((float)point.X, (float)point.Y);
    }

    private static Rect Enclose(IEnumerable<Point> points, float padding = 0)
    {
        var bounds = new Rect(float.PositiveInfinity, float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity);
        foreach (var point in points)
        {
            bounds.Left = Math.Min(bounds.Left, point.X);
            bounds.Top = Math.Max(bounds.Top, point.Y);
            bounds.Right = Math.Max(bounds.Right, point.X);
            bounds.Bottom = Math.Min(bounds.Bottom, point.Y);
        }
        return new Rect(bounds.Left - padding, bounds.Top + padding, bounds.Right + padding, bounds.Bottom - padding);
    }

    internal void InsertBlank(int index, int? sizeFromPage = null)
    {
        var size = sizeFromPage is int source
            ? WithPage(source, page => ((double)FPDF_GetPageWidthF(page), (double)FPDF_GetPageHeightF(page)))
            : (595.276, 841.89);
        var blank = FPDFPage_New(_handle, index, size.Item1, size.Item2);
        Check(blank != 0, "BlankInsertFailed");
        FPDF_ClosePage(blank);
    }

    internal void Rotate(int index, int direction)
    {
        WithPage(index, page =>
        {
            var rotation = FPDFPage_GetRotation(page);
            Check(rotation >= 0, "RotationReadFailed");
            FPDFPage_SetRotation(page, (rotation + direction + 4) % 4);
            return 0;
        });
    }

    internal void Delete(int index)
    {
        var count = Info.PageCount;
        Check(count > 1, "KeepOnePage");
        FPDFPage_Delete(_handle, index);
        Check(Info.PageCount == count - 1, "PageDeleteFailed");
    }

    internal void Move(int index, int destination) =>
        Check(FPDF_MovePages(_handle, &index, 1, destination) != 0, "PageMoveFailed");

    internal int Append(PdfFile source, int[]? pages = null)
    {
        using var other = new PdfDocument(source.Bytes, source.Password);
        var index = Info.PageCount;
        fixed (int* selection = pages)
        {
            Check(FPDF_ImportPagesByIndex(_handle, other._handle, selection, (uint)(pages?.Length ?? 0), index) != 0,
                "PageImportFailed");
        }
        return index;
    }

    internal IReadOnlyList<OutlineEntry> ReadOutline()
    {
        var entries = new List<OutlineEntry>();
        ReadChildren(0, 0, entries, []);
        return entries;
    }

    private void ReadChildren(nint parent, int depth, List<OutlineEntry> entries, HashSet<nint> visited)
    {
        if (depth > 32) return;
        for (var item = FPDFBookmark_GetFirstChild(_handle, parent); item != 0 && visited.Add(item);
            item = FPDFBookmark_GetNextSibling(_handle, item))
        {
            var length = FPDFBookmark_GetTitle(item, null, 0);
            if (length >= 2)
            {
                var buffer = new char[length / 2];
                fixed (char* title = buffer) FPDFBookmark_GetTitle(item, title, length);
                var destination = FPDFBookmark_GetDest(_handle, item);
                var page = destination != 0 ? FPDFDest_GetDestPageIndex(_handle, destination) : -1;
                entries.Add(new OutlineEntry(new string(buffer, 0, buffer.Length - 1), page, depth));
            }
            ReadChildren(item, depth + 1, entries, visited);
        }
    }

    internal PageLink? LinkAt(int index, PagePoint location)
    {
        return WithPage<PageLink?>(index, page =>
        {
            var point = ToPdf(page, location);
            var link = FPDFLink_GetLinkAtPoint(page, point.X, point.Y);
            if (link == 0) return null;
            var destination = FPDFLink_GetDest(_handle, link);
            if (destination != 0) return new PageLink(FPDFDest_GetDestPageIndex(_handle, destination), null);

            var action = FPDFLink_GetAction(link);
            if (action == 0 || FPDFAction_GetType(action) != 3) return null;
            var length = FPDFAction_GetURIPath(_handle, action, null, 0);
            if (length <= 1 || length > 16384) return null;
            var buffer = new byte[length];
            fixed (byte* target = buffer) FPDFAction_GetURIPath(_handle, action, target, length);
            var url = Encoding.UTF8.GetString(buffer, 0, buffer.Length - 1);
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                ? new PageLink(-1, uri)
                : null;
        });
    }
}
