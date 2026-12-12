using System.Diagnostics;
using FastPopup.App.Interop;
using FastPopup.Core.Settings;

namespace FastPopup.App.Capture;

/// <summary>
/// Runs the capture strategies in order and returns the first that produces text.
///
/// Order is UI Automation, then clipboard, then nothing, which is the sequence the specification
/// asks for: prefer the method that leaves the clipboard alone, fall back to the one that works
/// everywhere, and end at the manual search box rather than at an error.
/// </summary>
internal sealed class SelectionCaptureService : IDisposable
{
    /// <summary>UI Automation answers in milliseconds when it works, so the budget is tight.</summary>
    private static readonly TimeSpan UiAutomationTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Covers the copy round trip plus the snapshot and restore either side of it.</summary>
    private static readonly TimeSpan ClipboardTimeout = TimeSpan.FromMilliseconds(1600);

    // Separate apartments on purpose. UI Automation can block on an unresponsive application, and
    // if it shared a thread with the clipboard strategy it would take the fallback down with it.
    private readonly StaExecutor _automationThread = new("FastPopup.UIA");
    private readonly StaExecutor _clipboardThread = new("FastPopup.Clipboard");

    private readonly UiAutomationCapture _automation;
    private readonly ClipboardCapture _clipboard;
    private readonly Func<AppSettings> _settings;

    public SelectionCaptureService(Func<AppSettings> settings)
    {
        _settings = settings;
        _automation = new UiAutomationCapture(_automationThread);
        _clipboard = new ClipboardCapture(_clipboardThread);
    }

    public async Task<CaptureResult> CaptureAsync(CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var settings = _settings();
        CaptureResult? last = null;

        if (settings.UsesUiAutomation)
        {
            var result = await RunWithTimeoutAsync(_automation, UiAutomationTimeout, ct).ConfigureAwait(false);
            if (result.Status == CaptureStatus.Captured)
                return result with { Duration = stopwatch.Elapsed };

            last = result;

            // A working control that simply had nothing selected is a definitive answer. Sending a
            // copy anyway would disturb the clipboard for no reason.
            if (result.Status == CaptureStatus.NoSelection && !result.WorthCopying && settings.CaptureMethod == Core.Settings.CaptureMethod.Auto)
                return result with { Duration = stopwatch.Elapsed };
        }

        if (settings.UsesClipboard)
        {
            var result = await RunWithTimeoutAsync(_clipboard, ClipboardTimeout, ct).ConfigureAwait(false);
            if (result.Status != CaptureStatus.Unavailable || last is null)
                return result with { Duration = stopwatch.Elapsed };

            last = result;
        }

        return (last ?? CaptureResult.Failed(SelectionSource.None, "No capture strategy is enabled."))
            with { Duration = stopwatch.Elapsed };
    }

    private static async Task<CaptureResult> RunWithTimeoutAsync(
        ISelectionCapture capture,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);

        try
        {
            return await capture.CaptureAsync(timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Failed(capture.Source, $"{capture.Source} capture exceeded {timeout.TotalMilliseconds:F0} ms.");
        }
    }

    public void Dispose()
    {
        _automationThread.Dispose();
        _clipboardThread.Dispose();
    }
}
