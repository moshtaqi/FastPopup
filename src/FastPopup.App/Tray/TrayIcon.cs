using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Interop;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Tray;

/// <summary>
/// The notification-area icon, built straight on Shell_NotifyIcon.
///
/// Going native here rather than borrowing the Windows Forms component keeps the app free of a
/// second UI framework and, more usefully, lets the menu be an ordinary WPF
/// <see cref="ContextMenu"/> that picks up the same theme as the overlay.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = WM_APP + 1;
    private const uint IconId = 1;

    private static readonly nint MessageOnlyParent = -3;

    private readonly HwndSource _source;
    private nint _icon;
    private bool _added;
    private bool _disposed;

    public TrayIcon(string tooltip)
    {
        var parameters = new HwndSourceParameters("FastPopup.TraySink")
        {
            ParentWindow = MessageOnlyParent,
            WindowStyle = 0,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(OnMessage);

        _icon = LoadApplicationIcon();

        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _source.Handle,
            uID = IconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = Truncate(tooltip, 127),
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    /// <summary>Assigned by the app so the menu can be themed and populated in one place.</summary>
    public ContextMenu? Menu { get; set; }

    /// <summary>Raised on a left click or double click, which opens the search overlay.</summary>
    public event EventHandler? Activated;

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != CallbackMessage) return nint.Zero;

        switch ((int)lParam)
        {
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
                handled = true;
                Activated?.Invoke(this, EventArgs.Empty);
                break;

            case WM_RBUTTONUP:
                handled = true;
                ShowMenu();
                break;
        }

        return nint.Zero;
    }

    private void ShowMenu()
    {
        if (Menu is null) return;

        // Windows requires the owning window to be foreground, otherwise the menu refuses to close
        // when the user clicks elsewhere and is left stranded on screen.
        SetForegroundWindow(_source.Handle);

        Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        Menu.IsOpen = true;
    }

    /// <summary>
    /// Takes the icon already embedded in the executable, so no loose .ico file has to ship
    /// alongside the app or be found at runtime.
    /// </summary>
    private static nint LoadApplicationIcon()
    {
        try
        {
            var executable = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;

            if (!string.IsNullOrEmpty(executable))
            {
                ExtractIconEx(executable, 0, out var large, out var small, 1);

                if (small != nint.Zero)
                {
                    if (large != nint.Zero) DestroyIcon(large);
                    return small;
                }

                if (large != nint.Zero) return large;
            }
        }
        catch (Exception)
        {
            // Falls through to no icon, which Windows draws as a blank placeholder rather than
            // failing. Not worth taking the app down for.
        }

        return nint.Zero;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_disposed || !_added) return;

        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _source.Handle,
            uID = IconId,
            uFlags = NIF_TIP,
            szTip = Truncate(tooltip, 127),
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _source.Handle,
                uID = IconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty,
            };

            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        if (_icon != nint.Zero)
        {
            DestroyIcon(_icon);
            _icon = nint.Zero;
        }

        _source.RemoveHook(OnMessage);
        _source.Dispose();
    }
}
