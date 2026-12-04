namespace Paperline;

internal enum PdfTextFamily { Sans, Serif, Mono }

internal sealed record PdfFontSample(int Page, int ObjectIndex, string Name);

internal readonly record struct PdfTextFormat(PdfTextFamily Family, float Size, bool Bold, bool Italic, uint Color,
    PdfFontSample? Sample = null)
{
    internal static PdfTextFormat Default => new(PdfTextFamily.Sans, 14, false, false, 0xFF202234);

    internal bool SameFontStyle(PdfTextFormat other) => Family == other.Family && Bold == other.Bold && Italic == other.Italic;
}
