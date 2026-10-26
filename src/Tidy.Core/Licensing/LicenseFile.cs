namespace Tidy.Core.Licensing;

/// <summary>The license key, kept as text in <c>license.key</c> beside settings.json and checked again each time Tidy starts.</summary>
public static class LicenseFile
{
    public static string? Read(string folder)
    {
        try
        {
            var file = Path.Combine(folder, "license.key");
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Write(string folder, string key)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "license.key");
        var temp = file + ".tmp";
        File.WriteAllText(temp, key.Trim());
        File.Move(temp, file, overwrite: true);
    }

    public static void Delete(string folder) => File.Delete(Path.Combine(folder, "license.key"));
}
