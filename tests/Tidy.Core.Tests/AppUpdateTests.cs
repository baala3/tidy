using Microsoft.Management.Deployment;
using Tidy.Core.Apps;
using Tidy.Core.AppUpdates;

namespace Tidy.Core.Tests;

public class AppUpdateTests
{
    private static readonly AppCatalog Catalog = AppCatalog.Default;

    private static readonly AppUpdate Update = new()
    {
        PackageId = "AutoHotkey.AutoHotkey",
        Name = "AutoHotkey",
        InstalledVersion = "2.0.30",
        AvailableVersion = "2.0.31",
        Source = "winget",
        IsExactMatch = true,
        HasInstaller = true,
    };

    [Fact]
    public void AMatchingKeyNameInAnyVersionIsExact()
    {
        // An MSI gets a new product code with each release, so the installed one is listed only by its own, older version.
        Assert.True(UpdateRules.IsExactMatch(false, ["{91EE571B-0E8A-4C65-9EAF-2E2F5FC60C00}"],
            [["{0e3bb569-69d6-4c34-bff9-c2f81db5e5f0}"], ["{91ee571b-0e8a-4c65-9eaf-2e2f5fc60c00}"]]));
        Assert.True(UpdateRules.IsExactMatch(false, ["microsoft.windowsterminal_8wekyb3d8bbwe"], [["microsoft.windowsterminal_8wekyb3d8bbwe"]]));
    }

    [Fact]
    public void AnAppWingetInstalledFromTheSameSourceIsExact() =>
        // A portable app's key name is winget's own, like jqlang.jq_Microsoft.Winget.Source_8wekyb3d8bbwe, which no manifest lists.
        Assert.True(UpdateRules.IsExactMatch(true, ["jqlang.jq_microsoft.winget.source_8wekyb3d8bbwe"], [["jq"]]));

    [Fact]
    public void AMatchByNameOnlyIsNotExact()
    {
        Assert.False(UpdateRules.IsExactMatch(false, ["docker desktop"], [[], ["{25a22564-47c2-4b7d-ac1f-c000fe492695}"]]));
        Assert.False(UpdateRules.IsExactMatch(false, [], [["anything"]]));
    }

    [Fact]
    public void TheExactMatchSearchStopsAtTheFirstMatch()
    {
        var read = 0;
        IEnumerable<IEnumerable<string>> Versions()
        {
            for (var i = 0; i < 100; i++)
            {
                read++;
                yield return [i == 1 ? "warp-terminal-stable_is1" : $"other-{i}"];
            }
        }
        Assert.True(UpdateRules.IsExactMatch(false, ["warp-terminal-stable_is1"], Versions()));
        Assert.Equal(2, read);
        Assert.True(UpdateRules.IsExactMatch(true, ["warp-terminal-stable_is1"], Versions()));
        Assert.Equal(2, read);
    }

    [Theory]
    [InlineData("Exe", true, false, true)]
    [InlineData("Inno", false, true, true)]
    [InlineData("Exe", false, false, false)]
    [InlineData("Msix", true, false, false)]
    [InlineData("Msix", false, true, true)]
    public void AdministratorIsNeededForEveryoneOrWhenTheInstallerSaysSo(string type, bool forEveryone, bool elevation, bool expected) =>
        Assert.Equal(expected, UpdateRules.NeedsAdministrator(type, forEveryone, elevation));

    [Theory]
    [InlineData("Google.Chrome", true)]
    [InlineData("Google.Chrome.Beta", true)]
    [InlineData("valve.steam", true)]
    [InlineData("Opera.OperaGX", true)]
    [InlineData("Google.ChromeRemoteDesktopHost", false)]
    [InlineData("AutoHotkey.AutoHotkey", false)]
    public void TheCatalogNamesAppsThatUpdateThemselves(string id, bool expected) => Assert.Equal(expected, Catalog.UpdatesItself(id));

    [Fact]
    public void StoreSignedPackagesAreKeptUpToDateByTheStore()
    {
        Assert.Equal(SelfUpdate.Store, UpdateRules.SelfUpdateOf(Catalog, "Microsoft.WindowsTerminal", "msix", null, () => true));
        Assert.Equal(SelfUpdate.None, UpdateRules.SelfUpdateOf(Catalog, "Microsoft.WindowsTerminal", "msix", null, () => false));
        Assert.Equal(SelfUpdate.None, UpdateRules.SelfUpdateOf(Catalog, "AutoHotkey.AutoHotkey", "exe", null, () => throw new InvalidOperationException("only asked for packages")));
        Assert.Equal(SelfUpdate.App, UpdateRules.SelfUpdateOf(Catalog, "Valve.Steam", "msix", null, () => true));
    }

    [Fact]
    public void SquirrelAppsUpdateThemselves()
    {
        using var profile = new FakeProfile();
        var root = Directory.CreateDirectory(Path.Combine(profile.Locations.LocalAppData, "Chatty")).FullName;
        var version = Directory.CreateDirectory(Path.Combine(root, "app-1.4.2")).FullName;
        Assert.False(UpdateRules.IsSquirrelApp(root));
        File.WriteAllText(Path.Combine(root, "Update.exe"), "");
        Assert.True(UpdateRules.IsSquirrelApp(root));
        Assert.True(UpdateRules.IsSquirrelApp(version));
        Assert.Equal(SelfUpdate.App, UpdateRules.SelfUpdateOf(Catalog, "Chatty.Chatty", "exe", root, () => false));
        Assert.False(UpdateRules.IsSquirrelApp(Path.Combine(root, "missing")));
    }

    [Fact]
    public void OnlyExactMatchesWithAnInstallerAreOffered()
    {
        Assert.True(Update.IsOffered);
        Assert.Null(Update.NotOfferedReason);
        Assert.False((Update with { IsExactMatch = false }).IsOffered);
        Assert.Contains("by name only", (Update with { IsExactMatch = false }).NotOfferedReason);
        Assert.Contains("no installer", (Update with { HasInstaller = false }).NotOfferedReason);
    }

    [Fact]
    public void ResultsSayWhatWentWrong()
    {
        Assert.True(WingetUpdates.ResultOf(Update, InstallResultStatus.Ok, 0, 0, false).Updated);
        Assert.True(WingetUpdates.ResultOf(Update, InstallResultStatus.Ok, 0, 0, true).NeedsRestart);
        Assert.StartsWith("Cancelled", WingetUpdates.ResultOf(Update, InstallResultStatus.InstallError, 0, 1223, false).Problem);
        Assert.StartsWith("Cancelled", WingetUpdates.ResultOf(Update, InstallResultStatus.InstallError, unchecked((int)0x800704C7), 0, false).Problem);
        Assert.Contains("code 5", WingetUpdates.ResultOf(Update, InstallResultStatus.InstallError, 0, 5, false).Problem);
        Assert.Contains("download", WingetUpdates.ResultOf(Update, InstallResultStatus.DownloadError, 0, 0, false).Problem);
        Assert.Contains("0x8A150001", WingetUpdates.ResultOf(Update, InstallResultStatus.InternalError, unchecked((int)0x8A150001), 0, false).Problem);
    }
}
