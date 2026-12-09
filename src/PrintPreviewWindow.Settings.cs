using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static Paperline.Localization;

namespace Paperline;

internal sealed partial class PrintPreviewWindow
{
    private readonly ComboBox _printer = new() { Name = "PrintPrinterChoice", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _pages = new() { Name = "PrintPages" };
    private readonly NumericUpDown _copies = new()
    {
        Minimum = 1, Maximum = 999, Increment = 1, Value = 1, FormatString = "0", ParsingNumberStyle = NumberStyles.Integer
    };
    private readonly ComboBox _scaling = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _color = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _mediaOptions = new() { Spacing = 9 };
    private readonly StackPanel _advancedOptions = new() { Spacing = 9, Margin = new Avalonia.Thickness(0, 7, 0, 0) };
    private readonly Expander _advanced = new() { HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
    private readonly Button _properties = new() { IsVisible = false };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _rangeError = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly List<(PrinterOption Option, ComboBox Input)> _deviceControls = [];
    private PrinterSettings _settings = new([]);
    private CancellationTokenSource? _settingsRequest;
    private CancellationTokenSource? _sheetRequest;
    private PrintSheet? _measuredSheet;
    private int[]? _selectedPages;
    private string _pageRanges = "";
    private bool _readingPrinter = true;
    private bool _rangeValid = true;
    private bool _inProperties;

    private PrintScaling SelectedScaling => _scaling.SelectedIndex < 0 ? PrintScaling.PrinterDefault : (PrintScaling)_scaling.SelectedIndex;
    private PrintColorMode SelectedColor => _color.SelectedItem is PrinterChoice choice &&
        Enum.TryParse<PrintColorMode>(choice.Value, out var mode) ? mode : PrintColorMode.PrinterDefault;

    private void InitializePrintSettings()
    {
        _pages.Watermark = Translate("PrintAllPages");
        ToolTip.SetTip(_pages, Translate("PageRangeHint", _file.Info.PageCount));
        _scaling.ItemsSource = new[]
        {
            Translate("PrintPrinterDefault"), Translate("PrintFit"), Translate("PrintShrink"), Translate("PrintActualSize")
        };
        _scaling.SelectedIndex = 0;
        UpdateColorOptions(PrintColorMode.PrinterDefault);
        _advanced.Header = Translate("PrintMoreSettings");
        _advanced.Content = _advancedOptions;
        _properties.Classes.Add("cmd");
        _properties.Content = Translate("PrintProperties");
        _notice.Classes.Add("muted");

        var pageField = PrintField("Pages", _pages);
        var copyField = PrintField("PrintCopies", _copies);
        Grid.SetColumn(copyField, 1);
        var selection = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,105"), ColumnSpacing = 9,
            Children = { pageField, copyField }
        };
        foreach (var control in new Control[]
        {
            PrintField("PrintPrinter", _printer), _notice, selection, _rangeError, _mediaOptions,
            PrintField("PrintScaling", _scaling), PrintField("PrintColorMode", _color), _properties, _advanced
        })
            SettingsPanel.Children.Add(control);

        _printer.SelectionChanged += async (_, _) => await LoadPrinterSettingsAsync();
        _pages.TextChanged += async (_, _) => await SetPageRangeAsync();
        _scaling.SelectionChanged += async (_, _) => await MeasureSheetAsync();
        _color.SelectionChanged += (_, _) => UpdateSheet();
        _properties.Click += async (_, _) => await OpenPrinterPropertiesAsync();
    }

    private async Task LoadPrintersAsync()
    {
        _notice.Text = Translate("PrintReadingSettings");
        _notice.IsVisible = true;
        try
        {
            var (printers, defaultPrinter) = OperatingSystem.IsWindows()
                ? await Task.Run(WindowsPdfPrinter.GetPrinters)
                : OperatingSystem.IsLinux()
                    ? await CupsPdfPrinter.GetPrintersAsync()
                    : throw new PdfException(Translate("PrintUnavailable"));
            if (_closed) return;
            if (printers.Length == 0) throw new PdfException(Translate("PrintNoPrinters"));
            _printer.ItemsSource = printers;
            _printer.SelectedItem = printers.FirstOrDefault(name => string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase))
                ?? printers[0];
        }
        catch (Exception exception)
        {
            if (_closed) return;
            _readingPrinter = false;
            _notice.Text = exception.Message;
            _notice.IsVisible = true;
            UpdateButtons();
        }
    }

    private async Task LoadPrinterSettingsAsync()
    {
        if (_closed || _printer.SelectedItem is not string destination) return;
        _settingsRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _settingsRequest = request;
        _readingPrinter = true;
        _notice.IsVisible = true;
        _notice.Text = Translate("PrintReadingSettings");
        _sheetRequest?.Cancel();
        _measuredSheet = null;
        ShowSettings(new PrinterSettings([]));
        UpdateButtons();
        try
        {
            var loaded = OperatingSystem.IsWindows()
                ? await Task.Run(() => WindowsPdfPrinter.GetSettings(destination), request.Token)
                : await CupsPdfPrinter.GetSettingsAsync(destination, request.Token);
            if (request.IsCancellationRequested) return;
            ShowSettings(loaded);
            _notice.IsVisible = false;
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            _notice.Text = Translate("PrintSettingsUnavailable");
        }
        finally
        {
            if (ReferenceEquals(_settingsRequest, request)) _settingsRequest = null;
            if (!request.IsCancellationRequested)
            {
                _readingPrinter = false;
                UpdateButtons();
            }
        }
        if (!request.IsCancellationRequested) await MeasureSheetAsync();
    }

    private void ShowSettings(PrinterSettings settings, bool resetColor = false)
    {
        var color = resetColor ? PrintColorMode.PrinterDefault : SelectedColor;
        _settings = settings;
        _deviceControls.Clear();
        _mediaOptions.Children.Clear();
        _advancedOptions.Children.Clear();
        foreach (var option in settings.Options)
        {
            var current = option.Choices.FirstOrDefault(choice => choice.Value == option.Default);
            var available = current is null
                ? option.Choices.Prepend(new PrinterChoice("", Translate("PrintPrinterDefault"))).ToArray()
                : option.Choices;
            var input = new ComboBox
            {
                ItemsSource = available, SelectedItem = current ?? available[0],
                IsEnabled = available.Length > 1, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            input.SelectionChanged += async (_, _) => await MeasureSheetAsync();
            _deviceControls.Add((option, input));
            var panel = option.Advanced ? _advancedOptions : _mediaOptions;
            panel.Children.Add(LabeledField(option.Label, input));
        }
        _properties.IsVisible = OperatingSystem.IsWindows() && settings.DeviceMode is not null;
        _advanced.IsVisible = _advancedOptions.Children.Count > 0;
        UpdateColorOptions(color);
        UpdateSheet();
    }

    private void UpdateColorOptions(PrintColorMode selected)
    {
        var choices = new List<PrinterChoice> { new(nameof(PrintColorMode.PrinterDefault), Translate("PrintPrinterDefault")) };
        if (_settings.Color?.SupportsColor != false) choices.Add(new(nameof(PrintColorMode.Color), Translate("PrintColor")));
        choices.Add(new(nameof(PrintColorMode.Monochrome), Translate("PrintMonochrome")));
        _color.ItemsSource = choices;
        _color.SelectedItem = choices.FirstOrDefault(choice => choice.Value == selected.ToString()) ?? choices[0];
    }

    private async Task SetPageRangeAsync()
    {
        var text = _pages.Text?.Trim() ?? "";
        try
        {
            _selectedPages = text.Length == 0 ? null : MainWindow.ParsePages(text, _file.Info.PageCount).Order().ToArray();
            _pageRanges = string.Concat(text.Replace('–', '-').Where(character => !char.IsWhiteSpace(character)));
            _rangeError.IsVisible = false;
            _rangeValid = true;
            if (_selectedPages is { } pages && Array.BinarySearch(pages, _page) < 0) await ShowPageAsync(pages[0]);
            else UpdateSheet();
        }
        catch (PdfException exception)
        {
            _rangeValid = false;
            _rangeError.Text = exception.Message;
            _rangeError.IsVisible = true;
        }
        if (!_closed) UpdateButtons();
    }

    private Dictionary<string, string> SelectedOverrides()
    {
        var overrides = new Dictionary<string, string>();
        foreach (var (option, input) in _deviceControls)
        {
            if (input.SelectedItem is PrinterChoice { Value.Length: > 0 } choice && choice.Value != option.Default)
                overrides[option.Key] = choice.Value;
        }
        if (_settings.Color is { DriverKey: { } key } profile)
        {
            var value = SelectedColor switch
            {
                PrintColorMode.Color => profile.ColorValue,
                PrintColorMode.Monochrome => profile.MonochromeValue,
                _ => null
            };
            if (value is not null) overrides[key] = value;
        }
        return overrides;
    }

    private PdfPrintOptions? BuildPrintOptions() => _printer.SelectedItem is string destination
        ? new PdfPrintOptions(destination, _selectedPages, _pageRanges, (int)(_copies.Value ?? 1), SelectedScaling,
            SelectedOverrides(), _settings.DeviceMode, SelectedColor) : null;

    private async Task MeasureSheetAsync()
    {
        if (_closed) return;
        _sheetRequest?.Cancel();
        _measuredSheet = null;
        UpdateSheet();
        if (_readingPrinter || !OperatingSystem.IsWindows() || BuildPrintOptions() is not { } options) return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _sheetRequest = request;
        try
        {
            await Task.Delay(85, request.Token);
            var sheet = await Task.Run(() => WindowsPdfPrinter.GetPreviewSheet(options), request.Token).WaitAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _measuredSheet = sheet;
            UpdateSheet();
        }
        catch (Exception exception) when (exception is OperationCanceledException or PdfException) { }
        finally
        {
            if (ReferenceEquals(_sheetRequest, request)) _sheetRequest = null;
        }
    }

    private async Task OpenPrinterPropertiesAsync()
    {
        if (_printer.SelectedItem is not string destination || _settings.DeviceMode is not { } mode ||
            TryGetPlatformHandle() is not { Handle: not 0 } handle) return;
        _inProperties = true;
        UpdateButtons();
        var changed = false;
        try
        {
            var overrides = SelectedOverrides();
            var color = SelectedColor;
            await Task.Yield();
            if (_closed) return;
            if (WindowsPdfPrinter.ShowProperties(handle.Handle, destination, mode, overrides, color) is { } properties)
            {
                ShowSettings(properties, resetColor: true);
                changed = true;
            }
        }
        catch (Exception exception)
        {
            if (_closed) return;
            PrintMessage.Text = exception.Message;
            PrintMessage.IsVisible = true;
        }
        finally
        {
            _inProperties = false;
            if (!_closed) UpdateButtons();
        }
        if (changed) await MeasureSheetAsync();
    }

    private static Control PrintField(string label, Control input) => LabeledField(Translate(label), input);

    private static Control LabeledField(string label, Control input)
    {
        AutomationProperties.SetName(input, label);
        return new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input }
        };
    }
}
