using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>
/// One placed SPICE subcircuit or model card, as the elaborated netlist remembers it: ngspice solves the FILE by this, while
/// the elements circuitRF translated from it (under <see cref="Path"/>) are what every other analysis solves.
/// </summary>
/// <param name="Path">The instance path.</param>
/// <param name="File">The SPICE file, absolute.</param>
/// <param name="Section">The <c>.lib</c> section read, or null for the whole file.</param>
/// <param name="Block">Only the definition itself is taken from the file (a library file holding thousands of parts).</param>
/// <param name="Name">The subcircuit's or the card's name in the file.</param>
/// <param name="Letter">The element letter a card's line starts with; null for a subcircuit.</param>
/// <param name="Nodes">The nodes it binds, in the definition's order.</param>
/// <param name="Parameters">The parameters stated on this instance.</param>
/// <param name="Problem">Why a parameter has no value, or null.</param>
/// <param name="Translate">"Always translate to circuitRF" is on: ngspice is given circuitRF's translation too.</param>
/// <param name="Untranslated">Why circuitRF cannot translate it, so that only ngspice runs it; null when it did.</param>
/// <param name="NoiseOff">Its <c>Noise=no</c>.</param>
public sealed record SpiceCall(
    string Path, string File, string? Section, bool Block, string Name, char? Letter, IReadOnlyList<int> Nodes,
    IReadOnlyList<(string Name, double Value)> Parameters, string? Problem, bool Translate, string? Untranslated, bool NoiseOff)
{
    /// <summary>Whether ngspice is given the file.</summary>
    public bool PassesThrough => !Translate;

    /// <summary>What every solver but ngspice says of a part circuitRF cannot translate.</summary>
    public string NgspiceOnly =>
        $"{Path} ({Name}) runs on ngspice only: set the analysis's Solver to ngspice. circuitRF cannot translate it: {Untranslated}";
}

/// <summary>
/// The instance keys that say an instance came from a SPICE file. They are the elaborator's, never a model's or a cell's: taken
/// off before either sees them.
/// </summary>
public static class SpiceCallKeys
{
    /// <summary>The primitive type of a definition only ngspice can run: its nets, <see cref="File"/>, <see cref="Name"/> and
    /// <see cref="Why"/>, and the definition's own parameters.</summary>
    public const string TypeName = "SpiceFile";

    public const string File = "SpiceFile", Name = "SpiceName", Section = "SpiceSection", Letter = "SpiceLetter",
                        Why = "SpiceWhy", Translate = "SpiceTranslate", Block = "SpiceBlock";

    private static readonly HashSet<string> All = new(StringComparer.Ordinal) { File, Name, Section, Letter, Why, Translate, Block };

    /// <summary>What an instance's keys said.</summary>
    internal sealed record Stated(string? File, string? Name, string? Section, char? Letter, string? Why, bool Translate, bool Block);

    /// <summary><paramref name="inst"/> without its SPICE keys, and what they said; the same instance and null when it has none.</summary>
    internal static Instance Take(Instance inst, out Stated? stated)
    {
        stated = null;
        if (!inst.Overrides.Any(o => All.Contains(o.Name))) return inst;
        bool True(string key) => Of(key) is { } t && BooleanParameter.TrueSpellings.Contains(t, StringComparer.OrdinalIgnoreCase);
        string? Of(string key) => inst.Overrides.LastOrDefault(o => o.Name == key)?.Expression.Trim().Trim('"') is { Length: > 0 } v ? v : null;
        stated = new Stated(Of(File), Of(Name), Of(Section), Of(Letter)?[0], Of(Why),
                            True(Translate), True(Block));
        return new Instance(inst.InstanceName, inst.Reference, inst.NetBindings, inst.Overrides.Where(o => !All.Contains(o.Name)))
            { RefNetBinding = inst.RefNetBinding };
    }

    /// <summary>A text that survives a quoted <c>.cnl</c> value.</summary>
    public static string Quoted(string text) => "\"" + text.Replace('"', '\'').ReplaceLineEndings(" ") + "\"";
}

/// <summary>
/// Stands in the netlist for a SPICE definition circuitRF could not translate, so the circuit around it elaborates and ngspice
/// can solve it. Any engine of circuitRF's own that reaches it refuses the run in the part's words.
/// </summary>
public sealed class SpiceFileModel(SpiceCall call) : ComponentModel
{
    public SpiceCall Call => call;
    public override int PortCount => call.Nodes.Count;
    public override ModelKind Kind => ModelKind.Linear;
    public override Activity Activity => Activity.BlackBox;     // never read: every native run stops at the stamp
    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
        => throw new InvalidOperationException(call.NgspiceOnly);
}
