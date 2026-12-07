namespace Lyrider.TaskbarWidget;

/// <summary>
/// 一个可见的顶层窗口，按 Z 序从上到下排列时使用。<see cref="Bounds" /> 是物理像素下的可见边框。
/// </summary>
public readonly record struct ZOrderedWindow(PixelRect Bounds, bool IsTopmost, bool IsMaximizedWithCaption);

/// <summary>
/// 决定任务栏挂件挂在哪一条任务栏上：主屏被全屏程序占据时，换到空闲屏幕的任务栏。
/// 纯逻辑，不含 WPF / Win32 类型。
/// </summary>
public static class TaskbarHostSelection
{
    /// <summary>
    /// 判断显示器是否被全屏窗口占据。<paramref name="windowsTopDown" /> 须已滤掉桌面、
    /// 任务栏、本进程及点击穿透的窗口，并按 Z 序从上到下排列。
    /// </summary>
    public static bool IsMonitorOccupied(PixelRect monitor, IEnumerable<ZOrderedWindow> windowsTopDown)
    {
        foreach (var window in windowsTopDown)
        {
            if (!Intersects(window.Bounds, monitor))
            {
                continue;
            }

            // 任务栏自动隐藏时最大化窗口也铺满整屏，但它的任务栏仍可呼出，不算全屏。
            if (Covers(window.Bounds, monitor) && !window.IsMaximizedWithCaption)
            {
                return true;
            }

            // 置顶的小窗（悬浮歌词、画中画等）浮在全屏程序之上，继续往下看。
            if (window.IsTopmost)
            {
                continue;
            }

            // 普通窗口在这块屏上位于最前，说明全屏程序（若有）已被切走，任务栏会重新出现。
            return false;
        }

        return false;
    }

    /// <summary>
    /// 返回应挂靠的任务栏下标。下标 0 是主任务栏；主屏空闲时总是回到主屏，
    /// 否则优先保留当前任务栏，再选第一个空闲的副任务栏；全部被占时保持现状。
    /// </summary>
    public static int Select(IReadOnlyList<bool> occupied, int currentIndex)
    {
        if (occupied.Count == 0 || !occupied[0])
        {
            return 0;
        }

        var hasCurrent = currentIndex >= 0 && currentIndex < occupied.Count;
        if (hasCurrent && !occupied[currentIndex])
        {
            return currentIndex;
        }

        for (var index = 1; index < occupied.Count; index++)
        {
            if (!occupied[index])
            {
                return index;
            }
        }

        return hasCurrent ? currentIndex : 0;
    }

    private static bool Intersects(PixelRect a, PixelRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static bool Covers(PixelRect outer, PixelRect inner) =>
        outer.Left <= inner.Left && outer.Top <= inner.Top &&
        outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;
}
