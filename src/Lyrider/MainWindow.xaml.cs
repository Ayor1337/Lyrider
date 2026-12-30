using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using Lyrider.Models;
using Lyrider.Services;
using Lyrider.TaskbarWidget;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;

namespace Lyrider;

public sealed partial class MainWindow : Window
{
    private readonly SettingsStore _settingsStore = new();
    private readonly TokenStore _tokenStore = new();
    private readonly MusixmatchKeyStore _musixmatchKeyStore = new();
    private readonly DispatcherTimer _refreshTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private readonly DispatcherTimer _lyricTimer = new();
    private readonly DispatcherTimer _ciderExitTimer = new()
    {
        Interval = TimeSpan.FromSeconds(2)
    };
    private readonly CiderExitWatcher _ciderExitWatcher = new();
    private readonly Stopwatch _playbackClock = Stopwatch.StartNew();
    private readonly PlaybackTimeline _playbackTimeline = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly ObservableCollection<QueueItemInfo> _queueItems = [];
    private readonly List<LyricLineVisual> _lyricLines = [];
    private readonly SolidColorBrush _transparentLyricBackground = new(Colors.Transparent);
    private readonly TaskbarWidgetHost _taskbarWidgetHost = new();
    private readonly DesktopLyricsHost _desktopLyricsHost = new();
    private readonly LyricsService _lyricsService = new();
    // 主窗口和任务栏共用；目录在 ApplySettings 里随缓存位置设置更新。
    private readonly ArtworkCache _artworkCache = new(null);
    private readonly ConnectionStatusTracker _connectionStatus = new();
    private int _connectionPillVersion;
    private bool _isConnectionPillHiding;
    private readonly CiderService _ciderService;
    private readonly CiderPlaybackSocket _playbackSocket = new();
    private readonly NextTrackLyricsPreloader _nextTrackLyricsPreloader;
    private readonly ArtworkPresenter _artworkPresenter;
    private readonly AppWindow _appWindow;
    private readonly TrayIconHost _trayIconHost;

    private AppSettings _settings;
    private IReadOnlyList<LyricLineInfo> _lyrics = [];
    private CancellationTokenSource? _playbackSeekDebounceCancellation;
    private CancellationTokenSource? _lyricsRefreshCancellation;
    private string? _appToken;
    private string? _musixmatchApiKey;
    private string? _validatedOnboardingApiBaseUrl;
    private string? _validatedOnboardingToken;
    private string? _currentTrackKey;
    private string? _presentedTrackKey;
    private string? _visiblePanel;
    private QueueItemInfo? _nextQueueItem;
    private QueueItemInfo? _switchingQueueItem;
    private static readonly TimeSpan QueueSwitchTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan QueueSwitchPollInterval = TimeSpan.FromMilliseconds(200);
    private NowPlayingInfo? _latestTrack;
    private PlaybackStatus? _latestPlaybackStatus;
    private bool _isRefreshing;
    private bool _isUpdatingPlaybackProgress;
    private bool _isDraggingPlaybackProgress;
    private bool _lyricsAreTimeSynced;
    private bool _isInitialized;
    private bool _isRunningTaskbarCommand;
    private bool _isExitRequested;
    private bool _isSettingsTransitioning;
    private bool _isRunningSettingsAction;
    // 设置页里选好但还没保存的缓存位置；null 表示默认位置。
    private string? _lyricsCacheDirectoryDraft;
    private bool _isRunningConnectionAction;
    private bool _isRunningOnboardingAction;
    private bool _showAboutAfterMenuCloses;
    private UpdateService? _updateService;
    private AppUpdate? _availableUpdate;
    private bool _isAppUpdateBusy;
    private DateTimeOffset? _startupLoadingStartedAt;
    private int _currentLyricIndex = -1;
    private int _commandFeedbackVersion;
    private int _refreshCount;
    private CancellationTokenSource? _queueRefreshCancellation;
    private string? _queueTrackKey;
    private const int QueueRefreshTicks = 3;
    private int _renderedLyricsSignature;
    private double _lastPlaybackTime;
    private int _optimisticSeekIndex = -1;
    private int _hoveredLyricIndex = -1;
    private double _optimisticSeekTarget;
    private double? _optimisticPlaybackPosition;
    private double? _pendingAutoScrollOffset;
    private DateTimeOffset _lastManualLyricsScroll = DateTimeOffset.MinValue;
    private DateTimeOffset _autoScrollDeadline;
    private DateTimeOffset _optimisticSeekDeadline;
    private DateTimeOffset _optimisticPlaybackDeadline;

    private const int LyricAnimationMilliseconds = 180;
    private const int AutoScrollSettleMilliseconds = 700;
    private const int StartupLoadingMinimumMilliseconds = 450;
    private const int StartupLoadingExitMilliseconds = 220;
    private const int CommandFeedbackMilliseconds = 3000;
    private const double OptimisticSeekSeconds = 2.5;
    private const double OptimisticSeekToleranceSeconds = 1.5;

    public MainWindow()
    {
        _settings = _settingsStore.Load();
        // The Musixmatch settings are temporarily hidden; keep its saved key for later use.
        if (LyricsService.ParseSource(_settings.LyricsSource) == LyricsSource.Musixmatch)
        {
            _settings.LyricsSource = nameof(LyricsSource.Auto);
        }
        _ciderService = new CiderService(_settings.ApiBaseUrl);
        _nextTrackLyricsPreloader = new NextTrackLyricsPreloader(_ciderService, _lyricsService);

        InitializeComponent();
        PlaybackProgressSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(PlaybackProgressSlider_PointerPressed),
            true);
        PlaybackProgressSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(PlaybackProgressSlider_PointerReleased),
            true);
        PlaybackProgressSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(PlaybackProgressSlider_PointerCaptureLost),
            true);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _artworkPresenter = new ArtworkPresenter(
            BackgroundArtworkHost,
            ArtworkImage,
            _artworkCache);
        _taskbarWidgetHost.ArtworkCache = _artworkCache;

        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(windowHandle);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Lyrider.ico");
        _appWindow.SetIcon(iconPath);
        _trayIconHost = new TrayIconHost(iconPath, ShowFromTray, ExitApplication);
        _trayIconHost.DesktopLyricsCommandRequested += DesktopLyrics_CommandRequested;
        _desktopLyricsHost.CommandRequested += DesktopLyrics_CommandRequested;
        _desktopLyricsHost.PositionChanged += DesktopLyrics_PositionChanged;
        _desktopLyricsHost.Failed += DesktopLyrics_Failed;
        _appWindow.Closing += AppWindow_Closing;
        RootGrid.ActualThemeChanged += RootGrid_ActualThemeChanged;
        var scale = GetDpiForWindow(windowHandle) / 96.0;
        var workArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary).WorkArea;
        _appWindow.ResizeClient(new SizeInt32(
            Math.Min((int)(1360 * scale), Math.Max(1, workArea.Width - (int)(32 * scale))),
            Math.Min((int)(820 * scale), Math.Max(1, workArea.Height - (int)(64 * scale)))));

        QueueListView.ItemsSource = _queueItems;
        foreach (var button in PlaybackControlsPanel.Children)
        {
            UiMotion.AttachPointerScale(button);
        }
        UiMotion.AttachPointerScale(QueueViewButton, 1.04f, 0.94f);
        UiMotion.AttachPointerScale(LyricsViewButton, 1.04f, 0.94f);
        UiMotion.AttachPointerScale(AppMenuButton, 1.04f, 0.94f);
        _taskbarWidgetHost.CommandRequested += TaskbarWidgetHost_CommandRequested;
        _taskbarWidgetHost.OpenCiderRequested += TaskbarWidgetHost_OpenCiderRequested;
        LoadSavedSecrets();
        ApplyToggleSwitchLabels();
        LoadSettingsControls();
        InitializeOnboarding();
        ApplySettings();
        ShowPanel("Queue");

        _refreshTimer.Tick += RefreshTimer_Tick;
        _lyricTimer.Tick += LyricTimer_Tick;
        _ciderExitTimer.Tick += CiderExitTimer_Tick;
        _playbackSocket.TimeChanged += PlaybackSocket_TimeChanged;
        _playbackSocket.Start(() => _ciderService.BaseAddress, () => _appToken);
        Closed += MainWindow_Closed;
        Activated += MainWindow_Activated;
        _isInitialized = true;
    }

    public async Task StartAsync()
    {
        if (!_settings.StartSilently)
        {
            Activate();
            return;
        }

        Activated -= MainWindow_Activated;
        StartupProgressRing.IsActive = false;
        StartupLoadingOverlay.Visibility = Visibility.Collapsed;
        if (OnboardingPageGrid.Visibility != Visibility.Visible)
        {
            await RefreshAsync(forceDetails: true);
            _refreshTimer.Start();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint windowHandle);

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        _startupLoadingStartedAt ??= DateTimeOffset.UtcNow;
        RootGrid.XamlRoot.Changed += XamlRoot_Changed;
        UpdateWindowMinimumSize();
        UpdateResponsiveLayout();
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        UpdateWindowMinimumSize();
    }

    private void UpdateWindowMinimumSize()
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            var scale = RootGrid.XamlRoot.RasterizationScale;
            // Presenter limits are outer-window pixels; include the non-client frame.
            presenter.PreferredMinimumWidth = (int)Math.Ceiling(480 * scale)
                + _appWindow.Size.Width - _appWindow.ClientSize.Width;
            presenter.PreferredMinimumHeight = (int)Math.Ceiling(600 * scale)
                + _appWindow.Size.Height - _appWindow.ClientSize.Height;
        }
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        if (PlaybackPanel is null || RootGrid.ActualWidth <= 0)
        {
            return;
        }

        var compact = RootGrid.ActualWidth < 1000;
        var padding = compact ? 16 : 32;
        var availableHeight = Math.Max(0, RootGrid.ActualHeight - 48 - padding * 2);
        PlayerPageGrid.Padding = new Thickness(padding);
        PlayerPageGrid.ColumnSpacing = compact ? 0 : 32;
        PlayerPageGrid.RowSpacing = compact ? 16 : 0;
        PlayerPageGrid.ColumnDefinitions[0].Width = new GridLength(compact ? 1 : 5, GridUnitType.Star);
        PlayerPageGrid.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(7, GridUnitType.Star);
        var playerHeight = compact ? Math.Min(360, availableHeight * 0.53) : availableHeight;
        PlayerPageGrid.RowDefinitions[0].Height = compact ? new GridLength(playerHeight) : new GridLength(1, GridUnitType.Star);
        PlayerPageGrid.RowDefinitions[1].Height = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(DetailsPanel, compact ? 0 : 1);
        Grid.SetRow(DetailsPanel, compact ? 1 : 0);
        PlaybackPanel.RowSpacing = compact ? 6 : 14;
        var playerWidth = compact ? RootGrid.ActualWidth - padding * 2
            : (RootGrid.ActualWidth - padding * 2 - 32) * 5 / 12;
        var artworkSize = Math.Max(0, Math.Min(420, Math.Min(playerWidth, playerHeight - 170)));
        ArtworkBorder.Width = artworkSize;
        ArtworkBorder.Height = artworkSize;
        ArtworkBorder.Visibility = artworkSize < 48 ? Visibility.Collapsed : Visibility.Visible;
        UpcomingQueueHeading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        QueuePanel.Padding = new Thickness(0, 0, 0, 56);
        LyricsPanel.Padding = new Thickness(14, 0, 0, 56);
        UpdateLyricGutters();
        if (LyricsPanel.Visibility == Visibility.Visible && _currentLyricIndex >= 0)
        {
            ScrollToCurrentLyric(animate: false);
        }
        SettingsPageGrid.Padding = new Thickness(0, compact ? 16 : 24, 0, 32);
        var settingsLayoutWidth = Math.Max(0, Math.Min(1400, RootGrid.ActualWidth - padding * 2));
        SettingsHeaderGrid.Width = settingsLayoutWidth;
        SettingsContentGrid.Width = settingsLayoutWidth;
        UpdateSettingsNavLayout(compactNav: RootGrid.ActualWidth < 720);

        foreach (var row in new[] { ThemeSettingsRow, LanguageSettingsRow, BackgroundSettingsRow,
            LyricFontSettingsRow, LyricsSourceSettingsRow, LyricsTranslationSettingsRow, MusixmatchSettingsRow,
            ChineseLyricsSettingsRow, TaskbarWidgetSettingsRow, TaskbarLyricsSettingsRow,
            SilentStartupSettingsRow, MinimizeToTraySettingsRow, ExitWithCiderSettingsRow,
            LeadingLyricCreditsSettingsRow,
            LyricsCacheLocationSettingsRow,
            LyricsCacheClearSettingsRow,
            AppUpdateSettingsRow })
        {
            var stacked = RootGrid.ActualWidth < 720;
            row.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            row.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 260);
            Grid.SetColumn((FrameworkElement)row.Children[1], stacked ? 0 : 1);
            Grid.SetRow((FrameworkElement)row.Children[1], stacked ? 1 : 0);
        }

        UpdateDesktopLyricsSettingsLayout();

        var stackConnectionHeader = RootGrid.ActualWidth < 720;
        ConnectionHeaderGrid.ColumnDefinitions[1].Width = stackConnectionHeader
            ? new GridLength(0) : GridLength.Auto;
        Grid.SetColumn(ConfigureConnectionButton, stackConnectionHeader ? 0 : 1);
        Grid.SetRow(ConfigureConnectionButton, stackConnectionHeader ? 1 : 0);
        ConfigureConnectionButton.HorizontalAlignment = stackConnectionHeader
            ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private async void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= MainWindow_Activated;
        try
        {
            if (OnboardingPageGrid.Visibility != Visibility.Visible)
            {
                await RefreshAsync(forceDetails: true);
            }
        }
        finally
        {
            await HideStartupLoadingAsync();
            if (OnboardingPageGrid.Visibility != Visibility.Visible)
            {
                _refreshTimer.Start();
            }
            else
            {
                UiMotion.Stagger(OnboardingContentPanel.Children, new Vector2(0, 18), 60);
            }
        }
    }

    /// <summary>
    /// The built-in On/Off text follows the WinUI runtime's resources rather than the app
    /// language, so set it explicitly to match the rest of the localized settings page.
    /// </summary>
    private void ApplyToggleSwitchLabels()
    {
        var on = AppText.Get("开", "On");
        var off = AppText.Get("关", "Off");
        foreach (var toggle in new[] { LyricsTranslationToggle, ChineseLyricsToggle, TaskbarWidgetToggle,
            TaskbarLyricsToggle, SilentStartupToggle, MinimizeToTrayToggle, DesktopLyricsEnabledToggle,
            DesktopLyricsLockedToggle, DesktopLyricsPauseToggle, DesktopLyricsTranslationToggle,
            DesktopLyricsKaraokeToggle, ExitWithCiderToggle, LeadingLyricCreditsToggle })
        {
            toggle.OnContent = on;
            toggle.OffContent = off;
        }
    }

    private void InitializeOnboarding()
    {
        OnboardingApiBaseUrlTextBox.Text = _settings.ApiBaseUrl;
        OnboardingTokenPasswordBox.Password = _appToken ?? string.Empty;

        // Users upgrading from an earlier release already completed the equivalent setup
        // when they saved a token in Settings, so do not interrupt them with the new guide.
        if (!_settings.HasCompletedOnboarding && !string.IsNullOrWhiteSpace(_appToken))
        {
            _settings.HasCompletedOnboarding = true;
            _settingsStore.TrySave(_settings);
        }

        OnboardingPageGrid.Visibility = _settings.HasCompletedOnboarding
            ? Visibility.Collapsed
            : Visibility.Visible;
        ValidateOnboardingButton.IsEnabled = !string.IsNullOrWhiteSpace(OnboardingTokenPasswordBox.Password);
    }

    private async Task HideStartupLoadingAsync()
    {
        if (StartupLoadingOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        var startedAt = _startupLoadingStartedAt ?? DateTimeOffset.UtcNow;
        var minimumDuration = TimeSpan.FromMilliseconds(StartupLoadingMinimumMilliseconds);
        var remaining = minimumDuration - (DateTimeOffset.UtcNow - startedAt);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining);
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(StartupLoadingExitMilliseconds));
        var easing = new CubicEase { EasingMode = EasingMode.EaseIn };
        var opacityAnimation = new DoubleAnimation
        {
            From = StartupLoadingOverlay.Opacity,
            To = 0,
            Duration = duration,
            EasingFunction = easing,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(opacityAnimation, StartupLoadingOverlay);
        Storyboard.SetTargetProperty(opacityAnimation, nameof(UIElement.Opacity));

        var offsetAnimation = new DoubleAnimation
        {
            From = StartupLoadingTranslateTransform.Y,
            To = -8,
            Duration = duration,
            EasingFunction = easing,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(offsetAnimation, StartupLoadingTranslateTransform);
        Storyboard.SetTargetProperty(offsetAnimation, nameof(TranslateTransform.Y));

        var storyboard = new Storyboard();
        storyboard.Children.Add(opacityAnimation);
        storyboard.Children.Add(offsetAnimation);
        var completion = new TaskCompletionSource<bool>();
        storyboard.Completed += (_, _) => completion.TrySetResult(true);
        storyboard.Begin();
        await completion.Task;
        storyboard.Stop();

        StartupProgressRing.IsActive = false;
        StartupLoadingOverlay.IsHitTestVisible = false;
        StartupLoadingOverlay.Visibility = Visibility.Collapsed;
    }

    private async void RefreshTimer_Tick(object? sender, object e)
    {
        await RefreshAsync();
    }

    /// <param name="forceDetails">Re-resolves lyrics and the queue even when the track is unchanged.</param>
    /// <param name="refreshQueue">Re-reads only the queue when the track is unchanged.</param>
    private async Task RefreshAsync(bool forceDetails = false, bool refreshQueue = false)
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            var nowPlayingTask = _ciderService.GetNowPlayingAsync(
                _appToken,
                _lifetimeCancellation.Token);
            var playbackStatusTask = _ciderService.GetPlaybackStatusAsync(
                _appToken,
                _lifetimeCancellation.Token);

            await Task.WhenAll(nowPlayingTask, playbackStatusTask);
            var result = await nowPlayingTask;
            var playbackStatus = await playbackStatusTask;

            if (!_connectionStatus.Report(result.State, result.Message))
            {
                // Keep the last good state through a transient failure.
                return;
            }

            UpdateConnectionState();
            UpdatePlaybackStatus(playbackStatus);

            if (result.State != CiderConnectionState.Connected || result.Track is null)
            {
                UpdatePlaybackSurfaces(null, playbackStatus);
                UpdateNowPlaying(null);
                return;
            }

            var track = result.Track;
            var trackKey = TrackIdentity.For(track);
            var trackChanged = !string.Equals(trackKey, _currentTrackKey, StringComparison.Ordinal);
            SynchronizePlaybackTimeline(track);
            UpdateNowPlaying(track);

            if (trackChanged || forceDetails)
            {
                _currentTrackKey = trackKey;
                if (trackChanged)
                {
                    _lyrics = [];
                    _lyricsAreTimeSynced = false;
                    UpdateLyricsSource(LyricsSnapshot.Empty);
                    RenderLyrics();
                    UpdatePlaybackSurfaces(track, playbackStatus);
                }

                _ = RefreshTrackDetailsAsync(track);
                _ = RefreshQueueAsync(track, restart: true);
                UpdatePlaybackSurfaces(track, playbackStatus);
            }
            else
            {
                RefreshLyricPlayback();
                UpdatePlaybackSurfaces(track, playbackStatus);
                _refreshCount++;
                if (refreshQueue || _refreshCount % QueueRefreshTicks == 0)
                {
                    // Not awaited: a slow queue read must not hold up the playback refresh.
                    _ = RefreshQueueAsync(track, restart: refreshQueue);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            // The window is closing.
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private async Task RefreshTrackDetailsAsync(NowPlayingInfo track)
    {
        _lyricsRefreshCancellation?.Cancel();
        var refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        _lyricsRefreshCancellation = refreshCancellation;
        var expectedTrackKey = TrackIdentity.For(track);
        var options = CurrentLyricsOptions();

        void ApplyLyrics(LyricsSnapshot snapshot)
        {
            if (refreshCancellation.IsCancellationRequested ||
                !ReferenceEquals(_lyricsRefreshCancellation, refreshCancellation) ||
                !string.Equals(expectedTrackKey, _currentTrackKey, StringComparison.Ordinal) ||
                !Equals(options, CurrentLyricsOptions()))
            {
                return;
            }

            _lyrics = snapshot.Lines;
            _lyricsAreTimeSynced = snapshot.IsTimeSynced;
            UpdateLyricsSource(snapshot);
            var rebuilt = RenderLyrics();
            RefreshLyricPlayback(forceScroll: rebuilt);
            UpdatePlaybackSurfaces(_latestTrack, _latestPlaybackStatus);
        }

        try
        {
            var lyrics = await ResolveTrackLyricsAsync(
                track,
                options,
                refreshCancellation.Token,
                ApplyLyrics);
            ApplyLyrics(lyrics);
        }
        catch (OperationCanceledException) when (refreshCancellation.IsCancellationRequested)
        {
            // 换曲、保存设置或关闭窗口后停止旧请求。
        }
        catch (Exception)
        {
            Debug.WriteLine("刷新歌词失败，保留已显示的内容。");
        }
        finally
        {
            if (ReferenceEquals(_lyricsRefreshCancellation, refreshCancellation))
            {
                _lyricsRefreshCancellation = null;
            }

            refreshCancellation.Dispose();
        }
    }

    /// <summary>
    /// Reads the queue apart from the playback refresh, since Cider's queue endpoint can stall
    /// for seconds while now-playing still answers at once.
    /// </summary>
    /// <param name="restart">
    /// Drops a read already in flight, for when the queue is known to have changed (new track,
    /// playback command); a periodic read leaves a running one alone.
    /// </param>
    private async Task RefreshQueueAsync(NowPlayingInfo track, bool restart)
    {
        if (_queueRefreshCancellation is not null)
        {
            if (!restart)
            {
                return;
            }

            _queueRefreshCancellation.Cancel();
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        _queueRefreshCancellation = cancellation;
        try
        {
            var queue = await _ciderService.GetQueueAsync(
                _appToken,
                track.PlayParameters?.Id,
                cancellation.Token);
            var trackKey = TrackIdentity.For(track);
            if (cancellation.IsCancellationRequested ||
                !string.Equals(trackKey, _currentTrackKey, StringComparison.Ordinal))
            {
                return;
            }

            if (queue is not null)
            {
                _queueTrackKey = trackKey;
                ApplyQueue(queue, track.PlayParameters?.Id);
            }
            else if (!string.Equals(_queueTrackKey, trackKey, StringComparison.Ordinal))
            {
                // A failed read within a track keeps the list (it is still right); once the
                // track has moved on, the list belongs to what played before and would mislead.
                ShowQueueUnavailable();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Superseded by a newer read, or the window is closing.
        }
        finally
        {
            if (ReferenceEquals(_queueRefreshCancellation, cancellation))
            {
                _queueRefreshCancellation = null;
            }
        }
    }

    private async Task<LyricsSnapshot> ResolveTrackLyricsAsync(
        NowPlayingInfo track,
        LyricsResolveOptions options,
        CancellationToken cancellationToken,
        Action<LyricsSnapshot> onProgress)
    {
        var prefetched = await _nextTrackLyricsPreloader.TakeAsync(
            track,
            options,
            _appToken,
            cancellationToken,
            onProgress);
        if (prefetched is not null)
        {
            return prefetched;
        }

        var ciderLyrics = await _ciderService.GetLyricsAsync(
            track.PlayParameters?.Id,
            _appToken,
            cancellationToken,
            includeWordTiming: options.IncludeWordTiming);
        return await _lyricsService.ResolveAsync(track, ciderLyrics, options, cancellationToken, onProgress);
    }

    private LyricsResolveOptions CurrentLyricsOptions() => new(
        LyricsService.ParseSource(_settings.LyricsSource),
        _settings.IncludeLyricsTranslation,
        _musixmatchApiKey,
        _settings.DesktopLyrics.Enabled && _settings.DesktopLyrics.KaraokeEnabled);

    private void UpdateLyricsSource(LyricsSnapshot snapshot)
    {
        var sourceName = snapshot.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text))
            ? snapshot.Source switch
            {
                LyricsSource.Cider => "Cider",
                LyricsSource.Netease => AppText.Get("网易云音乐", "NetEase"),
                LyricsSource.QqMusic => AppText.Get("QQ 音乐", "QQ Music"),
                LyricsSource.Musixmatch => "Musixmatch",
                LyricsSource.Lrclib => "LRCLIB",
                _ => string.Empty
            }
            : string.Empty;
        var wasVisible = LyricsSourceBadge.Visibility == Visibility.Visible;
        LyricsSourceText.Text = sourceName;
        LyricsSourceBadge.Visibility = sourceName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!wasVisible && sourceName.Length > 0)
        {
            _ = UiMotion.EnterAsync(LyricsSourceBadge, new Vector2(8, 0), 280, fromScale: 0.9f);
        }
        AutomationProperties.SetName(LyricsSourceText, sourceName.Length > 0
            ? AppText.Format("歌词来源：{0}", "Lyrics source: {0}", sourceName)
            : string.Empty);
    }

    private void PrepareNextLyrics() =>
        _nextTrackLyricsPreloader.Prepare(_nextQueueItem, CurrentLyricsOptions(), _appToken);

    private void UpdateConnectionState()
    {
        var display = ConnectionStatusPresentation.For(_connectionStatus.State);
        var message = _connectionStatus.State is null
            ? AppText.Get("正在连接…", "Connecting…")
            : _connectionStatus.Message;
        var brush = (Brush)RootGrid.Resources[display.BrushKey];
        SettingsConnectionStatusText.Text = message;
        SettingsConnectionStatusIcon.Foreground = brush;
        if (_connectionStatus.State == CiderConnectionState.Connected)
        {
            HideConnectionStatusPill();
        }
        else
        {
            ShowConnectionStatusPill(message, brush);
        }
    }

    private void ShowConnectionStatusPill(string message, Brush brush)
    {
        _connectionPillVersion++;
        ConnectionStatusText.Text = message;
        ConnectionStatusIcon.Foreground = brush;
        AutomationProperties.SetName(ConnectionStatusPill, message);
        if (ConnectionStatusPill.Visibility == Visibility.Collapsed || _isConnectionPillHiding)
        {
            _isConnectionPillHiding = false;
            ConnectionStatusPill.Visibility = Visibility.Visible;
            _ = UiMotion.EnterAsync(ConnectionStatusPill, new Vector2(0, -6), 240);
        }
    }

    private async void HideConnectionStatusPill()
    {
        if (ConnectionStatusPill.Visibility == Visibility.Collapsed || _isConnectionPillHiding)
        {
            return;
        }

        var version = ++_connectionPillVersion;
        _isConnectionPillHiding = true;
        await UiMotion.ExitAsync(ConnectionStatusPill, new Vector2(0, -6), 200);
        if (version != _connectionPillVersion)
        {
            // A newer state re-showed the pill while it was fading out.
            return;
        }

        _isConnectionPillHiding = false;
        ConnectionStatusPill.Visibility = Visibility.Collapsed;
        UiMotion.Reset(ConnectionStatusPill);
    }

    private void ShowIdlePlayerText()
    {
        var display = ConnectionStatusPresentation.For(_connectionStatus.State);
        SongNameText.Text = display.IssueTitle ?? AppText.Get("未在播放", "Not Playing");
        ArtistAlbumText.Text = display.IssueTitle is null ? "—" : _connectionStatus.Message;
        ConnectionActionButton.Content = ConnectionStatusPresentation.ActionLabel(display.Action);
        ConnectionActionButton.Visibility = display.Action == ConnectionAction.None
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void UpdatePlaybackStatus(PlaybackStatus? status)
    {
        if (status is null)
        {
            return;
        }

        _latestPlaybackStatus = status;
        var glyph = status.IsPlaying ? "\uE769" : "\uE768";
        if (!string.Equals(PlayPauseIcon.Glyph, glyph, StringComparison.Ordinal))
        {
            PlayPauseIcon.Glyph = glyph;
            UiMotion.Pop(PlayPauseIcon, 0.7f);
        }
    }

    private void SynchronizePlaybackTimeline(NowPlayingInfo track)
    {
        _latestTrack = track;
        _playbackTimeline.Synchronize(
            track.CurrentPlaybackTime,
            track.DurationInMillis / 1000,
            _latestPlaybackStatus?.IsPlaying ?? false,
            _playbackClock.Elapsed);
    }

    private void PlaybackSocket_TimeChanged(PlaybackTimeSample sample)
    {
        // Convert to the local clock here, before the dispatcher hop adds its own delay.
        var observedAt = _playbackClock.Elapsed - sample.AgeAt(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        DispatcherQueue.TryEnqueue(() => ApplyPreciseSample(sample, observedAt));
    }

    private void ApplyPreciseSample(PlaybackTimeSample sample, TimeSpan observedAt)
    {
        // The socket can report a new track before the REST poll does; ignore samples whose
        // duration does not match the track on screen.
        if (_latestTrack is null ||
            Math.Abs(sample.Duration - _latestTrack.DurationInMillis / 1000) > 1.5)
        {
            return;
        }

        _playbackTimeline.SynchronizePrecise(sample.Position, sample.Duration, sample.IsPlaying, observedAt);
        RefreshLyricPlayback();
    }

    private void UpdateNowPlaying(NowPlayingInfo? track)
    {
        if (track is null)
        {
            _lyricsRefreshCancellation?.Cancel();
            _lyricTimer.Stop();
            _playbackTimeline.Reset();
            _latestTrack = null;
            _currentTrackKey = null;
            _presentedTrackKey = null;
            _nextQueueItem = null;
            _nextTrackLyricsPreloader.Clear();
            ShowIdlePlayerText();
            CurrentTimeText.Text = "0:00";
            RemainingTimeText.Text = "−0:00";
            SetPlaybackProgress(0, 0);
            ClearOptimisticPlaybackPosition();
            _artworkPresenter.PrepareNext(null);
            _artworkPresenter.Show(null);
            ApplyQueue(new QueueSnapshot([], -1));
            _lyrics = [];
            UpdateLyricsSource(LyricsSnapshot.Empty);
            _lastPlaybackTime = 0;
            RenderLyrics();
            return;
        }

        var durationSeconds = Math.Max(0, track.DurationInMillis / 1000);
        var currentSeconds = Math.Clamp(track.CurrentPlaybackTime, 0, durationSeconds);
        if (!string.Equals(TrackIdentity.For(track), _currentTrackKey, StringComparison.Ordinal))
        {
            ClearOptimisticPlaybackPosition();
        }

        _lastPlaybackTime = currentSeconds;
        var trackKey = TrackIdentity.For(track);
        if (!string.Equals(trackKey, _presentedTrackKey, StringComparison.Ordinal))
        {
            _presentedTrackKey = trackKey;
            AnimateTrackChange();
        }

        var songName = ValueOrFallback(track.Name);
        var artistName = ValueOrFallback(track.ArtistName);
        var albumName = ValueOrFallback(track.AlbumName);

        SongNameText.Text = songName;
        ArtistAlbumText.Text = $"{albumName} — {artistName}";
        ConnectionActionButton.Visibility = Visibility.Collapsed;
        var displayedSeconds = ResolveDisplayedPlaybackPosition(currentSeconds, durationSeconds);
        SetPlaybackProgress(displayedSeconds, durationSeconds);
        ShuffleButton.Opacity = track.ShuffleMode > 0 ? 1 : 0.55;
        UpdateRepeatButton(track.RepeatMode);
        _artworkPresenter.Show(NormalizeArtworkUrl(track.Artwork?.Url));
    }

    private void AnimateTrackChange()
    {
        _ = UiMotion.EnterAsync(ArtworkBorder, Vector2.Zero, 420, fromOpacity: 0.35f, fromScale: 0.94f);
        _ = UiMotion.EnterAsync(NowPlayingTextPanel, new Vector2(0, 10), 360, 60);
    }

    private void UpdateRepeatButton(int repeatMode)
    {
        var state = RepeatPresentation.ForMode(repeatMode);
        RepeatIcon.Opacity = state.IconOpacity;
        RepeatIcon.Glyph = state.Glyph;
        ToolTipService.SetToolTip(RepeatButton, state.Label);
        AutomationProperties.SetName(RepeatButton, state.Label);
    }

    private void ApplyBackdrop() =>
        _artworkPresenter.Apply(_settings.BackgroundStrength, RootGrid.ActualTheme == ElementTheme.Light);

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyBackdrop();
        ApplyTitleBarTheme();
        ApplyLyricTheme();
        _trayIconHost.SetLightTheme(RootGrid.ActualTheme == ElementTheme.Light);
    }

    private void ApplyTitleBarTheme()
    {
        var titleBar = _appWindow.TitleBar;
        var isLight = RootGrid.ActualTheme == ElementTheme.Light;
        var foreground = isLight ? Colors.Black : Colors.White;

        titleBar.BackgroundColor = Colors.Transparent;
        titleBar.InactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(
            0x66,
            foreground.R,
            foreground.G,
            foreground.B);
        titleBar.ButtonHoverBackgroundColor = isLight
            ? ColorHelper.FromArgb(0x0F, 0, 0, 0)
            : ColorHelper.FromArgb(0x18, 255, 255, 255);
        titleBar.ButtonPressedBackgroundColor = isLight
            ? ColorHelper.FromArgb(0x18, 0, 0, 0)
            : ColorHelper.FromArgb(0x24, 255, 255, 255);
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    private void UpdatePlaybackSurfaces(NowPlayingInfo? track, PlaybackStatus? status)
    {
        _desktopLyricsHost.Update(track is null ? DesktopLyricsState.Unavailable : DesktopLyricStateBuilder.Build(
            ValueOrFallback(track.Name), track.ArtistName ?? string.Empty, _lyrics, _currentLyricIndex,
            _lyricsAreTimeSynced, status?.IsPlaying ?? false, _settings.ConvertTraditionalLyricsToSimplified,
            _optimisticSeekIndex >= 0 ? _optimisticSeekTarget : _playbackTimeline.PositionAt(_playbackClock.Elapsed), Stopwatch.GetTimestamp(),
            _settings.SkipLeadingLyricCredits, track.AlbumName));
        if (track is null)
        {
            _taskbarWidgetHost.Update(TaskbarPlaybackState.Unavailable);
            return;
        }

        var taskbarLyricIndex = LyricPresentation.FindTaskbarLyricIndex(
            _lyrics,
            _currentLyricIndex,
            track.Name,
            track.ArtistName,
            _settings.SkipLeadingLyricCredits);
        var hasCurrentLyric =
            _settings.ShowLyricsInTaskbar &&
            _lyricsAreTimeSynced &&
            taskbarLyricIndex >= 0;
        var translation = hasCurrentLyric &&
            !string.IsNullOrWhiteSpace(_lyrics[taskbarLyricIndex].Translation)
                ? DisplayLyricText(DisplayTranslationText(_lyrics[taskbarLyricIndex].Translation!))
                : null;
        var nextLyricIndex = hasCurrentLyric
            ? LyricPresentation.FindNextTaskbarLyricIndex(_lyrics, taskbarLyricIndex)
            : -1;
        var nextLyric = nextLyricIndex >= 0
            ? DisplayLyricText(_lyrics[nextLyricIndex].Text)
            : null;

        _taskbarWidgetHost.Update(new TaskbarPlaybackState(
            ValueOrFallback(track.Name),
            ValueOrFallback(track.ArtistName),
            NormalizeArtworkUrl(track.Artwork?.Url, 160),
            status?.IsPlaying ?? false,
            true,
            hasCurrentLyric
                ? DisplayLyricText(_lyrics[taskbarLyricIndex].Text)
                : null,
            TaskbarPresentation.SelectSecondaryLyric(
                _settings.ShowLyricsTranslation,
                translation,
                nextLyric),
            hasCurrentLyric
                ? taskbarLyricIndex
                : null,
            hasCurrentLyric &&
                _settings.ShowLyricsTranslation &&
                !string.IsNullOrWhiteSpace(translation)));
    }

    private void ApplyQueue(QueueSnapshot snapshot, string? currentTrackId = null)
    {
        _nextQueueItem = NextTrackLyricsPreloader.SelectNext(snapshot, currentTrackId);
        _artworkPresenter.PrepareNext(NormalizeArtworkUrl(_nextQueueItem?.ArtworkUrl));
        _taskbarWidgetHost.PrepareArtwork(NormalizeArtworkUrl(_nextQueueItem?.ArtworkUrl, 160));
        PrepareNextLyrics();

        var upcoming = snapshot.CurrentIndex >= 0
            ? snapshot.Items.Where(item => item.Index > snapshot.CurrentIndex)
            : snapshot.Items.Where(item => !string.Equals(item.Id, _currentTrackKey, StringComparison.Ordinal));
        var desiredItems = upcoming
            .Select(item => new QueueItemInfo(
                item.Index,
                item.Id,
                item.Name,
                item.ArtistName,
                item.AlbumName,
                item.DurationInMillis,
                NormalizeArtworkUrl(item.ArtworkUrl, 160),
                item.HasLyrics,
                item.HasTimeSyncedLyrics))
            .ToArray();
        QueueCollectionSynchronizer.Synchronize(_queueItems, desiredItems);

        QueueSummaryText.Text = QueueSummary.Format(_queueItems);
        EmptyQueueMessageText.Text = AppText.Get("队列里还没有歌曲", "Nothing in the queue yet");
        EmptyQueueText.Visibility = _queueItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueListView.Visibility = _queueItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Cider can leave the queue request unanswered for some sources (seen with Favorite Songs
    /// while playlists work), so say so instead of showing an empty or outdated list.
    /// </summary>
    private void ShowQueueUnavailable()
    {
        ApplyQueue(new QueueSnapshot([], -1));
        QueueSummaryText.Text = string.Empty;
        EmptyQueueMessageText.Text = AppText.Get(
            "Cider 没有返回当前的播放队列",
            "Cider didn't return the current queue");
    }

    /// <summary>
    /// Rebuilds the lyric list. Returns false when the content is unchanged, so callers
    /// can skip the follow-up scroll; a needless rebuild would also discard the highlight
    /// and restart any in-flight line animation.
    /// </summary>
    private bool RenderLyrics()
    {
        var signature = LyricPresentation.ComputeLyricsSignature(
            _lyrics,
            _settings.LyricFontSize,
            _lyricsAreTimeSynced,
            _settings.ConvertTraditionalLyricsToSimplified,
            _settings.ShowLyricsTranslation);
        if (signature == _renderedLyricsSignature)
        {
            return false;
        }

        _renderedLyricsSignature = signature;
        _optimisticSeekIndex = -1;
        _hoveredLyricIndex = -1;
        LyricsStackPanel.Children.Clear();
        _lyricLines.Clear();
        _currentLyricIndex = -1;
        LyricsEmptyText.Visibility = _lyrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        LyricsStackPanel.Children.Add(LyricsTopSpacer);
        var foreground = CreateLyricForegroundBrush();
        var seekable = _lyricsAreTimeSynced;
        foreach (var line in _lyrics)
        {
            var index = _lyricLines.Count;
            var displayText = DisplayLyricText(line.Text);
            var block = new TextBlock
            {
                Text = displayText,
                FontSize = _settings.LyricFontSize,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = foreground,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 820,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var textPanel = new StackPanel
            {
                Spacing = 4,
                MaxWidth = 820,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            textPanel.Children.Add(block);
            TextBlock? translationBlock = null;
            if (_settings.ShowLyricsTranslation && !string.IsNullOrWhiteSpace(line.Translation))
            {
                translationBlock = new TextBlock
                {
                    Text = DisplayTranslationText(line.Translation),
                    FontSize = Math.Max(14, _settings.LyricFontSize * 0.6),
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = foreground,
                    Opacity = 0.68,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 820,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                textPanel.Children.Add(translationBlock);
            }

            var state = StateForLine(index);
            var scale = new ScaleTransform { ScaleX = state.Scale, ScaleY = state.Scale };
            FrameworkElement root = textPanel;
            if (seekable)
            {
                var button = new Button
                {
                    Style = (Style)RootGrid.Resources["LyricLineButtonStyle"],
                    Content = textPanel,
                    Tag = index
                };

                // The template's hover/press states paint a pill behind the text; pointer
                // feedback is a brighter line instead, so keep those fills transparent.
                button.Resources["ButtonBackgroundPointerOver"] = _transparentLyricBackground;
                button.Resources["ButtonBackgroundPressed"] = _transparentLyricBackground;
                button.PointerEntered += LyricLine_PointerEntered;
                button.PointerExited += LyricLine_PointerExited;
                button.Click += LyricLine_Click;
                var seekLabel = AppText.Format("跳转到 {0}", "Seek to {0}", FormatTime(line.StartTime));
                ToolTipService.SetToolTip(button, seekLabel);
                AutomationProperties.SetName(
                    button,
                    translationBlock is null ? displayText : $"{displayText}\n{translationBlock.Text}");
                AutomationProperties.SetHelpText(button, seekLabel);
                root = button;
            }

            root.Opacity = state.Opacity;
            root.RenderTransform = scale;
            root.RenderTransformOrigin = new Point(0, 0.5);
            _lyricLines.Add(new LyricLineVisual(root, block, translationBlock, scale, state));
            LyricsStackPanel.Children.Add(root);
        }

        LyricsStackPanel.Children.Add(LyricsBottomSpacer);
        UpdateLyricGutters();
        return true;
    }

    private bool UpdateCurrentLyric(double playbackTime, bool forceScroll = false)
    {
        if (!_lyricsAreTimeSynced || _lyrics.Count == 0 || _lyricLines.Count == 0)
        {
            return false;
        }

        if (!ShouldApplyServerPosition(playbackTime))
        {
            return false;
        }

        var nextIndex = LyricPresentation.FindActiveLineIndex(_lyrics, playbackTime);
        if (nextIndex == _currentLyricIndex && (!forceScroll || nextIndex < 0))
        {
            return false;
        }

        SetCurrentLyricIndex(nextIndex, forceScroll);
        return true;
    }

    private void LyricTimer_Tick(object? sender, object e)
    {
        _lyricTimer.Stop();
        RefreshLyricPlayback();
    }

    private void RefreshLyricPlayback(bool forceScroll = false)
    {
        if (_latestTrack is null)
        {
            _lyricTimer.Stop();
            return;
        }

        var playbackTime = _playbackTimeline.PositionAt(_playbackClock.Elapsed);
        _lastPlaybackTime = playbackTime;
        if (UpdateCurrentLyric(playbackTime, forceScroll))
        {
            UpdatePlaybackSurfaces(_latestTrack, _latestPlaybackStatus);
        }

        ScheduleNextLyricUpdate(playbackTime);
    }

    private void ScheduleNextLyricUpdate(double playbackTime)
    {
        _lyricTimer.Stop();
        if (_latestPlaybackStatus?.IsPlaying != true || !_lyricsAreTimeSynced)
        {
            return;
        }

        var delay = LyricPresentation.DelayUntilNextLine(_lyrics, playbackTime);
        if (delay is null)
        {
            return;
        }

        _lyricTimer.Interval = delay.Value < TimeSpan.FromMilliseconds(1)
            ? TimeSpan.FromMilliseconds(1)
            : delay.Value;
        _lyricTimer.Start();
    }

    /// <summary>
    /// A seek takes a moment to be reflected in the polled playback position, so a fresh
    /// click would be undone by the next tick. Hold the optimistic highlight until the
    /// server catches up to the seek target, or until the pin expires.
    /// </summary>
    private bool ShouldApplyServerPosition(double playbackTime)
    {
        if (_optimisticSeekIndex < 0)
        {
            return true;
        }

        if (Math.Abs(playbackTime - _optimisticSeekTarget) <= OptimisticSeekToleranceSeconds ||
            DateTimeOffset.Now > _optimisticSeekDeadline)
        {
            _optimisticSeekIndex = -1;
            return true;
        }

        return false;
    }

    private void SetCurrentLyricIndex(int index, bool forceScroll)
    {
        _currentLyricIndex = index;
        for (var lineIndex = 0; lineIndex < _lyricLines.Count; lineIndex++)
        {
            var line = _lyricLines[lineIndex];
            var state = StateForLine(lineIndex);
            if (state != line.State)
            {
                ApplyLineState(line, state, animate: true);
            }
        }

        if (forceScroll || DateTimeOffset.Now - _lastManualLyricsScroll > TimeSpan.FromSeconds(4))
        {
            ScrollToCurrentLyric(animate: true);
        }
    }

    private static void ApplyLineState(LyricLineVisual line, LyricLineState state, bool animate)
    {
        var previous = line.State;
        line.State = state;
        line.Root.Opacity = state.Opacity;
        line.Scale.ScaleX = state.Scale;
        line.Scale.ScaleY = state.Scale;
        if (!animate || previous == state)
        {
            return;
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(LyricAnimationMilliseconds));
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var storyboard = new Storyboard();
        storyboard.Children.Add(CreateLineAnimation(line.Root, "Opacity", previous.Opacity, state.Opacity, duration, easing));
        storyboard.Children.Add(CreateLineAnimation(line.Scale, "ScaleX", previous.Scale, state.Scale, duration, easing));
        storyboard.Children.Add(CreateLineAnimation(line.Scale, "ScaleY", previous.Scale, state.Scale, duration, easing));

        // FillBehavior.Stop releases the properties when the animation ends, so the local
        // values assigned above stay authoritative. An unreferenced running storyboard can
        // be collected mid-flight, so hold it until it completes.
        line.Storyboard = storyboard;
        storyboard.Completed += (_, _) => line.Storyboard = null;
        storyboard.Begin();
    }

    private static DoubleAnimation CreateLineAnimation(
        DependencyObject target,
        string property,
        double from,
        double to,
        Duration duration,
        EasingFunctionBase easing)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = easing,
            EnableDependentAnimation = true,
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private void ScrollToCurrentLyric(bool animate)
    {
        if (_currentLyricIndex < 0 ||
            _currentLyricIndex >= _lyricLines.Count ||
            LyricsScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        var line = _lyricLines[_currentLyricIndex];
        // Measured against the stack panel, i.e. in content coordinates. Measuring against
        // the scroll viewer does not subtract its scroll offset in WinUI, which would make
        // the target run away towards the end of the lyrics.
        var lineTop = line.Root
            .TransformToVisual(LyricsStackPanel)
            .TransformPoint(new Point(0, 0))
            .Y;
        var target = LyricPresentation.ComputeScrollOffset(
            lineTop,
            line.Root.ActualHeight,
            line.State.Scale,
            LyricsScrollViewer.ViewportHeight,
            LyricsScrollViewer.ExtentHeight);

        // ChangeView animates asynchronously, so its ViewChanged events arrive after this
        // method returns. Record the target so those events are not mistaken for the user
        // scrolling, which would suppress auto-scroll for four seconds.
        _pendingAutoScrollOffset = target;
        _autoScrollDeadline = DateTimeOffset.Now.AddMilliseconds(AutoScrollSettleMilliseconds);
        if (!LyricsScrollViewer.ChangeView(null, target, null, !animate))
        {
            _pendingAutoScrollOffset = null;
        }
    }

    /// <summary>
    /// The spacers let the first and last line reach the anchor by giving every line
    /// something to scroll past, so they have to follow the real viewport height rather
    /// than a fixed value.
    /// </summary>
    private void UpdateLyricGutters()
    {
        var viewportHeight = LyricsScrollViewer.ViewportHeight > 0
            ? LyricsScrollViewer.ViewportHeight
            : LyricsScrollViewer.ActualHeight;
        LyricsTopSpacer.Height = LyricPresentation.TopGutter(viewportHeight);
        LyricsBottomSpacer.Height = LyricPresentation.BottomGutter(viewportHeight);
    }

    private void LyricsScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLyricGutters();
        if (LyricsPanel.Visibility == Visibility.Visible && _currentLyricIndex >= 0)
        {
            ScrollToCurrentLyric(animate: false);
        }
    }

    private SolidColorBrush CreateLyricForegroundBrush() =>
        new(RootGrid.ActualTheme == ElementTheme.Light ? Colors.Black : Colors.White);

    /// <summary>
    /// The lyric panel builds its brushes from <see cref="RootGrid"/>'s resolved theme, so a
    /// theme switch has to recolour the existing lines in place rather than re-render them.
    /// </summary>
    private void ApplyLyricTheme()
    {
        if (_lyricLines.Count == 0)
        {
            return;
        }

        var foreground = CreateLyricForegroundBrush();
        foreach (var line in _lyricLines)
        {
            line.Block.Foreground = foreground;
            if (line.TranslationBlock is not null)
            {
                line.TranslationBlock.Foreground = foreground;
            }
        }
    }

    private void LyricLine_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetHoveredLyric(sender, hovered: true);

    private void LyricLine_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetHoveredLyric(sender, hovered: false);

    private void SetHoveredLyric(object sender, bool hovered)
    {
        if (sender is not Button { Tag: int index } ||
            index < 0 ||
            index >= _lyricLines.Count ||
            (hovered && _hoveredLyricIndex == index))
        {
            return;
        }

        _hoveredLyricIndex = hovered ? index : -1;
        ApplyLineState(_lyricLines[index], StateForLine(index), animate: true);
    }

    private LyricLineState StateForLine(int index) =>
        LyricPresentation.WithHover(
            LyricPresentation.StateForIndex(index, _currentLyricIndex, _lyricsAreTimeSynced),
            index == _hoveredLyricIndex);

    private async void LyricLine_Click(object sender, RoutedEventArgs e)
    {
        if (!_lyricsAreTimeSynced ||
            sender is not Button { Tag: int index } ||
            index < 0 ||
            index >= _lyrics.Count)
        {
            return;
        }

        try
        {
            var startTime = _lyrics[index].StartTime;
            _optimisticSeekIndex = index;
            _optimisticSeekTarget = startTime;
            _optimisticSeekDeadline = DateTimeOffset.Now.AddSeconds(OptimisticSeekSeconds);
            SetCurrentLyricIndex(index, forceScroll: true);
            UpdatePlaybackSurfaces(_latestTrack, _latestPlaybackStatus);

            if (!await _ciderService.SeekAsync(startTime, _appToken, _lifetimeCancellation.Token))
            {
                _optimisticSeekIndex = -1;
                RefreshLyricPlayback(forceScroll: true);
                ReportCommandRejected(AppText.Get("Cider 未接受跳转指令", "Cider did not accept the seek command"));
                return;
            }

            await RefreshAsync();
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
    }

    private void LyricsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_pendingAutoScrollOffset is { } pending)
        {
            var settled = !e.IsIntermediate &&
                Math.Abs(LyricsScrollViewer.VerticalOffset - pending) < 1;
            if (settled || DateTimeOffset.Now > _autoScrollDeadline)
            {
                _pendingAutoScrollOffset = null;
            }

            return;
        }

        if (e.IsIntermediate)
        {
            _lastManualLyricsScroll = DateTimeOffset.Now;
        }
    }

    private sealed class LyricLineVisual(
        FrameworkElement root,
        TextBlock block,
        TextBlock? translationBlock,
        ScaleTransform scale,
        LyricLineState state)
    {
        public FrameworkElement Root { get; } = root;

        public TextBlock Block { get; } = block;

        public TextBlock? TranslationBlock { get; } = translationBlock;

        public ScaleTransform Scale { get; } = scale;

        public LyricLineState State { get; set; } = state;

        public Storyboard? Storyboard { get; set; }
    }

    private void QueueViewButton_Click(object sender, RoutedEventArgs e) => ShowPanel("Queue");

    private void LyricsViewButton_Click(object sender, RoutedEventArgs e) => ShowPanel("Lyrics");

    private async void MenuQueueItem_Click(object sender, RoutedEventArgs e)
    {
        await ShowPlayerPanelAsync("Queue");
    }

    private async void MenuLyricsItem_Click(object sender, RoutedEventArgs e)
    {
        await ShowPlayerPanelAsync("Lyrics");
    }

    private async void MenuSettingsItem_Click(object sender, RoutedEventArgs e) => await ShowSettingsPageAsync();

    private async Task ShowSettingsPageAsync()
    {
        if (_isSettingsTransitioning || SettingsPageGrid.Visibility == Visibility.Visible)
        {
            return;
        }

        _isSettingsTransitioning = true;
        LoadSettingsControls();
        PlayerBackdropLayer.Visibility = Visibility.Collapsed;
        PlayerPageGrid.Visibility = Visibility.Collapsed;
        SettingsPageGrid.Visibility = Visibility.Visible;
        SettingsPageGrid.IsHitTestVisible = false;

        try
        {
            UiMotion.Stagger(GetSettingsSectionItems(GetSelectedSettingsSection()), new Vector2(0, 24), 45, 225, 420);
            await UiMotion.EnterAsync(SettingsPageGrid, new Vector2(0, 16), 280);
        }
        finally
        {
            SettingsPageGrid.IsHitTestVisible = true;
            _isSettingsTransitioning = false;
        }
    }

    private void SettingsNavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectedIndex 在 XAML 中设置，InitializeComponent 期间可能先于分区面板连接触发。
        if (SettingsSectionsPanel is null || SettingsContentScrollViewer is null)
        {
            return;
        }

        if (SettingsNavList.SelectedIndex < 0)
        {
            // 再次点击已选项不会取消选择，但键盘或代码清空选择时回到上一个分区。
            SettingsNavList.SelectedItem = e.RemovedItems.FirstOrDefault() ?? SettingsNavList.Items[0];
            return;
        }

        var selected = GetSelectedSettingsSection();
        foreach (var section in SettingsSectionsPanel.Children)
        {
            section.Visibility = section == selected ? Visibility.Visible : Visibility.Collapsed;
        }

        SettingsContentScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        if (SettingsPageGrid.Visibility == Visibility.Visible && !_isSettingsTransitioning)
        {
            UiMotion.Stagger(GetSettingsSectionItems(selected), new Vector2(0, 12), 30, 150, 260);
        }
    }

    private UIElement GetSelectedSettingsSection() =>
        SettingsSectionsPanel.Children[Math.Clamp(SettingsNavList.SelectedIndex, 0, SettingsSectionsPanel.Children.Count - 1)];

    private void SelectSettingsSection(UIElement section) =>
        SettingsNavList.SelectedIndex = SettingsSectionsPanel.Children.IndexOf(section);

    /// <summary>分区标题和每张卡片，用于逐项入场动画。</summary>
    private static IEnumerable<UIElement> GetSettingsSectionItems(UIElement section)
    {
        if (section is not Panel panel)
        {
            yield return section;
            yield break;
        }

        foreach (var child in panel.Children)
        {
            if (child is StackPanel cards)
            {
                foreach (var card in cards.Children)
                {
                    yield return card;
                }
            }
            else
            {
                yield return child;
            }
        }
    }

    private void UpdateSettingsNavLayout(bool compactNav)
    {
        // 窄窗口下导航只保留图标，并去掉两侧留白，给卡片留出足够宽度。
        SettingsContentGrid.ColumnDefinitions[0].Width = new GridLength(compactNav ? 0 : 50);
        SettingsContentGrid.ColumnDefinitions[1].Width = new GridLength(compactNav ? 48 : 200);
        SettingsContentGrid.ColumnDefinitions[3].Width = new GridLength(compactNav ? 0 : 50);
        SettingsNavList.Margin = new Thickness(compactNav ? 0 : -4, 0, 0, 0);
        SettingsSectionsPanel.Margin = new Thickness(compactNav ? 12 : 24, 0, compactNav ? 12 : 50, 0);
        foreach (var item in SettingsNavList.Items.OfType<ListViewItem>())
        {
            item.Padding = compactNav ? new Thickness(0) : new Thickness(14, 0, 12, 0);
            item.HorizontalContentAlignment = compactNav ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            if (item.Content is StackPanel { Children: [_, TextBlock label] })
            {
                label.Visibility = compactNav ? Visibility.Collapsed : Visibility.Visible;
                ToolTipService.SetToolTip(item, compactNav ? label.Text : null);
            }
        }
    }

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ExitApplication();
    }

    private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _showAboutAfterMenuCloses = true;
        AppMenuButton.Flyout.Hide();
    }

    private async void AppMenuFlyout_Closed(object sender, object e)
    {
        if (!_showAboutAfterMenuCloses)
        {
            return;
        }

        _showAboutAfterMenuCloses = false;
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = AppText.Format(
                "Lyrider 是适用于 Cider 的歌词显示工具。\n\n版本：{0}\n许可证：MIT",
                "Lyrider is a lyrics display app for Cider.\n\nVersion: {0}\nLicense: MIT",
                GetAppVersion()),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new HyperlinkButton
        {
            Content = AppText.Get("GitHub 项目主页", "GitHub project page"),
            NavigateUri = new Uri("https://github.com/Ayor1337/Lyrider"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0)
        });
        await ShowSettingsDialogAsync(
            AppText.Get("关于 Lyrider", "About Lyrider"),
            content);
    }

    private static string GetAppVersion() => TryGetInstalledPackage(out var version, out _)
        ? version.ToString()
        : AppText.Get("开发版", "Development build");

    /// <summary>以 MSIX 安装运行时返回包版本与架构；未打包的开发版返回 false。</summary>
    private static bool TryGetInstalledPackage(out Version version, out string architecture)
    {
        version = new Version(0, 0, 0, 0);
        architecture = string.Empty;
        try
        {
            var package = Windows.ApplicationModel.Package.Current;
            if (!string.Equals(package.Id.Name, "Lyrider", StringComparison.Ordinal))
            {
                return false;
            }

            var packageVersion = package.Id.Version;
            version = new Version(packageVersion.Major, packageVersion.Minor, packageVersion.Build, packageVersion.Revision);
            architecture = package.Id.Architecture.ToString().ToLowerInvariant();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void UpdateAppUpdateStatus(string? message = null)
    {
        if (_isAppUpdateBusy)
        {
            return;
        }

        if (!TryGetInstalledPackage(out var current, out _))
        {
            AppUpdateStatusText.Text = AppText.Get(
                "开发版不支持在线更新", "Online updates are unavailable in development builds");
            AppUpdateButton.IsEnabled = false;
            return;
        }

        AppUpdateButton.IsEnabled = true;
        if (_availableUpdate is { } update)
        {
            AppUpdateStatusText.Text = message ?? AppText.Format(
                "发现新版本 {0}，当前版本 {1}",
                "Version {0} is available. Current version: {1}",
                update.Version.ToString(3), current.ToString(3));
            AppUpdateButton.Content = AppText.Get("下载并安装", "Download and install");
        }
        else
        {
            AppUpdateStatusText.Text = message ?? AppText.Format(
                "当前版本 {0}", "Current version: {0}", current.ToString(3));
            AppUpdateButton.Content = AppText.Get("检查更新", "Check for updates");
        }
    }

    private async void AppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAppUpdateBusy || !TryGetInstalledPackage(out var current, out var architecture))
        {
            return;
        }

        var cancellationToken = _lifetimeCancellation.Token;
        _updateService ??= new UpdateService(current.ToString(3));
        _isAppUpdateBusy = true;
        AppUpdateButton.IsEnabled = false;
        string? message = null;
        try
        {
            if (_availableUpdate is not { } update)
            {
                AppUpdateStatusText.Text = AppText.Get("正在检查更新…", "Checking for updates…");
                try
                {
                    _availableUpdate = await _updateService.CheckAsync(current, architecture, cancellationToken);
                    if (_availableUpdate is null)
                    {
                        message = AppText.Format(
                            "已是最新版本 {0}", "You're up to date: {0}", current.ToString(3));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    message = AppText.Get(
                        "检查更新失败，请检查网络后重试",
                        "Couldn't check for updates. Check your network and try again");
                }

                return;
            }

            AppUpdateStatusText.Text = AppText.Format(
                "正在下载 {0}…", "Downloading {0}…", update.Version.ToString(3));
            var progress = new Progress<double>(value => AppUpdateStatusText.Text = AppText.Format(
                "正在下载 {0}… {1:0}%", "Downloading {0}… {1:0}%", update.Version.ToString(3), value * 100));
            try
            {
                // 包内的 %TEMP% 写入可能被重定向到包私有位置，App Installer 看不到；
                // TemporaryFolder 是真实路径，外部进程可以直接打开。
                var directory = Path.Combine(
                    Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "updates");
                var packagePath = await _updateService.DownloadAsync(update, directory, progress, cancellationToken);
                Process.Start(new ProcessStartInfo(packagePath) { UseShellExecute = true });
                message = AppText.Get(
                    "已打开安装程序，按提示完成更新；安装时 Lyrider 会自动关闭",
                    "The installer is open. Follow its prompts; Lyrider closes during the update");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                message = AppText.Get(
                    "下载或打开安装包失败，请稍后重试",
                    "Couldn't download or open the update package. Try again later");
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口正在关闭。
            return;
        }
        finally
        {
            _isAppUpdateBusy = false;
            if (!cancellationToken.IsCancellationRequested)
            {
                UpdateAppUpdateStatus(message);
            }
        }
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isExitRequested)
        {
            return;
        }

        args.Cancel = true;
        if (_settings.MinimizeToTrayOnClose)
        {
            _appWindow.Hide();
        }
        else
        {
            ExitApplication();
        }
    }

    private void ShowFromTray()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            _appWindow.Show(true);
            Activate();
        });
    }

    /// <summary>
    /// Every exit path (menu, tray, title bar, Cider quitting) ends here, so the taskbar lyrics
    /// fade out like a closing app instead of disappearing as if the process were killed.
    /// </summary>
    private void ExitApplication()
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_isExitRequested)
            {
                return;
            }

            _isExitRequested = true;
            await _taskbarWidgetHost.FadeOutForExitAsync();
            Close();
        });
    }

    private async Task ShowPlayerPanelAsync(string? panel)
    {
        if (_isSettingsTransitioning)
        {
            return;
        }

        if (SettingsPageGrid.Visibility == Visibility.Visible)
        {
            _isSettingsTransitioning = true;
            SettingsPageGrid.IsHitTestVisible = false;

            try
            {
                await UiMotion.ExitAsync(SettingsPageGrid, new Vector2(0, 12), 160);
            }
            finally
            {
                SettingsPageGrid.Visibility = Visibility.Collapsed;
                UiMotion.Reset(SettingsPageGrid);
                SettingsPageGrid.IsHitTestVisible = true;
                _isSettingsTransitioning = false;
            }

            _ = UiMotion.EnterAsync(PlayerPageGrid, new Vector2(0, -12), 320);
        }

        PlayerBackdropLayer.Visibility = Visibility.Visible;
        PlayerPageGrid.Visibility = Visibility.Visible;
        if (panel is not null)
        {
            ShowPanel(panel);
        }
    }

    private void ShowPanel(string panel)
    {
        var showLyrics = string.Equals(panel, "Lyrics", StringComparison.OrdinalIgnoreCase);
        var target = showLyrics ? "Lyrics" : "Queue";
        var changed = _visiblePanel is not null && _visiblePanel != target;
        _visiblePanel = target;
        QueuePanel.Visibility = showLyrics ? Visibility.Collapsed : Visibility.Visible;
        LyricsPanel.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;
        // Both switcher buttons have the indicator's width, so the lyrics slot starts one width in.
        UiMotion.SlideTo(
            PanelSwitcherIndicator,
            showLyrics ? (float)PanelSwitcherIndicator.Width : 0,
            changed);
        if (changed)
        {
            _ = UiMotion.EnterAsync(showLyrics ? LyricsPanel : QueuePanel, new Vector2(0, 18), 360);
        }

        if (showLyrics)
        {
            // Visibility does not lay out synchronously, so wait until the panel has a
            // viewport before measuring the target line.
            DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                () =>
                {
                    UpdateLyricGutters();
                    ScrollToCurrentLyric(animate: false);
                });
        }
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(() => _ciderService.TogglePlayPauseAsync(
            _appToken,
            _lifetimeCancellation.Token));

    private async void PreviousButton_Click(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(() => _ciderService.PlayPreviousAsync(
            _appToken,
            _lifetimeCancellation.Token));

    private async void NextButton_Click(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(() => _ciderService.PlayNextAsync(
            _appToken,
            _lifetimeCancellation.Token));

    private async void ShuffleButton_Click(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(() => _ciderService.ToggleShuffleAsync(
            _appToken,
            _lifetimeCancellation.Token));

    private async void RepeatButton_Click(object sender, RoutedEventArgs e) =>
        await RunPlaybackCommandAsync(() => _ciderService.ToggleRepeatAsync(
            _appToken,
            _lifetimeCancellation.Token));

    private async Task RunPlaybackCommandAsync(Func<Task<bool>> command)
    {
        if (!await command())
        {
            ReportCommandRejected();
            return;
        }

        // A track change is detected and re-resolved by the refresh itself; forcing details
        // here would re-fetch the current lyrics on every play/pause or shuffle toggle.
        await RefreshAsync(refreshQueue: true);
    }

    private void ReportCommandRejected(string? message = null) =>
        _ = ShowCommandFeedbackAsync(message ?? AppText.Get(
            "Cider 未接受播放指令",
            "Cider did not accept the playback command"));

    private async Task ShowCommandFeedbackAsync(string message)
    {
        var version = ++_commandFeedbackVersion;
        CommandFeedbackText.Text = message;
        CommandFeedbackBorder.Visibility = Visibility.Visible;
        await UiMotion.EnterAsync(CommandFeedbackBorder, new Vector2(0, 8), 240);
        await Task.Delay(CommandFeedbackMilliseconds);
        if (version != _commandFeedbackVersion)
        {
            return;
        }

        await UiMotion.ExitAsync(CommandFeedbackBorder, new Vector2(0, 8));
        if (version == _commandFeedbackVersion)
        {
            CommandFeedbackBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void TaskbarWidgetHost_CommandRequested(TaskbarPlaybackCommand command)
    {
        DispatcherQueue.TryEnqueue(async () => await RunTaskbarPlaybackCommandAsync(command));
    }

    private void TaskbarWidgetHost_OpenCiderRequested() => DispatcherQueue.TryEnqueue(OpenCider);

    /// <summary>
    /// Opens Cider through its own protocol. A running Cider restores its window from the
    /// background, minimized or in the tray; the bare address does not affect playback.
    /// </summary>
    private void OpenCider()
    {
        try
        {
            Process.Start(new ProcessStartInfo("cider://") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            ReportCommandRejected(AppText.Get("无法打开 Cider", "Could not open Cider"));
        }
    }

    private async Task RunTaskbarPlaybackCommandAsync(TaskbarPlaybackCommand command)
    {
        if (_isRunningTaskbarCommand)
        {
            return;
        }

        _isRunningTaskbarCommand = true;
        try
        {
            await RunPlaybackCommandAsync(command switch
            {
                TaskbarPlaybackCommand.Previous => () => _ciderService.PlayPreviousAsync(
                    _appToken,
                    _lifetimeCancellation.Token),
                TaskbarPlaybackCommand.TogglePlayPause => () => _ciderService.TogglePlayPauseAsync(
                    _appToken,
                    _lifetimeCancellation.Token),
                TaskbarPlaybackCommand.Next => () => _ciderService.PlayNextAsync(
                    _appToken,
                    _lifetimeCancellation.Token),
                _ => throw new ArgumentOutOfRangeException(nameof(command), command, null)
            });
        }
        finally
        {
            _isRunningTaskbarCommand = false;
        }
    }

    private void QueueListView_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        // Without a name the row is announced as the item's type name.
        AutomationProperties.SetName(
            args.ItemContainer,
            args.Item is QueueItemInfo item ? item.AccessibleName : string.Empty);
    }

    private async void QueueListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueItemInfo item)
        {
            await SwitchToQueueItemAsync(item);
        }
    }

    private async void QueueItemPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is QueueItemInfo item)
        {
            await SwitchToQueueItemAsync(item);
        }
    }

    private void QueueItemCopy_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not QueueItemInfo item)
        {
            return;
        }

        var package = new DataPackage();
        package.SetText($"{item.Name} - {item.ArtistName}");
        Clipboard.SetContent(package);
    }

    private void QueueRow_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        SetQueueRowHover(sender, true);

    private void QueueRow_PointerExited(object sender, PointerRoutedEventArgs e) =>
        SetQueueRowHover(sender, false);

    /// <summary>
    /// Shows the play overlay and the more button only on the hovered row, so the list
    /// stays quiet while still exposing per-row actions.
    /// </summary>
    private static void SetQueueRowHover(object sender, bool isHovered)
    {
        if (sender is not FrameworkElement row)
        {
            return;
        }

        if (row.FindName("QueueRowPlayOverlay") is UIElement overlay)
        {
            overlay.Opacity = isHovered ? 1 : 0;
        }

        if (row.FindName("QueueRowMoreButton") is Button moreButton
            && moreButton.FocusState == FocusState.Unfocused)
        {
            moreButton.Opacity = isHovered ? 1 : 0;
        }
    }

    private void QueueRowMoreButton_GotFocus(object sender, RoutedEventArgs e) =>
        ((UIElement)sender).Opacity = 1;

    private void QueueRowMoreButton_LostFocus(object sender, RoutedEventArgs e) =>
        ((UIElement)sender).Opacity = 0;

    private async Task SwitchToQueueItemAsync(QueueItemInfo item)
    {
        if (_switchingQueueItem is not null)
        {
            return;
        }

        _switchingQueueItem = item;
        item.IsSwitching = true;
        try
        {
            if (!await _ciderService.ChangeQueueIndexAsync(item.Index, _appToken, _lifetimeCancellation.Token))
            {
                ReportCommandRejected();
                return;
            }

            // Poll faster than the one-second tick so the row stops spinning as soon as
            // Cider reports the clicked track; a track change also refreshes the queue.
            var expectedTrackKey = TrackIdentity.For(item);
            var startedAt = Stopwatch.GetTimestamp();
            while (!string.Equals(_currentTrackKey, expectedTrackKey, StringComparison.Ordinal))
            {
                if (Stopwatch.GetElapsedTime(startedAt) >= QueueSwitchTimeout)
                {
                    await RefreshAsync(refreshQueue: true);
                    break;
                }

                await RefreshAsync();
                await Task.Delay(QueueSwitchPollInterval, _lifetimeCancellation.Token);
            }
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            // The window is closing.
        }
        finally
        {
            item.IsSwitching = false;
            _switchingQueueItem = null;
        }
    }

    private async void BackToPlayerButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowPlayerPanelAsync(null);
    }

    private async void ConfigureConnectionButton_Click(object sender, RoutedEventArgs e) =>
        await ShowConnectionDialogAsync();

    private async void ConnectionActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_connectionStatus.State == CiderConnectionState.Unauthorized)
        {
            await ShowConnectionDialogAsync();
            return;
        }

        ConnectionActionButton.IsEnabled = false;
        try
        {
            await RefreshAsync(forceDetails: true);
        }
        finally
        {
            ConnectionActionButton.IsEnabled = true;
        }
    }

    private async Task ShowConnectionDialogAsync()
    {
        if (!BeginSettingsAction())
        {
            return;
        }

        try
        {
            ApiBaseUrlTextBox.Text = _settings.ApiBaseUrl;
            TokenPasswordBox.Password = _appToken ?? string.Empty;
            ConnectionTestInfoBar.IsOpen = false;
            ConnectionDialog.XamlRoot = RootGrid.XamlRoot;
            ConnectionDialog.RequestedTheme = RootGrid.ActualTheme;
            await ConnectionDialog.ShowAsync();
        }
        finally
        {
            TokenPasswordBox.Password = string.Empty;
            EndSettingsAction();
        }
    }

    private async void ConnectionDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        SetConnectionDialogBusy(true);
        try
        {
            await TestConnectionAsync();
        }
        finally
        {
            SetConnectionDialogBusy(false);
            deferral.Complete();
        }
    }

    private async void ConnectionDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        SetConnectionDialogBusy(true);
        try
        {
            if (SaveConnectionSettings())
            {
                await RefreshAsync(forceDetails: true);
                args.Cancel = false;
            }
        }
        finally
        {
            SetConnectionDialogBusy(false);
            deferral.Complete();
        }
    }

    private void ConnectionDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = _isRunningConnectionAction;
    }

    private void SetConnectionDialogBusy(bool isBusy)
    {
        _isRunningConnectionAction = isBusy;
        ConnectionDialog.IsPrimaryButtonEnabled = !isBusy;
        ConnectionDialog.IsSecondaryButtonEnabled = !isBusy;
        ApiBaseUrlTextBox.IsEnabled = !isBusy;
        TokenPasswordBox.IsEnabled = !isBusy;
    }

    private void OnboardingTokenPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitialized && !_isRunningOnboardingAction)
        {
            InvalidateOnboardingValidation();
        }
    }

    private void OnboardingApiBaseUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitialized && !_isRunningOnboardingAction)
        {
            InvalidateOnboardingValidation();
        }
    }

    private async void ValidateOnboardingButton_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginOnboardingAction())
        {
            return;
        }

        try
        {
            var apiBaseUrl = OnboardingApiBaseUrlTextBox.Text.Trim();
            if (!Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https"))
            {
                ShowOnboardingStatus(
                    InfoBarSeverity.Error,
                    AppText.Get("API 地址无效", "Invalid API address"),
                    AppText.Get("请输入有效的 HTTP 或 HTTPS 地址。", "Enter a valid HTTP or HTTPS address."));
                return;
            }

            var token = NormalizeToken(OnboardingTokenPasswordBox.Password);
            if (token is null)
            {
                ShowOnboardingStatus(
                    InfoBarSeverity.Warning,
                    AppText.Get("需要 App Token", "App Token required"),
                    AppText.Get("请先粘贴从 Cider 复制的 Token。", "Paste the token copied from Cider first."));
                return;
            }

            ShowOnboardingStatus(
                InfoBarSeverity.Informational,
                AppText.Get("正在验证连接", "Verifying connection"),
                AppText.Get("请保持 Cider 运行。", "Keep Cider running."));

            using var service = new CiderService(apiBaseUrl);
            var result = await service.GetNowPlayingAsync(token, _lifetimeCancellation.Token);
            if (result.State != CiderConnectionState.Connected)
            {
                ShowOnboardingStatus(
                    InfoBarSeverity.Error,
                    AppText.Get("无法连接 Cider", "Could not connect to Cider"),
                    result.Message);
                return;
            }

            _validatedOnboardingApiBaseUrl = apiBaseUrl;
            _validatedOnboardingToken = token;
            ValidateOnboardingButton.Visibility = Visibility.Collapsed;
            ConfirmOnboardingButton.Visibility = Visibility.Visible;
            ShowOnboardingStatus(
                InfoBarSeverity.Success,
                AppText.Get("连接成功", "Connection successful"),
                AppText.Get(
                    "已成功连接到 Cider。确认后将保存 Token 并进入 Lyrider。",
                    "Connected to Cider. Confirm to save the token and continue to Lyrider."));
        }
        finally
        {
            EndOnboardingAction();
        }
    }

    private async void ConfirmOnboardingButton_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginOnboardingAction())
        {
            return;
        }

        try
        {
            var apiBaseUrl = _validatedOnboardingApiBaseUrl;
            var token = _validatedOnboardingToken;
            if (apiBaseUrl is null || token is null)
            {
                InvalidateOnboardingValidation();
                return;
            }

            if (!_tokenStore.TrySave(token))
            {
                ShowOnboardingStatus(
                    InfoBarSeverity.Error,
                    AppText.Get("无法保存 Token", "Could not save the token"),
                    AppText.Get(
                        "Windows 无法加密并保存这个 Token，请重试。",
                        "Windows could not encrypt and save this token. Try again."));
                return;
            }

            var previousApiBaseUrl = _settings.ApiBaseUrl;
            _settings.ApiBaseUrl = apiBaseUrl;
            _settings.HasCompletedOnboarding = true;
            if (!_settingsStore.TrySave(_settings))
            {
                _tokenStore.TrySave(_appToken);
                _settings.ApiBaseUrl = previousApiBaseUrl;
                _settings.HasCompletedOnboarding = false;
                ShowOnboardingStatus(
                    InfoBarSeverity.Error,
                    AppText.Get("无法保存设置", "Could not save settings"),
                    AppText.Get("应用设置未能写入本机，请重试。", "The app settings could not be saved. Try again."));
                return;
            }

            _ciderService.TryUpdateBaseAddress(apiBaseUrl);
            _appToken = token;
            _playbackSocket.Reconnect();
            LoadSettingsControls();
            await FinishOnboardingAsync();
        }
        finally
        {
            EndOnboardingAction();
        }
    }

    private async void SkipOnboardingButton_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginOnboardingAction())
        {
            return;
        }

        try
        {
            _settings.HasCompletedOnboarding = true;
            if (!_settingsStore.TrySave(_settings))
            {
                _settings.HasCompletedOnboarding = false;
                ShowOnboardingStatus(
                    InfoBarSeverity.Error,
                    AppText.Get("无法保存设置", "Could not save settings"),
                    AppText.Get("无法记录引导状态，请重试。", "The setup status could not be saved. Try again."));
                return;
            }

            await FinishOnboardingAsync();
        }
        finally
        {
            EndOnboardingAction();
        }
    }

    private bool BeginOnboardingAction()
    {
        if (_isRunningOnboardingAction)
        {
            return false;
        }

        _isRunningOnboardingAction = true;
        ValidateOnboardingButton.IsEnabled = false;
        ConfirmOnboardingButton.IsEnabled = false;
        SkipOnboardingButton.IsEnabled = false;
        return true;
    }

    private void EndOnboardingAction()
    {
        _isRunningOnboardingAction = false;
        ValidateOnboardingButton.IsEnabled =
            !string.IsNullOrWhiteSpace(OnboardingTokenPasswordBox.Password);
        ConfirmOnboardingButton.IsEnabled =
            _validatedOnboardingApiBaseUrl is not null && _validatedOnboardingToken is not null;
        SkipOnboardingButton.IsEnabled = true;
    }

    private void InvalidateOnboardingValidation()
    {
        _validatedOnboardingApiBaseUrl = null;
        _validatedOnboardingToken = null;
        ConfirmOnboardingButton.Visibility = Visibility.Collapsed;
        ValidateOnboardingButton.Visibility = Visibility.Visible;
        ValidateOnboardingButton.IsEnabled =
            !string.IsNullOrWhiteSpace(OnboardingTokenPasswordBox.Password);
        OnboardingStatusInfoBar.IsOpen = false;
    }

    private void ShowOnboardingStatus(
        InfoBarSeverity severity,
        string title,
        string message)
    {
        OnboardingStatusInfoBar.Severity = severity;
        OnboardingStatusInfoBar.Title = title;
        OnboardingStatusInfoBar.Message = message;
        OnboardingStatusInfoBar.IsOpen = true;
    }

    private async Task FinishOnboardingAsync()
    {
        OnboardingStatusInfoBar.IsOpen = false;
        OnboardingPageGrid.IsHitTestVisible = false;
        await UiMotion.ExitAsync(OnboardingPageGrid, new Vector2(0, -16), 220);
        OnboardingPageGrid.Visibility = Visibility.Collapsed;
        UiMotion.Reset(OnboardingPageGrid);
        OnboardingPageGrid.IsHitTestVisible = true;
        _ = UiMotion.EnterAsync(PlayerPageGrid, new Vector2(0, 16), 360);
        await RefreshAsync(forceDetails: true);
        _refreshTimer.Start();
    }

    private void PlaybackProgressSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (PlaybackProgressSlider.Maximum <= 1)
        {
            return;
        }

        _isDraggingPlaybackProgress = true;
        CancelPlaybackSeekDebounce();
    }

    private async void PlaybackProgressSlider_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        await CompletePlaybackProgressDragAsync();

    private async void PlaybackProgressSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        await CompletePlaybackProgressDragAsync();

    private async Task CompletePlaybackProgressDragAsync()
    {
        if (!_isDraggingPlaybackProgress)
        {
            return;
        }

        _isDraggingPlaybackProgress = false;
        await SeekPlaybackAsync(PlaybackProgressSlider.Value);
    }

    private async void PlaybackProgressSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingPlaybackProgress)
        {
            return;
        }

        UpdatePlaybackTimeText(e.NewValue, PlaybackProgressSlider.Maximum);
        if (!_isInitialized || _isDraggingPlaybackProgress)
        {
            return;
        }

        CancelPlaybackSeekDebounce();
        _playbackSeekDebounceCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetimeCancellation.Token);
        var cancellationToken = _playbackSeekDebounceCancellation.Token;
        try
        {
            await Task.Delay(250, cancellationToken);
            await SeekPlaybackAsync(e.NewValue, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // A newer keyboard adjustment or pointer drag superseded this request.
        }
    }

    private async Task SeekPlaybackAsync(
        double position,
        CancellationToken cancellationToken = default)
    {
        var target = Math.Clamp(position, 0, PlaybackProgressSlider.Maximum);
        _optimisticPlaybackPosition = target;
        _optimisticPlaybackDeadline = DateTimeOffset.Now.AddSeconds(OptimisticSeekSeconds);
        UpdatePlaybackTimeText(target, PlaybackProgressSlider.Maximum);

        var token = cancellationToken.CanBeCanceled
            ? cancellationToken
            : _lifetimeCancellation.Token;
        try
        {
            if (!await _ciderService.SeekAsync(target, _appToken, token))
            {
                if (_optimisticPlaybackPosition == target)
                {
                    _optimisticPlaybackPosition = null;
                }

                ReportCommandRejected(AppText.Get("Cider 未接受跳转指令", "Cider did not accept the seek command"));
            }

            await RefreshAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (_optimisticPlaybackPosition == target)
            {
                _optimisticPlaybackPosition = null;
            }
        }
    }

    private double ResolveDisplayedPlaybackPosition(double serverPosition, double duration)
    {
        if (_isDraggingPlaybackProgress)
        {
            return Math.Clamp(PlaybackProgressSlider.Value, 0, duration);
        }

        if (_optimisticPlaybackPosition is not double target)
        {
            return serverPosition;
        }

        if (Math.Abs(serverPosition - target) <= OptimisticSeekToleranceSeconds ||
            DateTimeOffset.Now > _optimisticPlaybackDeadline)
        {
            _optimisticPlaybackPosition = null;
            return serverPosition;
        }

        return Math.Clamp(target, 0, duration);
    }

    private void SetPlaybackProgress(double position, double duration)
    {
        _isUpdatingPlaybackProgress = true;
        PlaybackProgressSlider.Maximum = Math.Max(1, duration);
        PlaybackProgressSlider.Value = Math.Clamp(position, 0, PlaybackProgressSlider.Maximum);
        _isUpdatingPlaybackProgress = false;
        UpdatePlaybackTimeText(position, duration);
    }

    private void UpdatePlaybackTimeText(double position, double duration)
    {
        var current = Math.Clamp(position, 0, Math.Max(0, duration));
        CurrentTimeText.Text = FormatTime(current);
        RemainingTimeText.Text = $"−{FormatTime(Math.Max(0, duration - current))}";
    }

    private void CancelPlaybackSeekDebounce()
    {
        _playbackSeekDebounceCancellation?.Cancel();
        _playbackSeekDebounceCancellation?.Dispose();
        _playbackSeekDebounceCancellation = null;
    }

    private void ClearOptimisticPlaybackPosition()
    {
        _isDraggingPlaybackProgress = false;
        _optimisticPlaybackPosition = null;
        CancelPlaybackSeekDebounce();
    }

    private async Task TestConnectionAsync()
    {
        if (!Uri.TryCreate(ApiBaseUrlTextBox.Text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            ShowConnectionTestResult(
                InfoBarSeverity.Error,
                AppText.Get("连接测试", "Connection test"),
                AppText.Get("API 地址必须是有效的 HTTP 或 HTTPS 地址", "The API address must be a valid HTTP or HTTPS address"));
            return;
        }

        ConnectionTestInfoBar.IsOpen = false;
        ConnectionDialog.SecondaryButtonText = AppText.Get("正在测试…", "Testing…");
        try
        {
            using var service = new CiderService(ApiBaseUrlTextBox.Text);
            var result = await service.GetNowPlayingAsync(
                NormalizeToken(TokenPasswordBox.Password),
                _lifetimeCancellation.Token);
            ShowConnectionTestResult(
                result.State == CiderConnectionState.Connected ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                result.State == CiderConnectionState.Connected
                    ? AppText.Get("连接成功", "Connection successful")
                    : AppText.Get("连接失败", "Connection failed"),
                result.State == CiderConnectionState.Connected
                    ? AppText.Get("已成功连接到 Cider 本地 API。保存设置后生效。", "Connected to the local Cider API. Save settings to apply.")
                    : result.Message);
        }
        finally
        {
            ConnectionDialog.SecondaryButtonText = AppText.Get("测试连接", "Test Connection");
        }
    }

    private void ShowConnectionTestResult(InfoBarSeverity severity, string title, string message)
    {
        ConnectionTestInfoBar.Severity = severity;
        ConnectionTestInfoBar.Title = title;
        ConnectionTestInfoBar.Message = message;
        ConnectionTestInfoBar.IsOpen = true;
    }

    private bool SaveConnectionSettings()
    {
        var apiBaseUrl = ApiBaseUrlTextBox.Text.Trim();
        if (!Uri.TryCreate(apiBaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            ShowConnectionTestResult(
                InfoBarSeverity.Error,
                AppText.Get("无法保存连接", "Could not save connection"),
                AppText.Get("API 地址必须是有效的 HTTP 或 HTTPS 地址", "The API address must be a valid HTTP or HTTPS address"));
            return false;
        }

        var token = NormalizeToken(TokenPasswordBox.Password);
        if (!_tokenStore.TrySave(token))
        {
            ShowConnectionTestResult(
                InfoBarSeverity.Error,
                AppText.Get("无法保存连接", "Could not save connection"),
                AppText.Get("无法保存 Token", "Could not save the token"));
            return false;
        }

        var previousApiBaseUrl = _settings.ApiBaseUrl;
        _settings.ApiBaseUrl = apiBaseUrl;
        if (!_settingsStore.TrySave(_settings))
        {
            _tokenStore.TrySave(_appToken);
            _settings.ApiBaseUrl = previousApiBaseUrl;
            ShowConnectionTestResult(
                InfoBarSeverity.Error,
                AppText.Get("无法保存连接", "Could not save connection"),
                AppText.Get("无法保存应用设置", "Could not save the app settings"));
            return false;
        }

        _ciderService.TryUpdateBaseAddress(apiBaseUrl);
        _appToken = token;
        _playbackSocket.Reconnect();
        _connectionStatus.Reset();
        UpdateConnectionState();
        _nextTrackLyricsPreloader.Clear();
        _nextQueueItem = null;
        _artworkPresenter.PrepareNext(null);
        _taskbarWidgetHost.PrepareArtwork(null);
        return true;
    }

    private async void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginSettingsAction())
        {
            return;
        }

        try
        {
            await SaveSettingsAsync();
        }
        finally
        {
            EndSettingsAction();
        }
    }

    private async Task SaveSettingsAsync()
    {
        var previousSettings = _settings;
        _settings = _settings.Copy();
        var lyricsSource = LyricsService.ParseSource(SelectedTag(LyricsSourceComboBox, "Auto"));
        _settings.Theme = SelectedTag(ThemeComboBox, "System");
        var previousLanguage = _settings.Language;
        _settings.Language = SelectedTag(LanguageComboBox, "System");
        _settings.LyricFontSize = LyricFontSizeSlider.Value;
        _settings.ConvertTraditionalLyricsToSimplified = ChineseLyricsToggle.IsOn;
        _settings.LyricsSource = lyricsSource.ToString();
        _settings.ShowLyricsTranslation = LyricsTranslationToggle.IsOn;
        _settings.TaskbarWidgetEnabled = TaskbarWidgetToggle.IsOn;
        _settings.ShowLyricsInTaskbar = TaskbarLyricsToggle.IsOn;
        _settings.SelectedTaskbarMonitors = ReadTaskbarMonitorOptions();
        _settings.ExitWithCider = ExitWithCiderToggle.IsOn;
        _settings.SkipLeadingLyricCredits = LeadingLyricCreditsToggle.IsOn;
        _settings.StartSilently = SilentStartupToggle.IsOn;
        _settings.MinimizeToTrayOnClose = MinimizeToTrayToggle.IsOn;
        _settings.BackgroundStrength = BackgroundStrengthSlider.Value / 100;
        _settings.DesktopLyrics = ReadDesktopLyricsDraft();
        _settings.LyricsCacheDirectory = _lyricsCacheDirectoryDraft;

        if (!TryCreateDirectory(LyricsDiskCache.ResolveDirectoryPath(_settings.LyricsCacheDirectory)))
        {
            _settings = previousSettings;
            await ShowSettingsDialogAsync(
                AppText.Get("无法保存设置", "Could not save settings"),
                AppText.Get("无法在所选位置创建歌词缓存文件夹，请换一个位置。",
                    "Could not create the lyrics cache folder there. Choose another location."));
            return;
        }

        if (!_settingsStore.TrySave(_settings))
        {
            _settings = previousSettings;
            await ShowSettingsDialogAsync(
                AppText.Get("无法保存设置", "Could not save settings"),
                AppText.Get("无法保存应用设置", "Could not save the app settings"));
            return;
        }

        ApplySettings();
        UpdateLyricsCacheDirectoryText();
        _ = UpdateLyricsCacheSizeAsync();
        _nextTrackLyricsPreloader.Clear();
        _nextQueueItem = null;
        _artworkPresenter.PrepareNext(null);
        _taskbarWidgetHost.PrepareArtwork(null);
        var taskbarWidgetUnsupported = _settings.TaskbarWidgetEnabled && !_taskbarWidgetHost.IsSupported;
        await RefreshAsync(forceDetails: true);
        await ShowSettingsDialogAsync(
            AppText.Get("设置已保存", "Settings saved"),
            !string.Equals(previousLanguage, _settings.Language, StringComparison.Ordinal)
                ? AppText.Get(
                    "应用设置已更新；界面语言将在重启 Lyrider 后生效。",
                    "App settings updated. Restart Lyrider to apply the display language.")
                : taskbarWidgetUnsupported
                ? AppText.Get(
                    "应用设置已更新；任务栏播放状态仅支持 Windows 11。",
                    "App settings updated. Taskbar playback status is available only on Windows 11.")
                : AppText.Get("应用设置已更新。", "App settings updated."));
    }

    private bool BeginSettingsAction()
    {
        if (_isRunningSettingsAction)
        {
            return false;
        }

        _isRunningSettingsAction = true;
        SaveSettingsButton.IsEnabled = false;
        ConfigureConnectionButton.IsEnabled = false;
        return true;
    }

    private void EndSettingsAction()
    {
        _isRunningSettingsAction = false;
        SaveSettingsButton.IsEnabled = true;
        ConfigureConnectionButton.IsEnabled = true;
    }

    private void LoadSavedSecrets()
    {
        if (_tokenStore.TryLoad(out var savedToken))
        {
            _appToken = savedToken;
        }
        else
        {
            ShowConnectionStatusPill(
                AppText.Get("无法读取已保存的 Token", "Could not read the saved token"),
                (Brush)RootGrid.Resources["DisconnectedBrush"]);
        }

        if (_musixmatchKeyStore.TryLoad(out var savedKey))
        {
            _musixmatchApiKey = savedKey;
            MusixmatchApiKeyPasswordBox.Password = savedKey ?? string.Empty;
        }
    }

    /// <summary>
    /// The three value labels below only mirror their slider's position; the settings themselves
    /// are still applied by <see cref="SaveSettingsButton_Click"/>. They stay silent until the
    /// window is built because XAML raises ValueChanged while parsing.
    /// </summary>
    private void LyricFontSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isInitialized)
        {
            LyricFontSizeValueText.Text = FormatFontSize(e.NewValue);
        }
    }

    private void BackgroundStrengthSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isInitialized)
        {
            BackgroundStrengthValueText.Text = FormatPercent(e.NewValue);
        }
    }

    private void LoadSettingsControls()
    {
        SelectByTag(ThemeComboBox, _settings.Theme);
        SelectByTag(LanguageComboBox, _settings.Language);
        var lyricsSource = LyricsService.ParseSource(_settings.LyricsSource);
        SelectByTag(LyricsSourceComboBox, lyricsSource.ToString());
        LyricFontSizeSlider.Value = _settings.LyricFontSize;
        ChineseLyricsToggle.IsOn = _settings.ConvertTraditionalLyricsToSimplified;
        LyricsTranslationToggle.IsOn = _settings.ShowLyricsTranslation;
        MusixmatchApiKeyPasswordBox.Password = _musixmatchApiKey ?? string.Empty;
        TaskbarWidgetToggle.IsOn = _settings.TaskbarWidgetEnabled;
        TaskbarLyricsToggle.IsOn = _settings.ShowLyricsInTaskbar;
        LoadTaskbarMonitorOptions();
        ExitWithCiderToggle.IsOn = _settings.ExitWithCider;
        LeadingLyricCreditsToggle.IsOn = _settings.SkipLeadingLyricCredits;
        SilentStartupToggle.IsOn = _settings.StartSilently;
        MinimizeToTrayToggle.IsOn = _settings.MinimizeToTrayOnClose;
        LoadDesktopLyricsControls();
        BackgroundStrengthSlider.Value = _settings.BackgroundStrength * 100;
        LyricFontSizeValueText.Text = FormatFontSize(LyricFontSizeSlider.Value);
        BackgroundStrengthValueText.Text = FormatPercent(BackgroundStrengthSlider.Value);
        _lyricsCacheDirectoryDraft = _settings.LyricsCacheDirectory;
        UpdateLyricsCacheDirectoryText();
        _ = UpdateLyricsCacheSizeAsync();
        UpdateAppUpdateStatus();
        ConnectionTestInfoBar.IsOpen = false;
    }

    private void UpdateLyricsCacheDirectoryText()
    {
        var path = LyricsDiskCache.ResolveDirectoryPath(_lyricsCacheDirectoryDraft);
        LyricsCacheDirectoryText.Text = string.Equals(
            _lyricsCacheDirectoryDraft, _settings.LyricsCacheDirectory, StringComparison.OrdinalIgnoreCase)
            ? path
            : AppText.Format("{0}（保存设置后生效）", "{0} (applies after saving)", path);
        LyricsCacheDefaultButton.IsEnabled = _lyricsCacheDirectoryDraft is not null;
    }

    private async Task UpdateLyricsCacheSizeAsync()
    {
        var directory = LyricsDiskCache.ResolveDirectoryPath(_settings.LyricsCacheDirectory);
        var bytes = await new LyricsDiskCache(directory).GetSizeAsync() +
            await new ArtworkCache(Path.Combine(directory, ArtworkCache.DirectoryName)).GetSizeAsync();
        var size = bytes < 1024 * 1024
            ? $"{bytes / 1024.0:0.#} KB"
            : $"{bytes / 1024.0 / 1024.0:0.#} MB";
        LyricsCacheSizeText.Text = AppText.Format("已占用 {0}", "Using {0}", size);
    }

    private async void LyricsCacheBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        string? path;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(_appWindow.Id);
            path = (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception)
        {
            await ShowSettingsDialogAsync(
                AppText.Get("无法选择文件夹", "Could not choose a folder"),
                AppText.Get("无法打开文件夹选择器。", "The folder picker could not be opened."));
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        _lyricsCacheDirectoryDraft = string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            LyricsDiskCache.DefaultDirectoryPath,
            StringComparison.OrdinalIgnoreCase)
            ? null
            : path;
        UpdateLyricsCacheDirectoryText();
    }

    private void LyricsCacheDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        _lyricsCacheDirectoryDraft = null;
        UpdateLyricsCacheDirectoryText();
    }

    private async void LyricsCacheClearButton_Click(object sender, RoutedEventArgs e)
    {
        LyricsCacheClearButton.IsEnabled = false;
        try
        {
            var failed = await _lyricsService.ClearCacheAsync() + await _artworkCache.ClearAsync();
            await UpdateLyricsCacheSizeAsync();
            if (failed > 0)
            {
                await ShowSettingsDialogAsync(
                    AppText.Get("部分缓存未能清除", "Some cache files were not cleared"),
                    AppText.Format(
                        "有 {0} 个缓存文件正在使用或没有删除权限。",
                        "{0} cache files are in use or could not be deleted.",
                        failed));
            }
        }
        finally
        {
            LyricsCacheClearButton.IsEnabled = true;
        }
    }

    private static bool TryCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task ShowSettingsDialogAsync(string title, object content)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            CloseButtonText = AppText.Get("确定", "OK"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private void ApplySettings()
    {
        ApplyDesktopLyricsSettings();
        var cacheDirectory = LyricsDiskCache.ResolveDirectoryPath(_settings.LyricsCacheDirectory);
        _lyricsService.DiskCache = new LyricsDiskCache(cacheDirectory);
        _artworkCache.DirectoryPath = Path.Combine(cacheDirectory, ArtworkCache.DirectoryName);
        _ = _artworkCache.TrimAsync();
        RootGrid.RequestedTheme = _settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        ApplyTitleBarTheme();
        _trayIconHost.SetLightTheme(RootGrid.ActualTheme == ElementTheme.Light);
        ApplyBackdrop();
        UpdateResponsiveLayout();
        _taskbarWidgetHost.SetMonitors(_settings.SelectedTaskbarMonitors);
        ApplyExitWithCider();
        if (_settings.TaskbarWidgetEnabled && _taskbarWidgetHost.IsSupported)
        {
            _taskbarWidgetHost.Start();
        }
        else
        {
            _taskbarWidgetHost.Stop();
        }

        if (RenderLyrics())
        {
            RefreshLyricPlayback(forceScroll: true);
        }
        UpdatePlaybackSurfaces(_latestTrack, _latestPlaybackStatus);
    }

    private void ApplyExitWithCider()
    {
        if (!_settings.ExitWithCider)
        {
            _ciderExitTimer.Stop();
            return;
        }

        if (!_ciderExitTimer.IsEnabled)
        {
            // Arm afresh so a Cider that quit while the option was off does not end Lyrider now.
            _ciderExitWatcher.Reset();
            _ciderExitTimer.Start();
        }
    }

    private void CiderExitTimer_Tick(object? sender, object e)
    {
        if (_ciderExitWatcher.Poll())
        {
            _ciderExitTimer.Stop();
            ExitApplication();
        }
    }

    private void ApplyDesktopLyricsSettings()
    {
        _desktopLyricsHost.ApplyOptions(_settings.DesktopLyrics);
        _trayIconHost.SetDesktopLyricsState(_settings.DesktopLyrics.Enabled, _settings.DesktopLyrics.Locked);
    }

    private void DesktopLyrics_CommandRequested(DesktopLyricsCommand command) =>
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (_lifetimeCancellation.IsCancellationRequested) return;
            if (command is DesktopLyricsCommand.Previous or DesktopLyricsCommand.TogglePlayPause or DesktopLyricsCommand.Next)
            {
                await RunTaskbarPlaybackCommandAsync(command switch
                {
                    DesktopLyricsCommand.Previous => TaskbarPlaybackCommand.Previous,
                    DesktopLyricsCommand.Next => TaskbarPlaybackCommand.Next,
                    _ => TaskbarPlaybackCommand.TogglePlayPause
                });
                return;
            }
            if (command == DesktopLyricsCommand.OpenSettings)
            {
                _appWindow.Show(true);
                Activate();
                SelectSettingsSection(DesktopLyricsSettingsSection);
                await ShowSettingsPageAsync();
                return;
            }

            var previous = _settings.DesktopLyrics;
            var updated = previous.ApplyCommand(command);
            await SaveDesktopLyricsOptionsAsync(updated);
        });

    private void DesktopLyrics_PositionChanged(DesktopLyricsPosition position) =>
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (!_lifetimeCancellation.IsCancellationRequested)
            {
                await SaveDesktopLyricsOptionsAsync(_settings.DesktopLyrics with { Position = position });
            }
        });

    private void DesktopLyrics_Failed() => DispatcherQueue.TryEnqueue(async () =>
    {
        if (_lifetimeCancellation.IsCancellationRequested) return;
        _appWindow.Show(true);
        Activate();
        await ShowSettingsDialogAsync(AppText.Get("桌面歌词无法显示", "Could not show desktop lyrics"),
            AppText.Get("请关闭桌面歌词后重新开启。", "Turn desktop lyrics off and then on again."));
    });

    private async Task SaveDesktopLyricsOptionsAsync(DesktopLyricsOptions options)
    {
        var previous = _settings.DesktopLyrics;
        var previousLyricsOptions = CurrentLyricsOptions();
        _settings.DesktopLyrics = options.Normalize();
        if (!_settingsStore.TrySave(_settings))
        {
            _settings.DesktopLyrics = previous;
            ApplyDesktopLyricsSettings();
            _appWindow.Show(true);
            Activate();
            await ShowSettingsDialogAsync(AppText.Get("无法保存设置", "Could not save settings"),
                AppText.Get("桌面歌词设置未能保存，已恢复原状态。", "Desktop lyric settings could not be saved. The previous state was restored."));
            return;
        }

        ApplyDesktopLyricsSettings();
        SyncDesktopLyricsQuickSettings(previous);
        UpdatePlaybackSurfaces(_latestTrack, _latestPlaybackStatus);
        if (!Equals(previousLyricsOptions, CurrentLyricsOptions()))
        {
            _nextTrackLyricsPreloader.Clear();
            PrepareNextLyrics();
            if (_latestTrack is { } track) _ = RefreshTrackDetailsAsync(track);
        }
    }

    private static string ColorHex(Windows.UI.Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private async void DesktopLyricsResetButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveDesktopLyricsOptionsAsync(_settings.DesktopLyrics with { Position = null });
        RefreshDesktopLyricsPreview();
    }

    private string DisplayLyricText(string text) =>
        _settings.ConvertTraditionalLyricsToSimplified
            ? ChineseTextConverter.ToSimplified(text)
            : text;

    private static string DisplayTranslationText(string text) =>
        ChineseTextConverter.ToSimplified(text);

    /// <summary>每次打开设置时重新列出带任务栏的显示器，接入或拔出屏幕后无需重启。</summary>
    private void LoadTaskbarMonitorOptions()
    {
        TaskbarMonitorsPanel.Children.Clear();
        var available = TaskbarMonitors.GetAvailable();
        var selected = _settings.SelectedTaskbarMonitors;
        var primary = available.FirstOrDefault(monitor => monitor.IsPrimary);
        AddTaskbarMonitorOption(
            TaskbarHostSelection.PrimaryMonitor,
            primary is null
                ? AppText.Get("主屏幕", "Primary display")
                : AppText.Format("主屏幕（{0} × {1}）", "Primary display ({0} × {1})", primary.Width, primary.Height),
            TaskbarHostSelection.Contains(selected, TaskbarHostSelection.PrimaryMonitor) ||
                TaskbarHostSelection.Contains(selected, primary?.DeviceName));
        foreach (var monitor in available.Where(monitor => !monitor.IsPrimary))
        {
            AddTaskbarMonitorOption(
                monitor.DeviceName,
                AppText.Format("显示器 {0}（{1} × {2}）", "Display {0} ({1} × {2})",
                    monitor.DisplayNumber?.ToString() ?? monitor.DeviceName, monitor.Width, monitor.Height),
                TaskbarHostSelection.Contains(selected, monitor.DeviceName));
        }

        // 已勾选但当前不可用的屏幕也列出来，避免打开设置再保存就丢掉这个选择。
        foreach (var deviceName in selected.Where(name =>
            !string.Equals(name, TaskbarHostSelection.PrimaryMonitor, StringComparison.OrdinalIgnoreCase) &&
            !available.Any(monitor => string.Equals(monitor.DeviceName, name, StringComparison.OrdinalIgnoreCase))))
        {
            var number = new TaskbarMonitor(deviceName, false, 0, 0).DisplayNumber?.ToString() ?? deviceName;
            AddTaskbarMonitorOption(
                deviceName,
                AppText.Format("显示器 {0}（当前不可用）", "Display {0} (unavailable)", number),
                isSelected: true);
        }
    }

    private void AddTaskbarMonitorOption(string tag, string label, bool isSelected)
    {
        var option = new CheckBox
        {
            Tag = tag,
            Content = label,
            IsChecked = isSelected,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        option.Click += TaskbarMonitorOption_Click;
        TaskbarMonitorsPanel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Style = (Style)RootGrid.Resources["SettingsDividerStyle"]
        });
        TaskbarMonitorsPanel.Children.Add(new Grid
        {
            Style = (Style)RootGrid.Resources["SettingsGroupRowStyle"],
            Children = { option }
        });
    }

    /// <summary>至少保留一个屏幕；完全不显示由「任务栏播放状态」开关控制。</summary>
    private void TaskbarMonitorOption_Click(object sender, RoutedEventArgs e)
    {
        if (ReadTaskbarMonitorOptions().Length == 0)
        {
            ((CheckBox)sender).IsChecked = true;
        }
    }

    private string[] ReadTaskbarMonitorOptions() =>
        TaskbarMonitorsPanel.Children.OfType<Grid>()
            .Select(row => (CheckBox)row.Children[0])
            .Where(option => option.IsChecked == true)
            .Select(option => (string)option.Tag)
            .ToArray();

    private static void SelectByTag(ComboBox comboBox, string tag)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }

        comboBox.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox comboBox, string fallback) =>
        (comboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

    private static string? NormalizeToken(string? token) =>
        string.IsNullOrWhiteSpace(token) ? null : token.Trim();

    private static string? NormalizeArtworkUrl(string? url, int size = 800) =>
        url?
            .Replace("{w}", size.ToString(), StringComparison.Ordinal)
            .Replace("{h}", size.ToString(), StringComparison.Ordinal)
            .Replace("{f}", "jpg", StringComparison.Ordinal);

    private static string FormatPercent(double percentage) =>
        $"{Math.Round(percentage, MidpointRounding.AwayFromZero)}%";

    private static string FormatFontSize(double size) => $"{size:0} px";

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    private static string ValueOrFallback(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _appWindow.Closing -= AppWindow_Closing;
        RootGrid.ActualThemeChanged -= RootGrid_ActualThemeChanged;
        if (RootGrid.XamlRoot is { } xamlRoot)
        {
            xamlRoot.Changed -= XamlRoot_Changed;
        }
        _refreshTimer.Stop();
        _lyricTimer.Stop();
        _ciderExitTimer.Stop();
        _ciderExitTimer.Tick -= CiderExitTimer_Tick;
        CancelPlaybackSeekDebounce();
        _lyricsRefreshCancellation?.Cancel();
        _lifetimeCancellation.Cancel();
        _playbackSocket.TimeChanged -= PlaybackSocket_TimeChanged;
        _playbackSocket.Dispose();
        _taskbarWidgetHost.CommandRequested -= TaskbarWidgetHost_CommandRequested;
        _taskbarWidgetHost.OpenCiderRequested -= TaskbarWidgetHost_OpenCiderRequested;
        _taskbarWidgetHost.Dispose();
        _desktopLyricsHost.CommandRequested -= DesktopLyrics_CommandRequested;
        _desktopLyricsHost.PositionChanged -= DesktopLyrics_PositionChanged;
        _desktopLyricsHost.Failed -= DesktopLyrics_Failed;
        _trayIconHost.DesktopLyricsCommandRequested -= DesktopLyrics_CommandRequested;
        _desktopLyricsHost.Dispose();
        _nextTrackLyricsPreloader.Dispose();
        _artworkPresenter.Dispose();
        _trayIconHost.Dispose();
        _lifetimeCancellation.Dispose();
        _lyricsService.Dispose();
        _ciderService.Dispose();
        _updateService?.Dispose();
    }
}
