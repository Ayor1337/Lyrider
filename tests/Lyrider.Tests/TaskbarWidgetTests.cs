using System.Text.Json;
using System.Xml.Linq;
using Lyrider.Models;
using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class TaskbarWidgetTests
{
    [TestMethod]
    public void AppSettings_DefaultAndRoundTrip_PreservesDesktopSettings()
    {
        var settings = new AppSettings();

        Assert.IsFalse(settings.TaskbarWidgetEnabled);
        Assert.IsTrue(settings.ShowLyricsInTaskbar);
        Assert.IsFalse(settings.RightAlignTaskbarLyrics);
        Assert.IsFalse(settings.ScrollTaskbarLyricsIndependently);
        Assert.IsFalse(settings.MoveTaskbarWidgetOffFullscreen);
        Assert.IsFalse(settings.ExitWithCider);
        Assert.IsFalse(settings.SkipLeadingLyricCredits);
        Assert.IsFalse(settings.MinimizeToTrayOnClose);
        Assert.IsFalse(settings.ConvertTraditionalLyricsToSimplified);
        Assert.AreEqual("Auto", settings.LyricsSource);
        Assert.IsFalse(settings.ShowLyricsTranslation);
        Assert.IsFalse(settings.HasCompletedOnboarding);
        settings.TaskbarWidgetEnabled = true;
        settings.ShowLyricsInTaskbar = false;
        settings.RightAlignTaskbarLyrics = true;
        settings.ScrollTaskbarLyricsIndependently = true;
        settings.MoveTaskbarWidgetOffFullscreen = true;
        settings.ExitWithCider = true;
        settings.SkipLeadingLyricCredits = true;
        settings.MinimizeToTrayOnClose = true;
        settings.ConvertTraditionalLyricsToSimplified = true;
        settings.LyricsSource = "Netease";
        settings.ShowLyricsTranslation = true;
        settings.HasCompletedOnboarding = true;

        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings));

        Assert.IsNotNull(restored);
        Assert.IsTrue(restored.TaskbarWidgetEnabled);
        Assert.IsFalse(restored.ShowLyricsInTaskbar);
        Assert.IsTrue(restored.RightAlignTaskbarLyrics);
        Assert.IsTrue(restored.ScrollTaskbarLyricsIndependently);
        Assert.IsTrue(restored.MoveTaskbarWidgetOffFullscreen);
        Assert.IsTrue(restored.ExitWithCider);
        Assert.IsTrue(restored.SkipLeadingLyricCredits);
        Assert.IsTrue(restored.MinimizeToTrayOnClose);
        Assert.IsTrue(restored.ConvertTraditionalLyricsToSimplified);
        Assert.AreEqual("Netease", restored.LyricsSource);
        Assert.IsTrue(restored.ShowLyricsTranslation);
        Assert.IsTrue(restored.HasCompletedOnboarding);

        var upgraded = JsonSerializer.Deserialize<AppSettings>("{}");
        Assert.IsNotNull(upgraded);
        Assert.IsTrue(upgraded.ShowLyricsInTaskbar);
        Assert.IsFalse(upgraded.RightAlignTaskbarLyrics);
        Assert.IsFalse(upgraded.ScrollTaskbarLyricsIndependently);
        Assert.IsFalse(upgraded.MoveTaskbarWidgetOffFullscreen);
        Assert.IsFalse(upgraded.ExitWithCider);
        Assert.IsFalse(upgraded.SkipLeadingLyricCredits);
        Assert.AreEqual("Auto", upgraded.LyricsSource);
        Assert.IsFalse(upgraded.ShowLyricsTranslation);
        Assert.IsFalse(upgraded.HasCompletedOnboarding);
    }

    [TestMethod]
    public void UseRightAlignedLayout_OnlyMirrorsAnEnabledIconLeftTaskbar()
    {
        Assert.IsTrue(TaskbarPresentation.UseRightAlignedLayout(true, TaskbarAlignment.Left));
        Assert.IsFalse(TaskbarPresentation.UseRightAlignedLayout(false, TaskbarAlignment.Left));
        Assert.IsFalse(TaskbarPresentation.UseRightAlignedLayout(true, TaskbarAlignment.Center));
    }

    [TestMethod]
    public void CalculateRightAlignedOffset_PinsTextToTheViewportRightEdge()
    {
        Assert.AreEqual(40, TaskbarPresentation.CalculateRightAlignedOffset(120, 160));
        Assert.AreEqual(0, TaskbarPresentation.CalculateRightAlignedOffset(160, 160));
        Assert.AreEqual(0, TaskbarPresentation.CalculateRightAlignedOffset(200, 160));
    }

    [TestMethod]
    public void Calculate_WidgetsOnLeft_PlacesPlayerAfterWidgets()
    {
        var result = TaskbarPlacement.Calculate(
            new PixelRect(0, 1040, 1920, 1080),
            new PixelRect(8, 1040, 208, 1080),
            new PixelRect(1600, 1040, 1920, 1080),
            TaskbarAlignment.Center,
            216,
            40,
            2,
            12);

        Assert.AreEqual(new PixelPoint(210, 1040), result);
    }

    [TestMethod]
    public void Calculate_WidgetsOnRight_PlacesPlayerBeforeWidgets()
    {
        var result = TaskbarPlacement.Calculate(
            new PixelRect(0, 1040, 1920, 1080),
            new PixelRect(1712, 1040, 1912, 1080),
            new PixelRect(1720, 1040, 1920, 1080),
            TaskbarAlignment.Left,
            216,
            40,
            2,
            12);

        Assert.AreEqual(new PixelPoint(1494, 1040), result);
    }

    [TestMethod]
    public void Calculate_NoWidgets_UsesScaledFallbackInsetAndCentersVertically()
    {
        var result = TaskbarPlacement.Calculate(
            new PixelRect(0, 1000, 2560, 1060),
            null,
            null,
            TaskbarAlignment.Center,
            324,
            54,
            3,
            18);

        Assert.AreEqual(new PixelPoint(18, 1003), result);
    }

    [TestMethod]
    public void Calculate_LeftAlignedWithoutRightWidgets_PlacesPlayerBeforeSystemTray()
    {
        var result = TaskbarPlacement.Calculate(
            new PixelRect(0, 1040, 1920, 1080),
            new PixelRect(8, 1040, 208, 1080),
            new PixelRect(1600, 1040, 1920, 1080),
            TaskbarAlignment.Left,
            216,
            40,
            2,
            12);

        Assert.AreEqual(new PixelPoint(1382, 1040), result);
    }

    [TestMethod]
    public void Calculate_LeftAlignedWithoutRightAnchor_DoesNotUseUnsafeTaskbarEdge()
    {
        var result = TaskbarPlacement.Calculate(
            new PixelRect(0, 1040, 1920, 1080),
            new PixelRect(8, 1040, 208, 1080),
            null,
            TaskbarAlignment.Left,
            216,
            40,
            2,
            12);

        Assert.IsNull(result);
    }

    [TestMethod]
    public void CalculateVertical_TrayAtBottom_PlacesPlayerCenteredAboveTray()
    {
        var result = TaskbarPlacement.CalculateVertical(
            new PixelRect(0, 0, 72, 1600),
            null,
            new PixelRect(0, 1126, 72, 1600),
            60,
            219,
            12);

        Assert.AreEqual(new PixelPoint(6, 895), result);
    }

    [TestMethod]
    public void CalculateVertical_WidgetsAboveTray_PlacesPlayerAboveWidgets()
    {
        var result = TaskbarPlacement.CalculateVertical(
            new PixelRect(2488, 0, 2560, 1600),
            new PixelRect(2488, 1040, 2560, 1112),
            new PixelRect(2488, 1126, 2560, 1600),
            60,
            219,
            12);

        Assert.AreEqual(new PixelPoint(2494, 809), result);
    }

    [TestMethod]
    public void CalculateVertical_WithoutTray_DoesNotGuessAnAnchor()
    {
        var result = TaskbarPlacement.CalculateVertical(
            new PixelRect(0, 0, 72, 1600),
            new PixelRect(0, 0, 72, 72),
            null,
            60,
            219,
            12);

        Assert.IsNull(result);
    }

    [DataTestMethod]
    [DataRow(895, 545, true)]
    [DataRow(895, 895, true)]
    [DataRow(895, 896, false)]
    [DataRow(895, null, false)]
    public void HasRoomToExpand_OnlyWhenKnownIconsEndAboveThePlayer(int expandedTop, int? iconsBottom, bool expected) =>
        Assert.AreEqual(expected, TaskbarPlacement.HasRoomToExpand(expandedTop, iconsBottom));

    [TestMethod]
    public void CalculateHitRegion_WithoutPadding_MatchesVisibleBackgroundBounds()
    {
        var result = TaskbarPlacement.CalculateHitRegion(
            new PixelRect(0, 1000, 2560, 1072),
            new PixelRect(9, 1000, 237, 1072),
            new PixelPoint(240, 1006),
            324,
            60,
            0,
            0);

        Assert.AreEqual(new PixelRect(240, 1006, 564, 1066), result);
    }

    [TestMethod]
    public void Presentation_PlaybackState_SelectsVisibilityAndGlyph()
    {
        Assert.IsFalse(TaskbarPresentation.ShouldShow(TaskbarPlaybackState.Unavailable));
        Assert.AreEqual("\uE768", TaskbarPresentation.GetPlayPauseGlyph(false));
        Assert.AreEqual("\uE769", TaskbarPresentation.GetPlayPauseGlyph(true));
        Assert.IsTrue(TaskbarPresentation.ShouldShow(new TaskbarPlaybackState(
            "Song",
            "Artist",
            null,
            false,
            true)));
    }

    [TestMethod]
    public void GetDisplayText_WithSyncedLyrics_ShowsCurrentAndNextLines()
    {
        var state = new TaskbarPlaybackState(
            "Song",
            "Artist",
            null,
            true,
            true,
            " Current line ",
            " Next line ");

        var result = TaskbarPresentation.GetDisplayText(state);

        Assert.AreEqual("Current line", result.Primary);
        Assert.AreEqual("Next line", result.Secondary);
    }

    [TestMethod]
    public void GetDisplayText_WithTranslation_ShowsOriginalAndTranslation()
    {
        var state = new TaskbarPlaybackState(
            "Song",
            "Artist",
            null,
            true,
            true,
            "Hello",
            "你好",
            SecondaryLyricIsTranslation: true);

        var result = TaskbarPresentation.GetDisplayText(state);

        Assert.AreEqual("Hello", result.Primary);
        Assert.AreEqual("你好", result.Secondary);
    }

    [DataTestMethod]
    [DataRow("Hello", "你好", true, "Artist", "Hello")]
    [DataRow("Hello", "Next line", false, "Artist", "Hello")]
    [DataRow(null, null, false, "Artist", "Artist - Song")]
    [DataRow(null, null, false, "", "Song")]
    public void GetDisplayText_SingleLine_ShowsOnlyTheLyricOrArtistAndTitle(
        string? lyric, string? secondary, bool isTranslation, string artist, string expected)
    {
        var state = new TaskbarPlaybackState(
            "Song", artist, null, true, true, lyric, secondary, SecondaryLyricIsTranslation: isTranslation);

        Assert.AreEqual(
            new TaskbarDisplayText(expected, string.Empty),
            TaskbarPresentation.GetDisplayText(state, singleLine: true));
    }

    [TestMethod]
    public void GetTextTransitionDirection_SingleLine_IgnoresTheHiddenSecondaryLine()
    {
        var previous = new TaskbarPlaybackState("Song", "Artist", null, true, true, "Hello", "Next line", 0);
        var current = previous with { SecondaryLyric = "你好", SecondaryLyricIsTranslation = true };

        Assert.AreEqual(0, TaskbarPresentation.GetTextTransitionDirection(previous, current, singleLine: true));
        Assert.IsFalse(TaskbarPresentation.ShouldSynchronizeMarquee(current, singleLine: true));
    }

    [TestMethod]
    public void SelectSecondaryLyric_TranslationEnabledWithoutTranslation_ShowsNextLyric()
    {
        var result = TaskbarPresentation.SelectSecondaryLyric(
            showTranslation: true,
            translation: null,
            nextLyric: "Next line");

        Assert.AreEqual("Next line", result);
    }

    [TestMethod]
    public void SelectSecondaryLyric_TranslationEnabledWithTranslation_ShowsTranslation()
    {
        var result = TaskbarPresentation.SelectSecondaryLyric(
            showTranslation: true,
            translation: "你好",
            nextLyric: "Next line");

        Assert.AreEqual("你好", result);
    }

    [TestMethod]
    public void GetDisplayText_WithoutCurrentLyric_FallsBackToTrackMetadata()
    {
        var state = new TaskbarPlaybackState(
            "Song",
            "Artist",
            null,
            true,
            true,
            "   ",
            "Next line");

        var result = TaskbarPresentation.GetDisplayText(state);

        Assert.AreEqual("Song", result.Primary);
        Assert.AreEqual("Artist", result.Secondary);
    }

    [TestMethod]
    public void GetDisplayText_LastLyricLine_LeavesSecondaryLineEmpty()
    {
        var state = new TaskbarPlaybackState(
            "Song",
            "Artist",
            null,
            true,
            true,
            "Last line");

        var result = TaskbarPresentation.GetDisplayText(state);

        Assert.AreEqual("Last line", result.Primary);
        Assert.AreEqual(string.Empty, result.Secondary);
    }

    [TestMethod]
    public void CalculateMarqueeDistance_OnlyReturnsOverflowWidth()
    {
        Assert.AreEqual(0, TaskbarPresentation.CalculateMarqueeDistance(120, 160));
        Assert.AreEqual(0, TaskbarPresentation.CalculateMarqueeDistance(160, 160));
        Assert.AreEqual(40, TaskbarPresentation.CalculateMarqueeDistance(200, 160));
    }

    [TestMethod]
    public void CalculateMarqueeContentWidth_UsesTheWiderTextLine()
    {
        Assert.AreEqual(220, TaskbarPresentation.CalculateMarqueeContentWidth(220, 160, true));
        Assert.AreEqual(220, TaskbarPresentation.CalculateMarqueeContentWidth(160, 220, true));
        Assert.AreEqual(160, TaskbarPresentation.CalculateMarqueeContentWidth(160, 220, false));
        Assert.AreEqual(0, TaskbarPresentation.CalculateMarqueeContentWidth(-1, -2, true));
    }

    [TestMethod]
    public void CalculateMarqueeCycleDistance_IncludesGapAndClampsInvalidValues()
    {
        Assert.AreEqual(224, TaskbarPresentation.CalculateMarqueeCycleDistance(200, 24));
        Assert.AreEqual(200, TaskbarPresentation.CalculateMarqueeCycleDistance(200, -1));
        Assert.AreEqual(24, TaskbarPresentation.CalculateMarqueeCycleDistance(-1, 24));
    }

    [TestMethod]
    public void ShouldSynchronizeMarquee_OnlyReturnsTrueForTranslationSecondaryText()
    {
        var nextLyric = CreateLyricState("Current", "Next", 4);
        var translation = nextLyric with { SecondaryLyricIsTranslation = true };

        Assert.IsFalse(TaskbarPresentation.ShouldSynchronizeMarquee(nextLyric));
        Assert.IsTrue(TaskbarPresentation.ShouldSynchronizeMarquee(translation));
        Assert.IsFalse(TaskbarPresentation.ShouldSynchronizeMarquee(
            translation with { SecondaryLyric = " " }));
        Assert.IsFalse(TaskbarPresentation.ShouldSynchronizeMarquee(
            translation with { CurrentLyric = null }));
    }

    [TestMethod]
    public void TaskbarLayout_ProvidesSeparatePrimaryAndSynchronizedTranslationMarquees()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "TaskbarWidgetWindow.xaml"));
        var viewport = FindNamedElement(document, "TextViewport");
        var primaryMarquee = FindNamedElement(document, "PrimaryMarqueePanel");
        var secondaryMarquee = FindNamedElement(document, "SecondaryMarqueePanel");
        var synchronizedSecondary = FindNamedElement(document, "SynchronizedSecondaryMarquee");
        var secondaryText = FindNamedElement(document, "ArtistText");
        var scrollingSecondaryText = FindNamedElement(document, "ScrollingArtistText");
        var repeatedSecondaryText = FindNamedElement(document, "MarqueeArtistText");

        Assert.IsNotNull(viewport);
        Assert.AreEqual("True", viewport.Attribute("ClipToBounds")?.Value);
        Assert.IsNotNull(primaryMarquee);
        Assert.AreEqual("Horizontal", primaryMarquee.Attribute("Orientation")?.Value);
        Assert.IsNotNull(secondaryMarquee);
        Assert.AreEqual("Horizontal", secondaryMarquee.Attribute("Orientation")?.Value);
        Assert.IsNotNull(synchronizedSecondary);
        Assert.AreEqual("Collapsed", synchronizedSecondary.Attribute("Visibility")?.Value);
        Assert.IsNotNull(secondaryText);
        Assert.IsNotNull(scrollingSecondaryText);
        Assert.IsNotNull(repeatedSecondaryText);
        Assert.AreEqual("CharacterEllipsis", secondaryText.Attribute("TextTrimming")?.Value);
        Assert.IsTrue(secondaryMarquee.Elements().Contains(scrollingSecondaryText));
        Assert.IsTrue(secondaryMarquee.Elements().Contains(repeatedSecondaryText));
        Assert.IsNull(scrollingSecondaryText.Attribute("TextTrimming"));
        Assert.IsNull(repeatedSecondaryText.Attribute("TextTrimming"));
    }

    [TestMethod]
    public void GetLyricTransitionDirection_AdvancingLyrics_MovesUp()
    {
        var previous = CreateLyricState("Current", "Next", 4);
        var current = CreateLyricState("Next", "Later", 5);

        Assert.AreEqual(1, TaskbarPresentation.GetLyricTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetLyricTransitionDirection_SeekingBackward_MovesDown()
    {
        var previous = CreateLyricState("Later", "Latest", 8);
        var current = CreateLyricState("Earlier", "Current", 3);

        Assert.AreEqual(-1, TaskbarPresentation.GetLyricTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetLyricTransitionDirection_TrackChanged_DoesNotAnimate()
    {
        var previous = CreateLyricState("Current", "Next", 4);
        var current = CreateLyricState("First", "Second", 0) with { Title = "Another song" };

        Assert.AreEqual(0, TaskbarPresentation.GetLyricTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetTextTransitionDirection_SeekingBackward_FollowsLyricDirection()
    {
        var previous = CreateLyricState("Later", "Latest", 8);
        var current = CreateLyricState("Earlier", "Current", 3);

        Assert.AreEqual(-1, TaskbarPresentation.GetTextTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetTextTransitionDirection_TrackChanged_MovesUp()
    {
        var previous = new TaskbarPlaybackState("Song", "Artist", null, true, true);
        var current = previous with { Title = "Another song", Artist = "Another artist" };

        Assert.AreEqual(1, TaskbarPresentation.GetTextTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetTextTransitionDirection_LyricsAppear_MovesUp()
    {
        var previous = new TaskbarPlaybackState("Song", "Artist", null, true, true);
        var current = CreateLyricState("First line", "Second line", 0);

        Assert.AreEqual(1, TaskbarPresentation.GetTextTransitionDirection(previous, current));
    }

    [TestMethod]
    public void GetTextTransitionDirection_SameTextOrFirstShow_DoesNotAnimate()
    {
        var state = new TaskbarPlaybackState("Song", "Artist", null, true, true);

        Assert.AreEqual(0, TaskbarPresentation.GetTextTransitionDirection(state, state with { IsPlaying = false }));
        Assert.AreEqual(0, TaskbarPresentation.GetTextTransitionDirection(TaskbarPlaybackState.Unavailable, state));
    }

    private static TaskbarPlaybackState CreateLyricState(
        string currentLyric,
        string nextLyric,
        int currentLyricIndex) =>
        new(
            "Song",
            "Artist",
            null,
            true,
            true,
            currentLyric,
            nextLyric,
            currentLyricIndex);

    private static XElement? FindNamedElement(XDocument document, string name)
    {
        var xNamespace = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        return document.Descendants().FirstOrDefault(element =>
            string.Equals(element.Attribute(xNamespace + "Name")?.Value, name, StringComparison.Ordinal));
    }
}
