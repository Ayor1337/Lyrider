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
    /// Monitors whose taskbars show the widget: device names (\\.\DISPLAYn), or
    /// <see cref="TaskbarHostSelection.PrimaryMonitor"/>. The primary taskbar is also the fallback
    /// while none of them has a taskbar.
    /// </summary>
    public IReadOnlyList<string> SelectedTaskbarMonitors { get; set; } = [TaskbarHostSelection.PrimaryMonitor];

    /// <summary>The single monitor chosen in earlier versions; only read to migrate it on load.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TaskbarMonitor { get; set; }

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
