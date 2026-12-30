namespace Lyrider.TaskbarWidget;

/// <summary>
/// The widget's sizes in logical pixels for one taskbar thickness. Thickness runs across the bar:
/// the widget's height on a horizontal taskbar, its width on a vertical one.
/// </summary>
public sealed record TaskbarWidgetMetrics
{
    private const double TaskbarMargin = 2;

    public static TaskbarWidgetMetrics Standard { get; } = new()
    {
        Thickness = 40,
        ArtworkSize = 36,
        PlaceholderFontSize = 20,
        IsSingleLine = false,
        TextHeight = 35,
        ButtonHeight = 32,
        VerticalButtonWidth = 32,
        ButtonIconSize = 16
    };

    /// <summary>For the 32 px taskbar that Windows shows with small taskbar buttons.</summary>
    public static TaskbarWidgetMetrics Compact { get; } = new()
    {
        Thickness = 28,
        ArtworkSize = 24,
        PlaceholderFontSize = 14,
        IsSingleLine = true,
        TextHeight = 19,
        ButtonHeight = 24,
        VerticalButtonWidth = 24,
        ButtonIconSize = 14
    };

    public required double Thickness { get; init; }

    public required double ArtworkSize { get; init; }

    public required double PlaceholderFontSize { get; init; }

    /// <summary>Drops the secondary line, so the primary one keeps its readable size.</summary>
    public required bool IsSingleLine { get; init; }

    public required double TextHeight { get; init; }

    public required double ButtonHeight { get; init; }

    public required double VerticalButtonWidth { get; init; }

    public required double ButtonIconSize { get; init; }

    public double ArtworkColumnWidth => ArtworkSize + 4;

    /// <summary>Three buttons with the same margin above and below as on both sides.</summary>
    public double VerticalControlsHeight => 3 * ButtonHeight + Thickness - VerticalButtonWidth;

    public double VerticalExpandedHeight => Thickness + VerticalControlsHeight;

    /// <summary>The standard sizes wherever they fit, otherwise the compact ones.</summary>
    public static TaskbarWidgetMetrics ForTaskbarThickness(double logicalThickness) =>
        logicalThickness >= Standard.Thickness + 2 * TaskbarMargin ? Standard : Compact;
}
