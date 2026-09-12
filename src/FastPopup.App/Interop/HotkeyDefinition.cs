using System.Text;
using System.Windows.Input;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>
/// A parsed keyboard shortcut such as <c>Alt+D</c>, in the textual form stored in settings and
/// shown in the settings window.
/// </summary>
public sealed record HotkeyDefinition(bool Control, bool Alt, bool Shift, bool Windows, Key Key)
{
    public static readonly HotkeyDefinition Default = new(Control: false, Alt: true, Shift: false, Windows: false, Key.D);

    /// <summary>True when at least one modifier is present, which Windows requires for a global hotkey.</summary>
    public bool HasModifier => Control || Alt || Shift || Windows;

    public uint Modifiers
    {
        get
        {
            uint value = MOD_NOREPEAT;
            if (Control) value |= MOD_CONTROL;
            if (Alt) value |= MOD_ALT;
            if (Shift) value |= MOD_SHIFT;
            if (Windows) value |= MOD_WIN;
            return value;
        }
    }

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public static bool TryParse(string? text, out HotkeyDefinition definition)
    {
        definition = Default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        bool control = false, alt = false, shift = false, windows = false;
        Key? key = null;

        foreach (var rawToken in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (rawToken.ToLowerInvariant())
            {
                case "ctrl" or "control": control = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win" or "windows" or "meta" or "super": windows = true; break;
                default:
                    if (!TryParseKey(rawToken, out var parsed)) return false;
                    if (key is not null) return false; // More than one non-modifier key.
                    key = parsed;
                    break;
            }
        }

        if (key is null) return false;

        definition = new HotkeyDefinition(control, alt, shift, windows, key.Value);
        return definition.HasModifier;
    }

    private static bool TryParseKey(string token, out Key key)
    {
        // A bare letter or digit is the common case and Enum.TryParse needs help with digits.
        if (token.Length == 1 && char.IsAsciiDigit(token[0]))
            return Enum.TryParse($"D{token}", ignoreCase: true, out key);

        return Enum.TryParse(token, ignoreCase: true, out key) && key != Key.None;
    }

    /// <summary>Builds the canonical text form, with modifiers always in the same order.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        if (Control) text.Append("Ctrl+");
        if (Alt) text.Append("Alt+");
        if (Shift) text.Append("Shift+");
        if (Windows) text.Append("Win+");

        // D1..D0 display as plain digits, which is how people write the shortcut.
        var name = Key.ToString();
        if (name.Length == 2 && name[0] == 'D' && char.IsAsciiDigit(name[1]))
            name = name[1].ToString();

        return text.Append(name).ToString();
    }

    /// <summary>Builds a definition from a live key press, used by the shortcut recorder.</summary>
    public static HotkeyDefinition? FromKeyEvent(Key key, ModifierKeys modifiers)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.System or Key.None)
            return null;

        var definition = new HotkeyDefinition(
            modifiers.HasFlag(ModifierKeys.Control),
            modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Shift),
            modifiers.HasFlag(ModifierKeys.Windows),
            key);

        return definition.HasModifier ? definition : null;
    }
}
