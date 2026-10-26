using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tidy.Core.Licensing;

/// <summary>
/// Checks Tidy Pro license keys offline, against the public key built into the app, so unlocking
/// Pro never needs a server and Tidy still sends nothing anywhere.
/// </summary>
/// <remarks>
/// A key is <c>TIDY1.&lt;payload&gt;.&lt;signature&gt;</c>. The payload is base64url JSON
/// (<c>id</c>, <c>email</c>, <c>edition</c>, <c>major</c>, <c>date</c>), and the signature is ECDSA
/// P-256 with SHA-256 over <c>TIDY1.&lt;payload&gt;</c>, as the 64 raw bytes r || s.
/// scripts/license-key.mjs makes keys the same way.
/// </remarks>
public sealed class LicenseVerifier
{
    private const string Prefix = "TIDY1";

    // The private half signs keys in the purchase webhook and is never in this repo.
    private const string TidyPublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEylY45gAmaH2Jey8x2r4duWrwnDxegNXQ6XRXbPHkxw86CTUikag79CnAflAV8RFfp/JLrS1BbvbnhCEo91vf7A==";

    private const string NotAKey = "That isn't a whole Tidy license key. Copy all of it from your purchase email, from TIDY1 to the end.";
    private const string NotGenuine = "Tidy couldn't confirm this key. Check that it was copied exactly from your purchase email.";

    private readonly byte[] _publicKey;

    public LicenseVerifier(string publicKey) => _publicKey = Convert.FromBase64String(publicKey);

    public static LicenseVerifier Tidy { get; } = new(TidyPublicKey);

    /// <summary>Checks <paramref name="text"/> for this Tidy, whose major version is <paramref name="appMajor"/>.</summary>
    /// <remarks>Whitespace is ignored, since a key may wrap across lines in an email. A key for a later major version also works.</remarks>
    public LicenseCheck Check(string text, int appMajor)
    {
        var key = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        var parts = key.Split('.');
        if (parts.Length != 3 || parts[0] != Prefix
            || Decode(parts[1]) is not { } payload || Decode(parts[2]) is not { Length: 64 } signature)
        {
            return LicenseCheck.Invalid(NotAKey);
        }

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(_publicKey, out _);
        if (!ecdsa.VerifyData(Encoding.ASCII.GetBytes($"{Prefix}.{parts[1]}"), signature, HashAlgorithmName.SHA256))
        {
            return LicenseCheck.Invalid(NotGenuine);
        }

        if (Parse(payload) is not { } license) return LicenseCheck.Invalid(NotAKey);
        if (license.Major < appMajor)
        {
            return LicenseCheck.Invalid($"This key is for Tidy {license.Major}. Tidy {appMajor} needs a key for version {appMajor}.");
        }
        return LicenseCheck.Valid(license);
    }

    private static byte[]? Decode(string text)
    {
        try
        {
            return text.Length == 0 ? null : Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static License? Parse(byte[] payload)
    {
        try
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            if (root.GetProperty("edition").GetString() != "pro") return null;
            var id = root.GetProperty("id").GetString();
            var email = root.GetProperty("email").GetString();
            var major = root.GetProperty("major").GetInt32();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(email) || major < 1) return null;
            return DateOnly.TryParseExact(root.GetProperty("date").GetString(), "yyyy-MM-dd", out var date)
                ? new License(id, email, major, date)
                : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
