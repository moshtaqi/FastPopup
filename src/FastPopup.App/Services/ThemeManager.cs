using System.Windows;
using FastPopup.Core.Settings;
using Microsoft.Win32;
using AppTheme = FastPopup.Core.Settings.ThemeMode;

namespace FastPopup.App.Services;

/// <summary>
/// Swaps the palette dictionary at runtime.
///
/// Styles reference palette entries with <c>DynamicResource</c>, so replacing the first merged
/// dictionary re-colours every open window without rebuilding anything.
/// </summary>
public sealed class ThemeManager
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly Uri DarkPalette = new("Theme/Dark.xaml", UriKind.Relative);
    private static readonly Uri LightPalette = new("Theme/Light.xaml", UriKind.Relative);

    private AppTheme _mode = AppTheme.System;
    private bool _watchingSystem;

    public void Apply(AppTheme mode)
    {
        _mode = mode;

        var dark = mode switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => SystemPrefersDark(),
        };

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary { Source = dark ? DarkPalette : LightPalette };

        if (dictionaries.Count == 0) dictionaries.Add(palette);
        else dictionaries[0] = palette;

        if (mode == AppTheme.System) StartWatchingSystem();
    }

    /// <summary>Reads the Windows app theme. Absent or unreadable is treated as light.</summary>
    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Follows the system when the user picked System. Windows raises a user-preference change
    /// when the theme flips, which is cheaper than polling the registry.
    /// </summary>
    private void StartWatchingSystem()
    {
        if (_watchingSystem) return;
        _watchingSystem = true;

        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category != UserPreferenceCategory.General || _mode != AppTheme.System) return;

            Application.Current?.Dispatcher.BeginInvoke(() => Apply(AppTheme.System));
        };
    }
}
