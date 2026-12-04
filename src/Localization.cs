using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace Paperline;

internal enum LanguageChoice { System, English, Czech }

public sealed class Localization : INotifyPropertyChanged
{
    private const string SettingsFile = "language.txt";
    private static readonly ResourceManager Resources = new("Paperline.Strings", typeof(Localization).Assembly);
    public static Localization Current { get; } = new();

    public LabelCatalog Labels { get; private set; }
    internal LanguageChoice Choice { get; private set; }
    internal CultureInfo Culture => Labels.Culture;
    public event PropertyChangedEventHandler? PropertyChanged;

    private Localization()
    {
        Choice = AppSettings.Read(SettingsFile)?.Trim() switch
        {
            "en" => LanguageChoice.English,
            "cs" => LanguageChoice.Czech,
            _ => LanguageChoice.System
        };
        Labels = new(ResolveCulture(Choice));
    }

    private static CultureInfo ResolveCulture(LanguageChoice choice) => CultureInfo.GetCultureInfo(choice switch
    {
        LanguageChoice.English => "en-US",
        LanguageChoice.Czech => "cs-CZ",
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "cs" ? "cs-CZ" : "en-US"
    });

    internal void Select(LanguageChoice choice)
    {
        if (choice == Choice) return;
        AppSettings.Write(SettingsFile, choice switch
        {
            LanguageChoice.English => "en",
            LanguageChoice.Czech => "cs",
            _ => "system"
        });
        Choice = choice;
        Labels = new(ResolveCulture(choice));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Labels)));
    }

    public sealed class LabelCatalog
    {
        internal CultureInfo Culture { get; }
        internal LabelCatalog(CultureInfo culture) => Culture = culture;
        public string this[string key] => Resources.GetString(key, Culture) ?? key;
    }

    internal static string Translate(string key, params object?[] arguments)
    {
        var labels = Current.Labels;
        var text = labels[key];
        return arguments.Length == 0 ? text : string.Format(labels.Culture, text, arguments);
    }
}

internal readonly record struct UiMessage(string Key, params object?[] Arguments)
{
    internal string Text => Localization.Translate(Key, Arguments);
}
