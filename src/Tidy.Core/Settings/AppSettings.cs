using System.Text.Json;
using System.Text.Json.Serialization;
using Tidy.Core.Photos;

namespace Tidy.Core.Settings;

public enum AppearanceMode
{
    System,
    Light,
    Dark,
}

/// <summary>How often Tidy cleans caches by itself, from a scheduled task.</summary>
public enum CleanSchedule
{
    Off,
    Weekly,
    Monthly,
}

/// <summary>User preferences, stored as JSON in Tidy's own AppData folder.</summary>
public sealed class AppSettings
{
    public static readonly int[] StaleOptionsDays = [30, 90, 180, 365, 730, 0];
    public const int DefaultStaleDays = 180;

    public AppearanceMode Appearance { get; set; } = AppearanceMode.System;

    /// <summary>"Consider stale after", in days. Zero shows every project.</summary>
    public int StaleDays { get; set; } = DefaultStaleDays;

    /// <summary>Ask GitHub for a newer Tidy when the app opens and once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Clean the caches marked Safe to Clean on a schedule. Off until the user turns it on.</summary>
    public CleanSchedule AutoClean { get; set; } = CleanSchedule.Off;

    /// <summary>Automatic cleaning was turned off because this PC no longer has Pro. Settings says so until it's dismissed.</summary>
    public bool AutoCleanStoppedWithoutPro { get; set; }

    /// <summary>When the week of Pro started, the first time Tidy opened. Null until then.</summary>
    public DateTime? TrialStartedUtc { get; set; }

    /// <summary>Show a notification when the Windows or profile drive runs low on space.</summary>
    public bool LowSpaceAlerts { get; set; }

    /// <summary>How alike photos must look for Similar Photos and Messaging Apps to group them.</summary>
    public PhotoSimilarity PhotoSimilarity { get; set; } = PhotoSimilarity.Strict;

    /// <summary>Map whole NTFS drives by reading their file table, which asks for administrator permission each time.</summary>
    public bool SpaceMapFastScan { get; set; }

    /// <summary>Either needs Tidy's scheduled task, which runs <c>Tidy.exe --background</c> once an hour.</summary>
    [JsonIgnore]
    public bool NeedsBackgroundTask => AutoClean != CleanSchedule.Off || LowSpaceAlerts;

    public static AppSettings Load(string folder)
    {
        try
        {
            var file = Path.Combine(folder, "settings.json");
            if (!File.Exists(file)) return new AppSettings();
            var settings = JsonSerializer.Deserialize(File.ReadAllText(file), CoreJsonContext.Default.AppSettings) ?? new AppSettings();
            if (!StaleOptionsDays.Contains(settings.StaleDays)) settings.StaleDays = DefaultStaleDays;
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "settings.json");
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, CoreJsonContext.Default.AppSettings));
        File.Move(temp, file, overwrite: true);
    }
}
