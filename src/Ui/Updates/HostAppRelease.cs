using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Design.Remote;

namespace CircuitRF.Ui.Updates;

/// <summary>brief-em3d-146 M4 — the release this circuitRF is, put on a host: its Linux archive is downloaded to this computer, checked
/// as an update is checked, and sent. Only ever by the user's click.</summary>
public static class HostAppRelease
{
    /// <param name="say">What is being done, for the row it was asked from.</param>
    /// <returns>Why it was not installed; null when it was.</returns>
    public static async Task<string?> InstallAsync(SshSession session, HostStatus status, Action<string> say, CancellationToken ct = default,
                                                   IUpdateFeed? feed = null, HttpClient? download = null, ReleaseTrust? trust = null, string? version = null)
    {
        version ??= HostApp.Here;
        if (HostAppInstall.Processor(status) is not { } processor) return $"Install circuitRF on {session.Name} from its own disk image.";
        string folder = Directory.CreateTempSubdirectory("crf-release-").FullName;
        using var http = feed is null ? UpdateDownloader.CreateHttpClient() : null;
        using var own = download is null ? UpdateDownloader.CreateDownloadHttpClient() : null;
        try
        {
            say($"Looking for circuitRF {version}\u2026");
            feed ??= new GitHubReleasesFeed(http!);
            var release = (await feed.ListReleasesAsync(ct).ConfigureAwait(false)).FirstOrDefault(r => !r.IsDraft && r.VersionText == version);
            if (release is null) return $"circuitRF {version} is not a published release, so there is nothing to install.";
            var found = await UpdateSelector.AssetOfAsync(feed, release, null, "circuitRF", UpdatePlatform.Linux,
                                                          processor == "arm64" ? Architecture.Arm64 : Architecture.X64, ct, trust).ConfigureAwait(false);
            if (found is null) return $"The release {version} has no signed archive for that computer's processor.";

            string Of(long bytes) => found.Asset.Size > 0 ? $"{bytes >> 20} of {found.Asset.Size >> 20} MB" : $"{bytes >> 20} MB";
            var got = await new UpdateDownloader(download ?? own!, new DriveFreeSpaceProbe())
                .DownloadAsync(found.Asset, folder, found.Asset.Size, new Told(b => say($"Downloading to this computer, {Of(b)}")), ct).ConfigureAwait(false);
            if (got.Outcome == DownloadOutcome.OutOfSpace) return "This computer has too little disk space for the download.";
            if (got is not { Outcome: DownloadOutcome.Completed, Path: { } archive }) return $"circuitRF {version} could not be downloaded.";
            if (!(await PayloadVerifier.VerifyHashAsync(archive, found.Asset.Sha256, ct).ConfigureAwait(false)).Ok)
                return "The download is not the file that was published. Nothing was sent.";

            say($"Sending to {session.Name}\u2026");
            long last = 0;
            return await Task.Run(() => HostAppInstall.Put(session, archive, version, b =>
            {
                if (b - last < 1 << 21 && b != found.Asset.Size) return;
                last = b;
                say(b == found.Asset.Size ? $"Unpacking on {session.Name}\u2026" : $"Sending to {session.Name}, {Of(b)}");
            }, ct), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested) { return $"circuitRF {version} could not be downloaded: {e.Message}"; }
        finally { try { Directory.Delete(folder, recursive: true); } catch (IOException) { } }
    }

    private sealed class Told(Action<long> report) : IProgress<long>
    {
        private long _last = -1;
        public void Report(long value) { if (value >> 20 != _last) { _last = value >> 20; report(value); } }
    }
}
