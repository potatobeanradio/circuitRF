using System.Reflection;

namespace CircuitRF.Design.Remote;

/// <summary>The constant shell scripts that run on a host (Remote/Scripts). Each reads its values as arguments or from files;
/// nothing is ever written into their text.</summary>
public static class RemoteScripts
{
    /// <summary>The scripts a run's folder holds.</summary>
    public static IReadOnlyList<string> Staged { get; } =
        ["lib.sh", "supervisor.sh", "follow.sh", "peek.sh", "launch.sh", "lost.sh", "order.sh", "serve.sh", "verb.sh"];

    private static readonly Dictionary<string, string> Read = [];

    public static string Text(string name)
    {
        lock (Read)
        {
            if (Read.TryGetValue(name, out string? hit)) return hit;
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CircuitRF.Design.Remote.Scripts." + name)
                ?? throw new InvalidOperationException($"The script {name} is missing from this build.");
            using var r = new StreamReader(s);
            // A checkout on Windows may have given the file its own line ends, which sh does not take.
            return Read[name] = r.ReadToEnd().Replace("\r", "");
        }
    }

    /// <summary>A script that needs nothing staged: the shared part and then itself, for a shell's standard input.</summary>
    public static string Standalone(string name) => Text("lib.sh") + "\n" + Text(name);
}
