using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
///
/// The window never changes size. A black shape inside it grows from a closed notch, showing only
/// the word, to the open panel, and everything outside the shape is transparent to the mouse.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly OverlayViewModel _viewModel;
    private readonly Func<AppSettings> _settings;
    private Storyboard? _spinner;
    private bool _closingForReal;

    // Shape and motion. Width and height spring separately, which gives the opening its elastic feel.
    private const double NotchHeight = 36;
    private const double NotchMinWidth = 200;
    private const double CardInset = 34;
    private const double Shoulder = 12;

    private readonly Spring _width = new() { Precision = 0.25 };
    private readonly Spring _height = new() { Precision = 0.25 };
    private readonly Spring _corner = new() { Precision = 0.25 };

    /// <summary>0 shows the closed notch's contents, 1 the open panel's.</summary>
    private readonly Spring _reveal = new();

    private object? _shownEntry;
    private bool _open;
    private bool _closing;
    private bool _animating;
    private TimeSpan _lastFrame;
    private nint _previousForeground;

    public OverlayWindow(OverlayViewModel viewModel, Func<AppSettings> settings)
    {
        _viewModel = viewModel;
        _settings = settings;

        InitializeComponent();
        DataContext = viewModel;

        viewModel.ContentChanged += (_, _) => OnContentChanged();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CloseRequested += (_, _) => HideOverlay();

        Deactivated += OnDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition);
        Surface.ContentHeightChanged += (_, _) => Dispatcher.BeginInvoke(Retarget);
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

        var foreground = GetForegroundWindow();
        if (foreground != new WindowInteropHelper(this).Handle) _previousForeground = foreground;

        SetNoActivate(true);

        _closing = false;
        _open = false;
        CompactWord.Text = string.Empty;
        Surface.IsHitTestVisible = true;

        // Detached from the screen edge, the card needs room above it for its shadow.
        Surface.TopInset = Shadow.TopInset = IsNotch ? 0 : CardInset;
        Surface.InvalidateArrange();

        if (!IsVisible)
        {
            _width.Snap(NotchMinWidth * 0.8);
            _height.Snap(0);
            _corner.Snap(10);
            _reveal.Snap(0);
            ApplyShape();

            ShowActivated = false;
            Show();
        }

        Reposition();
        Body.MaxHeight = Math.Clamp(OverlayPositioner.AvailableHeight(this) - 210, 160, 430);
        Retarget();
    }

    /// <summary>Builds the window once, unseen, so the first real opening is as quick as the rest.</summary>
    public void Prepare()
    {
        ShowPassive();
        StopFrames();
        Hide();
    }

    private bool IsNotch => _settings().OverlayPosition == OverlayPlacement.Notch;

    // ------------------------------------------------------------------- motion

    /// <summary>Opens the panel once there is something to show. It then stays open until dismissed.</summary>
    private void OnContentChanged()
    {
        if (!_open && _viewModel.State is not (OverlayState.Capturing or OverlayState.Loading))
            _open = true;

        // Every new word starts at its first meaning.
        if (!ReferenceEquals(_shownEntry, _viewModel.CurrentEntry))
        {
            _shownEntry = _viewModel.CurrentEntry;
            Body.ScrollToTop();
        }

        CompactWord.Text = _viewModel.Query?.Trim() ?? string.Empty;
        Dispatcher.BeginInvoke(Retarget, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Points the springs at the size the current state needs.</summary>
    private void Retarget()
    {
        if (!IsVisible) return;

        Compact.MinWidth = 0;

        if (_closing)
        {
            // Shrinks to the closed notch while sliding back into the screen edge.
            _width.Target = NotchMinWidth * 0.8;
            _height.Target = IsNotch ? 0 : NotchHeight * 0.5;
            _corner.Target = 10;
            _reveal.Target = 0;
        }
        else if (_open)
        {
            _width.Target = Surface.ExpandedWidth;
            _height.Target = Surface.ContentHeight;
            _corner.Target = 30;
            _reveal.Target = 1;
        }
        else
        {
            Compact.Measure(new Size(double.PositiveInfinity, NotchHeight));
            _width.Target = Math.Clamp(Compact.DesiredSize.Width, NotchMinWidth, Surface.ExpandedWidth);
            _height.Target = NotchHeight;
            _corner.Target = IsNotch ? 12 : 18;
            _reveal.Target = 0;
            Compact.MinWidth = _width.Target;
        }

        // Opening overshoots a little. Closing is quicker and does not bounce.
        foreach (var spring in (Spring[])[_width, _height, _corner])
        {
            spring.Response = _closing ? 0.3 : 0.42;
            spring.Damping = _closing ? 1 : 0.78;
        }

        _reveal.Response = _closing ? 0.16 : 0.34;

        // A card beside the cursor may have to move as it grows, to stay on screen.
        if (!IsNotch && !_closing) Reposition();

        // Windows' "Animation effects" setting is off.
        if (!SystemParameters.ClientAreaAnimation)
        {
            foreach (var spring in (Spring[])[_width, _height, _corner, _reveal]) spring.Snap(spring.Target);
            ApplyShape();
            FinishIfClosed();
            return;
        }

        if (_animating) return;
        _animating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return; // WPF can raise this twice for one frame.

        var elapsed = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : (now - _lastFrame).TotalSeconds;
        _lastFrame = now;

        foreach (var spring in (Spring[])[_width, _height, _corner, _reveal]) spring.Step(elapsed);
        ApplyShape();

        if (_width.Settled && _height.Settled && _corner.Settled && _reveal.Settled)
        {
            StopFrames();
            FinishIfClosed();
        }
    }

    private void StopFrames()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void ApplyShape()
    {
        var notch = IsNotch;

        // The shoulders melt away with the last few pixels, so nothing pops at the screen edge.
        var shoulder = Math.Min(Shoulder, Math.Max(0, _height.Value) * 0.5);
        Surface.SetShape(_width.Value, _height.Value, shoulder, _corner.Value, notch);
        Shadow.SetShape(_width.Value, _height.Value, shoulder, _corner.Value, notch);
        Shadow.Opacity = Math.Clamp(_height.Value / 120, 0, 1);

        var reveal = Math.Clamp(_reveal.Value, 0, 1);
        Compact.Opacity = _closing ? 0 : Math.Clamp(1 - reveal * 3, 0, 1);
        Full.Opacity = Math.Clamp((reveal - 0.25) / 0.75, 0, 1);

        var scale = (ScaleTransform)Full.RenderTransform;
        scale.ScaleX = scale.ScaleY = 0.94 + 0.06 * reveal;

        // A card has no edge to slide into, so it fades instead.
        Surface.Opacity = !notch && _closing ? Math.Clamp((_height.Value - NotchHeight * 0.5) / NotchHeight, 0, 1) : 1;
    }

    /// <summary>Fades the last line out while there is more to scroll to.</summary>
    private void OnBodyScrolled(object sender, ScrollChangedEventArgs e) =>
        BodyFade.Opacity = Math.Clamp((Body.ScrollableHeight - Body.VerticalOffset) / 28, 0, 1);

    private void FinishIfClosed()
    {
        if (!_closing) return;

        _closing = false;
        StopFrames();
        StopSpinner();
        Hide();
        OverlayPositioner.ClearAnchor();
    }

    /// <summary>
    /// Hands the overlay keyboard focus, once capture has finished with the source application.
    /// </summary>
    public void ActivateForInput(string? seedQuery)
    {
        if (seedQuery is not null)
            _viewModel.SetQuerySilently(seedQuery);

        // Opened for typing, there is nothing to wait for.
        if (string.IsNullOrEmpty(seedQuery)) _open = true;
        CompactWord.Text = seedQuery ?? string.Empty;
        Retarget();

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
        if (!IsVisible || _closing) return;

        if (_settings().OverlayPosition == OverlayPlacement.LastPosition && OverlayPositioner.CurrentPosition() is { } position)
            PositionRemembered?.Invoke(this, position);

        _closing = true;
        Surface.IsHitTestVisible = false;

        // Give the keyboard back straight away rather than when the animation ends. When focus has
        // already moved elsewhere, that choice is left alone.
        if (GetForegroundWindow() == new WindowInteropHelper(this).Handle && _previousForeground != nint.Zero)
            SetForegroundWindow(_previousForeground);

        Retarget();
    }

    public event EventHandler<(int X, int Y)>? PositionRemembered;

    private void Reposition()
    {
        var width = Surface.ExpandedWidth;
        var height = _open ? Surface.ContentHeight : NotchHeight;
        OverlayPositioner.Place(this, _settings().OverlayPosition, new Rect((Width - width) / 2, CardInset, width, height));
    }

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
            SaveLabel.Text = _viewModel.IsSaved ? "Saved" : "Save";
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

        _spinner = new Storyboard();

        foreach (var ring in new[] { Spinner, CompactSpinner })
        {
            var animation = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(0.8)))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };

            Storyboard.SetTarget(animation, ring);
            Storyboard.SetTargetProperty(animation,
                new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
            _spinner.Children.Add(animation);
        }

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
            StopFrames();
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
