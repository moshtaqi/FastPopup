using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using FastPopup.App.Audio;
using FastPopup.App.Capture;
using FastPopup.App.Interop;
using FastPopup.App.Services;
using FastPopup.App.Tray;
using FastPopup.App.ViewModels;
using FastPopup.App.Views;
using FastPopup.Core.Dictionary;
using FastPopup.Core.Dictionary.Providers;
using FastPopup.Core.Http;
using FastPopup.Core.Settings;
using FastPopup.Core.Storage;
using FastPopup.Core.Text;

using AppTheme = FastPopup.Core.Settings.ThemeMode;

namespace FastPopup.App;

/// <summary>
/// Composition root and application lifetime.
///
/// The app has no main window: it starts into the tray, keeps one hidden overlay ready so the
/// shortcut can show it immediately, and only exits when the user asks it to.
/// </summary>
public partial class App : Application
{
    /// <summary>Named so a second launch can detect the first and bow out.</summary>
    private const string InstanceMutexName = @"Local\FastPopup.SingleInstance";

    private Mutex? _instanceMutex;
    private bool _ownsInstance;

    private SettingsStore _settings = null!;
    private ThemeManager _theme = null!;
    private AppDatabase? _database;
    private CacheStore? _cache;
    private HistoryStore? _history;
    private FavoritesStore? _favorites;
    private HttpClient? _http;
    private DictionaryService _dictionary = null!;
    private SelectionCaptureService _capture = null!;
    private GlobalHotkeyService _hotkeys = null!;
    private PronunciationPlayer _audio = null!;
    private TrayIcon _tray = null!;
    private OverlayWindow _overlay = null!;
    private OverlayViewModel _overlayViewModel = null!;

    private readonly HistoryTrail _historyTrail = new();
    private CancellationTokenSource? _captureCancellation;

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.2.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!ClaimSingleInstance())
        {
            // A second copy adds nothing and would fight over the global shortcut.
            Shutdown();
            return;
        }

        var verbose = e.Args.Contains("--debug", StringComparer.OrdinalIgnoreCase);

        AppPaths.EnsureCreated();
        Log.Initialise(verbose);
        Log.Info($"FastPopup {Version} starting. Verbose logging: {verbose}.");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled dispatcher exception.", args.Exception);
            args.Handled = true; // A background utility should survive a UI-thread fault.
        };

        _settings = new SettingsStore();
        var current = _settings.Load();

        _theme = new ThemeManager();
        _theme.Apply(current.Theme);

        BuildStorage();
        BuildDictionary();

        _capture = new SelectionCaptureService(() => _settings.Current);
        _audio = new PronunciationPlayer();
        _audio.Failed += (_, message) => Log.Warn($"Pronunciation playback failed: {message}");

        BuildOverlay();
        BuildTray();
        BuildHotkeys(current);

        RefreshHistoryTrail();

        if (!current.FirstRunCompleted)
            ShowFirstRun();
    }

    // ------------------------------------------------------------- construction

    /// <summary>A copy with its own data folder is a separate app and may run beside the installed one.</summary>
    private static string InstanceName() =>
        AppPaths.CustomHome is { } home
            ? $"{InstanceMutexName}.{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(home.ToUpperInvariant())))[..16]}"
            : InstanceMutexName;

    private bool ClaimSingleInstance()
    {
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceName(), out _ownsInstance);
        return _ownsInstance;
    }

    private void BuildStorage()
    {
        try
        {
            _database = AppDatabase.Open(AppPaths.DatabaseFile);
            _cache = new CacheStore(_database);
            _history = new HistoryStore(_database);
            _favorites = new FavoritesStore(_database);

            var pruned = _cache.PruneExpired(TimeSpan.FromDays(30));
            Log.Info($"Database ready at schema {_database.SchemaVersion}. Pruned {pruned} expired cache rows.");
        }
        catch (Exception ex)
        {
            // Without storage the app still looks words up; it just cannot cache or remember them.
            Log.Error("Storage is unavailable. Continuing without cache or history.", ex);
            _database = null;
            _cache = null;
            _history = null;
            _favorites = null;
        }
    }

    private void BuildDictionary()
    {
        _http = FastPopupHttpClient.Create(Version);

        IDictionaryProvider provider = new FastdicProvider(_http);

#if DEBUG
        // The mock provider exists only so the overlay can be developed without network calls.
        // It is compiled out of Release builds so a shipped app can never invent a definition.
        if (Environment.GetCommandLineArgs().Contains("--mock", StringComparer.OrdinalIgnoreCase))
        {
            provider = new MockDictionaryProvider();
            Log.Warn("Using the mock dictionary provider. Results are not real.");
        }
#endif

        _dictionary = new DictionaryService(provider, () => _settings.Current, _cache, _history);
    }

    private void BuildOverlay()
    {
        _overlayViewModel = new OverlayViewModel(_dictionary, () => _settings.Current);
        _overlay = new OverlayWindow(_overlayViewModel, () => _settings.Current);

        _overlayViewModel.CopyRequested += (_, text) => CopyToClipboard(text);
        _overlayViewModel.SaveRequested += (_, _) => ToggleFavorite();
        _overlayViewModel.OpenExternallyRequested += (_, _) => OpenOnFastdic();
        _overlayViewModel.PlayRequested += (_, phonetic) => _audio.Play(phonetic.AudioUrl);

        _overlayViewModel.ResultShown += (_, fromHistory) =>
        {
            UpdateSavedState();
            if (!fromHistory) RefreshHistoryTrail();
        };

        _overlay.HistoryStepRequested += (_, step) => StepHistory(step);
        _overlay.PositionRemembered += (_, position) =>
            _settings.Update(s => s with { LastOverlayX = position.X, LastOverlayY = position.Y });

        // Creating the handle now means the first shortcut press shows an already-built window.
        _overlay.ShowPassive();
        _overlay.Hide();
    }

    private void BuildTray()
    {
        _tray = new TrayIcon($"FastPopup {Version}");
        _tray.Activated += (_, _) => OpenForManualSearch();
        _tray.Menu = BuildTrayMenu();
    }

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();

        var title = new MenuItem { Header = "FastPopup", IsEnabled = false };
        menu.Items.Add(title);
        menu.Items.Add(new Separator());

        var search = new MenuItem { Header = "Search" };
        search.Click += (_, _) => OpenForManualSearch();
        menu.Items.Add(search);

        var history = new MenuItem { Header = "History" };
        history.Click += (_, _) => ShowHistory();
        menu.Items.Add(history);

        var settings = new MenuItem { Header = "Settings" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        menu.Items.Add(new Separator());

        var startup = new MenuItem { Header = "Start with Windows", IsCheckable = true };
        startup.Loaded += (_, _) => startup.IsChecked = StartupRegistration.IsEnabled();
        startup.Click += (_, _) =>
        {
            var enabled = startup.IsChecked;
            if (StartupRegistration.Set(enabled))
                _settings.Update(s => s with { StartWithWindows = enabled });
            else
                startup.IsChecked = StartupRegistration.IsEnabled();
        };
        menu.Items.Add(startup);

        menu.Items.Add(new Separator());

        var quit = new MenuItem { Header = "Quit" };
        quit.Click += (_, _) => QuitApplication();
        menu.Items.Add(quit);

        return menu;
    }

    private void BuildHotkeys(AppSettings settings)
    {
        _hotkeys = new GlobalHotkeyService();
        _hotkeys.Pressed += (_, _) => OnHotkeyPressed();

        if (!HotkeyDefinition.TryParse(settings.GlobalShortcut, out var definition))
        {
            Log.Warn($"Could not parse the configured shortcut '{settings.GlobalShortcut}'. Falling back to the default.");
            definition = HotkeyDefinition.Default;
        }

        var registration = _hotkeys.Register(definition);

        if (registration.Success)
        {
            Log.Info($"Global shortcut {definition} registered.");
        }
        else
        {
            Log.Warn($"Shortcut registration failed: {registration.FailureMessage}");
            ShowShortcutProblem(registration.FailureMessage);
        }
    }

    /// <summary>Re-registers after the user edits the shortcut, without restarting the app.</summary>
    public HotkeyRegistration RebindShortcut(HotkeyDefinition definition)
    {
        var registration = _hotkeys.Register(definition);

        if (registration.Success)
            _settings.Update(s => s with { GlobalShortcut = definition.ToString() });

        return registration;
    }

    // -------------------------------------------------------------- interaction

    /// <summary>
    /// The shortcut path: show the popup at once, capture the selection while the source
    /// application still has focus, then take focus and look the word up.
    /// </summary>
    private async void OnHotkeyPressed()
    {
        try
        {
            var stopwatch = Stopwatch.StartNew();

            _captureCancellation?.Cancel();
            _captureCancellation?.Dispose();
            _captureCancellation = new CancellationTokenSource();
            var token = _captureCancellation.Token;

            _overlayViewModel.EnterCapturingState();
            _overlay.ShowPassive();

            var capture = await _capture.CaptureAsync(token).ConfigureAwait(true);

            Log.Info(
                $"Capture {capture.Status} via {capture.Source} in {capture.Duration.TotalMilliseconds:F0} ms. " +
                $"Clipboard restored: {capture.ClipboardRestored?.ToString() ?? "n/a"}. " +
                $"Text: {Log.Redact(capture.Text)}");

            if (capture.Diagnostic is not null) Log.Debug($"Capture detail: {capture.Diagnostic}");

            if (capture.Status == CaptureStatus.Captured && capture.Text is not null)
            {
                var normalized = QueryNormalizer.Normalize(capture.Text);

                if (!normalized.IsEmpty)
                {
                    _overlay.ActivateForInput(normalized.Display);
                    Log.Debug($"Overlay visible {stopwatch.ElapsedMilliseconds} ms after the shortcut.");
                    await _overlayViewModel.SearchAsync().ConfigureAwait(true);
                    return;
                }
            }

            // Nothing usable was selected, so fall back to the manual search box.
            _overlayViewModel.ResetToIdle();
            _overlay.ActivateForInput(null);
        }
        catch (Exception ex)
        {
            Log.Error("The shortcut handler failed.", ex);
        }
    }

    private void OpenForManualSearch()
    {
        _overlayViewModel.ResetToIdle();
        _overlay.ShowPassive();
        _overlay.ActivateForInput(null);
    }

    private void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            // The meanings only: no labels, no part of speech, nothing from the interface.
            Clipboard.SetText(text);
            Log.Info("Copied meanings to the clipboard.");
        }
        catch (Exception ex)
        {
            Log.Error("Could not write to the clipboard.", ex);
        }
    }

    private void ToggleFavorite()
    {
        if (_favorites is null || _overlayViewModel.CurrentEntry is null) return;

        try
        {
            var entry = _overlayViewModel.CurrentEntry;
            var saved = _favorites.Toggle(entry.Query, entry);
            _overlayViewModel.IsSaved = saved;
            Log.Info(saved ? "Saved a word." : "Removed a saved word.");
        }
        catch (Exception ex)
        {
            Log.Error("Could not update saved words.", ex);
        }
    }

    private void UpdateSavedState()
    {
        if (_favorites is null || _overlayViewModel.CurrentEntry is null) return;

        try
        {
            _overlayViewModel.IsSaved = _favorites.IsSaved(_overlayViewModel.CurrentEntry.Query);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read saved state: {ex.Message}");
        }
    }

    private void OpenOnFastdic()
    {
        var query = _overlayViewModel.Query?.Trim();
        var url = _dictionary.BuildPublicUrl(string.IsNullOrEmpty(query) ? string.Empty : query);
        ExternalLauncher.OpenUrl(url);
    }

    // ------------------------------------------------------------------ history

    private void RefreshHistoryTrail()
    {
        if (_history is null) return;

        try
        {
            _historyTrail.Reset(_history.Recent(50).Where(h => h.Successful).Select(h => h.Query));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read history: {ex.Message}");
        }
    }

    /// <summary>Alt+Up and Alt+Down walk back and forth through recent lookups.</summary>
    private void StepHistory(HistoryStep step)
    {
        var query = step == HistoryStep.Older ? _historyTrail.Older(_overlayViewModel.Query) : _historyTrail.Newer();
        if (query is null) return;

        _overlayViewModel.SetQuerySilently(query);
        _ = _overlayViewModel.SearchAsync(fromHistory: true);
    }

    // ------------------------------------------------------------------- windows

    public void OpenSettings()
    {
        var window = new SettingsWindow(_settings, _theme, this, _cache, _history, _favorites, _dictionary)
        {
            Owner = null,
        };

        window.Show();
        window.Activate();
    }

    private void ShowHistory()
    {
        if (_history is null)
        {
            ShowShortcutProblem("History is unavailable because the local database could not be opened.");
            return;
        }

        var window = new HistoryWindow(_history, query =>
        {
            _overlayViewModel.SetQuerySilently(query);
            _overlay.ShowPassive();
            _overlay.ActivateForInput(query);
            _ = _overlayViewModel.SearchAsync();
        });

        window.Show();
        window.Activate();
    }

    private void ShowFirstRun()
    {
        var window = new FirstRunWindow(_settings.Current.GlobalShortcut, startWithWindows =>
        {
            if (startWithWindows) StartupRegistration.Set(true);

            _settings.Update(s => s with { FirstRunCompleted = true, StartWithWindows = startWithWindows });
        });

        window.Show();
        window.Activate();
    }

    private static void ShowShortcutProblem(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        MessageBox.Show(message, "FastPopup", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ------------------------------------------------------------------ shutdown

    public void QuitApplication()
    {
        Log.Info("Quitting.");
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _captureCancellation?.Cancel();
        _captureCancellation?.Dispose();

        _hotkeys?.Dispose();
        _tray?.Dispose();
        _capture?.Dispose();
        _audio?.Dispose();
        _overlay?.CloseForReal();
        _http?.Dispose();
        _database?.Dispose();

        // Releasing a lock this process never held throws, which is the case for a second copy.
        if (_ownsInstance) _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();

        base.OnExit(e);
    }
}
