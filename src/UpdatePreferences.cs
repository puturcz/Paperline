using System.Reflection;
using System.Text.Json;

namespace Paperline;

internal sealed record UpdatePreferences(string? Repository, bool Automatic)
{
    private const string SettingsFile = "updates.json";

    internal static UpdatePreferences Load()
    {
        var metadata = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "PaperlineUpdateRepository");
        GitHubUpdater.TryNormalizeRepository(metadata?.Value, out var defaultRepository);
        if (AppSettings.Read(SettingsFile) is { } content)
        {
            try
            {
                var stored = JsonSerializer.Deserialize<UpdatePreferences>(content);
                if (stored is not null && GitHubUpdater.TryNormalizeRepository(stored.Repository, out var repository))
                    return stored with { Repository = repository };
            }
            catch (JsonException) { }
        }
        return new UpdatePreferences(defaultRepository, Automatic: true);
    }

    internal void Save() => AppSettings.Write(SettingsFile, JsonSerializer.Serialize(this));
}
