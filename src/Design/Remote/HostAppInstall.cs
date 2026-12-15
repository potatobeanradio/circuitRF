namespace CircuitRF.Design.Remote;

/// <summary>brief-em3d-146 R-em3d146-30, 31 — a release's Linux archive put on a host, in the account's own <c>~/.circuitrf/app</c>: no
/// administrator is needed and the host's installation stays as it is.</summary>
public static class HostAppInstall
{
    /// <summary>x64 or arm64, as a release's archive is called; null for a host that has none (a Mac's is a disk image).</summary>
    public static string? Processor(HostStatus status) => status.System switch
    {
        "Linux x86_64" => "x64", "Linux aarch64" or "Linux arm64" => "arm64", _ => null,
    };

    /// <param name="archive">The archive, already checked.</param>
    /// <param name="sent">Bytes sent so far.</param>
    /// <returns>Why it is not there; null when it is, and starts.</returns>
    public static string? Put(SshSession session, string archive, string version, Action<long>? sent = null, CancellationToken ct = default)
    {
        var run = session.Run(["sh", "-c", RemoteScripts.Text("app-put.sh"), "sh", version], timeout: TimeSpan.FromHours(2), ct: ct, input: to =>
        {
            using var from = File.OpenRead(archive);
            var buffer = new byte[1 << 17];
            long done = 0;
            for (int n; (n = from.Read(buffer)) > 0;) { to.Write(buffer, 0, n); sent?.Invoke(done += n); }
        });
        if (run.Connection is { } lost) return lost.Sentence;
        return run.Ok ? null : $"circuitRF {version} could not be installed on {session.Name}: {run.Message.Split('\n')[^1].Trim()}";
    }
}
