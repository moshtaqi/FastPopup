namespace FastPopup.App.Capture;

/// <summary>Which strategy produced a selection.</summary>
public enum SelectionSource
{
    None,
    UiAutomation,
    Clipboard,
}

public enum CaptureStatus
{
    /// <summary>Text was retrieved.</summary>
    Captured,

    /// <summary>The strategy worked but nothing was selected. The overlay opens for manual input.</summary>
    NoSelection,

    /// <summary>The strategy could not run here, for example an elevated or restricted window.</summary>
    Unavailable,
}

public sealed record CaptureResult
{
    public required CaptureStatus Status { get; init; }
    public string? Text { get; init; }
    public SelectionSource Source { get; init; } = SelectionSource.None;

    /// <summary>Whether the user's clipboard was put back as it was. Null when untouched.</summary>
    public bool? ClipboardRestored { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>
    /// True when a browser's focused field reported no selection. The highlighted text may still be
    /// elsewhere on the page: Google Docs draws its own text and keeps focus in an empty field.
    /// </summary>
    public bool WorthCopying { get; init; }

    /// <summary>Technical detail for the log only; never shown to the user verbatim.</summary>
    public string? Diagnostic { get; init; }

    public static CaptureResult None(SelectionSource source, string? diagnostic = null) =>
        new() { Status = CaptureStatus.NoSelection, Source = source, Diagnostic = diagnostic };

    public static CaptureResult Failed(SelectionSource source, string? diagnostic = null) =>
        new() { Status = CaptureStatus.Unavailable, Source = source, Diagnostic = diagnostic };
}

/// <summary>
/// One way of reading the current selection. Keeping this behind an interface is what lets the
/// clipboard strategy and the UI Automation strategy be swapped, ordered or disabled by setting.
/// </summary>
public interface ISelectionCapture
{
    SelectionSource Source { get; }

    Task<CaptureResult> CaptureAsync(CancellationToken ct = default);
}
