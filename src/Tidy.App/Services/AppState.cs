using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Tidy.App.ViewModels;
using Tidy.Core.Apps;
using Tidy.Core.AppUpdates;
using Tidy.Core.Catalog;
using Tidy.Core.Deletion;
using Tidy.Core.Leftovers;
using Tidy.Core.Licensing;
using Tidy.Core.Models;
using Tidy.Core.Photos;
using Tidy.Core.Platform;
using Tidy.Core.Safety;
using Tidy.Core.Scanning;
using Tidy.Core.Scheduling;
using Tidy.Core.Settings;
using Tidy.Core.Startup;
using Tidy.Core.VirtualDisks;
using Tidy.Core.WindowsCleanup;

namespace Tidy.App.Services;

/// <summary>
/// Everything the app knows: scan results, what is selected, disk usage and settings.
/// Scans run off the UI thread and stream rows in as they are measured. Every removal
/// goes through <see cref="FileDeleter"/>, which re-checks each path against the policy.
/// </summary>
public sealed partial class AppState : ObservableObject
{
    private readonly DispatcherQueue _ui;
    private readonly FileDeleter _deleter;
    private readonly LeftoverScanner _leftoverScanner;
    private CancellationTokenSource? _cacheScan;
    private CancellationTokenSource? _projectScan;
    private CancellationTokenSource? _largeFileScan;
    private CancellationTokenSource? _duplicateScan;
    private CancellationTokenSource? _photoScan;
    private CancellationTokenSource? _installerScan;
    private CancellationTokenSource? _oneDriveScan;
    private CancellationTokenSource? _leftoverScan;

    public UserLocations Locations { get; }
    public DeletionSafetyPolicy Policy { get; }
    public LargeFilePolicy LargeFilePolicy { get; }
    public OneDrivePolicy OneDrivePolicy { get; }
    public AppSettings Settings { get; }

    public ObservableCollection<ItemViewModel> AppCacheItems { get; } = [];
    public ObservableCollection<ItemViewModel> DevToolItems { get; } = [];
    public BulkObservableCollection<LargeFileViewModel> LargeFiles { get; } = [];
    public BulkObservableCollection<AppViewModel> Apps { get; } = [];
    public BulkObservableCollection<DuplicateGroupViewModel> Duplicates { get; } = [];
    public BulkObservableCollection<InstallerViewModel> Installers { get; } = [];
    public BulkObservableCollection<LargeFileViewModel> OneDriveFiles { get; } = [];
    public BulkObservableCollection<VirtualDiskViewModel> VirtualDisks { get; } = [];
    public BulkObservableCollection<LeftoverViewModel> Leftovers { get; } = [];
    public BulkObservableCollection<StartupItemViewModel> Startup { get; } = [];
    public BulkObservableCollection<AppUpdateViewModel> AppUpdates { get; } = [];

    /// <summary>Every handler in the catalog, sized once the user checks with administrator rights.</summary>
    public IReadOnlyList<WindowsCleanupItemViewModel> WindowsItems { get; } =
        CleanupCatalog.Default.WindowsCleanup.Select(e => new WindowsCleanupItemViewModel(e)).ToList();

    [ObservableProperty] public partial bool IsScanningCaches { get; private set; }
    [ObservableProperty] public partial bool IsScanningProjects { get; private set; }
    [ObservableProperty] public partial bool IsScanningLargeFiles { get; private set; }
    [ObservableProperty] public partial bool IsScanningEverything { get; private set; }
    [ObservableProperty] public partial bool IsScanningApps { get; private set; }
    [ObservableProperty] public partial DateTime? AppsScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsLaunchTrackingEnabled { get; private set; } = true;
    [ObservableProperty] public partial bool IsCheckingAppUpdates { get; private set; }
    [ObservableProperty] public partial DateTime? AppUpdatesCheckedUtc { get; private set; }
    /// <summary>winget, part of App Installer, isn't installed or is too old.</summary>
    [ObservableProperty] public partial bool IsWingetMissing { get; private set; }
    /// <summary>Why the last update check failed, or null.</summary>
    [ObservableProperty] public partial string? AppUpdatesProblem { get; private set; }
    [ObservableProperty] public partial DateTime? CachesScannedUtc { get; private set; }
    [ObservableProperty] public partial DateTime? ProjectsScannedUtc { get; private set; }
    [ObservableProperty] public partial DateTime? LargeFilesScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsScanningDuplicates { get; private set; }
    [ObservableProperty] public partial DateTime? DuplicatesScannedUtc { get; private set; }
    [ObservableProperty] public partial DuplicateScanProgress DuplicatesProgress { get; private set; }
    [ObservableProperty] public partial PhotoLibrary Photos { get; private set; } = PhotoLibrary.Empty;
    [ObservableProperty] public partial bool IsScanningPhotos { get; private set; }
    [ObservableProperty] public partial DateTime? PhotosScannedUtc { get; private set; }
    [ObservableProperty] public partial PhotoScanProgress PhotosProgress { get; private set; }
    [ObservableProperty] public partial bool IsScanningInstallers { get; private set; }
    [ObservableProperty] public partial DateTime? InstallersScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsScanningLeftovers { get; private set; }
    [ObservableProperty] public partial DateTime? LeftoversScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsScanningStartup { get; private set; }
    [ObservableProperty] public partial bool IsMeasuringStartup { get; private set; }
    [ObservableProperty] public partial DateTime? StartupScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsCheckingSignIn { get; private set; }
    /// <summary>Windows' records of the last sign-in, once read with administrator permission.</summary>
    [ObservableProperty] public partial IReadOnlyList<SignInProcess>? SignInRecords { get; private set; }
    [ObservableProperty] public partial bool IsScanningOneDrive { get; private set; }
    [ObservableProperty] public partial DateTime? OneDriveScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsOneDriveRunning { get; private set; }
    [ObservableProperty] public partial bool IsScanningVirtualDisks { get; private set; }
    [ObservableProperty] public partial DateTime? VirtualDisksScannedUtc { get; private set; }
    [ObservableProperty] public partial bool IsCheckingWindows { get; private set; }
    [ObservableProperty] public partial bool IsCleaningWindows { get; private set; }
    [ObservableProperty] public partial DateTime? WindowsCheckedUtc { get; private set; }
    [ObservableProperty] public partial string WindowsProgress { get; private set; } = "";
    [ObservableProperty] public partial DiskUsage Disk { get; private set; }
    [ObservableProperty] public partial long RecycleBinBytes { get; private set; }

    /// <summary>Raised whenever totals change, so the Overview and sidebar redraw.</summary>
    public event EventHandler? TotalsChanged;

    public AppState(DispatcherQueue ui)
    {
        _ui = ui;
        Locations = UserLocations.Current();
        Policy = new DeletionSafetyPolicy(Locations);
        LargeFilePolicy = new LargeFilePolicy(Locations);
        OneDrivePolicy = new OneDrivePolicy(Locations);
        Settings = AppSettings.Load(Locations.TidyData);
        _leftoverScanner = new LeftoverScanner(Policy, AppCatalog.Default);
        _deleter = new FileDeleter(Policy, LargeFilePolicy, _leftoverScanner.Policy());
        Disk = DiskUsage.ForProfileDrive(Locations);
    }

    public bool IsScanningDevTools => IsScanningCaches || IsScanningProjects;

    public long AppCachesBytes => AppCacheItems.Sum(i => i.SizeBytes);
    public long AppCachesSafeBytes => AppCacheItems.Where(i => i.IsSafe).Sum(i => i.SizeBytes);
    public long DevToolsBytes => DevToolItems.Sum(i => i.SizeBytes);
    public long DevToolsSafeBytes => DevToolItems.Where(i => i.IsSafe).Sum(i => i.SizeBytes);
    public long LargeFilesBytes => LargeFiles.Sum(f => f.SizeBytes);
    public long AppsBytes => Apps.Sum(a => a.SizeBytes);
    public long DuplicatesBytes => Duplicates.Sum(g => g.WastedBytes);
    public long InstallersBytes => Installers.Sum(i => i.SizeBytes);
    public long LeftoversBytes => Leftovers.Sum(l => l.SizeBytes);
    public long OneDriveBytes => OneDriveFiles.Sum(f => f.SizeBytes);
    public long VirtualDisksBytes => VirtualDisks.Sum(d => d.Disk.FileBytes);
    public long VirtualDisksReclaimableBytes => VirtualDisks.Sum(d => d.Disk.KnownReclaimableBytes);
    public long WindowsBytes => WindowsItems.Sum(i => i.SizeBytes ?? 0);

    /// <summary>OneDrive is signed in on this PC, whether or not it's running.</summary>
    public bool HasOneDrive => OneDrivePolicy.Roots.Count > 0;

    public void SaveSettings() => Settings.Save(Locations.TidyData);

    /// <summary>How alike photos must look to be grouped. Saved as soon as it changes.</summary>
    public PhotoSimilarity PhotoSimilarity
    {
        get => Settings.PhotoSimilarity;
        set
        {
            if (Settings.PhotoSimilarity == value) return;
            Settings.PhotoSimilarity = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Creates Tidy's scheduled task when automatic cleaning or low space alerts are on, and
    /// removes it when both are off. Creating it again also points it at this copy of Tidy,
    /// in case the app moved. Returns why it failed, or null.
    /// </summary>
    /// <summary>Stops what this copy can no longer use, such as the schedule after Pro is removed. True if it stopped something.</summary>
    public async Task<bool> EnforceEntitlementsAsync(bool isPro)
    {
        if (!Entitlements.Enforce(Settings, isPro)) return false;
        SaveSettings();
        await ApplyBackgroundTaskAsync();
        return true;
    }

    public Task<string?> ApplyBackgroundTaskAsync()
    {
        var needed = Settings.NeedsBackgroundTask;
        return Task.Run(() => needed ? ScheduledTask.Register(Environment.ProcessPath!) : ScheduledTask.Unregister());
    }

    // MARK: Scanning

    /// <summary>Every category, one after another so the PC stays responsive.</summary>
    public async Task ScanEverythingAsync()
    {
        if (IsScanningEverything) return;
        IsScanningEverything = true;
        try
        {
            await ScanCachesAsync();
            await ScanVirtualDisksAsync();
            await ScanProjectsAsync();
            await ScanLargeFilesAsync();
            await ScanDuplicatesAsync();
            await ScanAppsAsync();
            await ScanInstallersAsync();
            await ScanLeftoversAsync();
            await ScanStartupAsync();
            // Last: listing a OneDrive folder waits on the OneDrive app, so a stuck one can't hold up the rest.
            await ScanOneDriveAsync();
        }
        finally
        {
            IsScanningEverything = false;
        }
    }

    public async Task ScanCachesAsync()
    {
        var cancel = Restart(ref _cacheScan);
        IsScanningCaches = true;
        OnPropertyChanged(nameof(IsScanningDevTools));
        MarkUnseen(AppCacheItems, i => !i.Item.IsProjectArtifact);
        MarkUnseen(DevToolItems, i => !i.Item.IsProjectArtifact);
        try
        {
            var scanner = new CacheScanner(Policy, CleanupCatalog.Default);
            await StreamAsync(scanner.Scan, item => Merge(item.Category == ScanCategory.AppCaches ? AppCacheItems : DevToolItems, item), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            RemoveUnseen(AppCacheItems);
            RemoveUnseen(DevToolItems, i => !i.Item.IsProjectArtifact);
            CachesScannedUtc = DateTime.UtcNow;
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningCaches = false;
            OnPropertyChanged(nameof(IsScanningDevTools));
            RefreshDisk();
        }
    }

    public async Task ScanProjectsAsync()
    {
        var cancel = Restart(ref _projectScan);
        IsScanningProjects = true;
        OnPropertyChanged(nameof(IsScanningDevTools));
        MarkUnseen(DevToolItems, i => i.Item.IsProjectArtifact);
        try
        {
            var scanner = new ProjectScanner(Policy, CleanupCatalog.Default) { StaleDays = Settings.StaleDays };
            await StreamAsync(scanner.Scan, item => Merge(DevToolItems, item), cancel.Token);
            if (cancel.IsCancellationRequested) return;
            RemoveUnseen(DevToolItems, i => i.Item.IsProjectArtifact);
            ProjectsScannedUtc = DateTime.UtcNow;
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningProjects = false;
            OnPropertyChanged(nameof(IsScanningDevTools));
            RefreshDisk();
        }
    }

    public async Task ScanDevToolsAsync()
    {
        await ScanCachesAsync();
        await ScanProjectsAsync();
    }

    public async Task ScanLargeFilesAsync()
    {
        var cancel = Restart(ref _largeFileScan);
        IsScanningLargeFiles = true;
        var selected = LargeFiles.Where(f => f.IsSelected).Select(f => f.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            var scanner = new LargeFileScanner(LargeFilePolicy);
            var found = await Task.Run(() => scanner.Scan(cancel.Token).OrderByDescending(f => f.SizeBytes).ToList(), cancel.Token);
            LargeFiles.ReplaceAll(found.Select(file => new LargeFileViewModel(file) { IsSelected = selected.Contains(file.Path) }));
            LargeFilesScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningLargeFiles = false;
        }
    }

    /// <summary>
    /// Every picture and video, for Similar Photos, Screenshots and Messaging Apps. The first
    /// scan decodes each picture, so it reports how far it got; later ones reuse what it learned.
    /// </summary>
    public async Task ScanPhotosAsync()
    {
        var cancel = Restart(ref _photoScan);
        IsScanningPhotos = true;
        PhotosProgress = default;
        try
        {
            var scanner = new PhotoScanner(LargeFilePolicy, Locations.TidyData);
            var progress = new Progress<PhotoScanProgress>(p =>
            {
                if (!cancel.IsCancellationRequested) PhotosProgress = p;
            });
            Photos = await Task.Run(() => scanner.Scan(progress, cancel.Token), cancel.Token);
            PhotosScannedUtc = DateTime.UtcNow;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningPhotos = false;
        }
    }

    /// <summary>Reads every look-alike file, so it reports how far it got while it runs.</summary>
    public async Task ScanDuplicatesAsync()
    {
        var cancel = Restart(ref _duplicateScan);
        IsScanningDuplicates = true;
        DuplicatesProgress = default;
        var selected = Duplicates.SelectMany(g => g.Copies).Where(c => c.IsSelected).Select(c => c.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            var scanner = new DuplicateScanner(LargeFilePolicy);
            var progress = new Progress<DuplicateScanProgress>(p =>
            {
                if (!cancel.IsCancellationRequested) DuplicatesProgress = p;
            });
            var found = await Task.Run(() => scanner.Scan(progress, cancel.Token).OrderByDescending(g => g.WastedBytes).ToList(), cancel.Token);
            Duplicates.ReplaceAll(found.Select(group => new DuplicateGroupViewModel(group, selected)));
            DuplicatesScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningDuplicates = false;
        }
    }

    /// <summary>Reads WSL's own list and each disk's allocation table; nothing starts or stops.</summary>
    public async Task ScanVirtualDisksAsync()
    {
        IsScanningVirtualDisks = true;
        var selected = VirtualDisks.Where(d => d.IsSelected).Select(d => d.Disk.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            var scanner = new VirtualDiskScanner(Locations);
            var found = await Task.Run(scanner.Scan);
            VirtualDisks.ReplaceAll(found.OrderByDescending(d => d.ReclaimableBytes).Select(d => new VirtualDiskViewModel(d) { IsSelected = selected.Contains(d.Path) }));
            VirtualDisksScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        finally
        {
            IsScanningVirtualDisks = false;
        }
    }

    public async Task<CleanResult> CompactVirtualDisksAsync(IReadOnlyList<VirtualDiskViewModel> disks, IProgress<string> progress)
    {
        var compactor = new VirtualDiskCompactor(new VirtualDiskScanner(Locations));
        var result = await compactor.CompactAsync(disks.Select(d => d.Disk.Path).ToList(), progress);
        var compacted = result.Removed.ToHashSet(PathUtil.Comparer);
        Record("WSL & Docker", result.FreedBytes, disks.Where(d => compacted.Contains(d.Disk.Path)).Select(d => d.Disk.Name), result.Failures.Count);
        await ScanVirtualDisksAsync();
        RefreshDisk();
        return result;
    }

    /// <summary>
    /// Sizes Windows' own cleanups. Most can only be measured with administrator rights, so this
    /// asks once through UAC and runs nothing but the measuring. Returns why it didn't run, or null.
    /// </summary>
    public async Task<string?> CheckWindowsAsync()
    {
        IsCheckingWindows = true;
        try
        {
            var outcome = await ElevatedSession.RunAsync(ElevatedHelper.Measure, WindowsItems.Select(i => i.Key).ToList(), message =>
            {
                var item = WindowsItems.First(i => i.Key == message.Key);
                switch (message.Type)
                {
                    case ElevatedMessageType.Working:
                        foreach (var other in WindowsItems) other.IsWorking = other == item;
                        WindowsProgress = item.Key == "Update Cleanup" ? $"Checking {item.Name}… this one can take a few minutes" : $"Checking {item.Name}…";
                        break;
                    case ElevatedMessageType.Size:
                        item.IsWorking = false;
                        item.SizeBytes = message.Bytes;
                        NotifyTotals();
                        break;
                    case ElevatedMessageType.Progress:
                    case ElevatedMessageType.Done:
                    case ElevatedMessageType.SignIn:
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(message));
                }
            });
            if (outcome.Started) WindowsCheckedUtc = DateTime.UtcNow;
            return outcome.Problem;
        }
        finally
        {
            foreach (var item in WindowsItems) item.IsWorking = false;
            WindowsProgress = "";
            IsCheckingWindows = false;
        }
    }

    /// <summary>Runs the chosen cleanups with administrator rights. What they remove can't come back.</summary>
    public async Task<(CleanResult Result, string? Problem)> CleanWindowsAsync(IReadOnlyList<WindowsCleanupItemViewModel> items)
    {
        IsCleaningWindows = true;
        var cleaned = new List<string>();
        var failures = new List<CleanFailure>();
        long freed = 0;
        try
        {
            var outcome = await ElevatedSession.RunAsync(ElevatedHelper.Clean, items.Select(i => i.Key).ToList(), message =>
            {
                var item = WindowsItems.First(i => i.Key == message.Key);
                switch (message.Type)
                {
                    case ElevatedMessageType.Working:
                        foreach (var other in WindowsItems) other.IsWorking = other == item;
                        WindowsProgress = $"Cleaning {item.Name}…";
                        break;
                    case ElevatedMessageType.Progress:
                        WindowsProgress = $"Cleaning {item.Name}… {Format.Bytes(message.Bytes)}";
                        break;
                    case ElevatedMessageType.Done:
                        item.IsWorking = false;
                        if (message.Error is { } error)
                        {
                            failures.Add(new CleanFailure(item.Name, error));
                            break;
                        }
                        cleaned.Add(item.Name);
                        freed += message.Bytes;
                        item.SizeBytes = 0;
                        NotifyTotals();
                        break;
                    case ElevatedMessageType.Size:
                    case ElevatedMessageType.SignIn:
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(message));
                }
            });
            RefreshDisk();
            Record("Windows", freed, cleaned, failures.Count);
            return (new CleanResult(freed, cleaned, failures), outcome.Problem);
        }
        finally
        {
            foreach (var item in WindowsItems) item.IsWorking = false;
            WindowsProgress = "";
            IsCleaningWindows = false;
        }
    }

    public async Task ScanOneDriveAsync()
    {
        if (!HasOneDrive) return;
        var cancel = Restart(ref _oneDriveScan);
        IsScanningOneDrive = true;
        var selected = OneDriveFiles.Where(f => f.IsSelected).Select(f => f.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            var scanner = new OneDriveScanner(OneDrivePolicy);
            var (found, running) = await Task.Run(() => (
                scanner.Scan(cancel.Token).OrderByDescending(f => f.SizeBytes).ToList(),
                RunningApps.AnyRunning(["OneDrive"])), cancel.Token);
            IsOneDriveRunning = running;
            OneDriveFiles.ReplaceAll(found.Select(file => new LargeFileViewModel(file) { IsSelected = selected.Contains(file.Path) }));
            OneDriveScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningOneDrive = false;
        }
    }

    /// <summary>Makes files online-only. They stay in OneDrive, so they leave this list but nothing is deleted.</summary>
    public async Task<CleanResult> FreeUpOneDriveAsync(IReadOnlyList<LargeFileViewModel> files)
    {
        var result = await new CloudSpaceFreer(OneDrivePolicy).FreeUpSpaceAsync(files.Select(f => f.Path).ToList());
        var freed = result.Removed.ToHashSet(PathUtil.Comparer);
        RecordFiles("OneDrive", result);
        foreach (var file in OneDriveFiles.Where(f => freed.Contains(f.Path)).ToList()) OneDriveFiles.Remove(file);
        NotifyTotals();
        RefreshDisk();
        // OneDrive drops the local copies on its own schedule; look at the disk again once it has.
        if (freed.Count > 0) _ = RefreshDiskLaterAsync();
        return result;
    }

    private async Task RefreshDiskLaterAsync()
    {
        foreach (var seconds in new[] { 20, 60 })
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            RefreshDisk();
        }
    }

    private CancellationTokenSource? _appScan;

    public async Task ScanAppsAsync()
    {
        var cancel = Restart(ref _appScan);
        IsScanningApps = true;
        var selected = Apps.Where(a => a.IsSelected).Select(a => a.App.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scanner = new AppScanner(Locations, AppCatalog.Default);
            var (found, tracking) = await Task.Run(() => (scanner.Scan(cancel.Token).ToList(), AppScanner.IsLaunchTrackingEnabled()), cancel.Token);
            IsLaunchTrackingEnabled = tracking;
            Apps.ReplaceAll(found.OrderByDescending(a => a.SizeBytes).Select(app => new AppViewModel(app) { IsSelected = selected.Contains(app.Id) }));
            AppsScannedUtc = DateTime.UtcNow;
            LinkAppUpdates();
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningApps = false;
        }
    }

    private CancellationTokenSource? _appUpdateCheck;
    private readonly WingetUpdates _winget = new(AppCatalog.Default);

    /// <summary>Asks winget which apps have a newer version. winget reaches its sources itself; Tidy sends nothing.</summary>
    public async Task CheckAppUpdatesAsync()
    {
        var cancel = Restart(ref _appUpdateCheck);
        IsCheckingAppUpdates = true;
        var choices = AppUpdates.ToDictionary(u => u.Key, u => u.IsSelected, StringComparer.OrdinalIgnoreCase);
        try
        {
            var check = await Task.Run(() => _winget.Check(cancel.Token), cancel.Token);
            IsWingetMissing = check.WingetMissing;
            AppUpdatesProblem = check.Problem;
            if (check.WingetMissing || check.Problem is not null) return;
            AppUpdates.ReplaceAll(check.Updates.Select(update =>
            {
                var row = new AppUpdateViewModel(update);
                // A recheck keeps what the user picked; a new update starts picked unless it updates itself.
                row.IsSelected = update.IsOffered && (choices.TryGetValue(row.Key, out var picked) ? picked : update.SelfUpdate == SelfUpdate.None);
                return row;
            }));
            LinkAppUpdates();
            AppUpdatesCheckedUtc = DateTime.UtcNow;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsCheckingAppUpdates = false;
        }
    }

    /// <summary>Gives each update the app it is for in the Apps list, for its icon and whether it's open.</summary>
    private void LinkAppUpdates()
    {
        if (AppUpdates.Count == 0) return;
        var byCode = new Dictionary<string, AppViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in Apps)
        {
            var code = app.App.Kind == AppKind.Store ? app.App.PackageFamilyName : app.App.Id[(app.App.Id.IndexOf('\\', StringComparison.Ordinal) + 1)..];
            if (code is not null) byCode.TryAdd(code, app);
        }
        foreach (var row in AppUpdates) row.Link(row.Update.InstalledCodes.Select(byCode.GetValueOrDefault).FirstOrDefault(a => a is not null));
    }

    /// <summary>
    /// Updates apps one at a time, as winget can run only one installer at once. Each row shows
    /// how far its update has got and, once done, whether it worked. The app list is read again after.
    /// </summary>
    public async Task<List<AppUpdateResult>> UpdateAppsAsync(IReadOnlyList<AppUpdateViewModel> rows, Action<int, AppUpdateViewModel> starting)
    {
        var results = new List<AppUpdateResult>();
        foreach (var row in rows) row.SetWaiting();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            starting(i, row);
            // Created here so winget's progress comes back on the UI thread.
            var progress = new Progress<UpdateProgress>(row.SetProgress);
            var result = await Task.Run(() => _winget.UpdateAsync(row.Update, progress));
            row.SetResult(result);
            results.Add(result);
        }
        if (results.Any(r => r.Updated)) _ = ScanAppsAsync();
        return results;
    }

    /// <summary>Installers for apps that are installed, so it uses the app list, scanning apps first if it has none yet.</summary>
    public async Task ScanInstallersAsync()
    {
        var cancel = Restart(ref _installerScan);
        IsScanningInstallers = true;
        var selected = Installers.Where(i => i.IsSelected).Select(i => i.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            if (AppsScannedUtc is null) await ScanAppsAsync();
            if (cancel.IsCancellationRequested) return;
            var apps = Apps.Select(a => a.App).ToList();
            var scanner = new InstallerScanner(LargeFilePolicy);
            var found = await Task.Run(() => scanner.Scan(apps, cancel.Token).OrderByDescending(f => f.File.SizeBytes).ToList(), cancel.Token);
            Installers.ReplaceAll(found.Select(file => new InstallerViewModel(file) { IsSelected = selected.Contains(file.File.Path) }));
            InstallersScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningInstallers = false;
        }
    }

    /// <summary>Apps uninstalled from Tidy since it opened, so their leftovers can be shown on their own.</summary>
    private readonly List<string> _justRemoved = [];

    public async Task ScanLeftoversAsync()
    {
        var cancel = Restart(ref _leftoverScan);
        IsScanningLeftovers = true;
        var selected = Leftovers.Where(l => l.IsSelected).Select(l => l.Path).ToHashSet(PathUtil.Comparer);
        try
        {
            var found = await Task.Run(() => _leftoverScanner.Scan(cancel.Token).OrderByDescending(f => f.SizeBytes).ToList(), cancel.Token);
            Leftovers.ReplaceAll(found.Select(folder => new LeftoverViewModel(folder)
            {
                IsSelected = !folder.NeedsAdministrator && selected.Contains(folder.Path),
                IsFromJustRemoved = _justRemoved.Any(folder.IsFrom),
            }));
            LeftoversScannedUtc = DateTime.UtcNow;
            NotifyTotals();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested) IsScanningLeftovers = false;
        }
    }

    private CancellationTokenSource? _startupScan;
    private readonly StartupScanner _startupScanner = new(StartupCatalog.Default, AppCatalog.Default);

    /// <summary>Lists what starts with Windows, then watches the running ones for a few seconds to measure what they use.</summary>
    public async Task ScanStartupAsync()
    {
        var cancel = Restart(ref _startupScan);
        IsScanningStartup = true;
        try
        {
            var found = await Task.Run(() => _startupScanner.Scan(cancel.Token).ToList(), cancel.Token);
            var existing = Startup.ToDictionary(i => i.Id, StringComparer.Ordinal);
            Startup.ReplaceAll(found.Select(item =>
            {
                if (!existing.TryGetValue(item.Id, out var row)) return new StartupItemViewModel(item);
                row.Update(item);
                return row;
            }));
            StartupScannedUtc = DateTime.UtcNow;
            ApplySignIn();
            NotifyTotals();
            IsScanningStartup = false;

            IsMeasuringStartup = true;
            var costs = await Task.Run(() => StartupCost.SampleAsync(found, cancel.Token), cancel.Token);
            foreach (var row in Startup) row.SetRunning(costs.GetValueOrDefault(row.Id));
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
            {
                IsScanningStartup = false;
                IsMeasuringStartup = false;
            }
        }
    }

    /// <summary>
    /// Turns an entry on or off. Entries for everyone go through the administrator helper; a
    /// task this account can't change gets a second try there too. Returns why it failed, or null.
    /// </summary>
    public async Task<string?> SetStartupEnabledAsync(StartupItemViewModel row, bool enable)
    {
        row.IsSwitching = true;
        try
        {
            var item = row.Item;
            string? problem;
            if (item.ForEveryone)
            {
                problem = await SwitchElevatedAsync(item, enable);
            }
            else
            {
                problem = await Task.Run(() => StartupSwitch.Apply(_startupScanner.Places, item, enable, DateTime.UtcNow));
                if (problem is not null && item.Source == StartupSource.ScheduledTask) problem = await SwitchElevatedAsync(item, enable);
            }
            if (problem is null) row.SetEnabled(enable);
            NotifyTotals();
            return problem;
        }
        finally
        {
            row.IsSwitching = false;
        }
    }

    private static async Task<string?> SwitchElevatedAsync(StartupItem item, bool enable)
    {
        var switched = await ElevatedStartup.SetEnabledAsync([item], enable);
        return switched.Problem ?? switched.Errors.GetValueOrDefault(item.Id);
    }

    /// <summary>Reads what Windows recorded at the last sign-in, which needs administrator permission. Returns why it didn't, or null.</summary>
    public async Task<string?> CheckSignInAsync()
    {
        IsCheckingSignIn = true;
        try
        {
            var records = await ElevatedStartup.ReadSignInAsync();
            if (records.Problem is not null) return records.Problem;
            SignInRecords = records.Processes;
            ApplySignIn();
            return null;
        }
        finally
        {
            IsCheckingSignIn = false;
        }
    }

    private void ApplySignIn()
    {
        if (SignInRecords is not { } records) return;
        var costs = StartupCost.AtSignIn(Startup.Select(r => r.Item).ToList(), records);
        foreach (var row in Startup) row.SetSignIn(costs.GetValueOrDefault(row.Id));
    }

    public async Task<CleanResult> RecycleLeftoversAsync(IReadOnlyList<LeftoverViewModel> leftovers)
    {
        var result = await _deleter.MoveLeftoversToRecycleBinAsync(leftovers.Select(l => l.Path).ToList(), OwnerWindow);
        var removed = result.Removed.ToHashSet(PathUtil.Comparer);
        foreach (var leftover in Leftovers.Where(l => removed.Contains(l.Path)).ToList()) Leftovers.Remove(leftover);
        NotifyTotals();
        RefreshDisk();
        // An app's folder often holds a cache App Caches lists too; that row went with it.
        var cachesGone = AppCacheItems.Concat(DevToolItems).Any(i => i.Item.Paths.Any(p => result.Removed.Any(r => PathUtil.IsSameOrUnder(p, r))));
        if (cachesGone) _ = ScanCachesAsync();
        return result;
    }

    public async Task<CleanResult> RecycleInstallersAsync(IReadOnlyList<InstallerViewModel> installers)
    {
        var result = await _deleter.MoveToRecycleBinAsync(installers.Select(i => i.Path).ToList(), DeletionKind.LargeFile, OwnerWindow);
        RecordFiles("Installers", result);
        Forget(result.Removed);
        return result;
    }

    /// <summary>Removes apps one at a time: a desktop uninstaller must finish before the next one starts.</summary>
    public async Task<List<AppRemovalResult>> RemoveAppsAsync(IReadOnlyList<AppViewModel> apps, Action<int, AppViewModel> progress)
    {
        var remover = new AppRemover(AppCatalog.Default);
        var results = new List<AppRemovalResult>();
        // Once an uninstaller has run, Windows forgets the folders the app registered; note them first.
        await Task.Run(_leftoverScanner.Remember);
        for (var i = 0; i < apps.Count; i++)
        {
            progress(i, apps[i]);
            var result = await Task.Run(() => remover.RemoveAsync(apps[i].App));
            results.Add(result);
            if (result.Removed) Apps.Remove(apps[i]);
        }
        var removed = results.Where(r => r.Removed).Select(r => r.App).ToList();
        Record("Apps", removed.Sum(a => a.SizeBytes), removed.Select(a => a.Name), results.Count - removed.Count);
        NotifyTotals();
        RefreshDisk();
        if (results.Any(r => r.Removed))
        {
            _justRemoved.AddRange(results.Where(r => r.Removed && r.App.Kind == AppKind.Desktop).Select(r => r.App.Name));
            // An installer for an app that is gone now is how the user would get it back.
            _ = ScanInstallersAsync();
            await ScanLeftoversAsync();
        }
        return results;
    }

    private static CancellationTokenSource Restart(ref CancellationTokenSource? current)
    {
        current?.Cancel();
        current = new CancellationTokenSource();
        return current;
    }

    /// <summary>Runs a scanner on a worker thread and hands each row to the UI thread as it is found.</summary>
    private async Task StreamAsync(Func<CancellationToken, IEnumerable<ScanItem>> scan, Action<ScanItem> onItem, CancellationToken cancel)
    {
        try
        {
            await Task.Run(() =>
            {
                foreach (var item in scan(cancel))
                {
                    _ui.TryEnqueue(() =>
                    {
                        if (cancel.IsCancellationRequested) return;
                        onItem(item);
                        NotifyTotals();
                    });
                }
            }, cancel);
            // Let the rows queued above land before the caller sweeps up unseen ones.
            var drained = new TaskCompletionSource();
            _ui.TryEnqueue(DispatcherQueuePriority.Low, () => drained.SetResult());
            await drained.Task;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void MarkUnseen(IEnumerable<ItemViewModel> items, Func<ItemViewModel, bool> which)
    {
        foreach (var item in items.Where(which)) item.SeenInScan = false;
    }

    private void RemoveUnseen(ObservableCollection<ItemViewModel> items, Func<ItemViewModel, bool>? which = null)
    {
        foreach (var gone in items.Where(i => !i.SeenInScan && (which?.Invoke(i) ?? true)).ToList()) items.Remove(gone);
        NotifyTotals();
    }

    /// <summary>Updates a row in place so a rescan keeps the user's selection; new safe rows arrive selected.</summary>
    private static void Merge(ObservableCollection<ItemViewModel> items, ScanItem item)
    {
        var existing = items.FirstOrDefault(i => i.Id == item.Id);
        if (existing is not null)
        {
            existing.Item = item;
            existing.SeenInScan = true;
            return;
        }
        items.Add(new ItemViewModel(item) { IsSelected = item.Safety == SafetyLevel.Safe && item.BlockedReason is null });
    }

    // MARK: Cleaning

    public IntPtr OwnerWindow { get; set; }

    public async Task<CleanResult> CleanAsync(IReadOnlyList<ItemViewModel> items)
    {
        var paths = items.SelectMany(i => i.Item.Paths).ToList();
        var result = await _deleter.MoveToRecycleBinAsync(paths, DeletionKind.Cache, OwnerWindow);
        var removed = result.Removed.ToHashSet(PathUtil.Comparer);
        // Each Clean page cleans only its own category.
        if (items.Count > 0)
        {
            var cleaned = items.Where(i => i.Item.Paths.Any(removed.Contains)).Select(i => i.Item.ProjectName is { } project ? $"{i.Item.Title} in {project}" : i.Item.Title);
            Record(PageName(items[0].Item.Category), result.FreedBytes, cleaned, result.Failures.Count);
        }
        foreach (var item in items)
        {
            var remaining = item.Item.Paths.Where(p => !removed.Contains(p)).ToList();
            var list = item.Item.Category == ScanCategory.AppCaches ? AppCacheItems : DevToolItems;
            if (remaining.Count == 0)
            {
                list.Remove(item);
                continue;
            }
            if (remaining.Count == item.Item.Paths.Count) continue;
            var size = await Task.Run(() => remaining.Sum(p => FolderSizer.Measure(p).SizeBytes));
            item.Item = item.Item with { Paths = remaining, SizeBytes = size };
        }
        NotifyTotals();
        RefreshDisk();
        return result;
    }

    public async Task<CleanResult> RecycleLargeFilesAsync(IReadOnlyList<LargeFileViewModel> files)
    {
        var result = await _deleter.MoveToRecycleBinAsync(files.Select(f => f.Path).ToList(), DeletionKind.LargeFile, OwnerWindow);
        RecordFiles("Large Files", result);
        Forget(result.Removed);
        return result;
    }

    /// <summary>Removes extra copies. A group left with a single file is no longer a duplicate and drops off the list.</summary>
    public async Task<CleanResult> RecycleDuplicatesAsync(IReadOnlyList<DuplicateRemoval> removals)
    {
        var result = await _deleter.MoveDuplicatesToRecycleBinAsync(removals, OwnerWindow);
        RecordFiles("Duplicates", result);
        Forget(result.Removed);
        return result;
    }

    /// <summary>Removes pictures and videos picked on one of the photo views, recorded in History under <paramref name="page"/>.</summary>
    public async Task<CleanResult> RecyclePhotosAsync(IReadOnlyList<PhotoRemoval> removals, string page)
    {
        var result = await _deleter.MovePhotosToRecycleBinAsync(removals, OwnerWindow);
        RecordFiles(page, result);
        Forget(result.Removed);
        return result;
    }

    /// <summary>
    /// Takes files that just moved to the Recycle Bin off every list that shows them: a big
    /// duplicate or installer is also a large file, and any of those pages can remove it.
    /// </summary>
    private void Forget(IReadOnlyList<string> paths)
    {
        var removed = paths.ToHashSet(PathUtil.Comparer);
        foreach (var file in LargeFiles.Where(f => removed.Contains(f.Path)).ToList()) LargeFiles.Remove(file);
        foreach (var installer in Installers.Where(i => removed.Contains(i.Path)).ToList()) Installers.Remove(installer);
        var groups = Duplicates.Where(g => g.Remove(removed)).ToList();
        if (groups.Count > 0)
        {
            // A group that lost a copy is the same object with fewer rows, which a list can't
            // see; one reset redraws them all.
            Duplicates.ReplaceAll(Duplicates.Where(g => g.Copies.Count > 1).ToList());
        }
        if (Photos.Files.Any(f => removed.Contains(f.Path))) Photos = Photos.Without(removed);
        NotifyTotals();
        RefreshDisk();
    }

    // MARK: History

    private void RecordFiles(string page, CleanResult result) =>
        Record(page, result.FreedBytes, result.Removed.Select(Path.GetFileName).OfType<string>(), result.Failures.Count);

    /// <summary>Adds a clean to History, by the names the user saw: row titles, file names, app names.</summary>
    private void Record(string page, long freedBytes, IEnumerable<string> names, int failed) =>
        CleanHistory.Add(Locations.TidyData, DateTime.UtcNow, CleanSource.Manual, page, freedBytes, names.ToList(), failed);

    private static string PageName(ScanCategory category) => category switch
    {
        ScanCategory.AppCaches => "App Caches",
        ScanCategory.DevTools => "Dev Tools",
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    public void RefreshDisk()
    {
        Disk = DiskUsage.ForProfileDrive(Locations);
        _ = Task.Run(RecycleBin.TotalSize).ContinueWith(t => _ui.TryEnqueue(() => RecycleBinBytes = t.Result), TaskScheduler.Default);
    }

    public void NotifyTotals() => TotalsChanged?.Invoke(this, EventArgs.Empty);
}
