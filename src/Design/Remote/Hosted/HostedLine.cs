// A host that runs Windows. It has no sh, so what the host scripts do there is done by its own circuitRF, under `remote hosted`: the same
// commands by the same names (HostedCommands), with the same answers. Everything above SshSession is told nothing of it.

using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace CircuitRF.Design.Remote.Hosted;

/// <summary>One command for the host's circuitRF.</summary>
/// <param name="Clear">Variables taken away first; a trailing <c>*</c> takes every one that begins so.</param>
public sealed record HostedCall(string Marker, string Cwd, IReadOnlyList<string> Argv, IReadOnlyDictionary<string, string>? Environment = null, IReadOnlyList<string>? Clear = null)
{
    public const string Noun = "hosted";

    /// <summary>One word of letters, digits and a few signs no shell reads: packed, because cmd takes no line over 8191 characters.</summary>
    public string Pack()
    {
        var to = new MemoryStream();
        using (var z = new DeflateStream(to, CompressionLevel.SmallestSize)) JsonSerializer.Serialize(z, this);
        return Convert.ToBase64String(to.ToArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static HostedCall? Unpack(string word)
    {
        try
        {
            string b = word.Replace('-', '+').Replace('_', '/');
            using var z = new DeflateStream(new MemoryStream(Convert.FromBase64String(b.PadRight((b.Length + 3) / 4 * 4, '='))), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<HostedCall>(z);
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or JsonException) { return null; }
    }

    /// <summary>
    /// The command a POSIX host would be given, as the one this host knows by name: a script by its file name, and a short one given in place
    /// by the name it was given as its <c>$0</c>. Any other program is started as it is.
    /// </summary>
    public static IReadOnlyList<string> Named(IReadOnlyList<string> argv) => argv.ToArray() switch
    {
        ["sh", "-c", _, var name, .. var rest] => [name, .. rest],
        ["sh", var script, .. var rest] when script.EndsWith(".sh", StringComparison.Ordinal) => [script[(script.LastIndexOf('/') + 1)..^3], .. rest],
        var program => program,
    };
}

internal static class HostedLine
{
    /// <summary>The hosts found to run Windows, by destination.</summary>
    private static readonly ConcurrentDictionary<string, bool> Windows = new(StringComparer.Ordinal);

    public static bool Is(RemoteHost host) => Windows.ContainsKey(host.Destination);
    public static void Found(RemoteHost host) => Windows[host.Destination] = true;
    internal static void Forget(RemoteHost host) => Windows.TryRemove(host.Destination, out _);

    /// <summary>What the host says when it has no circuitRF to do this.</summary>
    public const string NoApp = "circuitrf-not-installed";

    /// <summary>
    /// The line for the host's shell, cmd or PowerShell alike. PowerShell finds circuitRF and starts it on its own standard streams, so that no
    /// byte of a file passes through PowerShell.
    /// </summary>
    public static string For(string marker, string? cwd, IReadOnlyList<string> argv)
    {
        string word = new HostedCall(marker, cwd ?? "", HostedCall.Named(argv)).Pack();
        string script =
            "$f=$null;$c=@($env:CIRCUITRF_HOST_APP);" +
            // The .com first: it is the one made for a console, which waits for circuitRF and never shows a window.
            "foreach($n in 'circuitRF.com','circuitRF.exe'){$c+=\"$env:LOCALAPPDATA\\Programs\\circuitRF\\$n\",\"$env:ProgramFiles\\circuitRF\\$n\",(Get-Command $n -EA 0).Source}" +
            "foreach($d in $c){if($d -and (Test-Path -LiteralPath $d -PathType Leaf)){$f=$d;break}}" +
            $"if(!$f){{[Console]::Error.WriteLine('{NoApp}');exit 90}}" +
            // Set up as a program started from a console is: without this the child has no standard streams of its own.
            $"$i=New-Object Diagnostics.ProcessStartInfo $f,'remote {HostedCall.Noun} {word}';$i.UseShellExecute=$false;" +
            "$p=[Diagnostics.Process]::Start($i);$p.WaitForExit();exit $p.ExitCode";
        // InputFormat None: PowerShell would otherwise read the standard input meant for circuitRF.
        return "powershell -NoLogo -NoProfile -NonInteractive -InputFormat None -ExecutionPolicy Bypass -EncodedCommand " +
               Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }
}
