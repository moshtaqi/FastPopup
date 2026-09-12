using System.Windows;
using System.Windows.Interop;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>
/// Stops the compositor drawing a frame around the app's borderless windows.
///
/// Every window here is transparent, and the visible card is inset from the window rectangle to
/// leave room for its drop shadow. Anything the system draws therefore lands on the window edge,
/// roughly ten pixels outside the card, and reads as a stray second border floating around it.
/// The card already paints its own rounded corners and border in WPF, so the system frame is not
/// merely misplaced, it is redundant.
/// </summary>
internal static class TransparentWindowChrome
{
    /// <summary>Applies the suppression once the window has a handle.</summary>
    public static void Apply(Window window)
    {
        if (window.IsLoaded || new WindowInteropHelper(window).Handle != nint.Zero)
        {
            Suppress(new WindowInteropHelper(window).Handle);
            return;
        }

        window.SourceInitialized += OnSourceInitialized;

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            Suppress(new WindowInteropHelper(window).Handle);
        }
    }

    public static void Suppress(nint handle)
    {
        if (handle == nint.Zero) return;

        // Rounding the window rectangle would round the transparent shadow margin, not the card.
        var corners = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));

        // Windows 11 draws a one-pixel frame on top-level windows by default. Remove it outright.
        var border = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }
}
