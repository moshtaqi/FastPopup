using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using FastPopup.App.Interop;

namespace FastPopup.App.Capture;

/// <summary>
/// Reads the selection through UI Automation.
///
/// This is the preferred strategy because it never touches the clipboard: nothing is copied,
/// nothing is restored, and there is no race with other applications. It only works where the
/// focused control implements <see cref="TextPattern"/>, which covers most native and managed
/// text controls but not every custom one, so the clipboard strategy remains the fallback.
/// </summary>
internal sealed class UiAutomationCapture : ISelectionCapture
{
    /// <summary>Matches the query cap, so nothing larger is ever pulled out of another app.</summary>
    private const int MaxCharacters = 512;

    private readonly StaExecutor _executor;

    public UiAutomationCapture(StaExecutor executor) => _executor = executor;

    public SelectionSource Source => SelectionSource.UiAutomation;

    public async Task<CaptureResult> CaptureAsync(CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var result = await _executor.RunAsync(Read).WaitAsync(ct).ConfigureAwait(false);
            return result with { Duration = stopwatch.Elapsed };
        }
        catch (OperationCanceledException)
        {
            // The coordinator's timeout fired. A provider that hangs must not hang the overlay.
            return CaptureResult.Failed(SelectionSource.UiAutomation, "UI Automation timed out.") with
            {
                Duration = stopwatch.Elapsed,
            };
        }
        catch (Exception ex)
        {
            return CaptureResult.Failed(SelectionSource.UiAutomation, ex.Message) with { Duration = stopwatch.Elapsed };
        }
    }

    private static CaptureResult Read()
    {
        AutomationElement? focused;

        try
        {
            focused = AutomationElement.FocusedElement;
        }
        catch (Exception ex)
        {
            // Elevated windows and some sandboxed apps refuse to answer a lower-integrity client.
            return CaptureResult.Failed(SelectionSource.UiAutomation, $"No focused element: {ex.Message}");
        }

        if (focused is null)
            return CaptureResult.Failed(SelectionSource.UiAutomation, "No focused element.");

        // Reported as "nothing selected", which also stops the simulated copy from being tried.
        if (IsPassword(focused))
            return CaptureResult.None(SelectionSource.UiAutomation, "Password field.");

        if (!TryGetTextPattern(focused, out var textPattern) || textPattern is null)
            return CaptureResult.Failed(SelectionSource.UiAutomation, "Focused element exposes no TextPattern.");

        TextPatternRange[] selection;

        try
        {
            selection = textPattern.GetSelection();
        }
        catch (InvalidOperationException)
        {
            // The control supports text but not selection, e.g. some read-only viewers.
            return CaptureResult.Failed(SelectionSource.UiAutomation, "Selection not supported by control.");
        }
        catch (Exception ex)
        {
            return CaptureResult.Failed(SelectionSource.UiAutomation, ex.Message);
        }

        if (selection.Length == 0)
            return Nothing(focused);

        // A multi-range selection (column select) is joined with spaces rather than dropped.
        var parts = new List<string>(selection.Length);

        foreach (var range in selection)
        {
            try
            {
                var text = range.GetText(MaxCharacters);
                if (!string.IsNullOrWhiteSpace(text)) parts.Add(text);
            }
            catch (Exception)
            {
                // Skip a range we cannot read and keep whatever else we got.
            }
        }

        var joined = string.Join(' ', parts).Trim();

        return joined.Length == 0
            ? Nothing(focused)
            : new CaptureResult
            {
                Status = CaptureStatus.Captured,
                Text = joined,
                Source = SelectionSource.UiAutomation,
            };
    }

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "chromium",
    };

    /// <summary>
    /// Only browsers get a second chance. Elsewhere an empty selection is believed, because Ctrl+C
    /// with nothing selected copies the whole line in a code editor and stops the program in a terminal.
    /// </summary>
    private static CaptureResult Nothing(AutomationElement focused)
    {
        var browser = false;

        try
        {
            using var process = Process.GetProcessById(focused.Current.ProcessId);
            browser = Browsers.Contains(process.ProcessName);
        }
        catch (Exception)
        {
            // The process ended or will not be inspected. Believe the empty selection.
        }

        return CaptureResult.None(SelectionSource.UiAutomation) with { WorthCopying = browser };
    }

    private static bool IsPassword(AutomationElement element)
    {
        try
        {
            return element.Current.IsPassword;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryGetTextPattern(AutomationElement element, out TextPattern? pattern)
    {
        pattern = null;

        try
        {
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var found) && found is TextPattern text)
            {
                pattern = text;
                return true;
            }
        }
        catch (Exception)
        {
            // Treated the same as "not supported".
        }

        return false;
    }
}
