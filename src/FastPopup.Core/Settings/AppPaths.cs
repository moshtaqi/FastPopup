namespace FastPopup.Core.Settings;

/// <summary>
/// Resolves every on-disk location from the Windows known folders. Nothing is ever written to the
/// install directory, and no path is hardcoded, so Unicode user names work unchanged.
/// </summary>
public static class AppPaths
{
    private const string FolderName = "FastPopup";

    /// <summary>
    /// Set this variable to a folder to keep a development or test copy entirely apart from the
    /// installed app: its own settings, database, logs and single-instance lock.
    /// </summary>
    public const string HomeVariable = "FASTPOPUP_HOME";

    public static string? CustomHome { get; } =
        Environment.GetEnvironmentVariable(HomeVariable) is { Length: > 0 } home ? Path.GetFullPath(home) : null;

    /// <summary>Roaming config: settings follow the user between machines on a domain profile.</summary>
    public static string ConfigDirectory { get; } =
        CustomHome ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);

    /// <summary>Local data: the cache and history database is machine-specific and can be large.</summary>
    public static string DataDirectory { get; } =
        CustomHome ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);

    public static string LogDirectory { get; } = Path.Combine(DataDirectory, "logs");

    public static string SettingsFile { get; } = Path.Combine(ConfigDirectory, "settings.json");

    public static string DatabaseFile { get; } = Path.Combine(DataDirectory, "fastpopup.db");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
