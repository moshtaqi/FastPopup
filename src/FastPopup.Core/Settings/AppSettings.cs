using System.Text.Json.Serialization;

namespace FastPopup.Core.Settings;

public enum ThemeMode { System, Light, Dark }

/// <summary><see cref="Notch"/> hangs the popup from the top centre of the screen.</summary>
public enum OverlayPlacement { Cursor, CenterScreen, LastPosition, Notch }

/// <summary>
/// Which capture strategy to use. <see cref="Auto"/> tries UI Automation first and falls back to a
/// simulated copy, which is the only setting most people should need.
/// </summary>
public enum CaptureMethod { Auto, UiAutomationOnly, ClipboardOnly }

public enum Pronunciation { US, UK }

/// <summary>
/// User-visible configuration, persisted as JSON. Every value is validated on load so a
/// hand-edited or partially-written file can never put the app into an unusable state.
/// </summary>
public sealed record AppSettings
{
    private const int CurrentVersion = 2;

    /// <summary>Zero in files written before the notch existed, when the cursor was the default place.</summary>
    public int Version { get; init; }

    private bool MovesToNotch => Version < 2 && OverlayPosition == OverlayPlacement.Cursor;

    public string GlobalShortcut { get; init; } = "Alt+D";

    public ThemeMode Theme { get; init; } = ThemeMode.System;

    /// <summary>
    /// Off by default. A background utility should not add itself to Windows startup silently;
    /// the first-run window asks for this explicitly instead.
    /// </summary>
    public bool StartWithWindows { get; init; }

    public bool CloseOnBlur { get; init; } = true;

    public OverlayPlacement OverlayPosition { get; init; } = OverlayPlacement.Notch;

    /// <summary>On by default, and local only. Nothing is ever synced or uploaded by this app.</summary>
    public bool HistoryEnabled { get; init; } = true;

    public bool CacheEnabled { get; init; } = true;

    public CaptureMethod CaptureMethod { get; init; } = CaptureMethod.Auto;

    public Pronunciation PreferredPronunciation { get; init; } = Pronunciation.US;

    public bool ShowPartsOfSpeech { get; init; } = true;

    public bool ShowPhonetics { get; init; } = true;

    public bool ShowSynonyms { get; init; } = true;

    public bool ShowExamples { get; init; } = true;

    public int MaxHistoryItems { get; init; } = 1000;

    /// <summary>Remembered only when <see cref="OverlayPosition"/> is <see cref="OverlayPlacement.LastPosition"/>.</summary>
    public int? LastOverlayX { get; init; }

    public int? LastOverlayY { get; init; }

    /// <summary>Set once the first-run window has been acknowledged.</summary>
    public bool FirstRunCompleted { get; init; }

    [JsonIgnore]
    public bool UsesUiAutomation => CaptureMethod is CaptureMethod.Auto or CaptureMethod.UiAutomationOnly;

    [JsonIgnore]
    public bool UsesClipboard => CaptureMethod is CaptureMethod.Auto or CaptureMethod.ClipboardOnly;

    /// <summary>Clamps anything out of range and replaces anything unusable with the default.</summary>
    public AppSettings Validated() => this with
    {
        GlobalShortcut = string.IsNullOrWhiteSpace(GlobalShortcut) ? "Alt+D" : GlobalShortcut.Trim(),
        MaxHistoryItems = Math.Clamp(MaxHistoryItems, 10, 100_000),
        Theme = Enum.IsDefined(Theme) ? Theme : ThemeMode.System,
        OverlayPosition = !Enum.IsDefined(OverlayPosition) || MovesToNotch ? OverlayPlacement.Notch : OverlayPosition,
        Version = CurrentVersion,
        CaptureMethod = Enum.IsDefined(CaptureMethod) ? CaptureMethod : CaptureMethod.Auto,
        PreferredPronunciation = Enum.IsDefined(PreferredPronunciation) ? PreferredPronunciation : Pronunciation.US,
    };
}
