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
            var character = CharacterAt(page, text, point, 5);
            if (character < 0) return null;
            var obj = FPDFText_GetTextObject(text, character);
            if (obj == 0 || FPDFTextObj_GetTextRenderMode(obj) is 3 or 7) return null;
            var count = FPDFPage_CountObjects(page);
            for (var objectIndex = 0; objectIndex < count; objectIndex++)
            {
                if (FPDFPage_GetObject(page, objectIndex) != obj) continue;
                var existing = ReadObjectText(obj, text);
                return string.IsNullOrWhiteSpace(existing) ? null : new TextTarget(objectIndex, existing);
            }

            return null;
        });
    }

    internal void ReplaceText(int index, TextTarget target, string replacement)
    {
        WithPage(index, page =>
        {
            var obj = FPDFPage_GetObject(page, target.ObjectIndex);
            Check(obj != 0 && FPDFPageObj_GetType(obj) == TextObject, "SelectedTextMissing");

            if (replacement.Length == 0)
            {
                RemoveObject(page, obj);
            }
            else if (!TrySetExistingText(page, obj, replacement))
            {
                Check(FPDFPageObj_GetMatrix(obj, out var matrix) != 0, "TextPositionReadFailed");
                Check(FPDFTextObj_GetFontSize(obj, out var size) != 0, "TextSizeReadFailed");
                var color = FPDFPageObj_GetFillColor(obj, out var r, out var g, out var b, out var a) != 0
                    ? (r, g, b, a)
                    : (32u, 34u, 52u, 255u);

                var font = LoadEditFont(replacement);
                try
                {
                    var newObject = CreateText(font, size, replacement, matrix, color);
                    RemoveObject(page, obj);
                    Check(FPDFPage_InsertObjectAtIndex(page, newObject, (nuint)target.ObjectIndex) != 0,
                        "TextReplacementFailed");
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

        var text = FPDFText_LoadPage(page);
        if (text == 0) return false;
        try { return ReadObjectText(obj, text) == replacement; }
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

    internal void AddText(int index, PagePoint location, string text, float size)
    {
        WithPage(index, page =>
        {
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            var font = LoadEditFont(text);
            try
            {
                var lineHeight = size * 1.25 / FPDF_GetPageHeightF(page);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    var position = location with { Y = location.Y + lineHeight * i };
                    var matrix = DisplayMatrix(page, position, 1, 1);
                    var obj = CreateText(font, size, lines[i], matrix, (32, 34, 52, 255));
                    Check(FPDFPage_InsertObject(page, obj) != 0, "TextInsertFailed");
                }
                GenerateContent(page);
            }
            finally { FPDFFont_Close(font); }
            return 0;
        });
    }

    private nint LoadEditFont(string text)
    {
        if (text.All(character => char.IsAscii(character)))
        {
            var standard = FPDFText_LoadStandardFont(_handle, "Helvetica");
            if (standard != 0) return standard;
        }

        using var fontStream = new MemoryStream(EditingFont.Value, writable: false);
        using var typeface = SKTypeface.FromStream(fontStream);
        var printable = string.Concat(text.Where(character => character is not ('\r' or '\n')));
        Check(typeface.ContainsGlyphs(printable),
            "EditingFontMissingCharacters");
        fixed (byte* bytes = EditingFont.Value)
        {
            var embedded = FPDFText_LoadFont(_handle, bytes, (uint)EditingFont.Value.Length, 2, 1);
            if (embedded != 0) return embedded;
        }
        throw new PdfException(Translate("TextFontEmbedFailed"));
    }

    private nint CreateText(nint font, float size, string text, Matrix matrix,
        (uint Red, uint Green, uint Blue, uint Alpha) color)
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
            Check(FPDFPageObj_SetFillColor(obj, color.Red, color.Green, color.Blue, color.Alpha) != 0,
                "TextColorFailed");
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
