using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Tidy.Core.Licensing;
using Tidy.Core.Settings;

namespace Tidy.Core.Tests;

public sealed class LicenseTests
{
    // A key pair for these tests only; Tidy's real signing key is never in the repo.
    private const string TestPublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEXyMEvWf70s1vKHcJRHA4rSxBjC7tyG3Y8ThiGw1Q7zz/MWHjIFlxeYHLxkY7/qwwNfqgFzZLfvm44zWM39hjGQ==";

    private const string TestPrivateKey = """
        -----BEGIN PRIVATE KEY-----
        MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgwKK17rWlOmAs7xPG
        ZD+2bw+vzfX9muj4yU/MQ0/dkzqhRANCAARfIwS9Z/vSzW8odwlEcDitLEGMLu3I
        bdjxOGIbDVDvPP8xYeMgWXF5gcvGRjv+rDA1+qAXNkt++bjjNYzf2GMZ
        -----END PRIVATE KEY-----
        """;

    // Made with: node scripts/license-key.mjs sign test.pem buyer@example.com --id txn_test_1 --date 2026-10-26
    private const string ScriptKey =
        "TIDY1.eyJpZCI6InR4bl90ZXN0XzEiLCJlbWFpbCI6ImJ1eWVyQGV4YW1wbGUuY29tIiwiZWRpdGlvbiI6InBybyIsIm1ham9yIjoxLCJkYXRlIjoiMjAyNi0xMC0yNiJ9" +
        ".qinZc0kLDjs9RcnqRgq3sV0qWn982B7DuLtxuNKgBOSABkCx1WT9o8k0dN_wbZKlvZKtMMwqh0phnzG65rNvPQ";

    // Made by services/license/src/key.js, the purchase webhook's signing code, with the same test key.
    private const string ServerKey =
        "TIDY1.eyJpZCI6InR4bl93b3JrZXJfMSIsImVtYWlsIjoiYnV5ZXJAZXhhbXBsZS5jb20iLCJlZGl0aW9uIjoicHJvIiwibWFqb3IiOjEsImRhdGUiOiIyMDI2LTEwLTI4In0" +
        "._IGmojcH2YVxMWA6PAP0Hvt_igIWm1dxV82DijKKmIMxC3EcGYnxUGQBrGpKnQiIQaIjLdXBoywTxLJuCHtLrQ";

    private static readonly LicenseVerifier Verifier = new(TestPublicKey);

    private static string Sign(string payloadJson)
    {
        var signed = "TIDY1." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payloadJson));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(TestPrivateKey);
        return signed + "." + Base64Url.EncodeToString(ecdsa.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256));
    }

    private static string Payload(string email = "buyer@example.com", string edition = "pro", int major = 1, string date = "2026-10-26") =>
        $$"""{"id":"txn_1","email":"{{email}}","edition":"{{edition}}","major":{{major}},"date":"{{date}}"}""";

    [Fact]
    public void AcceptsAKeyMadeByTheKeyScript()
    {
        var check = Verifier.Check(ScriptKey, appMajor: 1);
        Assert.Equal("", check.Problem);
        Assert.Equal(new License("txn_test_1", "buyer@example.com", 1, new DateOnly(2026, 10, 26)), check.License);
    }

    [Fact]
    public void AcceptsAKeyMadeByTheLicenseServer()
    {
        var check = Verifier.Check(ServerKey, appMajor: 1);
        Assert.Equal("", check.Problem);
        Assert.Equal(new License("txn_worker_1", "buyer@example.com", 1, new DateOnly(2026, 10, 28)), check.License);
    }

    [Fact]
    public void IgnoresSpacesAndLineBreaksFromAnEmail()
    {
        var wrapped = "  " + ScriptKey[..80] + "\r\n" + ScriptKey[80..150] + "\n " + ScriptKey[150..] + "\n";
        Assert.NotNull(Verifier.Check(wrapped, 1).License);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    public void AcceptsAKeyForThisOrALaterMajorVersion(int keyMajor, int appMajor) =>
        Assert.NotNull(Verifier.Check(Sign(Payload(major: keyMajor)), appMajor).License);

    [Fact]
    public void RejectsAKeyForAnEarlierMajorVersion()
    {
        var check = Verifier.Check(Sign(Payload(major: 1)), appMajor: 2);
        Assert.Null(check.License);
        Assert.Equal("This key is for Tidy 1. Tidy 2 needs a key for version 2.", check.Problem);
    }

    [Fact]
    public void RejectsAKeyWhosePayloadWasChanged()
    {
        var signature = ScriptKey[(ScriptKey.LastIndexOf('.') + 1)..];
        var forged = "TIDY1." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Payload(major: 9))) + "." + signature;
        var check = Verifier.Check(forged, 1);
        Assert.Null(check.License);
        Assert.StartsWith("Tidy couldn't confirm this key.", check.Problem);
    }

    [Fact]
    public void RejectsAKeySignedWithAnotherKey()
    {
        var check = LicenseVerifier.Tidy.Check(ScriptKey, 1);
        Assert.Null(check.License);
        Assert.StartsWith("Tidy couldn't confirm this key.", check.Problem);
    }

    [Fact]
    public void RejectsAChangedSignature()
    {
        var last = ScriptKey[^2] == 'A' ? 'B' : 'A';
        Assert.Null(Verifier.Check(ScriptKey[..^2] + last + ScriptKey[^1], 1).License);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("TIDY1.")]
    [InlineData("TIDY1..")]
    [InlineData("TIDY1.abc.def")]
    [InlineData("TIDY1.!!!.???")]
    [InlineData("TIDY1.a.b.c")]
    public void RejectsGarbage(string text)
    {
        var check = Verifier.Check(text, 1);
        Assert.Null(check.License);
        Assert.StartsWith("That isn't a whole Tidy license key.", check.Problem);
    }

    [Fact]
    public void RejectsACutOffKey()
    {
        Assert.StartsWith("That isn't a whole Tidy license key.", Verifier.Check(ScriptKey[..^5], 1).Problem);
        Assert.StartsWith("That isn't a whole Tidy license key.", Verifier.Check("TIDY2" + ScriptKey[5..], 1).Problem);
    }

    [Theory]
    [InlineData("""{"id":"txn_1","email":"a@b.c","edition":"free","major":1,"date":"2026-10-26"}""")]
    [InlineData("""{"id":"txn_1","email":"a@b.c","edition":"pro","major":0,"date":"2026-10-26"}""")]
    [InlineData("""{"id":"txn_1","email":"","edition":"pro","major":1,"date":"2026-10-26"}""")]
    [InlineData("""{"id":"txn_1","edition":"pro","major":1,"date":"2026-10-26"}""")]
    [InlineData("""{"id":"txn_1","email":"a@b.c","edition":"pro","major":"1","date":"2026-10-26"}""")]
    [InlineData("""{"id":"txn_1","email":"a@b.c","edition":"pro","major":1,"date":"26/10/2026"}""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("""not json""")]
    public void RejectsASignedKeyThatIsNotAProLicense(string payload) =>
        Assert.Null(Verifier.Check(Sign(payload), 1).License);

    [Fact]
    public void KeepsTheKeyInTheSettingsFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tidy-license-" + Guid.NewGuid());
        try
        {
            Assert.Null(LicenseFile.Read(folder));
            LicenseFile.Write(folder, "  " + ScriptKey + "\r\n");
            Assert.Equal(ScriptKey, LicenseFile.Read(folder));
            LicenseFile.Delete(folder);
            Assert.Null(LicenseFile.Read(folder));
            LicenseFile.Delete(folder);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed class EntitlementsTests
{
    [Fact]
    public void FreeKeepsEveryFreeFeatureAndProUnlocksTheRest()
    {
        foreach (var feature in Enum.GetValues<Feature>())
        {
            Assert.True(Entitlements.Allows(feature, isPro: true));
            Assert.Equal(!Entitlements.NeedsPro(feature), Entitlements.Allows(feature, isPro: false));
        }
        Assert.False(Entitlements.Allows(Feature.AutomaticCleaning, isPro: false));
    }

    [Fact]
    public void LosingProTurnsAutomaticCleaningOffAndSaysWhy()
    {
        var settings = new AppSettings { AutoClean = CleanSchedule.Weekly, LowSpaceAlerts = true };

        Assert.True(Entitlements.Enforce(settings, isPro: false));

        Assert.Equal(CleanSchedule.Off, settings.AutoClean);
        Assert.True(settings.AutoCleanStoppedWithoutPro);
        // The low-space warning stays free.
        Assert.True(settings.LowSpaceAlerts);
    }

    [Theory]
    [InlineData(CleanSchedule.Weekly, true)]
    [InlineData(CleanSchedule.Off, false)]
    public void EnforceChangesNothingWhenThereIsNothingToStop(CleanSchedule schedule, bool isPro)
    {
        var settings = new AppSettings { AutoClean = schedule };

        Assert.False(Entitlements.Enforce(settings, isPro));

        Assert.Equal(schedule, settings.AutoClean);
        Assert.False(settings.AutoCleanStoppedWithoutPro);
    }
}
