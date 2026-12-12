using System.Diagnostics;
using FastPopup.App.Interop;

namespace FastPopup.App.Capture;

/// <summary>
/// Reads the selection by sending Ctrl+C to the focused window and watching the clipboard.
///
/// This is the compatibility path: it works anywhere a normal copy works, including applications
/// that expose nothing to UI Automation. The cost is that it touches the clipboard, so the whole
/// sequence is built around putting the user's clipboard back exactly as it was.
/// </summary>
internal sealed class ClipboardCapture : ISelectionCapture
{
    /// <summary>How long to leave the user to let go of the shortcut.</summary>
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// How long to wait for an answer to each copy. The second attempt is for applications that were
    /// busy, or were still reacting to the shortcut, when the first one arrived.
    /// </summary>
    private static readonly TimeSpan[] CopyTimeouts = [TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(450)];

    private readonly StaExecutor _executor;

    public ClipboardCapture(StaExecutor executor) => _executor = executor;

    public SelectionSource Source => SelectionSource.Clipboard;

    public async Task<CaptureResult> CaptureAsync(CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var result = await _executor.RunAsync(Run).WaitAsync(ct).ConfigureAwait(false);
            return result with { Duration = stopwatch.Elapsed };
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Failed(SelectionSource.Clipboard, "Clipboard capture timed out.") with
            {
                Duration = stopwatch.Elapsed,
            };
        }
        catch (Exception ex)
        {
            return CaptureResult.Failed(SelectionSource.Clipboard, ex.Message) with { Duration = stopwatch.Elapsed };
        }
    }

    private static CaptureResult Run()
    {
        // 1. Remember what the clipboard holds, across every format we can round-trip.
        var snapshot = ClipboardGuard.Take();

        // Copying now would destroy something that could not be put back. Typing the word is better.
        if (!snapshot.Readable || snapshot.WouldBeLost)
            return CaptureResult.Failed(SelectionSource.Clipboard, "The clipboard could not be preserved, so nothing was copied.");

        // 2. Record the sequence number so we can tell whether the copy actually landed.
        var before = ClipboardGuard.SequenceNumber();

        // 3. Ask the focused window to copy, then wait for the clipboard to move. Applications
        //    answer asynchronously, so this polls the sequence number rather than guessing.
        InputSimulator.WaitForModifierRelease(ReleaseTimeout);
        var target = NativeMethods.GetForegroundWindow();
        var copied = false;

        foreach (var timeout in CopyTimeouts)
        {
            // The user has moved on to another window. Nothing should be sent there.
            if (NativeMethods.GetForegroundWindow() != target) break;

            if (!InputSimulator.SendCopy())
                return CaptureResult.Failed(SelectionSource.Clipboard, "SendInput did not deliver the copy.");

            copied = ClipboardGuard.WaitForChange(before, timeout);
            if (copied) break;
        }

        // 4. Give up when neither attempt was answered.
        if (!copied)
        {
            // Nothing was copied, which normally just means nothing was selected. The clipboard is
            // untouched in this case, so there is deliberately nothing to restore.
            return CaptureResult.None(SelectionSource.Clipboard, "Clipboard sequence number did not change.");
        }

        // 5. Read what arrived, then note the sequence number our own copy produced.
        var text = ClipboardGuard.ReadText();
        var afterOurCopy = ClipboardGuard.SequenceNumber();

        // 6. Put the user's clipboard back, unless something newer arrived in the meantime.
        var restored = ClipboardGuard.Restore(snapshot, afterOurCopy);

        if (string.IsNullOrWhiteSpace(text))
        {
            // Something was copied but it was not text, for example an image or a file.
            return CaptureResult.None(SelectionSource.Clipboard, "Copied content was not text.") with
            {
                ClipboardRestored = restored,
            };
        }

        return new CaptureResult
        {
            Status = CaptureStatus.Captured,
            Text = text,
            Source = SelectionSource.Clipboard,
            ClipboardRestored = restored,
        };
    }
}
