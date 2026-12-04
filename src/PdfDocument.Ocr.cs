using static Paperline.PdfNative;
using static Paperline.Localization;

namespace Paperline;

internal sealed unsafe partial class PdfDocument
{
    internal PageImage? OcrImage(int index) => WithText<PageImage?>(index, (page, text) =>
        ReadText(text, 0, FPDFText_CountChars(text)).Any(char.IsLetterOrDigit)
            ? null : RenderPageImage(page, 300d / 72, 0, 0, 1));

    internal void AddOcrLayers(IReadOnlyList<OcrPage> recognized)
    {
        if (recognized.Count == 0) return;
        if (!Info.CanEdit) throw new PdfException(Translate("OcrEditingRestricted"));
        var fontData = EditingFont.Value;
        nint font;
        fixed (byte* bytes = fontData)
            font = FPDFText_LoadFont(_handle, bytes, (uint)fontData.Length, 2, 1);
        Check(font != 0, "TextFontEmbedFailed");
        try
        {
            foreach (var result in recognized)
            {
                WithPage(result.Index, page =>
                {
                    foreach (var line in result.Lines) AddInvisibleLine(page, font, line);
                    GenerateContent(page);
                    return 0;
                });
            }
        }
        finally { FPDFFont_Close(font); }
    }

    private void AddInvisibleLine(nint page, nint font, OcrLine line)
    {
        var obj = CreateText(font, 12, line.Text, new Matrix(1, 0, 0, 1, 0, 0), 0xFF000000);
        var inserted = false;
        try
        {
            if (FPDFPageObj_GetBounds(obj, out var left, out var bottom, out var right, out var top) == 0
                || right - left <= 0 || top - bottom <= 0) return;
            var lowerLeft = ToPdf(page, line.BottomLeft);
            var lowerRight = ToPdf(page, line.BottomRight);
            var upperLeft = ToPdf(page, line.TopLeft);
            var a = (lowerRight.X - lowerLeft.X) / (right - left);
            var b = (lowerRight.Y - lowerLeft.Y) / (right - left);
            var c = (upperLeft.X - lowerLeft.X) / (top - bottom);
            var d = (upperLeft.Y - lowerLeft.Y) / (top - bottom);
            var matrix = new Matrix((float)a, (float)b, (float)c, (float)d,
                (float)(lowerLeft.X - a * left - c * bottom), (float)(lowerLeft.Y - b * left - d * bottom));
            Check(FPDFPageObj_SetMatrix(obj, in matrix) != 0 && FPDFTextObj_SetTextRenderMode(obj, 3) != 0, "TextPlacementFailed");
            inserted = FPDFPage_InsertObject(page, obj) != 0;
            Check(inserted, "TextInsertFailed");
        }
        finally { if (!inserted) FPDFPageObj_Destroy(obj); }
    }
}
