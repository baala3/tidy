using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Tidy.App.Services;

namespace Tidy.App;

public partial class App : Application
{
    private MainWindow? _window;

    public static AppState State { get; private set; } = null!;
    public static UpdateState Updates { get; private set; } = null!;
    public static LicenseState License { get; private set; } = null!;
    public static MainWindow Window => ((App)Current)._window!;

    // One per tab and kept for the app's lifetime, so filters and scroll survive navigation.
    private static ViewModels.CleanListViewModel? _caches;
    private static ViewModels.CleanListViewModel? _dev;
    private static ViewModels.LargeFilesViewModel? _large;

    public static ViewModels.CleanListViewModel CleanList(Core.Models.ScanCategory category) => category switch
    {
        Core.Models.ScanCategory.AppCaches => _caches ??= new(State, category),
        Core.Models.ScanCategory.DevTools => _dev ??= new(State, category),
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    public static ViewModels.LargeFilesViewModel LargeFiles => _large ??= new(State);

    private static ViewModels.DuplicatesViewModel? _duplicates;
    private static ViewModels.InstallersViewModel? _installers;
    private static ViewModels.OneDriveViewModel? _oneDrive;
    private static ViewModels.VirtualDisksViewModel? _virtualDisks;
    private static ViewModels.WindowsViewModel? _windows;

    public static ViewModels.DuplicatesViewModel Duplicates => _duplicates ??= new(State);

    private static ViewModels.PhotoGroupsViewModel? _similarPhotos;
    private static ViewModels.PhotoGroupsViewModel? _messagingCopies;
    private static ViewModels.ScreenshotsViewModel? _screenshots;

    public static ViewModels.PhotoGroupsViewModel SimilarPhotos => _similarPhotos ??= new(State, ViewModels.PhotoGroupsMode.Similar);

    public static ViewModels.PhotoGroupsViewModel MessagingCopies => _messagingCopies ??= new(State, ViewModels.PhotoGroupsMode.Messaging);

    public static ViewModels.ScreenshotsViewModel Screenshots => _screenshots ??= new(State);

    public static ViewModels.InstallersViewModel Installers => _installers ??= new(State);

    public static ViewModels.OneDriveViewModel OneDrive => _oneDrive ??= new(State);

    public static ViewModels.VirtualDisksViewModel VirtualDisks => _virtualDisks ??= new(State);

    public static ViewModels.WindowsViewModel Windows => _windows ??= new(State);

    private static ViewModels.AppsViewModel? _apps;

    public static ViewModels.AppsViewModel Apps => _apps ??= new(State);

    private static ViewModels.AppUpdatesViewModel? _appUpdates;

    public static ViewModels.AppUpdatesViewModel AppUpdates => _appUpdates ??= new(State);

    private static ViewModels.LeftoversViewModel? _leftovers;

    public static ViewModels.LeftoversViewModel Leftovers => _leftovers ??= new(State);

    private static ViewModels.StartupViewModel? _startup;

    public static ViewModels.StartupViewModel Startup => _startup ??= new(State);

    private static ViewModels.SpaceMapViewModel? _spaceMap;

    public static ViewModels.SpaceMapViewModel SpaceMap => _spaceMap ??= new(State);

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        State = new AppState(DispatcherQueue.GetForCurrentThread());
        Updates = new UpdateState(DispatcherQueue.GetForCurrentThread(), State.Settings);
        // Every new copy gets a week of Pro from the first time it opens, without asking.
        if (State.Settings.TrialStartedUtc is null)
        {
            State.Settings.TrialStartedUtc = DateTime.UtcNow;
            State.SaveSettings();
        }
        License = new LicenseState(State.Locations.TidyData, Updates.Current.Major, State.Settings.TrialStartedUtc);
        WatchTrial();
        _window = new MainWindow();
        // Clicks on Tidy's notifications come here, including the one Windows started Tidy for.
        ToastActivator.Clicked += OnNotificationClicked;
        ToastActivator.Start();
        _window.Closed += (_, _) => ToastActivator.Stop();
        _window.Activate();
        Updates.Start();
        // Like the Mac app: open and it scans everything, one category at a time.
        _ = State.ScanEverythingAsync();
        // A schedule set up with Pro stops once the key is gone, say after moving to a new major version.
        if (Core.Licensing.Entitlements.Enforce(State.Settings, License.IsPro))
        {
            State.SaveSettings();
            // Otherwise the task stays for the low-space warning, and the next lines point it here.
            if (!State.Settings.NeedsBackgroundTask) _ = State.ApplyBackgroundTaskAsync();
        }
        // Points the task and notifications at this copy of Tidy, in case the app moved.
        if (State.Settings.NeedsBackgroundTask)
        {
            _ = State.ApplyBackgroundTaskAsync();
            _ = Task.Run(() => Notifications.Register(Environment.ProcessPath!));
        }
    }

    /// <summary>Ends the week of Pro on time even if Tidy stays open, say across sleep.</summary>
    private static DispatcherQueueTimer? _trialTimer;

    private static void WatchTrial()
    {
        if (!License.IsTrial) return;
        var timer = _trialTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMinutes(1);
        timer.Tick += async (_, _) =>
        {
            if (!License.CheckTrial()) return;
            timer.Stop();
            await State.EnforceEntitlementsAsync(License.IsPro);
        };
        timer.Start();
    }

    private void OnNotificationClicked(string arguments)
    {
        var page = Notifications.PageOf(arguments);
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            if (page is not null) Window.NavigateTo(page);
            Window.BringToFront();
        });
    }
}
