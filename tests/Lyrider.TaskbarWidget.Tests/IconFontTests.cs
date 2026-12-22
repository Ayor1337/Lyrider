using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.TaskbarWidget.Tests;

[TestClass]
public sealed class IconFontTests
{
    private const string IconFamily = "Lyrider Icons";

    // 字体加载失败或缺字时 WPF 只会静默显示方框，因此直接检查实际解析到的字体。
    [TestMethod]
    public void WindowIcons_EveryGlyph_ResolvesToBundledFont()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                AssertIcons(new TaskbarWidgetWindow(), "\uE8D6", "\uE892", "\uE769", "\uE893");
                AssertIcons(new DesktopLyricsWindow(), "\uE892", "\uE768", "\uE893", "\uE72E", "\uE711");
                AssertIcons(new DesktopLyricsUnlockWindow(), "\uE785");
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static void AssertIcons(Window window, params string[] expectedGlyphs)
    {
        try
        {
            var icons = Descendants(window)
                .OfType<TextBlock>()
                .Where(text => text.FontFamily.Source.EndsWith("#" + IconFamily, StringComparison.Ordinal))
                .ToArray();
            CollectionAssert.AreEquivalent(expectedGlyphs, icons.Select(icon => icon.Text).ToArray());
            foreach (var icon in icons)
            {
                var typeface = new Typeface(icon.FontFamily, icon.FontStyle, icon.FontWeight, icon.FontStretch);
                Assert.IsTrue(typeface.TryGetGlyphTypeface(out var glyphs), window.GetType().Name);
                CollectionAssert.Contains(glyphs.FamilyNames.Values.ToArray(), IconFamily);
                foreach (var codepoint in new[] { (int)icon.Text[0], 0xE768, 0xE769 })
                {
                    Assert.IsTrue(glyphs.CharacterToGlyphMap.ContainsKey(codepoint), $"U+{codepoint:X4}");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root)
            .OfType<DependencyObject>()
            .SelectMany(child => Descendants(child).Prepend(child));
}
