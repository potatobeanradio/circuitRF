using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CircuitRF.Ui;

/// <summary>
/// Gives a command typed in a Windows console its output. The installed executable is a GUI-subsystem program, so Windows
/// starts it attached to no console and drops the console handles <c>circuitRF.com</c> passes it: every verb ran and printed
/// nothing, <c>--version</c> included. Pipes and files need none of this and are left alone, so an
/// MCP client, a script or CI sees the same bytes as before. Does nothing off Windows.
///
/// <para>It lives here and not only in the launcher because an update replaces the application and never the launcher: an
/// installed <c>circuitRF.com</c> is fixed by the application it starts.</para>
/// </summary>
internal static class WindowsConsole
{
    public static void AttachForCommandLine()
    {
        if (!OperatingSystem.IsWindows()) return;
        // A console handle reaches a program of this kind as none at all; a pipe, a file and NUL arrive as themselves.
        bool input = Missing(StdInput), output = Missing(StdOutput), error = Missing(StdError);
        if ((!input && !output && !error) || !Attach()) return;

        if (input) Reopen(StdInput, "CONIN$");
        if (output && Reopen(StdOutput, "CONOUT$") is { } o) Console.SetOut(o);
        if (error  && Reopen(StdError,  "CONOUT$") is { } e) Console.SetError(e);
    }

    /// <summary>The console of whoever started this process: <c>circuitRF.com</c> or the shell; or, when <c>circuitRF.exe</c> was
    /// typed in a per-user install, the shell behind the launcher, which has no console of its own.</summary>
    private static bool Attach()
    {
        if (AttachConsole(ParentProcess)) return true;
        return ParentOf((uint)Environment.ProcessId) is { } launcher && ParentOf(launcher) is { } shell && AttachConsole(shell);
    }

    private static bool Missing(int which)
    {
        IntPtr h = GetStdHandle(which);
        return h == IntPtr.Zero || h == Invalid || GetFileType(h) == FileTypeUnknown;
    }

    private static TextWriter? Reopen(int which, string device)
    {
        IntPtr h = CreateFileW(device, GenericRead | GenericWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h == IntPtr.Zero || h == Invalid || !SetStdHandle(which, h)) return null;
        return which == StdInput ? null : TextWriter.Synchronized(new ConsoleWriter(h));
    }

    /// <summary>Unicode to the console whatever its code page. Through the code page a bullet becomes a bell character, and setting
    /// the page to UTF-8 instead would leave the user's shell changed after the command.</summary>
    private sealed class ConsoleWriter(IntPtr handle) : TextWriter
    {
        public override Encoding Encoding => Encoding.Unicode;
        public override void Write(char value) => Write(value.ToString());
        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
        public override void WriteLine(string? value) => Write(value + NewLine);

        public override void Write(string? value)
        {
            for (int at = 0; value is not null && at < value.Length;)
            {
                string part = value.Substring(at, Math.Min(8192, value.Length - at));
                if (!WriteConsoleW(handle, part, (uint)part.Length, out uint written, IntPtr.Zero) || written == 0) return;
                at += (int)written;
            }
        }
    }

    private static uint? ParentOf(uint process)
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == Invalid) return null;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                if (entry.ProcessId == process) return entry.ParentProcessId;
            return null;
        }
        finally { CloseHandle(snapshot); }
    }

    private const int StdInput = -10, StdOutput = -11, StdError = -12;
    private const uint ParentProcess = 0xFFFFFFFF, FileTypeUnknown = 0, SnapProcess = 2;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, ShareReadWrite = 3, OpenExisting = 3;
    private static readonly IntPtr Invalid = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int which, IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WriteConsoleW(IntPtr handle, string text, uint count, out uint written, IntPtr reserved);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
}
