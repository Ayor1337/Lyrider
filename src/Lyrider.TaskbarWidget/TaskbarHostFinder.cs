using System.Text;

namespace Lyrider.TaskbarWidget;

/// <summary>
/// Finds the taskbar the widget should parent into: the one on the preferred monitor (the primary
/// by default), or with fullscreen handoff on, another one while a fullscreen program covers it.
/// </summary>
internal static class TaskbarHostFinder
{
    private const string PrimaryClassName = "Shell_TrayWnd";
    private const string SecondaryClassName = "Shell_SecondaryTrayWnd";

    // The desktop covers every monitor, and taskbars float above fullscreen windows' edges.
    private static readonly HashSet<string> IgnoredClassNames = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
        PrimaryClassName,
        SecondaryClassName
    };

    /// <param name="preferredMonitor">
    /// 首选显示器的设备名（\\.\DISPLAYn）；为空，或该屏幕当前没有任务栏时用主任务栏。
    /// </param>
    internal static nint Find(string? preferredMonitor, bool avoidFullscreen, nint currentHandle)
    {
        var taskbars = GetTaskbars();
        if (taskbars.Count == 0)
        {
            return nint.Zero;
        }

        // 首选任务栏排在下标 0，全屏换屏时把它当作"家"。
        var preferred = string.IsNullOrEmpty(preferredMonitor)
            ? -1
            : taskbars.FindIndex(taskbar => string.Equals(
                taskbar.Monitor?.DeviceName, preferredMonitor, StringComparison.OrdinalIgnoreCase));
        if (preferred > 0)
        {
            var taskbar = taskbars[preferred];
            taskbars.RemoveAt(preferred);
            taskbars.Insert(0, taskbar);
        }

        if (!avoidFullscreen || taskbars.Count == 1)
        {
            return taskbars[0].Handle;
        }

        var windows = GetZOrderedWindows();
        var occupied = new bool[taskbars.Count];
        for (var index = 0; index < taskbars.Count; index++)
        {
            // A taskbar whose monitor cannot be resolved is never a handoff target.
            occupied[index] = taskbars[index].Monitor is MonitorDetails monitor
                ? TaskbarHostSelection.IsMonitorOccupied(monitor.Bounds, windows)
                : index > 0;
        }

        var currentIndex = taskbars.FindIndex(taskbar => taskbar.Handle == currentHandle);
        return taskbars[TaskbarHostSelection.Select(occupied, currentIndex)].Handle;
    }

    /// <summary>主任务栏在前，其后是各副屏任务栏；Explorer 未就绪时为空。</summary>
    internal static List<TaskbarWindow> GetTaskbars()
    {
        var taskbars = new List<TaskbarWindow>();
        var primary = NativeMethods.FindWindow(PrimaryClassName, null);
        if (primary == nint.Zero)
        {
            return taskbars;
        }

        taskbars.Add(new TaskbarWindow(primary, GetMonitor(primary)));
        var secondary = nint.Zero;
        while ((secondary = NativeMethods.FindWindowEx(nint.Zero, secondary, SecondaryClassName, null)) != nint.Zero)
        {
            taskbars.Add(new TaskbarWindow(secondary, GetMonitor(secondary)));
        }
        return taskbars;
    }

    internal readonly record struct TaskbarWindow(nint Handle, MonitorDetails? Monitor);

    internal readonly record struct MonitorDetails(string DeviceName, PixelRect Bounds, bool IsPrimary);

    private static MonitorDetails? GetMonitor(nint windowHandle)
    {
        var monitor = NativeMethods.MonitorFromWindow(windowHandle, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>() };
        if (monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        var bounds = info.Monitor.ToPixelRect();
        return bounds.IsEmpty
            ? null
            : new MonitorDetails(info.DeviceName ?? string.Empty, bounds, (info.Flags & NativeMonitorInfo.PrimaryFlag) != 0);
    }

    private static List<ZOrderedWindow> GetZOrderedWindows()
    {
        var processId = (uint)Environment.ProcessId;
        var className = new StringBuilder(64);
        var windows = new List<ZOrderedWindow>();
        // EnumWindows walks top-level windows from the top of the Z order down.
        NativeMethods.EnumWindows((handle, _) =>
        {
            if (TryDescribe(handle, processId, className) is ZOrderedWindow window)
            {
                windows.Add(window);
            }
            return true;
        }, nint.Zero);
        return windows;
    }

    private static ZOrderedWindow? TryDescribe(nint handle, uint processId, StringBuilder className)
    {
        if (!NativeMethods.IsWindowVisible(handle) || NativeMethods.IsIconic(handle))
        {
            return null;
        }

        // Click-through overlays and tool windows are never the fullscreen program itself.
        var extendedStyle = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        if ((extendedStyle & (NativeMethods.WsExTransparent | NativeMethods.WsExToolWindow)) != 0)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var ownerProcessId);
        if (ownerProcessId == processId)
        {
            return null;
        }

        // Suspended UWP apps and windows on other virtual desktops stay "visible" but cloaked.
        if (NativeMethods.DwmGetWindowAttribute(handle, NativeMethods.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return null;
        }

        className.Clear();
        if (NativeMethods.GetClassName(handle, className, className.Capacity) > 0 &&
            IgnoredClassNames.Contains(className.ToString()))
        {
            return null;
        }

        // The extended frame excludes the invisible resize border, which spills a maximized
        // window onto the neighbouring monitor.
        NativeRect frame;
        if (NativeMethods.DwmGetWindowAttribute(
                handle, NativeMethods.DwmwaExtendedFrameBounds, out frame,
                System.Runtime.InteropServices.Marshal.SizeOf<NativeRect>()) != 0 &&
            !NativeMethods.GetWindowRect(handle, out frame))
        {
            return null;
        }

        var bounds = frame.ToPixelRect();
        if (bounds.IsEmpty)
        {
            return null;
        }

        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlStyle).ToInt64();
        return new ZOrderedWindow(
            bounds,
            (extendedStyle & NativeMethods.WsExTopmost) != 0,
            NativeMethods.IsZoomed(handle) && (style & NativeMethods.WsCaption) == NativeMethods.WsCaption);
    }
}

/// <summary>列出带任务栏的显示器，供设置页选择任务栏挂件所在的屏幕。</summary>
public static class TaskbarMonitors
{
    public static IReadOnlyList<TaskbarMonitor> GetAvailable()
    {
        try
        {
            return TaskbarHostFinder.GetTaskbars()
                .Select(taskbar => taskbar.Monitor)
                .OfType<TaskbarHostFinder.MonitorDetails>()
                .Where(monitor => !string.IsNullOrEmpty(monitor.DeviceName))
                .DistinctBy(monitor => monitor.DeviceName, StringComparer.OrdinalIgnoreCase)
                .Select(monitor => new TaskbarMonitor(
                    monitor.DeviceName, monitor.IsPrimary, monitor.Bounds.Width, monitor.Bounds.Height))
                .OrderByDescending(monitor => monitor.IsPrimary)
                .ThenBy(monitor => monitor.DisplayNumber ?? int.MaxValue)
                .ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
