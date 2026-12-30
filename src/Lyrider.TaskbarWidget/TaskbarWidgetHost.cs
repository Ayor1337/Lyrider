using System.Windows;
using System.Windows.Threading;

namespace Lyrider.TaskbarWidget;

/// <summary>Runs the taskbar widget on its own thread, with one window per selected taskbar.</summary>
public sealed class TaskbarWidgetHost : IDisposable
{
    private readonly object _gate = new();
    private static readonly TimeSpan FadeOutTimeout = TimeSpan.FromMilliseconds(600);
    private readonly ManualResetEventSlim _threadReady = new();

    private System.Windows.Application? _application;
    private Dispatcher? _dispatcher;
    private DispatcherTimer? _refreshTimer;
    private CancellationTokenSource? _refreshCancellation;
    // Keyed by the hosting taskbar; only touched on the widget thread.
    private readonly Dictionary<nint, TaskbarWidgetWindow> _windows = [];
    private Thread? _thread;
    private TaskbarPlaybackState _latestState = TaskbarPlaybackState.Unavailable;
    private string? _nextArtworkUrl;
    private bool _enabled;
    private bool _disposed;
    private bool _refreshInProgress;
    private IReadOnlyList<string> _monitors = [TaskbarHostSelection.PrimaryMonitor];

    public event Action<TaskbarPlaybackCommand>? CommandRequested;

    /// <summary>Raised on the widget's thread when the user double-clicks outside the buttons.</summary>
    public event Action? OpenCiderRequested;

    public bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>任务栏封面的磁盘缓存；在 <see cref="Start"/> 之前设置，之后新建的窗口才会用上。</summary>
    public ArtworkCache? ArtworkCache { get; set; }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsSupported)
            {
                return;
            }

            _enabled = true;
            if (_thread is null)
            {
                _thread = new Thread(ThreadMain)
                {
                    IsBackground = true,
                    Name = "Lyrider taskbar widget"
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }

        _threadReady.Wait(TimeSpan.FromSeconds(3));
        _dispatcher?.BeginInvoke(StartOnDispatcher);
    }

    public void Stop()
    {
        _refreshCancellation?.Cancel();
        lock (_gate)
        {
            _enabled = false;
            _latestState = TaskbarPlaybackState.Unavailable;
            _nextArtworkUrl = null;
        }

        _dispatcher?.BeginInvoke(StopOnDispatcher);
    }

    /// <summary>
    /// Fades the widget out ahead of shutdown and stops refreshing it. Completes once the fade
    /// ends, or after a short timeout so a stuck widget thread never holds up exiting.
    /// </summary>
    public async Task FadeOutForExitAsync()
    {
        Dispatcher? dispatcher;
        lock (_gate)
        {
            if (!_enabled || _disposed)
            {
                return;
            }

            _enabled = false;
            dispatcher = _dispatcher;
        }

        if (dispatcher is null)
        {
            return;
        }

        var fade = dispatcher.InvokeAsync(async () =>
        {
            _refreshTimer?.Stop();
            await Task.WhenAll(_windows.Values.Select(window => window.FadeOutForExitAsync()).ToArray());
        }).Task.Unwrap();
        try
        {
            await Task.WhenAny(fade, Task.Delay(FadeOutTimeout));
        }
        catch (Exception)
        {
            // Exiting goes ahead without the fade.
        }
    }

    public void Update(TaskbarPlaybackState state)
    {
        lock (_gate)
        {
            _latestState = state;
            if (!_enabled || _disposed)
            {
                return;
            }
        }

        ForEachWindow(window => window.SetPlaybackState(state));
    }

    /// <summary>
    /// Picks the monitors whose taskbars show the widget: device names, or
    /// <see cref="TaskbarHostSelection.PrimaryMonitor"/>. Falls back to the primary taskbar while
    /// none of them has one. Applies on the next refresh.
    /// </summary>
    public void SetMonitors(IReadOnlyList<string> monitors)
    {
        lock (_gate)
        {
            _monitors = monitors;
        }
    }

    public void PrepareArtwork(string? url)
    {
        lock (_gate)
        {
            _nextArtworkUrl = url;
            if (!_enabled || _disposed)
            {
                return;
            }
        }

        ForEachWindow(window => window.PrepareArtwork(url));
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _enabled = false;
            thread = _thread;
        }

        if (thread is not null)
        {
            _threadReady.Wait(TimeSpan.FromSeconds(3));
        }

        _dispatcher?.BeginInvoke(() =>
        {
            StopOnDispatcher();
            _application?.Shutdown();
        });
        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(3));
        }

        _threadReady.Dispose();
    }

    private void ThreadMain()
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _application = new System.Windows.Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            _refreshTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(1500),
                DispatcherPriority.Background,
                async (_, _) => await EnsureAndRefreshWindowsAsync(GetRefreshToken()),
                _dispatcher);
            _threadReady.Set();
            if (IsDisposed())
            {
                return;
            }

            if (IsEnabled())
            {
                StartOnDispatcher();
            }

            _application.Run();
            _refreshTimer.Stop();
            CloseWindows();
        }
        catch (Exception)
        {
            _threadReady.Set();
        }
    }

    private void StartOnDispatcher()
    {
        if (!IsEnabled())
        {
            return;
        }

        _refreshTimer?.Start();
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = new CancellationTokenSource();
        _ = EnsureAndRefreshWindowsAsync(_refreshCancellation.Token);
    }

    private void StopOnDispatcher()
    {
        _refreshTimer?.Stop();
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = null;
        CloseWindows();
    }

    private async Task EnsureAndRefreshWindowsAsync(CancellationToken cancellationToken)
    {
        if (_refreshInProgress || !IsEnabled())
        {
            return;
        }

        _refreshInProgress = true;
        try
        {
            var taskbars = TaskbarHostFinder.FindSelected(GetMonitors());
            foreach (var (taskbar, window) in _windows.ToArray())
            {
                if (!taskbars.Contains(taskbar) ||
                    window.Handle == nint.Zero || !NativeMethods.IsWindow(window.Handle))
                {
                    CloseWindow(taskbar);
                }
            }

            await Task.WhenAll(taskbars.Select(taskbar => RefreshWindowAsync(taskbar, cancellationToken)).ToArray());
        }
        catch (Exception)
        {
            CloseWindows();
        }
        finally
        {
            _refreshInProgress = false;
        }
    }

    private async Task RefreshWindowAsync(nint taskbar, CancellationToken cancellationToken)
    {
        try
        {
            if (!_windows.TryGetValue(taskbar, out var window))
            {
                window = new TaskbarWidgetWindow(ArtworkCache, taskbar);
                _windows.Add(taskbar, window);
                window.CommandRequested += Window_CommandRequested;
                window.OpenCiderRequested += Window_OpenCiderRequested;
                window.Closed += Window_Closed;
                window.Show();
            }

            window.SetPlaybackState(GetLatestState());
            window.PrepareArtwork(GetNextArtworkUrl());
            await window.RefreshHostAsync(cancellationToken);
        }
        catch (Exception)
        {
            CloseWindow(taskbar);
        }
    }

    private void ForEachWindow(Action<TaskbarWidgetWindow> action) =>
        _dispatcher?.BeginInvoke(() =>
        {
            foreach (var window in _windows.Values.ToArray())
            {
                action(window);
            }
        });

    private void CloseWindows()
    {
        foreach (var taskbar in _windows.Keys.ToArray())
        {
            CloseWindow(taskbar);
        }
    }

    private void CloseWindow(nint taskbar)
    {
        if (!_windows.Remove(taskbar, out var window))
        {
            return;
        }

        window.CommandRequested -= Window_CommandRequested;
        window.OpenCiderRequested -= Window_OpenCiderRequested;
        window.Closed -= Window_Closed;
        try
        {
            window.Close();
        }
        catch (InvalidOperationException)
        {
            // Explorer may have already destroyed the child HWND.
        }
    }

    private bool IsEnabled()
    {
        lock (_gate)
        {
            return _enabled && !_disposed;
        }
    }

    private bool IsDisposed()
    {
        lock (_gate)
        {
            return _disposed;
        }
    }

    private TaskbarPlaybackState GetLatestState()
    {
        lock (_gate)
        {
            return _latestState;
        }
    }

    private IReadOnlyList<string> GetMonitors()
    {
        lock (_gate)
        {
            return _monitors;
        }
    }

    private string? GetNextArtworkUrl()
    {
        lock (_gate)
        {
            return _nextArtworkUrl;
        }
    }

    private CancellationToken GetRefreshToken() =>
        _refreshCancellation?.Token ?? new CancellationToken(canceled: true);

    private void Window_CommandRequested(TaskbarPlaybackCommand command)
    {
        try
        {
            CommandRequested?.Invoke(command);
        }
        catch (Exception)
        {
            // The taskbar UI must not terminate the WPF dispatcher when a consumer is shutting down.
        }
    }

    private void Window_OpenCiderRequested()
    {
        try
        {
            OpenCiderRequested?.Invoke();
        }
        catch (Exception)
        {
            // Same as above: a consumer that is shutting down must not end the WPF dispatcher.
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        foreach (var (taskbar, window) in _windows.ToArray())
        {
            if (ReferenceEquals(sender, window))
            {
                _windows.Remove(taskbar);
            }
        }
    }
}
