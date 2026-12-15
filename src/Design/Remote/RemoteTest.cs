using System.Globalization;

namespace CircuitRF.Design.Remote;

/// <summary>What Test found out about a host itself, whatever will run there.</summary>
/// <param name="Failure">Why the host could not be asked; nothing else is known then.</param>
/// <param name="Outlives">Whether a program started there goes on after the connection that started it ends; null: it could not be tried.</param>
public sealed record RemoteTestResult(HostStatus? Status, SshFailure? Failure, bool? Outlives)
{
    /// <summary>Why no run can go there, or null.</summary>
    public string? Refusal => Failure?.Sentence ?? Status?.Unusable;
}

/// <summary>brief-em3d-145 R-em3d145-8, R-em3d145-17 — Test: connect, read the host, and see whether a run would outlive its login.</summary>
public static class RemoteTest
{
    /// <summary>How long the host is given to end what a login left behind.</summary>
    internal static TimeSpan Logout { get; set; } = TimeSpan.FromSeconds(3);

    public static string EndsAtLogout(RemoteHost host)
        => $"Runs on {host.Display} stop if the connection is lost: that computer ends a user's programs when they log out. " +
           "On Linux an administrator there can change that for your account: loginctl enable-linger <your user name>.";

    public static RemoteTestResult Run(SshSession session, CancellationToken ct = default)
    {
        var status = session.Status(out var failure, ct);
        if (status is null) return new(null, failure, null);
        if (status.Unusable is not null) return new(status, null, null);
        string folder = $"{status.Home}/.circuitrf/stay-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8]}";
        bool? outlives = null;
        if (session.Script("stay.sh", ["begin", folder], ct) is { Ok: true })
        {
            if (ct.WaitHandle.WaitOne(Logout)) ct.ThrowIfCancellationRequested();
            outlives = session.Script("stay.sh", ["look", folder], ct) is { Ok: true } look ? look.Text.Trim() == "stayed" : null;
        }
        if (outlives is { } kept && kept == RemoteSettings.Load().EndsAtLogout.Contains(session.Host.Destination))
            RemoteSettings.Update(s => { if (kept) s.EndsAtLogout.Remove(session.Host.Destination); else s.EndsAtLogout.Add(session.Host.Destination); });
        return new(status, null, outlives);
    }
}
