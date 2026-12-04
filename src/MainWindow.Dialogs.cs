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
    private enum SaveChoice { Cancel, Discard, Save }
    private sealed record PromptResult(string Text);

    private Window Dialog(string title, Control body, params Button[] buttons)
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 7
        };
        foreach (var button in buttons) actions.Children.Add(button);

        return new Window
        {
            Title = title,
            Icon = Icon,
            Width = 455,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(22), Spacing = 17, Children = { body, actions } }
        };
    }

    private static Button DialogButton(string text, bool primary = false)
    {
        var button = new Button { Content = text, IsDefault = primary };
        button.Classes.Add(primary ? "primary" : "cmd");
        return button;
    }

    private static TextBlock DialogText(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 20
    };

    private async Task MessageAsync(string title, string message)
    {
        var okay = DialogButton("OK", primary: true);
        var dialog = Dialog(title, new ScrollViewer { MaxHeight = 340, Content = DialogText(message) }, okay);
        okay.IsCancel = true;
        okay.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private async Task ShowNoticesAsync()
    {
        using var source = typeof(MainWindow).Assembly.GetManifestResourceStream("Paperline.Assets.ThirdPartyNotices.txt")!;
        using var reader = new StreamReader(source);
        var content = new TextBox
        {
            Text = await reader.ReadToEndAsync(),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 395
        };
        var close = DialogButton(Translate("Close"), primary: true);
        var dialog = Dialog(Translate("ThirdPartyNotices"), content, close);
        dialog.Width = 680;
        close.IsCancel = true;
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private Task<SaveChoice> AskToSaveAsync(DocumentTab tab)
    {
        var cancel = DialogButton(Translate("Cancel"));
        var discard = DialogButton(Translate("Discard"));
        var save = DialogButton(tab.Target is null ? Translate("SaveAsEllipsis") : Translate("Save"), primary: true);
        var dialog = Dialog(Translate("UnsavedChanges"), DialogText(Translate("AskSaveFile", tab.Name)),
            cancel, discard, save);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close(SaveChoice.Cancel);
        discard.Click += (_, _) => dialog.Close(SaveChoice.Discard);
        save.Click += (_, _) => dialog.Close(SaveChoice.Save);
        return dialog.ShowDialog<SaveChoice>(this);
    }

    private Task<PromptResult?> PromptAsync(string title, string label, string initial = "", string? watermark = null,
        string? hint = null, bool multiline = false, bool password = false, string? submit = null)
    {
        var input = new TextBox
        {
            Text = initial,
            Watermark = watermark,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 108 : 35,
            MaxHeight = multiline ? 230 : 45
        };
        AutomationProperties.SetName(input, label);
        if (password) input.PasswordChar = '●';

        var body = new StackPanel { Spacing = 8, Children = { DialogText(label), input } };
        if (hint is not null)
        {
            var detail = DialogText(hint);
            detail.Classes.Add("muted");
            body.Children.Add(detail);
        }

        var cancel = DialogButton(Translate("Cancel"));
        var accept = DialogButton(submit ?? Translate("Apply"), primary: true);
        var dialog = Dialog(title, body, cancel, accept);
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close();
        accept.Click += (_, _) => dialog.Close(new PromptResult(input.Text ?? ""));
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        return dialog.ShowDialog<PromptResult?>(this);
    }
}
