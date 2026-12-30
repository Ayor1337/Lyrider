using Lyrider.TaskbarWidget;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lyrider.Tests;

[TestClass]
public sealed class TaskbarWidgetMetricsTests
{
    [DataTestMethod]
    [DataRow(48, false)]
    [DataRow(44, false)]
    [DataRow(43, true)]
    [DataRow(32, true)]
    public void ForTaskbarThickness_PicksTheSizesThatFit(double thickness, bool compact)
    {
        var metrics = TaskbarWidgetMetrics.ForTaskbarThickness(thickness);

        Assert.AreSame(compact ? TaskbarWidgetMetrics.Compact : TaskbarWidgetMetrics.Standard, metrics);
        Assert.IsTrue(metrics.Thickness < thickness);
    }

    [DataTestMethod]
    [DataRow(false, 104, 144)]
    [DataRow(true, 76, 104)]
    public void Metrics_ContentFitsTheThickness(bool compact, double controlsHeight, double expandedHeight)
    {
        var metrics = compact ? TaskbarWidgetMetrics.Compact : TaskbarWidgetMetrics.Standard;

        Assert.IsTrue(metrics.ArtworkSize < metrics.Thickness);
        Assert.IsTrue(metrics.TextHeight <= metrics.Thickness);
        Assert.IsTrue(metrics.ButtonHeight < metrics.Thickness);
        Assert.IsTrue(metrics.VerticalButtonWidth < metrics.Thickness);
        Assert.AreEqual(controlsHeight, metrics.VerticalControlsHeight);
        Assert.AreEqual(expandedHeight, metrics.VerticalExpandedHeight);
    }
}
