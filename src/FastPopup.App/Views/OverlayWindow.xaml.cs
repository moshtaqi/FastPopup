using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using FastPopup.App.Interop;
using FastPopup.App.ViewModels;
using FastPopup.Core.Settings;
using static FastPopup.App.Interop.NativeMethods;

namespace FastPopup.App.Views;

/// <summary>Which way Alt+Up and Alt+Down move through recent lookups.</summary>
public enum HistoryStep { Older, Newer }

/// <summary>
/// The popup itself. Borderless, always on top, absent from the taskbar and from Alt+Tab, and
/// positioned by <see cref="OverlayPositioner"/> rather than by WPF so that multi-monitor and
/// mixed-DPI desktops behave.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly OverlayViewModel _viewModel;
    private readonly Func<AppSettings> _settings;
    private Storyboard? _spinner;
    private bool _closingForReal;

    public OverlayWindow(OverlayViewModel viewModel, Func<AppSettings> settings)
    {
        _viewModel = viewModel;
        _settings = settings;

        InitializeComponent();
        DataContext = viewModel;

        viewModel.ContentChanged += (_, _) => Dispatcher.BeginInvoke(Reposition, System.Windows.Threading.DispatcherPriority.Loaded);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CloseRequested += (_, _) => HideOverlay();

        Deactivated += OnDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;
        SizeChanged += (_, _) => Reposition();
    }

    /// <summary>Raised for Alt+Up and Alt+Down so the app can walk the lookup history.</summary>
    public event EventHandler<HistoryStep>? HistoryStepRequested;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;

        // A tool window is kept out of Alt+Tab, which a transient popup has no business appearing in.
        var style = GetWindowLongPtr(handle, GWL_EXSTYLE);
        SetWindowLongPtr(handle, GWL_EXSTYLE, style | WS_EX_TOOLWINDOW);

        // The card draws its own rounded border; the system frame would land on the window edge,
        // outside the shadow margin, and show up as a second border around the popup.
        TransparentWindowChrome.Suppress(handle);
    }

    // ------------------------------------------------------------------ showing

    /// <summary>
    /// Shows the overlay without taking focus.
    ///
    /// This ordering is essential. Selection capture sends Ctrl+C to whichever window is in front,
    /// so if the overlay stole focus first the copy would be delivered to our own search box and
    /// nothing would ever be captured. WS_EX_NOACTIVATE guarantees Windows leaves focus where it
    /// is, which lets the popup appear instantly while the source application stays active.
    /// </summary>
    public void ShowPassive()
    {
        var settings = _settings();
        OverlayPositioner.CaptureAnchor(settings.OverlayPosition, settings.LastOverlayX, settings.LastOverlayY);

        SetNoActivate(true);

        if (!IsVisible)
        {
            ShowActivated = false;
            Show();
        }

        Reposition();
    }

    /// <summary>
    /// Hands the overlay keyboard focus, once capture has finished with the source application.
    /// </summary>
    public void ActivateForInput(string? seedQuery)
    {
        if (seedQuery is not null)
            _viewModel.SetQuerySilently(seedQuery);

        SetNoActivate(false);
        ForceForeground();

        // The captured word starts selected, so the next keystroke simply replaces it.
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SetNoActivate(bool value)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == nint.Zero) return;

        var style = GetWindowLongPtr(handle, GWL_EXSTYLE);
        var updated = value ? style | WS_EX_NOACTIVATE : style & ~WS_EX_NOACTIVATE;

        if (updated != style) SetWindowLongPtr(handle, GWL_EXSTYLE, updated);
    }

    public void HideOverlay()
    {
        if (!IsVisible) return;

        if (_settings().OverlayPosition == OverlayPlacement.LastPosition)
            PositionRemembered?.Invoke(this, OverlayPositioner.CurrentPosition(this) ?? default);

        StopSpinner();
        Hide();
        OverlayPositioner.ClearAnchor();
    }

    public event EventHandler<(int X, int Y)>? PositionRemembered;

    private void Reposition() => OverlayPositioner.Place(this, _settings().OverlayPosition);

    /// <summary>
    /// Brings the window forward. Windows only grants foreground to the process that owns the
    /// current foreground window, so when that is refused we briefly attach to its input queue,
    /// which is the documented way for a hotkey-driven utility to surface itself.
    /// </summary>
    private void ForceForeground()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == nint.Zero) return;

        if (SetForegroundWindow(handle))
        {
            Activate();
            return;
        }

        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var ourThread = GetCurrentThreadId();

        if (foregroundThread == ourThread)
        {
            Activate();
            return;
        }

        if (AttachThreadInput(ourThread, foregroundThread, true))
        {
            SetForegroundWindow(handle);
            AttachThreadInput(ourThread, foregroundThread, false);
        }

        Activate();
    }

    // ------------------------------------------------------------------ keyboard

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

        // With Alt held, WPF reports Key.System and puts the real key in SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        switch (key)
        {
            case Key.Escape:
                e.Handled = true;
                HideOverlay();
                return;

            // On a button, Enter presses that button.
            case Key.Enter when SearchBox.IsKeyboardFocusWithin || Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase:
                e.Handled = true;
                _ = _viewModel.SearchAsync();
                return;

            case Key.L when control:
                e.Handled = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
                return;

            case Key.C when control && !SearchBoxHasSelection():
                // Only hijack Ctrl+C when the user is not copying their own selection in the box.
                if (_viewModel.CopyCommand.CanExecute(null))
                {
                    e.Handled = true;
                    _viewModel.CopyCommand.Execute(null);
                }

                return;

            case Key.S when control:
                e.Handled = true;
                if (_viewModel.SaveCommand.CanExecute(null)) _viewModel.SaveCommand.Execute(null);
                return;

            case Key.O when control:
                e.Handled = true;
                _viewModel.OpenExternallyCommand.Execute(null);
                return;

            case Key.P when control:
                e.Handled = true;
                PlayPreferred();
                return;

            case Key.Up when alt:
                e.Handled = true;
                HistoryStepRequested?.Invoke(this, HistoryStep.Older);
                return;

            case Key.Down when alt:
                e.Handled = true;
                HistoryStepRequested?.Invoke(this, HistoryStep.Newer);
                return;
        }

        // Typing anywhere in the overlay should land in the search box, so a captured word can be
        // replaced without reaching for the mouse.
        if (!SearchBox.IsKeyboardFocusWithin && !control && !alt && IsTextEntryKey(key))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    private bool SearchBoxHasSelection() =>
        SearchBox.IsKeyboardFocusWithin && SearchBox.SelectionLength > 0;

    private static bool IsTextEntryKey(Key key) =>
        key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9
            or Key.OemMinus or Key.OemQuotes or Key.Space or Key.Back;

    private void PlayPreferred()
    {
        var preferred = _settings().PreferredPronunciation.ToString();

        var phonetic = _viewModel.Phonetics.FirstOrDefault(p => p.CanPlay && p.Region == preferred)
                       ?? _viewModel.Phonetics.FirstOrDefault(p => p.CanPlay);

        if (phonetic is not null) _viewModel.PlayCommand.Execute(phonetic);
    }

    // -------------------------------------------------------------------- chrome

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_settings().CloseOnBlur) HideOverlay();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OverlayViewModel.IsBusy))
        {
            if (_viewModel.IsBusy) StartSpinner();
            else StopSpinner();
        }
        else if (e.PropertyName == nameof(OverlayViewModel.IsSaved))
        {
            // Filled star when saved, outline when not.
            SaveGlyph.Text = _viewModel.IsSaved ? "" : "";
        }
    }

    /// <summary>
    /// The spinner is animated only while a lookup is running. Leaving a storyboard looping behind
    /// a hidden window would keep the process busy for no reason.
    /// </summary>
    private void StartSpinner()
    {
        if (_spinner is not null) return;

        var animation = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(0.9)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };

        _spinner = new Storyboard();
        _spinner.Children.Add(animation);
        Storyboard.SetTarget(animation, Spinner);
        Storyboard.SetTargetProperty(animation,
            new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));

        _spinner.Begin(this, true);
    }

    private void StopSpinner()
    {
        if (_spinner is null) return;

        _spinner.Stop(this);
        _spinner.Remove(this);
        _spinner = null;
    }

    /// <summary>Closing the overlay hides it. Only an explicit quit ends the process.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closingForReal)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        HideOverlay();
    }

    public void CloseForReal()
    {
        _closingForReal = true;
        Close();
    }
}
