using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Kino.Core;

/// <summary>Why an update couldn't be downloaded or started; the message is a sentence for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The in-app updater: picks this copy's file from a release (installer or portable zip, same architecture), downloads
/// it from the repository's releases only, checks it against the release's SHA256SUMS.txt, and starts it.
/// Installed copies run the new installer silently; it closes Kino, installs over it and starts it again.
/// Portable copies unpack the zip next to the data and a small script copies it over Kino's folder once Kino has exited.
/// </summary>
public static class Updater
{
    public const string SumsName = "SHA256SUMS.txt";

    /// <summary>Files are downloaded to and run from here; emptied at the next start.</summary>
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), "Kino-Update");

    /// <summary>Written by the portable update script when it couldn't copy the new files; read at the next start.</summary>
    public static string FailedMarker => KinoPaths.For("update-failed.txt");

    /// <summary>A download that gets no data for this long fails (rather than hanging on a dead connection).</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    public static string? ArchName(Architecture a) => a switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        _ => null,
    };

    /// <summary>The release file this copy updates from: "Kino-Setup-x64.exe" or "Kino-Portable-x64.zip".</summary>
    public static string? AssetName(bool portable, Architecture arch) =>
        ArchName(arch) is { } a ? portable ? $"Kino-Portable-{a}.zip" : $"Kino-Setup-{a}.exe" : null;

    public static string? AssetForThisCopy() => AssetName(KinoPaths.IsPortable, RuntimeInformation.ProcessArchitecture);

    /// <summary>Only files attached to this repository's releases are downloaded (GitHub then redirects to its storage).</summary>
    public static bool IsTrustedUrl(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && string.IsNullOrEmpty(url.UserInfo) &&
        url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        url.AbsolutePath.StartsWith($"/{Updates.Repository}/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads "hash  name" lines (sha256sum's format; "hash *name" too). Names are matched without case.</summary>
    public static IReadOnlyDictionary<string, string> ParseSums(string text)
    {
        var sums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int space = line.IndexOf(' ');
            if (space != 64) continue;
            string hash = line[..64].ToLowerInvariant();
            if (!hash.All(Uri.IsHexDigit)) continue;
            string name = line[space..].TrimStart(' ', '*');
            if (name.Length > 0) sums[name] = hash;
        }
        return sums;
    }

    /// <summary>Release notes as plain text for a dialog: no Markdown marks, bullets as "•", at most 4000 characters.</summary>
    public static string PlainNotes(string markdown)
    {
        var sb = new StringBuilder();
        foreach (string raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#')) line = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
                line = new string(' ', Math.Min(line.Length - trimmed.Length, 8)) + "• " + trimmed[2..];
            line = line.Replace("**", "").Replace("`", "");
            sb.Append(line).Append('\n');
        }
        string text = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\n{3,}", "\n\n").Trim();
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1"); // [text](link) → text
        return text.Length <= 4000 ? text : text[..4000].TrimEnd() + "…";
    }

    /// <summary>
    /// Downloads <paramref name="assetName"/> of <paramref name="release"/> into <see cref="Folder"/> and checks its
    /// SHA-256. Returns the file's path. Throws <see cref="UpdateException"/> (or OperationCanceledException).
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, Updates.Release release, string assetName,
        IProgress<double>? progress, CancellationToken ct, string? folder = null)
    {
        folder ??= Folder;
        var asset = release.Find(assetName) ?? throw new UpdateException($"This release has no {assetName}.");
        var sumsAsset = release.Find(SumsName) ?? throw new UpdateException("This release has no checksums, so it can't be checked.");
        if (!IsTrustedUrl(asset.Url) || !IsTrustedUrl(sumsAsset.Url)) throw new UpdateException("The release's download links aren't on Kino's release page.");

        string sumsText;
        try
        {
            using var sumsRes = await http.GetAsync(sumsAsset.Url, ct);
            if (!sumsRes.IsSuccessStatusCode) throw new UpdateException(Refused(sumsRes.StatusCode));
            sumsText = await sumsRes.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException e) { throw new UpdateException("Couldn't download the update. Check your connection and try again.", e); }
        if (!ParseSums(sumsText).TryGetValue(assetName, out string? expected))
            throw new UpdateException($"The release's checksums don't list {assetName}.");

        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, assetName);
        string partial = path + ".part";
        try
        {
            using var res = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!res.IsSuccessStatusCode) throw new UpdateException(Refused(res.StatusCode));
            long total = res.Content.Headers.ContentLength ?? asset.Size;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await res.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[81920];
                long done = 0;
                double lastReport = -1;
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(StallTimeout);
                    int n;
                    try { n = await input.ReadAsync(buffer, stall.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new UpdateException("The download stopped. Check your connection and try again.");
                    }
                    if (n == 0) break;
                    hash.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0)
                    {
                        double fraction = Math.Min(1, (double)done / total);
                        if (fraction - lastReport >= 0.01 || fraction == 1) { progress?.Report(fraction); lastReport = fraction; }
                    }
                }
            }
            string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (actual != expected) throw new UpdateException("The downloaded file doesn't match the release's checksum, so it wasn't used. Try again.");
            File.Move(partial, path, overwrite: true);
            return path;
        }
        catch (HttpRequestException e)
        {
            throw new UpdateException("Couldn't download the update. Check your connection and try again.", e);
        }
        catch (IOException e)
        {
            throw new UpdateException("Couldn't save the update: " + e.Message, e);
        }
        finally
        {
            try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A refusal names the answer: a firewall or proxy that blocks GitHub's files answers 403.</summary>
    internal static string Refused(System.Net.HttpStatusCode status) =>
        $"Couldn't download the update: the server answered {(int)status}{(status == System.Net.HttpStatusCode.Forbidden ? " (blocked; a firewall or proxy on this network may not allow GitHub downloads)" : "")}.";

    /// <summary>Starts the downloaded installer silently. It closes Kino, installs over it and starts it again.</summary>
    public static void StartInstaller(string setupPath)
    {
        try
        {
            // /UPDATE=1 is read by the installer's [Run] section to start Kino again after a silent install.
            var info = new ProcessStartInfo(setupPath) { UseShellExecute = true };
            foreach (string a in new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/UPDATE=1" }) info.ArgumentList.Add(a);
            Process.Start(info);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            throw new UpdateException("Couldn't start the installer: " + e.Message, e);
        }
    }

    /// <summary>A portable copy can update itself only if its folder can be written to (not, say, a read-only stick).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            string probe = Path.Combine(folder, $".kino-write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Unpacks the portable zip and starts a hidden script that waits for this process to exit, copies the new files
    /// over <paramref name="appFolder"/> (the Data folder isn't in the zip, so it is kept) and starts Kino again.
    /// </summary>
    public static System.Diagnostics.Process? StartPortableUpdate(string zipPath, string appFolder, int processId, string? failedMarker = null)
    {
        string staging = Path.Combine(Path.GetDirectoryName(zipPath)!, "staging");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            ZipFile.ExtractToDirectory(zipPath, staging);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new UpdateException("Couldn't unpack the update: " + e.Message, e);
        }
        string from = Path.Combine(staging, "Kino");
        if (!File.Exists(Path.Combine(from, "Kino.exe"))) throw new UpdateException("The portable zip doesn't contain Kino.exe.");

        string script = Path.Combine(Path.GetDirectoryName(zipPath)!, "apply-update.ps1");
        File.WriteAllText(script, PortableScript, Encoding.UTF8);
        try
        {
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var info = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script,
                         "-WaitFor", processId.ToString(System.Globalization.CultureInfo.InvariantCulture), "-From", from, "-To", appFolder, "-Failed", failedMarker ?? FailedMarker })
                info.ArgumentList.Add(a);
            return Process.Start(info);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            throw new UpdateException("Couldn't start the update: " + e.Message, e);
        }
    }

    /// <summary>Removes what a previous update left behind. Never throws.</summary>
    public static void CleanUp()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use (an installer still running); next time */ }
    }

    // Robocopy retries files that are still locked; exit codes below 8 mean success.
    internal const string PortableScript = """
        param([int]$WaitFor, [string]$From, [string]$To, [string]$Failed)
        try { Wait-Process -Id $WaitFor -Timeout 60 -ErrorAction Stop } catch { }
        & robocopy.exe $From $To /E /R:30 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) {
            New-Item -ItemType Directory -Force (Split-Path $Failed) | Out-Null
            Set-Content -Path $Failed -Value "robocopy exit code $LASTEXITCODE" -Encoding UTF8
        }
        Start-Process -FilePath (Join-Path $To 'Kino.exe')
        """;
}
