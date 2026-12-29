using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist.Spice;
using RfCore;

namespace CircuitRF.Core.Netlist;

// brief VCK-7 (docs/design/vacask-and-snp2le.md V-6, §5) — how an S-parameter block reaches an external solver. No solver's dialect here
// has an S-parameter element, so the analysis says what stands for one (SnpAs): snp2le's model of its file, circuitRF's own fit, or
// nothing. The conversion runs the snp2le plugin, which belongs to src/Design; what the deck writers need of it is declared here.

/// <summary>One S-parameter file to stand for an instance in a deck.</summary>
/// <param name="File">The Touchstone file, absolute.</param>
/// <param name="Noise">The analysis computes noise, so the model has to carry the block's own.</param>
/// <param name="BaseDirectory">What the bench's relative files resolve against: where its workspace, and so the cache, is found.</param>
public sealed record SnpModelRequest(string File, DeckDialect Dialect, bool Noise, string? BaseDirectory, CancellationToken Cancel = default);

/// <summary>snp2le's model of a file: one subcircuit, in the dialect asked for.</summary>
/// <param name="FileName">The include's name beside the deck.</param>
/// <param name="Figures">What the note says of it: "order 6, RMS error 3.2e-05, σ_max 0.9999, noise: thermal".</param>
/// <param name="Cached">Read from the workspace's cache; false when this request converted it.</param>
/// <param name="Path">Where the cache keeps it.</param>
public sealed record SnpModelInclude(string FileName, string Text, string Subckt, string Figures, bool Cached, string Path);

/// <summary>The model, or why there is none. From <see cref="ISnpModelSource.Look"/>, neither means it would be converted.</summary>
public sealed record SnpModelAnswer(SnpModelInclude? Include, string? Refusal);

/// <summary>Converts Touchstone files for the deck writers, each once.</summary>
public interface ISnpModelSource
{
    /// <summary>What <see cref="Get"/> would do, with nothing run: the cached model, a refusal, or neither.</summary>
    SnpModelAnswer Look(SnpModelRequest request);
    /// <summary>The model: from the cache, or converted now.</summary>
    SnpModelAnswer Get(SnpModelRequest request);
}

/// <summary>The converter a run uses. Installed by <c>src/Design</c>, which runs the plugin; null converts nothing.</summary>
public static class SnpModelSource
{
    /// <summary>The refusal when the plugin cannot be had.</summary>
    public const string NoPlugin = "Install the snp2le plugin, or set Touchstone to fit or refuse.";

    public static ISnpModelSource? Installed { get; set; }

    private static readonly AsyncLocal<ISnpModelSource?> Scoped = new();
    public static ISnpModelSource? Current => Scoped.Value ?? Installed;

    /// <summary>Replaces the installed one for this asynchronous flow until disposed.</summary>
    public static IDisposable Override(ISnpModelSource source)
    {
        var before = Scoped.Value;
        Scoped.Value = source;
        return new Restore(() => Scoped.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }
}

/// <summary>A file a deck includes, to be written beside it.</summary>
public sealed record DeckInclude(string FileName, string Text);

/// <summary>A file a deck reads as it is, to be copied beside it byte for byte.</summary>
public sealed record DeckFile(string FileName, string SourcePath);

/// <summary>The sentences that say a solver's own bug makes the result wrong. The run goes ahead and is not a failed one, so they travel with its
/// warnings; <see cref="Is"/> is how the Messages window knows to draw them red.</summary>
public static class WrongResult
{
    private const string Lead = "Wrong result: ";
    public static string Say(string sentence) => Lead + sentence;
    public static bool Is(string warning) => warning.StartsWith(Lead, StringComparison.Ordinal);
}

/// <summary>How one S-parameter instance was written, or with <see cref="SnpRoute.LookOnly"/> how it would be.</summary>
/// <param name="As">The <c>SnpAs</c> value in force.</param>
/// <param name="Include">snp2le's model, when there is one already.</param>
/// <param name="Bug">What the solver's own reader is known to get wrong in this file, or null.</param>
public sealed record SnpUse(string Instance, string File, string As, SnpModelInclude? Include, string? Refusal, string? Bug = null)
{
    /// <summary>What a run will do with the block, for a check.</summary>
    public string Outlook => Refusal is { } why ? $"{Instance}: refused: {why}"
        : As == Analysis.SnpAsFile ? $"{Instance}: its own file, read by ngspice"
        : As == Analysis.SnpAsFit ? $"{Instance}: circuitRF's noiseless fit"
        : Include is { } i ? $"{Instance}: snp2le's model, already converted ({i.Figures})"
        : $"{Instance}: snp2le's model, converted when it runs (the plugin is installed)";

    /// <summary>The line a result's record keeps.</summary>
    public string Record => Include is { } i ? $"{Instance}: {(i.Cached ? "from the cache" : "converted")}, {i.Path}"
        : As == Analysis.SnpAsFile ? $"{Instance}: {As}, {File}" : $"{Instance}: {As}";
}

/// <summary>What the two deck writers share for S-parameter blocks: the value in force, circuitRF's own refusals of a block, and the notes.</summary>
internal sealed partial class SnpRoute
{
    private readonly ElaboratedNetlist _nl;
    private readonly DeckDialect _dialect;
    private readonly ISnpModelSource? _source;
    private readonly bool _noise;
    private readonly CancellationToken _cancel;

    /// <summary>The value in force.</summary>
    public string As { get; }
    /// <summary>The analyses of one deck asking for two things of the same blocks, or null.</summary>
    public string? Conflict { get; }
    /// <summary>Convert nothing: a check. An uncached block is written as nothing and reported in <see cref="Uses"/>.</summary>
    public bool LookOnly { get; init; }
    public List<SnpUse> Uses { get; } = [];
    public List<DeckInclude> Includes { get; } = [];
    public List<DeckFile> Files { get; } = [];
    public List<string> Warnings { get; } = [];

    private string Solver => _dialect == DeckDialect.Vacask ? "VACASK" : "ngspice";

    public SnpRoute(ElaboratedNetlist nl, DeckDialect dialect, IReadOnlyList<Analysis> analyses, ISnpModelSource? source, bool noise, CancellationToken cancel)
    {
        (_nl, _dialect, _source, _noise, _cancel) = (nl, dialect, source, noise, cancel);
        // a native analysis written into a deck by hand (netlist --dialect) has a say only when no other has
        var external = analyses.Where(a => Analysis.SolverOf(a) != Analysis.SolverNative).ToList();
        string solver = dialect == DeckDialect.Vacask ? Analysis.SolverVacask : Analysis.SolverNgspice;
        var said = (external.Count > 0 ? external : analyses).Select(a => (a.Name, As: Analysis.SnpAsOf(a, solver))).ToList();
        As = said.Count > 0 ? said[0].As : Analysis.SnpAsSnp2le;
        if (said.FirstOrDefault(s => s.As != As) is { Name: not null } other)
            Conflict = $"{said[0].Name} has SnpAs={As} and {other.Name} has SnpAs={other.As}, and one deck holds one circuit; write them one at a time.";
    }

    /// <summary>circuitRF's fit of a block, as both dialects write it: the resistors that realize its reference impedance are no part of the
    /// circuit, so they make no noise.</summary>
    public static string FitSentence(string solver, string instance) => $"{solver} ran circuitRF's noiseless fit of {instance}, not the element itself";

    /// <summary>What a run that counts noise is told of such a fit.</summary>
    public static string NoiselessFit(string instance) => $"{instance} is written as circuitRF's noiseless fit, so it contributes no noise.";

    /// <summary>Why a <c>Z_Port</c> no exact elements state is not in the deck.</summary>
    public static string NoZPort(string snpAs, SpiceFitSet? fits, string instance)
        => snpAs == Analysis.SnpAsFit ? NoFit(fits, instance)
         : "its impedance is not a resistance plus an inductance at every frequency used; set Touchstone to fit (SnpAs=fit) to write circuitRF's rational fit of it.";

    /// <summary>Why <c>SnpAs=fit</c> has no fit of a block.</summary>
    public static string NoFit(SpiceFitSet? fits, string instance) =>
        fits is null ? "no fit was supplied for it." : $"circuitRF's fit could not realize it: {fits.Refusals.GetValueOrDefault(instance, "it was not fitted.")}";

    /// <summary>The highest frequency any S-parameter file of the bench holds.</summary>
    public static double FilesTopHz(ElaboratedNetlist nl)
    {
        double top = 0;
        foreach (var snp in nl.Components.Select(c => c.Model).OfType<SnpModel>())
            try { top = Math.Max(top, TouchstoneCache.Get(snp.FilePath).Frequencies.Max()); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* the fit says it cannot be read */ }
        return top > 0 ? top : 1e9;
    }

    /// <summary>The refusal under <c>SnpAs=refuse</c>, or null for the other values.</summary>
    public string? Refused(ElaboratedComponent ec, SnpModel snp)
    {
        if (As != Analysis.SnpAsRefuse) return null;
        const string why = "an S-parameter block, and Touchstone (SnpAs) is set to refuse. Set it to snp2le or fit.";
        Uses.Add(new SnpUse(ec.InstancePath, snp.FilePath, As, null, why));
        return why;
    }

    /// <summary>What <c>SnpAs=fit</c> records of a block written as circuitRF's fit.</summary>
    public void Fitted(ElaboratedComponent ec, SnpModel snp)
    {
        Uses.Add(new SnpUse(ec.InstancePath, snp.FilePath, Analysis.SnpAsFit, null, null));
        if (_noise) Warnings.Add($"{ec.InstancePath} is written as circuitRF's noiseless fit, so it contributes no noise; set Touchstone to snp2le to carry it.");
    }

    /// <summary>The file of a block that ngspice reads itself (<c>SnpAs=file</c>), and the name it goes beside the deck under, or the refusal. Only
    /// what the file cannot say is refused: what ngspice's own reader gets wrong is <see cref="SnpUse.Bug"/>, and the run goes ahead.</summary>
    /// <param name="frequencies">Whether the run is in frequency; an operating point reads the first row, whatever its unit.</param>
    public (SNP? Data, string? FileName, string? Refusal) OwnFile(ElaboratedComponent ec, SnpModel snp, bool frequencies)
    {
        SNP? data = null;
        string? why = snp.Inverse ? "it undoes the network in its file, which ngspice's xfer cannot."
            : snp.OffsetsNotAppliedBy(ec.InstancePath, "ngspice, which reads the file") is { } offsets ? offsets + "." : null;
        if (why is null)
            try { data = TouchstoneCache.Get(snp.FilePath); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or ArgumentException)
            { why = $"its file cannot be read ({ex.Message.TrimEnd('.')})."; }
        if (data is not null && data.Ports != snp.PortCount) why = $"it has {snp.PortCount} ports and its file {data.Ports}.";
        else if (data is not null && (data.Z0.Imaginary != 0 || !(data.Z0.Real > 0))) why = "its file's reference impedance is not a positive resistance.";
        else if (data is not null && MixedReferences(data)) why = MixedReferencesRefused("ngspice's xfer");
        string? bug = why is null ? NgspiceTouchstone.Bug(snp.FilePath, data!, frequencies) : null;
        Uses.Add(new SnpUse(ec.InstancePath, snp.FilePath, Analysis.SnpAsFile, null, why, bug));
        if (why is not null) return (null, null, why);
        if (bug is not null) Warnings.Add(WrongResult.Say($"{ec.InstancePath}: {bug}"));
        if (_noise) Warnings.Add($"{ec.InstancePath} is read from its file, so it contributes no noise; set Touchstone to snp2le to carry it.");
        if (Files.FirstOrDefault(f => f.SourcePath == snp.FilePath) is { } had) return (data, had.FileName, null);
        // a name of its own, in lower case: ngspice lower-cases every path in a deck, which no file with a capital in its path survives on Linux
        string name = $"touchstone{Files.Count + 1}.s{data!.Ports}p";
        Files.Add(new DeckFile(name, snp.FilePath));
        return (data, name, null);
    }

    /// <summary>A file whose ports have references of their own. circuitRF converts it; a program handed the file itself reads one for all of them.</summary>
    private static bool MixedReferences(SNP data) => data.Type == MatrixType.S && data.Z0PerPort is { } refs && refs.Any(z => z != data.Z0);

    private static string MixedReferencesRefused(string reader) =>
        $"its file's ports have different reference impedances, and {reader} takes one for all of them. Set Touchstone to fit.";

    /// <summary>snp2le's model of a block, or the refusal, or neither when <see cref="LookOnly"/> and it is not converted yet.</summary>
    /// <param name="convert">False looks only: another part is refused already, so the deck will not be written.</param>
    public (SnpModelInclude? Include, string? Refusal) Model(ElaboratedComponent ec, SnpModel snp, bool convert)
    {
        var (include, refusal) = Ask(ec, snp, convert && !LookOnly);
        Uses.Add(new SnpUse(ec.InstancePath, snp.FilePath, Analysis.SnpAsSnp2le, include, refusal));
        if (include is not null && Includes.All(i => i.FileName != include.FileName)) Includes.Add(new DeckInclude(include.FileName, include.Text));
        return (include, refusal);
    }

    private (SnpModelInclude?, string?) Ask(ElaboratedComponent ec, SnpModel snp, bool convert)
    {
        if (snp.Inverse) return (null, "it undoes the network in its file, which has no lumped model of its own.");
        if (snp.OffsetsNotAppliedBy(ec.InstancePath, "snp2le's model of the file") is { } offsets) return (null, offsets + ".");
        if (ec.ReferenceNode > 0)
            return (null, $"its reference pin is on {_nl.Nodes.NameOf(ec.ReferenceNode)}, and snp2le's model is referred to ground. Set Touchstone to fit.");
        SNP data;
        try { data = TouchstoneCache.Get(snp.FilePath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or ArgumentException)
        { return (null, $"its file cannot be read ({ex.Message.TrimEnd('.')})."); }
        if (data.Ports != snp.PortCount) return (null, $"it has {snp.PortCount} ports and its file {data.Ports}.");
        if (MixedReferences(data)) return (null, MixedReferencesRefused("snp2le"));
        // a hair of gain is a solver's or a file's rounding, which the enforced passivity takes off; more is a part no passive network stands for
        if (!snp.IsThermalOver(ec, [])) return (null, $"its file has gain ({snp.PassivationNote}), and snp2le's model is passive. Set Touchstone to refuse, or run it native.");
        if (_source is null) return (null, SnpModelSource.NoPlugin);
        var request = new SnpModelRequest(snp.FilePath, _dialect, _noise, _nl.BaseDirectory, _cancel);
        var answer = convert ? _source.Get(request) : _source.Look(request);
        return (answer.Include, answer.Refusal);
    }

    public string Sentence(string instance, SnpModelInclude include) => $"{Solver} ran snp2le's model of {instance} ({include.Figures})";

    /// <summary>Every primitive a VACASK subcircuit names, for the deck to declare.</summary>
    public static IEnumerable<string> VacaskPrimitives(string text) =>
        VacaskElement().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);

    [GeneratedRegex(@"^[ \t]+[A-Za-z_]\w* \([^)\n]*\) (\w+)", RegexOptions.Multiline)]
    private static partial Regex VacaskElement();
}
