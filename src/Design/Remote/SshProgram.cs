namespace CircuitRF.Design.Remote;

/// <summary>
/// brief-em3d-145 R-em3d145-4 — the <c>ssh</c> already on this computer. circuitRF ships none and holds no credential: keys, the
/// agent and the known hosts are that program's own.
/// </summary>
public static class SshProgram
{
    /// <summary>Names the program outright, for one that is not on <c>PATH</c>.</summary>
    public const string Variable = "CIRCUITRF_SSH";

    /// <summary>The program, or null.</summary>
    public static string? Find() => Find(Environment.GetEnvironmentVariable, File.Exists, OperatingSystem.IsWindows(),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess);

    /// <summary>
    /// The walk, with what it reads supplied. <c>PATH</c>, then on Windows the system's own OpenSSH folder: a 32-bit process
    /// asking for System32 is redirected to a folder that has none, so it looks through Sysnative, as it does for wsl.exe.
    /// </summary>
    internal static string? Find(Func<string, string?> variable, Func<string, bool> exists, bool windows, string windowsFolder, bool redirected)
    {
        if (variable(Variable)?.Trim() is { Length: > 0 } named) return exists(named) ? named : null;
        string name = windows ? "ssh.exe" : "ssh";
        foreach (string d in (variable("PATH") ?? "").Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try { candidate = Path.Combine(d.Trim('"'), name); }
            catch (ArgumentException) { continue; }
            if (exists(candidate)) return candidate;
        }
        if (!windows) return new[] { "/usr/bin/ssh", "/usr/local/bin/ssh", "/opt/homebrew/bin/ssh" }.FirstOrDefault(exists);
        string system = Path.Combine(windowsFolder, redirected ? "Sysnative" : "System32", "OpenSSH", name);
        return exists(system) ? system : null;
    }

    /// <summary>None was found: what to do about it.</summary>
    public static string NotFound => NotFoundOn(OperatingSystem.IsWindows());

    internal static string NotFoundOn(bool windows)
        => Environment.GetEnvironmentVariable(Variable)?.Trim() is { Length: > 0 } named
            ? $"The ssh program named by {Variable} ('{named}') does not exist."
            : windows
            ? "This computer has no ssh program. In Windows Settings open System ▸ Optional features, add “OpenSSH Client”, and try again."
            : "This computer has no ssh program. Install your system's OpenSSH client and try again.";
}
