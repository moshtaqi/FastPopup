using FastPopup.Core.Settings;

namespace FastPopup.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Defaults_match_the_documented_behaviour()
    {
        var settings = new AppSettings();

        Assert.Equal("Alt+D", settings.GlobalShortcut);
        Assert.Equal(ThemeMode.System, settings.Theme);
        Assert.True(settings.CloseOnBlur);
        Assert.True(settings.HistoryEnabled);
        Assert.True(settings.CacheEnabled);
        Assert.Equal(CaptureMethod.Auto, settings.CaptureMethod);

        // Startup registration is opt-in: the first-run window asks before writing the Run key.
        Assert.False(settings.StartWithWindows);
    }

    [Fact]
    public void Old_settings_move_from_the_cursor_to_the_notch_once()
    {
        var old = new AppSettings { OverlayPosition = OverlayPlacement.Cursor }.Validated();
        Assert.Equal(OverlayPlacement.Notch, old.OverlayPosition);

        // Choosing the cursor afterwards is respected.
        var chosen = (old with { OverlayPosition = OverlayPlacement.Cursor }).Validated();
        Assert.Equal(OverlayPlacement.Cursor, chosen.OverlayPosition);
    }

    [Fact]
    public void A_place_other_than_the_cursor_is_kept_when_upgrading() =>
        Assert.Equal(
            OverlayPlacement.CenterScreen,
            new AppSettings { OverlayPosition = OverlayPlacement.CenterScreen }.Validated().OverlayPosition);

    [Theory]
    [InlineData(0, 10)]
    [InlineData(5, 10)]
    [InlineData(500, 500)]
    [InlineData(10_000_000, 100_000)]
    public void Clamps_the_history_cap(int input, int expected) =>
        Assert.Equal(expected, (new AppSettings { MaxHistoryItems = input }).Validated().MaxHistoryItems);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Replaces_a_blank_shortcut_with_the_default(string shortcut) =>
        Assert.Equal("Alt+D", (new AppSettings { GlobalShortcut = shortcut }).Validated().GlobalShortcut);

    [Fact]
    public void Repairs_an_out_of_range_enum_from_a_hand_edited_file()
    {
        var settings = new AppSettings { Theme = (ThemeMode)99, CaptureMethod = (CaptureMethod)42 }.Validated();

        Assert.Equal(ThemeMode.System, settings.Theme);
        Assert.Equal(CaptureMethod.Auto, settings.CaptureMethod);
    }

    [Theory]
    [InlineData(CaptureMethod.Auto, true, true)]
    [InlineData(CaptureMethod.UiAutomationOnly, true, false)]
    [InlineData(CaptureMethod.ClipboardOnly, false, true)]
    public void Capture_method_selects_the_right_strategies(CaptureMethod method, bool uia, bool clipboard)
    {
        var settings = new AppSettings { CaptureMethod = method };

        Assert.Equal(uia, settings.UsesUiAutomation);
        Assert.Equal(clipboard, settings.UsesClipboard);
    }

    [Fact]
    public void Saves_and_reloads_through_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fastpopup-test-{Guid.NewGuid():N}.json");

        try
        {
            var store = new SettingsStore(path);
            store.Save(new AppSettings { GlobalShortcut = "Ctrl+Shift+F", Theme = ThemeMode.Dark, MaxHistoryItems = 42 });

            var reloaded = new SettingsStore(path).Load();

            Assert.Equal("Ctrl+Shift+F", reloaded.GlobalShortcut);
            Assert.Equal(ThemeMode.Dark, reloaded.Theme);
            Assert.Equal(42, reloaded.MaxHistoryItems);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Falls_back_to_defaults_when_the_file_is_corrupt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fastpopup-test-{Guid.NewGuid():N}.json");

        try
        {
            File.WriteAllText(path, "{ this is not json");

            // A damaged settings file must never stop the app from starting.
            var settings = new SettingsStore(path).Load();

            Assert.Equal("Alt+D", settings.GlobalShortcut);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_yields_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"fastpopup-missing-{Guid.NewGuid():N}.json");

        var settings = new SettingsStore(path).Load();

        Assert.Equal(ThemeMode.System, settings.Theme);
    }
}
