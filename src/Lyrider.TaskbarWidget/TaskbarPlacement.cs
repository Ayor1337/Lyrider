namespace Lyrider.TaskbarWidget;

public readonly record struct PixelPoint(int X, int Y);

public enum TaskbarAlignment
{
    Center,
    Left
}

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public int CenterX => Left + Width / 2;

    public int CenterY => Top + Height / 2;

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public static class TaskbarPlacement
{
    public static PixelPoint? Calculate(
        PixelRect taskbarFrame,
        PixelRect? widgetsButton,
        PixelRect? systemTray,
        TaskbarAlignment alignment,
        int widgetWidth,
        int widgetHeight,
        int gap,
        int fallbackInset)
    {
        var y = taskbarFrame.Top + Math.Max(0, (taskbarFrame.Height - widgetHeight) / 2);
        if (alignment == TaskbarAlignment.Left)
        {
            int? rightEdge = null;
            if (widgetsButton is { IsEmpty: false } rightButton &&
                rightButton.CenterX >= taskbarFrame.CenterX)
            {
                rightEdge = rightButton.Left - gap;
            }
            if (systemTray is { IsEmpty: false } tray && tray.CenterX >= taskbarFrame.CenterX)
            {
                rightEdge = Math.Min(rightEdge ?? int.MaxValue, tray.Left - gap);
            }
            return rightEdge is int safeRightEdge
                ? new PixelPoint(safeRightEdge - widgetWidth, y)
                : null;
        }

        if (widgetsButton is not { IsEmpty: false } button)
        {
            return new PixelPoint(taskbarFrame.Left + fallbackInset, y);
        }

        var x = button.CenterX < taskbarFrame.CenterX
            ? button.Right + gap
            : button.Left - widgetWidth - gap;
        return new PixelPoint(x, y);
    }

    /// <summary>
    /// Places the widget on a vertical taskbar, right above the notification area (or the widgets
    /// button when that sits just above it). Icon alignment does not matter here: the free space
    /// next to the tray is there either way. The result is the top-left corner of the expanded
    /// widget, whose bottom edge stays put. Null without an anchor to avoid covering the tray.
    /// </summary>
    public static PixelPoint? CalculateVertical(
        PixelRect taskbarFrame,
        PixelRect? widgetsButton,
        PixelRect? systemTray,
        int widgetWidth,
        int widgetHeight,
        int gap)
    {
        int? bottomEdge = null;
        if (widgetsButton is { IsEmpty: false } button && button.CenterY >= taskbarFrame.CenterY)
        {
            bottomEdge = button.Top - gap;
        }
        if (systemTray is { IsEmpty: false } tray && tray.CenterY >= taskbarFrame.CenterY)
        {
            bottomEdge = Math.Min(bottomEdge ?? int.MaxValue, tray.Top - gap);
        }
        return bottomEdge is int safeBottomEdge
            ? new PixelPoint(
                taskbarFrame.Left + Math.Max(0, (taskbarFrame.Width - widgetWidth) / 2),
                safeBottomEdge - widgetHeight)
            : null;
    }

    /// <summary>
    /// Whether the expanded widget stays clear of the app icons above it. An unknown icon extent
    /// counts as no room, so the widget never opens over something it cannot see.
    /// </summary>
    public static bool HasRoomToExpand(int expandedTop, int? iconsBottom) =>
        iconsBottom is int bottom && expandedTop >= bottom;

    public static PixelRect CalculateHitRegion(
        PixelRect taskbarFrame,
        PixelRect? widgetsButton,
        PixelPoint placement,
        int widgetWidth,
        int widgetHeight,
        int horizontalPadding,
        int verticalPadding)
    {
        var left = Math.Max(taskbarFrame.Left, placement.X - horizontalPadding);
        var top = Math.Max(taskbarFrame.Top, placement.Y - verticalPadding);
        var right = Math.Min(taskbarFrame.Right, placement.X + widgetWidth + horizontalPadding);
        var bottom = Math.Min(taskbarFrame.Bottom, placement.Y + widgetHeight + verticalPadding);

        if (widgetsButton is { IsEmpty: false } button)
        {
            if (button.Right <= placement.X)
            {
                left = Math.Max(left, button.Right);
            }
            else if (button.Left >= placement.X + widgetWidth)
            {
                right = Math.Min(right, button.Left);
            }
        }

        return new PixelRect(left, top, right, bottom);
    }
}
