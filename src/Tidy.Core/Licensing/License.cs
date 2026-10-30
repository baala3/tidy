namespace Tidy.Core.Licensing;

/// <summary>A Tidy Pro license: who bought it, when, and the major version it was sold for.</summary>
/// <param name="Id">The purchase it came from, or <c>manual-…</c> for one issued by hand.</param>
public sealed record License(string Id, string Email, int Major, DateOnly Purchased);

/// <summary>A pasted or stored key, checked: either a license or, in plain words, why it isn't one.</summary>
public sealed record LicenseCheck(License? License, string Problem)
{
    public static LicenseCheck Valid(License license) => new(license, "");

    public static LicenseCheck Invalid(string problem) => new(null, problem);
}
