using Tidy.Core.Settings;

namespace Tidy.Core.Licensing;

/// <summary>Something Tidy does that may need Pro. Each is checked where it acts, never where it scans.</summary>
public enum Feature
{
    FastScan,
    SimilarPhotos,
    Screenshots,
    MessagingApps,
    StartupSwitches,
    AppUpdates,
    Leftovers,
    VirtualDisks,
    OneDrive,
    AutomaticCleaning,
}

/// <summary>
/// Which features need Pro. Every gate goes through here, so changing the split is a one-line change.
/// </summary>
public static class Entitlements
{
    // Free features never move here after launch; Pro grows only with new features.
    private static readonly HashSet<Feature> Pro =
    [
        Feature.FastScan,
        Feature.SimilarPhotos,
        Feature.Screenshots,
        Feature.MessagingApps,
        Feature.StartupSwitches,
        Feature.AppUpdates,
        Feature.Leftovers,
        Feature.VirtualDisks,
        Feature.OneDrive,
        Feature.AutomaticCleaning,
    ];

    public static bool NeedsPro(Feature feature) => Pro.Contains(feature);

    public static bool Allows(Feature feature, bool isPro) => isPro || !NeedsPro(feature);

    /// <summary>
    /// Turns automatic cleaning off if this copy can't use it, and notes why for Settings. Returns
    /// whether it changed <paramref name="settings"/>, which the caller then saves.
    /// </summary>
    public static bool Enforce(AppSettings settings, bool isPro)
    {
        if (settings.AutoClean == CleanSchedule.Off || Allows(Feature.AutomaticCleaning, isPro)) return false;
        settings.AutoClean = CleanSchedule.Off;
        settings.AutoCleanStoppedWithoutPro = true;
        return true;
    }
}
