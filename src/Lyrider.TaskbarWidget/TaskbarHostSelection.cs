namespace Lyrider.TaskbarWidget;

/// <summary>
/// 一块带任务栏的显示器。<see cref="DeviceName" /> 形如 <c>\\.\DISPLAY2</c>，用作保存的设置值；
/// 宽高为物理像素。
/// </summary>
public sealed record TaskbarMonitor(string DeviceName, bool IsPrimary, int Width, int Height)
{
    /// <summary>设备名末尾的编号，即 DISPLAY2 中的 2；无法解析时为 null。</summary>
    public int? DisplayNumber
    {
        get
        {
            var digits = DeviceName.Length - DeviceName.AsSpan().TrimEnd("0123456789").Length;
            return digits > 0 && int.TryParse(DeviceName.AsSpan(DeviceName.Length - digits), out var number)
                ? number
                : null;
        }
    }
}

/// <summary>决定在哪些任务栏上显示挂件。纯逻辑，不含 WPF / Win32 类型。</summary>
public static class TaskbarHostSelection
{
    /// <summary>设置里代表主屏幕的值；不用设备名，这样更换主屏幕后仍然跟随。</summary>
    public const string PrimaryMonitor = "Primary";

    /// <summary>
    /// 返回选中的任务栏下标。<paramref name="deviceNames" /> 是各任务栏所在显示器的设备名，
    /// 下标 0 为主任务栏；选中的屏幕当前都没有任务栏时回到主任务栏。
    /// </summary>
    public static IReadOnlyList<int> Select(IReadOnlyList<string?> deviceNames, IReadOnlyList<string> selected)
    {
        if (deviceNames.Count == 0)
        {
            return [];
        }

        var indexes = Enumerable.Range(0, deviceNames.Count)
            .Where(index => (index == 0 && Contains(selected, PrimaryMonitor)) ||
                Contains(selected, deviceNames[index]))
            .ToArray();
        return indexes.Length > 0 ? indexes : [0];
    }

    public static bool Contains(IReadOnlyList<string> selected, string? deviceName) =>
        selected.Contains(deviceName, StringComparer.OrdinalIgnoreCase);
}
