namespace Tidy.Core.AppUpdates;

public enum SelfUpdate
{
    /// <summary>Only an update from outside, like winget's, brings it up to date.</summary>
    None,
    /// <summary>The app has its own updater, like a browser, Steam or most Electron apps.</summary>
    App,
    /// <summary>A Microsoft Store app: the Store keeps it up to date.</summary>
    Store,
}

/// <summary>An installed app winget has a newer version of.</summary>
public sealed record AppUpdate
{
    /// <summary>winget's package id, like <c>AutoHotkey.AutoHotkey</c>.</summary>
    public required string PackageId { get; init; }
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public required string InstalledVersion { get; init; }
    public required string AvailableVersion { get; init; }
    /// <summary>The winget source the new version comes from, like <c>winget</c>.</summary>
    public required string Source { get; init; }
    /// <summary>
    /// What identifies the installed app: its Settings → Apps key names (MSI product codes and
    /// the like) and Store package family names, lowercase as winget reports them.
    /// </summary>
    public IReadOnlyList<string> InstalledCodes { get; init; } = [];
    /// <summary>
    /// The package lists one of <see cref="InstalledCodes"/>. Otherwise winget matched the app by
    /// its name and publisher only, which can point at a different app, so it isn't offered.
    /// </summary>
    public bool IsExactMatch { get; init; }
    /// <summary>winget has an installer of the new version for this PC.</summary>
    public bool HasInstaller { get; init; }
    public SelfUpdate SelfUpdate { get; init; }
    public bool NeedsAdministrator { get; init; }
    public string? InstallLocation { get; init; }
    public string? ReleaseNotesUrl { get; init; }

    public bool IsOffered => IsExactMatch && HasInstaller;

    /// <summary>Why it can't be updated from Tidy, or null when it can.</summary>
    public string? NotOfferedReason =>
        !IsExactMatch ? "winget matched it by name only, so the update could be for a different app. Update it from the app itself."
        : !HasInstaller ? "winget has no installer of the new version for this PC."
        : null;
}

public enum UpdateStage
{
    Waiting,
    Downloading,
    Installing,
    Finishing,
}

/// <summary>How far one update has got. <see cref="Fraction"/> is known only while winget downloads.</summary>
public readonly record struct UpdateProgress(UpdateStage Stage, double? Fraction);

public sealed record AppUpdateResult(AppUpdate Update, bool Updated, string? Problem, bool NeedsRestart = false);

/// <summary>The outcome of asking winget what can be updated.</summary>
public sealed record UpdateCheck
{
    public IReadOnlyList<AppUpdate> Updates { get; init; } = [];
    /// <summary>winget, part of App Installer, isn't installed or is too old for Tidy to use.</summary>
    public bool WingetMissing { get; init; }
    /// <summary>Why the check failed, or null.</summary>
    public string? Problem { get; init; }
}
