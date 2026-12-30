namespace Lyrider.TaskbarWidget;

public static class TaskbarPresentation
{
    public static bool ShouldShow(TaskbarPlaybackState state) =>
        state.IsAvailable && !string.IsNullOrWhiteSpace(state.Title);

    public static string GetPlayPauseGlyph(bool isPlaying) =>
        isPlaying ? "\uE769" : "\uE768";

    /// <summary>
    /// The visible text. A single line has no room for a translation or the next lyric, so it only
    /// shows the current one, and puts artist and title together when there is none.
    /// </summary>
    public static TaskbarDisplayText GetDisplayText(TaskbarPlaybackState state, bool singleLine = false)
    {
        if (!string.IsNullOrWhiteSpace(state.CurrentLyric))
        {
            return new TaskbarDisplayText(
                state.CurrentLyric.Trim(),
                singleLine ? string.Empty : state.SecondaryLyric?.Trim() ?? string.Empty);
        }

        if (singleLine)
        {
            return new TaskbarDisplayText(
                string.IsNullOrWhiteSpace(state.Artist) ? state.Title : $"{state.Artist} - {state.Title}",
                string.Empty);
        }

        return new TaskbarDisplayText(state.Title, state.Artist);
    }

    public static string? SelectSecondaryLyric(
        bool showTranslation,
        string? translation,
        string? nextLyric) =>
        showTranslation && !string.IsNullOrWhiteSpace(translation)
            ? translation
            : nextLyric;

    public static double CalculateMarqueeDistance(double contentWidth, double viewportWidth) =>
        Math.Max(0, contentWidth - viewportWidth);

    /// <summary>
    /// The mirrored layout only applies to an icon-left taskbar, where the widget anchors to the
    /// notification area instead of the widgets button, so its content should hug the right edge.
    /// </summary>
    public static bool UseRightAlignedLayout(bool rightAlignEnabled, TaskbarAlignment alignment) =>
        rightAlignEnabled && alignment == TaskbarAlignment.Left;

    /// <summary>Horizontal offset that puts text narrower than the viewport against its right edge.</summary>
    public static double CalculateRightAlignedOffset(double contentWidth, double viewportWidth) =>
        Math.Max(0, viewportWidth - contentWidth);

    internal static double CalculateMarqueeContentWidth(
        double primaryWidth,
        double secondaryWidth,
        bool synchronizeSecondary) =>
        Math.Max(0, synchronizeSecondary
            ? Math.Max(primaryWidth, secondaryWidth)
            : primaryWidth);

    internal static bool ShouldSynchronizeMarquee(TaskbarPlaybackState state, bool singleLine = false) =>
        !singleLine &&
        state.SecondaryLyricIsTranslation &&
        !string.IsNullOrWhiteSpace(state.CurrentLyric) &&
        !string.IsNullOrWhiteSpace(state.SecondaryLyric);

    public static double CalculateMarqueeCycleDistance(double contentWidth, double gap) =>
        Math.Max(0, contentWidth) + Math.Max(0, gap);

    public static int GetLyricTransitionDirection(
        TaskbarPlaybackState previous,
        TaskbarPlaybackState current)
    {
        if (previous.CurrentLyricIndex is not int previousIndex ||
            current.CurrentLyricIndex is not int currentIndex ||
            previousIndex == currentIndex ||
            string.IsNullOrWhiteSpace(previous.CurrentLyric) ||
            string.IsNullOrWhiteSpace(current.CurrentLyric) ||
            !string.Equals(previous.Title, current.Title, StringComparison.Ordinal) ||
            !string.Equals(previous.Artist, current.Artist, StringComparison.Ordinal))
        {
            return 0;
        }

        return currentIndex > previousIndex ? 1 : -1;
    }

    /// <summary>
    /// Direction for sliding the displayed text: lyric lines move with the song position, and any
    /// other change of visible text (a new track, lyrics appearing or disappearing) moves up.
    /// Returns 0 when nothing visible changed or the widget was not shown before.
    /// </summary>
    public static int GetTextTransitionDirection(
        TaskbarPlaybackState previous,
        TaskbarPlaybackState current,
        bool singleLine = false)
    {
        var lyricDirection = GetLyricTransitionDirection(previous, current);
        if (lyricDirection != 0)
        {
            return lyricDirection;
        }

        return ShouldShow(previous) && ShouldShow(current) &&
            GetDisplayText(previous, singleLine) != GetDisplayText(current, singleLine)
                ? 1
                : 0;
    }
}
