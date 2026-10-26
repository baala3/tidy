using System.Security.Principal;
using Tidy.Core.WindowsCleanup;

namespace Tidy.Core.Startup;

/// <summary>The Startup page's two jobs for the elevated helper: switching entries that start for everyone, and reading sign-in records.</summary>
public static class ElevatedStartup
{
    public sealed record Switched(Dictionary<string, string?> Errors, string? Problem);

    public sealed record Records(List<SignInProcess> Processes, string? Problem);

    /// <summary>Asks Windows for administrator permission once, then turns each item on or off. Errors are by item ID, null for done.</summary>
    public static async Task<Switched> SetEnabledAsync(IReadOnlyList<StartupItem> items, bool enable)
    {
        var errors = new Dictionary<string, string?>(StringComparer.Ordinal);
        var outcome = await ElevatedSession.RunAsync(ElevatedHelper.Startup, [enable ? "on" : "off", .. items.Select(i => i.Id)], message =>
        {
            if (message.Type == ElevatedMessageType.Done) errors[message.Key] = message.Error;
        });
        if (outcome.Problem is not null) return new Switched(errors, outcome.Problem);
        foreach (var item in items) errors.TryAdd(item.Id, "Tidy's administrator helper stopped before it got to this one.");
        return new Switched(errors, null);
    }

    /// <summary>Asks Windows for administrator permission once, then reads what it recorded at this account's last sign-in.</summary>
    public static async Task<Records> ReadSignInAsync()
    {
        using var user = WindowsIdentity.GetCurrent();
        var processes = new List<SignInProcess>();
        var outcome = await ElevatedSession.RunAsync(ElevatedHelper.SignIn, [user.User!.Value], message =>
        {
            if (message.Type == ElevatedMessageType.SignIn) processes.Add(new SignInProcess(message.Key, message.Milliseconds, message.Bytes));
        });
        return new Records(processes, outcome.Problem);
    }
}
