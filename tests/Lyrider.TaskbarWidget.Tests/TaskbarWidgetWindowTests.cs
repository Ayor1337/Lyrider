using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.TaskbarWidget.Tests;

[TestClass]
public sealed class TaskbarWidgetWindowTests
{
    [DataTestMethod]
    [DataRow(TaskbarAlignment.Left, "Short", "Next", false, 1)]
    [DataRow(TaskbarAlignment.Left, "Short", "Translation", true, 1)]
    [DataRow(TaskbarAlignment.Left, "Short", "Next", false, -1)]
    [DataRow(TaskbarAlignment.Left, "A long lyric that must overflow the viewport", "Next", false, 1)]
    [DataRow(TaskbarAlignment.Left, "Short", "A long translation that must overflow the viewport", true, 1)]
    [DataRow(TaskbarAlignment.Center, "Short", "Next", false, 1)]
    public void SetPlaybackState_LyricChanges_AlignsBeforeTransitionCompletes(
        TaskbarAlignment alignment, string lyric, string secondary,
        bool translation, int index)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                SetTaskbarAlignment(window, alignment);
                window.SetPlaybackState(CreateState("Previous line", 0));
                Layout(window);
                DrainDispatcher();

                window.SetPlaybackState(CreateState(lyric, index) with
                {
                    SecondaryLyric = secondary,
                    SecondaryLyricIsTranslation = translation
                });
                var panel = Find<StackPanel>(window, "PrimaryMarqueePanel");
                var beforeLayout = ((TranslateTransform)panel.RenderTransform).X;
                Layout(window);
                var title = Find<TextBlock>(window, "TitleText");
                var viewport = Find<Grid>(window, "TextViewport");
                // Overflowing text rests at zero; text that fits hugs the right edge when mirrored.
                var expected = alignment == TaskbarAlignment.Left
                    ? Math.Max(0, viewport.ActualWidth - title.DesiredSize.Width)
                    : 0;
                var duringTransition = ((TranslateTransform)panel.RenderTransform).X;
                WaitForTransition();
                var afterTransition = ((TranslateTransform)panel.RenderTransform).X;

                Assert.AreEqual(Visibility.Collapsed, Find<StackPanel>(window, "OutgoingInfoPanel").Visibility);
                Assert.AreEqual(expected, afterTransition, 0.01);
                Assert.AreEqual(afterTransition, beforeLayout, 0.01,
                    "The incoming lyric must be aligned before the next layout pass.");
                Assert.AreEqual(afterTransition, duringTransition, 0.01,
                    "The incoming lyric must already be aligned during the transition.");
                if (translation)
                {
                    Assert.AreEqual(0,
                        ((TranslateTransform)Find<StackPanel>(window, "SecondaryMarqueePanel").RenderTransform).X, 0.01);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DataTestMethod]
    [DataRow("A long lyric that must overflow the viewport", "Short translation")]
    [DataRow("Short", "A long translation that must overflow the viewport")]
    public void SetPlaybackState_Translation_OnlyOverflowingLineScrolls(string lyric, string translation)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                SetTaskbarAlignment(window, TaskbarAlignment.Left);
                window.SetPlaybackState(CreateState(lyric, 0) with
                {
                    SecondaryLyric = translation,
                    SecondaryLyricIsTranslation = true
                });
                Layout(window);
                DrainDispatcher();

                var viewportWidth = Find<Grid>(window, "TextViewport").ActualWidth;
                var title = Find<TextBlock>(window, "TitleText");
                var primary = (TranslateTransform)Find<StackPanel>(window, "PrimaryMarqueePanel").RenderTransform;
                var secondary = (TranslateTransform)Find<StackPanel>(window, "SecondaryMarqueePanel").RenderTransform;
                var lyricOverflows = MeasureText(lyric, 14) > viewportWidth;
                var translationOverflows = MeasureText(translation, 12) > viewportWidth;
                Assert.AreNotEqual(lyricOverflows, translationOverflows, "Each case needs exactly one long line.");

                Assert.AreEqual(lyricOverflows, primary.HasAnimatedProperties);
                Assert.AreEqual(translationOverflows, secondary.HasAnimatedProperties);
                if (!lyricOverflows)
                {
                    Assert.AreEqual(viewportWidth - title.DesiredSize.Width, primary.X, 0.01,
                        "A still lyric must rest against the right edge.");
                }

                Assert.AreEqual(
                    translationOverflows ? Visibility.Collapsed : Visibility.Visible,
                    Find<TextBlock>(window, "ArtistText").Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DataTestMethod]
    [DataRow(TaskbarAlignment.Center)]
    [DataRow(TaskbarAlignment.Left)]
    public void PointerHover_RunningMarquee_KeepsScrollProgress(TaskbarAlignment alignment)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                SetTaskbarAlignment(window, alignment);
                window.SetPlaybackState(CreateState("A long lyric that must overflow the viewport", 0));
                Layout(window);
                DrainDispatcher();
                var viewport = Find<Grid>(window, "PrimaryMarqueeViewport");
                var transform = (TranslateTransform)Find<StackPanel>(window, "PrimaryMarqueePanel").RenderTransform;
                var runningMask = viewport.OpacityMask;
                Assert.IsNotNull(runningMask, "The marquee must be running before hovering.");

                InvokeHandler(window, "RootBorder_MouseEnter");
                DrainDispatcher();
                InvokeHandler(window, "RootBorder_MouseLeave");
                DrainDispatcher();

                Assert.AreSame(runningMask, viewport.OpacityMask, "Hovering must not restart the marquee.");
                Assert.IsTrue(transform.HasAnimatedProperties);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PointerHover_VerticalTaskbar_ExpandsOnlyWithRoomAndCollapsesAfterLeaving(bool hasRoom)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                UseVerticalTaskbar(window);
                window.SetPlaybackState(CreateState("A long lyric that must overflow the viewport", 0));
                // Animation clocks only run, and complete, for a shown window.
                window.Left = -8000;
                window.Top = -8000;
                window.Show();
                SetField(window, "_hasRoomToExpand", hasRoom);
                var root = Find<Border>(window, "RootBorder");
                var clip = (RectangleGeometry)root.Clip;
                var controls = Find<StackPanel>(window, "ControlsPanel");
                var collapsed = new Rect(0, 104, 40, 40);
                Assert.AreEqual(collapsed, clip.Rect);
                Assert.IsFalse(ToolTipService.GetIsEnabled(Find<Button>(window, "PlayPauseButton")));
                Assert.IsNull(Find<Grid>(window, "PrimaryMarqueeViewport").OpacityMask,
                    "The hidden lyric must not keep a marquee running.");

                root.Measure(new Size(40, 144));
                root.Arrange(new Rect(0, 0, 40, 144));
                root.UpdateLayout();
                foreach (var name in new[] { "ArtworkBorder", "NextButton" })
                {
                    var element = Find<FrameworkElement>(window, name);
                    Assert.AreEqual(20, element.TranslatePoint(new Point(element.ActualWidth / 2, 0), root).X, 0.01,
                        $"{name} must be centered on the taskbar.");
                }

                var cover = Find<Border>(window, "ArtworkBorder");
                Assert.AreEqual(106, cover.TranslatePoint(new Point(), root).Y, 0.01);

                InvokeHandler(window, "RootBorder_MouseEnter");
                WaitForTransition();
                WaitForTransition();
                Assert.AreEqual(hasRoom ? 2 : 106, cover.TranslatePoint(new Point(), root).Y, 0.01);
                Assert.AreEqual(hasRoom ? new Rect(0, 0, 40, 144) : collapsed, clip.Rect);
                Assert.AreEqual(hasRoom, controls.IsHitTestVisible);
                Assert.AreEqual(hasRoom ? 1 : 0, Find<Button>(window, "PreviousButton").Opacity, 0.01);

                InvokeHandler(window, "RootBorder_MouseLeave");
                WaitForTransition();
                WaitForTransition();
                Assert.AreEqual(collapsed, clip.Rect);
                Assert.AreEqual(106, cover.TranslatePoint(new Point(), root).Y, 0.01);
                Assert.IsFalse(controls.IsHitTestVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PointerHover_BackgroundUsesAccentColorOnlyOnVerticalTaskbar(bool vertical)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                if (vertical)
                {
                    UseVerticalTaskbar(window);
                }
                window.SetPlaybackState(CreateState("Lyric", 0));
                SetField(window, "_accentColor", Color.FromRgb(0xC0, 0x20, 0x60));

                InvokeHandler(window, "RootBorder_MouseEnter");
                WaitForTransition();

                var color = ((SolidColorBrush)Find<Border>(window, "RootBorder").Background).Color;
                var usesAccent = (color.R, color.G, color.B) == ((byte)0xC0, (byte)0x20, (byte)0x60);
                Assert.AreEqual(vertical, usesAccent);
                Assert.IsTrue(color.A < 0x80, "The taskbar must keep showing through.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void UpdateLayoutMode_BackToHorizontal_RestoresTheDefaultLayout()
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                UseVerticalTaskbar(window);
                SetTaskbarAlignment(window, TaskbarAlignment.Center);
                window.SetPlaybackState(CreateState("A long lyric that must overflow the viewport", 0));
                Layout(window);
                DrainDispatcher();

                var root = Find<Border>(window, "RootBorder");
                Assert.AreEqual(216, root.Width);
                Assert.AreEqual(40, root.Height);
                Assert.IsNull(root.Clip);
                Assert.AreEqual(0, ((TranslateTransform)root.Child.RenderTransform).Y);
                Assert.AreEqual(1, Grid.GetColumn(Find<Grid>(window, "InfoHost")));
                Assert.AreEqual(Orientation.Horizontal, Find<StackPanel>(window, "ControlsPanel").Orientation);
                Assert.AreEqual(0, Find<StackPanel>(window, "ControlsPanel").Opacity);
                Assert.AreEqual(1, Find<Button>(window, "NextButton").Opacity);
                Assert.IsTrue(ToolTipService.GetIsEnabled(Find<Button>(window, "NextButton")));
                Assert.AreEqual(34, Find<Button>(window, "NextButton").Width);
                Assert.IsNotNull(Find<Grid>(window, "PrimaryMarqueeViewport").OpacityMask,
                    "The marquee must resume on a horizontal taskbar.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [DataTestMethod]
    [DataRow(32, 96u, 28, 24, true)]
    [DataRow(48, 144u, 28, 24, true)]
    [DataRow(48, 96u, 40, 36, false)]
    [DataRow(72, 144u, 40, 36, false)]
    public void UpdateLayoutMode_TaskbarThickness_KeepsContentInsideTheWidget(
        int thickness, uint dpi, double height, double artwork, bool singleLine)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                SetHost(window, new PixelRect(0, 0, 2560, thickness), TaskbarAlignment.Left, dpi);
                UpdateLayoutMode(window);
                window.SetPlaybackState(CreateState("A long lyric that must overflow the viewport", 0));
                Layout(window, height);
                DrainDispatcher();

                var root = Find<Border>(window, "RootBorder");
                Assert.AreEqual(height, root.Height);
                Assert.AreEqual(216, root.Width);
                Assert.AreEqual(artwork, Find<Border>(window, "ArtworkBorder").ActualHeight);
                Assert.AreEqual(singleLine ? Visibility.Collapsed : Visibility.Visible,
                    Find<Grid>(window, "SecondaryMarqueeViewport").Visibility);
                foreach (var name in new[] { "ArtworkBorder", "TextViewport", "PlayPauseButton" })
                {
                    var element = Find<FrameworkElement>(window, name);
                    var top = element.TranslatePoint(new Point(), root).Y;
                    Assert.IsTrue(top >= 0 && top + element.ActualHeight <= height, $"{name} must not be cut off.");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void UpdateLayoutMode_TaskbarResized_SwitchesSizesAndBack()
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                window.SetPlaybackState(CreateState("Lyric", 0) with { CurrentLyric = null });
                foreach (var (thickness, height, column) in new[] { (48, 40, 40), (32, 28, 28), (48, 40, 40) })
                {
                    SetHost(window, new PixelRect(0, 0, 1920, thickness), TaskbarAlignment.Left);
                    UpdateLayoutMode(window);

                    Assert.AreEqual(height, Find<Border>(window, "RootBorder").Height);
                    Assert.AreEqual(new GridLength(column), ((ColumnDefinition)window.FindName("InfoColumn")).Width,
                        "The right-aligned layout must survive the resize.");
                    var narrow = thickness == 32;
                    Assert.AreEqual(narrow ? "Artist - Song" : "Song", Find<TextBlock>(window, "TitleText").Text);
                    Assert.AreEqual(narrow ? "" : "Artist", Find<TextBlock>(window, "ArtistText").Text);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void PointerHover_NarrowVerticalTaskbar_ExpandsWithinTheTaskbar()
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                SetHost(window, new PixelRect(0, 0, 32, 1080), TaskbarAlignment.Left);
                UpdateLayoutMode(window);
                window.SetPlaybackState(CreateState("Lyric", 0));
                window.Left = -8000;
                window.Top = -8000;
                window.Show();
                SetField(window, "_hasRoomToExpand", true);
                var root = Find<Border>(window, "RootBorder");
                var clip = (RectangleGeometry)root.Clip;
                Assert.AreEqual(new Rect(0, 76, 28, 28), clip.Rect);

                InvokeHandler(window, "RootBorder_MouseEnter");
                WaitForTransition();
                WaitForTransition();

                Assert.AreEqual(new Rect(0, 0, 28, 104), clip.Rect);
                foreach (var name in new[] { "ArtworkBorder", "PreviousButton", "PlayPauseButton", "NextButton" })
                {
                    var element = Find<FrameworkElement>(window, name);
                    var bounds = element.TransformToAncestor(root)
                        .TransformBounds(new Rect(element.RenderSize));
                    Assert.IsTrue(clip.Rect.Contains(bounds), $"{name} must not be cut off.");
                    Assert.AreEqual(14, bounds.Left + bounds.Width / 2, 0.01, $"{name} must be centered.");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void UseVerticalTaskbar(TaskbarWidgetWindow window)
    {
        SetHost(window, new PixelRect(0, 0, 48, 1080), TaskbarAlignment.Left);
        UpdateLayoutMode(window);
    }

    private static void UpdateLayoutMode(TaskbarWidgetWindow window)
    {
        var host = typeof(TaskbarWidgetWindow).GetField("_hostContext", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window);
        typeof(TaskbarWidgetWindow).GetMethod("UpdateLayoutMode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [host]);
    }

    private static void SetField(TaskbarWidgetWindow window, string name, object value) =>
        typeof(TaskbarWidgetWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, value);

    private static double MeasureText(string text, double fontSize)
    {
        var block = new TextBlock { Text = text, FontSize = fontSize, TextWrapping = TextWrapping.NoWrap };
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return block.DesiredSize.Width;
    }

    private static void InvokeHandler(TaskbarWidgetWindow window, string method) =>
        typeof(TaskbarWidgetWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [Find<Border>(window, "RootBorder"), null]);

    [DataTestMethod]
    [DataRow(TaskbarAlignment.Left)]
    [DataRow(TaskbarAlignment.Center)]
    public void UpdateLayoutMode_IconAlignmentChanges_AlignsBeforeDeferredMarquee(TaskbarAlignment alignment)
    {
        RunOnSta(() =>
        {
            var window = new TaskbarWidgetWindow();
            try
            {
                window.SetPlaybackState(CreateState("Short", 0));
                Layout(window);
                SetTaskbarAlignment(window,
                    alignment == TaskbarAlignment.Left ? TaskbarAlignment.Center : TaskbarAlignment.Left);
                Layout(window);
                Invoke(window, "StartMarquee");

                SetTaskbarAlignment(window, alignment);
                var beforeLayout = ((TranslateTransform)Find<StackPanel>(window, "PrimaryMarqueePanel").RenderTransform).X;
                Layout(window);
                var expected = alignment == TaskbarAlignment.Left
                    ? Find<Grid>(window, "TextViewport").ActualWidth - Find<TextBlock>(window, "TitleText").ActualWidth
                    : 0;
                Assert.AreEqual(expected, beforeLayout, 0.01);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static TaskbarPlaybackState CreateState(string lyric, int index) =>
        new("Song", "Artist", null, true, true, lyric, "Next", index);

    private static T Find<T>(TaskbarWidgetWindow window, string name) =>
        (T)window.FindName(name);

    private static void Layout(TaskbarWidgetWindow window, double height = 40)
    {
        var root = Find<Border>(window, "RootBorder");
        root.Measure(new Size(216, height));
        root.Arrange(new Rect(0, 0, 216, height));
        root.UpdateLayout();
    }

    private static void SetTaskbarAlignment(TaskbarWidgetWindow window, TaskbarAlignment alignment)
    {
        SetHost(window, new PixelRect(0, 0, 1920, 48), alignment);
        UpdateLayoutMode(window);
    }

    private static void SetHost(
        TaskbarWidgetWindow window, PixelRect taskbar, TaskbarAlignment alignment, uint dpi = 96)
    {
        var hostType = typeof(TaskbarWidgetWindow).GetNestedType("HostContext", BindingFlags.NonPublic)!;
        var host = Activator.CreateInstance(hostType, (nint)0, taskbar, dpi, alignment);
        typeof(TaskbarWidgetWindow).GetField("_hostContext", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, host);
    }

    private static void Invoke(TaskbarWidgetWindow window, string method) =>
        typeof(TaskbarWidgetWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null);

    private static void DrainDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitForTransition()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)), "The WPF test timed out.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
