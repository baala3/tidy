using Tidy.Core.Apps;

namespace Tidy.Core.AppUpdates;

/// <summary>The decisions about an update that don't need winget, kept apart so they can be tested.</summary>
internal static class UpdateRules
{
    /// <summary>
    /// The installed app is the package: winget installed it from that same source and keeps
    /// track of it, or one of the package's versions lists one of the app's key names or
    /// package family names. <paramref name="versionCodes"/> is read lazily, so the first
    /// version that matches ends the search.
    /// </summary>
    public static bool IsExactMatch(bool installedFromSource, IReadOnlyCollection<string> installedCodes, IEnumerable<IEnumerable<string>> versionCodes)
    {
        if (installedFromSource) return true;
        if (installedCodes.Count == 0) return false;
        var installed = installedCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return versionCodes.Any(codes => codes.Any(installed.Contains));
    }

    /// <summary>
    /// The installer asks Windows for administrator permission: it says it needs it or raises
    /// itself, or it installs for everyone on the PC. Store-style packages install per user.
    /// </summary>
    public static bool NeedsAdministrator(string installerType, bool forEveryone, bool elevationRequired) =>
        elevationRequired || (forEveryone && !IsMsix(installerType));

    public static SelfUpdate SelfUpdateOf(AppCatalog catalog, string packageId, string installerType, string? installLocation, Func<bool> isStoreSigned)
    {
        if (catalog.UpdatesItself(packageId)) return SelfUpdate.App;
        if (IsMsix(installerType) && isStoreSigned()) return SelfUpdate.Store;
        return installLocation is { Length: > 0 } location && IsSquirrelApp(location) ? SelfUpdate.App : SelfUpdate.None;
    }

    /// <summary>
    /// Squirrel, which most Electron apps install with, keeps <c>Update.exe</c> beside the
    /// <c>app-1.2.3</c> folders and updates the app in the background.
    /// </summary>
    public static bool IsSquirrelApp(string installLocation)
    {
        try
        {
            var folder = new DirectoryInfo(installLocation);
            // The registered location is the root, or one of its app-x.y.z folders.
            if (folder.Name.StartsWith("app-", StringComparison.OrdinalIgnoreCase) && folder.Parent is { } parent) folder = parent;
            return File.Exists(Path.Combine(folder.FullName, "Update.exe")) &&
                folder.EnumerateDirectories("app-*").Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsMsix(string installerType) =>
        installerType.Equals("msix", StringComparison.OrdinalIgnoreCase) || installerType.Equals("appx", StringComparison.OrdinalIgnoreCase);
}
