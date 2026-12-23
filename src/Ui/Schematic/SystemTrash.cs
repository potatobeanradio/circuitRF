using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CircuitRF.Ui.Schematic;

/// <summary>
/// Moves a file or directory to the OS Trash/Recycle Bin. Cross-platform helper; never
/// hard-deletes — if the OS path fails, returns false so the caller can report the error.
/// </summary>
public static class SystemTrash
{
    /// <summary>
    /// Moves <paramref name="path"/> (file or directory) to the OS Trash/Recycle Bin.
    /// Returns true on success. On failure, returns false and sets <paramref name="error"/>
    /// to a human-readable message. Never hard-deletes: failure leaves the original untouched.
    /// </summary>
    public static bool TryMoveToTrash(string path, out string? error)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return MoveToTrashMacOS(path, out error);

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return MoveToTrashWindows(path, out error);

            return MoveToTrashLinux(path, out error);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Moves every one of <paramref name="paths"/> in one operation, so the system asks and sounds once for all of them. Returns why each
    /// path still there was not moved; empty when all went. Where the one operation fails, what it left is tried by itself, which
    /// says what is wrong with it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> MoveToTrash(IReadOnlyList<string> paths)
    {
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths.Count > 1)
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) FinderDelete(paths, out _);
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) MoveToTrashWindows(string.Join('\0', paths), out _);
                else GioTrash(paths, out _);
            }
            catch (Exception) { /* each is tried by itself below */ }
        foreach (string path in paths)
            if ((File.Exists(path) || Directory.Exists(path)) && !TryMoveToTrash(path, out var error)) failed[path] = error ?? "The Trash refused it.";
        return failed;
    }

    // ── macOS: osascript → Finder's "delete" (moves to Trash, works for files and dirs) ──

    private static bool MoveToTrashMacOS(string path, out string? error) => FinderDelete([path], out error);

    /// <summary>One Finder command over every path: a command per path plays the Trash sound for each.</summary>
    internal static string FinderScript(IReadOnlyList<string> paths)
        // each path escaped for an AppleScript string: backslash then double-quote
        => $"tell application \"Finder\" to delete {{{string.Join(", ", paths.Select(p => $"POSIX file \"{p.Replace("\\", "\\\\").Replace("\"", "\\\"")}\""))}}}";

    private static bool FinderDelete(IReadOnlyList<string> paths, out string? error)
    {
        var script = FinderScript(paths);

        var psi = new ProcessStartInfo("osascript", new[] { "-e", script })
        {
            UseShellExecute       = false,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) { error = "Failed to start osascript."; return false; }

        // Read stderr before WaitForExit to avoid deadlock on full pipe buffer.
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode == 0) { error = null; return true; }
        error = string.IsNullOrWhiteSpace(stderr)
            ? $"osascript exited with code {proc.ExitCode}."
            : stderr.Trim();
        return false;
    }

    // ── Windows: Shell32 SHFileOperation with FOF_ALLOWUNDO → Recycle Bin ───────────────
    // Guard: only reached when RuntimeInformation.IsOSPlatform(OSPlatform.Windows) is true.
    // DllImport compiles cross-platform; the method is never called on non-Windows.

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public int    wFunc;
        public string pFrom;
        public string? pTo;
        public short  fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const int FoDelete      = 0x0003;
    private const int FofAllowUndo  = 0x0040; // send to Recycle Bin
    private const int FofNoConfirm  = 0x0010; // no "Are you sure?" dialog
    private const int FofSilent     = 0x0004; // no progress dialog

    private static bool MoveToTrashWindows(string path, out string? error)
    {
        // SHFileOperation requires the path to be double-null-terminated.
        var fileOp = new ShFileOpStruct
        {
            wFunc  = FoDelete,
            pFrom  = path + "\0\0",
            fFlags = (short)(FofAllowUndo | FofNoConfirm | FofSilent),
        };
        int result = SHFileOperation(ref fileOp);

        // The document was closed a moment ago, and a sync client commonly holds a file it has just seen change: access
        // denied is usually over in a moment. Bounded and short, because this runs on the UI thread.
        for (int attempt = 0; result == WindowsAccessDenied && attempt < WindowsRetries; attempt++)
        {
            Thread.Sleep(WindowsRetryDelayMs);
            fileOp.fAnyOperationsAborted = false;
            result = SHFileOperation(ref fileOp);
        }

        if (result == 0 && !fileOp.fAnyOperationsAborted)
        {
            error = null;
            return true;
        }
        error = fileOp.fAnyOperationsAborted ? "Operation was cancelled." : WindowsFailure(path, result);
        return false;
    }

    private const int WindowsAccessDenied = 0x78;
    private const int WindowsRetries = 5;
    private const int WindowsRetryDelayMs = 300;

    /// <summary>What a failed Recycle Bin move says: the code alone gives the reader nothing to act on.</summary>
    public static string WindowsFailure(string path, int code) => code == WindowsAccessDenied
        ? $"Windows denied access to '{path}', so it is still there. Another program has it or something in it open, or a " +
          $"cloud sync client is holding it: close that program or pause the sync, and try again. (SHFileOperation code {code}.)"
        : $"SHFileOperation failed with code {code}.";

    // ── Linux: gio trash (GNOME VFS; KDE / other DEs may need trash-put / kioclient) ────
    // NOTE: if gio is absent (not a GNOME system), this returns false with a clear message.
    // trash-put (trash-cli) and kioclient (KDE) are not attempted — follow-up work if needed.

    private static bool MoveToTrashLinux(string path, out string? error) => GioTrash([path], out error);

    private static bool GioTrash(IReadOnlyList<string> paths, out string? error)
    {
        var psi = new ProcessStartInfo("gio", ["trash", .. paths])
        {
            UseShellExecute       = false,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            error = "Failed to start 'gio'. On Linux, 'gio' (GNOME) is required for Trash support. " +
                    "Other desktop environments may need 'trash-put' (trash-cli) or 'kioclient' (KDE).";
            return false;
        }

        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode == 0) { error = null; return true; }
        error = string.IsNullOrWhiteSpace(stderr)
            ? $"gio trash exited with code {proc.ExitCode}. " +
              "'gio' may not be installed or the filesystem may not support Trash."
            : stderr.Trim();
        return false;
    }
}
