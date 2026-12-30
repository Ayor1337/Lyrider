namespace Lyrider.TaskbarWidget;

/// <summary>Finds the taskbars the widget parents into, one on each monitor chosen in settings.</summary>
internal static class TaskbarHostFinder
{
    private const string PrimaryClassName = "Shell_TrayWnd";
    private const string SecondaryClassName = "Shell_SecondaryTrayWnd";

    /// <param name="selectedMonitors">
    /// 选中的显示器设备名（\\.\DISPLAYn），主屏幕用 <see cref="TaskbarHostSelection.PrimaryMonitor" />。
    /// </param>
    internal static IReadOnlyList<nint> FindSelected(IReadOnlyList<string> selectedMonitors)
    {
        var taskbars = GetTaskbars();
        return TaskbarHostSelection
            .Select(taskbars.Select(taskbar => taskbar.Monitor?.DeviceName).ToArray(), selectedMonitors)
            .Select(index => taskbars[index].Handle)
            .ToArray();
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
