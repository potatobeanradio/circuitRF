using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Text;

namespace CircuitRF.Design.Schematic;

/// <summary>A parameter row a line-type swap set aside, whole: its expression and unit as written
/// (<see cref="EditableComponent.SwapRemembered"/>).</summary>
public readonly record struct RememberedParameter(string Expression, string Unit, bool ShowOnSchematic = true);

/// <summary>What a swap needs that the component does not carry.</summary>
/// <param name="Technology">The schematic's technology (<see cref="SchematicTechnology.Of"/>) — each line type
/// takes its own substrate from it; null is the models' standalone fallback board.</param>
/// <param name="FrequencyHz">F: the bench's top S-parameter frequency (<see cref="LineTypeSwap.BenchTopFrequencyHz"/>),
/// where a TLIN's Z and εeff are computed and a width is synthesised. 0 is the static line.</param>
/// <param name="GapMeters">A CPWG gap the user was ASKED for, used only when the component has neither a
/// measured nor a remembered one.</param>
/// <param name="AngleFrequencyHz">The frequency a TLIN's electrical length is stated at when the line it is made
/// from states none of its own (<see cref="LineEntryConversion.ReferenceFrequencyHz"/>); 0 falls back to
/// <paramref name="FrequencyHz"/>, and then to 1 GHz.</param>
public sealed record LineTypeSwapContext(Technology? Technology, double FrequencyHz = 0, double? GapMeters = null,
                                         double AngleFrequencyHz = 0);

/// <summary>What <see cref="LineTypeSwap.Swap"/> returns: the new component, or why there is none.</summary>
public sealed record LineTypeSwapResult
{
    public EditableComponent? Component { get; init; }
    public string? Refusal { get; init; }
    public bool Ok => Component is not null;

    /// <summary>Refused ONLY for want of a CPWG gap — the GUI asks for one and swaps again with
    /// <see cref="LineTypeSwapContext.GapMeters"/>; headless it stays a refusal naming G.</summary>
    public bool NeedsGap { get; init; }

    /// <summary>True when the new line's W was synthesised from a TLIN's Z — the status line says so.</summary>
    public bool WidthSynthesised { get; init; }

    /// <summary>Things worth saying: a synthesised width, substrate overrides set aside, a static TLIN.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Swap Line Type (brief-artsch-11, overview D19): one line type for another in place, among <see cref="LineKinds"/> or, for a
/// pair side by side, among <see cref="PairKinds"/>. Instance name, position,
/// wiring, flags and the artwork provenance are carried; W and L are held; Z0 follows from the new model. ONE
/// function, framework-free, so the GUI's context menu, the parameter editor's type combo and any later batch use
/// all swap the same way.
///
/// <para><b>Where a parameter comes from</b>, in order: the source's own row of that name (verbatim) → what an
/// earlier swap set aside (<see cref="EditableComponent.SwapRemembered"/>) → what was measured off the artwork →
/// derived (a CPWG gap asked for; a TLIN's Z/εeff computed from the source model at F; a width synthesised from a
/// TLIN's Z at F by the model the line calculator elaborates). Substrate values are never copied — each type takes
/// its own from the technology — so a stated per-instance override is carried only where the target has it.</para>
///
/// <para><b>COAX shares no dimension with a line on a board</b>, so a swap to it or from it holds the impedance instead: the
/// outer diameter, or the width, is the one that gives the line's own Z0.</para>
///
/// <para><b>Nothing is lost</b> (R-as11-3): a row the target lacks is set aside whole unless swapping straight
/// back would derive the very same text anyway — which is what makes a swap and its inverse the identity
/// without piling up memory a swap back would never use. Decided by running that inverse swap, not by a second
/// set of rules that could disagree with it.</para>
/// </summary>
public static class LineTypeSwap
{
    /// <summary>The single lines, in menu order.</summary>
    public static readonly IReadOnlyList<SymbolKind> LineKinds =
        [SymbolKind.Mlin, SymbolKind.Cpwg, SymbolKind.Cpw, SymbolKind.Slin, SymbolKind.Gslin, SymbolKind.Coax, SymbolKind.Tline];

    /// <summary>The pairs side by side, in menu order.</summary>
    public static readonly IReadOnlyList<SymbolKind> PairKinds =
        [SymbolKind.MCLine, SymbolKind.Cpwgclin, SymbolKind.Cpwclin, SymbolKind.Sclin, SymbolKind.Gsclin];

    /// <summary>The types a <paramref name="kind"/> swaps among, itself included; empty when it is none.</summary>
    public static IReadOnlyList<SymbolKind> KindsFor(SymbolKind kind) =>
        LineKinds.Contains(kind) ? LineKinds : PairKinds.Contains(kind) ? PairKinds : [];

    /// <summary>A single line.</summary>
    public static bool IsLineKind(SymbolKind kind) => LineKinds.Contains(kind);

    /// <summary>A line with ground copper beside it, which needs a gap to it.</summary>
    public static bool TakesGap(SymbolKind kind) =>
        kind is SymbolKind.Cpwg or SymbolKind.Cpw or SymbolKind.Gslin or SymbolKind.Cpwgclin or SymbolKind.Cpwclin or SymbolKind.Gsclin;

    /// <summary>A component the command is offered on: a built-in line or pair, not a cell instance.</summary>
    public static bool IsSwappable(EditableComponent? component) => component is { CellRef: null } && KindsFor(component.Symbol).Count > 0;

    /// <summary>The menu row and type-combo text for a line type.</summary>
    public static string MenuName(SymbolKind kind) => kind switch
    {
        SymbolKind.Mlin  => "Microstrip (MLIN)",
        SymbolKind.Cpwg  => "Grounded Coplanar (CPWG)",
        SymbolKind.Slin  => "Stripline (SLIN)",
        SymbolKind.Cpw   => "Coplanar, No Plane (CPW)",
        SymbolKind.Gslin => "Stripline, Coplanar Grounds (GSLIN)",
        SymbolKind.Coax  => "Coaxial (COAX)",
        SymbolKind.Tline => "Ideal Line (TLIN)",
        SymbolKind.MCLine   => "Microstrip (MCLIN)",
        SymbolKind.Cpwgclin => "Grounded Coplanar (CPWGCLIN)",
        SymbolKind.Cpwclin  => "Coplanar, No Plane (CPWCLIN)",
        SymbolKind.Sclin    => "Stripline (SCLIN)",
        SymbolKind.Gsclin   => "Stripline, Coplanar Grounds (GSCLIN)",
        _ => ComponentTypeRegistry.DisplayName(kind),
    };

    private const double DbPerNeper = 8.685889638065035;

    /// <summary>A TLIN's own rows — what it states that no physical line has.</summary>
    private static readonly HashSet<string> TlinOwn = new(StringComparer.Ordinal) { "Z", "E", "F", "A", "Eeff", "Ac", "Ad" };

    /// <summary>The geometry a TLIN's remembered values belong to: the line's W/L/G rows when they were set
    /// aside. A '@' is never in a parameter name, so these cannot collide with one.</summary>
    private const string TlinGeometryPrefix = "TLIN@";
    private static readonly string[] TlinGeometry = ["W", "L", "G", "Di", "Do"];

    /// <summary>A cable states its own dielectric and metal, under names a board's substrate has too. Set aside under a prefix, so
    /// neither is ever read as the other's.</summary>
    private static readonly string[] CoaxOwn = ["Di", "Do", "Er", "TanD", "Sigma", "Roughness", "Offset", .. CoaxMaterials.Rows];

    private static string Key(SymbolKind kind, string name) => kind == SymbolKind.Coax && CoaxOwn.Contains(name) ? CoaxMaterials.RememberedAs(name) : name;

    /// <summary>The field solver's switch and its etch, which every physical type has.</summary>
    private static readonly string[] FieldRows = [CircuitRF.Core.Devices.LineFields.Parameter, CircuitRF.Core.Devices.LineFields.EtchParameter];

    /// <summary>Per-instance substrate overrides each physical type has (the injection's own names).</summary>
    private static IReadOnlyList<string> SubstrateNames(SymbolKind kind) => kind switch
    {
        SymbolKind.Mlin or SymbolKind.MCLine => ["H", "T", "Er", "Sigma", "TanD", "Roughness", "Kth", .. FieldRows, .. CutoutRows],
        _ when PlanarLineSubstrateInjection.IsPlanarLineKind(kind) =>
            [.. PlanarLineSubstrateInjection.InjectedNames(kind), "Roughness", .. FieldRows, .. LineFieldInjection.HasCutout(kind) ? CutoutRows : []],
        _ => [],
    };

    private static readonly string[] CutoutRows = [CircuitRF.Core.Devices.LineFields.CutoutParameter, .. CircuitRF.Core.Devices.LineFields.UnderCutoutParameters];

    private static readonly HashSet<string> AllSubstrateNames =
        new(LineKinds.Concat(PairKinds).SelectMany(SubstrateNames), StringComparer.Ordinal);

    /// <summary>The highest frequency the schematic's S-parameter analyses sweep, or 0 when there is none (or
    /// none that evaluates without the design's variables) — F for a swap, and the impedance readout's F.</summary>
    public static double BenchTopFrequencyHz(SchematicEditModel model)
    {
        double top = 0;
        foreach (var a in model.Analyses)
        {
            if (a is not SParameterAnalysis sp) continue;
            try { foreach (double f in sp.Expand()) if (f > top && double.IsFinite(f)) top = f; }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException) { }
        }
        return top;
    }

    /// <summary>
    /// <paramref name="component"/> as a <paramref name="toType"/> line — a NEW component (the input is not
    /// touched), or a refusal. One undo step in the GUI replaces the old state with this one.
    /// </summary>
    public static LineTypeSwapResult Swap(EditableComponent component, SymbolKind toType, LineTypeSwapContext context)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(context);
        return Swap(component, toType, context, remember: true);
    }

    private static LineTypeSwapResult Swap(EditableComponent comp, SymbolKind to, LineTypeSwapContext ctx, bool remember)
    {
        string name = comp.InstanceName;
        SymbolKind from = comp.Symbol;
        if (!IsSwappable(comp))
            return Refused($"'{name}' is not a line. Swap Line Type takes {Names([.. LineKinds, .. PairKinds])}.");
        if (!KindsFor(from).Contains(to))
            return Refused($"'{name}' cannot become {ComponentTypeRegistry.DisplayName(to)}. It swaps to {Names([.. KindsFor(from).Where(k => k != from)])}.");
        if (from == to)
            return Refused($"'{name}' is already {ComponentTypeRegistry.DisplayName(to)}.");

        var notes = new List<string>();
        var left = new SortedDictionary<string, RememberedParameter>(comp.SwapRemembered, StringComparer.Ordinal);
        string lengthUnit = Find(comp.Parameters, "W")?.Unit is { Length: > 0 } wu ? wu
                          : Find(comp.Parameters, "L")?.Unit is { Length: > 0 } lu ? lu
                          : MicrostripSubstrateInjection.LengthUnitFor(ctx.Technology);

        var built = to == SymbolKind.Tline
            ? TlinRows(comp, ctx, left, notes)
            : to == SymbolKind.Coax ? CoaxRows(comp, ctx, left, lengthUnit, notes)
            : PhysicalRows(comp, to, ctx, left, lengthUnit, notes);
        if (built.Refusal is not null)
            return new LineTypeSwapResult { Refusal = built.Refusal, NeedsGap = built.NeedsGap };
        var rows = built.Rows!;

        // The rows the target has that the source stated beyond its own geometry: a substrate override the
        // target also takes, and anything artwork-only (a footprint), which no line type owns.
        var targetSubstrate = SubstrateNames(to);
        bool Has(string source) => rows.Any(r => Key(to, r.Name) == Key(from, source));
        foreach (var p in comp.Parameters)
        {
            if (Has(p.Name)) continue;
            if (ArtworkParameters.IsArtworkOnly(p.Name) || targetSubstrate.Contains(Key(from, p.Name))) rows.Add(p.Clone());
        }
        foreach (var n in targetSubstrate)
            if (!rows.Any(r => r.Name == n) && left.Remove(n, out var kept))
                rows.Add(Restored(n, kept, IsLengthName(n) ? UnitDimension.Length : UnitDimension.None));

        var result = comp.Clone();
        result.Symbol = to;
        result.Parameters.Clear();
        result.Parameters.AddRange(rows);
        // Label offsets past the type and the name are per PARAMETER row; the rows changed, so they reset.
        while (result.LabelOffsets.Count > 2) result.LabelOffsets.RemoveAt(result.LabelOffsets.Count - 1);
        result.FromArtwork = comp.FromArtwork;
        result.ArtworkAnchor.AddRange(comp.ArtworkAnchor);
        foreach (var (k, v) in comp.ArtworkMeasured) result.ArtworkMeasured[k] = v;
        foreach (var (k, v) in left) result.SwapRemembered[k] = v;

        if (!remember)
            return new LineTypeSwapResult { Component = result, WidthSynthesised = built.Synthesised, Notes = notes };

        // R-as11-3: set aside what the target has no row for — unless the swap straight back derives the same
        // text, in which case remembering it would only be memory nothing reads.
        var dropped = comp.Parameters
            .Where(p => p.Expression.Trim().Length > 0 && !Has(p.Name))
            .ToList();
        if (dropped.Count > 0)
        {
            var back = Swap(result, from, ctx with { GapMeters = null }, remember: false).Component;
            foreach (var p in dropped)
            {
                var again = back?.Parameters.FirstOrDefault(r => r.Name == p.Name);
                if (again is not null && again.Expression == p.Expression && again.Unit == p.Unit) continue;
                result.SwapRemembered[Key(from, p.Name)] = new RememberedParameter(p.Expression, p.Unit, p.ShowOnSchematic);
            }
            // A TLIN's Z and εeff are for the line it was: tie them to the geometry they now sit beside, so a swap
            // back after the width is edited computes rather than restoring a stale impedance.
            if (from == SymbolKind.Tline && result.SwapRemembered.Keys.Any(TlinOwn.Contains))
                foreach (var g in TlinGeometry)
                    if (Find(result.Parameters, g) is { } r)
                        result.SwapRemembered[TlinGeometryPrefix + g] = new RememberedParameter(r.Expression, r.Unit);

            var setAside = dropped.Where(p => AllSubstrateNames.Contains(Key(from, p.Name))).Select(p => p.Name).ToList();
            if (setAside.Count > 0)
                notes.Add($"'{name}' stated {string.Join(", ", setAside)}, which {ComponentTypeRegistry.DisplayName(to)} does not take; "
                        + "set aside, and restored on a swap back.");
        }

        return new LineTypeSwapResult { Component = result, WidthSynthesised = built.Synthesised, Notes = notes };
    }

    private sealed record Built(List<EditableParameter>? Rows, string? Refusal, bool NeedsGap = false, bool Synthesised = false);

    private static string Names(IReadOnlyList<SymbolKind> kinds) =>
        string.Join(", ", kinds.SkipLast(1).Select(k => ComponentTypeRegistry.DisplayName(k))) + " or " + ComponentTypeRegistry.DisplayName(kinds[^1]);

    // ── the lines on a board ──────────────────────────────────────────────────────────────────────────────

    private static Built PhysicalRows(EditableComponent comp, SymbolKind to, LineTypeSwapContext ctx,
        SortedDictionary<string, RememberedParameter> left, string lengthUnit, List<string> notes)
    {
        string name = comp.InstanceName;
        var src = comp.Parameters;
        var template = ComponentTypeRegistry.DefaultParameters(to, 2);
        var rows = new List<EditableParameter>();
        foreach (var t in template)
            if (t.Name is "SignalLayer" or "GroundReference")
                rows.Add(Carried(src, left, t) ?? FromTemplate(t, t.Expression, t.Unit));

        string? Layer(string n) => Find(rows, n)?.Expression is { Length: > 0 } s ? s.Trim('"') : null;

        // A stripline the stackup cannot give two planes is the injection's own refusal, and nothing changes.
        if (PlanarLineSubstrateInjection.IsStripline(to) && ctx.Technology is not null
            && PlanarLineSubstrateInjection.Build(ctx.Technology, to, Layer("SignalLayer"), null).Refusal is { } slinRefusal)
            return new Built(null, $"'{name}' cannot be a stripline: {slinRefusal}.");

        // G first: a synthesised width needs it.
        double? gM = null;
        EditableParameter? gRow = null;
        if (TakesGap(to))
        {
            var t = template.First(p => p.Name == "G");
            gRow = Carried(src, left, t);
            if (gRow is null && MeasuredGap(comp) is { } measured)
                gRow = FromTemplate(t, Fmt(measured / Scale(lengthUnit)), lengthUnit);
            if (gRow is null && ctx.GapMeters is { } asked && asked > 0)
                gRow = FromTemplate(t, Fmt(asked / Scale(lengthUnit)), lengthUnit);
            if (gRow is null)
                return new Built(null, $"'{name}' has no measured or earlier gap, and {ComponentTypeRegistry.DisplayName(to)} needs one: state G.", NeedsGap: true);
            gM = Si(gRow);
        }

        // A cable's own Er, TanD and Sigma are not the board's
        var stated = comp.Symbol == SymbolKind.Coax ? [] : StatedSubstrate(src, to);
        LineCalcModel? ModelAt(double wM) =>
            LineModel(to, wM, gM, Layer("SignalLayer"), Layer("GroundReference"), stated, ctx.Technology, ctx.FrequencyHz).Model;

        // W: held; else remembered; else measured off the artwork; else synthesised from the TLIN's Z at F.
        var wTemplate = template.First(p => p.Name == "W");
        var wRow = Carried(src, left, wTemplate);
        if (wRow is null && comp.ArtworkMeasured.TryGetValue("W", out double wMeasured) && wMeasured > 0)
            wRow = FromTemplate(wTemplate, Fmt(wMeasured / Scale(lengthUnit)), lengthUnit);
        bool synthesised = false;
        if (wRow is null)
        {
            if (TakesGap(to) && gM is null)
                return new Built(null, $"'{name}': G is an expression, so no width can be synthesised for it. Enter a number in G.");
            if (Impedance(comp, ctx) is not { } z || !(z > 0))
                return new Built(null, $"'{name}' has no W to keep and its Z is not a plain number, so no width can be synthesised. State Z as a number.");
            if (ModelAt(1e-3) is not { } probe)
                return new Built(null, $"'{name}': the {ComponentTypeRegistry.DisplayName(to)} model could not be built on this technology.");
            var reporter = new MicrostripValidityReporter(name);
            double hScale = Math.Max(1e-6, stated.Concat(InjectedSubstrate(to, Layer("SignalLayer"), Layer("GroundReference"), ctx.Technology))
                .Where(a => a.Name is "H" or "H1" or "H2").Select(a => NumericText.TryParseDouble(a.Expression, out double v) ? v : 0)
                .DefaultIfEmpty(ComponentModelFactory.DefaultSubstrateHMeters).Min());
            double w = PlanarLineSynthesis.SynthesizeWidth(x => ModelAt(x)?.Line.Z0 ?? double.NaN, z, hScale, probe.Component, reporter);
            var refusal = reporter.Drain();
            if (refusal.Count > 0)
                return new Built(null, $"'{name}': {string.Join(" ", refusal.Select(m => m.Message))}");
            wRow = FromTemplate(wTemplate, Fmt(w / Scale(lengthUnit)), lengthUnit);
            synthesised = true;
            notes.Add($"'{name}': W was synthesised for Z = {Fmt(z)} Ω{(ctx.FrequencyHz > 0 ? " at " + Ghz(ctx.FrequencyHz) : " (static)")}.");
        }

        var (lRow, why) = LengthRow(comp, ctx, left, template.First(p => p.Name == "L"), lengthUnit, f =>
            Si(wRow) is { } wM ? LineModel(to, wM, gM, Layer("SignalLayer"), Layer("GroundReference"), stated, ctx.Technology, f).Model?.Line.Eeff : null);
        if (lRow is null) return new Built(null, why);

        // The registry's order: W, (S), (G), L, then the layer choices.
        var ordered = new List<EditableParameter>();
        foreach (var t in template)
            ordered.Add(t.Name switch
            {
                "W" => wRow,
                "G" => gRow!,
                "L" => lRow,
                "S" => Carried(src, left, t) ?? FromTemplate(t, t.Expression, t.Unit),
                _ => rows.First(r => r.Name == t.Name),
            });
        return new Built(ordered, null, Synthesised: synthesised);
    }

    /// <summary>The impedance a line on a board and a cable, or an ideal line, have in common: the source's Z, or its model's Z0.</summary>
    private static double? Impedance(EditableComponent comp, LineTypeSwapContext ctx) =>
        comp.Symbol == SymbolKind.Tline ? Si(Find(comp.Parameters, "Z")) : ModelOf(comp, ctx.Technology, ctx.FrequencyHz).Model?.Line.Z0;

    // ── COAX ──────────────────────────────────────────────────────────────────────────────────────────

    private static Built CoaxRows(EditableComponent comp, LineTypeSwapContext ctx, SortedDictionary<string, RememberedParameter> left,
        string lengthUnit, List<string> notes)
    {
        string name = comp.InstanceName;
        var template = ComponentTypeRegistry.DefaultParameters(SymbolKind.Coax, 2);
        EditableParameter? Kept(DefaultParam t) => left.Remove(Key(SymbolKind.Coax, t.Name), out var kept) ? Restored(t.Name, kept, t.Dimension) : null;
        var rows = template.Where(t => t.Name is not ("L" or "Do")).ToDictionary(t => t.Name, t => Kept(t) ?? FromTemplate(t, t.Expression, t.Unit));

        // A cable of a named material states no numbers for it; what was typed before the name stays set aside
        foreach (string row in new[] { CoaxMaterials.Dielectric, CoaxMaterials.Conductor })
            if (rows[row].Expression.Trim().Length > 0)
                foreach (string n in CoaxMaterials.Replaces(row))
                {
                    if (comp.SwapRemembered.TryGetValue(Key(SymbolKind.Coax, n), out var typed)) left[Key(SymbolKind.Coax, n)] = typed;
                    rows.Remove(n);
                }
        double? Er()
        {
            if (rows.TryGetValue("Er", out var stated)) return Si(stated);
            var probe = new EditableComponent { Symbol = SymbolKind.Coax };
            probe.Parameters.AddRange(rows.Values);
            return CoaxMaterials.InNumbers(probe, ctx.Technology, null).Component is { } n ? Si(Find(n.Parameters, "Er")) : null;
        }

        var outer = template.First(t => t.Name == "Do");
        var doRow = Kept(outer);
        bool sized = doRow is null;
        if (doRow is null)
        {
            if (Impedance(comp, ctx) is not { } z || !(z > 0))
                return new Built(null, $"'{name}': its Z0 is not a plain number, so no cable can be sized for it. Enter numbers in its dimensions.");
            if (Si(rows["Di"]) is not { } di || Er() is not { } er)
                return new Built(null, $"'{name}': the cable's Di or Er is an expression, so its Do cannot be sized.");
            double d = di * Math.Exp(2 * Math.PI * z * Math.Sqrt(er) / PlanarLineLoss.Eta0);
            doRow = FromTemplate(outer, Fmt(d / Scale(rows["Di"].Unit)), rows["Di"].Unit);
            notes.Add($"'{name}': Do was sized for Z = {Fmt(z)} Ω.");
        }
        rows["Do"] = doRow;

        var (lRow, why) = LengthRow(comp, ctx, left, template.First(t => t.Name == "L"), lengthUnit, _ => Er());
        if (lRow is null) return new Built(null, why);
        rows["L"] = lRow;
        var ordered = template.Where(t => rows.ContainsKey(t.Name)).Select(t => rows[t.Name]).ToList();
        if (left.Remove(Key(SymbolKind.Coax, "Roughness"), out var rough)) ordered.Add(Restored("Roughness", rough, UnitDimension.Length));
        return new Built(ordered, null, Synthesised: sized);
    }

    /// <summary>L: held; else the source's E converted at its F, with its own εeff or, when it has none, the new line's
    /// (<paramref name="eeffOfNew"/> of the frequency).</summary>
    private static (EditableParameter? Row, string? Refusal) LengthRow(EditableComponent comp, LineTypeSwapContext ctx,
        SortedDictionary<string, RememberedParameter> left, DefaultParam lTemplate, string lengthUnit, Func<double, double?> eeffOfNew)
    {
        string name = comp.InstanceName;
        var src = comp.Parameters;
        var lRow = Carried(src, left, lTemplate);
        if (lRow is null)
        {
            if (Si(Find(src, "E")) is not { } eRad)
                return (null, $"'{name}' has neither L nor a numeric E, so its length is unknown. State L or E as a number.");
            double fHz = Si(Find(src, "F")) ?? 1e9;
            double? eeff = left.TryGetValue("Eeff", out var re) && NumericText.TryParseDouble(re.Expression, out double rv) ? rv
                         : comp.ArtworkMeasured.TryGetValue("Eeff", out double me) ? me : null;
            if (comp.Symbol != SymbolKind.Tline)
            {
                // A planar line stating its length electrically: the length is ITS OWN line's at F, held as every
                // other swap between planar lines holds L — not the new line's, which would hold the angle instead.
                if (ModelOf(comp, ctx.Technology, fHz) is not { Model: { } own })
                    return (null, $"'{name}': its width is not a plain number, so E cannot be converted to a length. Enter a number in W.");
                eeff = own.Line.Eeff;
            }
            if (eeff is null)
            {
                if (eeffOfNew(fHz) is not { } own)
                    return (null, $"'{name}': W is an expression, so E cannot be converted to a length. Enter a number in W.");
                eeff = own;
            }
            double lM = eRad * MicrostripLoss.SpeedOfLight / (2 * Math.PI * fHz * Math.Sqrt(eeff.Value));
            lRow = FromTemplate(lTemplate, Fmt(lM / Scale(lengthUnit)), lengthUnit);
        }
        return (lRow, null);
    }

    // ── TLIN ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The TLIN a planar line is. <b>The angle form</b> — Z and E at F, the line's loss at F as A — because that is
    /// how a TLIN is read and what the Smith Chart takes (designer feedback round 21; until then the swap wrote the
    /// physical form, L with Eeff, and the angle had to be worked out by hand). F is the line's own when it states
    /// its length electrically, else <see cref="LineTypeSwapContext.AngleFrequencyHz"/>, else the bench frequency,
    /// else 1 GHz; Z, εeff and the loss are the model's at that same F. Two cases keep the physical form: an L that
    /// is not a plain number (an expression has no angle until run time), and a TLIN an earlier swap set aside in
    /// the physical form, which comes back as it was.
    /// </summary>
    private static Built TlinRows(EditableComponent comp, LineTypeSwapContext ctx,
        SortedDictionary<string, RememberedParameter> left, List<string> notes)
    {
        string name = comp.InstanceName;
        var src = comp.Parameters;
        var lSource = Find(src, "L");
        var eSource = lSource is null ? Find(src, "E") : null;
        if (lSource is null && eSource is null)
            return new Built(null, $"'{name}' has neither L nor E.");
        double? eStated = eSource is null ? null : Si(eSource);
        if (eSource is not null && eStated is null)
            return new Built(null, $"'{name}': E is not a plain number, so its Z cannot be computed at its F. Enter a number in E.");

        double f = eSource is not null ? Si(Find(src, "F")) ?? 1e9
                 : ctx.AngleFrequencyHz > 0 ? ctx.AngleFrequencyHz
                 : ctx.FrequencyHz;
        double? lM = eStated is not null ? null : Si(lSource);
        bool angleForm = eStated is not null || lM is not null;
        if (angleForm && !(f > 0))
        {
            f = 1e9;
            notes.Add($"'{name}': nothing states a frequency, so E is the line's electrical length at 1 GHz.");
        }

        var (model, why) = ModelOf(comp, ctx.Technology, f);
        if (model is null) return new Built(null, why);
        var p = model.Line;

        List<EditableParameter> PhysicalForm()
        {
            var physical = new List<EditableParameter>
            {
                Row("Z", Fmt(p.Z0), "Ω", UnitDimension.Resistance, true),
                lSource!.Clone(),
                Row("Eeff", Fmt(p.Eeff), "", UnitDimension.None, true),
            };
            if (f > 0)
            {
                physical.Add(Row("F", Fmt(f / 1e9), "GHz", UnitDimension.Frequency, true));
                physical.Add(Row("Ac", Fmt(p.ConductorLossNpPerM * DbPerNeper), "", UnitDimension.None, false));
                physical.Add(Row("Ad", Fmt(p.DielectricLossNpPerM * DbPerNeper), "", UnitDimension.None, false));
            }
            else
                notes.Add($"'{name}': no S-parameter analysis states a frequency, so Z and Eeff are the static line's and the TLIN is lossless.");
            return physical;
        }

        List<EditableParameter> rows;
        if (!angleForm)
            rows = PhysicalForm();
        else
        {
            double length = lM ?? PlanarLineAngle.LengthMeters(p.Eeff, eStated!.Value, f);
            rows =
            [
                Row("Z", Fmt(p.Z0), "Ω", UnitDimension.Resistance, true),
                eSource?.Clone() ?? Row("E", Fmt(PlanarLineAngle.AngleRad(p.Eeff, length, f) * 180.0 / Math.PI), "deg", UnitDimension.Angle, true),
                Find(src, "F") is { } fRow && eSource is not null ? fRow.Clone() : Row("F", Fmt(f / 1e9), "GHz", UnitDimension.Frequency, true),
            ];
            double aDb = (p.ConductorLossNpPerM + p.DielectricLossNpPerM) * DbPerNeper * length;
            if (aDb > 0) rows.Add(Row("A", Fmt(aDb), "", UnitDimension.None, false));
        }

        // What an earlier swap from a TLIN set aside comes back — only onto the geometry it was set aside beside.
        var own = left.Keys.Where(TlinOwn.Contains).ToList();
        if (own.Count > 0)
        {
            bool sameLine = TlinGeometry.All(g =>
            {
                var row = Find(src, g);
                bool had = left.TryGetValue(TlinGeometryPrefix + g, out var at);
                return had ? row is not null && row.Expression == at.Expression && row.Unit == at.Unit : row is null;
            });
            if (sameLine)
            {
                if (left.ContainsKey("E"))
                {
                    // The angle form it was: Z, E, F and A, whichever it stated.
                    var angle = new List<EditableParameter>();
                    foreach (var (n, unit, dim, show) in new[]
                    {
                        ("Z", "Ω", UnitDimension.Resistance, true), ("E", "deg", UnitDimension.Angle, true),
                        ("F", "GHz", UnitDimension.Frequency, true), ("A", "", UnitDimension.None, false),
                    })
                    {
                        if (left.TryGetValue(n, out var kept)) angle.Add(Restored(n, kept, dim));
                        else if (n is "Z" or "F" && Find(rows, n) is { } computed) angle.Add(computed);
                    }
                    rows = angle;
                }
                else
                {
                    // The physical form it was.
                    if (angleForm && lSource is not null) rows = PhysicalForm();
                    for (int i = 0; i < rows.Count; i++)
                        if (left.TryGetValue(rows[i].Name, out var kept))
                            rows[i] = Restored(rows[i].Name, kept, rows[i].Dimension);
                }
            }
            else
                notes.Add($"'{name}': the TLIN values set aside earlier were for another width or length; Z and Eeff are computed for the line as it is.");
            foreach (var n in own) left.Remove(n);
        }
        foreach (var g in TlinGeometry) left.Remove(TlinGeometryPrefix + g);
        return new Built(rows, null);
    }

    // ── the model, as the line calculator elaborates it ─────────────────────────────────────────────────

    /// <summary>The <paramref name="kind"/> line at width <paramref name="wM"/> on the substrate its extraction
    /// injects (after the instance's stated overrides, which the injection supersedes exactly as it does in a
    /// run), elaborated and asked for its line parameters at <paramref name="freqHz"/> —
    /// <see cref="LineCalculator.ModelAt"/>, so this, the line calculator and a run read one model.</summary>
    private static (LineCalcModel? Model, string? Refusal) LineModel(SymbolKind kind, double wM, double? gM,
        string? signalLayer, string? groundReference, IReadOnlyList<ParameterAssignment> stated, Technology? tech, double freqHz)
    {
        if (PlanarLineSubstrateInjection.IsStripline(kind) && tech is not null
            && PlanarLineSubstrateInjection.Build(tech, kind, signalLayer, null).Refusal is { } refusal)
            return (null, refusal);
        var substrate = new List<ParameterAssignment>(stated);
        substrate.AddRange(InjectedSubstrate(kind, signalLayer, groundReference, tech));
        if (LineFieldInjection.IsOn(kind, stated.FirstOrDefault(o => o.Name == FieldRows[0])?.Expression))
            substrate.AddRange(LineFieldInjection.Build(tech, kind, signalLayer, groundReference, n => substrate.Any(o => o.Name == n)));
        string component = ComponentTypeRegistry.EngineReference(kind);
        return LineCalculator.ModelAt(component, wM, gM, substrate, freqHz);
    }

    /// <summary>
    /// A placed single line, TLIN aside, as the model a run elaborates — its own dimensions, layer choices and stated
    /// overrides on <paramref name="tech"/> — asked for its line parameters at <paramref name="freqHz"/>; null with
    /// the reason when W or G is not a plain number or the substrate refuses.
    /// </summary>
    public static (LineCalcModel? Model, string? Refusal) ModelOf(EditableComponent comp, Technology? tech, double freqHz)
    {
        ArgumentNullException.ThrowIfNull(comp);
        var src = comp.Parameters;
        if (comp.Symbol == SymbolKind.Tline || !IsLineKind(comp.Symbol))
            return (null, $"'{comp.InstanceName}' is not a microstrip, coplanar, stripline or coaxial line.");
        if (comp.Symbol == SymbolKind.Coax)
        {
            var (numbers, refused) = CoaxMaterials.InNumbers(comp, tech, null);
            if (numbers is null) return (null, $"'{comp.InstanceName}': {refused}.");
            src = numbers.Parameters;
            if (src.FirstOrDefault(p => CoaxOwn.Contains(p.Name) && Si(p) is null) is { } text)
                return (null, $"'{comp.InstanceName}': {text.Name} is not a plain number. Enter a number in {text.Name}.");
            var cable = src.Where(p => CoaxOwn.Contains(p.Name)).Select(p => new ParameterAssignment(p.Name, Si(p)!.Value.ToString("R", CultureInfo.InvariantCulture)));
            return LineCalculator.ModelAt(ComponentTypeRegistry.EngineReference(SymbolKind.Coax), Si(Find(src, "Di")) ?? 0, [.. cable, new("L", "1e-3")], freqHz);
        }
        if (Si(Find(src, "W")) is not { } wM)
            return (null, $"'{comp.InstanceName}': W is not a plain number. Enter a number in W.");
        double? gM = null;
        if (TakesGap(comp.Symbol) && (gM = Si(Find(src, "G"))) is null)
            return (null, $"'{comp.InstanceName}': G is not a plain number. Enter a number in G.");
        string? Layer(string n) => Find(src, n)?.Expression is { Length: > 0 } s ? s.Trim('"') : null;
        return LineModel(comp.Symbol, wM, gM, Layer("SignalLayer"), Layer("GroundReference"),
                         StatedSubstrate(src, comp.Symbol), tech, freqHz);
    }

    private static IReadOnlyList<ParameterAssignment> InjectedSubstrate(SymbolKind kind, string? signalLayer, string? groundReference, Technology? tech)
        => kind == SymbolKind.Mlin
            ? MicrostripSubstrateInjection.BuildOverrides(tech, out _, signalLayer, groundReference)
            : PlanarLineSubstrateInjection.Build(tech, kind, signalLayer, PlanarLineSubstrateInjection.TakesGroundReference(kind) ? groundReference : null).Overrides;

    /// <summary>The instance's own numeric substrate overrides the <paramref name="kind"/> model takes, in SI.</summary>
    private static IReadOnlyList<ParameterAssignment> StatedSubstrate(IReadOnlyList<EditableParameter> ps, SymbolKind kind)
        => [.. SubstrateNames(kind).Select(n => (n, v: Si(Find(ps, n)))).Where(t => t.v is not null)
                                   .Select(t => new ParameterAssignment(t.n, t.v!.Value.ToString("R", CultureInfo.InvariantCulture))),
            // the switch is a word, not a number
            .. LineFieldInjection.IsOn(kind, Find(ps, FieldRows[0])?.Expression) ? [new ParameterAssignment(FieldRows[0], "yes")] : Array.Empty<ParameterAssignment>()];

    // ── R-as11-4: discontinuities stay what they are ──────────────────────────────────────────────────

    /// <summary>
    /// One note per MBEND, MTEE, MCROSS or MTAPER sharing a net with a line swapped to anything but a microstrip:
    /// those have no CPWG/SLIN/TLIN counterpart (D18) and stay as they are. Empty when the extraction fails —
    /// a note is not worth refusing a swap over.
    /// </summary>
    public static IReadOnlyList<string> DiscontinuityNotes(SchematicEditModel model, IEnumerable<string> swappedInstanceNames, SymbolKind toType)
    {
        if (toType is SymbolKind.Mlin or SymbolKind.MCLine) return [];
        TestBench tb;
        try { tb = NetExtractor.Extract(model).TestBench; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or IOException)
        { return []; }

        var names = new HashSet<string>(swappedInstanceNames, StringComparer.Ordinal);
        var nets = tb.Instances.Where(i => names.Contains(i.InstanceName))
                     .SelectMany(i => i.NetBindings).Where(n => n != "0").ToHashSet(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var inst in tb.Instances)
        {
            string? what = inst.Reference.ToUpperInvariant() switch
            {
                "MBEND" => "bend", "MTEE" => "tee", "MCROSS" => "cross", "MTAPER" => "taper", _ => null,
            };
            if (what is not null && inst.NetBindings.Any(nets.Contains))
                notes.Add($"{inst.Reference.ToUpperInvariant()} {inst.InstanceName} stays a microstrip {what}.");
        }
        return notes;
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────

    private static LineTypeSwapResult Refused(string why) => new() { Refusal = why };

    private static EditableParameter? Find(IEnumerable<EditableParameter> ps, string name) => ps.FirstOrDefault(p => p.Name == name);

    /// <summary>The source's row of the template's name, verbatim; else one an earlier swap set aside (consumed).</summary>
    private static EditableParameter? Carried(IReadOnlyList<EditableParameter> src, SortedDictionary<string, RememberedParameter> left, DefaultParam t)
    {
        if (Find(src, t.Name) is { } own) { left.Remove(t.Name); return own.Clone(); }
        return left.Remove(t.Name, out var kept) ? Restored(t.Name, kept, t.Dimension) : null;
    }

    private static EditableParameter Restored(string name, RememberedParameter kept, UnitDimension dim)
        => Row(name, kept.Expression, kept.Unit, dim, kept.ShowOnSchematic);

    private static EditableParameter FromTemplate(DefaultParam t, string expression, string unit)
        => Row(t.Name, expression, unit, t.Dimension, t.ShowOnSchematic);

    private static EditableParameter Row(string name, string expr, string unit, UnitDimension dim, bool show)
        => new() { Name = name, Expression = expr, Unit = unit, ShowOnSchematic = show, Dimension = dim };

    private static bool IsLengthName(string n) => n is "H" or "H1" or "H2" or "T" or "Roughness" or "Etch" or "Cutout" or "CutoutH";

    /// <summary>The mean of the measured side gaps, metres — either alone when only one was measured.</summary>
    private static double? MeasuredGap(EditableComponent comp)
    {
        var gaps = new[] { "GapLeft", "GapRight" }
            .Select(k => comp.ArtworkMeasured.TryGetValue(k, out double v) && v > 0 ? v : (double?)null)
            .OfType<double>().ToList();
        return gaps.Count > 0 ? gaps.Average() : null;
    }

    /// <summary>A row's value in base SI, its unit applied; null when it is absent or not a plain number.</summary>
    private static double? Si(EditableParameter? p)
    {
        if (p is null || !NumericText.TryParseDouble(p.Expression.Trim(), out double raw)) return null;
        if (p.Unit.Length == 0) return raw;
        return Units.Scale(UnitNormalizer.ToEngineUnit(p.Unit)) is { } s ? raw * s : null;
    }

    private static double Scale(string unit) => Units.Scale(UnitNormalizer.ToEngineUnit(unit)) ?? 1e-3;

    /// <summary>A derived value: nine significant figures, which is past every model's own accuracy and short
    /// enough to read — and deterministic, which is what lets a swap back recognise its own derivation.</summary>
    private static string Fmt(double v) => v.ToString("G9", CultureInfo.InvariantCulture);

    private static string Ghz(double hz) => (hz / 1e9).ToString("0.###", CultureInfo.InvariantCulture) + " GHz";
}
