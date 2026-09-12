using System.Windows;
using System.Windows.Input;
using FastPopup.App.Interop;
using FastPopup.App.Services;
using FastPopup.Core.Storage;

namespace FastPopup.App.Views;

/// <summary>
/// Recent lookups, stored locally. Only the queries themselves are kept, which is all the history
/// table holds, and clearing it here deletes those rows outright.
/// </summary>
public partial class HistoryWindow : Window
{
    private readonly HistoryStore _history;
    private readonly Action<string> _onActivate;

    public HistoryWindow(HistoryStore history, Action<string> onActivate)
    {
        _history = history;
        _onActivate = onActivate;

        InitializeComponent();

        // Same suppression as the overlay: these windows are transparent too.
        TransparentWindowChrome.Apply(this);

        TitleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };

        Load();
    }

    private sealed record Row(string Query, string When);

    private void Load()
    {
        try
        {
            var items = _history.Recent(200)
                                .Select(h => new Row(h.Query, Humanise(h.LookedUpAt)))
                                .ToList();

            Items.ItemsSource = items;
            EmptyNote.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            CountNote.Text = items.Count == 1 ? "1 lookup" : $"{items.Count} lookups";
        }
        catch (Exception ex)
        {
            Log.Error("Could not load history.", ex);
            EmptyNote.Text = "History could not be read.";
            EmptyNote.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Relative time for anything recent, falling back to a date for older entries.</summary>
    private static string Humanise(DateTimeOffset when)
    {
        var elapsed = DateTimeOffset.UtcNow - when;

        return elapsed switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalMinutes: < 60 } => $"{(int)elapsed.TotalMinutes} min ago",
            { TotalHours: < 24 } => $"{(int)elapsed.TotalHours} h ago",
            { TotalDays: < 7 } => $"{(int)elapsed.TotalDays} d ago",
            _ => when.ToLocalTime().ToString("d MMM"),
        };
    }

    private void OnItemActivated(object sender, MouseButtonEventArgs e) => Activate(Items.SelectedItem);

    private void OnItemKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        Activate(Items.SelectedItem);
    }

    private void Activate(object? item)
    {
        if (item is not Row row) return;

        _onActivate(row.Query);
        Close();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        var confirmation = MessageBox.Show(
            "Delete all saved lookup history? This cannot be undone.",
            "FastPopup",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (confirmation != MessageBoxResult.OK) return;

        try
        {
            _history.Clear();
            Log.Info("History cleared by the user.");
            Load();
        }
        catch (Exception ex)
        {
            Log.Error("Could not clear history.", ex);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
