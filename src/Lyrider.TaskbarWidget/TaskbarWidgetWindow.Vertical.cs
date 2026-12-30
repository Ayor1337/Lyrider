using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;

namespace Lyrider.TaskbarWidget;

/// <summary>
/// The layout for vertical taskbars: only the cover shows, and hovering it slides the cover up,
/// drawing the playback buttons out below it. The content always spans the expanded size; a clip and the window region decide
/// how much of it is visible and clickable, so expanding needs no layout pass per frame.
/// </summary>
public partial class TaskbarWidgetWindow
{
    private const double VerticalAnchorGap = 8;
    private const double ButtonRevealOffset = -12;
    private static readonly TimeSpan ExpandDelay = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ExpandDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan CollapseDuration = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan ButtonStagger = TimeSpan.FromMilliseconds(30);

    private readonly DispatcherTimer _hoverTimer = new();
    private Color? _accentColor;
    private readonly TranslateTransform _expansionSlide = new();
    private RectangleGeometry? _expansionClip;
    private int? _iconsBottom;
    private int _expansionGeneration;
    private TaskbarWidgetMetrics _metrics = TaskbarWidgetMetrics.Standard;
    private bool _isVertical;
    private bool _isExpanded;
    private bool _hasRoomToExpand;
    private bool _reservesExpandedArea;

    private Rect CollapsedClip =>
        new(0, _metrics.VerticalControlsHeight, _metrics.Thickness, _metrics.Thickness);

    private Rect ExpandedClip => new(0, 0, _metrics.Thickness, _metrics.VerticalExpandedHeight);

    /// <summary>
    /// The Windows accent color, translucent so the taskbar keeps showing through and the icons
    /// stay readable on any accent. Falls back to the neutral hover color without one.
    /// </summary>
    private Color VerticalHoverColor => _accentColor is Color accent
        ? Color.FromArgb(_isLightTheme == true ? (byte)0x40 : (byte)0x59, accent.R, accent.G, accent.B)
        : _hoverBackgroundColor;

    private static Color? ReadAccentColor()
    {
        try
        {
            var accent = new Windows.UI.ViewManagement.UISettings()
                .GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
            return Color.FromRgb(accent.R, accent.G, accent.B);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Swaps the axes on a vertical taskbar, so X always runs along the bar.</summary>
    private static PixelPoint AlongTaskbar(PixelPoint point, HostContext host) =>
        host.IsVertical ? new PixelPoint(point.Y, point.X) : point;

    private void ApplyBaseLayout(bool vertical, TaskbarWidgetMetrics metrics)
    {
        StopLyricTransition();
        StopMarquee();
        ResetExpansion();
        _isVertical = vertical;
        _metrics = metrics;
        Resources["ArtworkSize"] = metrics.ArtworkSize;
        Resources["PlaceholderFontSize"] = metrics.PlaceholderFontSize;
        Resources["TextHeight"] = metrics.TextHeight;
        Resources["ButtonHeight"] = metrics.ButtonHeight;
        Resources["ButtonIconSize"] = metrics.ButtonIconSize;
        var secondaryLine = metrics.IsSingleLine ? Visibility.Collapsed : Visibility.Visible;
        SecondaryMarqueeViewport.Visibility = secondaryLine;
        OutgoingArtistText.Visibility = secondaryLine;
        SetDisplayText(TaskbarPresentation.GetDisplayText(_state, metrics.IsSingleLine));
        _expansionClip = vertical ? new RectangleGeometry(CollapsedClip, 6, 6) : null;
        RootBorder.Clip = _expansionClip;
        // Collapsed, the content sits lowered so that the cover at its top fills the visible part.
        _expansionSlide.Y = vertical ? metrics.VerticalControlsHeight : 0;
        RootBorder.Child.RenderTransform = _expansionSlide;
        RootBorder.Width = vertical ? metrics.Thickness : LogicalWidth;
        RootBorder.Height = vertical ? metrics.VerticalExpandedHeight : metrics.Thickness;
        TextLayer.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;

        // The horizontal columns and margins are the XAML defaults; UpdateLayoutMode adjusts them.
        // The vertical layout is narrower than the artwork column, which would push it off center.
        ArtworkColumn.Width = new GridLength(vertical ? 0 : metrics.ArtworkColumnWidth);
        InfoColumn.Width = new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(ArtworkBorder, 0);
        Grid.SetColumn(InfoHost, vertical ? 0 : 1);
        Grid.SetColumnSpan(ArtworkBorder, vertical ? 2 : 1);
        Grid.SetColumnSpan(InfoHost, vertical ? 2 : 1);
        ArtworkBorder.HorizontalAlignment = vertical
            ? System.Windows.HorizontalAlignment.Center
            : System.Windows.HorizontalAlignment.Left;
        ArtworkBorder.VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center;
        ArtworkBorder.Margin = vertical ? new Thickness(0, (metrics.Thickness - metrics.ArtworkSize) / 2, 0, 0) : default;
        InfoHost.Margin = vertical ? default : new Thickness(6, 0, 2, 0);
        InfoHost.Height = vertical ? metrics.VerticalControlsHeight : double.NaN;
        InfoHost.VerticalAlignment = vertical ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;

        ControlsPanel.BeginAnimation(OpacityProperty, null);
        ControlsPanel.Orientation = vertical
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;
        ControlsPanel.Opacity = vertical ? 1 : 0;
        ControlsPanel.IsHitTestVisible = false;
        var controlsTransform = (TranslateTransform)ControlsPanel.RenderTransform;
        controlsTransform.BeginAnimation(TranslateTransform.XProperty, null);
        controlsTransform.X = vertical ? 0 : 2;
        foreach (var button in new[] { PreviousButton, PlayPauseButton, NextButton })
        {
            button.BeginAnimation(OpacityProperty, null);
            button.Opacity = vertical ? 0 : 1;
            button.RenderTransform = vertical ? new TranslateTransform(0, ButtonRevealOffset) : Transform.Identity;
            ToolTipService.SetIsEnabled(button, !vertical);
            if (vertical)
            {
                button.Width = metrics.VerticalButtonWidth;
            }
            else
            {
                button.ClearValue(WidthProperty);
            }
        }
    }

    private void UpdateRoomToExpand(HostContext host, int expandedTop)
    {
        _hasRoomToExpand = host.IsVertical && TaskbarPlacement.HasRoomToExpand(expandedTop, _iconsBottom);
        if (!_hasRoomToExpand)
        {
            SetExpanded(false);
        }
    }

    private void RestartHoverTimer(TimeSpan delay)
    {
        _hoverTimer.Stop();
        _hoverTimer.Interval = delay;
        _hoverTimer.Start();
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        _hoverTimer.Stop();
        if (!_isPointerOver)
        {
            SetRootBackground(_idleBackgroundColor, animate: true);
        }
        SetExpanded(_isPointerOver && _hasRoomToExpand);
    }

    private void SetExpanded(bool expanded)
    {
        if (_isExpanded == expanded || _expansionClip is not { } clip)
        {
            return;
        }

        _isExpanded = expanded;
        var generation = ++_expansionGeneration;
        if (expanded)
        {
            SetReservesExpandedArea(true);
        }

        // The last button slides under the resting pointer, so none takes clicks until all are in
        // place; a double-click meant for the cover must not skip the track.
        ControlsPanel.IsHitTestVisible = false;
        // The button nearest the cover comes first.
        AnimateButton(PreviousButton, expanded, TimeSpan.Zero);
        AnimateButton(PlayPauseButton, expanded, ButtonStagger);
        AnimateButton(NextButton, expanded, ButtonStagger * 2);

        var current = clip.Rect;
        clip.Rect = expanded ? ExpandedClip : CollapsedClip;
        var currentSlide = _expansionSlide.Y;
        _expansionSlide.Y = expanded ? 0 : _metrics.VerticalControlsHeight;
        var duration = expanded ? ExpandDuration : CollapseDuration;
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var animation = new RectAnimation(current, clip.Rect, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            if (generation != _expansionGeneration)
            {
                return;
            }

            if (expanded)
            {
                ControlsPanel.IsHitTestVisible = true;
            }
            else
            {
                SetReservesExpandedArea(false);
            }
        };
        clip.BeginAnimation(RectangleGeometry.RectProperty, animation);
        _expansionSlide.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(currentSlide, _expansionSlide.Y, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            });
    }

    private static void AnimateButton(UIElement button, bool visible, TimeSpan delay)
    {
        var transform = (TranslateTransform)button.RenderTransform;
        var opacity = button.Opacity;
        var offset = transform.Y;
        button.Opacity = visible ? 1 : 0;
        transform.Y = visible ? 0 : ButtonRevealOffset;
        // Hiding is quick and in step; only the reveal is staggered.
        var start = visible ? delay : TimeSpan.Zero;
        var duration = TimeSpan.FromMilliseconds(visible ? 160 : 100);
        button.BeginAnimation(OpacityProperty, CreateDelayedAnimation(opacity, button.Opacity, start, duration));
        transform.BeginAnimation(
            TranslateTransform.YProperty, CreateDelayedAnimation(offset, transform.Y, start, duration));
    }

    // Holds the current value through the delay, which BeginTime would not.
    private static DoubleAnimationUsingKeyFrames CreateDelayedAnimation(
        double from, double to, TimeSpan delay, TimeSpan duration)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(delay)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(
            to, KeyTime.FromTimeSpan(delay + duration), new CubicEase { EasingMode = EasingMode.EaseOut }));
        return animation;
    }

    private void SetReservesExpandedArea(bool value)
    {
        if (_reservesExpandedArea == value)
        {
            return;
        }

        _reservesExpandedArea = value;
        if (_animationLayout is AnimationLayout layout &&
            _placementAnimation.GetPosition(_placementClock.Elapsed) is PixelPoint position &&
            !ApplyPlacement(AlongTaskbar(position, layout.Host), layout))
        {
            DetachAndHide();
        }
    }

    /// <summary>Returns to the bare cover at once, for when the widget hides or changes layout.</summary>
    private void ResetExpansion()
    {
        _hoverTimer.Stop();
        _hasRoomToExpand = false;
        _reservesExpandedArea = false;
        _expansionGeneration++;
        if (_isVertical && !_isPointerOver)
        {
            // The stopped timer would have cleared the hover background.
            SetRootBackground(_idleBackgroundColor, animate: false);
        }
        if (!_isExpanded || _expansionClip is not { } clip)
        {
            return;
        }

        _isExpanded = false;
        ControlsPanel.IsHitTestVisible = false;
        clip.BeginAnimation(RectangleGeometry.RectProperty, null);
        clip.Rect = CollapsedClip;
        _expansionSlide.BeginAnimation(TranslateTransform.YProperty, null);
        _expansionSlide.Y = _metrics.VerticalControlsHeight;
        foreach (var button in new[] { PreviousButton, PlayPauseButton, NextButton })
        {
            button.BeginAnimation(OpacityProperty, null);
            button.Opacity = 0;
            var transform = (TranslateTransform)button.RenderTransform;
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = ButtonRevealOffset;
        }
    }

    /// <summary>
    /// The lower edge of everything on the app side of a vertical taskbar. A widgets button in the
    /// lower half belongs to the tray side, where it is an anchor instead.
    /// </summary>
    private static int? FindIconsBottom(AutomationElement root, PixelRect frame, PixelRect? widgets)
    {
        var icons = root.FindAll(
            TreeScope.Descendants,
            new OrCondition(
                new PropertyCondition(
                    AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SearchButton"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskViewButton")));
        int? bottom = widgets is { IsEmpty: false } button && button.CenterY < frame.CenterY
            ? button.Bottom
            : null;
        foreach (AutomationElement icon in icons)
        {
            var bounds = icon.Current.BoundingRectangle;
            if (!bounds.IsEmpty)
            {
                bottom = Math.Max(bottom ?? int.MinValue, (int)Math.Round(bounds.Bottom));
            }
        }
        return bottom;
    }
}
