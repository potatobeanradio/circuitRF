// brief VCK-7 (docs/design/vacask-and-snp2le.md V-6) — the models snp2le makes of S-parameter files for an external solver's deck. The
// conversion is the snp2le PLUGIN's own export, run with no window (PluginHeadless), never snp2le itself: what a deck includes is what
// Convert to Lumped Element would write, and snp2le stays out of circuitRF. Each file is converted once and kept under the workspace's
// results (touchstone-cache), by what decides the answer: the file's bytes, both versions, the dialect and the options.

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Results;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Circuit;

/// <summary>Converts Touchstone files with the snp2le plugin, each once (<see cref="ISnpModelSource"/>).</summary>
/// <param name="plugin">The plugin and what to start it with; null finds the one this user has.</param>
public sealed class Snp2leModels(Func<(PluginEntry? Entry, PluginStartOptions Options)>? plugin = null) : ISnpModelSource
{
    private readonly Func<(PluginEntry? Entry, PluginStartOptions Options)>? _plugin = plugin;
    public const string PluginId = "circuitrf.snp2le";
    /// <summary>The cache's folder, under a workspace's results.</summary>
    public const string CacheFolder = "touchstone-cache";
    private const string RecordFile = "model.json", Package = "snp2le";

    /// <summary>What the plugin is asked for beyond its file, dialect, name and noise: its own defaults, stated, because the cache keeps an
    /// answer by them. Its mode, Universal, is left to its default: a choice is given by the label it shows.</summary>
    private static readonly IReadOnlyDictionary<string, string> Fixed = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["ceiling"] = "1.0", ["dc_pin"] = "true", ["max_order"] = "6", ["passivity"] = "true",
    };

    /// <summary>Where the installation keeps an administrator's no-plugins marker. The window's program says.</summary>
    public static Func<string?> InstallRoot { get; set; } = () => AppContext.BaseDirectory;

    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255:The 'ModuleInitializer' attribute should not be used in libraries",
                     Justification = "Fills a seam src/Core declares, as VacaskLocator does.")]
    internal static void Install() => SnpModelSource.Installed = new Snp2leModels();

    private static readonly ConcurrentDictionary<string, object> Converting = new(StringComparer.Ordinal);

    public SnpModelAnswer Look(SnpModelRequest request) => Answer(request, convert: false);
    public SnpModelAnswer Get(SnpModelRequest request) => Answer(request, convert: true);

    private SnpModelAnswer Answer(SnpModelRequest request, bool convert)
    {
        var (entry, options) = _plugin?.Invoke() ?? Installed();
        if (entry is null) return Refuse(SnpModelSource.NoPlugin);
        if (PluginSession.Refusal(entry, options) is { } refused) return Refuse($"{refused.Sentence.TrimEnd('.')}. Allow it, or set Touchstone to fit or refuse.");
        var (python, _, none) = PluginSession.PythonFor(entry, options);
        if (python is null) return Refuse(none!);
        if (VersionOf(python, PluginIdentity.Of(entry, options)) is not { } version)
            return Refuse($"{Package} is not installed for the {entry.DisplayName} plugin ({python}). Install it, or set Touchstone to fit or refuse.");

        string dialect = request.Dialect == DeckDialect.Vacask ? "vacask" : "ngspice";
        string key, folder;
        try
        {
            string bytes = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(request.File)));
            string what = string.Join('|', new[] { bytes, version, entry.Manifest?.Version ?? "", dialect, $"thermal_noise={request.Noise}" }
                                           .Concat(Fixed.Select(o => $"{o.Key}={o.Value}")));
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(what)))[..16].ToLowerInvariant();
            folder = Path.Combine(CacheRoot(request.BaseDirectory), key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Refuse($"its file cannot be read: {ex.Message}"); }

        if (Read(folder, cached: true) is { } kept) return new SnpModelAnswer(kept, null);
        if (!convert) return new SnpModelAnswer(null, null);
        // the points of a parallel sweep ask for one file at once
        lock (Converting.GetOrAdd(folder, _ => new object()))
        {
            if (Read(folder, cached: true) is { } made) return new SnpModelAnswer(made, null);
            request.Cancel.ThrowIfCancellationRequested();
            return Task.Run(() => ConvertAsync(request, entry, options, dialect, NameOf(request.File, key), folder)).GetAwaiter().GetResult();
        }
    }

    private static async Task<SnpModelAnswer> ConvertAsync(SnpModelRequest request, PluginEntry entry, PluginStartOptions options, string dialect, string name, string folder)
    {
        string temp = folder + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        var given = new Dictionary<string, string>(Fixed, StringComparer.Ordinal)
        {
            ["file"] = Path.GetFullPath(request.File), ["format"] = dialect, ["name"] = name, ["thermal_noise"] = request.Noise ? "true" : "false",
        };
        try
        {
            string file = Path.Combine(temp, name + ".inc");
            await using var run = await PluginHeadless.RunAsync(entry, new PluginHeadlessRequest(given) { ExportTo = file }, options, request.Cancel);
            if (run.Failure is { Kind: PluginFailureKind.Cancelled }) throw new OperationCanceledException(request.Cancel);
            if (run.Failed)
            {
                var said = run.Refusals.Concat(run.Failure is { } f ? [f.Sentence] : [])
                              .Concat((run.Placed?.Messages ?? []).Where(m => m.IsError).Select(m => m.Text)).ToList();
                return Refuse($"snp2le could not convert its file: {(said.Count > 0 ? string.Join(" ", said) : "it gave no reason.")}");
            }
            var report = run.Placed?.Report ?? [];
            string noise = report["noise"]?.ToString() ?? "";
            if (request.Noise && report["fileNoiseNotThermal"]?.GetValue<bool>() == true)
                return Refuse("its file holds noise data that is not thermal noise, which snp2le's model does not carry.");
            if (request.Noise && noise != "thermal")
                return Refuse($"snp2le's model of its file cannot carry its noise ({(noise.Length > 0 ? noise : "not stated")}).");
            string figures = string.Create(CultureInfo.InvariantCulture,
                $"order {report["order"]}, RMS error {Number(report["rms"]):0.0e+00}, σ_max {Number(report["sigmaMax"]):0.0000}, noise: {(noise.Length > 0 ? noise : "not added")}");
            var record = new JsonObject
            {
                ["subckt"] = name, ["figures"] = figures, ["source"] = Path.GetFileName(request.File), ["dialect"] = dialect,
                ["tool"] = report["toolVersion"]?.ToString(), ["plugin"] = entry.Manifest?.Version,
            };
            File.WriteAllText(Path.Combine(temp, RecordFile), record.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            // whole, or not there: another process may have put the same model there meanwhile, and either serves
            if (!Directory.Exists(folder))
                try { Directory.Move(temp, folder); } catch (IOException) when (Directory.Exists(folder)) { }
            return Read(folder, cached: false) is { } include ? new SnpModelAnswer(include, null) : Refuse($"snp2le's model could not be read back from {folder}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Refuse($"snp2le's model could not be kept: {ex.Message}"); }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static SnpModelInclude? Read(string folder, bool cached)
    {
        try
        {
            string record = Path.Combine(folder, RecordFile);
            if (!File.Exists(record) || JsonNode.Parse(File.ReadAllText(record)) is not JsonObject o || o["subckt"]?.ToString() is not { Length: > 0 } name) return null;
            string file = Path.Combine(folder, name + ".inc");
            return new SnpModelInclude(name + ".inc", File.ReadAllText(file), name, o["figures"]?.ToString() ?? "", cached, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The workspace's own cache; with no workspace above, this user's.</summary>
    public static string CacheRoot(string? baseDirectory) => WorkspaceRootFinder.FindAncestorCws(baseDirectory) is { } cws
        ? Path.Combine(ResultsWriter.ResultsDirectory(Path.GetDirectoryName(cws)!), CacheFolder)
        : UserStateDirectory.SubDir(CacheFolder);

    /// <summary>The subcircuit's name: the file's, as a deck can spell it, and the key's start, so two files never share one.</summary>
    private static string NameOf(string file, string key)
    {
        string stem = new([.. Path.GetFileNameWithoutExtension(file).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').Take(24)]);
        return (stem.Length == 0 || !char.IsAsciiLetter(stem[0]) ? "m" : "") + stem + "_" + key[..8];
    }

    private static (PluginEntry?, PluginStartOptions) Installed()
    {
        var prefs = PluginPreferences.Read();
        return (PluginHeadless.Find(PluginCatalog.Discover(prefs.Sources()), PluginId),
                new PluginStartOptions { Trust = prefs.Trust(), Policy = prefs.Policy(InstallRoot()) });
    }

    /// <summary>Whether this user has the plugin, permitted or not: what the window offers its controls by.</summary>
    public static bool PluginInstalled => Installed().Item1 is not null;

    /// <summary>The snp2le the plugin runs: read from its environment's own folder, which costs nothing, or asked of its Python.</summary>
    private static string? VersionOf(string python, PluginIdentity? plugin)
    {
        try
        {
            if (Path.GetDirectoryName(Path.GetDirectoryName(python)) is { Length: > 0 } environment && File.Exists(Path.Combine(environment, "pyvenv.cfg")))
            {
                string lib = Path.Combine(environment, "lib");
                IEnumerable<string> sites = [Path.Combine(environment, "Lib", "site-packages"),
                    .. Directory.Exists(lib) ? Directory.GetDirectories(lib, "python*").Select(d => Path.Combine(d, "site-packages")) : []];
                foreach (string site in sites.Where(Directory.Exists))
                    if (Directory.GetDirectories(site, Package + "-*.dist-info") is [var info, ..])
                        return Path.GetFileName(info)[(Package.Length + 1)..^".dist-info".Length];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return plugin is null ? null : Task.Run(() => PluginPythonEnvironment.InstalledAsync(plugin, Package, CancellationToken.None)).GetAwaiter().GetResult();
    }

    private static double Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out double d) ? d : double.NaN;
    private static SnpModelAnswer Refuse(string why) => new(null, why);
}
