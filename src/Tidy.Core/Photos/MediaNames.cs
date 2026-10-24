using System.Text.RegularExpressions;

namespace Tidy.Core.Photos;

/// <summary>Tells messaging app copies and screenshots apart by the names their apps give them.</summary>
public static partial class MediaNames
{
    /// <summary>
    /// The messaging app that saved this file, or null. WhatsApp names files
    /// "IMG-20240101-WA0001.jpg" or "WhatsApp Image 2024-01-01 at 12.00.00.jpeg" and its
    /// phone backups keep them in "WhatsApp Images"; Telegram Desktop saves to a
    /// "Telegram Desktop" folder as "photo_2024-01-01_12-00-00.jpg"; Signal as
    /// "signal-2024-01-01-120000.jpg".
    /// </summary>
    public static string? MessagingApp(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (WhatsAppName().IsMatch(name)) return "WhatsApp";
        if (TelegramName().IsMatch(name)) return "Telegram";
        if (SignalName().IsMatch(name)) return "Signal";
        foreach (var folder in Folders(path))
        {
            if (folder.Equals("Telegram Desktop", StringComparison.OrdinalIgnoreCase)) return "Telegram";
            if (folder.Equals("WhatsApp", StringComparison.OrdinalIgnoreCase) || folder.StartsWith("WhatsApp ", StringComparison.OrdinalIgnoreCase)) return "WhatsApp";
        }
        return null;
    }

    /// <summary>
    /// Whether this picture is a screenshot: in a Screenshots folder (where Windows and the
    /// Snipping Tool save them), or named "Screenshot 2024-01-01 120000.png" and the like.
    /// </summary>
    public static bool IsScreenshot(string path) =>
        ScreenshotName().IsMatch(Path.GetFileNameWithoutExtension(path)) ||
        Folders(path).Any(f => f.Equals("Screenshots", StringComparison.OrdinalIgnoreCase));

    private static string[] Folders(string path) =>
        (Path.GetDirectoryName(path) ?? "").Split('\\', StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(@"^(IMG|VID|AUD|PTT|STK|DOC)-\d{8}-WA\d{3,}|^WhatsApp (Image|Video|Audio|Ptt) \d{4}-\d{2}-\d{2} at ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppName();

    [GeneratedRegex(@"^(photo|video|sticker|file)_\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TelegramName();

    [GeneratedRegex(@"^signal-\d{4}-\d{2}-\d{2}-\d{6}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignalName();

    [GeneratedRegex(@"^(Screenshot|Screen ?Shot|Capture d.écran|Bildschirmfoto|Captura de pantalla)[\s_(-]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenshotName();
}
