namespace CircuitRF.Design.Remote;

/// <summary>Why a host could not be reached.</summary>
public enum SshTrouble { NoProgram, NotFound, NotAnswering, HostKeyUnknown, HostKeyChanged, Authentication, NoCommands, Lost, Windows }

/// <summary>
/// brief-em3d-145 R-em3d145-11 — a connection that did not work: which of the known reasons, and the sentence with what fixes it.
/// <c>ssh</c> exits 255 for every one of them and says which only in words.
/// </summary>
public sealed record SshFailure(SshTrouble Trouble, string Sentence)
{
    /// <summary>Whether trying again by itself can help: a network that is away comes back, a missing key does not.</summary>
    public bool Passes => Trouble is SshTrouble.NotFound or SshTrouble.NotAnswering or SshTrouble.Lost;

    public static SshFailure NoProgram => new(SshTrouble.NoProgram, SshProgram.NotFound);

    /// <summary>The reason, from what <c>ssh</c> wrote before it gave up.</summary>
    public static SshFailure Read(RemoteHost host, string said)
    {
        bool Has(string words) => said.Contains(words, StringComparison.OrdinalIgnoreCase);
        string h = host.Display, d = host.Destination;
        if (Has("REMOTE HOST IDENTIFICATION HAS CHANGED"))
            return new(SshTrouble.HostKeyChanged,
                $"{h} is not the computer it was: its host key has changed. If it was reinstalled, remove the old key with " +
                $"'ssh-keygen -R {Bare(d)}', then run 'ssh {d}' in a terminal and accept the new one. If not, ask whoever looks after it.");
        if (Has("Host key verification failed") || Has("authenticity of host"))
            return new(SshTrouble.HostKeyUnknown,
                $"This computer has not connected to {h} before, so its host key is unknown. Run 'ssh {d}' once in a terminal and accept the key.");
        if (Has("Permission denied") || Has("Too many authentication failures") || Has("Authentication failed") || Has("passphrase")
            || Has("No supported authentication methods"))
            return new(SshTrouble.Authentication,
                $"{h} did not let you in without asking for a password. Sign in to it with an SSH key: 'ssh {d}' in a terminal must connect " +
                "without asking for anything. A key with a passphrase has to be in the SSH agent first (ssh-add).");
        if (Has("Could not resolve hostname") || Has("Name or service not known") || Has("nodename nor servname") || Has("No such host is known"))
            return new(SshTrouble.NotFound,
                $"There is no computer called '{Bare(d)}' on this network. Check the name, or connect to the network or VPN {h} is on.");
        string last = Last(said);
        return new(SshTrouble.NotAnswering,
            $"{h} is not answering{(last.Length > 0 ? $" (ssh said: {last})" : "")}. Check that it is on, that its SSH server is running, and that you " +
            "are on its network or VPN.");
    }

    /// <summary>The login worked and the command did not run: an account with no shell, or one held to a single command.</summary>
    public static SshFailure NoCommands(RemoteHost host, string said)
    {
        // Its SSH server hands a command to cmd or to PowerShell, and both say this of `sh`.
        if (said.Contains("not recognized", StringComparison.OrdinalIgnoreCase) || said.Contains("CommandNotFoundException", StringComparison.Ordinal))
            return new(SshTrouble.Windows, $"{host.Display} runs Windows.");
        if (said.Contains(Hosted.HostedLine.NoApp, StringComparison.Ordinal))
            return new(SshTrouble.NoCommands, $"{host.Display} runs Windows and has no circuitRF. Install circuitRF {HostApp.Here} there: on Windows it is what runs the jobs.");
        if (said.Contains($"'{Hosted.HostedCall.Noun}'", StringComparison.Ordinal))
            return new(SshTrouble.NoCommands, $"{host.Display} runs Windows, and its circuitRF is too old to be a host. Install circuitRF {HostApp.Here} there.");
        string last = Last(said);
        return new(SshTrouble.NoCommands, $"{host.Display} let you in but did not run circuitRF's command{(last.Length > 0 ? $" (it said: {last})" : "")}. " +
            "The account needs an ordinary shell. Ask whoever looks after that computer.");
    }

    public static SshFailure LostTo(RemoteHost host) => new(SshTrouble.Lost, $"The connection to {host.Display} was lost.");

    private static string Bare(string destination) => destination[(destination.LastIndexOf('@') + 1)..];

    private static string Last(string said)
        => said.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0)?.TrimEnd('.') ?? "";
}

/// <summary>A short command's output over <c>ssh</c>, with the connection's own failure when that is why there is none.</summary>
public sealed record SshOutput(int ExitCode, byte[] Stdout, byte[] Stderr, SshFailure? Connection)
    : LinuxOutput(ExitCode, Stdout, Stderr, Connection?.Sentence);
