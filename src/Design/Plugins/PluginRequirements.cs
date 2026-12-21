using System.Text.RegularExpressions;

namespace CircuitRF.Design.Plugins;

/// <summary>The plugin a session or <c>plugin host</c> answers for: what the <c>requirements</c> call has to know of it.</summary>
/// <param name="Directory">Its folder: the installed version's, or a linked one.</param>
/// <param name="Environment">Its recorded environment (<see cref="PluginActiveRecord"/>), or null for a linked folder, whose
/// requirements are its author's to change.</param>
/// <param name="Python">The interpreter it runs with, and the arguments before its own.</param>
public sealed record PluginIdentity(string Id, string Name, string Directory, string? Environment, string Python, IReadOnlyList<string> PythonArguments)
{
    /// <summary>The identity of <paramref name="entry"/>, or null when it is no Python plugin or its Python cannot be found.</summary>
    public static PluginIdentity? Of(PluginEntry entry, PluginStartOptions options)
        => entry.Manifest is { } m && m.ResolveRun().Entry is { IsPython: true } && PluginSession.PythonFor(entry, options) is ({ } command, var prefix, _)
            ? new(m.Id, m.Name, entry.Directory, entry.Source == PluginSource.Installed ? PluginInstaller.RecordFor(entry.Directory)?.Environment : null, command, prefix)
            : null;
}

/// <summary>What <c>requirements</c> answers: the version installed (null when it is not), the newest its index has, or why neither could
/// be said.</summary>
public sealed record PluginPackageState(string? Installed, string? Newest, string? Refusal = null)
{
    public bool Newer => Installed is not null && Newest is not null && PluginVersions.Compare(Newest, Installed) > 0;
}

public static partial class PluginPythonEnvironment
{
    /// <summary>
    /// A plugin's requirements with a package moved on from the version it shipped with (brief S2L-4 R-s2l4-6), beside the
    /// <see cref="RequirementsFile"/> it replaces and in the same form. Every install reads it in that file's place, so a later install of
    /// another plugin does not take the package back. A new version of the plugin is a new folder, with none.
    /// </summary>
    public const string UpgradedFile = "requirements.upgraded.txt";

    /// <summary>The requirements a plugin's folder is installed from now.</summary>
    public static string RequirementsOf(string versionDir)
        => Path.Combine(versionDir, UpgradedFile) is var upgraded && File.Exists(upgraded) ? upgraded : Path.Combine(versionDir, RequirementsFile);

    /// <summary>The installed and the newest version of <paramref name="package"/>, from the index the plugin's own requirements use.
    /// Reaches the network.</summary>
    public static async Task<PluginPackageState> CheckAsync(PluginIdentity plugin, string package, Action<string> log, CancellationToken ct)
    {
        if (Unlisted(plugin, package) is { } unlisted) return new(null, null, unlisted);
        string? installed = await InstalledAsync(plugin, package, ct);
        var asked = await RunAsync(plugin.Python, [.. plugin.PythonArguments, "-m", "pip", "index", "versions", package, "--disable-pip-version-check", .. IndexOptions(plugin.Directory)],
            plugin.Directory, log, ct);
        string? newest = asked.Lines.Select(l => NewestPattern().Match(l)).FirstOrDefault(m => m.Success && Same(m.Groups["name"].Value, package))?.Groups["version"].Value;
        return newest is null
            ? new(installed, null, $"The newest {package} could not be found. pip said: {Tail(asked.Lines, 2)}")
            : new(installed, newest);
    }

    /// <summary>
    /// Moves <paramref name="plugin"/>'s <paramref name="package"/> to the newest version, where that breaks no other plugin: the requirements
    /// with the package at that version are resolved with every sharing plugin's by a dry run first, as <see cref="JoinSharedAsync"/> does,
    /// and only then installed and recorded. A refusal leaves the environment and the record as they were. Reaches the network.
    /// </summary>
    public static async Task<PluginPackageState> UpgradeAsync(PluginIdentity plugin, string package, Action<string> log, CancellationToken ct)
    {
        if (plugin.Environment is not (PluginActiveRecord.Shared or PluginActiveRecord.Own))
            return new(null, null, $"{plugin.Name} runs from a linked folder: change {package} in its {RequirementsFile}, and circuitRF installs it when the plugin next opens.");
        var state = await CheckAsync(plugin, package, log, ct);
        if (state.Refusal is not null || !state.Newer) return state;

        string root = PluginsRootOf(plugin.Directory);
        using var held = await LockAsync(root, ct);
        string wanted = Path.Combine(plugin.Directory, UpgradedFile), trial = wanted + ".new";
        try
        {
            await File.WriteAllLinesAsync(trial, (await File.ReadAllLinesAsync(RequirementsOf(plugin.Directory), ct))
                .Select(l => Same(NameOf(l), package) ? $"{package}=={state.Newest}" : l), ct);
            var together = new List<string> { "-r", trial };
            if (plugin.Environment == PluginActiveRecord.Shared)
                foreach (string other in SharedRequirements(root, plugin.Id)) together.AddRange(["-r", other]);

            string[] pip = ["-m", "pip", "install", "--no-input", "--disable-pip-version-check"];
            var dry = await RunAsync(plugin.Python, [.. pip, "--dry-run", .. together], plugin.Directory, log, ct);
            if (dry.Exit != 0)
                return state with { Refusal = $"{package} {state.Newest} was not installed: it conflicts with what the plugins here need. pip said: {Tail(dry.Lines, 2)}" };
            var done = await RunAsync(plugin.Python, [.. pip, .. together], plugin.Directory, log, ct);
            if (done.Exit != 0) return state with { Refusal = $"{package} {state.Newest} could not be installed. pip said: {Tail(done.Lines, 3)}" };
            File.Move(trial, wanted, overwrite: true);
        }
        finally { File.Delete(trial); }
        return state with { Installed = await InstalledAsync(plugin, package, ct) };
    }

    /// <summary>Why <paramref name="package"/> is not this plugin's to ask about, or null: a plugin speaks for its own requirements only.</summary>
    private static string? Unlisted(PluginIdentity plugin, string package)
    {
        string file = RequirementsOf(plugin.Directory);
        return File.Exists(file) && File.ReadLines(file).Any(l => Same(NameOf(l), package)) ? null
            : $"{plugin.Name}'s {RequirementsFile} names no package {package}.";
    }

    internal static async Task<string?> InstalledAsync(PluginIdentity plugin, string package, CancellationToken ct)
    {
        var r = await RunAsync(plugin.Python, [.. plugin.PythonArguments, "-c", "import importlib.metadata, sys; print(importlib.metadata.version(sys.argv[1]))", package],
            plugin.Directory, _ => { }, ct);
        return r.Exit == 0 ? r.Lines.LastOrDefault(l => l.Length > 0)?.Trim() : null;
    }

    /// <summary>The options of the plugin's requirements that say where packages come from, so the question goes where the install did.</summary>
    private static IEnumerable<string> IndexOptions(string versionDir)
    {
        foreach (string line in File.ReadLines(RequirementsOf(versionDir)))
            if (IndexOptionPattern().Match(line) is { Success: true } m)
            {
                yield return m.Groups["option"].Value;
                if (m.Groups["value"].Value.Trim() is { Length: > 0 } value) yield return value;
            }
    }

    /// <summary>A requirement line's package name, or "" for an option, a comment or an address.</summary>
    private static string NameOf(string line) => NamePattern().Match(line) is { Success: true } m ? m.Value.Trim() : "";

    /// <summary>Two spellings of one package: case, and <c>-</c>, <c>_</c> and <c>.</c>, make no difference to pip.</summary>
    private static bool Same(string a, string b)
        => a.Length > 0 && string.Equals(Regex.Replace(a, "[-_.]+", "-"), Regex.Replace(b, "[-_.]+", "-"), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\s*[A-Za-z0-9][A-Za-z0-9._-]*(?=\s*($|[\[<>=!~;#@ ]))")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9._-]+) \((?<version>[^)]+)\)\s*$")]
    private static partial Regex NewestPattern();

    [GeneratedRegex(@"^\s*(?<option>--index-url|--extra-index-url|--find-links|--no-index|--pre|-i|-f)(?:[ =](?<value>.*))?$")]
    private static partial Regex IndexOptionPattern();
}
