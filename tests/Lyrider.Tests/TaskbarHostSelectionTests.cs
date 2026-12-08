using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class TaskbarHostSelectionTests
{
    private static readonly PixelRect Primary = new(0, 0, 2560, 1600);
    private static readonly PixelRect Secondary = new(2560, 0, 5120, 1440);

    private static ZOrderedWindow Window(PixelRect bounds, bool topmost = false, bool maximized = false) =>
        new(bounds, topmost, maximized);

    [TestMethod]
    public void IsMonitorOccupied_NoWindows_ReturnsFalse()
    {
        Assert.IsFalse(TaskbarHostSelection.IsMonitorOccupied(Primary, []));
    }

    [TestMethod]
    public void IsMonitorOccupied_BorderlessWindowCoversMonitor_ReturnsTrue()
    {
        Assert.IsTrue(TaskbarHostSelection.IsMonitorOccupied(Primary, [Window(Primary)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_FullscreenOnOtherMonitor_ReturnsFalse()
    {
        Assert.IsFalse(TaskbarHostSelection.IsMonitorOccupied(Primary, [Window(Secondary)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_WindowSpanningBothMonitors_OccupiesEach()
    {
        var spanning = Window(new PixelRect(0, 0, 5120, 1600));

        Assert.IsTrue(TaskbarHostSelection.IsMonitorOccupied(Primary, [spanning]));
        Assert.IsTrue(TaskbarHostSelection.IsMonitorOccupied(Secondary, [spanning]));
    }

    [TestMethod]
    public void IsMonitorOccupied_MaximizedCaptionWindowWithAutoHideTaskbar_ReturnsFalse()
    {
        // 任务栏自动隐藏时，最大化窗口的可见边框与显示器等大，但任务栏仍可呼出。
        Assert.IsFalse(TaskbarHostSelection.IsMonitorOccupied(Primary, [Window(Primary, maximized: true)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_TopmostOverlayAboveFullscreen_ReturnsTrue()
    {
        var overlay = Window(new PixelRect(800, 1300, 1760, 1500), topmost: true);

        Assert.IsTrue(TaskbarHostSelection.IsMonitorOccupied(Primary, [overlay, Window(Primary)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_NormalWindowAboveFullscreen_ReturnsFalse()
    {
        // 从全屏游戏切到同屏的普通窗口后，Explorer 会把任务栏放回来。
        var browser = Window(new PixelRect(200, 200, 1800, 1200));

        Assert.IsFalse(TaskbarHostSelection.IsMonitorOccupied(Primary, [browser, Window(Primary)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_NormalWindowOnOtherMonitorAboveFullscreen_ReturnsTrue()
    {
        var otherScreenWindow = Window(new PixelRect(2800, 200, 4000, 1200));

        Assert.IsTrue(TaskbarHostSelection.IsMonitorOccupied(Primary, [otherScreenWindow, Window(Primary)]));
    }

    [TestMethod]
    public void IsMonitorOccupied_WindowSmallerThanMonitor_ReturnsFalse()
    {
        var almost = Window(new PixelRect(0, 0, 2560, 1552));

        Assert.IsFalse(TaskbarHostSelection.IsMonitorOccupied(Primary, [almost]));
    }

    [TestMethod]
    public void Select_PrimaryFree_ReturnsPrimaryEvenFromSecondary()
    {
        Assert.AreEqual(0, TaskbarHostSelection.Select([false, false], 1));
    }

    [TestMethod]
    public void Select_PrimaryOccupied_ReturnsFirstFreeSecondary()
    {
        Assert.AreEqual(2, TaskbarHostSelection.Select([true, true, false], 0));
    }

    [TestMethod]
    public void Select_PrimaryOccupiedAndCurrentSecondaryFree_KeepsCurrent()
    {
        Assert.AreEqual(2, TaskbarHostSelection.Select([true, false, false], 2));
    }

    [TestMethod]
    public void Select_EveryMonitorOccupied_KeepsCurrent()
    {
        // 例如截图遮罩盖住所有屏幕时，不来回跳。
        Assert.AreEqual(1, TaskbarHostSelection.Select([true, true], 1));
    }

    [TestMethod]
    public void Select_EveryMonitorOccupiedWithoutCurrent_ReturnsPrimary()
    {
        Assert.AreEqual(0, TaskbarHostSelection.Select([true, true], -1));
    }

    [TestMethod]
    [DataRow(@"\\.\DISPLAY2", 2)]
    [DataRow(@"\\.\DISPLAY12", 12)]
    public void DisplayNumber_DeviceNameEndsWithDigits_ReturnsNumber(string deviceName, int expected)
    {
        Assert.AreEqual(expected, new TaskbarMonitor(deviceName, false, 1920, 1080).DisplayNumber);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(@"\\.\DISPLAY")]
    public void DisplayNumber_NoTrailingDigits_ReturnsNull(string deviceName)
    {
        Assert.IsNull(new TaskbarMonitor(deviceName, false, 1920, 1080).DisplayNumber);
    }
}
