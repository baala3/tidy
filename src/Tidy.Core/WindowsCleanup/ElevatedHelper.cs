using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Tidy.Core.Apps;
using Tidy.Core.Catalog;
using Tidy.Core.SpaceMap;
using Tidy.Core.Startup;

namespace Tidy.Core.WindowsCleanup;

/// <summary>
/// The part of Tidy that runs with administrator rights: <c>Tidy.exe --elevated</c>, started
/// with a UAC prompt for one job. It only measures or runs the Disk Cleanup handlers named in
/// catalog.json, reads one drive's file table for the Space Map, turns startup entries on or
/// off, or reads Windows' sign-in records, never anything else, and reports back over a pipe
/// the app that started it owns. The only path it takes is a drive letter, and it never
/// changes anything on that drive. Startup entries are named by ID and must be ones its own
/// scan finds, so it can't be pointed at anything the Startup page wouldn't offer.
/// </summary>
public static class ElevatedHelper
{
    public const string Argument = "--elevated";
    public const string Measure = "measure";
    public const string Clean = "clean";
    public const string Map = "map";
    public const string Startup = "startup";
    public const string SignIn = "signin";

    /// <summary>Maps a drive for the <see cref="Map"/> job. Tests swap it for one that needs no administrator rights.</summary>
    public static Func<string, IProgress<SpaceScanProgress>, CancellationToken, SpaceMapResult> MapDrive { get; set; } = FileTable.Scan;

    /// <summary>Finds startup entries for the <see cref="Startup"/> job. Tests swap it for one that reads a throwaway key.</summary>
    public static Func<StartupScanner> Startups { get; set; } = () => new StartupScanner(StartupCatalog.Default, AppCatalog.Default);

    /// <summary>Reads sign-in records for the <see cref="SignIn"/> job. Tests swap it for one that needs no administrator rights.</summary>
    public static Func<string, List<SignInProcess>> ReadSignIn { get; set; } = SignInRecords.Read;

    /// <summary>
    /// <c>&lt;pipe&gt; &lt;parent pid&gt; measure|clean &lt;handler key&gt;...</c>,
    /// <c>&lt;pipe&gt; &lt;parent pid&gt; map &lt;drive letter&gt;:</c>,
    /// <c>&lt;pipe&gt; &lt;parent pid&gt; startup on|off &lt;startup item ID&gt;...</c> or
    /// <c>&lt;pipe&gt; &lt;parent pid&gt; signin &lt;user SID&gt;</c>. Returns the exit code.
    /// </summary>
    public static int Run(IReadOnlyList<string> args, ICleanupHandlers handlers)
    {
        if (args.Count < 4 || !int.TryParse(args[1], out var parent) || args[2] is not (Measure or Clean or Map or Startup or SignIn)) return 2;
        var valid = args[2] switch
        {
            Map => args.Count == 4 && args[3] is [var letter, ':'] && char.IsAsciiLetter(letter),
            Startup => args.Count >= 5 && args[3] is "on" or "off",
            SignIn => args.Count == 4 && IsSid(args[3]),
            _ => args.Skip(3).All(CleanupCatalog.Default.WindowsCleanup.Select(e => e.Key).ToHashSet(StringComparer.Ordinal).Contains),
        };
        if (!valid) return 3;

        // Identification only: whoever owns the pipe learns who connected, but can't act as this process.
        using var pipe = new NamedPipeClientStream(".", args[0], PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
        pipe.Connect(TimeSpan.FromSeconds(30));
        // The name was on the command line; make sure it's the app that started this that's listening.
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != parent) return 4;
        if (args[2] == Map) return SendMap(pipe, args[3] + @"\");
        var keys = args.Skip(3).ToList();

        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        void Send(ElevatedMessage message) => writer.WriteLine(JsonSerializer.Serialize(message, ElevatedJsonContext.Default.ElevatedMessage));

        if (args[2] == Startup)
        {
            SwitchStartup(args[3] == "on", args.Skip(4).ToList(), Send);
            return 0;
        }
        if (args[2] == SignIn)
        {
            foreach (var process in ReadSignIn(args[3])) Send(new ElevatedMessage(ElevatedMessageType.SignIn, process.Program, process.DiskBytes, Milliseconds: process.CpuMilliseconds));
            return 0;
        }

        var volume = Path.GetPathRoot(Environment.SystemDirectory)!;
        foreach (var key in keys)
        {
            Send(new ElevatedMessage(ElevatedMessageType.Working, key));
            if (args[2] == Measure)
            {
                Send(new ElevatedMessage(ElevatedMessageType.Size, key, handlers.Measure(key, volume) ?? 0));
            }
            else
            {
                var error = handlers.Purge(key, volume, bytes => Send(new ElevatedMessage(ElevatedMessageType.Progress, key, bytes)), out var freed);
                Send(new ElevatedMessage(ElevatedMessageType.Done, key, freed, error));
            }
        }
        return 0;
    }

    /// <summary>Turns on or off only entries its own scan finds, so a made-up ID changes nothing.</summary>
    private static void SwitchStartup(bool enable, IReadOnlyList<string> ids, Action<ElevatedMessage> send)
    {
        var scanner = Startups();
        var found = scanner.Scan().ToDictionary(i => i.Id, StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var error = found.TryGetValue(id, out var item)
                ? StartupSwitch.Apply(scanner.Places, item, enable, DateTime.UtcNow)
                : "It isn't there anymore. Scan again to see what starts now.";
            send(new ElevatedMessage(ElevatedMessageType.Done, id, Error: error));
        }
    }

    private static bool IsSid(string value)
    {
        try
        {
            return new SecurityIdentifier(value).IsAccountSid();
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Frames of the map job's reply: progress while it reads, then the map or why it failed.</summary>
    public enum MapFrame : byte
    {
        Progress = 1,
        Result = 2,
        Error = 3,
    }

    private static int SendMap(Stream pipe, string drive)
    {
        using var writer = new BinaryWriter(new BufferedStream(pipe, 1 << 16));
        var gate = new Lock();
        void Report(SpaceScanProgress p)
        {
            lock (gate)
            {
                writer.Write((byte)MapFrame.Progress);
                writer.Write(p.Files);
                writer.Write(p.Fraction ?? 0);
                writer.Flush();
            }
        }
        try
        {
            var map = MapDrive(drive, new SynchronousProgress(Report), CancellationToken.None);
            lock (gate)
            {
                writer.Write((byte)MapFrame.Result);
                SpaceMapFormat.Write(writer, map);
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The app went away, or the drive couldn't be read; say why if anyone is listening.
            try
            {
                lock (gate)
                {
                    writer.Write((byte)MapFrame.Error);
                    writer.Write(e.Message);
                }
            }
            catch (IOException)
            {
            }
            return 5;
        }
    }

    /// <summary>Reports on the reading thread; <see cref="Progress{T}"/> would post to a pool thread and could reorder frames.</summary>
    private sealed class SynchronousProgress(Action<SpaceScanProgress> report) : IProgress<SpaceScanProgress>
    {
        public void Report(SpaceScanProgress value) => report(value);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int processId);
}

/// <summary>
/// Starts the elevated helper for one job and relays what it sends. The pipe is created first,
/// as its only instance, and only this user and administrators may open it.
/// </summary>
public static class ElevatedSession
{
    public sealed record Outcome(bool Started, string? Problem);

    /// <summary>A started helper: why it didn't start, or a task that ends with its exit code.</summary>
    public sealed record Launched(string? Problem, Task<int> Exited);

    /// <summary>Starts the helper; by default Tidy itself, elevated through UAC. Tests run it in-process.</summary>
    public static Func<string, Task<Launched>> Launch { get; set; } = LaunchElevated;

    public static Task<Outcome> RunAsync(string job, IReadOnlyList<string> keys, Action<ElevatedMessage> onMessage, CancellationToken cancellation = default) =>
        RunAsync(job, keys, async (pipe, cancel) =>
        {
            using var reader = new StreamReader(pipe);
            while (await reader.ReadLineAsync(cancel) is { } line)
            {
                if (JsonSerializer.Deserialize(line, ElevatedJsonContext.Default.ElevatedMessage) is { } message) onMessage(message);
            }
        }, cancellation);

    /// <summary>Runs a job and hands <paramref name="read"/> what the helper sends, as it arrives.</summary>
    public static async Task<Outcome> RunAsync(string job, IReadOnlyList<string> keys, Func<Stream, CancellationToken, Task> read, CancellationToken cancellation = default)
    {
        var name = "tidy-" + Guid.NewGuid().ToString("N");
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, Security());

        var arguments = $"{ElevatedHelper.Argument} {name} {Environment.ProcessId} {job} " + string.Join(' ', keys.Select(k => $"\"{k}\""));
        var connected = pipe.WaitForConnectionAsync(cancellation);
        var launched = await Launch(arguments);
        if (launched.Problem is not null) return new Outcome(false, launched.Problem);
        // A helper that refuses its job exits without connecting; don't wait for it.
        var first = await Task.WhenAny(connected, launched.Exited, Task.Delay(TimeSpan.FromMinutes(2), cancellation));
        if (first != connected) return new Outcome(false, "Tidy's administrator helper stopped before it could start.");
        await connected;
        await read(pipe, cancellation);
        return new Outcome(true, null);
    }

    private static PipeSecurity Security()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
        return security;
    }

    private static Task<Launched> LaunchElevated(string arguments) => Task.Run(() =>
    {
        try
        {
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (process is null) return new Launched("Tidy's administrator helper couldn't start.", Task.FromResult(-1));
            return new Launched(null, WaitForExit(process));
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return new Launched("Cancelled: Windows asked for permission and it was declined.", Task.FromResult(-1));
        }
        catch (Win32Exception e)
        {
            return new Launched($"Tidy's administrator helper couldn't start ({e.Message.Trim()}).", Task.FromResult(-1));
        }
    });

    private static async Task<int> WaitForExit(System.Diagnostics.Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
    }
}

/// <summary>The fast Space Map scan: the elevated helper reads a drive's file table and sends the map back.</summary>
public static class ElevatedMap
{
    public sealed record Outcome(SpaceMapResult? Map, string? Problem);

    /// <summary>Asks Windows for administrator permission once, then maps the drive at <paramref name="root"/>.</summary>
    public static async Task<Outcome> ScanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken cancellation)
    {
        SpaceMapResult? map = null;
        string? problem = null;
        var outcome = await ElevatedSession.RunAsync(ElevatedHelper.Map, [root[..2]], (pipe, cancel) => Task.Run(() =>
        {
            using var reader = new BinaryReader(pipe);
            try
            {
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    switch ((ElevatedHelper.MapFrame)reader.ReadByte())
                    {
                        case ElevatedHelper.MapFrame.Progress:
                            var records = reader.ReadInt64();
                            var fraction = reader.ReadDouble();
                            progress?.Report(new SpaceScanProgress(records, 0, 0, fraction));
                            break;
                        case ElevatedHelper.MapFrame.Result:
                            map = SpaceMapFormat.Read(reader);
                            return;
                        case ElevatedHelper.MapFrame.Error:
                            problem = reader.ReadString();
                            return;
                        default:
                            throw new InvalidDataException("The administrator helper sent something Tidy doesn't understand.");
                    }
                }
            }
            catch (EndOfStreamException)
            {
                problem = "Tidy's administrator helper stopped before it finished.";
            }
        }, cancel), cancellation);
        return outcome.Started ? new Outcome(map, map is null ? problem ?? "Tidy's administrator helper stopped before it finished." : null) : new Outcome(null, outcome.Problem);
    }
}
