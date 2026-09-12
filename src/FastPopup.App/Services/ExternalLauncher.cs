using System.Diagnostics;
using System.IO;

namespace FastPopup.App.Services;

/// <summary>
/// Opens links in the user's browser.
///
/// The app never hands an arbitrary string to the shell. Only HTTPS URLs on an allowlisted host
/// are launched, so neither a changed provider page nor a malformed query can turn this into a
/// way to start something else.
/// </summary>
internal static class ExternalLauncher
{
    private static readonly string[] AllowedHosts = ["fastdic.com", "www.fastdic.com", "cdn.fastdic.com"];

    public static bool OpenUrl(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            Log.Warn($"Refused to open a non-HTTPS URL on host {uri.Host}.");
            return false;
        }

        if (!AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            Log.Warn($"Refused to open an unexpected host: {uri.Host}.");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the browser.", ex);
            return false;
        }
    }

    /// <summary>Opens a local folder, used by the settings window for the data directory.</summary>
    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the folder.", ex);
        }
    }
}
