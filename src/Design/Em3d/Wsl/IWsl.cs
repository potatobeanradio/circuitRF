// brief-em3d-26 — the ONE door to the Windows Subsystem for Linux.
//
// Everything circuitRF asks of a Linux distribution on Windows goes through wsl.exe with an argument
// LIST, and through this interface — which is what lets every gate of the brief run on macOS and Linux
// against a fake (tests/Ui.Tests/Em3d/WslLocationTests.cs), and what lets a test read back every
// command that was issued (gate 4: no /mnt/ path; gate 6: the kill sequence). Nothing in the routine
// gate starts a real wsl.exe.
//
// Two directions of file access, and only these (R-em3d26-4):
//   * Linux → Windows: the \\wsl.localhost\<distro> prefix (WindowsPath), which is how the Windows side
//     reads and writes a distribution's own Linux filesystem — mesh and config in, CSVs out.
//   * Windows → Linux: `wslpath -u` inside the distribution (WslSession.ToLinux), never a hand-built
//     /mnt/<drive> string.

using System.Diagnostics;
using System.Text;

namespace CircuitRF.Design.Em3d.Wsl;

/// <summary>What one short wsl.exe call returned. <see cref="Stdout"/> is kept as BYTES: wsl.exe's own
/// output (a listing, an error) is UTF-16LE when redirected, while a Linux program's is UTF-8, and only
/// the caller knows which it asked for (<see cref="Remote.LinuxOutput.Text"/>, <see cref="Remote.LinuxOutput.Message"/>).</summary>
/// <param name="Failure">Set when wsl.exe could not be started or did not answer in time.</param>
public sealed record WslOutput(int ExitCode, byte[] Stdout, byte[] Stderr, string? Failure)
    : Remote.LinuxOutput(ExitCode, Stdout, Stderr, Failure);

/// <summary>
/// wsl.exe, and the \\wsl.localhost\ share. The real implementation is <see cref="WslExe"/>; a test
/// supplies a fake that records the argument lists and maps the share onto a local directory.
/// </summary>
public interface IWsl
{
    /// <summary>Whether wsl.exe exists on this computer — false where the Windows feature was never
    /// enabled (and on every other operating system).</summary>
    bool Available { get; }

    /// <summary>Whether this user has a Linux distribution, known without starting wsl.exe; null when it is not known.
    /// Where there is none, wsl.exe is Windows' own offer to install the subsystem, and starting it shows that offer.</summary>
    bool? HasDistribution => null;

    /// <summary>Whether the subsystem itself is installed, as far as can be told without starting wsl.exe.</summary>
    bool IsInstalled => Available;

    /// <summary>Runs wsl.exe with <paramref name="arguments"/> and waits for it.</summary>
    WslOutput Run(IReadOnlyList<string> arguments, TimeSpan timeout);

    /// <summary>A wsl.exe the caller starts and streams itself — a Palace run, an install step.</summary>
    ProcessStartInfo StartInfo(IReadOnlyList<string> arguments);

    /// <summary>The Windows path of <paramref name="linuxPath"/> inside <paramref name="distribution"/>:
    /// the <c>\\wsl.localhost\&lt;distro&gt;</c> share.</summary>
    string WindowsPath(string distribution, string linuxPath);
}

/// <summary>The real wsl.exe (Windows only).</summary>
public sealed class WslExe : IWsl
{
    /// <summary>The share every distribution's filesystem is reached through (Windows 11, and WSL from the
    /// Store on Windows 10). The older <c>\\wsl$</c> spelling names the same share.</summary>
    public const string SharePrefix = @"\\wsl.localhost\";

    private static string Exe => Named ?? (Login && File.Exists(Installed) ? Installed : System32);

    /// <summary>Names the program to run in place of wsl.exe. On a computer without Windows, its Linux paths are that computer's own.</summary>
    public const string Variable = "CIRCUITRF_WSL";

    private static string? Named => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } n ? n : null;

    /// <summary>Set where this process was started through a login from another computer, or by one that was.</summary>
    internal static bool InLogin { get; set; }

    private static bool Login => InLogin || Environment.GetEnvironmentVariable(Remote.RemoteSettings.Hosted) is { Length: > 0 };

    // Outside a desktop session, as in an SSH login, the one in System32 may not reach an installed WSL; the installed program itself does.
    private static string Installed => Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") is { Length: > 0 } p ? p
        : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");

    /// <summary>Whether this computer can have a Linux subsystem at all.</summary>
    internal static bool Possible => OperatingSystem.IsWindows() || Named is not null;

    // wsl.exe exists only in the 64-bit System32. A 32-bit process (the x86 build) asking for System32 is
    // redirected to SysWOW64, which has none, so the subsystem read as "not enabled" on a computer where it
    // is; Sysnative is the alias such a process reaches the real System32 through.
    private static string System32 => Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "wsl.exe")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

    public bool Available => Possible && File.Exists(Exe);

    public bool IsInstalled => Available && (Named is not null || File.Exists(Installed) || HasDistribution == true);

    // Each distribution a user registers is a key here, named by a GUID; Windows itself lists them from it.
    private const string Registered = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

    public bool? HasDistribution
    {
        get
        {
            if (Named is not null || !OperatingSystem.IsWindows()) return null;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Registered);
                return key?.GetSubKeyNames().Any(n => Guid.TryParse(n, out _)) == true;
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
        }
    }

    public ProcessStartInfo StartInfo(IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            RedirectStandardInput  = true,
            UseShellExecute        = false,
            CreateNoWindow         = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding  = Encoding.UTF8,
        };
        foreach (string a in arguments) psi.ArgumentList.Add(a);
        // WSL_UTF8=1 switches wsl.exe's OWN messages to UTF-8. Removed so they are always the UTF-16LE the
        // decoder expects: a setting in the user's environment must not change what a parser reads.
        psi.Environment.Remove("WSL_UTF8");
        return psi;
    }

    public WslOutput Run(IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        try
        {
            var psi = StartInfo(arguments);
            using var p = Process.Start(psi);
            if (p is null) return new(-1, [], [], "wsl.exe could not be started");
            p.StandardInput.Close();
            var o = new MemoryStream();
            var e = new MemoryStream();
            var copyOut = p.StandardOutput.BaseStream.CopyToAsync(o);
            var copyErr = p.StandardError.BaseStream.CopyToAsync(e);
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return new(-1, [], [], $"wsl.exe did not answer within {timeout.TotalSeconds:0} s");
            }
            p.WaitForExit();
            Task.WaitAll(copyOut, copyErr);
            return new(p.ExitCode, o.ToArray(), e.ToArray(), null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(-1, [], [], $"wsl.exe could not be started ({ex.Message})");
        }
    }

    public string WindowsPath(string distribution, string linuxPath)
        => OperatingSystem.IsWindows() ? WslPaths.ToWindows(distribution, linuxPath) : linuxPath;
}

/// <summary>How wsl.exe's own output is decoded.</summary>
public static class WslText
{
    /// <summary>
    /// <b>R-em3d26-1a — wsl.exe writes UTF-16LE when its output is redirected</b>, whatever the console
    /// code page. Read as UTF-8, <c>Ubuntu</c> arrives as <c>U\0b\0u\0n\0t\0u\0</c> and a parser looking
    /// for a name finds none, silently. So the listing is decoded as UTF-16LE explicitly
    /// (<see cref="DecodeUtf16"/>). <see cref="Decode"/> is for output that may be either — an error from
    /// wsl.exe, or a Linux program's UTF-8 relayed through it — and decides by the NUL bytes.
    /// </summary>
    public static string DecodeUtf16(byte[] bytes)
    {
        int skip = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? 2 : 0;
        return Encoding.Unicode.GetString(bytes, skip, bytes.Length - skip).Replace("\0", "");
    }

    /// <summary>UTF-16LE when a quarter or more of the odd-position bytes are NUL (ASCII text in UTF-16LE),
    /// else UTF-8.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return DecodeUtf16(bytes);
        int odd = 0, nul = 0;
        for (int i = 1; i < bytes.Length; i += 2) { odd++; if (bytes[i] == 0) nul++; }
        return odd > 0 && nul * 4 >= odd ? DecodeUtf16(bytes) : Encoding.UTF8.GetString(bytes);
    }
}
