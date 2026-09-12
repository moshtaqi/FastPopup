using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastPopup.Core.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON. Writes go to a temporary file first and are
/// then moved into place, so a crash or power loss mid-save cannot leave a truncated settings file.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _path;
    private readonly Lock _gate = new();

    public SettingsStore(string? path = null) => _path = path ?? AppPaths.SettingsFile;

    public event EventHandler<AppSettings>? Changed;

    public AppSettings Current { get; private set; } = new();

    /// <summary>Reads the file, falling back to defaults for a missing or unreadable one.</summary>
    public AppSettings Load()
    {
        lock (_gate)
        {
            AppSettings loaded;

            try
            {
                loaded = File.Exists(_path)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // A corrupt file must not stop the app from starting.
                loaded = new AppSettings();
            }

            Current = loaded.Validated();
            return Current;
        }
    }

    public void Save(AppSettings settings)
    {
        var validated = settings.Validated();

        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(validated, Json));
            File.Move(temporary, _path, overwrite: true);

            Current = validated;
        }

        Changed?.Invoke(this, validated);
    }

    /// <summary>Applies a change to the current settings and persists the result.</summary>
    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        var updated = change(Current);
        Save(updated);
        return Current;
    }
}
