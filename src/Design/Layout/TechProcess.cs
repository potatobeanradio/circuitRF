using System.Text.Json.Serialization;

namespace CircuitRF.Design.Layout;

// ── A technology as a PROCESS description (brief-pk-1-process-fields-and-validator.md) ─────────
//
// A process kit is built by reading a foundry's documents, and almost every value in its .ctech is
// copied from a table. Four optional fields record what the value alone cannot: where it came from
// (Technology.Sources), what a document says a DERIVED quantity comes out to (Stated), the design
// rules no DrcRule expresses (UncheckedRules), and the devices the process offers beyond the MMIC
// passives (Devices). All four are omitted when absent, so a technology that uses none of them reads
// and writes exactly as before.
//
// Every enumerated field here is a STRING, for DeviceRule's reason (TechModel.cs): System.Text.Json
// throws on an enum member it does not know, and a typo must make one entry a `check` error listing
// the real values, never the whole technology unloadable.

/// <summary>
/// A value a document states that circuitRF can also derive from the technology's own numbers, so the
/// two can be compared by <c>check</c> (<c>tech.process.stated-disagrees</c>). This is how a rounded
/// or mistyped value is caught: a manual's capacitance density against the dielectric's permittivity
/// and thickness, a metal's sheet resistance against its conductivity and thickness.
/// </summary>
public sealed class StatedValue
{
    /// <summary>What to call this entry in a report and in a <c>Sources</c> path (<c>Stated[name]</c>). Unique.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// What is stated: <c>CapacitanceDensity</c> (derived as ε₀·εr/t of the dielectric <see cref="Of"/> names),
    /// <c>SheetResistance</c> (1/(σ·t) of the conductor <see cref="Of"/> names, or a film's own sheet resistance
    /// when <see cref="Of"/> names a film's drawing layer) or <c>Thickness</c> (the named stackup entry's, or a
    /// film's). An unknown quantity is a <c>check</c> error listing these.
    /// </summary>
    public string Quantity { get; set; } = "";

    /// <summary>The stackup entry the value is about, by name — or, for a film, its drawing layer's name.</summary>
    public string Of { get; set; } = "";

    /// <summary>The stated number, in <see cref="Unit"/>.</summary>
    public double Value { get; set; }

    /// <summary>
    /// The unit of <see cref="Value"/>. CapacitanceDensity: <c>pF/mm2</c>, <c>fF/um2</c>, <c>nF/mm2</c>, <c>F/m2</c>.
    /// SheetResistance: <c>Ohm/sq</c> (also <c>ohm/sq</c>, <c>Ω/sq</c>, <c>mOhm/sq</c>). Thickness: <c>m</c>, <c>mm</c>,
    /// <c>um</c>, <c>nm</c>, <c>A</c> (ångström), <c>mil</c>. An unknown unit is a <c>check</c> error listing these.
    /// </summary>
    public string Unit { get; set; } = "";

    /// <summary>The relative difference tolerated (0.02 = 2 %). Absent: 2 % for CapacitanceDensity, 10 % for
    /// SheetResistance, 1 % for Thickness.</summary>
    public double? Tolerance { get; set; }

    /// <summary>The quantities <see cref="Quantity"/> may name.</summary>
    public static readonly IReadOnlyList<string> Quantities = ["CapacitanceDensity", "SheetResistance", "Thickness"];
}

/// <summary>
/// A design rule kept as text because no <see cref="DrcRule"/> expresses it. A DRC run reports these as not
/// checked, by name — a clean run must never read as "meets every rule" when some were not checked.
/// </summary>
public sealed class UncheckedRule
{
    /// <summary>The document's rule number or name. Unique.</summary>
    public string Name { get; set; } = "";

    /// <summary>The rule as the document words it.</summary>
    public string Text { get; set; } = "";

    /// <summary>The drawing layers it concerns, by name.</summary>
    public List<string>? Layers { get; set; }

    /// <summary>
    /// Why it is not a <see cref="DrcRule"/>: <c>NoRuleKind</c> (a measurement no rule kind makes),
    /// <c>Conditional</c> (applies only with an option or optional layer), <c>Prose</c> (a requirement stated
    /// in words, often one a device's PCell enforces by construction) or <c>NotGeometric</c> (electrical,
    /// reliability or assembly guidance). An unknown reason is a <c>check</c> error listing these.
    /// </summary>
    public string Reason { get; set; } = "";

    /// <summary>Anything else worth keeping — what would make it checkable, which device enforces it.</summary>
    public string? Note { get; set; }

    /// <summary>The reasons <see cref="Reason"/> may name.</summary>
    public static readonly IReadOnlyList<string> Reasons = ["NoRuleKind", "Conditional", "Prose", "NotGeometric"];
}

/// <summary>
/// A device the process offers — a transistor, a switch transistor, a diode, or one of the process's own passives (a
/// spiral, a capacitor, a resistor, a pad, a via drawn by the process's cell) — with the interface its documents declare
/// and the model that implements it.
/// </summary>
public sealed class ProcessDevice
{
    /// <summary>The device's name. Unique.</summary>
    public string Name { get; set; } = "";

    /// <summary><c>Fet</c>, <c>SwitchFet</c>, <c>Diode</c> or <c>Passive</c>. An unknown kind is a <c>check</c> error listing
    /// these. A <c>Passive</c> is a kit part whose model is its own schematic (no <c>.cmodel</c>) and whose
    /// <see cref="Layout"/> names the process's cell for it.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The terminals, in order (a FET: gate, drain, source).</summary>
    public List<string> Terminals { get; set; } = [];

    /// <summary>What the documents say the device is for, and anything a user should know first.</summary>
    public string? Description { get; set; }

    /// <summary>The instance parameters the documents declare (finger count, unit width, temperature).</summary>
    public List<ProcessDeviceParameter>? Parameters { get; set; }

    /// <summary>The sizes the documents say the model was validated on: each a map of parameter name to value,
    /// every name one of <see cref="Parameters"/>.</summary>
    public List<Dictionary<string, double>>? ValidatedSizes { get; set; }

    /// <summary>The <c>.cmodel</c> that implements the device, relative to the <c>.ctech</c>'s own folder (or
    /// absolute). Absent until the device is fitted.</summary>
    public string? Model { get; set; }

    /// <summary>The measurement files or folders the model was fitted to — paths, never data; relative to the
    /// <c>.ctech</c>'s folder or absolute.</summary>
    public List<string>? FitData { get; set; }

    /// <summary>The measurement files or folders the model was checked against and NOT fitted to.</summary>
    public List<string>? ValidationData { get; set; }

    /// <summary>The layout generator that draws the device, once one exists (<c>FET</c> for a transistor).</summary>
    public string? Layout { get; set; }

    /// <summary>What <see cref="Layout"/> draws the device on and with: its layers and the dimensions the documents fix
    /// (PK-6 R-pk6-3). Absent until the device has artwork.</summary>
    public ProcessDeviceArtwork? Artwork { get; set; }

    /// <summary>The kinds <see cref="Kind"/> may name.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["Fet", "SwitchFet", "Diode", "Passive"];
}

/// <summary>
/// The artwork of a <see cref="ProcessDevice"/>: the drawing layers a multi-finger transistor is made of, named as the layer
/// table names them, and the dimensions its documents fix as prose or as a fixed value rather than as a rule. A dimension
/// left out is taken from the design rules (a minimum width, an enclosure, a separation) and else from the smallest
/// feature, so a device drawn from rules alone is drawn at the minimums.
/// </summary>
public sealed class ProcessDeviceArtwork
{
    /// <summary>The gate layer: the fingers and the bus that feeds them from one side.</summary>
    public string Gate { get; set; } = "";

    /// <summary>The ohmic layer: the source and drain contacts between the fingers.</summary>
    public string Ohmic { get; set; } = "";

    /// <summary>The active layer the fingers cross (a mesa, an implant): one island under the whole device.</summary>
    public string Active { get; set; } = "";

    /// <summary>A recognition layer drawn over the device (a diode's marker), or absent.</summary>
    public string? Marker { get; set; }

    /// <summary>The gate length, µm. Absent: the gate layer's minimum width over the active layer.</summary>
    public double? GateLength { get; set; }

    /// <summary>A contact's width across the fingers, µm. Absent: the ohmic layer's minimum width, else three smallest
    /// features.</summary>
    public double? ContactWidth { get; set; }

    /// <summary>The space between a source and a drain contact, the gate centred in it, µm. Absent: the gate length plus
    /// twice the gate-to-ohmic separation rule, else plus two smallest features.</summary>
    public double? ContactGap { get; set; }

    /// <summary><c>Via</c> or <c>Airbridge</c>: how the sources reach ground when an instance does not say. Absent:
    /// <c>Via</c> when the process has a substrate via, else <c>Airbridge</c>.</summary>
    public string? Source { get; set; }

    /// <summary>The words <see cref="Source"/> may be.</summary>
    public static readonly IReadOnlyList<string> SourceKinds = ["Via", "Airbridge"];

    /// <summary>
    /// How the fingers are fed and the sources joined. <c>Bus</c> (absent): every finger fed from one gate bus, the sources
    /// strapped to a pad above and below the island. <c>Pads</c>: the outer sources ARE the pads (each with its substrate
    /// via in the <c>Via</c> variant, the inner sources too; joined by bridge-metal air bridges over the drains in the
    /// <c>Airbridge</c> variant), each finger fed from its own tab, and the drains leaving on the base metal on the far side.
    /// </summary>
    public string? Topology { get; set; }

    /// <summary>The words <see cref="Topology"/> may be.</summary>
    public static readonly IReadOnlyList<string> Topologies = ["Bus", "Pads"];

    /// <summary>The layer a finger's own pad (its tab, where the gate metal meets the base metal) and its far-end anchor
    /// are drawn on, or absent to draw them on <see cref="Gate"/>. Read by the <c>Pads</c> topology.</summary>
    public string? GateTab { get; set; }

    /// <summary>A layer every gate shape must lie under (an air-bridge lift that also protects the gate), drawn over each
    /// finger pair and its tabs, or absent. Read by the <c>Pads</c> topology.</summary>
    public string? GateCover { get; set; }

    /// <summary>True when the <c>Pads</c> topology is asked for.</summary>
    public bool IsPads => string.Equals(Topology, "Pads", StringComparison.Ordinal);
}

/// <summary>One instance parameter of a <see cref="ProcessDevice"/>, with the range its documents validate.</summary>
public sealed class ProcessDeviceParameter
{
    /// <summary>The parameter's name, as the documents spell it. Unique within the device.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The placed part's parameter it is checked against, when that is spelled differently — a published Model Composer
    /// device places its finger count as <c>N</c> whatever the documents call it. Absent: the same as <see cref="Name"/>.
    /// </summary>
    public string? Instance { get; set; }

    /// <summary>Its unit (<c>um</c>, <c>degC</c>), or absent for a count.</summary>
    public string? Unit { get; set; }

    /// <summary>The value an instance takes when placed.</summary>
    public double Default { get; set; }

    /// <summary>The smallest validated value.</summary>
    public double? Min { get; set; }

    /// <summary>The largest validated value.</summary>
    public double? Max { get; set; }

    /// <summary>The step between allowed values, counted from <see cref="Min"/> (2 for an even finger count from 2).</summary>
    public double? Step { get; set; }

    /// <summary>What the parameter means.</summary>
    public string? Description { get; set; }
}

/// <summary>The four process fields as one view, for the code that walks them.</summary>
public static class TechProcess
{
    /// <summary>True when the technology carries any of the four process fields.</summary>
    public static bool IsProcess(Technology tech)
        => tech.Sources is { Count: > 0 } || tech.Stated is { Count: > 0 }
        || tech.UncheckedRules is { Count: > 0 } || tech.Devices is { Count: > 0 };
}
