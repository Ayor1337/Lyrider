using System.Text;

namespace Lyrider.TaskbarWidget;

/// <summary>
/// Finds the taskbar the widget should parent into: the primary one, or with fullscreen handoff
/// on, a secondary one while a fullscreen program covers the primary monitor.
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

    internal static nint Find(bool avoidFullscreen, nint currentHandle)
    {
        var primary = NativeMethods.FindWindow(PrimaryClassName, null);
        if (!avoidFullscreen || primary == nint.Zero)
        {
            return primary;
        }

        var taskbars = new List<nint> { primary };
        var secondary = nint.Zero;
        while ((secondary = NativeMethods.FindWindowEx(nint.Zero, secondary, SecondaryClassName, null)) != nint.Zero)
        {
            taskbars.Add(secondary);
        }
        if (taskbars.Count == 1)
        {
            return primary;
        }

        var windows = GetZOrderedWindows();
        var occupied = new bool[taskbars.Count];
        for (var index = 0; index < taskbars.Count; index++)
        {
            // A taskbar whose monitor cannot be resolved is never a handoff target.
            occupied[index] = TryGetMonitorBounds(taskbars[index], out var monitor)
                ? TaskbarHostSelection.IsMonitorOccupied(monitor, windows)
                : index > 0;
        }

        return taskbars[TaskbarHostSelection.Select(occupied, taskbars.IndexOf(currentHandle))];
    }

    private static bool TryGetMonitorBounds(nint windowHandle, out PixelRect bounds)
    {
        bounds = default;
        var monitor = NativeMethods.MonitorFromWindow(windowHandle, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>() };
        if (monitor == nint.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        bounds = info.Monitor.ToPixelRect();
        return !bounds.IsEmpty;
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
