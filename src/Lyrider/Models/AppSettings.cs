using System.Text.Json.Serialization;
using Lyrider.TaskbarWidget;

namespace Lyrider.Models;

public sealed class AppSettings
{
    public const string DefaultApiBaseUrl = "http://localhost:10767/";

    public string ApiBaseUrl { get; set; } = DefaultApiBaseUrl;

    public string Theme { get; set; } = "Dark";

    public string Language { get; set; } = "System";

    public double LyricFontSize { get; set; } = 42;

    public bool ConvertTraditionalLyricsToSimplified { get; set; }

    public string LyricsSource { get; set; } = nameof(global::Lyrider.Models.LyricsSource.Auto);

    public bool ShowLyricsTranslation { get; set; }

    public DesktopLyricsOptions DesktopLyrics { get; set; } = new();

    [JsonIgnore]
    public bool IncludeLyricsTranslation => ShowLyricsTranslation ||
        (DesktopLyrics.Enabled && DesktopLyrics.ShowTranslation);

    public bool TaskbarWidgetEnabled { get; set; }

    public bool ShowLyricsInTaskbar { get; set; } = true;

    /// <summary>
    /// Device name (\\.\DISPLAYn) of the monitor whose taskbar hosts the widget; null uses the
    /// primary taskbar, which is also the fallback while that monitor has no taskbar.
    /// </summary>
    public string? TaskbarMonitor { get; set; }

    /// <summary>
    /// Experimental: mirror the taskbar widget when the Windows taskbar aligns its icons to the
    /// left, so the lyrics sit right-aligned to the left of the artwork, which moves right.
    /// </summary>
    public bool RightAlignTaskbarLyrics { get; set; }

    /// <summary>
    /// Experimental: let the taskbar lyric and its translation scroll on their own widths instead
    /// of in step, so a line that fits stays still.
    /// </summary>
    public bool ScrollTaskbarLyricsIndependently { get; set; }

    /// <summary>
    /// Experimental: move the taskbar widget to another monitor's taskbar while an exclusive or
    /// borderless fullscreen program covers the primary monitor, and back once it is free.
    /// </summary>
    public bool MoveTaskbarWidgetOffFullscreen { get; set; }

    /// <summary>
    /// Experimental: quit Lyrider once a Cider process seen while it runs has exited.
    /// </summary>
    public bool ExitWithCider { get; set; }

    /// <summary>
    /// Experimental: let the taskbar and desktop lyrics skip leading title, artist and credit
    /// lines such as "作词：…". The main lyrics panel always shows every line.
    /// </summary>
    public bool SkipLeadingLyricCredits { get; set; }

    public bool StartSilently { get; set; }

    public bool MinimizeToTrayOnClose { get; set; }

    public bool HasCompletedOnboarding { get; set; }

    /// <summary>Lyrics cache folder; null uses %LOCALAPPDATA%\Lyrider\lyrics-data.</summary>
    public string? LyricsCacheDirectory { get; set; }

    /// <summary>
    /// How much of the artwork-coloured gradient shows behind the player, as a 0–1 fraction. Replaces
    /// the older backgroundOpacity, whose values were scaled for a dimmed cover and mean nothing here.
    /// </summary>
    public double BackgroundStrength { get; set; } = 1;

    public AppSettings Copy() => (AppSettings)MemberwiseClone();
}
