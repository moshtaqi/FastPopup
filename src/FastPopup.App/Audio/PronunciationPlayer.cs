using System.Windows.Media;

namespace FastPopup.App.Audio;

/// <summary>
/// Plays word pronunciations straight from the provider's CDN.
///
/// The URL is re-validated here even though the parser already checked it. Playback is the point
/// where a bad URL would actually reach the network, so the allowlist is enforced at both ends.
/// </summary>
internal sealed class PronunciationPlayer : IDisposable
{
    private const string AllowedHostSuffix = "fastdic.com";

    private readonly MediaPlayer _player = new();
    private bool _disposed;

    public PronunciationPlayer()
    {
        _player.MediaFailed += (_, args) => Failed?.Invoke(this, args.ErrorException?.Message ?? "Playback failed.");
    }

    /// <summary>Raised when audio cannot be played, so the caller can log it quietly.</summary>
    public event EventHandler<string>? Failed;

    /// <summary>
    /// Starts <paramref name="url"/>, stopping whatever was playing first so two pronunciations
    /// can never overlap.
    /// </summary>
    public bool Play(string? url)
    {
        if (_disposed || string.IsNullOrWhiteSpace(url)) return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowed(uri))
            return false;

        try
        {
            _player.Stop();
            _player.Close();
            _player.Open(uri);
            _player.Play();
            return true;
        }
        catch (Exception ex)
        {
            Failed?.Invoke(this, ex.Message);
            return false;
        }
    }

    public void Stop()
    {
        if (_disposed) return;

        try
        {
            _player.Stop();
        }
        catch (Exception)
        {
            // Stopping an already-stopped player is not worth surfacing.
        }
    }

    private static bool IsAllowed(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals(AllowedHostSuffix, StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith("." + AllowedHostSuffix, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _player.Stop();
        _player.Close();
    }
}
