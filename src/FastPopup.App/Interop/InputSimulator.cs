using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Interop;

/// <summary>
/// Synthesises the copy keystroke used by the clipboard capture strategy.
///
/// This is the only place the app generates input, it only ever sends Ctrl+C, and every event is
/// tagged with <see cref="NativeMethods.FastPopupInputSignature"/>. There is no hook, no logging
/// and no reading of keystrokes anywhere in the app.
/// </summary>
internal static class InputSimulator
{
    /// <summary>Modifiers that would corrupt a plain Ctrl+C if they were still held.</summary>
    private static readonly int[] ConflictingModifiers = [VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN, VK_CONTROL];

    /// <summary>
    /// Sends Ctrl+C to whichever window has focus.
    ///
    /// The shortcut that triggered capture is almost always still physically held, so Alt, Shift
    /// and Win are released first. Without that, a default binding of Alt+D would deliver
    /// Ctrl+Alt+C to the source application and copy nothing.
    /// </summary>
    public static bool SendCopy()
    {
        var events = new List<INPUT>(10);

        // Release anything held that would combine with the copy.
        foreach (var modifier in ConflictingModifiers)
        {
            if (IsKeyDown(modifier))
                events.Add(Key(modifier, down: false));
        }

        events.Add(Key(VK_CONTROL, down: true));
        events.Add(Key(VK_C, down: true));
        events.Add(Key(VK_C, down: false));
        events.Add(Key(VK_CONTROL, down: false));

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
