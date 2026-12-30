using Lyrider.Models;
using Lyrider.Services;
using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class SettingsStoreTests
{
    private string _directory = null!;
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    [TestInitialize]
    public void Initialize()
    {
        _directory = Path.Combine(Path.GetTempPath(), "Lyrider-settings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("{\"desktopLyrics\":null}")]
    public void Load_OldOrNullDesktopSettings_UsesDisabledUnlockedDefaults(string json)
    {
        File.WriteAllText(SettingsPath, json);
        var options = new SettingsStore(SettingsPath).Load().DesktopLyrics;
        Assert.IsFalse(options.Enabled);
        Assert.IsFalse(options.Locked);
        Assert.IsFalse(options.KaraokeEnabled);
        Assert.IsTrue(options.ShowDoubleLine);
        Assert.IsTrue(options.ShowTranslation);
        Assert.AreEqual(DesktopLyricsLayout.Vertical, options.Layout);
        Assert.AreEqual("#4FDFFF", options.HighlightColor);
        Assert.AreEqual(32, options.FontSize);
        Assert.AreEqual(DesktopLyricsDisplayMode.Translation, options.DisplayMode);
    }

    [TestMethod]
    public void Load_LegacyDimmedBackdropSettings_StartsAtFullStrength()
    {
        File.WriteAllText(SettingsPath, """{"theme":"Dark","backgroundOpacity":0.36,"backgroundBlur":85}""");
        var settings = new SettingsStore(SettingsPath).Load();
        Assert.AreEqual("Dark", settings.Theme);
        Assert.AreEqual(1, settings.BackgroundStrength);
    }

    [DataTestMethod]
    [DataRow("{}", "Primary")]
    [DataRow("""{"taskbarMonitor":null,"moveTaskbarWidgetOffFullscreen":true}""", "Primary")]
    [DataRow("""{"selectedTaskbarMonitors":null}""", "Primary")]
    [DataRow("""{"selectedTaskbarMonitors":[]}""", "Primary")]
    [DataRow("""{"taskbarMonitor":"DISPLAY2"}""", "DISPLAY2")]
    public void Load_SingleMonitorSettings_MigratesToTheSelection(string json, string expected)
    {
        File.WriteAllText(SettingsPath, json);
        var store = new SettingsStore(SettingsPath);
        var settings = store.Load();

        CollectionAssert.AreEqual(new[] { expected }, settings.SelectedTaskbarMonitors.ToArray());
        Assert.IsTrue(store.TrySave(settings));
        Assert.IsFalse(File.ReadAllText(SettingsPath).Contains("\"taskbarMonitor\""));
        CollectionAssert.AreEqual(new[] { expected }, store.Load().SelectedTaskbarMonitors.ToArray());
    }

    [TestMethod]
    public void Load_InvalidDesktopValues_NormalizesWithoutDiscardingOtherSettings()
    {
        File.WriteAllText(SettingsPath, """{"theme":"Light","desktopLyrics":{"fontSize":100,"textColor":"oops","highlightColor":null,"backgroundOpacity":-1,"displayMode":99,"layout":99}}""");
        var settings = new SettingsStore(SettingsPath).Load();
        Assert.AreEqual("Light", settings.Theme);
        Assert.AreEqual(72, settings.DesktopLyrics.FontSize);
        Assert.AreEqual("#FFFFFF", settings.DesktopLyrics.TextColor);
        Assert.AreEqual("#4FDFFF", settings.DesktopLyrics.HighlightColor);
        Assert.AreEqual(0, settings.DesktopLyrics.BackgroundOpacity);
        Assert.AreEqual(DesktopLyricsDisplayMode.Translation, settings.DesktopLyrics.DisplayMode);
        Assert.AreEqual(DesktopLyricsLayout.Vertical, settings.DesktopLyrics.Layout);
    }

    [DataTestMethod]
    [DataRow(0, true, true)]
    [DataRow(1, false, false)]
    [DataRow(2, true, false)]
    public void Load_LegacyDisplayModes_PreservesExistingDisplay(int mode, bool doubleLine, bool translation)
    {
        File.WriteAllText(SettingsPath, "{\"desktopLyrics\":{\"displayMode\":" + mode + "}}");
        var options = new SettingsStore(SettingsPath).Load().DesktopLyrics;
        Assert.AreEqual(doubleLine, options.ShowDoubleLine);
        Assert.AreEqual(translation, options.ShowTranslation);
    }

    [TestMethod]
    public void TrySave_DesktopSettings_RoundTripsPositionAndLock()
    {
        var options = new DesktopLyricsOptions(Enabled: true, Locked: true, FontSize: 48,
            TextColor: "#00FFAA", Position: new("monitor", 0.2, 0.1, 700, 240), KaraokeEnabled: true, HighlightColor: "#FFCC00", DoubleLineEnabled: false, TranslationEnabled: true,
            Layout: DesktopLyricsLayout.Horizontal);
        var store = new SettingsStore(SettingsPath);
        Assert.IsTrue(store.TrySave(new AppSettings { DesktopLyrics = options }));
        Assert.AreEqual(options, store.Load().DesktopLyrics);
        Assert.IsFalse(File.ReadAllText(SettingsPath).Contains("includeLyricsTranslation"));
    }

    [TestMethod]
    public void TrySave_LockedFile_ReportsFailureAndKeepsStoredSettings()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.IsTrue(store.TrySave(new AppSettings()));
        using (var locked = File.Open(SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsFalse(store.TrySave(new AppSettings { DesktopLyrics = new(Enabled: true) }));
        }
        Assert.IsFalse(store.Load().DesktopLyrics.Enabled);
    }

    [DataTestMethod]
    [DataRow(0, DesktopLyricsAlignment.Center)]
    [DataRow(1, DesktopLyricsAlignment.Split)]
    public void Load_LegacyLayout_KeepsHorizontalWritingAndMigratesAlignment(int legacy, DesktopLyricsAlignment expected)
    {
        File.WriteAllText(SettingsPath, "{\"desktopLyrics\":{\"layout\":" + legacy + "}}");
        var options = new SettingsStore(SettingsPath).Load().DesktopLyrics;
        Assert.AreEqual(DesktopLyricsTextDirection.Horizontal, options.TextDirection);
        Assert.AreEqual(expected, options.EffectiveAlignment);
        Assert.AreEqual(DesktopLyricsFontWeight.SemiBold, options.FontWeight);
        Assert.AreEqual(4, options.StrokeThickness);
        Assert.AreEqual("#000000", options.StrokeColor);
    }

    [TestMethod]
    public void TrySave_NewTypographyAndCustomColors_RoundTripsAndOverridesLegacyLayout()
    {
        var options = new DesktopLyricsOptions(Layout: DesktopLyricsLayout.Horizontal,
            TextDirection: DesktopLyricsTextDirection.Vertical, Alignment: DesktopLyricsAlignment.Right,
            FontWeight: DesktopLyricsFontWeight.Bold, StrokeThickness: 2.5, StrokeColor: "#123456",
            TextColor: "#654321", HighlightColor: "#ABCDEF");
        var store = new SettingsStore(SettingsPath);
        Assert.IsTrue(store.TrySave(new AppSettings { DesktopLyrics = options }));
        var restored = store.Load().DesktopLyrics;
        Assert.AreEqual(options, restored);
        Assert.AreEqual(DesktopLyricsAlignment.Right, restored.EffectiveAlignment);
    }

    [TestMethod]
    public void Load_InvalidTypography_NormalizesNewFields()
    {
        File.WriteAllText(SettingsPath, """{"desktopLyrics":{"textDirection":99,"alignment":99,"fontWeight":99,"strokeThickness":-1,"strokeColor":"invalid"}}""");
        var options = new SettingsStore(SettingsPath).Load().DesktopLyrics;
        Assert.AreEqual(DesktopLyricsTextDirection.Horizontal, options.TextDirection);
        Assert.AreEqual(DesktopLyricsAlignment.Center, options.Alignment);
        Assert.AreEqual(DesktopLyricsFontWeight.SemiBold, options.FontWeight);
        Assert.AreEqual(0, options.StrokeThickness);
        Assert.AreEqual("#000000", options.StrokeColor);
    }
}
