using System.Globalization;

namespace CircuitRF.Design.Remote;

public enum CheckState { Ok, Missing, NotChecked }

/// <summary>One step of setting up a host, as it was found.</summary>
/// <param name="Id">The step's name: the anchor of its section on the page Setting up a remote host.</param>
/// <param name="Fix">The command that puts it right, or what to read; null when there is nothing to do.</param>
/// <param name="Required">Whether runs need it. A step that is not required is reported and fails nothing.</param>
/// <param name="Administrator">Whether the command needs administrator rights on that computer. circuitRF prints it and never runs it.</param>
public sealed record RemoteCheckItem(string Id, string Name, CheckState State, string Detail, string? Fix = null, bool Required = true, bool Administrator = false);

/// <summary>
/// brief-em3d-145 R-em3d145-36 — the page Setting up a remote host as a command: the same list, in the same order, each step found to be
/// in place, missing with the command that fixes it, or not checked. It changes nothing.
/// </summary>
public static class RemoteCheck
{
    public const string SshServer = "ssh-server", Account = "account", Keys = "keys", Machine = "machine", Tools = "tools", Solver = "solver", App = "circuitrf",
                        Limits = "limits", WorkFolder = "work-folder", Logout = "logout", Queue = "shared-queue", Accepting = "accepting";

    /// <summary>The steps, in the page's order.</summary>
    public static IReadOnlyList<string> Steps { get; } = [Machine, Tools, SshServer, Account, Keys, Solver, App, Limits, WorkFolder, Logout, Queue, Accepting];

    /// <param name="session">The host, or null for the computer this runs on.</param>
    /// <param name="solvers">What the kinds of work that run there need, checked by those who know them.</param>
    public static IReadOnlyList<RemoteCheckItem> Run(SshSession? session, Func<HostStatus, IReadOnlyList<RemoteCheckItem>> solvers, CancellationToken ct = default)
    {
        var items = new List<RemoteCheckItem>();
        HostStatus? status;
        Dictionary<string, string> facts;
        bool? outlives = null;
        if (session is not null)
        {
            var test = RemoteTest.Run(session, ct);
            if (test.Failure is { } failure) return Unreached(session.Host, failure);
            (status, outlives) = (test.Status, test.Outlives);
            facts = Facts(session.Script("check.sh", ct: ct).Text);
        }
        else
        {
            status = ThisHost.Status();
            if (status is null) return [new(Machine, "The computer", CheckState.Missing, "This computer could not be asked what it has.")];
            ThisHost.Script("check.sh", out string more);
            facts = Facts(more);
        }
        var s = status!;
        string user = s.User.Length > 0 ? s.User : "<user>";
        string F(string k) => facts.GetValueOrDefault(k, "");
        bool can = s.IsMac || s.IsWindows || s.System is "Linux x86_64" or "Linux aarch64" or "Linux arm64";
        items.Add(can
            ? new(Machine, "The computer", CheckState.Ok, $"{(s.IsMac ? "macOS" : s.IsWindows ? "Windows" : "64-bit Linux")}, {s.Cores.Count} cores, {Size(s.MemoryBytes)} of memory.")
            : new(Machine, "The computer", CheckState.Missing, $"It runs {(s.System.Length > 0 ? s.System : "an unknown system")}; {RemoteHost.Systems}."));
        if (!can) return items;

        items.Add(s.Missing.Count == 0
            ? new(Tools, "Standard tools", CheckState.Ok, s.IsMac ? "macOS has what circuitRF needs." : s.IsWindows ? "circuitRF does there what other systems have tools for." : "flock, setsid, free, ps, awk, tar and df are there.")
            : new(Tools, "Standard tools", CheckState.Missing, $"Missing: {string.Join(", ", s.Missing)}.", Install(F("os"), "util-linux procps tar"), Administrator: true));

        items.Add(session is not null ? new(SshServer, "SSH server", CheckState.Ok, "This connection uses it.")
                : F("sshd") == "active" ? new(SshServer, "SSH server", CheckState.Ok, "It is running.")
                : F("sshd") == "inactive" ? new(SshServer, "SSH server", CheckState.Missing, "No SSH server is running.", s.IsMac ? MacServer : s.IsWindows ? WindowsServer : Server(F("os")), Administrator: true)
                : new(SshServer, "SSH server", CheckState.NotChecked, "circuitRF could not ask this system whether one is running.", "ssh localhost true", Required: false));

        items.Add(F("uid") == "0" ? new(Account, "Account", CheckState.Missing, "You are signed in as the administrator (root). Use an ordinary account for each person.",
                                        s.IsMac ? "System Settings ▸ Users & Groups ▸ Add User" : s.IsWindows ? "Settings ▸ Accounts ▸ Other users ▸ Add account" : "adduser <name>", Administrator: true)
                : F("admin").Length > 0 ? new(Account, "Account", CheckState.Ok, $"'{user}', which may also act as administrator ({F("admin")}). Runs need no such rights.", Required: false)
                : new(Account, "Account", CheckState.Ok, $"'{user}', an ordinary account."));

        items.Add(session is not null ? new(Keys, "Signing in", CheckState.Ok, "ssh connects without asking for anything.")
                : long.TryParse(F("keys"), out long n) && n > 0 ? new(Keys, "Signing in", CheckState.Ok, $"'{user}' accepts {n} key{(n == 1 ? "" : "s")}.")
                : new(Keys, "Signing in", CheckState.Missing, $"'{user}' has no keys yet ({(s.IsWindows ? F("admin").Length > 0 ? @"%ProgramData%\ssh\administrators_authorized_keys, which Windows reads for an administrator" : @"%USERPROFILE%\.ssh\authorized_keys" : "~/.ssh/authorized_keys")}).",
                      s.IsWindows ? "add the other computer's public key to that file, one key a line" : $"ssh-copy-id {user}@<this computer>   (run on the other computer)"));

        items.AddRange(solvers(s));
        if (session is null) items.Add(new(App, "circuitRF", CheckState.Ok, $"Version {HostApp.Here}.", Required: false));
        else if (HostApp.Check(session, ct) is var (app, trouble))
            items.Add(app is null ? new(App, "circuitRF", CheckState.Missing, trouble!, InstallApp(s), Required: false)
                    : trouble is not null ? new(App, "circuitRF", CheckState.Missing, trouble, InstallApp(s), Required: false)
                    : new(App, "circuitRF", CheckState.Ok, $"{app.Version} in {app.Path}{(app.Against == "matches" ? "" : $", {app.Against} than this computer's {HostApp.Here}")}. It solved a one-resistor circuit.", Required: false));

        items.Add(s.Conf.Problems.Count == 0
            ? new(Limits, "Limits", CheckState.Ok, s.Conf.Admin.Count + s.Conf.User.Count == 0 ? "No host.conf, so every limit has its default."
                : "Set: " + string.Join(", ", HostConf.Keys.Where(k => s.Conf.Admin.ContainsKey(k.Name) || s.Conf.User.ContainsKey(k.Name)).Select(k => $"{k.Name} = {s.Conf.Value(k.Name)}")) + ".")
            : new(Limits, "Limits", CheckState.Missing, string.Join(" ", s.Conf.Problems),
                  $"edit {(s.Conf.Problems.Any(p => p.StartsWith(HostConf.AdminPath, StringComparison.Ordinal)) ? HostConf.AdminPath : s.Conf.UserPath)}",
                  Administrator: s.Conf.Problems.Any(p => p.StartsWith(HostConf.AdminPath, StringComparison.Ordinal))));

        const long Little = 10_000_000_000;
        items.Add(!s.Writable ? new(WorkFolder, "Run folder", CheckState.Missing, $"circuitRF cannot write to {s.WorkFolder}.", $"mkdir -p {RemoteCommand.Quote(s.WorkFolder)}")
                : s.DiskFreeBytes is > 0 and < Little
                    ? new(WorkFolder, "Run folder", CheckState.Missing, $"The disk {s.WorkFolder} is on has {Size(s.DiskFreeBytes)} free. Field results take many GB.",
                          "name a folder on a larger disk: work_folder = /path in host.conf", Required: false)
                    : new(WorkFolder, "Run folder", CheckState.Ok, $"{s.WorkFolder}, on a disk with {Size(s.DiskFreeBytes)} free."));

        // A Mac lets a program go on, and has no setting to change.
        string? linger = s.IsMac || s.IsWindows ? null : $"sudo loginctl enable-linger {user}";
        items.Add(s.Lingers ? new(Logout, "After logout", CheckState.Ok, "Runs are services of this account, which go on after it logs out.")
                : outlives == true ? new(Logout, "After logout", CheckState.Ok, "A program started there went on after its connection ended.")
                : outlives == false ? new(Logout, "After logout", CheckState.Missing, "That computer ended a program when its connection ended, so a run stops if the connection is lost.",
                                          linger, Administrator: true)
                : new(Logout, "After logout", CheckState.NotChecked, "Only Test, or this check with --host from the other computer, can try it.", linger, Required: false, Administrator: true));

        items.Add(s.SharedQueue ? new(Queue, "One queue for everybody", CheckState.Ok, $"Every account here waits in {s.QueueFolder}.")
                : new(Queue, "One queue for everybody", CheckState.NotChecked, "Each account has a queue of its own. If several people use this computer, the command below gives them one.",
                      s.IsWindows ? @"mkdir %ProgramData%\circuitrf\queue && icacls %ProgramData%\circuitrf\queue /grant *S-1-5-32-545:(OI)(CI)M" :
                      "sudo mkdir -p /var/lib/circuitrf && sudo install -d -m 1777 /var/lib/circuitrf/queue && sudo install -m 666 /dev/null /var/lib/circuitrf/queue/.lock", Required: false, Administrator: true));

        items.Add(s.Conf.Accepts ? new(Accepting, "Taking runs", CheckState.Ok, "It takes new runs.")
                : new(Accepting, "Taking runs", CheckState.Missing, "It takes no new runs: accept = no.",
                      s.Conf.Locked("accept") ? $"remove accept = no from {HostConf.AdminPath}" : $"circuitrf remote config --host {session?.Host.Display ?? "local"} accept=yes", Administrator: s.Conf.Locked("accept")));
        return items;
    }

    /// <summary>The list for a host that could not be asked: the step the connection stopped at, and the rest not checked.</summary>
    private static IReadOnlyList<RemoteCheckItem> Unreached(RemoteHost host, SshFailure failure)
    {
        bool key = failure.Trouble == SshTrouble.Authentication;
        return
        [
            new(key ? Keys : SshServer, key ? "Signing in" : "SSH server", CheckState.Missing, failure.Sentence, key ? $"ssh-copy-id {host.Destination}" : $"ssh {host.Destination} true"),
            .. Steps.Where(s => s != (key ? Keys : SshServer)).Select(s => new RemoteCheckItem(s, s, CheckState.NotChecked, "Not reached.", Required: false)),
        ];
    }

    private static Dictionary<string, string> Facts(string text)
        => text.Split('\n').Select(l => l.Split(' ', 2)).Where(f => f.Length == 2).GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[1].Trim());

    private static string Size(long bytes) => Em3d.MachineMemory.Format(bytes);

    private static string InstallApp(HostStatus s) => s.IsMac ? $"install circuitRF {HostApp.Here} for macOS there, as its installation page says"
        : s.IsWindows ? $"install circuitRF {HostApp.Here} for Windows there, as its installation page says"
        : $"install circuitRF {HostApp.Here} for Linux there, or let this computer do it: Settings ▸ Remote ▸ Install {HostApp.Here} on {s.Host.Display}";

    private static string Install(string os, string packages)
        => os.Contains("debian") || os.Contains("ubuntu") || os.Trim().Length == 0 ? $"sudo apt-get install {packages}"
         : os.Contains("suse") ? $"sudo zypper install {packages}"
         : os.Contains("arch") ? $"sudo pacman -S {packages.Replace("procps", "procps-ng")}"
         : $"sudo dnf install {packages.Replace("procps", "procps-ng")}";

    private const string WindowsServer = "in an administrator's PowerShell: Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0; Set-Service sshd -StartupType Automatic; Start-Service sshd";

    private const string MacServer = "System Settings ▸ General ▸ Sharing ▸ Remote Login, on";

    private static string Server(string os)
    {
        bool apt = os.Contains("debian") || os.Contains("ubuntu") || os.Trim().Length == 0;
        return $"{Install(os, os.Contains("arch") ? "openssh" : "openssh-server")} && sudo systemctl enable --now {(apt ? "ssh" : "sshd")}";
    }
}

/// <summary>This computer as a host others run on: what it says of itself, and its own limits.</summary>
public static class ThisHost
{
    /// <summary>Its state, as an <see cref="SshSession.Status"/> of it would be read. Null on a system with no shell to ask.</summary>
    public static HostStatus? Status()
        => OperatingSystem.IsWindows() ? HostStatus.Parse(new RemoteHost("this-computer", "this computer"), string.Join('\n', Hosted.HostedCommands.InfoLines()))
         : Script("info.sh", out string text) ? HostStatus.Parse(new RemoteHost("this-computer", "this computer"), text) : null;

    /// <summary>One of the host scripts, run here.</summary>
    internal static bool Script(string name, out string text)
    {
        text = "";
        if (OperatingSystem.IsWindows()) { text = name == "check.sh" ? Hosted.HostedCommands.CheckText() : ""; return text.Length > 0; }
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-s"])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            })!;
            var errors = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            p.StandardInput.Write(RemoteScripts.Standalone(name));
            p.StandardInput.Close();
            text = output.GetAwaiter().GetResult();
            errors.GetAwaiter().GetResult();
            p.WaitForExit();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return false; }
    }
}
