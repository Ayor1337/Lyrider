using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;

namespace Lyrider.TaskbarWidget;

public partial class TaskbarWidgetWindow : Window
{
    private const double LogicalWidth = 216;
    private const double RightAnchorGap = 24;
    private const double MarqueeSpeed = 30;
    private const double MarqueeGap = 24;
    private static readonly TimeSpan MarqueeStartDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MarqueeEdgeFadeDuration = TimeSpan.FromMilliseconds(200);
    private const double MarqueeEdgeFadeWidth = 12;
    private const double PausedContentOpacity = 0.55;
    private const double LyricTransitionOffset = 12;
    private static readonly TimeSpan LyricTransitionDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(260);
    private const string TaskbarAlignmentRegistryPath =
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const int WmGetObject = 0x003D;
    private const int WmShowWindow = 0x0018;
    private const int WmWindowPosChanging = 0x0046;
    private const int WmNcCalcSize = 0x0083;
    private const int WmImeSetContext = 0x0281;
    private const int WmImeNotify = 0x0282;

    private TaskbarPlaybackState _state = TaskbarPlaybackState.Unavailable;
    private Task<AutomationBounds>? _automationQuery;
    private readonly TaskbarPlacementAnimation _placementAnimation = new();
    private readonly TranslateTransform _placementTransform = new();
    private readonly Stopwatch _placementClock = Stopwatch.StartNew();
    private HostContext? _hostContext;
    private PixelRect? _automationFrame;
    private (int Width, int Height)? _widgetSize;
    private AppliedLayout? _appliedLayout;
    private AnimationLayout? _animationLayout;
    private bool _isAnimatingPlacement;
    private TaskCompletionSource? _fadeOut;
    private bool _isExiting;
    private readonly TaskbarArtworkPresenter _artworkPresenter;
    private bool _isAttached;
    private bool _isPointerOver;
    private bool _isRefreshingHost;
    private bool _rightAlignedLyricsEnabled;
    private bool _isRightAligned;
    private bool _scrollLinesIndependently;
    private bool _fullscreenHandoff;
    private string? _preferredMonitor;
    private string _primaryText = string.Empty;
    private string _secondaryText = string.Empty;
    private int _lyricTransitionGeneration;
    private bool? _isLightTheme;
    private bool? _isShowingPaused;
    private Color _idleBackgroundColor = Color.FromArgb(0x01, 0xFF, 0xFF, 0xFF);
    private Color _hoverBackgroundColor = Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
    private readonly SolidColorBrush _rootBackgroundBrush = new();

    private readonly record struct AutomationBounds(
        bool Succeeded, PixelRect? Frame, PixelRect? Widgets, PixelRect? SystemTray, int? IconsBottom);

    private readonly record struct HostContext(
        nint Handle, PixelRect Rect, uint Dpi, TaskbarAlignment Alignment)
    {
        public bool IsVertical => Rect.Height > Rect.Width;

        /// <summary>The widget keeps its distance to the tray, which moves as tray icons come and go.</summary>
        public bool AnchorsToTray => IsVertical || Alignment == TaskbarAlignment.Left;

        public TaskbarWidgetMetrics Metrics =>
            TaskbarWidgetMetrics.ForTaskbarThickness(Math.Min(Rect.Width, Rect.Height) * 96d / Dpi);
    }

    private readonly record struct AppliedLayout(
        PixelPoint Position, int Width, int Height, double Scale, PixelRect HitRegion);

    private readonly record struct AnimationLayout(
        HostContext Host, PixelRect? Widgets, int WidgetWidth, int WidgetHeight, int CollapsedHeight);

    public TaskbarWidgetWindow(ArtworkCache? artworkCache = null)
    {
        InitializeComponent();
        _artworkPresenter = new TaskbarArtworkPresenter(
            ArtworkBorder, ArtworkPlaceholder, ArtworkOutgoingLayer, artworkCache);
        PreviousButton.ToolTip = WidgetText.Get("上一首", "Previous");
        PlayPauseButton.ToolTip = WidgetText.Get("播放/暂停", "Play/Pause");
        NextButton.ToolTip = WidgetText.Get("下一首", "Next");
        Opacity = 0;
        RootBorder.Background = _rootBackgroundBrush;
        RootBorder.RenderTransform = _placementTransform;
        ApplySystemTheme();
        _hoverTimer.Tick += HoverTimer_Tick;
        SourceInitialized += TaskbarWidgetWindow_SourceInitialized;
        Closed += (_, _) =>
        {
            _hoverTimer.Stop();
            StopPlacementAnimation();
            _artworkPresenter.Dispose();
        };
    }

    public event Action<TaskbarPlaybackCommand>? CommandRequested;

    public event Action? OpenCiderRequested;

    public nint Handle => new WindowInteropHelper(this).Handle;

    /// <summary>
    /// Mirrors the widget into its right-aligned style. It only takes effect while the Windows
    /// taskbar keeps its icons on the left, where this widget anchors to the notification area.
    /// </summary>
    public void SetRightAlignedLyrics(bool value)
    {
        if (_rightAlignedLyricsEnabled == value)
        {
            return;
        }

        _rightAlignedLyricsEnabled = value;
        UpdateLayoutMode(_hostContext);
    }

    /// <summary>
    /// Lets the lyric and its translation scroll on their own widths instead of sharing the longer
    /// one, so a line that fits stays still while the other one scrolls.
    /// </summary>
    public void SetIndependentLyricScrolling(bool value)
    {
        if (_scrollLinesIndependently == value)
        {
            return;
        }

        _scrollLinesIndependently = value;
        PrepareMarquee();
        Dispatcher.BeginInvoke(new Action(StartMarquee));
    }

    /// <summary>
    /// Moves the widget to another monitor's taskbar while a fullscreen program covers the
    /// primary one, and back once the primary monitor is free. Applies on the next host refresh.
    /// </summary>
    public void SetFullscreenHandoff(bool value) => _fullscreenHandoff = value;

    /// <summary>
    /// Picks the monitor whose taskbar hosts the widget by device name; null or a monitor without a
    /// taskbar falls back to the primary one. Applies on the next host refresh.
    /// </summary>
    public void SetPreferredMonitor(string? deviceName) => _preferredMonitor = deviceName;

    public void SetPlaybackState(TaskbarPlaybackState state)
    {
        if (_isExiting)
        {
            return;
        }

        var previousState = _state;
        _state = state;
        if (!TaskbarPresentation.ShouldShow(state))
        {
            _ = FadeOutAsync();
            return;
        }

        var displayText = TaskbarPresentation.GetDisplayText(state, _metrics.IsSingleLine);
        var displayTextChanged =
            !string.Equals(_primaryText, displayText.Primary, StringComparison.Ordinal) ||
            !string.Equals(_secondaryText, displayText.Secondary, StringComparison.Ordinal);
        var marqueeModeChanged =
            TaskbarPresentation.ShouldSynchronizeMarquee(previousState, _metrics.IsSingleLine) !=
            TaskbarPresentation.ShouldSynchronizeMarquee(state, _metrics.IsSingleLine);
        var textTransitionDirection = TaskbarPresentation.GetTextTransitionDirection(
            previousState, state, _metrics.IsSingleLine);
        var previousDisplayText = TaskbarPresentation.GetDisplayText(previousState, _metrics.IsSingleLine);
        if (displayTextChanged || marqueeModeChanged || textTransitionDirection != 0)
        {
            StopMarquee();
        }
        SetDisplayText(displayText);
        PlayPauseIcon.Text = TaskbarPresentation.GetPlayPauseGlyph(state.IsPlaying);
        UpdatePausedAppearance(!state.IsPlaying);
        SetArtwork(state.ArtworkUrl);
        UpdateVisibility();
        if (_isVertical)
        {
            return;
        }
        if (displayTextChanged || marqueeModeChanged || textTransitionDirection != 0)
        {
            PrepareMarquee();
        }
        if (textTransitionDirection != 0 && !_isPointerOver)
        {
            AnimateLyricTransition(previousDisplayText, textTransitionDirection);
        }
        else if (displayTextChanged || marqueeModeChanged || textTransitionDirection != 0)
        {
            // The marquee keeps running under the hover controls, so leaving resumes it in place.
            Dispatcher.BeginInvoke(new Action(StartMarquee));
        }
    }

    private void SetDisplayText(TaskbarDisplayText displayText)
    {
        _primaryText = displayText.Primary;
        _secondaryText = displayText.Secondary;
        TitleText.Text = displayText.Primary;
        MarqueeTitleText.Text = displayText.Primary;
        ArtistText.Text = displayText.Secondary;
        ScrollingArtistText.Text = displayText.Secondary;
        MarqueeArtistText.Text = displayText.Secondary;
    }

    public async Task RefreshHostAsync(CancellationToken cancellationToken)
    {
        if (_isRefreshingHost)
        {
            return;
        }

        _isRefreshingHost = true;
        try
        {
            ApplySystemTheme();
            cancellationToken.ThrowIfCancellationRequested();
            var context = GetHostContext();
            if (context is not HostContext host)
            {
                DetachAndHide();
                return;
            }

            if (_hostContext != host)
            {
                ResetPlacement();
                _hostContext = host;
            }
            UpdateLayoutMode(host);

            var taskbarHandle = host.Handle;
            var taskbarRect = host.Rect;
            var nativeTray = GetSystemTrayBounds(taskbarHandle);
            var automationBounds = await GetAutomationBoundsAsync(
                taskbarHandle, nativeTray is null, host.IsVertical, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (GetHostContext() != host)
            {
                // Explorer, DPI or taskbar settings changed while UI Automation was running.
                DetachAndHide();
                return;
            }

            if (automationBounds.Succeeded)
            {
                _automationFrame = IsInsideFrame(automationBounds.Frame, taskbarRect)
                    ? automationBounds.Frame
                    : null;
                _iconsBottom = automationBounds.IconsBottom;
            }
            // Keep dimensions stable when a tray-side anchor query temporarily fails.
            var frame = automationBounds.Succeeded || host.AnchorsToTray
                ? _automationFrame ?? taskbarRect
                : taskbarRect;
            var widgets = IsInsideFrame(automationBounds.Widgets, frame)
                ? automationBounds.Widgets
                : null;
            var systemTray = IsInsideFrame(nativeTray, taskbarRect)
                ? nativeTray
                : IsInsideFrame(automationBounds.SystemTray, taskbarRect)
                    ? automationBounds.SystemTray
                    : null;
            var scale = host.Dpi / 96d;
            var physicalWidth = Math.Max(1, (int)Math.Round((host.IsVertical ? _metrics.Thickness : LogicalWidth) * scale));
            var desiredHeight = (int)Math.Round(
                (host.IsVertical ? _metrics.VerticalExpandedHeight : _metrics.Thickness) * scale);
            var physicalHeight = Math.Max(1, Math.Min(desiredHeight, frame.Height - (int)Math.Round(4 * scale)));
            var collapsedHeight = host.IsVertical
                ? Math.Min(physicalHeight, (int)Math.Round(_metrics.Thickness * scale))
                : physicalHeight;
            if (_widgetSize != (physicalWidth, physicalHeight))
            {
                StopPlacementAnimation();
                _placementAnimation.Reset();
                _appliedLayout = null;
                _widgetSize = (physicalWidth, physicalHeight);
            }
            var logicalGap = host.IsVertical
                ? VerticalAnchorGap
                : host.Alignment == TaskbarAlignment.Left ? RightAnchorGap : 2;
            var gap = Math.Max(1, (int)Math.Round(logicalGap * scale));
            var placement = host.IsVertical
                ? TaskbarPlacement.CalculateVertical(
                    frame, widgets, systemTray, physicalWidth, physicalHeight, gap)
                : TaskbarPlacement.Calculate(
                    frame,
                    widgets,
                    systemTray,
                    host.Alignment,
                    physicalWidth,
                    physicalHeight,
                    gap,
                    Math.Max(1, (int)Math.Round(12 * scale)));
            if (placement is not PixelPoint safePlacement)
            {
                _isAttached = false;
                _appliedLayout = null;
                HideWidget();
                return;
            }
            var handle = Handle;
            var parentChanged = NativeMethods.GetParent(handle) != taskbarHandle;
            if (!_isAttached || parentChanged)
            {
                _appliedLayout = null;
                ApplyChildWindowStyles(handle);
            }
            if (parentChanged)
            {
                NativeMethods.SetParent(handle, taskbarHandle);
                if (NativeMethods.GetParent(handle) != taskbarHandle)
                {
                    DetachAndHide();
                    return;
                }
            }
            var now = _placementClock.Elapsed;
            var animate = host.AnchorsToTray &&
                _isAttached && !parentChanged && _appliedLayout is not null &&
                TaskbarPresentation.ShouldShow(_state);
            // The animation moves along X; a vertical taskbar feeds it transposed points.
            var target = AlongTaskbar(safePlacement, host);
            int? maximumX = host.AnchorsToTray ? target.X + gap : null;
            if (host.AnchorsToTray && !automationBounds.Succeeded &&
                _placementAnimation.GetPosition(now) is PixelPoint current)
            {
                // A missing Widgets sample must not send us toward an unknown boundary.
                target = target with { X = Math.Min(current.X, target.X) };
            }
            _animationLayout = new AnimationLayout(
                host, widgets, physicalWidth, physicalHeight, collapsedHeight);
            _placementAnimation.MoveTo(target, now, animate, maximumX);
            UpdateRoomToExpand(host, target.X);
            if (!ApplyPlacement(
                AlongTaskbar(_placementAnimation.GetPosition(now)!.Value, host), _animationLayout.Value))
            {
                DetachAndHide();
                return;
            }
            if (_placementAnimation.IsAnimating)
            {
                StartPlacementAnimation();
            }
            else
            {
                StopPlacementAnimation();
            }
            _isAttached = true;
            UpdateVisibility();
        }
        catch (OperationCanceledException)
        {
            DetachAndHide();
        }
        catch (Exception)
        {
            DetachAndHide();
        }
        finally
        {
            _isRefreshingHost = false;
        }
    }

    private bool ApplyPlacement(PixelPoint placement, AnimationLayout layout)
    {
        var host = layout.Host;
        var scale = host.Dpi / 96d;
        var clientPoint = new NativePoint { X = placement.X, Y = placement.Y };
        if (!NativeMethods.ScreenToClient(host.Handle, ref clientPoint))
        {
            return false;
        }

        var position = new PixelPoint(clientPoint.X, clientPoint.Y);
        var sizeChanged = _appliedLayout is not AppliedLayout previousSize ||
            previousSize.Width != host.Rect.Width || previousSize.Height != host.Rect.Height ||
            previousSize.Scale != scale;
        if (sizeChanged)
        {
            HostCanvas.Width = host.Rect.Width / scale;
            HostCanvas.Height = host.Rect.Height / scale;
            HostCanvas.UpdateLayout();
            if (!NativeMethods.SetWindowPos(
                Handle, nint.Zero, 0, 0, host.Rect.Width, host.Rect.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate |
                NativeMethods.SwpAsyncWindowPos | NativeMethods.SwpShowWindow))
            {
                return false;
            }
        }

        // Outside the cover, a collapsed vertical widget leaves the taskbar its own clicks.
        var hitHeight = _reservesExpandedArea ? layout.WidgetHeight : layout.CollapsedHeight;
        var hitRegion = TaskbarPlacement.CalculateHitRegion(
            host.Rect,
            layout.Widgets,
            placement with { Y = placement.Y + layout.WidgetHeight - hitHeight },
            layout.WidgetWidth,
            hitHeight,
            0,
            0);
        var clientRegion = new PixelRect(
            hitRegion.Left - host.Rect.Left, hitRegion.Top - host.Rect.Top,
            hitRegion.Right - host.Rect.Left, hitRegion.Bottom - host.Rect.Top);
        if (_appliedLayout is not AppliedLayout previousRegion || previousRegion.HitRegion != clientRegion)
        {
            var region = NativeMethods.CreateRectRgn(
                clientRegion.Left, clientRegion.Top, clientRegion.Right, clientRegion.Bottom);
            if (region == nint.Zero)
            {
                return false;
            }
            if (NativeMethods.SetWindowRgn(Handle, region, true) == 0)
            {
                NativeMethods.DeleteObject(region);
                return false;
            }
            // The system owns the region after SetWindowRgn succeeds.
        }

        if (_appliedLayout is not AppliedLayout previousPosition ||
            previousPosition.Position != position || previousPosition.Scale != scale)
        {
            // RenderTransform avoids a full WPF layout pass on each animation frame.
            _placementTransform.X = clientPoint.X / scale;
            _placementTransform.Y = clientPoint.Y / scale;
        }
        _appliedLayout = new AppliedLayout(position, host.Rect.Width, host.Rect.Height, scale, clientRegion);
        return true;
    }

    /// <summary>
    /// Switches between the default artwork-left layout, the mirrored right-aligned one and the
    /// cover-only one for vertical taskbars, each sized to the taskbar's thickness. The scroll
    /// direction stays unchanged; <see cref="PrepareMarquee"/> positions the marquee text.
    /// </summary>
    private void UpdateLayoutMode(HostContext? host)
    {
        var vertical = host?.IsVertical ?? false;
        var rightAligned = !vertical && TaskbarPresentation.UseRightAlignedLayout(
            _rightAlignedLyricsEnabled,
            host?.Alignment ?? TaskbarAlignment.Center);
        var metrics = host?.Metrics ?? TaskbarWidgetMetrics.Standard;
        if (vertical == _isVertical && rightAligned == _isRightAligned && metrics == _metrics)
        {
            return;
        }

        if (vertical != _isVertical || metrics != _metrics)
        {
            ApplyBaseLayout(vertical, metrics);
        }
        _isRightAligned = rightAligned;
        if (vertical)
        {
            return;
        }

        ArtworkColumn.Width = rightAligned
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(metrics.ArtworkColumnWidth);
        InfoColumn.Width = rightAligned
            ? new GridLength(metrics.ArtworkColumnWidth)
            : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(ArtworkBorder, rightAligned ? 1 : 0);
        Grid.SetColumn(InfoHost, rightAligned ? 0 : 1);
        ArtworkBorder.HorizontalAlignment = rightAligned
            ? System.Windows.HorizontalAlignment.Right
            : System.Windows.HorizontalAlignment.Left;
        InfoHost.Margin = rightAligned
            ? new Thickness(2, 0, 6, 0)
            : new Thickness(6, 0, 2, 0);
        var textAlignment = rightAligned ? TextAlignment.Right : TextAlignment.Left;
        OutgoingTitleText.TextAlignment = textAlignment;
        ArtistText.TextAlignment = textAlignment;
        OutgoingArtistText.TextAlignment = textAlignment;
        PrepareMarquee();
        Dispatcher.BeginInvoke(new Action(StartMarquee));
    }

    private void StartPlacementAnimation()
    {
        if (_isAnimatingPlacement)
        {
            return;
        }
        _isAnimatingPlacement = true;
        CompositionTarget.Rendering += PlacementAnimation_Rendering;
    }

    private void StopPlacementAnimation()
    {
        if (!_isAnimatingPlacement)
        {
            return;
        }
        CompositionTarget.Rendering -= PlacementAnimation_Rendering;
        _isAnimatingPlacement = false;
    }

    private void PlacementAnimation_Rendering(object? sender, EventArgs e)
    {
        try
        {
            if (_animationLayout is not AnimationLayout layout ||
                _placementAnimation.GetPosition(_placementClock.Elapsed) is not PixelPoint position)
            {
                StopPlacementAnimation();
                return;
            }
            if (!NativeMethods.IsWindow(layout.Host.Handle) ||
                !NativeMethods.GetWindowRect(layout.Host.Handle, out var rect) ||
                rect.ToPixelRect() != layout.Host.Rect ||
                NativeMethods.GetDpiForWindow(layout.Host.Handle) != layout.Host.Dpi ||
                !ApplyPlacement(AlongTaskbar(position, layout.Host), layout))
            {
                DetachAndHide();
                return;
            }
            if (!_placementAnimation.IsAnimating)
            {
                StopPlacementAnimation();
            }
        }
        catch (Exception)
        {
            DetachAndHide();
        }
    }

    private void TaskbarWidgetWindow_SourceInitialized(object? sender, EventArgs e)
    {
        ApplyChildWindowStyles(Handle);
        HwndSource.FromHwnd(Handle)?.AddHook(WindowProc);
    }

    private static nint WindowProc(
        nint windowHandle,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (message is WmGetObject or
            WmShowWindow or
            WmWindowPosChanging or
            WmNcCalcSize or
            WmImeSetContext or
            WmImeNotify)
        {
            handled = true;
        }

        return nint.Zero;
    }

    private async Task<AutomationBounds> GetAutomationBoundsAsync(
        nint taskbarHandle, bool findTrayIcons, bool isVertical, CancellationToken cancellationToken)
    {
        if (_automationQuery is { IsCompleted: false })
        {
            // A timed-out query may still be running. Never apply its stale result or pile up queries.
            return default;
        }

        _automationQuery = Task.Run(() => QueryAutomationBounds(taskbarHandle, findTrayIcons, isVertical));
        try
        {
            return await _automationQuery.WaitAsync(TimeSpan.FromMilliseconds(700), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return default;
        }
        catch (Exception)
        {
            _automationQuery = null;
            return default;
        }
    }

    private static AutomationBounds QueryAutomationBounds(nint taskbarHandle, bool findTrayIcons, bool isVertical)
    {
        var root = AutomationElement.FromHandle(taskbarHandle);
        var frame = FindAutomationRect(root, "TaskbarFrame");
        var systemTray = FindAutomationRect(root, "SystemTrayFrame");
        if (systemTray is null && findTrayIcons && frame is PixelRect taskbarFrame)
        {
            systemTray = FindTrayIconsRect(root, taskbarFrame, isVertical);
        }
        var widgets = FindAutomationRect(root, "WidgetsButton");
        return new AutomationBounds(
            true,
            frame,
            widgets,
            systemTray,
            isVertical && frame is PixelRect bar ? FindIconsBottom(root, bar, widgets) : null);
    }

    /// <summary>
    /// Secondary taskbars have no TrayNotifyWnd or SystemTrayFrame; their clock and notification
    /// buttons are bare SystemTrayIcon elements on the right, or at the bottom of a vertical one.
    /// </summary>
    private static PixelRect? FindTrayIconsRect(AutomationElement root, PixelRect frame, bool isVertical)
    {
        PixelRect? union = null;
        foreach (AutomationElement element in root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon")))
        {
            var bounds = element.Current.BoundingRectangle;
            if (bounds.IsEmpty || (isVertical
                ? bounds.Top + bounds.Height / 2 < frame.CenterY
                : bounds.Left + bounds.Width / 2 < frame.CenterX))
            {
                continue;
            }

            var rect = new PixelRect(
                (int)Math.Round(bounds.Left),
                (int)Math.Round(bounds.Top),
                (int)Math.Round(bounds.Right),
                (int)Math.Round(bounds.Bottom));
            union = union is PixelRect current
                ? new PixelRect(
                    Math.Min(current.Left, rect.Left), Math.Min(current.Top, rect.Top),
                    Math.Max(current.Right, rect.Right), Math.Max(current.Bottom, rect.Bottom))
                : rect;
        }
        return union;
    }

    private static PixelRect? FindAutomationRect(AutomationElement root, string automationId)
    {
        var element = root.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
        if (element is null)
        {
            return null;
        }

        var bounds = element.Current.BoundingRectangle;
        return new PixelRect(
            (int)Math.Round(bounds.Left),
            (int)Math.Round(bounds.Top),
            (int)Math.Round(bounds.Right),
            (int)Math.Round(bounds.Bottom));
    }

    private static bool IsInsideFrame(PixelRect? candidate, PixelRect frame) =>
        candidate is { IsEmpty: false } rectangle &&
        rectangle.Left >= frame.Left &&
        rectangle.Top >= frame.Top &&
        rectangle.Right <= frame.Right &&
        rectangle.Bottom <= frame.Bottom;

    private static PixelRect? GetSystemTrayBounds(nint taskbarHandle)
    {
        var systemTrayHandle = NativeMethods.FindWindowEx(
            taskbarHandle,
            nint.Zero,
            "TrayNotifyWnd",
            null);
        return systemTrayHandle != nint.Zero &&
            NativeMethods.GetWindowRect(systemTrayHandle, out var systemTrayRect)
            ? systemTrayRect.ToPixelRect()
            : null;
    }

    private HostContext? GetHostContext()
    {
        var handle = TaskbarHostFinder.Find(_preferredMonitor, _fullscreenHandoff, _hostContext?.Handle ?? nint.Zero);
        if (handle == nint.Zero || !NativeMethods.GetWindowRect(handle, out var nativeRect))
        {
            return null;
        }

        var rect = nativeRect.ToPixelRect();
        return rect.IsEmpty
            ? null
            : new HostContext(handle, rect, Math.Max(96u, NativeMethods.GetDpiForWindow(handle)), GetTaskbarAlignment());
    }

    private static TaskbarAlignment GetTaskbarAlignment()
    {
        try
        {
            return Registry.GetValue(TaskbarAlignmentRegistryPath, "TaskbarAl", 1) is 0
                ? TaskbarAlignment.Left
                : TaskbarAlignment.Center;
        }
        catch (Exception)
        {
            return TaskbarAlignment.Center;
        }
    }

    private static void ApplyChildWindowStyles(nint handle)
    {
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlStyle).ToInt64();
        style = (style & ~NativeMethods.WsPopup) | NativeMethods.WsChild;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlStyle, new nint(style));

        var extendedStyle = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        extendedStyle = (extendedStyle & ~NativeMethods.WsExAppWindow) |
            NativeMethods.WsExToolWindow |
            NativeMethods.WsExNoActivate;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new nint(extendedStyle));
    }

    public void PrepareArtwork(string? url) => _artworkPresenter.PrepareNext(url);

    private void SetArtwork(string? url) => _artworkPresenter.Show(url);

    private void ApplySystemTheme()
    {
        var isLight = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            isLight = key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception)
        {
            // Keep the dark taskbar defaults when the preference cannot be read.
        }

        // Called on every host refresh; rebuilding the brushes each time would redraw all text
        // and cut short a running hover animation.
        var accent = ReadAccentColor();
        if (_isLightTheme == isLight && _accentColor == accent)
        {
            return;
        }

        _isLightTheme = isLight;
        _accentColor = accent;
        Foreground = new SolidColorBrush(isLight
            ? Color.FromRgb(0x1C, 0x1C, 0x1C)
            : Colors.White);
        _idleBackgroundColor = isLight
            ? Color.FromArgb(0x01, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x01, 0xFF, 0xFF, 0xFF);
        _hoverBackgroundColor = isLight
            ? Color.FromArgb(0x14, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
        Resources["PlaybackButtonHoverBrush"] = new SolidColorBrush(isLight
            ? Color.FromArgb(0x12, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
        Resources["PlaybackButtonPressedBrush"] = new SolidColorBrush(isLight
            ? Color.FromArgb(0x20, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));
        SetRootBackground(
            !_isPointerOver ? _idleBackgroundColor : _isVertical ? VerticalHoverColor : _hoverBackgroundColor,
            animate: false);
    }

    /// <summary>
    /// Fades out for good ahead of shutdown; later state updates and host refreshes no longer
    /// bring the widget back.
    /// </summary>
    public Task FadeOutForExitAsync()
    {
        _isExiting = true;
        return FadeOutAsync();
    }

    /// <summary>
    /// Fades the content out before hiding, so the widget leaves the taskbar the way a closing
    /// app does instead of vanishing in one frame.
    /// </summary>
    private Task FadeOutAsync()
    {
        if (_fadeOut is not null)
        {
            return _fadeOut.Task;
        }

        if (Opacity <= 0 || Handle == nint.Zero)
        {
            HideWidget();
            return Task.CompletedTask;
        }

        var fade = new TaskCompletionSource();
        _fadeOut = fade;
        var animation = new DoubleAnimation(RootBorder.Opacity, 0, FadeOutDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.HoldEnd
        };
        animation.Completed += (_, _) =>
        {
            if (ReferenceEquals(_fadeOut, fade))
            {
                HideWidget();
            }
        };
        RootBorder.BeginAnimation(OpacityProperty, animation);
        return fade.Task;
    }

    /// <summary>Drops a running fade and restores the content for the next time the widget shows.</summary>
    private void ResetFadeOut()
    {
        var fade = _fadeOut;
        _fadeOut = null;
        RootBorder.BeginAnimation(OpacityProperty, null);
        RootBorder.Opacity = 1;
        fade?.TrySetResult();
    }

    private void UpdateVisibility()
    {
        if (!_isAttached)
        {
            HideWidget();
            return;
        }

        if (_isExiting || !TaskbarPresentation.ShouldShow(_state))
        {
            _ = FadeOutAsync();
            return;
        }

        ResetFadeOut();
        Opacity = 1;
        NativeMethods.ShowWindow(Handle, NativeMethods.SwShowNoActivate);
    }

    /// <summary>Dims the cover and text while paused so the state reads without hovering.</summary>
    private void UpdatePausedAppearance(bool paused)
    {
        if (_isShowingPaused == paused)
        {
            return;
        }

        var opacity = paused ? PausedContentOpacity : 1;
        if (_isShowingPaused is null)
        {
            TextLayer.Opacity = opacity;
            ArtworkBorder.Opacity = opacity;
        }
        else
        {
            AnimatePanel(TextLayer, opacity, 0, 200);
            AnimatePanel(ArtworkBorder, opacity, 0, 200);
        }
        _isShowingPaused = paused;
    }

    private void DetachAndHide()
    {
        ResetPlacement();
        _isAttached = false;
        HideWidget();
    }

    private void ResetPlacement()
    {
        StopPlacementAnimation();
        _placementAnimation.Reset();
        _animationLayout = null;
        _hostContext = null;
        _automationQuery = null;
        _automationFrame = null;
        _iconsBottom = null;
        _widgetSize = null;
        _appliedLayout = null;
    }

    private void HideWidget()
    {
        StopPlacementAnimation();
        _placementAnimation.Reset();
        _animationLayout = null;
        ResetExpansion();
        Opacity = 0;
        if (Handle != nint.Zero)
        {
            NativeMethods.ShowWindow(Handle, NativeMethods.SwHide);
        }

        ResetFadeOut();
    }

    private void RootBorder_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_state.IsAvailable)
        {
            return;
        }

        _isPointerOver = true;
        if (_isVertical)
        {
            SetRootBackground(VerticalHoverColor, animate: true);
            RestartHoverTimer(ExpandDelay);
            return;
        }
        // An interrupted transition never reaches the completion that starts the marquee.
        var interruptedTransition = OutgoingInfoPanel.Visibility == Visibility.Visible;
        StopLyricTransition();
        if (interruptedTransition)
        {
            StartMarquee();
        }
        ControlsPanel.IsHitTestVisible = true;
        AnimatePanel(InfoPanel, 0, -2, 100);
        AnimatePanel(ControlsPanel, 1, 0, 167);
        SetRootBackground(_hoverBackgroundColor, animate: true);
    }

    private void RootBorder_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerOver = false;
        if (_isVertical)
        {
            RestartHoverTimer(CollapseDelay);
            return;
        }
        ControlsPanel.IsHitTestVisible = false;
        AnimatePanel(ControlsPanel, 0, 2, 100);
        AnimatePanel(InfoPanel, 1, 0, 167);
        SetRootBackground(_idleBackgroundColor, animate: true);
    }

    // The playback buttons handle their own clicks, so quick presses on them never get here.
    private void RootBorder_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _state.IsAvailable)
        {
            OpenCiderRequested?.Invoke();
        }
    }

    private void TextViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        PrepareMarquee();
        Dispatcher.BeginInvoke(new Action(StartMarquee));
    }

    private void StartMarquee()
    {
        var (primaryCycle, secondaryCycle) = PrepareMarquee();
        StartLineMarquee(PrimaryMarqueePanel, PrimaryMarqueeViewport, primaryCycle, TitleText.Padding.Left > 0);
        StartLineMarquee(
            SecondaryMarqueePanel, SecondaryMarqueeViewport, secondaryCycle, ScrollingArtistText.Padding.Left > 0);
    }

    private static void StartLineMarquee(
        FrameworkElement panel,
        FrameworkElement viewport,
        double cycleDistance,
        bool restsOnTrailingEdge)
    {
        if (cycleDistance <= 0)
        {
            return;
        }

        var travelDuration = TimeSpan.FromSeconds(cycleDistance / MarqueeSpeed);
        var cycleDuration = MarqueeStartDelay + travelDuration;
        ((TranslateTransform)panel.RenderTransform).BeginAnimation(
            TranslateTransform.XProperty,
            CreateMarqueeAnimation(cycleDistance, cycleDuration));
        ApplyMarqueeEdgeFade(viewport, cycleDuration, restsOnTrailingEdge);
    }

    /// <summary>
    /// Softens the edges of scrolling text instead of cutting it off. The leading edge only
    /// fades while the text is moving, so the first glyphs stay crisp during the start delay.
    /// A line that rests against the right edge keeps that edge crisp the same way.
    /// </summary>
    private static void ApplyMarqueeEdgeFade(
        FrameworkElement viewport,
        TimeSpan cycleDuration,
        bool restsOnTrailingEdge)
    {
        if (viewport.ActualWidth <= 0)
        {
            return;
        }

        var edge = Math.Min(0.25, MarqueeEdgeFadeWidth / viewport.ActualWidth);
        var leadingStop = new GradientStop(Colors.Black, 0);
        var mask = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0.5),
            EndPoint = new System.Windows.Point(1, 0.5)
        };
        mask.GradientStops.Add(leadingStop);
        mask.GradientStops.Add(new GradientStop(Colors.Black, edge));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - edge));
        var trailingStop = new GradientStop(Colors.Transparent, 1);
        mask.GradientStops.Add(trailingStop);

        // Same length as the marquee cycle, so both loops stay in step.
        var leadingFade = new ColorAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        leadingFade.KeyFrames.Add(new DiscreteColorKeyFrame(Colors.Black, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        leadingFade.KeyFrames.Add(new DiscreteColorKeyFrame(Colors.Black, KeyTime.FromTimeSpan(MarqueeStartDelay)));
        leadingFade.KeyFrames.Add(new LinearColorKeyFrame(
            Colors.Transparent, KeyTime.FromTimeSpan(MarqueeStartDelay + MarqueeEdgeFadeDuration)));
        leadingFade.KeyFrames.Add(new LinearColorKeyFrame(
            Colors.Transparent, KeyTime.FromTimeSpan(cycleDuration - MarqueeEdgeFadeDuration)));
        leadingFade.KeyFrames.Add(new LinearColorKeyFrame(Colors.Black, KeyTime.FromTimeSpan(cycleDuration)));
        viewport.OpacityMask = mask;
        leadingStop.BeginAnimation(GradientStop.ColorProperty, leadingFade);
        if (restsOnTrailingEdge)
        {
            trailingStop.BeginAnimation(GradientStop.ColorProperty, leadingFade);
        }
    }

    // Apply text widths and alignment before the incoming lyric becomes visible. Returns each
    // line's cycle distance, or 0 for a line that stays still.
    private (double Primary, double Secondary) PrepareMarquee()
    {
        StopMarquee();
        if (_isVertical)
        {
            return (0, 0);
        }
        TitleText.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        ScrollingArtistText.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var scrollSecondary = TaskbarPresentation.ShouldSynchronizeMarquee(_state, _metrics.IsSingleLine);
        var titleWidth = TitleText.DesiredSize.Width;
        var secondaryWidth = ScrollingArtistText.DesiredSize.Width;
        // Synchronized lines share the longer width so they stay in step; independent lines
        // each scroll by their own width.
        var sharedWidth = TaskbarPresentation.CalculateMarqueeContentWidth(titleWidth, secondaryWidth, scrollSecondary);
        var primaryContentWidth = _scrollLinesIndependently ? titleWidth : sharedWidth;
        var secondaryContentWidth = _scrollLinesIndependently ? secondaryWidth : sharedWidth;
        var viewportWidth = TextViewport.ActualWidth;

        var primaryCycle = 0.0;
        if (TaskbarPresentation.CalculateMarqueeDistance(primaryContentWidth, viewportWidth) <= 0)
        {
            // In the right-aligned style, text narrower than the viewport hugs its right edge.
            // A still secondary line is the right-aligned ArtistText, not the marquee panel.
            ((TranslateTransform)PrimaryMarqueePanel.RenderTransform).X = _isRightAligned
                ? TaskbarPresentation.CalculateRightAlignedOffset(titleWidth, viewportWidth)
                : 0;
        }
        else
        {
            // Both copies share the same inset, so a line narrower than the viewport starts
            // against its right edge in the right-aligned style and still loops seamlessly.
            var titleInset = new Thickness(GetRightAlignedInset(titleWidth, viewportWidth), 0, 0, 0);
            TitleText.Padding = titleInset;
            MarqueeTitleText.Padding = titleInset;
            TitleText.Width = primaryContentWidth;
            MarqueeTitleText.Width = primaryContentWidth;
            MarqueeTitleText.Visibility = Visibility.Visible;
            primaryCycle = TaskbarPresentation.CalculateMarqueeCycleDistance(primaryContentWidth, MarqueeGap);
        }

        var secondaryCycle = 0.0;
        if (scrollSecondary &&
            TaskbarPresentation.CalculateMarqueeDistance(secondaryContentWidth, viewportWidth) > 0)
        {
            var secondaryInset = new Thickness(GetRightAlignedInset(secondaryWidth, viewportWidth), 0, 0, 0);
            ScrollingArtistText.Padding = secondaryInset;
            MarqueeArtistText.Padding = secondaryInset;
            ArtistText.Visibility = Visibility.Collapsed;
            ScrollingArtistText.Width = secondaryContentWidth;
            MarqueeArtistText.Width = secondaryContentWidth;
            SynchronizedSecondaryMarquee.Visibility = Visibility.Visible;
            secondaryCycle = TaskbarPresentation.CalculateMarqueeCycleDistance(secondaryContentWidth, MarqueeGap);
        }

        return (primaryCycle, secondaryCycle);
    }

    private double GetRightAlignedInset(double lineWidth, double viewportWidth) =>
        _isRightAligned ? TaskbarPresentation.CalculateRightAlignedOffset(lineWidth, viewportWidth) : 0;

    private static DoubleAnimationUsingKeyFrames CreateMarqueeAnimation(
        double cycleDistance,
        TimeSpan cycleDuration)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(MarqueeStartDelay)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(
            -cycleDistance,
            KeyTime.FromTimeSpan(cycleDuration)));
        return animation;
    }

    private void StopMarquee()
    {
        var primaryTransform = (TranslateTransform)PrimaryMarqueePanel.RenderTransform;
        primaryTransform.BeginAnimation(TranslateTransform.XProperty, null);
        primaryTransform.X = 0;
        var secondaryTransform = (TranslateTransform)SecondaryMarqueePanel.RenderTransform;
        secondaryTransform.BeginAnimation(TranslateTransform.XProperty, null);
        secondaryTransform.X = 0;
        PrimaryMarqueeViewport.OpacityMask = null;
        SecondaryMarqueeViewport.OpacityMask = null;
        MarqueeTitleText.Visibility = Visibility.Collapsed;
        ArtistText.Visibility = Visibility.Visible;
        SynchronizedSecondaryMarquee.Visibility = Visibility.Collapsed;
        TitleText.Width = double.NaN;
        MarqueeTitleText.Width = double.NaN;
        ScrollingArtistText.Width = double.NaN;
        MarqueeArtistText.Width = double.NaN;
        TitleText.Padding = default;
        MarqueeTitleText.Padding = default;
        ScrollingArtistText.Padding = default;
        MarqueeArtistText.Padding = default;
    }

    private void AnimateLyricTransition(TaskbarDisplayText outgoingText, int direction)
    {
        StopLyricTransition();
        var generation = _lyricTransitionGeneration;
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var outgoingTransform = (TranslateTransform)OutgoingInfoPanel.RenderTransform;
        var incomingTransform = (TranslateTransform)InfoPanel.RenderTransform;
        var incomingOffset = direction * LyricTransitionOffset;
        var outgoingOffset = -incomingOffset;

        OutgoingTitleText.Text = outgoingText.Primary;
        OutgoingArtistText.Text = outgoingText.Secondary;
        OutgoingInfoPanel.Visibility = Visibility.Visible;
        OutgoingInfoPanel.Opacity = 0;
        outgoingTransform.Y = outgoingOffset;
        InfoPanel.Opacity = 1;
        incomingTransform.Y = 0;

        OutgoingInfoPanel.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(1, 0, LyricTransitionDuration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
        outgoingTransform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(0, outgoingOffset, LyricTransitionDuration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
        InfoPanel.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0, 1, LyricTransitionDuration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
        var incomingAnimation = new DoubleAnimation(incomingOffset, 0, LyricTransitionDuration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        };
        incomingAnimation.Completed += (_, _) =>
        {
            if (generation != _lyricTransitionGeneration)
            {
                return;
            }

            OutgoingInfoPanel.Visibility = Visibility.Collapsed;
            Dispatcher.BeginInvoke(new Action(StartMarquee));
        };
        incomingTransform.BeginAnimation(TranslateTransform.YProperty, incomingAnimation);
    }

    private void StopLyricTransition()
    {
        _lyricTransitionGeneration++;
        OutgoingInfoPanel.BeginAnimation(OpacityProperty, null);
        InfoPanel.BeginAnimation(OpacityProperty, null);
        var outgoingTransform = (TranslateTransform)OutgoingInfoPanel.RenderTransform;
        var incomingTransform = (TranslateTransform)InfoPanel.RenderTransform;
        outgoingTransform.BeginAnimation(TranslateTransform.YProperty, null);
        incomingTransform.BeginAnimation(TranslateTransform.YProperty, null);
        outgoingTransform.Y = 0;
        incomingTransform.Y = 0;
        OutgoingInfoPanel.Opacity = 0;
        OutgoingInfoPanel.Visibility = Visibility.Collapsed;
        InfoPanel.Opacity = 1;
    }

    private static void AnimatePanel(UIElement element, double opacity, double offset, int durationMilliseconds)
    {
        var duration = TimeSpan.FromMilliseconds(durationMilliseconds);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var currentOpacity = element.Opacity;
        element.Opacity = opacity;
        element.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(currentOpacity, opacity, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });

        if (element.RenderTransform is TranslateTransform transform)
        {
            var currentOffset = transform.X;
            transform.X = offset;
            transform.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(currentOffset, offset, duration)
                {
                    EasingFunction = easing,
                    FillBehavior = FillBehavior.Stop
                });
        }
    }

    private void SetRootBackground(Color color, bool animate)
    {
        var current = _rootBackgroundBrush.Color;
        _rootBackgroundBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        _rootBackgroundBrush.Color = color;
        if (!animate)
        {
            return;
        }

        _rootBackgroundBrush.BeginAnimation(
            SolidColorBrush.ColorProperty,
            new ColorAnimation(current, color, TimeSpan.FromMilliseconds(167))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(TaskbarPlaybackCommand.Previous);

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(TaskbarPlaybackCommand.TogglePlayPause);

    private void NextButton_Click(object sender, RoutedEventArgs e) =>
        CommandRequested?.Invoke(TaskbarPlaybackCommand.Next);

}
