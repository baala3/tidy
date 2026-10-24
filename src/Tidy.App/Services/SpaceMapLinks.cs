using Tidy.Core.Platform;

namespace Tidy.App.Services;

/// <summary>A place on the Space Map that one of Tidy's pages already knows how to deal with.</summary>
/// <param name="Tag">The page to open, or <see cref="SpaceMapLinks.RecycleBinTag"/>.</param>
/// <param name="Label">The page's name, as the sidebar shows it.</param>
/// <param name="Brush">Its color on the Overview chart, so the map uses the same colors.</param>
public sealed record SpaceLink(string Tag, string Label, string Brush);

/// <summary>
/// Matches Space Map entries to what Tidy's other scans found: a folder App Caches lists, a
/// stale project, a WSL disk. The map links to that page instead of offering anything itself,
/// so removals always go through the page that knows what's safe.
/// </summary>
public sealed class SpaceMapLinks
{
    public const string RecycleBinTag = "recycle";

    private static readonly SpaceLink Caches = new("caches", "App Caches", "ChartAppCachesTileBrush");
    private static readonly SpaceLink Dev = new("dev", "Dev Tools", "ChartDevToolsTileBrush");
    private static readonly SpaceLink Windows = new("windows", "Windows", "ChartWindowsTileBrush");
    private static readonly SpaceLink VirtualDisks = new("wsl", "WSL & Docker", "ChartVirtualDisksTileBrush");
    private static readonly SpaceLink Large = new("large", "Large Files", "ChartLargeFilesTileBrush");
    private static readonly SpaceLink Apps = new("apps", "Apps", "ChartAppsTileBrush");
    private static readonly SpaceLink OneDrive = new("onedrive", "OneDrive", "ChartOneDriveTileBrush");
    private static readonly SpaceLink Installers = new("installers", "Installers", "ChartLargeFilesTileBrush");
    private static readonly SpaceLink Leftovers = new("leftovers", "Leftovers", "ChartAppsTileBrush");
    private static readonly SpaceLink RecycleBin = new(RecycleBinTag, "Recycle Bin", "ChartEverythingElseBrush");

    private readonly Dictionary<string, SpaceLink> _byPath = new(PathUtil.Comparer);

    public static SpaceMapLinks From(AppState state)
    {
        var links = new SpaceMapLinks();
        // Most specific first: a path two pages know keeps the first one's link.
        foreach (var item in state.AppCacheItems) links.AddAll(item.Item.Paths, Caches);
        foreach (var item in state.DevToolItems) links.AddAll(item.Item.Paths, Dev);
        foreach (var disk in state.VirtualDisks) links.Add(disk.Disk.Path, VirtualDisks);
        foreach (var leftover in state.Leftovers) links.Add(leftover.Path, Leftovers);
        foreach (var installer in state.Installers) links.Add(installer.Path, Installers);
        foreach (var file in state.LargeFiles) links.Add(file.Path, Large);
        foreach (var root in state.OneDrivePolicy.Roots) links.Add(root, OneDrive);
        foreach (var app in state.Apps) links.Add(app.App.InstallLocation, Apps);

        // What the Windows page's cleanups shrink: Disk Cleanup takes no paths, but these are where they work.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = Path.GetPathRoot(windows) ?? @"C:\";
        links.AddAll(
        [
            Path.Combine(windows, "WinSxS"),
            Path.Combine(windows, "SoftwareDistribution", "Download"),
            Path.Combine(windows, "System32", "DriverStore", "FileRepository"),
            Path.Combine(windows, "MEMORY.DMP"),
            Path.Combine(windows, "Minidump"),
            Path.Combine(windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization"),
            Path.Combine(system, "Windows.old"),
            Path.Combine(system, "$Windows.~BT"),
            Path.Combine(system, "$Windows.~WS"),
        ], Windows);
        foreach (var drive in DriveInfo.GetDrives()) links.Add(Path.Combine(drive.Name, "$Recycle.Bin"), RecycleBin);
        return links;
    }

    public SpaceLink? For(string path) => _byPath.GetValueOrDefault(path);

    private void AddAll(IEnumerable<string> paths, SpaceLink link)
    {
        foreach (var path in paths) Add(path, link);
    }

    private void Add(string? path, SpaceLink link)
    {
        if (PathUtil.Normalize(path) is { } normalized) _byPath.TryAdd(normalized, link);
    }
}
