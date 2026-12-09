using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Paperline;

internal sealed class PrintSheetView : Control
{
    private static readonly IBrush Shadow = new SolidColorBrush(Color.FromArgb(32, 0, 0, 0));
    private static readonly Pen Outline = new(Brushes.LightGray, 1);
    private Bitmap? _image;
    private PrintSheet _sheet;
    private Rect _placement;
    private bool _reversed;

    internal void Update(Bitmap? image, PrintSheet sheet, PageSize page, PrintScaling scaling, bool reversed = false)
    {
        _image = image;
        _sheet = sheet;
        _placement = sheet.Place(page, scaling);
        _reversed = reversed;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_image is not { } image || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var size = _sheet.Size;
        var scale = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        var left = (Bounds.Width - size.Width * scale) / 2;
        var top = (Bounds.Height - size.Height * scale) / 2;
        var paper = new Rect(left, top, size.Width * scale, size.Height * scale);
        Rect OnPaper(Rect rectangle) =>
            new(left + rectangle.X * scale, top + rectangle.Y * scale, rectangle.Width * scale, rectangle.Height * scale);

        context.FillRectangle(Shadow, paper.Translate(new Vector(2, 3)));
        context.FillRectangle(Brushes.White, paper);
        var placement = OnPaper(_placement);
        using (context.PushClip(OnPaper(_sheet.PrintableArea)))
        {
            var center = placement.Center;
            using var orientation = context.PushTransform(_reversed
                ? Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateRotation(Math.PI) * Matrix.CreateTranslation(center.X, center.Y)
                : Matrix.Identity);
            context.DrawImage(image, new Rect(image.Size), placement);
        }
        context.DrawRectangle(Outline, paper);
    }
}
