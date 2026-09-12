using Microsoft.Win32;

namespace FastPopup.App.Services;

/// <summary>
/// Adds or removes the app from per-user Windows startup.
///
/// This writes the documented <c>HKCU\...\CurrentVersion\Run</c> value, which is the supported
/// mechanism for a per-user background app. It is under HKCU only: nothing here needs, or asks
/// for, administrator rights or a machine-wide change.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FastPopup";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string value && value.Contains("FastPopup", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the startup registration: {ex.Message}");
            return false;
        }
    }

    /// <summary>Returns whether the requested state was achieved.</summary>
    public static bool Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);

            if (key is null)
            {
                Log.Warn("Startup registry key is unavailable.");
                return false;
            }

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Info("Removed FastPopup from Windows startup.");
                return true;
            }

            var executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable))
            {
                Log.Warn("Could not determine the executable path for startup registration.");
                return false;
            }

            // Quoted so a path containing spaces still launches.
            key.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
            Log.Info("Registered FastPopup to start with Windows.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to update the startup registration.", ex);
            return false;
        }
    }
}
