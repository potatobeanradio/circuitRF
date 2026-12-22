// brief-em3d-145 R-em3d145-1 — what circuitRF asks of a Linux system that is not this one, written once. The Linux subsystem on
// Windows answers it through wsl.exe and a file share (Em3d/Wsl/WslSession); a remote host answers it through ssh (SshSession).
// Discovery, the MPI launcher search and the streamed copies are written against this, so they walk both the same way.

using System.Diagnostics;
using System.Text;
using CircuitRF.Design.Em3d.Wsl;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Remote;

/// <summary>What one short command returned. The streams are kept as bytes: only the caller knows what it asked for.</summary>
/// <param name="Failure">Set when the command never ran: the program that reaches the system could not start, did not answer in
/// time, or said it could not connect. A sentence.</param>
public record LinuxOutput(int ExitCode, byte[] Stdout, byte[] Stderr, string? Failure)
{
    /// <summary>A Linux program's output: UTF-8.</summary>
    public string Text => Encoding.UTF8.GetString(Stdout);

    /// <summary>Both streams, decoded as they were written.</summary>
    public string Message => (WslText.Decode(Stdout) + "\n" + WslText.Decode(Stderr)).Trim();

    public bool Ok => Failure is null && ExitCode == 0;
}

/// <summary>A command to start and read while it runs.</summary>
/// <param name="Marker">Its output starts after this line; what a login script printed before it is not the command's.
/// Null: it starts at once.</param>
public sealed record LinuxCommand(ProcessStartInfo Start, string? Marker);

/// <summary>One Linux system circuitRF can run things on.</summary>
public interface ILinuxSession
{
    /// <summary>How the user knows it: a distribution, a host.</summary>
    string Name { get; }

    /// <summary>"on lab-box", "in the Linux subsystem distribution 'Ubuntu'".</summary>
    string Where { get; }

    /// <summary>What tells it apart from every other system in a cache.</summary>
    string CacheKey { get; }

    /// <summary>Runs <paramref name="argv"/> and waits for it.</summary>
    LinuxOutput Exec(IReadOnlyList<string> argv, string? cwd = null, TimeSpan? timeout = null);

    /// <summary>A command the caller starts and streams itself.</summary>
    LinuxCommand Stream(IReadOnlyList<string> argv, string? cwd = null);

    /// <summary>The account's home folder, or null with the reason it cannot be read.</summary>
    string? Home(out string? why);

    PhysicalCoreReading Cores();

    /// <summary>The system's memory, or null when it cannot be read.</summary>
    long? MemoryBytes();

    /// <summary>Those of <paramref name="paths"/> that exist. Asked together, because each question may be a connection.</summary>
    IReadOnlySet<string> Existing(IReadOnlyList<string> paths);

    /// <summary>The folders directly inside each of <paramref name="paths"/>, in name order; none for one that is absent.</summary>
    IReadOnlyList<string> Directories(IReadOnlyList<string> paths);

    /// <summary>The text of each of <paramref name="paths"/> that can be read.</summary>
    IReadOnlyDictionary<string, string> ReadTexts(IReadOnlyList<string> paths);

    /// <summary>Writes one small file, replacing it. The reason it could not be written, or null.</summary>
    string? WriteText(string path, string text);

    /// <summary>The full path of <paramref name="command"/> as a login shell finds it, or null.</summary>
    string? OnLoginPath(string command);

    /// <summary>An environment variable a login shell has, where this kind of system is asked for one; else null.</summary>
    string? LoginVariable(string name) => null;

    /// <summary>Removes a folder circuitRF made.</summary>
    LinuxOutput RemoveTree(string path);

    bool Exists(string path) => Existing([path]).Count > 0;

    string? ReadText(string path) => ReadTexts([path]).GetValueOrDefault(path);
}
