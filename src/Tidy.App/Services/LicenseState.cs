using CommunityToolkit.Mvvm.ComponentModel;
using Tidy.Core.Licensing;

namespace Tidy.App.Services;

/// <summary>
/// Whether this copy of Tidy is Pro, from the key saved in license.key. The key is checked on this
/// PC when Tidy starts and when one is pasted, never online.
/// </summary>
public sealed partial class LicenseState : ObservableObject
{
    public const string BuyUrl = "https://baala3.github.io/tidy/#pro";

    // Placeholder until the Paddle product exists (#31); the site's pricing page must match it.
    public const string Price = "$24";

    private readonly string _folder;
    private readonly int _appMajor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPro))]
    public partial License? License { get; private set; }

    /// <summary>Why the saved key doesn't unlock Pro, for example after moving to a new major version. Empty otherwise.</summary>
    [ObservableProperty] public partial string Problem { get; private set; } = "";

    public LicenseState(string folder, int appMajor)
    {
        _folder = folder;
        _appMajor = appMajor;
        if (LicenseFile.Read(folder) is { } saved)
        {
            var check = LicenseVerifier.Tidy.Check(saved, appMajor);
            (License, Problem) = (check.License, check.Problem);
        }
    }

    public bool IsPro => License is not null;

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
