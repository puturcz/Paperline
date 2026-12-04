using static Paperline.Localization;

namespace Paperline;

internal static class AppSettings
{
    private static string? PathFor(string name)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(home) ? null : Path.Combine(home, "Paperline", name);
    }

    internal static string? Read(string name)
    {
        if (PathFor(name) is not { } path) return null;
        try { return File.ReadAllText(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Write(string name, string content)
    {
        var path = PathFor(name) ?? throw new IOException(Translate("SettingsFolderUnavailable"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally { PortableExecutable.TryDelete(temporary); }
    }
}
