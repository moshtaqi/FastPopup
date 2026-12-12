using System.Windows;
using System.Windows.Interop;
using FastPopup.Core.Settings;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>
/// Places the overlay on screen.
///
/// All arithmetic here is in physical pixels read straight from Win32, never in WPF's
/// device-independent units. On a multi-monitor desktop where displays run at different scale
/// factors, converting through WPF coordinates is exactly where "half the popup is off-screen"
/// bugs come from.
/// </summary>
internal static class OverlayPositioner
{
    /// <summary>Gap between the cursor and the overlay, in device-independent units.</summary>
    private const double CursorOffset = 16;

    /// <summary>The anchor the overlay was opened against, so it stays put as its height changes.</summary>
    public static POINT? ActiveAnchor { get; private set; }

    public static void ClearAnchor() => ActiveAnchor = null;

    /// <summary>Captures where the overlay should be anchored for this showing.</summary>
    public static POINT CaptureAnchor(OverlayPlacement placement, int? rememberedX, int? rememberedY)
    {
        POINT anchor;

        switch (placement)
        {
            case OverlayPlacement.LastPosition when rememberedX is { } x && rememberedY is { } y:
                anchor = new POINT { X = x, Y = y };
                break;

            case OverlayPlacement.CenterScreen:
            {
                var cursor = CursorPosition();
                var work = WorkAreaFor(cursor);
                anchor = new POINT { X = work.Left + work.Width / 2, Y = work.Top + work.Height / 3 };
                break;
            }

            default:
                anchor = CursorPosition();
                break;
        }

        ActiveAnchor = anchor;
        return anchor;
    }

    /// <summary>
    /// Moves the window so it sits beside the anchor and stays wholly inside the work area of the
    /// monitor the anchor is on. Called on every show and again whenever the content resizes.
    /// </summary>
    /// <param name="card">
    /// The visible card inside the window, in device-independent units. The window itself is larger
    /// and transparent, so that the card can animate without the window having to resize.
    /// </param>
    public static void Place(Window window, OverlayPlacement placement, Rect card)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == nint.Zero) return;

        if (!GetWindowRect(handle, out var bounds)) return;

        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var anchor = ActiveAnchor ?? CursorPosition();
        var work = WorkAreaFor(anchor);

        var scale = DpiScaleFor(handle);

        if (placement == OverlayPlacement.Notch)
        {
            SetWindowPos(handle, HWND_TOPMOST, work.Left + (work.Width - bounds.Width) / 2, work.Top, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            return;
        }

        var width = (int)Math.Ceiling(card.Width * scale);
        var height = (int)Math.Ceiling(card.Height * scale);
        var offset = (int)Math.Round(CursorOffset * scale);

        int x, y;

        if (placement == OverlayPlacement.CenterScreen)
        {
            x = anchor.X - width / 2;
            y = anchor.Y - height / 3;
        }
        else
        {
            // Prefer down and to the right of the cursor, and flip to the other side when the
            // overlay would spill past the edge rather than letting it hang off screen.
            x = anchor.X + offset;
            if (x + width > work.Right) x = anchor.X - width - offset;

            y = anchor.Y + offset;
            if (y + height > work.Bottom) y = anchor.Y - height - offset;
        }

        // Final clamp. Flipping can still overshoot on a small display or with a tall result.
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));

        x -= (int)Math.Round(card.X * scale);
        y -= (int)Math.Round(card.Y * scale);

        SetWindowPos(handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>Height available on the anchor's monitor, in that window's device-independent units.</summary>
    public static double AvailableHeight(Window window) =>
        WorkAreaFor(ActiveAnchor ?? CursorPosition()).Height / DpiScaleFor(new WindowInteropHelper(window).Handle);

    /// <summary>Where the popup was anchored, for the remember-last-position setting.</summary>
    public static (int X, int Y)? CurrentPosition() => ActiveAnchor is { } anchor ? (anchor.X, anchor.Y) : null;

    public static POINT CursorPosition() =>
        GetCursorPos(out var point) ? point : new POINT { X = 0, Y = 0 };

    /// <summary>Work area excludes the taskbar, which is what keeps the overlay clear of it.</summary>
    private static RECT WorkAreaFor(POINT point)
    {
        var monitor = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };

        if (monitor != nint.Zero && GetMonitorInfo(monitor, ref info))
            return info.rcWork;

        // Fall back to the primary display's full bounds if the query fails.
        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = (int)SystemParameters.PrimaryScreenWidth,
            Bottom = (int)SystemParameters.PrimaryScreenHeight,
        };
    }

    private static double DpiScaleFor(nint handle)
    {
        var dpi = GetDpiForWindow(handle);
        if (dpi == 0) dpi = GetDpiForSystem();
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }
}
