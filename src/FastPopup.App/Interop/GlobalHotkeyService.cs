using System.Runtime.InteropServices;
using System.Windows.Interop;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

public sealed record HotkeyRegistration(bool Success, HotkeyDefinition Definition, string? FailureMessage);

/// <summary>
/// Owns the system-wide shortcut.
///
/// Windows delivers <c>WM_HOTKEY</c> to a window, so this creates a message-only window purely to
/// receive it. That is the whole mechanism: there is no keyboard hook and no polling, so the app
/// is never told about any key the user presses other than the shortcut it registered.
/// </summary>
internal sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0xF457;

    /// <summary>HWND_MESSAGE. A child of this is never shown and receives messages only.</summary>
    private static readonly nint MessageOnlyParent = -3;

    private readonly HwndSource _source;
    private HotkeyDefinition? _registered;
    private bool _disposed;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("FastPopup.HotkeySink")
        {
            ParentWindow = MessageOnlyParent,
            WindowStyle = 0,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(OnMessage);
    }

    /// <summary>Raised on the UI thread when the registered shortcut is pressed.</summary>
    public event EventHandler? Pressed;

    public HotkeyDefinition? Current => _registered;

    /// <summary>
    /// Registers <paramref name="definition"/>, replacing any previous binding. Failure is reported
    /// rather than thrown: another application holding the combination is a normal situation the
    /// settings window has to explain.
    /// </summary>
    public HotkeyRegistration Register(HotkeyDefinition definition)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Unregister();

        if (!definition.HasModifier)
            return new HotkeyRegistration(false, definition, "A shortcut needs at least one modifier key.");

        if (RegisterHotKey(_source.Handle, HotkeyId, definition.Modifiers, definition.VirtualKey))
        {
            _registered = definition;
            return new HotkeyRegistration(true, definition, null);
        }

        var error = Marshal.GetLastWin32Error();

        // 1409 is ERROR_HOTKEY_ALREADY_REGISTERED, by far the most common failure.
        var message = error == 1409
            ? $"{definition} is already registered by another application. Choose another shortcut."
            : $"Windows refused to register {definition} (error {error}).";

        return new HotkeyRegistration(false, definition, message);
    }

    public void Unregister()
    {
        if (_registered is null) return;

        UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = null;
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY || wParam != HotkeyId)
            return nint.Zero;

        handled = true;

        // Before anything else, while Alt is still down.
        InputSimulator.MaskMenuKeys();

        Pressed?.Invoke(this, EventArgs.Empty);
        return nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Unregister();
        _source.RemoveHook(OnMessage);
        _source.Dispose();
    }
}
