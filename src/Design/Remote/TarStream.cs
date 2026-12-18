// Lifted from the Linux subsystem's Palace runner (brief-em3d-145 R-em3d145-1): a tree of files brought out of another Linux system
// as one tar stream, unpacked as it arrives and checked against a list of what was there.

using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using CircuitRF.Design.Em3d.Wsl;
using CircuitRF.Engine;

namespace CircuitRF.Design.Remote;

internal static class TarStream
{
    /// <summary>Whether <paramref name="relative"/> lies under one of <paramref name="directories"/>.</summary>
    public static bool UnderAny(string relative, IReadOnlyList<string> directories)
        => directories.Any(d => relative.StartsWith(d.TrimEnd('/') + "/", StringComparison.Ordinal));

    /// <summary>The first file of <paramref name="manifest"/> that is not in <paramref name="to"/> at its own size, in a
    /// phrase; null when every one is.</summary>
    public static string? Mismatch(string to, IReadOnlyList<(string Relative, long Length)> manifest)
    {
        foreach (var (rel, length) in manifest)
        {
            var f = new FileInfo(Path.Combine(to, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!f.Exists) return $"{rel} did not arrive";
            if (f.Length != length) return $"{rel} arrived as {f.Length:N0} bytes of {length:N0}";
        }
        return null;
    }

    /// <summary>
    /// What <paramref name="command"/>, a <c>tar -cf -</c>, writes on its standard output, unpacked into <paramref name="to"/>.
    /// Null when tar exited 0 having sent a well-formed archive; otherwise why not. An entry that is neither one of
    /// <paramref name="expected"/> nor under one of them is refused rather than written.
    /// </summary>
    public static string? Receive(LinuxCommand command, string to, IReadOnlyList<string> expected, CopyProgress progress, CancellationToken ct,
                                  Action<Stream>? input = null)
    {
        var psi = command.Start;
        var names = expected.Select(d => d.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        Process? p;
        try { p = Process.Start(psi); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return e.Message; }
        if (p is null) return $"{Path.GetFileName(psi.FileName)} did not start";
        using (p)
        {
            void Kill()
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
            if (psi.RedirectStandardInput)
                try { input?.Invoke(p.StandardInput.BaseStream); p.StandardInput.Close(); }
                catch (IOException) { }      // it has ended; its exit says why
            // As bytes: wsl.exe's own messages are UTF-16LE and tar's are UTF-8 relayed through it (WslText.Decode decides).
            var errBytes = new MemoryStream();
            var stderr = psi.RedirectStandardError ? p.StandardError.BaseStream.CopyToAsync(errBytes) : Task.CompletedTask;
            using var stop = ct.Register(Kill);
            string root = Path.GetFullPath(to).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            try
            {
                if (!RemoteCommand.Skip(p.StandardOutput.BaseStream, command.Marker)) throw new InvalidDataException("nothing arrived");
                using var reader = new TarReader(new CountingStream(p.StandardOutput.BaseStream, progress.Add), leaveOpen: true);
                while (reader.GetNextEntry() is { } entry)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = entry.Name.Replace('\\', '/');
                    if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                    string dest = Path.GetFullPath(Path.Combine(to, name.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar)));
                    bool inside = names.Contains(name.TrimEnd('/')) || UnderAny(name, expected);
                    if (!inside || !dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        Kill();
                        return $"the stream held '{entry.Name}', which was not asked for";
                    }
                    switch (entry.EntryType)
                    {
                        case TarEntryType.Directory:
                            Directory.CreateDirectory(dest);
                            break;
                        case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                            entry.ExtractToFile(dest, overwrite: true);
                            break;
                        // A link or a device: Palace writes neither, and the manifest check finds anything that should have been a file.
                    }
                }
                // The reader stops at the end-of-archive marker, but tar pads its output to a whole record (10 KB by default)
                // and a Windows pipe holds about 4 KB: left unread, that padding blocks wsl.exe on its write and it never exits.
                p.StandardOutput.BaseStream.CopyTo(Stream.Null);
            }
            catch (OperationCanceledException) { Kill(); throw; }
            catch (Exception e) when (e is InvalidDataException or IOException or FormatException or ArgumentException
                                          or UnauthorizedAccessException)
            {
                if (ct.IsCancellationRequested) { Kill(); ct.ThrowIfCancellationRequested(); }
                // A tar (or wsl.exe) that failed is a better reason than what the reader made of its truncated output.
                if (p.WaitForExit(TimeSpan.FromSeconds(2)) && p.ExitCode != 0) return Exited();
                Kill();
                return e.Message;
            }
            p.WaitForExit();
            ct.ThrowIfCancellationRequested();
            return p.ExitCode != 0 ? Exited() : null;

            string Exited()
            {
                bool read;
                try { read = stderr.Wait(TimeSpan.FromSeconds(5)); }
                catch (AggregateException) { read = false; }
                string said = read ? WslText.Decode(errBytes.ToArray()).Trim() : "";
                return $"tar exited {p.ExitCode}" + (said.Length > 0 ? $": {said.Split('\n')[^1].Trim()}" : "");
            }
        }
    }

    /// <summary>A field copy that did not finish leaves nothing behind: a partial folder would read as a run's fields.</summary>
    public static void Remove(string to, IReadOnlyList<string> dirs)
    {
        foreach (string d in dirs)
            try
            {
                string path = Path.Combine(to, d.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A copy's bytes, on its stage in whole MB, never past the stage's own total.</summary>
internal sealed class CopyProgress(RunControl? control, long totalBytes)
{
    private long _bytes, _mb;

    public long TotalMb { get; } = Math.Max(1, (totalBytes + (1L << 20) - 1) >> 20);

    public void Restart() => (_bytes, _mb) = (0, 0);

    /// <summary>The stage at its total: the last part-MB, which whole-MB counting never reaches by itself.</summary>
    public void Finish() => Add(Math.Max(0, (TotalMb << 20) - _bytes));

    public void Add(long bytes)
    {
        _bytes += bytes;
        long mb = Math.Min(TotalMb, _bytes >> 20);
        if (mb <= _mb) return;
        control?.TickStage(mb - _mb);
        _mb = mb;
    }
}

/// <summary>A read-only stream that reports each read's byte count.</summary>
internal sealed class CountingStream(Stream inner, Action<long> read) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>What a failed read of <c>inner</c> is thrown as instead; null: as itself.</summary>
    public Func<IOException, Exception>? Failed { get; init; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try { return Counted(inner.Read(buffer)); }
        catch (IOException e) when (Failed is not null) { throw Failed(e); }
    }

    private int Counted(int n)
    {
        if (n > 0) read(n);
        return n;
    }
}
