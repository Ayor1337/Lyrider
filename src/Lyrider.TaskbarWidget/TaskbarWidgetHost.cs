using System.Windows;
using System.Windows.Threading;

namespace Lyrider.TaskbarWidget;

public sealed class TaskbarWidgetHost : IDisposable
{
    private readonly object _gate = new();
    private static readonly TimeSpan FadeOutTimeout = TimeSpan.FromMilliseconds(600);
    private readonly ManualResetEventSlim _threadReady = new();

    private System.Windows.Application? _application;
    private Dispatcher? _dispatcher;
    private DispatcherTimer? _refreshTimer;
    private CancellationTokenSource? _refreshCancellation;
    private TaskbarWidgetWindow? _window;
    private Thread? _thread;
    private TaskbarPlaybackState _latestState = TaskbarPlaybackState.Unavailable;
    private string? _nextArtworkUrl;
    private bool _enabled;
    private bool _disposed;
    private bool _refreshInProgress;
    private bool _rightAlignedLyrics;
    private bool _independentLyricScrolling;
    private bool _fullscreenHandoff;
    private string? _preferredMonitor;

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
            if (_window is { } window)
            {
                await window.FadeOutForExitAsync();
            }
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

        _dispatcher?.BeginInvoke(() => _window?.SetPlaybackState(state));
    }

    public void SetRightAlignedLyrics(bool value)
    {
        lock (_gate)
        {
            _rightAlignedLyrics = value;
        }

        _dispatcher?.BeginInvoke(() => _window?.SetRightAlignedLyrics(value));
    }

    public void SetIndependentLyricScrolling(bool value)
    {
        lock (_gate)
        {
            _independentLyricScrolling = value;
        }

        _dispatcher?.BeginInvoke(() => _window?.SetIndependentLyricScrolling(value));
    }

    public void SetFullscreenHandoff(bool value)
    {
        lock (_gate)
        {
            _fullscreenHandoff = value;
        }

        _dispatcher?.BeginInvoke(() => _window?.SetFullscreenHandoff(value));
    }

    public void SetPreferredMonitor(string? deviceName)
    {
        lock (_gate)
        {
            _preferredMonitor = deviceName;
        }

        _dispatcher?.BeginInvoke(() => _window?.SetPreferredMonitor(deviceName));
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

        _dispatcher?.BeginInvoke(() => _window?.PrepareArtwork(url));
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
                async (_, _) => await EnsureAndRefreshWindowAsync(GetRefreshToken()),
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
            CloseWindow();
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
        _ = EnsureAndRefreshWindowAsync(_refreshCancellation.Token);
    }

    private void StopOnDispatcher()
    {
        _refreshTimer?.Stop();
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = null;
        CloseWindow();
    }

    private async Task EnsureAndRefreshWindowAsync(CancellationToken cancellationToken)
    {
        if (_refreshInProgress || !IsEnabled())
        {
            return;
        }

        _refreshInProgress = true;
        try
        {
            if (_window is null || _window.Handle == nint.Zero || !NativeMethods.IsWindow(_window.Handle))
            {
                CloseWindow();
                _window = new TaskbarWidgetWindow(ArtworkCache);
                _window.SetRightAlignedLyrics(GetRightAlignedLyrics());
                _window.SetIndependentLyricScrolling(GetIndependentLyricScrolling());
                _window.SetFullscreenHandoff(GetFullscreenHandoff());
                _window.SetPreferredMonitor(GetPreferredMonitor());
                _window.CommandRequested += Window_CommandRequested;
                _window.OpenCiderRequested += Window_OpenCiderRequested;
                _window.Closed += Window_Closed;
                _window.Show();
            }

            var window = _window;
            window.SetPlaybackState(GetLatestState());
            window.PrepareArtwork(GetNextArtworkUrl());
            await window.RefreshHostAsync(cancellationToken);
        }
        catch (Exception)
        {
            CloseWindow();
        }
        finally
        {
            _refreshInProgress = false;
        }
    }

    private void CloseWindow()
    {
        if (_window is null)
        {
            return;
        }

        var window = _window;
        _window = null;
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

    private bool GetRightAlignedLyrics()
    {
        lock (_gate)
        {
            return _rightAlignedLyrics;
        }
    }

    private bool GetIndependentLyricScrolling()
    {
        lock (_gate)
        {
            return _independentLyricScrolling;
        }
    }

    private bool GetFullscreenHandoff()
    {
        lock (_gate)
        {
            return _fullscreenHandoff;
        }
    }

    private string? GetPreferredMonitor()
    {
        lock (_gate)
        {
            return _preferredMonitor;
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
        if (ReferenceEquals(sender, _window))
        {
            _window = null;
        }
    }
}
