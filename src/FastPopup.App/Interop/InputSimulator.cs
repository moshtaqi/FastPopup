using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>
/// Synthesises the copy keystroke used by the clipboard capture strategy.
///
/// This is the only place the app generates input. It sends Ctrl+C and one unassigned key, and every
/// event is tagged with <see cref="NativeMethods.FastPopupInputSignature"/>. There is no hook, no logging
/// and no reading of keystrokes anywhere in the app.
/// </summary>
internal static class InputSimulator
{
    /// <summary>Modifiers that would corrupt a plain Ctrl+C if they were still held.</summary>
    private static readonly int[] ConflictingModifiers = [VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN, VK_CONTROL];

    /// <summary>
    /// Stops the source application from opening its menu when Alt or Win is let go.
    ///
    /// Windows swallows the D of Alt+D, so the application sees Alt pressed and released on its own,
    /// which means "go to the menu bar". Firefox and many others move focus there, the selection is
    /// no longer the target, and the copy that follows reaches nothing. Any other key in between
    /// cancels that, and this one does nothing anywhere.
    /// </summary>
    public static void MaskMenuKeys()
    {
        if (!IsKeyDown(VK_MENU) && !IsKeyDown(VK_LWIN) && !IsKeyDown(VK_RWIN)) return;

        INPUT[] mask = [Key(VK_UNASSIGNED, down: true), Key(VK_UNASSIGNED, down: false)];
        SendInput((uint)mask.Length, mask, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    /// <summary>Waits briefly for the shortcut to be let go, so that the copy needs no workaround.</summary>
    public static void WaitForModifierRelease(TimeSpan limit)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (stopwatch.Elapsed < limit && ConflictingModifiers.Any(IsKeyDown)) StaExecutor.Wait(TimeSpan.FromMilliseconds(8));
    }

    /// <summary>
    /// Sends Ctrl+C to whichever window has focus.
    ///
    /// Modifiers that are still held are released for the copy and pressed again straight after it.
    /// Without the release, Alt+D would deliver Ctrl+Alt+C and copy nothing. Without the second
    /// press, the D that is still held would start typing itself over the user's selection.
    /// </summary>
    public static bool SendCopy()
    {
        var events = new List<INPUT>(16);
        var held = ConflictingModifiers.Where(IsKeyDown).ToArray();

        foreach (var modifier in held) events.Add(Key(modifier, down: false));

        events.Add(Key(VK_CONTROL, down: true));
        events.Add(Key(VK_C, down: true));
        events.Add(Key(VK_C, down: false));
        events.Add(Key(VK_CONTROL, down: false));

        foreach (var modifier in held) events.Add(Key(modifier, down: true));

        if (held.Length > 0)
        {
            events.Add(Key(VK_UNASSIGNED, down: true));
            events.Add(Key(VK_UNASSIGNED, down: false));
        }

        var buffer = events.ToArray();
        var sent = SendInput((uint)buffer.Length, buffer, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());

        if (sent == buffer.Length)
            return true;

        // A partial send can leave Ctrl stuck down, which would wreck the user's next click.
        // Releasing it explicitly is cheap insurance.
        ReleaseControl();
        return false;
    }

    /// <summary>Belt-and-braces release used when a send fails part way through.</summary>
    public static void ReleaseControl()
    {
        INPUT[] release = [Key(VK_CONTROL, down: false)];
        SendInput(1, release, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(int virtualKey, bool down)
    {
        var flags = down ? 0u : KEYEVENTF_KEYUP;

        // The Windows keys are extended-key codes and are not delivered correctly without the flag.
        if (virtualKey is VK_LWIN or VK_RWIN)
            flags |= KEYEVENTF_EXTENDEDKEY;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)virtualKey,

                    // Supplying the scan code alongside the virtual key keeps applications happy
                    // whether they read one or the other.
                    wScan = (ushort)MapVirtualKey((uint)virtualKey, MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = FastPopupInputSignature,
                },
            },
        };
    }
}
