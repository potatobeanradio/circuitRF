using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// One thing the reader could not use, named so it can be reported rather than guessed at.
/// </summary>
/// <param name="File">
/// Which file the line is in. Not decoration: an included file's line 12 and the including file's
/// line 12 are different lines, and a note that cannot tell them apart sends the reader of it to the
/// wrong place.
/// </param>
/// <param name="Line">1-based line number within that file.</param>
public sealed record SpiceNetlistNote(string File, int Line, string Message)
{
    /// <summary>The cell this line was part of, when the line could not be read and its content is therefore missing from
    /// it (<see cref="SpiceNetlistResult.IncompleteCells"/>). Null for a note that loses nothing.</summary>
    public string? LostFrom { get; init; }

    /// <summary>The line is one ngspice cannot run either, so a definition that holds it is refused rather than left to ngspice.</summary>
    public bool NoSolver { get; init; }

    /// <summary>The simulator directive this note passed over (<c>.tran</c>), or null.</summary>
    public string? Directive { get; init; }

    public override string ToString() => $"{File}:{Line}: {Message}";
}

/// <summary>
/// A named parameter set that instances reference by name — a <c>.model</c> card.
///
/// <para>circuitRF has no design-layer type for this and is not given one here. A card is not a
/// circuit: it is the parameter block of whatever device eventually implements
/// <paramref name="ModelType"/>, which may be a built-in, a compiled model behind a provider, or
/// nothing yet. Binding it is the job of whatever supplies that device; carrying it faithfully is
/// this reader's.</para>
/// </summary>
/// <param name="Name">The name instances reference. Compared case-insensitively, as the dialect does.</param>
/// <param name="ModelType">What kind of device the card is for, verbatim and uninterpreted.</param>
/// <param name="Parameters">The card's own parameters, values already rewritten into circuitRF's grammar.</param>
/// <param name="Flags">
/// The card's BARE words — tokens that are not <c>key=value</c>. Several dialects state a device's
/// channel type this way (a lone <c>pchan</c> on a vertical-MOSFET card is the usual example), and
/// a reader that drops them cannot tell an n-channel part from a p-channel one at all. They are
/// carried verbatim and uninterpreted, exactly as <see cref="Parameters"/> is: what a bare word
/// means belongs to whoever implements <see cref="ModelType"/>, not to the reader.
///
/// <para>Empty for the overwhelming majority of cards, which state nothing but assignments.</para>
/// </param>
public sealed record SpiceModelCard(
    string                              Name,
    string                              ModelType,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<string>               Flags)
{
    /// <summary>A card with no bare words — the ordinary case, and every caller that predates them.</summary>
    public SpiceModelCard(string name, string modelType, IReadOnlyDictionary<string, string> parameters)
        : this(name, modelType, parameters, []) { }

    /// <summary>True when the card states <paramref name="flag"/> as a bare word, in any case.</summary>
    public bool HasFlag(string flag)
    {
        foreach (string f in Flags)
            if (f.Equals(flag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>What a netlist in the SPICE dialect was found to contain.</summary>
/// <param name="Library">Every subcircuit that could be read, as an ordinary circuitRF cell.</param>
/// <param name="Notes">Everything skipped or unrecognised, by file and line. Never silently dropped.</param>
/// <param name="Variables">
/// <c>.param</c> declarations outside any subcircuit. Cells reference them by bare name, so a
/// definition read without them does not resolve.
/// </param>
/// <param name="ModelCards">Every <c>.model</c> card, in the order encountered.</param>
/// <param name="IncompleteCells">
/// Cells holding something the reader could not read. This is the honest signal that circuitRF
/// cannot build them — not that a type is unfamiliar, since an unfamiliar type may well be a device
/// a provider supplies, but that a line of the definition ITSELF was skipped, so what is left is not
/// the circuit the file wrote.
/// </param>
/// <param name="Statistics">
/// Every statistical distribution call the read met, kept live or reduced to its nominal value
/// (<see cref="SpiceDistributions"/>). Empty for the ordinary case; non-empty means the netlist carries
/// statistics, which an ordinary run evaluates at their nominal and a Monte Carlo trial draws.
/// </param>
/// <param name="FilesRead">Every file that contributed, including those pulled in by inclusion.</param>
public sealed record SpiceNetlistResult(
    Library                             Library,
    IReadOnlyList<SpiceNetlistNote>     Notes,
    IReadOnlyList<Variable>             Variables,
    IReadOnlyList<SpiceModelCard>       ModelCards,
    IReadOnlySet<string>                IncompleteCells,
    IReadOnlyList<SpiceStatisticalUse>  Statistics,
    IReadOnlyList<string>               FilesRead)
{
    /// <summary>
    /// Expression functions declared outside any subcircuit. Cells call them by bare name, so a
    /// definition read without them does not resolve.
    /// </summary>
    public IReadOnlyList<UserFunction> Functions { get; init; } = [];

    /// <summary>
    /// The <c>.lib</c> sections each file declares — the ALTERNATIVES it offers, in the order
    /// declared. This is what a kit's corners are: a section binds a few process parameters and
    /// includes the same shared model file every other section does.
    ///
    /// <para><b>Grouped by FILE, which is structural rather than a naming convention.</b> A kit
    /// states its corners one file per device family, so the file IS the axis: choosing a capacitor
    /// corner and a resistor corner are two independent choices, and flattening them into one list
    /// would offer a single pick where the kit offers several.</para>
    ///
    /// <para><b>No section is filtered out for not looking like a corner.</b> The kit declaring them
    /// as alternatives is the whole semantic; matching names against <c>_typ</c>/<c>_wcs</c> would
    /// encode one supplier's habits and break on the next kit.</para>
    /// </summary>
    public IReadOnlyList<SpiceSectionSet> Sections { get; init; } = [];
}

/// <summary>The alternatives one file offers, in declaration order.</summary>
/// <param name="File">The file that declared them, as it was read.</param>
/// <param name="Names">Section names, verbatim and in order — the kit's own vocabulary.</param>
public sealed record SpiceSectionSet(string File, IReadOnlyList<string> Names);

/// <summary>Raised when the file's structure is broken in a way that cannot be read past.</summary>
public sealed class SpiceNetlistException(string file, int line, string message)
    : Exception($"{file}:{line}: {message}")
{
    public string File { get; } = file;
    public int    Line { get; } = line;
}
