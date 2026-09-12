using System.Windows;
using System.Windows.Input;
using FastPopup.App.Interop;

namespace FastPopup.App.Views;

/// <summary>
/// Shown once, on the first launch. It exists mainly to ask for the startup permission explicitly
/// rather than registering the app silently, and to say where the popup will appear.
/// </summary>
public partial class FirstRunWindow : Window
{
    private readonly Action<bool> _onCompleted;
    private bool _completed;

    public FirstRunWindow(string shortcut, Action<bool> onCompleted)
    {
        _onCompleted = onCompleted;

        InitializeComponent();

        // Same suppression as the overlay: these windows are transparent too.
        TransparentWindowChrome.Apply(this);

        ShortcutRun.Text = $" {shortcut.Replace("+", " + ")} ";

        // Borderless windows need dragging wired up by hand.
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Complete(applyStartup: false);
        };
    }

    /// <summary>Only an explicit confirmation applies the startup checkbox.</summary>
    private void OnConfirm(object sender, RoutedEventArgs e) =>
        Complete(applyStartup: StartWithWindowsCheck.IsChecked == true);

    /// <summary>
    /// Dismissing the window is not consent. Closing it marks first run as done but leaves the
    /// Windows startup registration alone, so the app never adds itself without being asked.
    /// </summary>
    private void OnClose(object sender, RoutedEventArgs e) => Complete(applyStartup: false);

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        Complete(applyStartup: false);
        (Application.Current as App)?.OpenSettings();
    }

    /// <summary>Runs the completion callback exactly once, however the window was dismissed.</summary>
    private void Complete(bool applyStartup)
    {
        if (_completed) return;
        _completed = true;

        _onCompleted(applyStartup);
        Close();
    }
}
