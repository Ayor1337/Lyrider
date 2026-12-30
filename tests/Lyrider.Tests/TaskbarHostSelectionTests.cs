using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class TaskbarHostSelectionTests
{
    private static readonly string?[] Monitors = [@"\\.\DISPLAY1", @"\\.\DISPLAY2", null, @"\\.\DISPLAY3"];

    [DataTestMethod]
    [DataRow(new[] { "Primary" }, new[] { 0 })]
    [DataRow(new[] { @"\\.\DISPLAY2" }, new[] { 1 })]
    [DataRow(new[] { @"\\.\display3", "Primary" }, new[] { 0, 3 })]
    [DataRow(new[] { "Primary", @"\\.\DISPLAY1" }, new[] { 0 })]
    [DataRow(new[] { @"\\.\DISPLAY2", @"\\.\DISPLAY9" }, new[] { 1 })]
    public void Select_ChecksEveryChosenMonitorWithATaskbar(string[] selected, int[] expected) =>
        CollectionAssert.AreEqual(expected, TaskbarHostSelection.Select(Monitors, selected).ToArray());

    [TestMethod]
    public void Select_NoChosenMonitorAvailable_FallsBackToPrimary()
    {
        CollectionAssert.AreEqual(
            new[] { 0 }, TaskbarHostSelection.Select(Monitors, [@"\\.\DISPLAY9"]).ToArray());
        CollectionAssert.AreEqual(new[] { 0 }, TaskbarHostSelection.Select(Monitors, []).ToArray());
    }

    [TestMethod]
    public void Select_NoTaskbars_ReturnsNothing() =>
        Assert.AreEqual(0, TaskbarHostSelection.Select([], ["Primary"]).Count);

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
