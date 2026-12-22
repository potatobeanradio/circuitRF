using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Remote;

/// <summary>Why a run could not start, or could not go on, on its host: one id a reason, so the Messages window and <c>--json</c> can tell them apart.</summary>
public static class RemoteDiagnostics
{
    private static Diagnostic Refused(string id, string template, params (string Name, object? Value)[] args)
        => Diagnostic.Create("em.refused.remote-host." + id, DiagnosticSeverity.Error, template, args);

    public static Diagnostic FollowedElsewhere(string host) => Refused("followed-elsewhere",
        "Another circuitRF on this computer is following this run on {host} and brings its results back, so this one left it alone.", ("host", host));

    public static Diagnostic Gone(string host) => Refused("gone",
        "This run is no longer on {host}: its folder was removed there, or its time ran out (keep_results_days in that host's limits).", ("host", host));

    public static Diagnostic AnotherRun(string host) => Refused("another-run",
        "{host} holds a different run for this setup, so there is nothing to collect for this one.", ("host", host));

    public static Diagnostic EarlierRunGoesOn(string host) => Refused("earlier-run",
        "Nothing was started: an earlier run of this setup is still going on {host}.", ("host", host));

    public static Diagnostic NotStarted(string host, string reason) => Refused("not-started",
        "The run could not be started on {host}: {reason}.", ("host", host), ("reason", reason));

    public static Diagnostic DiskFull(string host, string folder) => Refused("disk-full",
        "The disk {folder} is on is full on {host}, so the run could not be put there. Free some space, or name a folder on a larger disk: " +
        "work_folder in that host's limits.", ("folder", folder), ("host", host));

    public static Diagnostic NotSent(string host, string folder, string reason) => Refused("not-sent",
        "The run could not be put in {folder} on {host}: {reason}.", ("folder", folder), ("host", host), ("reason", reason));

    public static Diagnostic NotRead(string host, string file, string reason) => Refused("not-read",
        "The run was not sent to {host}: {file} could not be read on this computer ({reason}).", ("host", host), ("file", file), ("reason", reason));

    public static Diagnostic TooLarge(string host, string needs, string most) => Refused("too-large",
        "The run needs about {needs} of memory, and {host} lets runs use {most}. Make it smaller, or raise max_memory_gb in that host's limits if it has more.",
        ("needs", needs), ("host", host), ("most", most));
}
