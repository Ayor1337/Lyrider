using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class SettingsLayoutTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void SettingsPage_SaveFeedbackAndAction_AreNotInsideConnectionCard()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        Assert.IsNull(FindNamedElement(document, "SettingsStatusInfoBar"));
        var saveButton = FindNamedElement(document, "SaveSettingsButton");
        Assert.IsNotNull(saveButton);
        Assert.AreEqual("SettingsHeaderGrid", saveButton.Parent?.Attribute(XamlNamespace + "Name")?.Value);
        Assert.AreEqual("2", saveButton.Attribute("Grid.Column")?.Value);
        var headerColumns = saveButton.Parent!
            .Elements()
            .Single(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements()
            .ToArray();
        Assert.AreEqual("50", headerColumns[^1].Attribute("Width")?.Value);

        var connectionDialog = FindNamedElement(document, "ConnectionDialog");
        Assert.IsNotNull(connectionDialog);
        Assert.AreEqual("ContentDialog", connectionDialog.Name.LocalName);
        Assert.IsTrue(FindNamedElement(document, "ApiBaseUrlTextBox")!.Ancestors().Contains(connectionDialog));
        Assert.IsTrue(FindNamedElement(document, "TokenPasswordBox")!.Ancestors().Contains(connectionDialog));
        Assert.IsFalse(connectionDialog.Ancestors().Contains(FindNamedElement(document, "SettingsPageGrid")));
    }

    [TestMethod]
    public void StartupLoadingOverlay_UsesAnActiveProgressRing()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        var overlay = FindNamedElement(document, "StartupLoadingOverlay");
        Assert.IsNotNull(overlay);
        Assert.AreEqual("2", overlay.Attribute("Grid.RowSpan")?.Value);
        var content = FindNamedElement(document, "StartupLoadingContent");
        Assert.IsNotNull(content);
        Assert.AreEqual("28", content.Attribute("Spacing")?.Value);
        var icon = overlay.Descendants().Single(element => element.Name.LocalName == "Image");
        Assert.AreEqual("Assets/Lyrider.png", icon.Attribute("Source")?.Value);
        Assert.IsTrue(overlay
            .Descendants()
            .Any(element => string.Equals(
                element.Attribute("Text")?.Value,
                "正在把旋律写进此刻…",
                StringComparison.Ordinal)));
        var progressRing = overlay.Descendants().Single(element => element.Name.LocalName == "ProgressRing");
        Assert.AreEqual("True", progressRing.Attribute("IsActive")?.Value);
    }

    [TestMethod]
    public void SettingsPage_LanguageSelector_OffersSystemChineseAndEnglish()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        var selector = FindNamedElement(document, "LanguageComboBox");
        Assert.IsNotNull(selector);
        CollectionAssert.AreEqual(
            new[] { "System", "zh-CN", "en-US" },
            selector.Elements().Select(element => element.Attribute("Tag")?.Value).ToArray());
    }

    [TestMethod]
    public void SettingsPage_LyricsSourceSelector_HidesMusixmatchAndProtectedKeyField()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        var selector = FindNamedElement(document, "LyricsSourceComboBox");
        Assert.IsNotNull(selector);
        CollectionAssert.AreEqual(
            new[] { "Auto", "Cider", "Netease", "QqMusic", "Lrclib" },
            selector.Elements().Select(element => element.Attribute("Tag")?.Value).ToArray());
        Assert.AreEqual(
            "ToggleSwitch",
            FindNamedElement(document, "LyricsTranslationToggle")?.Name.LocalName);
        Assert.AreEqual(
            "PasswordBox",
            FindNamedElement(document, "MusixmatchApiKeyPasswordBox")?.Name.LocalName);
        Assert.AreEqual(
            "Collapsed",
            FindNamedElement(document, "MusixmatchSettingsRow")?.Parent?.Attribute("Visibility")?.Value);
    }

    [TestMethod]
    public void OnboardingPage_GuidesTokenSetupAndProvidesExplicitActions()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        var page = FindNamedElement(document, "OnboardingPageGrid");
        Assert.IsNotNull(page);
        Assert.AreEqual("2", page.Attribute("Grid.RowSpan")?.Value);
        Assert.AreEqual("Collapsed", page.Attribute("Visibility")?.Value);
        Assert.IsTrue(page.Descendants().Any(element =>
            string.Equals(element.Attribute("Text")?.Value, "打开 Cider“设置”，进入“连接”。", StringComparison.Ordinal)));
        Assert.IsTrue(page.Descendants().Any(element =>
            string.Equals(
                element.Attribute("Text")?.Value,
                "在“外部应用”中打开“管理外部应用对 Cider 的访问”，然后创建并复制 Token。",
                StringComparison.Ordinal)));
        Assert.IsNotNull(FindNamedElement(document, "OnboardingApiBaseUrlTextBox"));
        Assert.AreEqual(
            "PasswordBox",
            FindNamedElement(document, "OnboardingTokenPasswordBox")?.Name.LocalName);
        Assert.AreEqual(
            "验证连接",
            FindNamedElement(document, "ValidateOnboardingButton")?.Attribute("Content")?.Value);
        Assert.AreEqual(
            "确认并进入",
            FindNamedElement(document, "ConfirmOnboardingButton")?.Attribute("Content")?.Value);
        Assert.AreEqual(
            "Collapsed",
            FindNamedElement(document, "ConfirmOnboardingButton")?.Attribute("Visibility")?.Value);
        Assert.AreEqual(
            "稍后设置",
            FindNamedElement(document, "SkipOnboardingButton")?.Attribute("Content")?.Value);
    }

    [TestMethod]
    public void SettingsPage_ExperimentalSection_OwnsTaskbarLyricsCardsAboveCiderConnection()
    {
        var document = XDocument.Load(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "MainWindow.xaml"));

        foreach (var toggleName in new[] { "TaskbarLyricsAlignmentToggle", "TaskbarLyricsScrollingToggle", "TaskbarFullscreenHandoffToggle", "ExitWithCiderToggle", "LeadingLyricCreditsToggle" })
        {
            Assert.AreEqual("ToggleSwitch", FindNamedElement(document, toggleName)?.Name.LocalName);
        }

        var card = FindNamedElement(document, "TaskbarLyricsAlignmentSettingsRow")?.Parent;
        Assert.IsNotNull(card);
        Assert.AreEqual("Border", card!.Name.LocalName);
        var scrollingCard = FindNamedElement(document, "TaskbarLyricsScrollingSettingsRow")?.Parent;
        Assert.IsNotNull(scrollingCard);
        var fullscreenHandoffCard = FindNamedElement(document, "TaskbarFullscreenHandoffSettingsRow")?.Parent;
        Assert.IsNotNull(fullscreenHandoffCard);
        var exitWithCiderCard = FindNamedElement(document, "ExitWithCiderSettingsRow")?.Parent;
        Assert.IsNotNull(exitWithCiderCard);
        var leadingCreditsCard = FindNamedElement(document, "LeadingLyricCreditsSettingsRow")?.Parent;
        Assert.IsNotNull(leadingCreditsCard);

        // The experimental cards form a section of their own instead of sharing the "歌词与播放" cards.
        var cards = card.Parent;
        Assert.IsNotNull(cards);
        CollectionAssert.AreEqual(new[] { card, scrollingCard, fullscreenHandoffCard, exitWithCiderCard, leadingCreditsCard }, cards!.Elements().ToArray());
        var section = cards.Parent;
        Assert.IsNotNull(section);
        var heading = section!.Elements().First();
        Assert.AreEqual("TextBlock", heading.Name.LocalName);
        Assert.AreEqual("实验", heading.Attribute("Text")?.Value);
        Assert.AreEqual("Main_100", heading.Attribute(XamlNamespace + "Uid")?.Value);

        // 实验设置位于桌面歌词和 Cider 连接之间。
        Assert.AreEqual(
            "桌面歌词",
            section.ElementsBeforeSelf().Last().Elements().First().Attribute("Text")?.Value);
        Assert.AreEqual(
            "Cider 连接",
            section.ElementsAfterSelf().First().Elements().First().Attribute("Text")?.Value);
    }

    [TestMethod]
    public void SettingsPage_DesktopLyrics_GroupsControlsAndProvidesPreview()
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MainWindow.xaml"));
        var section = FindNamedElement(document, "DesktopLyricsSettingsSection");
        Assert.IsNotNull(section);
        foreach (var name in new[] { "DesktopLyricsEnabledToggle", "DesktopLyricsLockedToggle", "DesktopLyricsLineComboBox",
            "DesktopLyricsTranslationToggle", "DesktopLyricsDirectionComboBox", "DesktopLyricsAlignmentComboBox",
            "DesktopLyricsPresetGridView", "DesktopLyricsKaraokeToggle", "DesktopLyricsHighlightColorPicker",
            "DesktopLyricsFontSlider", "DesktopLyricsFontNumberBox", "DesktopLyricsFontWeightComboBox",
            "DesktopLyricsStrokeSlider", "DesktopLyricsStrokeColorPicker", "DesktopLyricsColorPicker",
            "DesktopLyricsBackgroundSlider", "DesktopLyricsPauseToggle", "DesktopLyricsResetButton", "DesktopLyricsPreviewImage" })
            Assert.IsTrue(FindNamedElement(document, name)!.Ancestors().Contains(section));
        CollectionAssert.AreEqual(new[] { "Center", "Split", "Left", "Right" },
            FindNamedElement(document, "DesktopLyricsAlignmentComboBox")!.Elements().Select(element => element.Attribute("Tag")?.Value).ToArray());
        CollectionAssert.AreEqual(new[] { "Horizontal", "Vertical" },
            FindNamedElement(document, "DesktopLyricsDirectionComboBox")!.Elements().Select(element => element.Attribute("Tag")?.Value).ToArray());
        CollectionAssert.AreEqual(new[] { "Blue", "Gold", "Purple", "Mint" },
            FindNamedElement(document, "DesktopLyricsPresetGridView")!.Elements().Select(element => element.Attribute("Tag")?.Value).ToArray());
        Assert.AreEqual("16", FindNamedElement(document, "DesktopLyricsFontSlider")!.Attribute("Minimum")?.Value);
        Assert.AreEqual("72", FindNamedElement(document, "DesktopLyricsFontSlider")!.Attribute("Maximum")?.Value);
        Assert.AreEqual("0", FindNamedElement(document, "DesktopLyricsStrokeSlider")!.Attribute("Minimum")?.Value);
        Assert.AreEqual("8", FindNamedElement(document, "DesktopLyricsStrokeSlider")!.Attribute("Maximum")?.Value);
        Assert.AreEqual(6, section!.Elements().Count(element => element.Name.LocalName == "Border"));
    }

    [TestMethod]
    public void SettingsPage_NavItems_MatchSectionsInOrder()
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MainWindow.xaml"));
        var navList = FindNamedElement(document, "SettingsNavList");
        Assert.IsNotNull(navList);
        Assert.AreEqual("0", navList!.Attribute("SelectedIndex")?.Value);
        var navUids = navList.Elements()
            .Select(item => item.Descendants().Single(element => element.Name.LocalName == "TextBlock")
                .Attribute(XamlNamespace + "Uid")?.Value)
            .ToArray();

        var sections = FindNamedElement(document, "SettingsSectionsPanel")!.Elements().ToArray();
        CollectionAssert.AreEqual(
            sections.Select(section => section.Elements().First().Attribute(XamlNamespace + "Uid")?.Value).ToArray(),
            navUids);
        CollectionAssert.AreEqual(
            new[] { null, "Collapsed", "Collapsed", "Collapsed", "Collapsed", "Collapsed", "Collapsed" },
            sections.Select(section => section.Attribute("Visibility")?.Value).ToArray());
    }

    [TestMethod]
    public void SettingsPage_GeneralAndTaskbarSections_OwnTheirCards()
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MainWindow.xaml"));
        var sections = FindNamedElement(document, "SettingsSectionsPanel")!.Elements().ToArray();
        CollectionAssert.AreEqual(
            new[] { "常规", "外观", "歌词与播放", "任务栏歌词", "桌面歌词", "实验", "Cider 连接" },
            sections.Select(section => section.Elements().First().Attribute("Text")?.Value).ToArray());

        AssertSectionRows(sections[0], "SilentStartupSettingsRow", "MinimizeToTraySettingsRow",
            "LyricsCacheLocationSettingsRow", "LyricsCacheClearSettingsRow", "AppUpdateSettingsRow");
        AssertSectionRows(sections[3], "TaskbarWidgetSettingsRow", "TaskbarLyricsSettingsRow", "TaskbarMonitorSettingsRow");
        Assert.AreEqual("ComboBox", FindNamedElement(document, "TaskbarMonitorComboBox")?.Name.LocalName);
        Assert.IsTrue(FindNamedElement(document, "TaskbarMonitorComboBox")!.Ancestors().Contains(sections[3]));
    }

    private static void AssertSectionRows(XElement section, params string[] rowNames) =>
        CollectionAssert.AreEqual(
            rowNames,
            section.Elements().ElementAt(1).Elements()
                .Select(card => card.Elements().First().Attribute(XamlNamespace + "Name")?.Value)
                .ToArray());

    private static XElement? FindNamedElement(XDocument document, string name) =>
        document.Descendants().SingleOrDefault(element =>
            string.Equals(element.Attribute(XamlNamespace + "Name")?.Value, name, StringComparison.Ordinal));
}
