using System.Text;

namespace CircuitRF.Design.Remote;

/// <summary>
/// brief-em3d-145 R-em3d145-2, R-em3d145-3 — the one place a remote command line is written. <c>ssh</c> joins its arguments with
/// spaces and hands the result to the account's login shell on the host, so every argument is single-quoted here and nothing is
/// ever spliced into a script. The command first prints a marker on both its streams: whatever a login script printed
/// comes before it and is thrown away.
/// </summary>
public static class RemoteCommand
{
    /// <summary>What runs first on the host: $1 the marker, $2 the folder, then the program and its arguments. One line, because
    /// not every login shell takes a line break inside quotes.</summary>
    private const string Wrapper =
        // A Mac's tar adds a file of its own beside each one that carries attributes, unless it is told not to.
        "COPYFILE_DISABLE=1; export COPYFILE_DISABLE; printf \"\\n%s\\n\" \"$1\"; printf \"\\n%s\\n\" \"$1\" >&2; d=$2; shift 2; if [ -n \"$d\" ]; then cd \"$d\" || exit 97; fi; exec \"$@\"";

    /// <summary>One argument, as the host's shell will hand it to the program: unchanged.</summary>
    public static string Quote(string argument) => "'" + argument.Replace("'", "'\\''") + "'";

    /// <summary>The command line for <paramref name="argv"/>.</summary>
    public static string Line(string marker, string? cwd, IReadOnlyList<string> argv)
        => string.Join(' ', new[] { "sh", "-c", Wrapper, "circuitrf", marker, cwd ?? "" }.Concat(argv).Select(Quote));

    /// <summary>A marker no login script prints.</summary>
    public static string NewMarker() => "circuitrf-" + Guid.NewGuid().ToString("N");

    /// <summary>The arguments of <c>ssh</c> itself. <c>BatchMode</c> makes anything that would prompt fail instead, the two
    /// alive options end a connection that has gone quiet, and <c>--</c> keeps the host from being read as an option. Nothing the user's own
    /// configuration forwards goes along: a host may be shared, and its other users have no business with this computer's keys.</summary>
    public static IReadOnlyList<string> SshArguments(RemoteHost host, string line) =>
    [
        "-T", "-a", "-x", "-o", "ClearAllForwardings=yes", "-o", "BatchMode=yes", "-o", $"ConnectTimeout={ConnectSeconds}", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3",
        "--", host.Destination, line,
    ];

    public const int ConnectSeconds = 15;

    /// <summary>A script file's text holding one command: what the supervisor runs for a step.</summary>
    /// <param name="clear">Environment variables of the host that are unset first; a trailing <c>*</c> takes every one that
    /// begins so.</param>
    public static string Script(IReadOnlyList<string> argv, IReadOnlyDictionary<string, string>? environment = null,
                                IReadOnlyList<string>? clear = null)
    {
        var sb = new StringBuilder();
        foreach (string name in clear ?? [])
            if (name.EndsWith('*'))
                sb.Append("for v in $(env | sed -n 's/^\\(").Append(name[..^1]).Append("[A-Za-z0-9_]*\\)=.*/\\1/p'); do unset \"$v\"; done\n");
            else
                sb.Append("unset ").Append(name).Append('\n');
        foreach (var (k, v) in environment ?? new Dictionary<string, string>())
            sb.Append("export ").Append(k).Append('=').Append(Quote(v)).Append('\n');
        return sb.Append("exec ").Append(string.Join(' ', argv.Select(Quote))).Append('\n').ToString();
    }

    /// <summary>Where <paramref name="marker"/>'s line ends in <paramref name="bytes"/>, or -1 when it is not there.</summary>
    public static int After(ReadOnlySpan<byte> bytes, string marker)
    {
        byte[] line = Encoding.ASCII.GetBytes("\n" + marker + "\n");
        int at = bytes.IndexOf(line);
        return at < 0 ? -1 : at + line.Length;
    }

    /// <summary>Reads <paramref name="stream"/> up to and past the marker. False when it ended first.</summary>
    public static bool Skip(Stream stream, string? marker)
    {
        if (marker is null) return true;
        byte[] line = Encoding.ASCII.GetBytes("\n" + marker + "\n");
        int matched = 0;
        var one = new byte[1];
        // One byte at a time: what follows the marker belongs to the caller. A login script's few lines cost nothing.
        while (stream.Read(one, 0, 1) == 1)
        {
            if (one[0] == line[matched]) { if (++matched == line.Length) return true; }
            else matched = one[0] == line[0] ? 1 : 0;
        }
        return false;
    }
}
