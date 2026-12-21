using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CircuitRF.Design.Em3d;

/// <summary>
/// brief VCK-1 R-vck1-1 — the Verilog-A compiler a VACASK would use, and what it answered. VACASK's packages carry one beside
/// <c>vacask</c> (<c>openvaf-r</c>); a copy without it runs every netlist except circuitRF's own Verilog-A devices (brief VCK-2),
/// which VACASK compiles from their <c>.va</c> source.
/// </summary>
/// <param name="Path">The compiler's path, as the program's own <c>-dp</c> names it.</param>
/// <param name="Version">What <c>openvaf-r --version</c> printed (<c>OpenVAF-Reloaded osdi_0.5_20260820-7-gde9c640b</c>), or null when it
/// did not answer — a compiler that is there and does not run is not one a run can use.</param>
public sealed record VacaskCompiler(string Path, string? Version)
{
    /// <summary>Whether the compiler ran and said what it is.</summary>
    public bool Runs => Version is not null;

    /// <summary><c>-dp</c> prints <c>OpenVAF-Reloaded compiler: /path/openvaf-r</c>, or <c>OpenVAF-Reloaded compiler not found.</c>.</summary>
    private static readonly Regex Named = new(@"^OpenVAF-Reloaded compiler:\s*(.+?)\s*$", RegexOptions.Multiline);

    /// <summary>The compiler <c>-dp</c>'s <paramref name="dumpPaths"/> output names, asked once what it is; null when it names none or the
    /// file is not there. <paramref name="ask"/> runs a program and returns its output (null: could not be started).</summary>
    internal static VacaskCompiler? From(string dumpPaths, Func<string, string?> ask)
    {
        var m = Named.Match(dumpPaths.Replace("\r", ""));
        if (!m.Success) return null;
        string path = m.Groups[1].Value;
        if (!File.Exists(path)) return null;
        string? said = ask(path)?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return new VacaskCompiler(path, said);
    }
}

/// <summary>
/// brief VCK-1 R-vck1-1 — the C-library floor of a Linux program: the newest <c>GLIBC_x.y</c> its dynamic symbols name, against the
/// glibc this computer runs. Read BEFORE the program is started, as the EM kernel's floor is (issue 94: a 2.43 kernel on a 2.39
/// computer), because the loader's own answer — <c>version `GLIBC_2.39' not found</c> — names one symbol's version, not what the
/// program needs, and a user cannot act on it. circuitRF reads what the program needs and says it.
/// </summary>
public static class LinuxLibc
{
    private static readonly byte[] Marker = "GLIBC_"u8.ToArray();

    /// <summary>The newest glibc version <paramref name="program"/> needs, or null when it names none (not an ELF, or a static one).</summary>
    public static Version? Needed(string program)
    {
        try
        {
            using var f = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            // The names are NUL-terminated ASCII in .dynstr; an ELF's first four bytes say whether this is one at all.
            Span<byte> magic = stackalloc byte[4];
            if (f.Read(magic) < 4 || magic[0] != 0x7F || magic[1] != (byte)'E' || magic[2] != (byte)'L' || magic[3] != (byte)'F') return null;
            f.Position = 0;
            Version? best = null;
            const int chunk = 1 << 20, overlap = 24;
            var buffer = new byte[chunk + overlap];
            int keep = 0;
            while (true)
            {
                int read = f.Read(buffer, keep, chunk);
                if (read <= 0) break;
                int total = keep + read;
                var span = buffer.AsSpan(0, total);
                for (int at = 0; (at = IndexOf(span, at)) >= 0; at += Marker.Length)
                    if (ReadVersion(span[(at + Marker.Length)..]) is { } v && (best is null || v > best)) best = v;
                // a name may straddle two reads: its last bytes head the next one (counted twice, which is harmless)
                keep = Math.Min(overlap, total);
                Array.Copy(buffer, total - keep, buffer, 0, keep);
            }
            return best;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        static int IndexOf(ReadOnlySpan<byte> span, int from)
        {
            int i = span[from..].IndexOf(Marker);
            return i < 0 ? -1 : from + i;
        }
    }

    /// <summary><c>2.39</c> or <c>2.2.5</c>, up to the first byte that is neither a digit nor a dot; a name like <c>GLIBC_PRIVATE</c> is none.</summary>
    private static Version? ReadVersion(ReadOnlySpan<byte> tail)
    {
        int n = 0;
        while (n < tail.Length && n < 12 && (tail[n] is >= (byte)'0' and <= (byte)'9' || tail[n] == (byte)'.')) n++;
        string text = System.Text.Encoding.ASCII.GetString(tail[..n]).TrimEnd('.');
        return text.Contains('.') && Version.TryParse(text, out var v) ? v : null;
    }

    [DllImport("libc.so.6", EntryPoint = "gnu_get_libc_version")]
    private static extern nint GnuGetLibcVersion();

    /// <summary>The glibc this computer runs, or null when it is not glibc (musl) or not Linux.</summary>
    public static Version? Installed()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try { return Version.TryParse(Marshal.PtrToStringAnsi(GnuGetLibcVersion()), out var v) ? v : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
    }

    /// <summary>The refusal for a program whose floor is above this computer's glibc, or null when it is not.</summary>
    /// <param name="installed">Injected for the test; null reads <see cref="Installed"/>.</param>
    public static string? Refusal(string program, Version? installed = null)
    {
        if (Needed(program) is not { } needed) return null;
        installed ??= Installed();
        if (installed is null || installed >= needed) return null;
        return $"it needs glibc {Dotted(needed)} or newer, and this computer has {Dotted(installed)}";
    }

    private static string Dotted(Version v) => v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}
