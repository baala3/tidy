using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.Core.Licensing;

namespace Tidy.App.Services;

/// <summary>
/// Whether this copy of Tidy is Pro: from the key saved in license.key, or from the week of Pro
/// every new copy gets. The key is checked on this PC when Tidy starts and when one is pasted,
/// never online.
/// </summary>
public sealed partial class LicenseState : ObservableObject
{
    public const string SiteUrl = "https://baala3.github.io/tidy/";
    public const string BuyUrl = SiteUrl + "#pro";

    // The Paddle price (#31) and the site's pricing section must match it.
    public const string Price = "$2";

    private readonly string _folder;
    private readonly int _appMajor;
    private readonly DateTime? _trialStartedUtc;
    private bool _trialRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLicensed), nameof(IsTrial), nameof(TrialEnded), nameof(IsPro))]
    public partial License? License { get; private set; }

    /// <summary>Why the saved key doesn't unlock Pro, for example after moving to a new major version. Empty otherwise.</summary>
    [ObservableProperty] public partial string Problem { get; private set; } = "";

    public LicenseState(string folder, int appMajor, DateTime? trialStartedUtc)
    {
        _folder = folder;
        _appMajor = appMajor;
        _trialStartedUtc = trialStartedUtc;
        if (LicenseFile.Read(folder) is { } saved)
        {
            var check = LicenseVerifier.Tidy.Check(saved, appMajor);
            (License, Problem) = (check.License, check.Problem);
        }
        _trialRunning = Trial.IsActive(trialStartedUtc, DateTime.UtcNow);
    }

    public bool IsLicensed => License is not null;

    /// <summary>Pro from the week every new copy gets, with no key. It ends on its own, see <see cref="CheckTrial"/>.</summary>
    public bool IsTrial => !IsLicensed && Trial.IsActive(_trialStartedUtc, DateTime.UtcNow);

    /// <summary>The week of Pro is over and there is no key, so this copy is back to Free.</summary>
    public bool TrialEnded => !IsLicensed && _trialStartedUtc is not null && !IsTrial;

    public int TrialDaysLeft => IsLicensed ? 0 : Trial.DaysLeft(_trialStartedUtc, DateTime.UtcNow);

    public DateTime? TrialEndsUtc => _trialStartedUtc is { } started ? Trial.EndsUtc(started) : null;

    public bool IsPro => IsLicensed || IsTrial;

    /// <summary>
    /// Tells listeners when the week has run out while Tidy is open, so Pro gates close without a
    /// restart. Returns true once, the moment it notices; the caller then stops what Free can't use.
    /// </summary>
    public bool CheckTrial()
    {
        if (!_trialRunning || Trial.IsActive(_trialStartedUtc, DateTime.UtcNow)) return false;
        _trialRunning = false;
        OnPropertyChanged(nameof(IsTrial));
        OnPropertyChanged(nameof(TrialEnded));
        OnPropertyChanged(nameof(IsPro));
        return true;
    }

    public bool Allows(Feature feature) => Entitlements.Allows(feature, IsPro);

    /// <summary>Saves <paramref name="key"/> if it unlocks Pro; otherwise returns why it doesn't and changes nothing.</summary>
    public string? Activate(string key)
    {
        var check = LicenseVerifier.Tidy.Check(key, _appMajor);
        if (check.License is null) return check.Problem;
        LicenseFile.Write(_folder, key);
        (License, Problem) = (check.License, "");
        return null;
    }

    public void Remove()
    {
        LicenseFile.Delete(_folder);
        (License, Problem) = (null, "");
    }
}
