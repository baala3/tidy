using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using Tidy.Core.Apps;
using StorePackages = Windows.Management.Deployment.PackageManager;

namespace Tidy.Core.AppUpdates;

/// <summary>
/// Finds and applies app updates through winget's own COM API, the one Dev Home and the
/// WinGet PowerShell module use, so there is no command output to parse. winget talks to its
/// sources itself; Tidy sends nothing anywhere. The Microsoft Store source is left out,
/// because the Store keeps its own apps up to date.
/// </summary>
public sealed class WingetUpdates(AppCatalog catalog)
{
    /// <summary>App Installer's page in the Microsoft Store, which brings winget.</summary>
    public const string AppInstallerStoreUrl = "ms-windows-store://pdp/?ProductId=9NBLGGH4NNS1";

    public UpdateCheck Check(CancellationToken cancellation = default)
    {
        try
        {
            var (packages, problem) = Connect(new PackageManager());
            if (packages is null) return new UpdateCheck { Problem = problem };
            var found = packages.FindPackages(new FindPackagesOptions());
            if (found.Status != FindPackagesResultStatus.Ok) return new UpdateCheck { Problem = $"winget couldn't list your apps ({found.Status})." };
            var updates = new List<AppUpdate>();
            foreach (var match in Items(found.Matches))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Read(match.CatalogPackage) is { } update) updates.Add(update);
            }
            return new UpdateCheck { Updates = updates.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList() };
        }
        catch (Exception e) when (IsMissing(e))
        {
            return new UpdateCheck { WingetMissing = true };
        }
        catch (COMException e)
        {
            return new UpdateCheck { Problem = $"winget stopped while checking (0x{e.HResult:X8}). Try again." };
        }
    }

    /// <summary>
    /// Updates one app, silently where its installer allows. The package is looked up again
    /// first, so what runs is still an exact match and still newer than what is installed.
    /// </summary>
    public async Task<AppUpdateResult> UpdateAsync(AppUpdate update, IProgress<UpdateProgress> progress, CancellationToken cancellation = default)
    {
        try
        {
            var manager = new PackageManager();
            var (packages, problem) = Connect(manager);
            if (packages is null) return new AppUpdateResult(update, false, problem);
            var options = new FindPackagesOptions();
            options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id, Option = PackageFieldMatchOption.Equals, Value = update.PackageId });
            var found = packages.FindPackages(options);
            var package = Items(found.Matches).Select(m => m.CatalogPackage)
                .FirstOrDefault(p => p.InstalledVersion is { } installed && Codes(installed).Intersect(update.InstalledCodes, StringComparer.OrdinalIgnoreCase).Any());
            if (package is null) return new AppUpdateResult(update, false, "It isn't installed anymore.");
            var current = Read(package);
            if (current is null) return new AppUpdateResult(update, true, null);
            if (current.NotOfferedReason is { } reason) return new AppUpdateResult(update, false, reason);

            var install = InstallOptionsFor(package.InstalledVersion);
            install.PackageInstallMode = PackageInstallMode.Silent;
            // As `winget upgrade --accept-package-agreements` does: installing the app accepted them once already.
            install.AcceptPackageAgreements = true;
            var result = await manager.UpgradePackageAsync(package, install)
                .AsTask(cancellation, new Progress<InstallProgress>(p => progress.Report(ProgressOf(p))));
            return ResultOf(current, result);
        }
        catch (Exception e) when (IsMissing(e))
        {
            return new AppUpdateResult(update, false, "winget isn't available anymore.");
        }
        catch (COMException e)
        {
            return new AppUpdateResult(update, false, $"winget couldn't update it (0x{e.HResult:X8}).");
        }
    }

    private static (PackageCatalog? Catalog, string? Problem) Connect(PackageManager manager)
    {
        var store = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.MicrosoftStore).Info.Id;
        var options = new CreateCompositePackageCatalogOptions { CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs };
        foreach (var source in Items(manager.GetPackageCatalogs()))
        {
            if (source.Info.Id != store) options.Catalogs.Add(source);
        }
        var connected = manager.CreateCompositePackageCatalog(options).Connect();
        return connected.Status == ConnectResultStatus.Ok
            ? (connected.PackageCatalog, null)
            : (null, "winget couldn't reach its sources. Check your internet connection and try again.");
    }

    /// <summary>An update for an installed package, or null when it's up to date or its version is unknown.</summary>
    private AppUpdate? Read(CatalogPackage package)
    {
        if (!package.IsUpdateAvailable || package.InstalledVersion is not { } installed || package.DefaultInstallVersion is not { } available) return null;
        // `winget upgrade` leaves these out too: there's no telling whether the new version is newer.
        if (installed.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return null;

        var codes = Codes(installed);
        var type = installed.GetMetadata(PackageVersionMetadataField.InstallerType);
        var location = NonEmpty(installed.GetMetadata(PackageVersionMetadataField.InstalledLocation));
        var installer = available.GetApplicableInstaller(InstallOptionsFor(installed));
        var metadata = available.GetCatalogPackageMetadata();
        return new AppUpdate
        {
            PackageId = package.Id,
            Name = NonEmpty(installed.DisplayName) ?? package.Name,
            Publisher = NonEmpty(installed.GetMetadata(PackageVersionMetadataField.PublisherDisplayName)) ?? metadata.Publisher ?? "",
            InstalledVersion = installed.Version,
            AvailableVersion = available.Version,
            Source = available.PackageCatalog.Info.Name,
            InstalledCodes = codes,
            // winget's own record of installing it says which source it came from; other apps carry none.
            IsExactMatch = UpdateRules.IsExactMatch(installed.PackageCatalog?.Info.Id == available.PackageCatalog.Info.Id,
                codes, VersionsNewestFirst(package, available).Select(Codes)),
            HasInstaller = installer is not null,
            SelfUpdate = UpdateRules.SelfUpdateOf(catalog, package.Id, type, location, () => IsStoreSigned(installed)),
            NeedsAdministrator = installer is not null && UpdateRules.NeedsAdministrator(
                installer.InstallerType.ToString(),
                installer.Scope == PackageInstallerScope.System,
                installer.ElevationRequirement is ElevationRequirement.ElevationRequired or ElevationRequirement.ElevatesSelf),
            InstallLocation = location,
            ReleaseNotesUrl = NonEmpty(metadata.ReleaseNotesUrl),
        };
    }

    /// <summary>The version that would be installed first, as it is the likeliest to list the app, then the rest.</summary>
    private static IEnumerable<PackageVersionInfo> VersionsNewestFirst(CatalogPackage package, PackageVersionInfo available)
    {
        yield return available;
        foreach (var id in Items(package.AvailableVersions))
        {
            if (id.Version != available.Version || id.PackageCatalogId != available.PackageCatalog.Info.Id) yield return package.GetPackageVersionInfo(id);
        }
    }

    /// <summary>Picks the installer the way `winget upgrade` does: for the scope the app is installed in.</summary>
    private static InstallOptions InstallOptionsFor(PackageVersionInfo installed) => new()
    {
        PackageInstallScope = installed.GetMetadata(PackageVersionMetadataField.InstalledScope) switch
        {
            "System" => PackageInstallScope.SystemOrUnknown,
            "User" => PackageInstallScope.UserOrUnknown,
            _ => PackageInstallScope.Any,
        },
    };

    private static List<string> Codes(PackageVersionInfo version) =>
        [.. Items(version.ProductCodes), .. Items(version.PackageFamilyNames)];

    private static bool IsStoreSigned(PackageVersionInfo installed)
    {
        try
        {
            var store = new StorePackages();
            return Items(installed.PackageFamilyNames).Any(family =>
                store.FindPackagesForUser(string.Empty, family).Any(p => p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.Store));
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static UpdateProgress ProgressOf(InstallProgress progress) => progress.State switch
    {
        PackageInstallProgressState.Queued => new UpdateProgress(UpdateStage.Waiting, null),
        PackageInstallProgressState.Downloading => new UpdateProgress(UpdateStage.Downloading, progress.BytesRequired > 0 ? progress.DownloadProgress : null),
        PackageInstallProgressState.Installing => new UpdateProgress(UpdateStage.Installing, null),
        _ => new UpdateProgress(UpdateStage.Finishing, null),
    };

    internal static AppUpdateResult ResultOf(AppUpdate update, InstallResult result) =>
        ResultOf(update, result.Status, result.ExtendedErrorCode?.HResult ?? 0, result.Status == InstallResultStatus.InstallError ? result.InstallerErrorCode : 0, result.RebootRequired);

    internal static AppUpdateResult ResultOf(AppUpdate update, InstallResultStatus status, int errorCode, uint installerCode, bool rebootRequired)
    {
        string? problem = status switch
        {
            InstallResultStatus.Ok => null,
            InstallResultStatus.BlockedByPolicy => "A policy on this PC blocks winget from updating it.",
            InstallResultStatus.DownloadError => "The download failed. Check your internet connection and try again.",
            InstallResultStatus.NoApplicableInstallers or InstallResultStatus.NoApplicableUpgrade => "winget has no installer of the new version for this PC.",
            InstallResultStatus.InstallError when installerCode is 1223 or 1602 || errorCode == ErrorCancelled =>
                "Cancelled: Windows asked for permission and it was declined.",
            InstallResultStatus.InstallError when installerCode == 1618 => "Another installation was running. Try again once it has finished.",
            InstallResultStatus.InstallError => $"Its installer stopped with code {installerCode}. If the app is open, close it and try again.",
            _ => $"winget couldn't update it ({status}, 0x{errorCode:X8}).",
        };
        return new AppUpdateResult(update, problem is null, problem, rebootRequired);
    }

    /// <summary>HRESULT_FROM_WIN32(ERROR_CANCELLED), which a declined permission prompt comes back as.</summary>
    private const int ErrorCancelled = unchecked((int)0x800704C7);

    /// <summary>The winget COM server isn't registered, or is too old to have what Tidy calls.</summary>
    private static bool IsMissing(Exception e) => e is COMException { HResult: unchecked((int)0x80040154) or unchecked((int)0x80070002) or unchecked((int)0x80040111) }
        or InvalidCastException or EntryPointNotFoundException or FileNotFoundException or DllNotFoundException;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// The out-of-process collections winget returns don't support enumeration across the
    /// process boundary, so they are read by index.
    /// </summary>
    private static IEnumerable<T> Items<T>(IReadOnlyList<T> list)
    {
        for (var i = 0; i < list.Count; i++) yield return list[i];
    }
}
