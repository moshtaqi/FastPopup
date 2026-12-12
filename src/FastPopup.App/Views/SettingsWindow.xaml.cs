using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using FastPopup.App.Interop;
using FastPopup.App.Services;
using FastPopup.Core.Dictionary;
using FastPopup.Core.Settings;
using FastPopup.Core.Storage;
using Microsoft.Win32;
using CaptureMethod = FastPopup.Core.Settings.CaptureMethod;
using AppTheme = FastPopup.Core.Settings.ThemeMode;

namespace FastPopup.App.Views;

/// <summary>
/// Settings. Everything applies immediately and is written straight to disk, so there is no OK or
/// Cancel to get wrong, and the shortcut rebinds without needing a restart.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly ThemeManager _theme;
    private readonly App _app;
    private readonly CacheStore? _cache;
    private readonly HistoryStore? _history;
    private readonly FavoritesStore? _favorites;
    private readonly DictionaryService _dictionary;

    private HotkeyDefinition _pendingShortcut = HotkeyDefinition.Default;
    private bool _recording;
    private bool _loading;

    public SettingsWindow(
        SettingsStore settings,
        ThemeManager theme,
        App app,
        CacheStore? cache,
        HistoryStore? history,
        FavoritesStore? favorites,
        DictionaryService dictionary)
    {
        _settings = settings;
        _theme = theme;
        _app = app;
        _cache = cache;
        _history = history;
        _favorites = favorites;
        _dictionary = dictionary;

        InitializeComponent();

        // Same suppression as the overlay: these windows are transparent too.
        TransparentWindowChrome.Apply(this);

        TitleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        PreviewKeyDown += (_, e) =>
        {
            // Escape closes the window, unless the shortcut recorder is capturing keys.
            if (e.Key == Key.Escape && !_recording) Close();
        };

        LoadFromSettings();
    }

    // -------------------------------------------------------------------- load

    private void LoadFromSettings()
    {
        _loading = true;
        var current = _settings.Current;

        if (HotkeyDefinition.TryParse(current.GlobalShortcut, out var parsed)) _pendingShortcut = parsed;
        ShortcutText.Text = Pretty(_pendingShortcut);

        StartWithWindows.IsChecked = StartupRegistration.IsEnabled();
        CloseOnBlur.IsChecked = current.CloseOnBlur;

        ThemeSystem.IsChecked = current.Theme == AppTheme.System;
        ThemeLight.IsChecked = current.Theme == AppTheme.Light;
        ThemeDark.IsChecked = current.Theme == AppTheme.Dark;

        PlaceNotch.IsChecked = current.OverlayPosition == OverlayPlacement.Notch;
        PlaceCursor.IsChecked = current.OverlayPosition == OverlayPlacement.Cursor;
        PlaceCenter.IsChecked = current.OverlayPosition == OverlayPlacement.CenterScreen;
        PlaceLast.IsChecked = current.OverlayPosition == OverlayPlacement.LastPosition;

        CaptureAuto.IsChecked = current.CaptureMethod == CaptureMethod.Auto;
        CaptureUia.IsChecked = current.CaptureMethod == CaptureMethod.UiAutomationOnly;
        CaptureClipboard.IsChecked = current.CaptureMethod == CaptureMethod.ClipboardOnly;

        AudioUs.IsChecked = current.PreferredPronunciation == Pronunciation.US;
        AudioUk.IsChecked = current.PreferredPronunciation == Pronunciation.UK;

        HistoryEnabled.IsChecked = current.HistoryEnabled;
        CacheEnabled.IsChecked = current.CacheEnabled;
        ShowPartsOfSpeech.IsChecked = current.ShowPartsOfSpeech;
        ShowPhonetics.IsChecked = current.ShowPhonetics;
        ShowExamples.IsChecked = current.ShowExamples;
        ShowSynonyms.IsChecked = current.ShowSynonyms;

        VersionText.Text = $"FastPopup {App.Version}";

        RefreshDataSummary();
        _loading = false;
    }

    private void RefreshDataSummary()
    {
        var parts = new List<string>();

        try
        {
            if (_history is not null) parts.Add($"{_history.Count()} lookups in history");
            if (_cache is not null) parts.Add($"{_cache.Count()} cached entries");
            if (_favorites is not null) parts.Add($"{_favorites.Count()} saved words");
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read data counts: {ex.Message}");
        }

        DataSummary.Text = parts.Count == 0
            ? "Local storage is unavailable."
            : string.Join(" · ", parts) + ". All of it stays on this computer.";
    }

    // ---------------------------------------------------------------- shortcut

    private static string Pretty(HotkeyDefinition definition) => definition.ToString().Replace("+", " + ");

    private void OnShortcutClick(object sender, MouseButtonEventArgs e) => ShortcutBox.Focus();

    private void OnShortcutFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _recording = true;
        ShortcutBox.BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        ShortcutStatus.Text = "Listening. Press the combination you want, or Esc to cancel.";
    }

    private void OnShortcutBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        _recording = false;
        ShortcutBox.BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.Border");
        ShortcutText.Text = Pretty(_pendingShortcut);
    }

    /// <summary>
    /// Records a new binding from a live key press and immediately tries to register it, so a
    /// clash with another application is reported on the spot rather than at the next restart.
    /// </summary>
    private void OnShortcutKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording) return;

        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            ShortcutStatus.Text = "Unchanged.";
            return;
        }

        // Alt arrives as Key.System, with the real key in SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var candidate = HotkeyDefinition.FromKeyEvent(key, Keyboard.Modifiers);

        if (candidate is null)
        {
            ShortcutText.Text = "…";
            ShortcutStatus.Text = "Add a modifier such as Ctrl, Alt or Shift.";
            return;
        }

        var registration = _app.RebindShortcut(candidate);

        if (registration.Success)
        {
            _pendingShortcut = candidate;
            ShortcutText.Text = Pretty(candidate);
            ShortcutStatus.Text = "Shortcut updated.";
            Log.Info($"Shortcut rebound to {candidate}.");
        }
        else
        {
            ShortcutText.Text = Pretty(candidate);
            ShortcutStatus.Text = registration.FailureMessage ?? "That shortcut is unavailable.";

            // Put the previous working binding back so the app is never left without one.
            _app.RebindShortcut(_pendingShortcut);
        }
    }

    private void OnResetShortcut(object sender, RoutedEventArgs e)
    {
        var registration = _app.RebindShortcut(HotkeyDefinition.Default);

        if (registration.Success)
        {
            _pendingShortcut = HotkeyDefinition.Default;
            ShortcutText.Text = Pretty(HotkeyDefinition.Default);
            ShortcutStatus.Text = "Shortcut reset.";
        }
        else
        {
            ShortcutStatus.Text = registration.FailureMessage ?? "Could not reset the shortcut.";
        }
    }

    // ----------------------------------------------------------------- toggles

    private void OnStartWithWindowsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var wanted = StartWithWindows.IsChecked == true;

        if (StartupRegistration.Set(wanted))
            _settings.Update(s => s with { StartWithWindows = wanted });
        else
            StartWithWindows.IsChecked = StartupRegistration.IsEnabled();
    }

    private void OnThemeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var mode = ThemeDark.IsChecked == true ? AppTheme.Dark
                 : ThemeLight.IsChecked == true ? AppTheme.Light
                 : AppTheme.System;

        _settings.Update(s => s with { Theme = mode });
        _theme.Apply(mode);
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        _settings.Update(s => s with
        {
            CloseOnBlur = CloseOnBlur.IsChecked == true,
            OverlayPosition = PlaceCenter.IsChecked == true ? OverlayPlacement.CenterScreen
                            : PlaceLast.IsChecked == true ? OverlayPlacement.LastPosition
                            : PlaceCursor.IsChecked == true ? OverlayPlacement.Cursor
                            : OverlayPlacement.Notch,
            CaptureMethod = CaptureUia.IsChecked == true ? CaptureMethod.UiAutomationOnly
                          : CaptureClipboard.IsChecked == true ? CaptureMethod.ClipboardOnly
                          : CaptureMethod.Auto,
            PreferredPronunciation = AudioUk.IsChecked == true ? Pronunciation.UK : Pronunciation.US,
            HistoryEnabled = HistoryEnabled.IsChecked == true,
            CacheEnabled = CacheEnabled.IsChecked == true,
            ShowPartsOfSpeech = ShowPartsOfSpeech.IsChecked == true,
            ShowPhonetics = ShowPhonetics.IsChecked == true,
            ShowExamples = ShowExamples.IsChecked == true,
            ShowSynonyms = ShowSynonyms.IsChecked == true,
        });
    }

    // -------------------------------------------------------------------- data

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        if (_history is null) return;

        if (MessageBox.Show("Delete all lookup history? This cannot be undone.", "FastPopup",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;

        try
        {
            _history.Clear();
            Log.Info("History cleared from settings.");
            RefreshDataSummary();
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear history.", ex);
        }
    }

    private void OnClearCache(object sender, RoutedEventArgs e)
    {
        if (_cache is null) return;

        try
        {
            _cache.Clear();
            _dictionary.ClearMemoryCache();
            Log.Info("Cache cleared from settings.");
            RefreshDataSummary();
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear the cache.", ex);
        }
    }

    /// <summary>Writes saved words as JSON, CSV or Markdown depending on the chosen extension.</summary>
    private void OnExportSaved(object sender, RoutedEventArgs e)
    {
        if (_favorites is null) return;

        List<SavedWord> words;

        try
        {
            words = _favorites.All();
        }
        catch (Exception ex)
        {
            Log.Error("Could not read saved words.", ex);
            return;
        }

        if (words.Count == 0)
        {
            MessageBox.Show("There are no saved words yet.", "FastPopup", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            FileName = $"fastpopup-words-{DateTime.Now:yyyy-MM-dd}",
            DefaultExt = ".csv",
            Filter = "CSV (*.csv)|*.csv|JSON (*.json)|*.json|Markdown (*.md)|*.md",
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            var content = extension switch
            {
                ".json" => JsonSerializer.Serialize(
                    words.Select(w => new
                    {
                        word = w.Query,
                        meaningFa = w.Entry?.AllMeanings.ToArray() ?? [],
                        partOfSpeech = w.Entry?.Groups.FirstOrDefault()?.PartOfSpeech,
                        ipa = w.Entry?.Phonetics.FirstOrDefault()?.Ipa,
                        createdAt = w.CreatedAt,
                        tags = w.Tags,
                        mastery = w.Mastery,
                    }),
                    new JsonSerializerOptions { WriteIndented = true }),

                ".md" => BuildMarkdown(words),
                _ => BuildCsv(words),
            };

            File.WriteAllText(dialog.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Log.Info($"Exported {words.Count} saved words.");
        }
        catch (Exception ex)
        {
            Log.Error("Export failed.", ex);
            MessageBox.Show("The file could not be written.", "FastPopup", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Anki and Excel both read this shape directly.</summary>
    private static string BuildCsv(List<SavedWord> words)
    {
        var builder = new StringBuilder();
        builder.AppendLine("word,meaning,part_of_speech,ipa,saved_at");

        foreach (var word in words)
        {
            builder.AppendLine(string.Join(',',
                Escape(word.Query),
                Escape(string.Join(" / ", word.Entry?.AllMeanings ?? [])),
                Escape(word.Entry?.Groups.FirstOrDefault()?.PartOfSpeech ?? ""),
                Escape(word.Entry?.Phonetics.FirstOrDefault()?.Ipa ?? ""),
                Escape(word.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))));
        }

        return builder.ToString();

        static string Escape(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static string BuildMarkdown(List<SavedWord> words)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Saved words").AppendLine();

        foreach (var word in words)
        {
            builder.AppendLine($"## {word.Query}");

            var ipa = word.Entry?.Phonetics.FirstOrDefault()?.Ipa;
            if (!string.IsNullOrEmpty(ipa)) builder.AppendLine($"`{ipa}`").AppendLine();

            foreach (var group in word.Entry?.Groups ?? [])
            {
                if (!string.IsNullOrEmpty(group.PartOfSpeech)) builder.AppendLine($"**{group.PartOfSpeech}**").AppendLine();
                foreach (var sense in group.Senses) builder.AppendLine($"- {sense.MeaningFa}");
                builder.AppendLine();
            }
        }

        return builder.ToString();
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) => ExternalLauncher.OpenFolder(AppPaths.DataDirectory);

    private void OnOpenLogs(object sender, RoutedEventArgs e) => ExternalLauncher.OpenFolder(AppPaths.LogDirectory);

    private void OnOpenFastdic(object sender, RoutedEventArgs e) => ExternalLauncher.OpenUrl(_dictionary.BuildPublicUrl(string.Empty));

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
