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

/// <summary>How one S-parameter instance was written, or with <see cref="SnpRoute.LookOnly"/> how it would be.</summary>
/// <param name="As">The <c>SnpAs</c> value in force.</param>
/// <param name="Include">snp2le's model, when there is one already.</param>
public sealed record SnpUse(string Instance, string File, string As, SnpModelInclude? Include, string? Refusal)
{
    /// <summary>What a run will do with the block, for a check.</summary>
    public string Outlook => Refusal is { } why ? $"{Instance}: refused: {why}"
        : As == Analysis.SnpAsFit ? $"{Instance}: circuitRF's noiseless fit"
        : Include is { } i ? $"{Instance}: snp2le's model, already converted ({i.Figures})"
        : $"{Instance}: snp2le's model, converted when it runs (the plugin is installed)";

    /// <summary>The line a result's record keeps.</summary>
    public string Record => Include is { } i ? $"{Instance}: {(i.Cached ? "from the cache" : "converted")}, {i.Path}" : $"{Instance}: {As}";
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
    public List<string> Warnings { get; } = [];

    private string Solver => _dialect == DeckDialect.Vacask ? "VACASK" : "ngspice";

    public SnpRoute(ElaboratedNetlist nl, DeckDialect dialect, IReadOnlyList<Analysis> analyses, ISnpModelSource? source, bool noise, CancellationToken cancel)
    {
        (_nl, _dialect, _source, _noise, _cancel) = (nl, dialect, source, noise, cancel);
        // a native analysis written into a deck by hand (netlist --dialect) has a say only when no other has
        var external = analyses.Where(a => Analysis.SolverOf(a) != Analysis.SolverNative).ToList();
        var said = (external.Count > 0 ? external : analyses).Select(a => (a.Name, As: Analysis.SnpAsOf(a))).ToList();
        As = said.Count > 0 ? said[0].As : Analysis.SnpAsSnp2le;
        if (said.FirstOrDefault(s => s.As != As) is { Name: not null } other)
            Conflict = $"{said[0].Name} has SnpAs={As} and {other.Name} has SnpAs={other.As}, and one deck holds one circuit; write them one at a time.";
    }

    /// <summary>circuitRF's fit of a block, as both dialects write it: the resistors that realize its reference impedance are no part of the
    /// circuit, so they make no noise.</summary>
    public static string FitSentence(string solver, string instance) => $"{solver} ran circuitRF's noiseless fit of {instance}, not the element itself";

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
