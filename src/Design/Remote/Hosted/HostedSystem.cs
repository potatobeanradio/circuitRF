// What the host's commands ask of the system they run on: memory, processes, locks, and a program that outlives the login.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using CircuitRF.Design.Em3d;

namespace CircuitRF.Design.Remote.Hosted;

internal static class HostedSystem
{
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>A path as it is written between the two computers.</summary>
    public static string Slashed(string path) => path.Replace('\\', '/');

    public static string Home => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h && !OperatingSystem.IsWindows() ? h
                                 : Slashed(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>This circuitRF, as another program would start it.</summary>
    public static string Self => Slashed(Environment.GetEnvironmentVariable("CIRCUITRF_HOST_APP") is { Length: > 0 } named ? named : Environment.ProcessPath!);

    // ── memory, in KB ────────────────────────────────────────────────────────────────────────

    public static (long Total, long Available) Memory()
    {
        if (!OperatingSystem.IsWindows()) return (MachineMemory.PhysicalBytes / 1024, MachineMemory.PhysicalBytes / 1024);
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)(m.TotalPhys / 1024), (long)(m.AvailPhys / 1024)) : (0, 0);
    }

    /// <summary>What <paramref name="root"/> and everything it started hold now.</summary>
    public static long UsedKb(Process root)
    {
        if (!OperatingSystem.IsWindows()) return (ProcessTreeMemory.Sampler(root.Id)()?.ResidentBytes ?? 0) / 1024;
        var parents = Parents();
        var mine = new HashSet<int> { root.Id };
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (id, parent) in parents) if (mine.Contains(parent) && mine.Add(id)) more = true;
        }
        long sum = 0;
        foreach (int id in mine)
            try { using var p = Process.GetProcessById(id); sum += p.WorkingSet64; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { }
        return sum / 1024;
    }

    private static List<(int Id, int Parent)> Parents()
    {
        var all = new List<(int, int)>();
        nint snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == -1) return all;
        try
        {
            var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) all.Add(((int)e.Id, (int)e.Parent));
        }
        finally { CloseHandle(snap); }
        return all;
    }

    public static void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException) { }
    }

    /// <summary>Stops a process of an earlier command, if that number still is the process it was.</summary>
    public static void Stop(string file)
    {
        if (HostedFiles.Read(file).Split(' ') is not [var id, var started] || !int.TryParse(id, out int pid)) return;
        try { using var p = Process.GetProcessById(pid); if (Stamp(p) == started) Stop(p); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { }
    }

    public static string Named(Process p) => $"{p.Id} {Stamp(p)}";
    private static string Stamp(Process p) => new DateTimeOffset(p.StartTime.ToUniversalTime()).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>This start of the machine.</summary>
    public static string Boot()
    {
        if (!OperatingSystem.IsWindows()) return "-";
        try
        {
            return Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", "BootId", null)?.ToString() ?? "-";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return "-"; }
    }

    /// <summary>The computer does not go to sleep while this thread runs a job.</summary>
    public static void StayAwake(bool on) { if (OperatingSystem.IsWindows()) SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); }

    // ── a program that outlives the login ────────────────────────────────────────────────────

    /// <summary>
    /// Starts this circuitRF on <paramref name="argv"/> so that it goes on when the connection ends. The SSH server of Windows ends everything in
    /// the login's job object with the login: the program leaves that job, or where the job does not let it, the system starts it instead.
    /// </summary>
    /// <returns>Why it could not be started; null when it was.</returns>
    public static string? Detach(IReadOnlyList<string> argv)
    {
        string word = new HostedCall("", "", argv).Pack();
        if (!OperatingSystem.IsWindows())
        {
            // The streams are turned away, or they would hold the connection open.
            using var p = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "\"$1\" remote hosted \"$2\" </dev/null >/dev/null 2>&1 &", "sh", Self, word]) { UseShellExecute = false });
            p!.WaitForExit();
            return null;
        }
        string line = $"\"{Self.Replace('/', '\\')}\" remote {HostedCall.Noun} {word}";
        return BreakAway(line) ? null : BySystem(line);
    }

    [SupportedOSPlatform("windows")]
    private static bool BreakAway(string line)
    {
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        const uint BreakawayFromJob = 0x01000000, NewGroup = 0x200, Detached = 0x8, NoWindow = 0x08000000;
        _ = NoWindow;
        if (!CreateProcessW(null, new StringBuilder(line), 0, 0, false, BreakawayFromJob | NewGroup | Detached, 0, null, ref start, out var made)) return false;
        CloseHandle(made.Thread);
        CloseHandle(made.Process);
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static string? BySystem(string line)
    {
        string script = "$r=Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{CommandLine='" + line.Replace("'", "''") + "'};exit $r.ReturnValue";
        using var p = Process.Start(new ProcessStartInfo("powershell", ["-NoProfile", "-NonInteractive", "-InputFormat", "None", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
        })!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        string said = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? null : $"Windows did not start a program that outlives the login (code {p.ExitCode}). {said.Split('\n')[0].Trim()}".Trim();
    }

#pragma warning disable SYSLIB1054   // DllImport, as Em3dMemory.cs says why
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short Show, Reserved2;
        public nint Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32", SetLastError = true)] private static extern nint CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32", SetLastError = true)] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? application, StringBuilder line, nint processSecurity, nint threadSecurity, bool inherit, uint flags,
                                              nint environment, string? folder, ref StartupInfo start, out ProcessInfo made);
#pragma warning restore SYSLIB1054
}

/// <summary>Small files read and written by several processes at once, and the locks that say one is alive.</summary>
internal static class HostedFiles
{
    private static T Again<T>(Func<T> act)
    {
        for (int i = 0; ; i++)
            try { return act(); }
            // Windows refuses to replace a file in the moment another process reads it.
            catch (Exception e) when (i < 40 && e is IOException or UnauthorizedAccessException && e is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(25); }
    }

    /// <summary>The whole file at once, so a reader never sees half of it.</summary>
    public static void Put(string path, string text) => Again(() =>
    {
        string part = $"{path}.tmp{Environment.ProcessId}";
        File.WriteAllText(part, text + "\n");
        File.Move(part, path, overwrite: true);
        return 0;
    });

    public static string Read(string path)
    {
        try { return Again(() => { using var r = new StreamReader(Open(path)); return r.ReadToEnd().Trim(); }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static void Append(string path, string text) => Again(() =>
    {
        using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        f.Write(Encoding.UTF8.GetBytes(text));
        return 0;
    });

    /// <summary>Holds <paramref name="path"/> until it is disposed or the process ends; null when another does.</summary>
    public static FileStream? Hold(string path)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static bool Held(string path)
    {
        if (!File.Exists(path)) return false;
        using var mine = Hold(path);
        return mine is null;
    }

    public static bool Remove(string path)
    {
        for (int i = 0; i < 20; i++)
            try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); else File.Delete(path); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        return false;
    }
}
