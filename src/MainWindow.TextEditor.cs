using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Paperline.Localization;

namespace Paperline;

public sealed partial class MainWindow
{
    private sealed record TextEditResult(string Text, PdfTextFormat Format);
    private PdfTextFormat _addTextFormat = PdfTextFormat.Default;

    private async Task CopyTextFormatAsync(PdfFile file, int page, PagePoint point)
    {
        var format = await Task.Run(() => PdfDocument.Read(file, document => document.FormatAt(page, point)));
        if (format is not { } found)
        {
            _status = Translate("SelectVisibleText");
            return;
        }
        _addTextFormat = found;
        SetTool(EditTool.AddText);
        _status = Translate("TextFormatCopied");
    }

    private async Task AddTextAsync(PdfFile file, PdfCanvas view, PagePoint position, bool snap)
    {
        if (snap && NearestBaseline(await LoadBaselines(file, view), position.Y, view.Bounds.Height) is double line)
            position = position with { Y = line };
        var response = await TextEditorAsync("", _addTextFormat, multiline: true);
        if (response is null || string.IsNullOrWhiteSpace(response.Text)) return;
        await ApplyEditAsync(new("TextAdded"), (document, index) =>
        {
            document.AddText(index, position, response.Text.Replace("\t", "    "), response.Format);
            return index;
        });
        _addTextFormat = response.Format;
    }

    private bool ShouldSnapText(KeyModifiers modifiers) => _tool == EditTool.AddText && !_busy && !_panArmed
        && SnapTextLines.IsChecked == true && (modifiers & KeyModifiers.Shift) == 0;

    private void UpdateBaselineGuide(PdfCanvas view, PointerEventArgs pointer)
    {
        if (!ShouldSnapText(pointer.KeyModifiers) || _file is not { } file)
        {
            view.SetBaselineGuide(null);
            return;
        }
        var loading = LoadBaselines(file, view);
        if (loading.IsCompletedSuccessfully)
            view.SetBaselineGuide(NearestBaseline(loading.Result, view.Position(pointer.GetPosition(view)).Y, view.Bounds.Height));
    }

    private static Task<double[]> LoadBaselines(PdfFile file, PdfCanvas view)
    {
        var page = view.Page;
        return view.TextBaselines ??= Task.Run(() =>
        {
            try { return PdfDocument.Read(file, document => document.ReadTextBaselines(page)); }
            catch (PdfException) { return []; }
        });
    }

    private static double? NearestBaseline(double[] baselines, double position, double pageHeight)
    {
        if (baselines.Length == 0 || pageHeight <= 0) return null;
        var index = Array.BinarySearch(baselines, position);
        if (index >= 0) return baselines[index];
        index = Math.Min(~index, baselines.Length - 1);
        if (index > 0 && Math.Abs(position - baselines[index - 1]) < Math.Abs(position - baselines[index])) index--;
        return Math.Abs(position - baselines[index]) * pageHeight <= 8 ? baselines[index] : null;
    }

    private Task<TextEditResult?> TextEditorAsync(string initial, PdfTextFormat original, bool multiline)
    {
        var input = new TextBox
        {
            Text = initial, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 108 : 35, MaxHeight = multiline ? 220 : 45
        };
        var textLabel = Translate(multiline ? "PlaceText" : "SelectedRun");
        AutomationProperties.SetName(input, textLabel);
        var family = new ComboBox
        {
            ItemsSource = new[] { Translate("FontSans"), Translate("FontSerif"), Translate("FontMono") },
            SelectedIndex = (int)original.Family, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var size = new TextBox { Text = original.Size.ToString("0.##", Localization.Current.Culture), Width = 96 };
        var color = new TextBox { Text = Color.FromUInt32(original.Color).ToString(), Width = 108 };
        var bold = new CheckBox { Content = Translate("Bold"), IsChecked = original.Bold };
        var italic = new CheckBox { Content = Translate("Italic"), IsChecked = original.Italic };
        var sample = DialogText(original.Sample is { } font ? Translate("SampledFont", font.Name) : "");
        sample.Classes.Add("muted");
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 75 };
        AutomationProperties.SetName(preview, Translate("TextPreview"));
        var previewBox = new Border
        {
            Background = Brushes.White, Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(5),
            Child = preview, ClipToBounds = true
        };
        var error = DialogText("");
        error.IsVisible = false;

        var controls = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 10 };
        var sizeColumn = TextEditorField(Translate("FontSizePoints"), size, Translate("FontSizeLabel"));
        var colorColumn = TextEditorField(Translate("TextColor"), color);
        Grid.SetColumn(sizeColumn, 1);
        Grid.SetColumn(colorColumn, 2);
        controls.Children.Add(TextEditorField(Translate("FontFamily"), family));
        controls.Children.Add(sizeColumn);
        controls.Children.Add(colorColumn);

        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                DialogText(textLabel), input, controls,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15, Children = { bold, italic } },
                sample, previewBox, error
            }
        };
        if (!multiline)
        {
            var hint = DialogText(Translate("ReplaceHint"));
            hint.Classes.Add("muted");
            body.Children.Add(hint);
        }
        var cancel = DialogButton(Translate("Cancel"));
        var submit = DialogButton(Translate(multiline ? "AddText" : "Replace"), primary: true);
        var dialog = Dialog(Translate(multiline ? "AddText" : "ReplaceText"), body, cancel, submit);
        dialog.Width = 505;

        bool ReadSize(out float points)
        {
            var value = size.Text?.Trim();
            const NumberStyles style = NumberStyles.AllowDecimalPoint;
            var parsed = float.TryParse(value, style, Localization.Current.Culture, out points)
                || float.TryParse(value, style, CultureInfo.CurrentCulture, out points)
                || float.TryParse(value, style, CultureInfo.InvariantCulture, out points);
            if (value == original.Size.ToString("0.##", Localization.Current.Culture)) points = original.Size;
            return parsed && (points is >= 1 and <= 720 || points == original.Size);
        }

        PdfTextFormat ReadFormat(float points, Color ink)
        {
            var chosen = new PdfTextFormat((PdfTextFamily)Math.Max(0, family.SelectedIndex), points,
                bold.IsChecked == true, italic.IsChecked == true, ink.ToUInt32());
            return chosen.SameFontStyle(original) ? chosen with { Sample = original.Sample } : chosen;
        }

        void RefreshPreview()
        {
            error.IsVisible = false;
            var validSize = ReadSize(out var points);
            var validColor = Color.TryParse(color.Text?.Trim() ?? "", out var ink);
            var format = ReadFormat(validSize ? points : original.Size, validColor ? ink : Color.FromUInt32(original.Color));
            sample.IsVisible = format.Sample is not null;
            preview.FontFamily = new FontFamily(format.Family switch
            {
                PdfTextFamily.Serif => "Times New Roman, Liberation Serif, serif",
                PdfTextFamily.Mono => "Courier New, Liberation Mono, monospace",
                _ => "Arial, Liberation Sans, sans-serif"
            });
            preview.FontSize = Math.Clamp(format.Size * 96d / 72, 10, 30);
            preview.FontWeight = format.Bold ? FontWeight.Bold : FontWeight.Normal;
            preview.FontStyle = format.Italic ? FontStyle.Italic : FontStyle.Normal;
            preview.Foreground = new SolidColorBrush(Color.FromUInt32(format.Color));
            preview.Text = input.Text;
            previewBox.IsVisible = !string.IsNullOrWhiteSpace(input.Text);
        }

        input.TextChanged += (_, _) => RefreshPreview();
        size.TextChanged += (_, _) => RefreshPreview();
        color.TextChanged += (_, _) => RefreshPreview();
        family.SelectionChanged += (_, _) => RefreshPreview();
        bold.IsCheckedChanged += (_, _) => RefreshPreview();
        italic.IsCheckedChanged += (_, _) => RefreshPreview();
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close();
        submit.Click += (_, _) =>
        {
            if (!ReadSize(out var points))
            {
                error.Text = Translate("InvalidTextSize");
                error.IsVisible = true;
                size.Focus();
            }
            else if (!Color.TryParse(color.Text?.Trim() ?? "", out var ink))
            {
                error.Text = Translate("InvalidTextColor");
                error.IsVisible = true;
                color.Focus();
            }
            else dialog.Close(new TextEditResult(input.Text?.Replace("\0", "") ?? "", ReadFormat(points, ink)));
        };
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        RefreshPreview();
        return dialog.ShowDialog<TextEditResult?>(this);
    }

    private static StackPanel TextEditorField(string name, Control input, string? label = null)
    {
        AutomationProperties.SetName(input, name);
        return new StackPanel { Spacing = 3, Children = { DialogText(label ?? name), input } };
    }
}
