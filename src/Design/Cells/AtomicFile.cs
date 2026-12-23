using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Cells;

/// <summary>
/// Crash-safe text file write: serialize to a sibling temp file, then atomically rename over the
/// target. A crash mid-write leaves the previous file intact. Temp lives in the SAME directory as
/// the target so the rename stays on one volume (atomic) and lands in the right place.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        var tmp = TempFor(path);
        try
        {
            File.WriteAllText(tmp, contents);
            MoveOver(tmp, path);
        }
        catch
        {
            // Don't leave an orphaned temp file behind if the write or rename failed (e.g. a
            // read-only / unwritable target directory). Best-effort cleanup, then rethrow so the
            // caller can surface the original error to the user.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore cleanup failure */ }
            throw;
        }
    }

    /// <summary>How many times a refused rename over an existing file is tried on Windows, and the first wait between tries
    /// (doubled each time: 50 + 100 + 200 + 400 ms, under a second in all).</summary>
    /// <summary>The same write for bytes that must land exactly as given — a file written back after a
    /// partial edit, where a text round trip could re-encode what was not changed (HZN-1).</summary>
    public static void WriteAllBytes(string path, byte[] contents)
    {
        var tmp = TempFor(path);
        try
        {
            File.WriteAllBytes(tmp, contents);
            MoveOver(tmp, path);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore cleanup failure */ }
            throw;
        }
    }

    /// <summary>A temp name of this write's own, beside <paramref name="path"/>. Two writers of one file at once (the PCell
    /// Designer's canvas and its Save generating the same cell) each move their own temp over it; a shared name let one
    /// move the other's away, its move then failed, and the part whose cell it was went missing from the layout.</summary>
    private static string TempFor(string path)
        => FixedTempNamesForTests.TryGetValue(Path.GetFullPath(path), out string? fixedName)
            ? fixedName
            : $"{path}.crf-tmp-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>A test's own files whose temp name it fixes in advance, so it can block that name and prove a write that
    /// cannot complete leaves the document whole. Keyed by full path; nothing else is affected, so writes elsewhere in a
    /// parallel run keep their own names.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> FixedTempNamesForTests
        = new(StringComparer.Ordinal);

    internal const int MoveAttempts = 5;
    private const int FirstRetryMs = 50;

    /// <summary>
    /// The rename that makes the write visible. On Windows, replacing a file that another process holds open without
    /// delete sharing is refused with "Access to the path is denied". An antivirus scanner, the search indexer or a network
    /// share's client often holds a file for a moment after it is written, so the rename is tried again a few times before
    /// the error is reported. That error comes from File.Move with no path in it, so the one rethrown names the file.
    /// Elsewhere a rename needs permission on the folder only, and a refusal is not transient, so it is not retried.
    /// Also the rename a run uses to move a file it made into a workspace folder (the Palace mesh, a result's publish).
    /// </summary>
    internal static void MoveOver(string tmp, string path, bool overwrite = true)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tmp, path, overwrite);
                return;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException
                                      && e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException))
            {
                if (OperatingSystem.IsWindows() && attempt < MoveAttempts)
                {
                    Thread.Sleep(FirstRetryMs << (attempt - 1));
                    continue;
                }
                if (e is UnauthorizedAccessException && !e.Message.Contains(path, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException(Diagnostic.Create("file.access.denied", DiagnosticSeverity.Error,
                        "Access to the path '{path}' is denied.", ("path", path)).Render(), e);
                throw;
            }
        }
    }

    /// <summary>
    /// Renames or moves a folder the user named (a cell, a folder of the tree, a workspace). Windows refuses the rename while
    /// anything inside the folder is open, whichever program holds it, so two things are dealt with here: circuitRF's own
    /// working directory, which a file dialog leaves in the folder last browsed to, is moved out of it; and a hold another
    /// program lets go of in a moment (a cloud sync, a virus scanner) is waited out as <see cref="MoveOver"/> waits.
    /// </summary>
    public static void MoveDirectory(string from, string to)
    {
        if (OperatingSystem.IsWindows() && IsSameOrInside(Directory.GetCurrentDirectory(), from))
            Directory.SetCurrentDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home
                                          && !IsSameOrInside(home, from) ? home : Path.GetPathRoot(Path.GetFullPath(from))!);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException
                                      && e is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException)
                                      && OperatingSystem.IsWindows() && !Directory.Exists(to))
            {
                if (attempt < MoveAttempts)
                {
                    Thread.Sleep(FirstRetryMs << (attempt - 1));
                    continue;
                }
                throw new IOException(Diagnostic.Create("folder.move.in-use", DiagnosticSeverity.Error,
                    "Windows refused to move '{path}'. A file in it is probably open in another program, or still syncing. " +
                    "Close it, or wait for the sync, and try again.", ("path", from)).Render(), e);
            }
        }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies under it, as Windows compares names.</summary>
    internal static bool IsSameOrInside(string path, string folder)
    {
        static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar;
        return Full(path).StartsWith(Full(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <see cref="WriteAllText"/> for a file changed on the way through another operation (a rename repointing the
    /// documents that reference a cell). A rename needs permission on the folder and not on the file, so on macOS and
    /// Linux it would replace a read-only file that an in-place write refuses.
    /// </summary>
    public static void RewriteText(string path, string contents)
    {
        if (File.Exists(path) && new FileInfo(path).IsReadOnly)
            throw new UnauthorizedAccessException($"'{Path.GetFileName(path)}' is read-only.");
        WriteAllText(path, contents);
    }
}
