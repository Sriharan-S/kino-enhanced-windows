using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Kino;

/// <summary>
/// One Kino window per profile. A second launch (e.g. clicking an invite link while Kino is open) hands its
/// arguments to the running window and exits. Otherwise both would use the same device token, and joining the same
/// screen would replace the first one's connection.
/// </summary>
internal sealed partial class SingleInstance : IDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    public SingleInstance(string profile) => _pipeName = PipeName(profile);

    /// <summary>Per user and profile; a portable copy has its own data, so it gets its own channel too.</summary>
    private static string PipeName(string profile)
    {
        string name = $"Kino-{Environment.UserName}-{profile}";
        if (!Kino.Core.KinoPaths.IsPortable) return name;
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Kino.Core.KinoPaths.DataRoot.ToLowerInvariant()));
        return $"{name}-portable-{Convert.ToHexStringLower(hash)[..12]}";
    }

    /// <summary>
    /// Sends the arguments to a running instance of this profile. True if one took them. False: this launch is the first,
    /// and owns the launch claim until it exits.
    /// <para>
    /// Explorer starts one Kino per selected file (Open with, 0.7.1), a moment apart, before the first has a window to
    /// listen with. So a launch first tries the pipe (300 ms: a Kino that is already up answers at once); then claims the
    /// launch with a named mutex. Whoever claims it starts the window; the others keep trying the pipe until its window
    /// listens (up to <see cref="WaitForFirst"/>), or take the claim over if that Kino went away.
    /// </para>
    /// </summary>
    public static bool TryForward(string profile, string[] args)
    {
        string name = PipeName(profile);
        if (Send(name, args, 300)) return true;
        _claim = new Mutex(initiallyOwned: true, @"Local\" + name, out bool claimed);
        if (claimed) return false;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed < WaitForFirst)
        {
            if (Send(name, args, 500)) return true;
            try
            {
                if (_claim.WaitOne(0)) return false; // the first one exited without a window: this one starts instead
            }
            catch (AbandonedMutexException)
            {
                return false; // it ended without letting go: ours now
            }
        }
        return false; // it never listened: start a window rather than lose the file
    }

    /// <summary>How long a later launch waits for the first one's window.</summary>
    private static readonly TimeSpan WaitForFirst = TimeSpan.FromSeconds(20);

    /// <summary>The launch claim, held by the first instance for its whole life (kept here so it isn't collected).</summary>
    private static Mutex? _claim;

    private static bool Send(string pipeName, string[] args, int timeoutMs)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            pipe.Connect(timeoutMs);
            AllowSetForegroundWindow(ASFW_ANY); // let the running window come to the front
            using var writer = new StreamWriter(pipe);
            writer.Write(JsonSerializer.Serialize(args));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false; // nobody listening (yet)
        }
    }

    /// <summary>Receives arguments from later launches. <paramref name="onArgs"/> runs on a background thread.</summary>
    public void Listen(Action<string[]> onArgs) => _ = Task.Run(async () =>
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(_cts.Token);
                using var reader = new StreamReader(pipe);
                string json = await reader.ReadToEndAsync(_cts.Token);
                if (JsonSerializer.Deserialize<string[]>(json) is { } args) onArgs(args);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or JsonException) { /* bad message; keep listening */ }
        }
    });

    public void Dispose() => _cts.Cancel();

    private const int ASFW_ANY = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}

/// <summary>Registers the <c>kino://</c> link scheme for the current user (no admin rights needed).</summary>
internal static class ProtocolRegistration
{
    public static void EnsureRegistered()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            string command = $"\"{exe}\" \"%1\"";

            // A portable copy doesn't take links over from a working installed copy.
            if (Kino.Core.KinoPaths.IsPortable &&
                Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + Kino.Core.InviteLink.Scheme + @"\shell\open\command")?.GetValue(null) is string existing &&
                existing.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } other &&
                !string.Equals(other, exe, StringComparison.OrdinalIgnoreCase) && File.Exists(other))
                return;

            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Kino.Core.InviteLink.Scheme);
            key.SetValue(null, "URL:Kino invite link");
            key.SetValue("URL Protocol", "");
            using var open = key.CreateSubKey(@"shell\open\command");
            if (open.GetValue(null) as string != command) open.SetValue(null, command);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // Links just won't open the app; everything else works.
        }
    }
}
