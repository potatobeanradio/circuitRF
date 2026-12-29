using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Core.Matching;
using CircuitRF.WBond;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.Workspace;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Footprints;
namespace CircuitRF.Design.Schematic;

// `CircuitRF.Design.Symbol` is BOTH a namespace and, inside it, the type `Symbol`
// (SymbolModel.cs). From a sibling `CircuitRF.Design.*` namespace, C# name lookup finds the
// NAMESPACE first (spec 7.8.1 checks "is I the name of a namespace in N" before any
// using-alias), so bare `Symbol` is CS0118 here and no compilation-unit `using` can fix it.
// A using-alias placed INSIDE the namespace declaration is checked while N is still this
// namespace, and does. See src/Design/RESOLVED.md.
using Symbol = global::CircuitRF.Design.Symbol.Symbol;

// ──────────────────────────────────────────────────────────────────────────────
//  Editable schematic model — Phase 6d.
//  Mutable state for a schematic being edited. Framework-free (no Avalonia).
//  Commands mutate this model and call NotifyChanged(); the SchematicViewModel
//  rebuilds the immutable SchematicModel render snapshot on each change.
// ──────────────────────────────────────────────────────────────────────────────

/// <summary>A single named parameter on a component.</summary>
public sealed class EditableParameter
{
    public string Name            { get; set; } = "";
    /// <summary>Raw expression string (e.g. "1/(w0^2*C)") — not yet evaluated.</summary>
    public string Expression      { get; set; } = "";
    /// <summary>Unit string (e.g. "nH", "pF", "Ω"). Empty when dimensionless.</summary>
    public string Unit            { get; set; } = "";
    public bool   ShowOnSchematic { get; set; } = true;
    /// <summary>Physical dimension — drives the closed Unit ComboBox options.</summary>
    public UnitDimension Dimension { get; set; } = UnitDimension.None;

    public EditableParameter Clone() => new()
    {
        Name = Name, Expression = Expression, Unit = Unit, ShowOnSchematic = ShowOnSchematic,
        Dimension = Dimension,
    };
}

/// <summary>
/// Per-symbol port definitions (local coordinates, 100 units = 1 grid square).
/// Matches the rendering geometry in SchematicSymbols.cs.
/// Port indices are 0-based internally; they map to 1-based user-facing port numbers
/// following the port-index convention in project-file-formats.md.
///
/// For variadic-port types (ZPort, Sdd) the portCount overload must be used; the
/// single-argument overload falls back to portCount=2 for those types.
/// </summary>
public static class SymbolPortDefs
{
    /// <summary>Convenience overload; uses <see cref="DefaultPortCount"/> for variadic types.</summary>
    public static (string Name, float LocalX, float LocalY)[] For(SymbolKind kind)
        => For(kind, DefaultPortCount(kind));

    /// <summary>The pin count a kind is asked at when no count is given: 2, which every variadic kind but one reads as
    /// its default; MCLA's default array's (interdigital, tapped, three strips: 1, 2, E1-E3), since a count of 2 is a real
    /// array of its own (a via-less pseudo-interdigital one), so the default part, its catalogue symbol and its
    /// generator's default artwork agree.</summary>
    public static int DefaultPortCount(SymbolKind kind) => kind switch
    {
        SymbolKind.Mcla   => CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.DefaultPinCount,
        SymbolKind.MShape => 1,   // drawn metal's default part: one pin (brief-pcd-0 §4.3)
        _                 => 2,
    };

    /// <summary>
    /// Returns port definitions for the given kind and (for variadic types) port count.
    /// ZPort and Sdd generate 2N pins as differential ± pairs — same generator.
    /// Pin index order: pin[2(p-1)] = "p+", pin[2(p-1)+1] = "p-".
    /// </summary>
    public static (string Name, float LocalX, float LocalY)[] For(SymbolKind kind, int portCount)
    {
        // A resistive pad: VARIADIC on the PIN count, its form's own layout (LumpedPlan.PadForPins). A lumped MWPD, MBLC, MRRC
        // or MCBL is NOT answered here: its count does not name it (MWPD's T and six-section ring both have fifteen pins), so
        // its pins come from the part itself, For(EditableComponent); a count alone is always the distributed part's.
        if (Lumped(kind, portCount) is { } lumped) return LumpedPins(lumped);
        switch (kind)
        {
            case SymbolKind.Var:     return [];
            case SymbolKind.Meas:    return [];
            case SymbolKind.Mutual:  return [];
            // wBond: every pin comes from the referenced .wBond design (WBondSymbolProvider), so
            // there is no built-in geometry to fall back to. Empty rather than a plausible two-pin
            // placeholder ON PURPOSE: a fallback here would let an unresolved wBond quietly extract
            // as a two-terminal device, which is a different circuit that still simulates.
            case SymbolKind.WBond:   return [];
            case SymbolKind.Ground:  return [("1", 0f, 0f)];
            // Term: two terminals — "+" (signal, index 0) and "−" (reference, index 1).
            // Pin order is the contract: NetBindings[0]=+ net, NetBindings[1]=− net.
            case SymbolKind.Term:    return [("+", 0f, -200f), ("−", 0f, +200f)];
            // TermG: Term's port-1 identity only — port 2 is permanently grounded (not a pin).
            case SymbolKind.TermG:   return [("+", 0f, -200f)];
            // VIA: vertical, as the barrel is — A on the upper layer at the top, B on the lower one at
            // the bottom. VIAGND: A only; the ground it lands on is drawn, not a pin.
            case SymbolKind.Via:     return [("A", 0f, -200f), ("B", 0f, 200f)];
            case SymbolKind.Bump:    return [("A", 0f, -200f), ("B", 0f, 200f)];
            case SymbolKind.ViaGnd:  return [("A", 0f, -200f)];
            // TESTPAD: vertical as the vias — 1 the feed at the top, 2 the pad centre at the bottom.
            case SymbolKind.TestPad: return [("1", 0f, -200f), ("2", 0f, 200f)];
            // GSGPAD: on MLIN's left/right convention — 1 the probe tip at the left, 2 the line's end at the right —
            // and a grid step shorter than MLIN, pin to pin 300 rather than 400.
            // The default type's pins: a part's own come from its type, For(EditableComponent), which its pin count cannot name.
            case SymbolKind.Package: return PackageFrame.Of(PackageTypes.Default).Pins();
            case SymbolKind.Bumps:   return BumpsFrame.Default.Pins;
            case SymbolKind.GsgPad:  return [("1", -200f, 0f), ("2", 100f, 0f)];
            // BONDPAD: its one pin is the pad's centre, where the wire lands.
            case SymbolKind.BondPad: return [("1", 0f, 0f)];
            // MWPD: the input at the left, the outputs at the right's top and bottom corners, and R2/R3 between them
            // 400 apart — a resistor's own pin span, so one dropped on R2-R3 lands on both with no wire. VARIADIC on the
            // PIN count (3 + 2·N, as PortCount answers), so any other count, the one-argument overload's 2 included, is
            // the one-section divider: each further section moves the outputs 300 right, and resistor k's pins R2_k/R3_k
            // sit on the two arms, 400 apart, at the junction 300·(N − k) past where the ring meets the first.
            case SymbolKind.Mwpd:
            {
                int n = CircuitRF.Core.Devices.Microstrip.WilkinsonPlan.SectionsForPinCount(portCount);
                float x = 400f + 300f * (n - 1);
                return [("1", -400f, 0f), ("2", x, -400f), ("3", x, 400f), ("R2", x, -200f), ("R3", x, 200f),
                        .. Enumerable.Range(2, n - 1).SelectMany(k => new[]
                        {
                            ($"R2_{k}", 300f + 300f * (n - k), -200f), ($"R3_{k}", 300f + 300f * (n - k), 200f),
                        })];
            }
            // MBLC: as the board has it — 1 and 2 the ends of the upper through line, 4 and 3 of the lower.
            case SymbolKind.Mblc:    return [("1", -400f, -200f), ("2", 400f, -200f), ("3", 400f, 200f), ("4", -400f, 200f)];
            // MRRC: the sum port at the top, the difference port at the bottom, the outputs either side.
            // A coupled-line ring (six pins) as its board has it: 3 at the top, 1 at the right, 4 at the lower left and 2 below
            // the lower right, the section along the bottom with G2 (strip A's far end) inside and G4 (strip B's near end)
            // below.
            case SymbolKind.Mrrc:
                return portCount == 6
                    ? [("1", 400f, 0f), ("2", 200f, 400f), ("3", 0f, -400f), ("4", -400f, 200f), ("G2", 100f, 100f), ("G4", -100f, 400f)]
                    : [("1", 0f, -400f), ("2", -400f, 0f), ("3", 400f, 0f), ("4", 0f, 400f)];
            // MGPD: round the ring as the board has it — the input at the left, the outputs at the top and bottom, and the
            // isolation nodes R2/R3 at the right, 600 apart so no resistor dropped there spans both: each takes its own
            // resistor to ground.
            case SymbolKind.Mgpd:    return [("1", -400f, 0f), ("2", 0f, -400f), ("3", 0f, 400f),
                                             ("R2", 400f, -300f), ("R3", 400f, 300f)];
            // MBPD: the input at the left and the N outputs down the right, 200 apart in turn round the polygon. VARIADIC on
            // the PIN count (N + 1, as PortCount answers); any other count, the one-argument overload's 2 included, is the
            // three-way divider.
            case SymbolKind.Mbpd:
            {
                int n = CircuitRF.Core.Devices.Microstrip.BagleyPlan.WaysForPinCount(portCount);
                return [("1", -400f, 0f), .. Enumerable.Range(1, n).Select(k => ($"{k + 1}", 400f, (2f * k - n - 1) * 100f))];
            }
            // MTPD: the input at the left, the outputs at the right's top and bottom.
            case SymbolKind.Mtpd:    return [("1", -400f, 0f), ("2", 400f, -200f), ("3", 400f, 200f)];
            // MCLC: MCLIN's pins exactly, so a placed MCLIN is swapped for the coupler without rewiring. A tandem (eight pins)
            // as its board has it: coupler I above coupler II, 1 at the top left and 3 at the bottom right, 2 and 4 the
            // leads out of the two crossovers on the left and right, and each crossover's landings J1/J2 (right) and
            // J3/J4 (left) one above the other beside it.
            case SymbolKind.Mclc:
                return portCount == 8
                    ? [("1", -400f, -300f), ("2", -400f, 100f), ("3", 400f, 300f), ("4", 400f, -100f),
                       ("J1", 200f, -300f), ("J2", 200f, 100f), ("J3", -200f, 300f), ("J4", -200f, -100f)]
                    : [("1", -200f, -100f), ("2", 200f, -100f), ("3", -200f,  100f), ("4", 200f,  100f)];
            // MIDC: each pin on its own finger's row, top to bottom 1/J3/J1/3 at the left and 2/J4/J2/4 at the right,
            // as the fingers lie on the board (1-2 and J1-J2 one conductor, J3-J4 and 3-4 the other). VARIADIC on the pin
            // count, 2·N for N fingers: rows 200 apart, each finger's landings on its row (LangePlan.PinsFor's order).
            case SymbolKind.Midc:
            {
                int n = CircuitRF.Core.Devices.Microstrip.LangePlan.FingersForPinCount(portCount);
                float Row(int f) => -100f * (n - 1) + 200f * f;
                var pins = new List<(string, float, float)>
                {
                    ("1", -400f, Row(0)), ("2", 400f, Row(0)), ("3", -400f, Row(n - 1)), ("4", 400f, Row(n - 1)),
                };
                for (int k = 1; k <= 2 * (n - 2); k++)
                {
                    int m = (k - 1) / 4, j = (k - 1) % 4;                 // J(4m+1..4m+4): A finger 2m+2, B finger 2m+1
                    int f = j < 2 ? 2 * m + 2 : 2 * m + 1;
                    pins.Add(($"J{k}", j % 2 == 0 ? -400f : 400f, Row(f)));
                }
                return [.. pins];
            }
            // MCBL: the input and G2 at the left, G3 at the right, and the balanced outputs 2 and 3 side by side below
            // the middle, where the two sections' coupled strips end.
            // MCRC: in at the left on the first feed's row, out at the right on the last's, as the glyph's strips step.
            case SymbolKind.Mcrc:    return [("1", -400f, -100f), ("2", 400f, 100f)];
            // MDLY: a line, on MLIN's left/right pins.
            case SymbolKind.Mdly:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Mcbl:    return [("1", -600f, -100f), ("2", -100f, 200f), ("3", 100f, 200f),
                                             ("G2", -600f, 100f), ("G3", 600f, 100f)];
            // MLAD: the through line's ends at the left and right, and its G pins (vias and sites' parts) along the bottom
            // 200 apart and centred, the ends moving out past them as they grow. VARIADIC on the PIN count (2 + the G
            // pins, as PortCount answers), so any count below three, the one-argument overload's 2 included, is the
            // two-pin ladder.
            case SymbolKind.Mlad:
            {
                int g = Math.Max(0, portCount - 2);
                float end = Math.Max(400f, 100f * (g + 2));
                return [("1", -end, 0f), ("2", end, 0f),
                        .. Enumerable.Range(1, g).Select(k => ($"G{k}", 100f * (2 * k - g - 1), 300f))];
            }
            // MSPS: the C-section's two ends at the left, top, and the reference line's ends below it, left and right.
            case SymbolKind.Msps:    return [("1", -400f, -300f), ("2", -400f, -100f), ("3", -400f, 200f), ("4", 400f, 200f)];
            // The MMIC passives (AA-1): horizontal, on MLIN's left/right convention, because they sit
            // in a die's lines. MIMCAP 1 = top plate, 2 = bottom plate; SPIRAL 1 = outer end, 2 = inner
            // end; AIRBRIDGE 1/2 = the landings, and 3 (below) / 4 (above) the two ends of the line it crosses.
            case SymbolKind.MimCap:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Spiral:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.OctSpiral: return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Tfr:       return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Airbridge: return [("1", -200f, 0f), ("2", 200f, 0f), ("3", 0f, 200f), ("4", 0f, -200f)];
            // Pin: one connection terminal at the lead tip (horizontal, tip on the right).
            case SymbolKind.Pin:     return [("1", 100f, 0f)];
            // IProbe: two terminals at the bottom, 100 apart, both at y=100.
            // Current flows pin1 (left, np) → pin2 (right, nm).
            case SymbolKind.IProbe:  return [("np", 0f, 100f), ("nm", 100f, 100f)];
            // VProbe: ONE terminal, at the tip of the arrow that points down-left out of the dial.
            // On grid (a multiple of 100 from the body centre) so it lands on wire vertices.
            case SymbolKind.VProbe:  return [("v", -100f, 100f)];
            case SymbolKind.InitC:   return [("v", -100f, 100f)];   // the VProbe's, so the two place alike
            // WSProbe: two terminals 100 apart on ONE horizontal line through the body, at y=0 —
            // deliberately NOT the IProbe's dropped pins (owner, 2026-09-08). Both are placed into a
            // wire the same way and both need their pins on one straight segment, but an IProbe hangs
            // BELOW the wire it measures while a WSProbe sits IN it: with the pins at y=100 and the
            // body at y=0, dropping one into a horizontal run bent the wire through 90 degrees at
            // each end. Pin order IS the G/L contract: index 0 is G (generator side), index 1 is L
            // (load side), and extraction emits them in that order whatever the instance's rotation
            // or mirror does to the DRAWING.
            case SymbolKind.WSProbe: return [("G", 0f, 0f), ("L", 100f, 0f)];
            // OscProbe (brief NZ-9): the WSProbe's through, its two terminals interchangeable.
            case SymbolKind.OscProbe: return [("1", 0f, 0f), ("2", 100f, 0f)];
            // TLIN: horizontal 2-port — port 1 left, port 2 right. Both ground-referenced
            // (the reference net is implicit; only these two signal nets are netlisted).
            case SymbolKind.Tline:   return [("1", -200f, 0f), ("2", 200f, 0f)];
            // CLIN: the coupled pair as two horizontal lines, line A on top and line B below.
            // Pin ORDER is the contract CLineModel reads: 1 = A near (top-left), 2 = A far
            // (top-right), 3 = B near (bottom-left, beside 1), 4 = B far (bottom-right, beside 2).
            // Ground-referenced, as TLIN: no reference pin is drawn or netlisted.
            case SymbolKind.CLine:   return [("1", -200f, -100f), ("2", 200f, -100f),
                                             ("3", -200f,  100f), ("4", 200f,  100f)];
            // The physical coupled pairs keep CLIN's pins exactly — same corners, same ORDER — so a
            // CLIN in a schematic is swapped for one of them without rewiring.
            case SymbolKind.MCLine or SymbolKind.BCLine or SymbolKind.MBCLine or SymbolKind.Sclin or SymbolKind.Cpwgclin or SymbolKind.Cpwclin or SymbolKind.Gsclin:
                                     return [("1", -200f, -100f), ("2", 200f, -100f),
                                             ("3", -200f,  100f), ("4", 200f,  100f)];
            // MCLINN: the strips' near ends 1..N down the left and their far ends N + 1..2N down the right, strip k on the
            // row (2k − N − 1)·100, so every pin is on the grid and two strips sit on MCLIN's corners. VARIADIC on the PIN
            // count (2·N, as PortCount answers); any other count, the one-argument overload's 2 included, is three strips.
            case SymbolKind.MCLineN:
            {
                int n = CircuitRF.Core.Devices.MicrostripMultiLineModel.StripsForPinCount(portCount);
                return [.. Enumerable.Range(1, n).Select(k => ($"{k}", -200f, (2f * k - n - 1) * 100f)),
                        .. Enumerable.Range(1, n).Select(k => ($"{n + k}", 200f, (2f * k - n - 1) * 100f))];
            }
            // MCLA: 1 at the left and 2 at the right; the shorted and loaded strip ends E1, E2, … alternately along the
            // top and the bottom, 200 apart, each row at least as far from the middle as it is wide, so a shunt part on
            // each stands straight out. VARIADIC on the PIN count (2 + the end pins, as PortCount answers); below two, the
            // default array's. The names follow the count alone: each end pin's role is the plan's site there.
            case SymbolKind.Mcla:
            {
                int ends = (portCount >= 2 ? portCount : CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.DefaultPinCount) - 2;
                int top = (ends + 1) / 2, bottom = ends / 2;
                float x = 100f * Math.Max(4, top + 2), y = 100f * Math.Max(4, top);
                return [("1", -x, 0f), ("2", x, 0f),
                        .. Enumerable.Range(0, ends).Select(e => (
                            CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.EndPin(e + 1),
                            100f * (2 * (e / 2) - ((e % 2 == 0 ? top : bottom) - 1)),
                            e % 2 == 0 ? -y : y))];
            }
            // MLIN: horizontal 2-port, matching TLIN's own left/right convention.
            case SymbolKind.Mlin:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Cpwg:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Slin:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Cpw or SymbolKind.Coax or SymbolKind.Gslin: return [("1", -200f, 0f), ("2", 200f, 0f)];
            // Match: horizontal 2-port on TLIN's convention. Pin ORDER is the contract MatchModel
            // reads — [0] = port 1 = the Termination 1 side, [1] = port 2 — and the design's own
            // ladder is stored Term1-first, so a swap here silently reverses every asymmetric match.
            case SymbolKind.Match:   return [("1", -200f, 0f), ("2", 200f, 0f)];
            // MBend: pin 1 left (input arm, R-pc-3's origin/+X convention), pin 2 DOWN — a real
            // 90° bend, so wiring to pin 2 is a natural vertical run rather than doubling back
            // horizontally.
            case SymbolKind.MBend:   return [("1", -200f, 0f), ("2", 0f, 200f)];
            // MCurve: MBend's pins exactly — the same 90° turn, drawn round.
            case SymbolKind.MCurve:  return [("1", -200f, 0f), ("2", 0f, 200f)];
            // MMiter: MBend's pins exactly — the same turn, with the corner cut.
            case SymbolKind.MMiter:  return [("1", -200f, 0f), ("2", 0f, 200f)];
            // MGap: MLIN's left/right pins — a gap sits in a line, so it wires the way a line does.
            case SymbolKind.MGap:    return [("1", -200f, 0f), ("2", 200f, 0f)];
            // MRadial: MLIN's left pin, the sector fanning out to the right; turned, it hangs off a tee's branch.
            case SymbolKind.MRadial: return [("1", -200f, 0f)];
            // MSHAPE: its pins down the left, k on the row (2k − n − 1)·100, as many as its PinX[k] rows (PortCount).
            case SymbolKind.MShape:
                return [.. Enumerable.Range(1, Math.Max(0, portCount)).Select(k => ($"{k}", -200f, (2f * k - portCount - 1) * 100f))];
            // MTee: through line left/right (pins 1/2), branch on the bottom (pin 3) — R-pc-3's own
            // "pin 1 origin, through +X to pin 2, branch +Y to pin 3" convention, mapped onto the
            // schematic canvas with the branch drawn downward (+Y is down in this codebase).
            case SymbolKind.MTee:    return [("1", -200f, 0f), ("2", 200f, 0f), ("3", 0f, 200f)];
            // MCross: MTEE's numbering — 1 left, 2 right, 3 down (MTEE's branch), 4 up (GitHub #131; until 2026-12-18 the
            // pins ran counter-clockwise from the right).
            case SymbolKind.MCross:  return [("1", -200f, 0f), ("2", 200f, 0f), ("3", 0f, 200f), ("4", 0f, -200f)];
            // MTaper/MKlopf: horizontal 2-port, matching MLIN's own left/right convention (pin 1
            // is the W1/Z1 end, per R-pc-3/R-klp's own "pin 1 origin, +X" convention).
            case SymbolKind.Mtaper:  return [("1", -200f, 0f), ("2", 200f, 0f)];
            case SymbolKind.Mklopf:  return [("1", -200f, 0f), ("2", 200f, 0f)];
            // Diode: vertical 2-terminal like the lumped elements, anode top / cathode bottom.
            // Pin ORDER is the contract DiodeModel reads: [0] = anode, [1] = cathode.
            case SymbolKind.Diode:   return [("a", 0f, -200f), ("c", 0f, 200f)];
            // FET family: gate LEFT, drain TOP, source BOTTOM. Pin ORDER is the contract the
            // elaborator reads when it splits the three nets into the model's two ports —
            // [0] = gate, [1] = drain, [2] = source. Source is a full pin: wire it wherever you
            // like, ground included but not assumed.
            case SymbolKind.FetCurtice:
            case SymbolKind.FetCurticeCubic:
            case SymbolKind.FetStatz:
            case SymbolKind.FetMaterka:
            case SymbolKind.FetAngelov:
            // The p-channel laws keep the SAME pin order and the same geometry — they are the same
            // component with every sign reversed, and the elaborator's FET branch reads both.
            case SymbolKind.PFetCurtice:
            case SymbolKind.PFetStatz:
            case SymbolKind.PFetMaterka:
                return [("g", -200f, 0f), ("d", 0f, -200f), ("s", 0f, 200f)];
            // A composed FET binds g d s exactly as the FET laws do (brief-modelcomposer-1 R-mc1-9), and its fourth pin is
            // the thermal node t (MC-9 R-mc9-2) — written to the netlist only when something is wired to it.
            case SymbolKind.ComposedFET:
                return [("g", -200f, 0f), ("d", 0f, -200f), ("s", 0f, 200f), ("t", 200f, 0f)];
            // JFET family: gate LEFT, drain TOP, source BOTTOM — the MESFET's arrangement on
            // screen. Pin ORDER is the contract the elaborator reads when it expands the three nets
            // into the model's three intrinsic ports and mints an internal net per non-zero ohmic
            // resistance — [0] = drain, [1] = gate, [2] = source. Drain first, matching the order a
            // model card states its terminals in, exactly as the MOS and BJT families do. That is
            // deliberately NOT the MESFET family's gate-first order: those two orders are each a
            // contract with a different elaborator branch, and the MESFET's predates this rule.
            case SymbolKind.JfetN:
            case SymbolKind.JfetP:
                return [("d", 0f, -200f), ("g", -200f, 0f), ("s", 0f, 200f)];
            // IGBT: collector TOP, gate LEFT, emitter BOTTOM — the BJT's arrangement, because
            // that is what the output side of the device is. Pin ORDER is the contract the
            // elaborator reads: [0] = collector, [1] = gate, [2] = emitter.
            case SymbolKind.IgbtN:
            case SymbolKind.IgbtP:
                return [("c", 0f, -200f), ("g", -200f, 0f), ("e", 0f, 200f)];
            // Vertical power MOSFET: THREE pins, not the lateral MOS family's four. Pin ORDER is
            // the contract the elaborator reads — [0] = drain, [1] = gate, [2] = source — matching
            // the order a model card states its terminals in. There is no bulk pin because the
            // source-to-body short is inside the silicon; the body DIODE it creates is on the
            // glyph, where a reader can see it.
            case SymbolKind.VdmosN:
            case SymbolKind.VdmosP:
                return [("d", 0f, -200f), ("g", -200f, 0f), ("s", 0f, 200f)];
            // MOS family: gate LEFT, drain TOP, source BOTTOM, BULK RIGHT. Pin ORDER is the
            // contract the elaborator reads when it expands the four nets into the model's six
            // intrinsic ports and mints an internal net per non-zero ohmic resistance —
            // [0] = drain, [1] = gate, [2] = source, [3] = bulk. Drain first, matching the order a
            // model card states its terminals in, exactly as the BJT's collector is; the on-screen
            // arrangement is the FET's, so the three transistor families read alike.
            //
            // The bulk is on the RIGHT because it is the only terminal none of the other families
            // has, and putting it opposite the gate keeps the three familiar pins exactly where a
            // reader already expects them.
            case SymbolKind.Mos1N:
            case SymbolKind.Mos1P:
            case SymbolKind.Mos3N:
            case SymbolKind.Mos3P:
                return [("d", 0f, -200f), ("g", -200f, 0f), ("s", 0f, 200f), ("b", 200f, 0f)];
            // BJT family: base LEFT, collector TOP, emitter BOTTOM. Pin ORDER is the contract the
            // elaborator reads when it builds the model's four intrinsic ports and mints an
            // internal net per non-zero parasitic resistance — [0] = collector, [1] = base,
            // [2] = emitter. Collector first, matching the order the model card states its
            // terminals in; the on-screen order is the FET's, so the two families read alike.
            case SymbolKind.BjtNpn:
            case SymbolKind.BjtPnp:
                return [("c", 0f, -200f), ("b", -200f, 0f), ("e", 0f, 200f)];
            // Tuner: 1-port termination, single DUT-facing pin on the LEFT. The reference net is
            // hard-coded to ground "0" at extraction (NOT a pin) — exposing it as a pin is DEFERRED
            // (loadpull.md §1; can add a 2nd pin later if users need a non-ground reference).
            case SymbolKind.Tuner:   return [("1", -300f, 0f)];   // single pin, left; on grid (multiple of 100)
            // LoadTuner: single DUT-facing pin on the LEFT (like the general Tuner). Reference = implicit
            // ground, bound at extraction (NOT a pin) — exposing it as a pin is DEFERRED (loadpull.md §1).
            case SymbolKind.LoadTuner:   return [("1", -300f, 0f)];
            // SourceTuner: single DUT-facing pin on the RIGHT. The internal source net is auto-generated at
            // extraction (NOT a pin, NOT ground) — exposing it as a pin is DEFERRED (loadpull.md §1). Wider
            // 400 box (edges ±200) → ±300 pin gives a 100-unit lead.
            case SymbolKind.SourceTuner: return [("1", 300f, 0f)];
            // VCCS: FOUR pins in the ± pair order VccsModel reads —
            // [0] out+ (top), [1] out− (bottom), [2] ctrl+ (upper left), [3] ctrl− (lower left).
            // Pin ORDER is the contract: swapping either pair reverses the source's sign, which is a
            // circuit that still solves. The output pair is vertical like every other 2-terminal
            // source; the control pair sits on the left, where a sense connection naturally arrives.
            case SymbolKind.Vccs:
                return [("out+", 0f, -200f), ("out-", 0f, 200f),
                        ("ctrl+", -300f, -100f), ("ctrl-", -300f, 100f)];
            // VCVS: the same four pins in the same order, for the same reason — the tile differs
            // from the VCCS only in what the diamond carries, so a reader who knows one knows the
            // other, and swapping either pair still reverses the source's sign.
            case SymbolKind.Vcvs:
                return [("out+", 0f, -200f), ("out-", 0f, 200f),
                        ("ctrl+", -300f, -100f), ("ctrl-", -300f, 100f)];
            // CCCS and CCVS (brief S2L-3): the VCCS's output pair and nothing else — the control is the probe it names, not a pair of pins.
            case SymbolKind.Cccs:
            case SymbolKind.Ccvs:
                return [("out+", 0f, -200f), ("out-", 0f, 200f)];
            // VSwitch (brief TRN-3): VCCS's layout and order — the switched pair vertical, the control pair on the left —
            // [0] p, [1] n, [2] ctrl+, [3] ctrl−, the order VSwitchModel reads its two ports in.
            case SymbolKind.VSwitch:
                return [("p", 0f, -200f), ("n", 0f, 200f),
                        ("ctrl+", -300f, -100f), ("ctrl-", -300f, 100f)];
            // Op-amp: pins in the NET order OpAmpModel reads — in+, in−, out — though the glyph
            // draws the inverting input on top. The five-pin tile appends the supplies, V+ above.
            case SymbolKind.OpAmp:
                return [("in+", -300f, 100f), ("in-", -300f, -100f), ("out", 300f, 0f)];
            case SymbolKind.OpAmp5:
                return [("in+", -300f, 100f), ("in-", -300f, -100f), ("out", 300f, 0f),
                        ("V+", 0f, -200f), ("V-", 0f, 200f)];
            // Transformer: the four corners in ± pair order, primary then secondary, dotted ends first.
            case SymbolKind.Transformer:
                return [("p+", -200f, -200f), ("p-", -200f, 200f), ("s+", 200f, -200f), ("s-", 200f, 200f)];
            // Mixer (single-ended): the three signal pins of the classic glyph — RF left, LO
            // bottom, IF right. The engine's other three nets (each port's −) are tied to ground by
            // NetExtractor, the same way TermG's port 2 is; they are deliberately NOT pins.
            case SymbolKind.Mixer:
                return [("RF", -300f, 0f), ("LO", 0f, 300f), ("IF", 300f, 0f)];
            // MixerD: all SIX nets, in the ± pair order MixerModel reads —
            // [0] rf+, [1] rf−, [2] lo+, [3] lo−, [4] if+, [5] if−.
            // Pin ORDER is the engine contract: swapping a pair inverts that port's voltage, which
            // is a circuit that still solves, so the order is asserted by test rather than left to
            // the geometry. RF on the left, IF on the right, LO along the bottom — the same reading
            // direction as the single-ended tile, so the two are recognisably one device.
            case SymbolKind.MixerD:
                return [("rf+", -300f, -100f), ("rf-", -300f, 100f),
                        ("lo+",  -100f, 300f), ("lo-",  100f, 300f),
                        ("if+",  300f, -100f), ("if-",  300f, 100f)];
            // ── System blocks (brief-sys-1) ───────────────────────────────────
            // Every one of these shows N pins for a component the engine will see as N PORTS, i.e.
            // 2N nets: NetExtractor appends "0" after each, exactly as it does for the single-ended
            // mixer. Pin ORDER is the engine contract in every case — a coupler whose THRU and CPL
            // pins are swapped still solves, and is wrong — so it is asserted by test rather than
            // left to the geometry.

            // Balun: UNB left, BAL+ / BAL− right. One unbalanced end against a balanced pair.
            case SymbolKind.Balun:
                return [("UNB", -300f, 0f), ("BAL+", 300f, -100f), ("BAL-", 300f, 100f)];
            // Circulator: port order 1, 2, 3 — which is also the direction the CW arrow turns.
            case SymbolKind.Circulator:
                return [("1", -300f, 0f), ("2", 300f, 0f), ("3", 0f, 300f)];
            // SPST switch: two interchangeable pins, so they carry numbers only.
            case SymbolKind.Switch:
                return [("1", -300f, 0f), ("2", 300f, 0f)];
            // SPDT switch: COM left, the two throws right, in the order the glyph labels them.
            case SymbolKind.SwitchD:
                return [("COM", -300f, 0f), ("T1", 300f, -100f), ("T2", 300f, 100f)];
            // Amplifier: unilateral and therefore NOT symmetric — in and out are named.
            case SymbolKind.Amp:
                return [("IN", -300f, 0f), ("OUT", 300f, 0f)];
            // Coupler and the two hybrids: ONE pin layout for all three, because they are one component.
            // The four ports in the order a coupler is always specified — in, through, coupled,
            // isolated — which is what the numerals on the glyph name.
            case SymbolKind.Coupler:
            case SymbolKind.Hybrid90:
            case SymbolKind.Hybrid180:
                return [("1", -300f, -100f), ("2", 300f, -100f),
                        ("3", 300f, 100f),   ("4", -300f, 100f)];
            // Filter: Match's own two pins, because it is Match's own glyph.
            case SymbolKind.Filter:
                return [("1", -200f, 0f), ("2", 200f, 0f)];
            // Attenuator: two interchangeable pins.
            case SymbolKind.Atten:
                return [("1", -300f, 0f), ("2", 300f, 0f)];
            // Delay: two interchangeable pins, at the attenuator's spacing.
            case SymbolKind.Delay:
            case SymbolKind.PhaseShifter:
                return [("1", -300f, 0f), ("2", 300f, 0f)];
            // Propagation Channel (brief-pch-6): the transmit antenna's terminals, then the receive antenna's. brief-pch-8: an end that names
            // an instance (Tx=, Rx=) has no pin, so the count is a code: 2 both, 1 the receive pin alone, 3 the transmit pin alone, 0 none.
            case SymbolKind.PropagationChannel:
                return portCount switch
                {
                    0 => [],
                    1 => [("rx", 300f, 0f)],
                    3 => [("tx", -300f, 0f)],
                    _ => [("tx", -300f, 0f), ("rx", 300f, 0f)],
                };
            // Duplexer: the antenna against the two branches it splits into.
            case SymbolKind.Duplexer:
                return [("ANT", -300f, 0f), ("TX", 300f, -100f), ("RX", 300f, 100f)];
            // Combiner: the common port S first, as its netlist line has it, then paths 1…N down the left, 200 apart
            // and centred on S, so every pin is on the grid for any N.
            // Phased Antenna Array: Feed mode's one pin F, or Elements mode's elements 1…N down the left at the Combiner's spacing,
            // ANCHORED AT PIN 1 (brief-paa-5): adding rows adds elements at the end (D6), so their pins appear below and none moves.
            case SymbolKind.PhasedArray:
            {
                int n = Math.Max(1, portCount);
                return [.. Enumerable.Range(1, n).Select(k => ($"{k}", -300f, (k - 1) * 100f))];
            }
            case SymbolKind.Combiner:
            {
                int n = Math.Max(2, portCount);
                return [("S", 300f, 0f), .. Enumerable.Range(1, n).Select(k => ($"{k}", -300f, (2f * k - n - 1) * 100f))];
            }
            case SymbolKind.ZPort:
            case SymbolKind.Sdd:
                return GenerateSddPorts(portCount >= 1 ? portCount : 2);
            case SymbolKind.Snp:
            case SymbolKind.EmFieldData:
                return GenerateSnpPorts(portCount >= 1 ? portCount : 2,
                    refNode: false, cfg: SnpPinConfig.Standard, pitch: SnpPitch.Loose);
            case SymbolKind.Deembed:
                return GenerateSnpPorts(portCount >= 1 ? portCount : 2,
                    refNode: false, cfg: SnpPinConfig.SplitLR, pitch: SnpPitch.Loose);
            // VerilogA: a generic box whose terminal count is the MODEL's, not the symbol's. Pins
            // run down the left side then the right, in the order the model declares them — which
            // is the order its own netlist line uses, so pin 1 is the model's first terminal.
            case SymbolKind.VerilogA:
                return GenerateGenericDevicePorts(portCount >= 1 ? portCount : 2);
            // SpiceModel: the unconfigured two-port, matching BuiltInSymbols' own answer for the
            // same kind. A PLACED instance never asks — its pins come from the file, through the
            // external-symbol-reference path — so this serves the palette tile and the ghost only.
            case SymbolKind.SpiceModel:
                return GenerateSnpPorts(2, refNode: false, cfg: SnpPinConfig.Standard, pitch: SnpPitch.Loose);
            // The two-terminal SOURCES, whose terminals are told apart by polarity and not by
            // position. They fell through to the numbered default below until 2026-09-05, which made
            // the reference catalogue's terminal table say "net 1 is terminal 1" for every one of
            // them — a row that restates its own row number (owner). The names are Term's own "+"
            // and "−", because Term already names them that way and P1Tone is literally Term with a
            // source behind its resistance; the geometry is the default's, unchanged, so nothing
            // moves on any schematic.
            //
            // Pin ORDER is unchanged and is still the engine contract — [0] = +, [1] = − — so this
            // renames what the terminals are CALLED and nothing else. Names reach the symbol editor
            // and the reference surface; connectivity is by coordinate and port index
            // (SchematicEditModel.PortDefsOf carries no name at all), so nothing extracts differently.
            case SymbolKind.Vdc:
            case SymbolKind.ToneSource:
            // ITone's "+" is the pin its arrowhead points at — the engine's "a current source
            // injects into its first node" convention, which BuildCurrentToneSource draws.
            case SymbolKind.CurrentToneSource:
            // brief-trn-2 — the waveform sources and Idc: + and −, as Vdc and the tone sources.
            case SymbolKind.VPulse: case SymbolKind.VPwl: case SymbolKind.VExp: case SymbolKind.VSffm: case SymbolKind.VExpr:
            case SymbolKind.IPulse: case SymbolKind.IPwl: case SymbolKind.IExp: case SymbolKind.ISffm: case SymbolKind.IExpr:
            case SymbolKind.Idc:
            case SymbolKind.Inoise:
            case SymbolKind.Vnoise:
            case SymbolKind.P1Tone:
            case SymbolKind.PnTone:
            case SymbolKind.ModSource:
                return [("+", 0f, -200f), ("−", 0f, +200f)];
            // The vertical two-terminal fallback. What lands here is every part whose two ends are
            // told apart by NOTHING — R, L, C, SRLC, PRLC, Bead, NonlinearC — plus the file-backed
            // kinds whose real terminals come from the file they name and not from this table.
            // Numbers are the honest name for a pin with no identity; what the ORDER means, where it
            // means anything (an inductor's dot, a NonlinearC's C(V)), is stated once in
            // ComponentTypeRegistry.TerminalNote rather than smuggled into a pin name.
            default:
                return [("1", 0f, -200f), ("2", 0f, 200f)];
        }
    }

    // Generates 2N schematic pins for an N-port SDD/ZPort.
    // Ports are split left/right: ceil(N/2) ports on the left (x=−200), floor(N/2) on the right (x=+200).
    // Within each port the "+" pin is above center and "−" is below (portCenter ± 100).
    // Port centers are spaced 400 apart on each side: centers land on even multiples of 200,
    // so ± pins always land on ODD multiples of 100 — no P-cell collision via banker's rounding.
    // N=1 special case: "1+" at (−200,0) left, "1−" at (+200,0) right, both vertically centered.
    // Pin index order is the NetExtractor contract: pin[2(p-1)] = "p+", pin[2(p-1)+1] = "p-".
    private static (string Name, float LocalX, float LocalY)[] GenerateSddPorts(int n)
    {
        if (n == 1)
            return [("1+", -200f, 0f), ("1-", +200f, 0f)];

        var ports  = new (string, float, float)[2 * n];
        int nLeft  = (n + 1) / 2;   // ceil — ports 1..nLeft on left
        int nRight = n       / 2;   // floor — ports nLeft+1..n on right
        const float portSpacing = 400f;  // port-center pitch — multiple of 200 → pins on odd*100
        const float halfDiff    = 100f;  // y from port center to each ± pin

        for (int p = 0; p < nLeft; p++)
        {
            float cy = (p - (nLeft - 1) * 0.5f) * portSpacing;
            int   pn = p + 1;
            ports[2 * p]     = ($"{pn}+", -200f, cy - halfDiff);
            ports[2 * p + 1] = ($"{pn}-", -200f, cy + halfDiff);
        }
        for (int q = 0; q < nRight; q++)
        {
            float cy = (q - (nRight - 1) * 0.5f) * portSpacing;
            int   pn = nLeft + q + 1;
            int   i  = 2 * (nLeft + q);
            ports[i]     = ($"{pn}+", +200f, cy - halfDiff);
            ports[i + 1] = ($"{pn}-", +200f, cy + halfDiff);
        }
        return ports;
    }

    /// <summary>
    /// Returns the N-aware body rect dimensions for an SDD/ZPort symbol.
    /// Half-height = max|pin Y| + 60 margin; width is fixed at 180 (edges ±90).
    /// </summary>
    public static (float W, float HalfH) SddBodyRect(int n)
    {
        var ports = For(SymbolKind.Sdd, n);
        float maxPinY = ports.Length == 0 ? 0f : ports.Max(p => Math.Abs(p.LocalY));
        return (180f, maxPinY + 60f);
    }

    /// <summary>
    /// Generates pin definitions for an SnP symbol. Includes N signal pins plus an optional
    /// RefNode pin (index N, last) for a floating reference.
    /// All pin tips land on multiples of 100 (one grid square).
    /// </summary>
    /// <param name="n">Number of signal ports.</param>
    /// <param name="refNode">True to append a RefNode pin (index N).</param>
    /// <param name="cfg">Pin layout template.</param>
    /// <param name="pitch">Same-side pin pitch for N ≥ 4 (Tight=100, Loose=200).</param>
    /// <summary>
    /// N pins on a box: the first half down the left edge, the rest down the right. Spacing is a
    /// multiple of the connection grid so a wire always meets a pin, and the box grows with N rather
    /// than crowding — a twelve-terminal model has to stay wireable.
    /// </summary>
    public static (string Name, float LocalX, float LocalY)[] GenerateGenericDevicePorts(int n)
    {
        var pins = new (string, float, float)[n];
        int left = (n + 1) / 2, right = n - left;

        for (int i = 0; i < n; i++)
        {
            bool onLeft = i < left;
            int  row    = onLeft ? i : i - left;
            int  count  = onLeft ? left : right;

            // Centred on the origin, 200 apart — the same pitch the two-terminal primitives use.
            float y = (row - (count - 1) / 2.0f) * 200f;
            pins[i] = ((i + 1).ToString(), onLeft ? -200f : 200f, y);
        }
        return pins;
    }

    /// <summary>The lumped layout a pin count alone names: a resistive pad's, for any count; null for every other kind,
    /// whose lumped layout only the part's own words name (<see cref="For(EditableComponent)"/>).</summary>
    public static CircuitRF.Core.Devices.Microstrip.LumpedTopology? Lumped(SymbolKind kind, int portCount)
        => kind == SymbolKind.Mrpad ? CircuitRF.Core.Devices.Microstrip.LumpedPlan.PadForPins(portCount) : null;

    /// <summary>
    /// A placed part's pins: its lumped layout's (<see cref="EditableComponent.LumpedLayout"/>) when it is a lumped
    /// realisation or a resistive pad, else <see cref="For(SymbolKind, int)"/> at its pin count. Every caller with the part
    /// at hand asks this: the count alone cannot tell MWPD's lumped T from its six-section ring, both fifteen pins.
    /// </summary>
    public static (string Name, float LocalX, float LocalY)[] For(EditableComponent comp)
        => comp.LumpedLayout() is { } lumped ? LumpedPins(lumped)
         : comp.PackageType() is { } package ? PackageFrame.Of(package).Pins()
         : comp.BumpsGlyph() is { } bumps ? bumps.Pins
         : For(comp.Symbol, comp.PortCount);

    /// <summary>
    /// A lumped layout's pins on a box: each series site's two pins along the top, 400 apart (a resistor's own span, so a
    /// part dropped on them lands on both with no wire) and 200 between sites; the pins to ground (G…) along the bottom;
    /// the ports on the left (those leaving the layout west or north) and on the right. Every pin on the 100 grid, in the
    /// layout's own terminal order. <see cref="BuiltInSymbols"/> draws the box from the same numbers (<see cref="LumpedBox"/>).
    /// </summary>
    public static (string Name, float LocalX, float LocalY)[] LumpedPins(CircuitRF.Core.Devices.Microstrip.LumpedTopology t)
    {
        var (bx, by, pairs, grounds, left, right) = LumpedBox(t);
        var at = new Dictionary<string, (float, float)>(StringComparer.Ordinal);
        for (int k = 0; k < pairs.Count; k++)
        {
            at[pairs[k].A] = (-(300f * pairs.Count - 100f) + 600f * k, -by - 100f);
            at[pairs[k].B] = (-(300f * pairs.Count - 100f) + 600f * k + 400f, -by - 100f);
        }
        for (int k = 0; k < grounds.Count; k++) at[grounds[k]] = ((2f * k - grounds.Count + 1) * 100f, by + 100f);
        for (int k = 0; k < left.Count; k++) at[left[k]] = (-bx - 100f, (2f * k - left.Count + 1) * 100f);
        for (int k = 0; k < right.Count; k++) at[right[k]] = (bx + 100f, (2f * k - right.Count + 1) * 100f);
        return [.. t.Pins.Select(p => (p, at[p].Item1, at[p].Item2))];
    }

    /// <summary>A lumped layout's box (half width, half height) and its pins by side: the series sites' pairs, in terminal
    /// order; the pins to ground; the ports left and right.</summary>
    public static (float Bx, float By, List<(string A, string B)> Pairs, List<string> Grounds, List<string> Left, List<string> Right)
        LumpedBox(CircuitRF.Core.Devices.Microstrip.LumpedTopology t)
    {
        var order = t.Pins.ToList();
        var pairs = t.Edges.Where(e => e.PinA is not null).Select(e => (A: e.PinA!, B: e.PinB!)).OrderBy(e => order.IndexOf(e.A)).ToList();
        var outs = t.Junctions.SelectMany(j => j.Out).OrderBy(o => order.IndexOf(o.Pin)).ToList();
        var grounds = outs.Where(o => o.Pin.StartsWith('G')).Select(o => o.Pin).ToList();
        var ports = outs.Where(o => !o.Pin.StartsWith('G')).ToList();
        var left = ports.Where(o => o.Dir is CircuitRF.Core.Devices.Microstrip.LumpedPlan.W or CircuitRF.Core.Devices.Microstrip.LumpedPlan.N)
                        .Select(o => o.Pin).ToList();
        var right = ports.Select(o => o.Pin).Except(left).ToList();
        float bx = Math.Max(Math.Max(300f * pairs.Count - 100f, 100f * (grounds.Count - 1)), 100f) + 100f;
        float by = Math.Max(100f * (Math.Max(left.Count, right.Count) - 1), 100f) + 100f;
        return (bx, by, pairs, grounds, left, right);
    }

    public static (string Name, float LocalX, float LocalY)[] GenerateSnpPorts(
        int n, bool refNode, SnpPinConfig cfg, SnpPitch pitch)
    {
        int total = refNode ? n + 1 : n;
        var pins = new (string Name, float LocalX, float LocalY)[total];
        const float bodyX = 200f;
        float p = pitch == SnpPitch.Tight ? 100f : 200f;

        switch (n)
        {
            case 1:
                pins[0] = ("1", -bodyX, 0f);
                break;
            case 2:
                pins[0] = ("1", -bodyX, 0f);
                pins[1] = ("2", +bodyX, 0f);
                break;
            case 3:   // 1 left-mid, 2 right-mid, 3 top-mid
                pins[0] = ("1", -bodyX,   0f);
                pins[1] = ("2", +bodyX,   0f);
                pins[2] = ("3",    0f, -200f);
                break;
            default:  // n >= 4
            {
                (int[] left, int[] right) = cfg switch
                {
                    SnpPinConfig.SplitLR => (
                        Enumerable.Range(0, (n + 1) / 2).ToArray(),
                        Enumerable.Range((n + 1) / 2, n / 2).ToArray()),
                    SnpPinConfig.DualRow => (
                        Enumerable.Range(0, n).Where(i => i % 2 == 0).ToArray(),
                        Enumerable.Range(0, n).Where(i => i % 2 == 1).ToArray()),
                    _ => (
                        Enumerable.Range(0, (n + 1) / 2).ToArray(),
                        Enumerable.Range((n + 1) / 2, n / 2).Reverse().ToArray()),
                };
                PlaceSide(pins, left,  -bodyX, p);
                PlaceSide(pins, right, +bodyX, p);
                break;
            }
        }

        if (refNode)
        {
            if (n == 1)
                pins[1] = ("Ref", +bodyX, 0f);
            else
            {
                // Legacy arithmetic on purpose — see LegacySnpBodyHalfH. A pin must not move.
                float cy     = SnpBodyCenterY(n, cfg, pitch);
                float halfH  = LegacySnpBodyHalfH(n, cfg, p);
                float bottom = cy + halfH;
                // n<=3: bottom is on grid → one full square of stem (bottom + 100).
                // n>=4: the +50 padding makes bottom end in 50, so CeilG already lands one
                // grid point below the edge — do NOT add another 100 or the pin is too far out.
                pins[n] = ("Ref", 0f, n <= 3 ? CeilG(bottom) + 100f : CeilG(bottom));
            }
        }
        return pins;

        // Snap the centered top to the grid so tight/even counts stay on grid.
        static void PlaceSide((string Name, float LocalX, float LocalY)[] pins,
            int[] portIdx, float x, float p)
        {
            int count = portIdx.Length;
            float top = SnapG(-(count - 1) * 0.5f * p);
            for (int i = 0; i < count; i++)
                pins[portIdx[i]] = ($"{portIdx[i] + 1}", x, top + i * p);
        }
    }

    // Grid helpers: all pin tips must land on multiples of 100 (one schematic grid square).
    private static float SnapG(float v) => (float)(Math.Round(v / 100.0) * 100.0);
    private static float CeilG(float v) => (float)(Math.Ceiling(v / 100.0) * 100.0);

    // LEGACY body arithmetic, kept for ONE caller: the Ref pin's own position. It derives the body
    // from the IDEAL centre-symmetric pin span rather than from where the pins were actually placed,
    // which is exactly the defect SnpBodyGeometry below fixes — but the Ref pin is a PIN, and moving
    // a pin silently disconnects whatever a user already wired to it. So the body is corrected and
    // the Ref pin stays put; on the few layouts where the two now differ (Tight pitch with an even
    // number of pins per side, from 7 ports up) the Ref simply gets a longer stem.
    private static float LegacySnpBodyHalfH(int n, SnpPinConfig cfg, float p)
    {
        if (n <= 3) return 100f;   // 1/2/3-port: 200-tall square (unchanged)
        int nLeft = (n + 1) / 2;
        float halfSpan = (nLeft - 1) * 0.5f * p;
        return CeilG(halfSpan) + 50f;       // grid-aligned side-pin span, padded +50 each side
    }

    /// <summary>
    /// The body rectangle, measured from the side pins AS PLACED — never from the ideal
    /// centre-symmetric span the placement started with.
    ///
    /// <para>Those two disagree whenever snapping the top row to the connection grid shifts the
    /// whole side by half a pitch, which is routine at Tight pitch (100): a 4-port's side pins land
    /// at 0 and 100, not at ±50. The old arithmetic then rounded a 50-unit half-span UP to a
    /// 100-unit one and centred the result on 0 — a body 300 tall instead of 200, sitting with both
    /// its pins in the lower half. That is the reported S4P-at-Tight-pitch box.</para>
    ///
    /// <para>The centre is deliberately NOT snapped to the grid: a body is a drawn rectangle, not a
    /// connection point, and forcing it onto the grid is what threw it off its own pins.</para>
    /// </summary>
    private static (float CenterY, float HalfH) SnpBodyGeometry(int n, SnpPinConfig cfg, SnpPitch pitch)
    {
        if (n <= 3) return (SnpBodyCenterY(n, cfg, pitch), 100f);

        var side = GenerateSnpPorts(n, refNode: false, cfg, pitch)
            .Where(q => Math.Abs(q.LocalX) >= 199f)
            .ToArray();
        if (side.Length == 0) return (0f, 100f);

        float minY = side.Min(q => q.LocalY), maxY = side.Max(q => q.LocalY);
        return ((minY + maxY) * 0.5f, (maxY - minY) * 0.5f + 50f);   // +50 padding above and below
    }

    // Body center Y = midpoint of the SIDE pins only (left/right). Top/bottom pins (3-port's
    // port 3, the Ref pin) are stems that extend BEYOND the box and must not pull it off-center.
    private static float SnpBodyCenterY(int n, SnpPinConfig cfg, SnpPitch pitch)
    {
        var pins = GenerateSnpPorts(n, refNode: false, cfg, pitch);
        var side = pins.Where(q => Math.Abs(q.LocalX) >= 199f).ToArray();   // left/right pins only
        if (side.Length == 0) return 0f;                                      // n=1 falls here → 0
        float minY = side.Min(q => q.LocalY), maxY = side.Max(q => q.LocalY);
        return SnapG((minY + maxY) * 0.5f);
    }

    /// <summary>Body center Y for the given SnP layout (signal pins only).</summary>
    public static float SnpBodyCenterYPublic(int n, SnpPinConfig cfg, SnpPitch pitch)
        => SnpBodyGeometry(n, cfg, pitch).CenterY;

    /// <summary>Returns the body rect (W, HalfH) for an SnP symbol.</summary>
    public static (float W, float HalfH) SnpBodyRect(int n, SnpPinConfig cfg, SnpPitch pitch)
        => (200f, SnpBodyGeometry(n, cfg, pitch).HalfH);

}

// ── Placed component ─────────────────────────────────────────────────────────

/// <summary>A placed, editable component instance.</summary>
public sealed class EditableComponent
{
    public string         Id           { get; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// An SnP's port names as its Touchstone file's header states them (<c>Port[N] = name</c>, index 0 is port 1), or
    /// null. Session state, never saved: the schematic model fills it from the file before each render
    /// (<see cref="SchematicEditModel.BuildRenderModel"/>), because a component knows its <c>File</c> text and not the
    /// folder it is relative to. The glyph draws the names beside the leads; the pins keep their numbers.
    /// </summary>
    public IReadOnlyList<string?>? SnpPortLabels { get; set; }
    public string         InstanceName { get; set; } = "";
    public SymbolKind     Symbol       { get; set; }
    /// <summary>
    /// The original, unrecognized "Symbol" string from a `.csch` file when <see cref="Symbol"/>
    /// is <see cref="SymbolKind.Unknown"/> (R-hk-19a) — e.g. "FET" after the library FET's hard
    /// removal (§7A). Null for every ordinary component. Never set by the user; only populated by
    /// <c>SchematicPersistence</c> on load, and read back by the caller to report the unknown
    /// component BY NAME rather than silently dropping it.
    /// </summary>
    public string?        UnknownSymbolRawName { get; set; }
    /// <summary>
    /// Relative path from the containing schematic's directory to the referenced cell folder.
    /// Null for built-in components (the built-in SymbolKind path is used instead).
    /// When non-null the cell-reference resolution path is used (CellSymbolResolver).
    /// </summary>
    public string?        CellRef      { get; set; }

    /// <summary>
    /// The content hash of the referenced cell's published INTERFACE at the moment this component was
    /// placed (SL3 R-sl3-4) — pins, port count and declared parameter names. Null for a built-in, for
    /// a reference placed before this existed, and for one whose cell did not resolve at placement;
    /// <b>null is "never recorded" and is never a warning</b> (R-sl3-5).
    ///
    /// <para>Produced in exactly one place — <see cref="PlacedCellRef"/>, beside the one rule that
    /// produces a <c>CellRef</c> (R-sl3-6) — and rewritten in exactly one other, the explicit
    /// <b>Accept the new interface</b> gesture (R-sl3-10).</para>
    /// </summary>
    public string?        CellInterfaceHash { get; set; }

    /// <summary>
    /// RUNTIME ONLY, never persisted: this instance's cell resolves and draws fine, but its interface
    /// no longer hashes to <see cref="CellInterfaceHash"/> (SL3 R-sl3-7).
    ///
    /// <para><b>Deliberately not a fourth <see cref="CellSymbolState"/>.</b> §4.2's three states are
    /// three ways a symbol can be MISSING, and each of them replaces the drawn glyph. This is not one
    /// of those: the cell resolves, the symbol is fine, the drawing is correct — and the design may
    /// not mean what it did. Folding it into that enum would put it on the "draw a placeholder
    /// instead" path, which is precisely the collapse §4.2 forbids and precisely the wrong render
    /// (R-sl3-1: the librarian's new symbol is the truth and must render).</para>
    ///
    /// <para>Set by <see cref="CellInterfaceWatch"/> on open and after an explicit re-check — never
    /// per frame, because computing the hash reads the <c>.ccell</c> from disk.</para>
    /// </summary>
    public bool InterfaceChanged { get; set; }

    /// <summary>
    /// RUNTIME ONLY, never persisted: this instance's <see cref="CellRef"/> spells a place the cell is
    /// no longer in, and it resolved through the owning root's <c>.cmoves</c> forwarding record
    /// (TM2 R-tm2-11). Null is the ordinary case.
    ///
    /// <para><b>Not a fifth <c>CellSymbolState</c></b>, for the reason that enum's own note gives and
    /// for the reason <see cref="InterfaceChanged"/> is not a fourth one: the cell resolves, the
    /// symbol is right, the drawing is right, and what is stale is only the stored spelling. Marking
    /// it in the enum would put it on the draw-a-placeholder path.</para>
    ///
    /// <para>Set by <see cref="CellMoveWatch"/> on open and after an explicit re-check. Cleared by
    /// the explicit <b>Update references</b> gesture, which is the only thing that rewrites the
    /// stored reference (R-tm2-13).</para>
    /// </summary>
    public MoveRedirectHit? MovedRedirect { get; set; }

    /// <summary>
    /// The reference this component's symbol is resolved from, or null for an ordinary built-in
    /// whose artwork is fixed. Fed to <see cref="CellSymbolResolver.Resolve"/>.
    ///
    /// <para><b>A wBond's is DERIVED from its <c>File</c> parameter, never stored a second time.</b>
    /// A second persisted path is exactly the drift <see cref="WBondSymbolProvider"/> exists to
    /// avoid — editing <c>File</c> re-points the symbol by construction, with nothing to keep in
    /// step. It is non-null even when <c>File</c> is blank, so an unconfigured wBond resolves to
    /// NotFound and draws the placeholder rather than falling back to built-in geometry it has
    /// none of.</para>
    /// </summary>
    public string? ExternalSymbolRef =>
        // A placed library model draws with the glyph it stores, so its symbol reference carries it (brief vendorlib-9).
        (CellRef is { } cellRef && VendorLibraries.ModelLibrary.VendorModelRefs.IsRef(cellRef)
            ? VendorLibraries.ModelLibrary.VendorModelRefs.SymbolRef(cellRef,
                  Parameters.FirstOrDefault(p => p.Name == VendorLibraries.ModelLibrary.VendorModelRefs.GlyphParameter)?.Expression)
            : CellRef)
        ?? (Symbol == SymbolKind.WBond
                ? WBondSymbolProvider.RefFor(
                      Parameters.FirstOrDefault(p => p.Name == WBondEmbedding.DesignParameter)?.Expression,
                      // Artwork only — Tight or Loose, as SnP means them. Read live from the instance
                      // for the same reason the design payload is: the reference IS the cache key, so
                      // changing the parameter re-points the symbol with nothing to keep in step.
                      WBondSymbolProvider.ParsePitch(
                          Parameters.FirstOrDefault(p => p.Name == "SymbolPitch")?.Expression),
                      GetBoolParam("RefPin"))
                : null)
        // A SpiceModel's symbol is GENERATED from the SPICE file it names, so the file and the
        // definition IN it are part of the reference, exactly as a wBond's array list is. It is
        // non-null even with a blank File — that case resolves to the generic two-port, which is
        // what a freshly placed, not-yet-configured instance is, rather than falling back to
        // built-in geometry that would then disagree with the file the moment one is chosen.
        ?? (Symbol == SymbolKind.SpiceModel
                ? SpiceModelSymbolProvider.RefFor(
                      Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.FileParameter)?.Expression,
                      Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.NameParameter)?.Expression,
                      GetEnumParam("PinConfig", SnpPinConfig.Standard),
                      GetEnumParam("Pitch", SnpPitch.Loose),
                      // The section too: two sections of one file are two different parts, and the
                      // reference IS the symbol cache's key.
                      Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.SectionParameter)?.Expression,
                      // A vendor part's glyph: what it draws as without its file being read.
                      Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.GlyphParameter)?.Expression)
                : null)
        // A composed FET draws the symbol its model (or this instance) names — a library symbol or a
        // .csym beside the .cmodel — and the standard FET glyph when that does not resolve. Both the
        // file and the choice are in the reference, which is the symbol cache's key.
        ?? (Symbol == SymbolKind.ComposedFET
                ? ComposedFetSymbolProvider.RefFor(
                      Parameters.FirstOrDefault(p => p.Name == ComposedFetSymbolProvider.FileParameter)?.Expression,
                      Parameters.FirstOrDefault(p => p.Name == ComposedFetSymbolProvider.SymbolParameter)?.Expression)
                : null)
        // A Verilog-A model draws through here only when it is NOT the box (brief-vendorlib-7): a FET glyph whose
        // pins are bound to the model's own terminals by name. The box stays on its built-in path, unchanged.
        // Everything the reference holds is stored on the instance, so the canvas and a headless run agree.
        ?? (Symbol == SymbolKind.VerilogA
                ? VerilogASymbolProvider.RefFor(
                      PortCount,
                      Parameters.FirstOrDefault(p => p.Name == VerilogASymbolProvider.TerminalsParameter)?.Expression,
                      Parameters.FirstOrDefault(p => p.Name == VerilogASymbolProvider.SymbolParameter)?.Expression)
                : null);

    public double         X            { get; set; }
    public double         Y            { get; set; }
    public SymbolRotation Rotation     { get; set; }
    public bool           MirrorX      { get; set; }
    public DisableState   Disable      { get; set; } = DisableState.None;
    public List<EditableParameter> Parameters   { get; } = new();
    /// <summary>
    /// Port indices that are explicitly detached. A detached port is geometrically coincident
    /// with a wire/pin but treated as unconnected (first persistent connectivity override).
    /// Persisted in .csch. Clears on the component's next move (lifecycle in MoveCommand).
    /// </summary>
    public HashSet<int>   DetachedPorts { get; } = new();

    /// <summary>
    /// This component MODELS COPPER THAT ALREADY EXISTS (brief-artsch-6 R-as6-4, overview D5): Create Schematic
    /// from Artwork set it. Layout sync neither creates, updates nor deletes artwork for it — Update Layout from
    /// Schematic skips it, Update Schematic from Layout does not duplicate it. Clearing it hands the component
    /// back to ordinary sync and changes nothing else. Persisted; the elaborator never sees it.
    /// </summary>
    public bool FromArtwork { get; set; }

    /// <summary>Where in the source layout this component's copper is, DBU (D12): one point for a part or a
    /// discontinuity, the centre line for a line. Empty for a component that did not come from artwork. What
    /// the cross-probe follows; persisted, never elaborated.</summary>
    public List<(long X, long Y)> ArtworkAnchor { get; } = new();

    /// <summary>What was MEASURED off the artwork that is not a parameter of this component — a line's side
    /// gaps (<c>GapLeft</c>, <c>GapRight</c>, metres), its solved <c>Z0</c> and <c>Eeff</c> (R-as6-4). Swap
    /// Line Type (AS-11) reads it. Persisted, never elaborated.</summary>
    public SortedDictionary<string, double> ArtworkMeasured { get; } = new(StringComparer.Ordinal);

    /// <summary>What Swap Line Type (AS-11, <see cref="LineTypeSwap"/>) set aside because the new line type has no
    /// such parameter — a CPWG's <c>G</c> on a swap to MLIN, a TLIN's <c>Z</c>, a layer choice — kept WHOLE (the
    /// expression and its unit as written), so swapping back restores the row exactly. Persisted, never
    /// elaborated; empty on anything never swapped.</summary>
    public SortedDictionary<string, RememberedParameter> SwapRemembered { get; } = new(StringComparer.Ordinal);

    /// <summary>brief-pcd-0 §4.2: where this part goes when no net joins it to the rest of a designed cell; null for a part
    /// the planner places pin to pin. A record: replaced, never mutated in place.</summary>
    public OffsetPlacement? Offset { get; set; }

    /// <summary>brief-pcd-0 §4.3: the parameters that move this MSHAPE's vertices, for the drag handles; null when none.</summary>
    public IReadOnlyList<StretchBinding>? Stretch { get; set; }

    /// <summary>True when port <paramref name="portIndex"/> is explicitly detached.</summary>
    public bool IsPortDetached(int portIndex) => DetachedPorts.Contains(portIndex);
    /// <summary>Per-label world-offset from default position. Index matches Labels list (0=type,1=name,2+=params).</summary>
    public List<(double DX, double DY)> LabelOffsets { get; } = new();

    /// <summary>Whether to render the type label (e.g. "Z2P", "R"). Seeded from registry default at placement; overridable per-instance.</summary>
    public bool ShowTypeLabel    { get; set; } = true;
    /// <summary>Whether to render the instance name (e.g. "R1", "Z1"). Seeded from registry default at placement; overridable per-instance.</summary>
    public bool ShowInstanceName { get; set; } = true;

    /// <summary>
    /// Whether to draw this instance's FOOTPRINT as a third label — brief-footprint-2 R-fp2-5a.
    ///
    /// <para><b>Default false</b>, and persisted only when explicitly toggled, so a <c>.csch</c>
    /// gains nothing until somebody asks for it. Nothing is drawn when the footprint is None,
    /// whatever this says (R-fp2-5d) — a label reading nothing is still a row that would push the
    /// block down.</para>
    ///
    /// <para>The row goes on the END, after the parameter labels, and that is the whole reason it
    /// exists as a separate flag rather than as a parameter with <c>ShowOnSchematic</c>: the label
    /// convention is index 0 = type, 1 = name, 2+ = params, and a footprint parameter appearing
    /// among the params would shift every stored parameter-label offset in every existing
    /// <c>.csch</c>, moving every hand-placed label on every drawing anyone has made (R-fp2-5c).</para>
    /// </summary>
    public bool ShowFootprintLabel { get; set; }

    /// <summary>
    /// Whether the <c>File</c> label reads the file NAME alone (<c>File = spiral.s2p</c>) rather
    /// than the stored path (GitHub issue #31). Display only: the stored path is untouched, and
    /// hiding the label altogether is the <c>File</c> parameter's own <c>ShowOnSchematic</c>.
    /// Default false, and persisted only when set, so an untouched <c>.csch</c> stays byte-identical.
    /// </summary>
    public bool ShowFileNameOnly { get; set; }

    /// <summary>The last segment of a stored path, whichever separator it was written with — a
    /// <c>.csch</c> authored on Windows still shows its file name on macOS.</summary>
    public static string FileNameOf(string path)
    {
        int cut = path.LastIndexOfAny(['/', '\\']);
        return cut >= 0 && cut < path.Length - 1 ? path[(cut + 1)..] : path;
    }

    /// <summary>
    /// The stored <c>Footprint</c> reference — <c>smt:&lt;case&gt;@&lt;density&gt;</c>, a relative
    /// path, or null for None. Read through the established accessor shape, and NEVER normalised,
    /// rewritten or re-derived (R-fp2-1c): a stored reference the application rewrites is a
    /// reference that changes under a user who did not change it.
    ///
    /// <para><b>Always null on a wBond and on a line kind</b>, whatever it carries: a wirebond is
    /// made by a bonding machine and a transmission or microstrip line is drawn from its own geometry
    /// (<see cref="FootprintDefaults.IsOffered"/>), so neither has a land pattern,
    /// and a <c>Footprint</c> on one (written before the Inspector stopped offering it) is drawn by
    /// nothing, placed by nothing and exported by nothing. It is left in the file rather than
    /// deleted — still never rewritten.</para>
    /// </summary>
    public string? Footprint
    {
        get
        {
            if (PackageType() is { } package) return PackageFootprint(package);
            if (Symbol == SymbolKind.WBond || !FootprintDefaults.IsOffered(Symbol)) return null;
            var p = Parameters.FirstOrDefault(q =>
                q.Name.Equals(ArtworkParameters.FootprintName, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(p?.Expression) ? null : p!.Expression;
        }
    }

    /// <summary>The package type a Package part's parameter names, the default where it names none; null for every other kind.</summary>
    public PackageType? PackageType()
        => Symbol != SymbolKind.Package ? null
         : PackageTypes.WithFlange(PackageTypes.Find(ParamText(CircuitRF.Core.Devices.PackageModel.PackageParameter)) ?? PackageTypes.Default, PackageFlangeMil());

    /// <summary>What a BUMPS draws for its map; null for every other kind.</summary>
    public BumpsFrame? BumpsGlyph() => Symbol == SymbolKind.Bumps ? BumpsFrame.Of(ParamText(CircuitRF.Core.Devices.BumpsModel.MapParameter)) : null;

    /// <summary>The frame thickness a Package part states, in mils; null where it follows the type, or does not read.</summary>
    private int? PackageFlangeMil()
        => PackageFlange.TryParse(ParamText(CircuitRF.Core.Devices.PackageModel.FlangeParameter), out int? mil) ? mil : null;

    /// <summary>The parameter values that name a built-in land pattern, by parameter name; null where it is not a package's.</summary>
    public static IReadOnlyList<(string Name, string Value)>? PackageValuesOf(string? footprint)
        => !FootprintRef.TryParse(footprint, out var r, out _) || r!.PackageName is not { } package ? null
         : [(CircuitRF.Core.Devices.PackageModel.PackageParameter, package), (CircuitRF.Core.Devices.PackageModel.DensityParameter, r.Density.ToString()),
            (CircuitRF.Core.Devices.PackageModel.FlangeParameter, r.FlangeMil is { } mil ? PackageFlange.Name(mil) : PackageFlange.Typical),
            (CircuitRF.Core.Devices.PackageModel.BiasLeadsParameter, r.StraightBias ? PackageBiasLeads.Straight : PackageBiasLeads.Bent)];

    /// <summary>A Package part's land pattern: its own type's, at its own density, flange and bias leads. Never a stored Footprint, which could name
    /// another package than the one drawn and simulated.</summary>
    private string PackageFootprint(PackageType package)
        => FootprintRef.For(package, GetEnumParam(CircuitRF.Core.Devices.PackageModel.DensityParameter, FootprintRef.DefaultDensity)).WithFlange(PackageFlangeMil())
            .WithStraightBias(PackageBiasLeads.IsStraight(ParamText(CircuitRF.Core.Devices.PackageModel.BiasLeadsParameter))).ToString();

    /// <summary>
    /// What the third label reads: the case code alone (<c>0402</c>), a Custom <c>.clay</c>'s file
    /// name without its extension, or a workspace cell's folder name. Empty when there is nothing
    /// to draw — no footprint, or the label turned off.
    ///
    /// <para>R-fp2-5b: NOT the whole reference string and not the density. <c>smt:0402@N</c> is
    /// machine spelling on a human drawing.</para>
    /// </summary>
    /// <summary>A composed FET's switch annotation — <c>linear C · no gate lag</c> — or empty at the defaults and for every
    /// other kind (brief-modelcomposer-21 R-mc21-7).</summary>
    public string SwitchesLabelText()
        => Symbol != SymbolKind.ComposedFET ? ""
         : CircuitRF.Core.Devices.Composed.ComposedSwitches.Annotate(
               name => Parameters.FirstOrDefault(p => p.Name == name)?.Expression);

    public string FootprintLabelText()
    {
        if (!ShowFootprintLabel) return "";
        return FootprintDisplayName(Footprint);
    }

    /// <summary>The human spelling of one footprint reference, with no instance in hand — shared by
    /// the label and by anything else that has to show a stored choice as a person wrote it.</summary>
    public static string FootprintDisplayName(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return "";

        if (FootprintRef.IsBuiltInReference(reference))
            return FootprintRef.TryParse(reference, out var parsed, out _)
                ? parsed!.Code
                // A malformed or unknown built-in is shown AS ITSELF rather than hidden, for the
                // same reason the picker keeps an unresolvable row (R-fp2-4e).
                : reference.Trim();

        string name = reference.Replace('\\', '/').TrimEnd('/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        return name.EndsWith(".clay", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name;
    }

    /// <summary>
    /// Whether to draw this instance's PIN names beside its pins. <b>Three-state, and null is the
    /// ordinary case</b>: null lets the symbol decide — each pin that carries a stated name rather
    /// than its own ordinal draws it (<see cref="SymbolPinNames"/>) — while true draws every pin's
    /// name, ordinals included, and false draws none.
    ///
    /// <para>Tri-state rather than a plain bool because the default is a property of the SYMBOL, and
    /// the symbol can change under a placed instance: a librarian who names a cell's pins should see
    /// the names appear on instances already on the canvas, which a bool captured at placement could
    /// never do. Only an explicit toggle writes it, and only an explicit toggle is persisted.</para>
    ///
    /// <para>Applies to cell-reference instances only. A built-in draws its pin labels as text inside
    /// its own artwork, so honouring this there would double every one of them.</para>
    /// </summary>
    public bool? ShowPinNames { get; set; }

    public (double DX, double DY) GetLabelOffset(int index)
        => SchematicComponent.LabelOffsetAt(LabelOffsets, index);

    private const double HalfBound = 200.0;  // matches SchematicModelBuilder

    public (double MinX, double MinY, double MaxX, double MaxY) GetBoundingBox()
        => (X - HalfBound, Y - HalfBound, X + HalfBound, Y + HalfBound);

    /// <summary>World coordinates of a port by 0-based port index.</summary>
    public (double X, double Y) GetPortWorldCoord(int portIndex)
    {
        var ports = IsSnpBox
            ? GetEffectiveSnpPortDefs()
            : SymbolPortDefs.For(this);
        if ((uint)portIndex >= (uint)ports.Length)
            throw new ArgumentOutOfRangeException(nameof(portIndex));
        var (_, lx, ly) = ports[portIndex];
        return SchematicGeometry.LocalToWorld(lx, ly, X, Y, Rotation, MirrorX);
    }

    /// <summary>
    /// The number of terminals this component actually presents on the schematic — what a land
    /// pattern's pad count has to equal (brief-footprint-3 R-fp3-5a).
    ///
    /// <para><b>Not <see cref="PortCount"/>, and the difference is the one that bites.</b> An
    /// <c>SnP</c> with <c>RefNode</c> set generates a reference pin of its own
    /// (<see cref="GetEffectiveSnpPortDefs"/>), so a 2-port S2P is THREE terminals and does not fit a
    /// two-pad chip land. <c>PortCount</c> answers "how many ports does the file have", which is a
    /// different question and the wrong one here.</para>
    ///
    /// <para>Stated once, here, rather than at each caller: a second copy of the <c>+ RefNode</c> rule
    /// is a copy that disagrees the first time the pin generation changes.</para>
    /// </summary>
    public int EffectivePortCount =>
        // A package meets the board at its outside pins; its inside ones are the bond wires'.
        IsSnpBox ? GetEffectiveSnpPortDefs().Length : PackageType() is { } package ? package.OuterPinCount : PortCount;

    /// <summary>How many pads a land pattern for this component has: its ports, less a cutout package's flange
    /// (<see cref="CircuitRF.Core.Packages.PackageType.BoardPinCount"/>).</summary>
    public int BoardPortCount => PackageType()?.BoardPinCount ?? EffectivePortCount;

    /// <summary>The kinds drawn as the Touchstone box: pins from the port count, and for an SnP also from its layout parameters.</summary>
    internal bool IsSnpBox => Symbol is SymbolKind.Snp or SymbolKind.EmFieldData or SymbolKind.Deembed;

    internal (string Name, float LocalX, float LocalY)[] GetEffectiveSnpPortDefs()
    {
        // An SnP drawn as a built-in part (brief vendorlib-11): port k is that glyph's pin k.
        if (SnpGlyph.Of(this) is { } glyph) return SymbolPortDefs.For(glyph, PortCount);
        bool refNode = GetBoolParam("RefNode");
        SnpPinConfig cfg = GetEnumParam<SnpPinConfig>("PinConfig", Symbol == SymbolKind.Deembed ? SnpPinConfig.SplitLR : SnpPinConfig.Standard);
        SnpPitch pitch   = GetEnumParam<SnpPitch>("Pitch", SnpPitch.Loose);
        return SymbolPortDefs.GenerateSnpPorts(PortCount, refNode, cfg, pitch);
    }

    /// <summary>Reads a boolean instance param by name (case-insensitive "true"). Used by SnP
    /// (RefNode) and the Tuner family (ShowBias).</summary>
    private bool GetBoolParam(string name)
    {
        var p = Parameters.FirstOrDefault(q => q.Name == name);
        return p is not null && p.Expression.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads an enum-valued instance param by name. Used by SnP (PinConfig/Pitch) and by
    /// Match (Form).</summary>
    private T GetEnumParam<T>(string name, T defaultVal) where T : struct, Enum
    {
        var p = Parameters.FirstOrDefault(q => q.Name == name);
        if (p is not null && Enum.TryParse<T>(p.Expression, ignoreCase: true, out var v)) return v;
        return defaultVal;
    }

    /// <summary>
    /// The network form the <c>Match</c> glyph draws — the <c>Form</c> ECHO parameter, which the
    /// Designer rewrites on every commit (match.md §7.2). A design saved before forms existed carries
    /// no <c>Form</c> at all and reads as <see cref="NetworkForm.Bandpass"/>, which is what it is.
    ///
    /// <para>The echo, not the <c>Design</c> payload: this runs on every model rebuild, for every
    /// component, and base64-decoding a JSON document to choose a glyph is not what that path is for.
    /// The echo cannot become a second INPUT here — the engine reads the payload and only the payload —
    /// and it is not hand-editable, because a Match exposes no generic parameter rows
    /// (<c>ParameterEditorViewModel.IsMatchPanelParameter</c>).</para>
    /// </summary>
    private NetworkForm MatchGlyphForm() => GetEnumParam("Form", NetworkForm.Bandpass);

    /// <summary>The band count the <c>Match</c> glyph draws — the <c>Bands</c> echo (match.md §18).</summary>
    private int MatchGlyphBands()
    {
        var p = Parameters.FirstOrDefault(q => q.Name == "Bands");
        return p is not null && int.TryParse(p.Expression, out int n) && n >= 1 ? n : 1;
    }

    // ── The four DYNAMIC system glyphs (brief-sys-1) ──────────────────────────
    // Each reads ONE instance parameter and picks a cached variant, the same mechanism SnP's
    // RefNode/PinConfig/Pitch and Match's Form already use. A schematic saved before these existed
    // carries no such parameter and reads as the default, which is what it was.

    /// <summary>The direction the <c>Circulator</c> glyph's arrow turns.</summary>
    private CirculatorDirection CirculatorGlyphDirection()
        => GetEnumParam("Direction", CirculatorDirection.CW);

    /// <summary>The position the SPST <c>Switch</c> glyph's blade is drawn in.</summary>
    private SwitchState SwitchGlyphState() => GetEnumParam("State", SwitchState.On);

    /// <summary>
    /// The throw the SPDT <c>SwitchD</c> glyph's blade points at, or
    /// <see cref="SwitchThrow.None"/> when it is on neither.
    ///
    /// <para><see cref="SwitchThrow"/>'s throws are numbered 1 and 2 rather than 0 and 1 precisely
    /// so this can go through the ordinary enum reader: the parameter is written <c>1</c> or
    /// <c>2</c>, and <c>Enum.TryParse</c> resolves a bare numeral against the underlying value.
    /// <c>0</c> resolves to <see cref="SwitchThrow.None"/> for the same reason — and a numeral
    /// outside 0…2 resolves to an UNDEFINED value, which
    /// <see cref="BuiltInSymbols.PrimitivesForSwitchD"/> normalizes to None rather than letting it
    /// fall into a branch that draws a connection.</para>
    ///
    /// <para>The fallback is <see cref="SwitchThrow.T1"/> and not None, because it is reached only
    /// when the expression is not a numeral at all — a variable or a sweep parameter, which the glyph
    /// cannot resolve — and the parameter's own default is 1. A switch showing its default position
    /// is a better guess there than one showing itself disconnected.</para>
    /// </summary>
    private SwitchThrow SwitchDGlyphThrow() => GetEnumParam("State", SwitchThrow.T1);

    /// <summary>The network form the <c>Filter</c> glyph draws — Match's own <c>Form</c> spelling,
    /// because it is Match's own glyph.</summary>
    private NetworkForm FilterGlyphForm() => GetEnumParam("Form", NetworkForm.Bandpass);

    /// <summary>
    /// The per-instance glyph for a kind that draws itself differently depending on a parameter, or
    /// null for every other kind. ONE definition, read by both <see cref="ToRenderComponent"/> and
    /// <see cref="ComputeGlyphBb"/> — the two used to repeat the same if-chain, and a kind added to
    /// one and not the other renders at one size and is hit-tested at another.
    /// </summary>
    /// <summary>The symbol this instance is drawn with: its per-instance glyph, else its kind's. What a cell that replaces it takes its own symbol
    /// from (brief S2L-2, <see cref="InstanceSwap.DeriveSymbol"/>), so the pins stay where the wires meet them.</summary>
    internal Symbol? DrawnSymbol() => CellRef is not null ? null : InstanceGlyph() ?? BuiltInSymbols.Primitives(Symbol, PortCount);

    private Symbol? InstanceGlyph() => Symbol switch
    {
        SymbolKind.Snp when SnpGlyph.Of(this) is { } glyph => BuiltInSymbols.Primitives(glyph, PortCount),
        SymbolKind.Snp => BuiltInSymbols.PrimitivesForSnp(
            PortCount, GetBoolParam("RefNode"),
            GetEnumParam<SnpPinConfig>("PinConfig", SnpPinConfig.Standard),
            GetEnumParam<SnpPitch>("Pitch", SnpPitch.Loose),
            SnpPortLabels),
        SymbolKind.EmFieldData => BuiltInSymbols.PrimitivesForEmFieldData(PortCount, SnpPortLabels),
        SymbolKind.Deembed => BuiltInSymbols.PrimitivesForDeembed(
            PortCount, GetBoolParam("RefNode"),
            GetEnumParam<SnpPinConfig>("PinConfig", SnpPinConfig.SplitLR),
            GetEnumParam<SnpPitch>("Pitch", SnpPitch.Loose),
            SnpPortLabels),
        SymbolKind.Tuner or SymbolKind.SourceTuner or SymbolKind.LoadTuner
            => BuiltInSymbols.PrimitivesForTuner(Symbol, GetBoolParam("ShowBias")),
        SymbolKind.Match      => BuiltInSymbols.PrimitivesForMatch(MatchGlyphForm(), MatchGlyphBands()),
        SymbolKind.Circulator => BuiltInSymbols.PrimitivesForCirculator(CirculatorGlyphDirection()),
        SymbolKind.Switch     => BuiltInSymbols.PrimitivesForSwitch(SwitchGlyphState()),
        SymbolKind.SwitchD    => BuiltInSymbols.PrimitivesForSwitchD(SwitchDGlyphThrow()),
        SymbolKind.Filter     => BuiltInSymbols.PrimitivesForFilter(FilterGlyphForm()),
        // brief-paa-5 — the aperture, the beam and the pins, from the resolved lattice, Off and steering.
        SymbolKind.PhasedArray => BuiltInSymbols.PrimitivesForPhasedArray(ArrayGlyph()),
        // the sector at the instance's Angle, one or two of them by Sides; the pin never moves
        SymbolKind.MRadial => BuiltInSymbols.PrimitivesForRadialStub(RadialStubGlyph.Of(Parameters, Nominal)),
        // the pad at the instance's own W to L ratio, about its pin
        SymbolKind.BondPad => BuiltInSymbols.PrimitivesForBondPad(BondPadGlyph.Of(Parameters, Nominal)),
        // one bump, two, or three for three and more; three too while the N written has no value yet, the widest
        SymbolKind.Bump => BuiltInSymbols.PrimitivesForBump(
            Parameters.FirstOrDefault(p => p.Name == "N") is not { Expression.Length: > 0 } n ? 1
            : (Nominal ?? SchematicNominal.Empty).Real(n.Expression, null) is { } count ? (int)Math.Clamp(count, 1, 3) : 3),
        // brief-pch-8 — only the pins the channel has
        SymbolKind.PropagationChannel => BuiltInSymbols.PrimitivesForPropagationChannel(PortCount),
        // The model's own terminal names where the file has been read, numbers otherwise. The
        // lookup is a dictionary probe and NOTHING else — see
        // VerilogAModelIntrospection.CachedTerminalLabels for why this path may not describe a file
        // itself (it would put a worker launch inside a glyph rebuild). Geometry is identical either
        // way, so a component that has not been described yet is drawn exactly as it always was.
        // A lumped realisation or a resistive pad: its layout's box, from its own words, never from its pin count alone.
        SymbolKind.Mwpd or SymbolKind.Mblc or SymbolKind.Mrrc or SymbolKind.Mcbl or SymbolKind.Mrpad
            when LumpedLayout() is { } lumped => BuiltInSymbols.PrimitivesForLumped(Symbol, lumped),
        SymbolKind.Package    => BuiltInSymbols.PrimitivesForPackage(PackageType()!),
        SymbolKind.Bumps      => BuiltInSymbols.PrimitivesForBumps(BumpsGlyph()!),
        SymbolKind.VerilogA   => BuiltInSymbols.PrimitivesForVerilogA(
            PortCount,
            VerilogAModelIntrospection.CachedTerminalLabels(
                ParamText(CircuitRF.Core.Devices.ComponentModelFactory.VerilogAFileParam),
                ParamText(CircuitRF.Core.Devices.ComponentModelFactory.VerilogAModelParam))),
        _ => null,
    };

    /// <summary>One parameter's expression as written, trimmed, or "" when the component has no such
    /// parameter.</summary>
    private string ParamText(string name)
        => Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.Ordinal))
                     ?.Expression?.Trim() ?? "";

    /// <summary>
    /// The parameters this component renders as schematic labels, in display order — the single
    /// definition every label consumer reads, so the renderer, the bounding box and the label-offset
    /// bookkeeping cannot disagree about how many labels there are.
    ///
    /// <para><b>A <c>Match</c> renders NONE of its parameters</b> (owner, 2026-08-28). Its own
    /// parameters are a design payload plus the echoes of it, and the two questions the schematic
    /// used to answer with "F1 = 1.8 GHz, F2 = 2.2 GHz, Order = 4" — what band, how big — are now
    /// answered by the GLYPH itself (form and band count, match.md §8.4) and, in full, by the Match
    /// Designer, which is the only place any of them can be edited. This is enforced here and not
    /// only by the registry defaults, because an instance placed before this change carries
    /// <c>ShowOnSchematic = true</c> on three of them in its own file.</para>
    /// </summary>
    public IEnumerable<EditableParameter> LabelParameters()
        => Symbol == SymbolKind.Match
            ? []
            // `Footprint` never draws as a parameter line, whatever its ShowOnSchematic says. It has
            // exactly one drawn form — the third label, reading the case code alone (R-fp2-5b) — and
            // a second one reading `Footprint = smt:0402@N` is the machine spelling the brief calls a
            // defect. Nothing in the application writes it with the flag set (both the placement
            // path and the picker clear it), but EditableParameter's own default is true, so a
            // hand-written .csch or an import would reach exactly that.
            // A blank IC states nothing, so it draws nothing: the editor offers the row on every C and L.
            : Parameters.Where(p => p.ShowOnSchematic &&
                                    !ArtworkParameters.IsArtworkOnly(p.Name) &&
                                    !IsBlankInitialCondition(p));

    /// <summary>An unstated starting voltage or current (<see cref="ComponentTypeRegistry.InitialConditionParameter"/>).</summary>
    public bool IsBlankInitialCondition(EditableParameter p)
        => string.IsNullOrWhiteSpace(p.Expression) && ComponentTypeRegistry.InitialConditionParameter(Symbol)?.Name == p.Name;

    /// <summary>
    /// Number of schematic ports on this symbol.
    /// For variadic-port types (ZPort, Sdd) this reads the NumPorts parameter; for all
    /// other types it delegates to SymbolPortDefs.
    /// </summary>
    /// <summary>brief-paa-5 — the VARs this component's expressions resolve against at the nominal point, for a symbol drawn from its
    /// resolved parameters (a Phased Antenna Array's, an MRADIAL's). Set by the render and the extraction, per frame; null resolves literals only.</summary>
    public SchematicNominal? Nominal { get; set; }

    /// <summary>brief-paa-5 — this Phased Antenna Array's symbol variant, from its parameters resolved in <see cref="Nominal"/>.</summary>
    public PhasedArrayGlyph ArrayGlyph() => PhasedArrayGlyph.Of(Parameters, Nominal);

    /// <summary>
    /// brief-paa-5 R-paa5-5 — what a hover on pin <paramref name="portIndex"/> (0-based) of an Elements-mode Phased Antenna Array says:
    /// <c>element n — row r, col c — x, y</c>, the position from the array's centre in the unit dx is written in. Null for any other
    /// component, for Feed mode, and for a pin past the lattice.
    /// </summary>
    public string? PhasedArrayPinHover(int portIndex)
    {
        if (Symbol != SymbolKind.PhasedArray) return null;
        var g = ArrayGlyph();
        if (g.Feed || portIndex < 0 || portIndex >= g.Count) return null;
        int n = portIndex + 1, row = (n - 1) / g.Cols + 1, col = (n - 1) % g.Cols + 1;
        string text = $"element {n} — row {row}, col {col}";
        var nominal = Nominal ?? SchematicNominal.Empty;
        (double? Metres, string? Unit) Length(string name)
        {
            if (Parameters.FirstOrDefault(p => p.Name == name) is not { } p) return (null, null);
            string? unit = CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(p.Unit) is { Length: > 0 } u ? u : null;
            var (expr, inline) = unit is null ? CircuitRF.Core.Expressions.Units.LiftInlineUnit(p.Expression) : (p.Expression, null);
            return (nominal.Real(expr, unit ?? inline), unit ?? inline);
        }
        var (dx, dxUnit) = Length("dx");
        var (dy, _) = Length("dy");
        if (dx is not > 0 && g.Cols > 1 || dy is not > 0 && g.Rows > 1) return text;
        var lattice = new CircuitRF.Core.Devices.Arrays.ArrayLattice(g.Rows, g.Cols, dx ?? 0, dy ?? 0,
            g.Tri ? CircuitRF.Core.Devices.Arrays.ArrayLatticeKind.Tri : CircuitRF.Core.Devices.Arrays.ArrayLatticeKind.Rect);
        var (x, y) = lattice.Position(portIndex);
        return $"{text} — {CircuitRF.Core.Devices.PhasedArrayModel.InUnit(x, dxUnit)}, {CircuitRF.Core.Devices.PhasedArrayModel.InUnit(y, dxUnit)}";
    }

    /// <summary>brief-paa-3 — a Phased Antenna Array's pin count from its literal parameters: one in Feed mode, Rows × Cols in Elements
    /// mode, 4 × 4 when they are not whole numbers (brief-paa-5's default variant).</summary>
    public static int PhasedArrayPins(IEnumerable<EditableParameter> parameters) => PhasedArrayGlyph.Of(parameters, null).PinCount;

    /// <summary>The lumped layout this part draws, from its own rows: MWPD, MBLC, MRRC or MCBL with <c>Realization = Lumped</c>
    /// (MWPD's π or T by <c>Arm</c>), and a resistive pad by its <c>Form</c>; null for anything else.</summary>
    public CircuitRF.Core.Devices.Microstrip.LumpedTopology? LumpedLayout()
        => Symbol is SymbolKind.Mwpd or SymbolKind.Mblc or SymbolKind.Mrrc or SymbolKind.Mcbl or SymbolKind.Mrpad
            ? CircuitRF.Core.Devices.Microstrip.LumpedPlan.LayoutFor(ComponentTypeRegistry.EngineReference(Symbol),
                name => Parameters.FirstOrDefault(q => q.Name == name)?.Expression)
            : null;

    /// <summary>brief-pch-8 — SymbolPortDefs' pin code for a Propagation Channel: 2 both pins, 1 the receive pin alone (Tx= names an
    /// instance), 3 the transmit pin alone (Rx= does), 0 none.</summary>
    public static int ChannelPinCode(IEnumerable<EditableParameter> parameters)
    {
        bool Named(string n) => parameters.Any(q => q.Name == n && q.Expression.Trim().Trim('"').Length > 0);
        bool tx = !Named("Tx"), rx = !Named("Rx");
        return tx && rx ? 2 : rx ? 1 : tx ? 3 : 0;
    }

    public int PortCount
    {
        get
        {
            // VerilogA is variadic too, but on its OWN parameter: "NumPorts" means ports, and a
            // compact model's terminals are not ports — a four-terminal MOSFET is not a four-port.
            if (Symbol is SymbolKind.VerilogA)
            {
                var pins = Parameters.FirstOrDefault(q => q.Name == "Pins");
                return pins is not null && int.TryParse(pins.Expression, out int np) && np >= 1 ? np : 2;
            }

            // Drawn metal draws one pin per PinX[k] row, k = 1, 2, … to the first missing one (brief-pcd-3 D2).
            if (Symbol is SymbolKind.MShape)
                return CircuitRF.Core.Devices.MShapeModel.PinCountOf(Parameters.Select(q => q.Name));

            // A package's leads and its pad, outside and inside.
            if (PackageType() is { } package) return package.PinCount;

            // Two pins for each net a BUMPS lists.
            if (BumpsGlyph() is { } bumps) return bumps.Pins.Length;

            // A Phased Antenna Array in Elements mode draws one pin per element, Rows × Cols of them.
            if (Symbol is SymbolKind.PhasedArray) return ArrayGlyph().PinCount;

            // A lumped realisation draws its layout's pins (LumpedPlan): MWPD's π or T by Arm, MBLC's, MRRC's, MCBL's lattice, and a
            // resistive pad's form's. A plain word only, as N is a plain number.
            if (LumpedLayout() is { } lumped) return lumped.Pins.Count;

            // brief-pch-8 — a Propagation Channel's pins as SymbolPortDefs' code: an end naming an instance has none.
            if (Symbol is SymbolKind.PropagationChannel) return ChannelPinCode(Parameters);

            // A rat-race's coupled-line form adds G2 and G4, its section's grounded ends. A plain word only.
            if (Symbol is SymbolKind.Mrrc)
                return Enum.TryParse(Parameters.FirstOrDefault(q => q.Name == "Form")?.Expression?.Trim(), ignoreCase: true,
                           out CircuitRF.Core.Devices.Microstrip.RatRaceForm form) && form == CircuitRF.Core.Devices.Microstrip.RatRaceForm.CoupledLine
                    ? 6 : 4;
            // A Wilkinson divider's N is its number of sections; it draws 3 + 2·N pins. A plain number only — an expression
            // is the one-section divider's five, as the plan cannot be asked for more pins than the symbol draws.
            if (Symbol is SymbolKind.Mwpd)
            {
                var sections = Parameters.FirstOrDefault(q => q.Name == "N");
                return sections is not null && int.TryParse(sections.Expression, out int ns) && ns is >= 1 and <= CircuitRF.Core.Devices.Microstrip.WilkinsonPlan.MaxSections
                    ? 3 + 2 * ns : 5;
            }

            // N coupled strips draw 2·N pins, each strip's two ends. A plain number only — an expression is the default
            // three strips, as the model cannot be asked for more pins than the symbol draws.
            if (Symbol is SymbolKind.MCLineN)
            {
                var strips = Parameters.FirstOrDefault(q => q.Name == "N");
                return 2 * (strips is not null && int.TryParse(strips.Expression, out int nl) && nl >= 2
                    ? nl : CircuitRF.Core.Devices.MicrostripMultiLineModel.DefaultStrips);
            }

            // A Bagley divider's N is its number of outputs, odd; it draws N + 1 pins. A plain number only, as MWPD's N.
            if (Symbol is SymbolKind.Mbpd)
            {
                var ways = Parameters.FirstOrDefault(q => q.Name == "N");
                return ways is not null && int.TryParse(ways.Expression, out int nb)
                       && nb is >= 3 and <= CircuitRF.Core.Devices.Microstrip.BagleyPlan.MaxWays && nb % 2 == 1 ? nb + 1 : 4;
            }

            // A ladder draws a G pin per shorted stub arm and shunt site in its list and two per series site; a list that
            // does not parse draws the two pins.
            if (Symbol is SymbolKind.Mlad)
                return 2 + CircuitRF.Core.Devices.Microstrip.LadderPlan.Grounds(
                    Parameters.FirstOrDefault(q => q.Name == "Sections")?.Expression);

            // A coupler's Tandem adds its crossovers' four landings; an interdigitated coupler's Fingers sets 2·N pins. Plain
            // numbers only, as MWPD's N.
            if (Symbol is SymbolKind.Mclc)
                return double.TryParse(Parameters.FirstOrDefault(q => q.Name == "Tandem")?.Expression,
                           System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tv)
                       && tv != 0 ? 8 : 4;
            if (Symbol is SymbolKind.Midc)
            {
                var fingers = Parameters.FirstOrDefault(q => q.Name == "Fingers");
                return fingers is not null && int.TryParse(fingers.Expression, out int nf) && nf is 4 or 6 or 8 ? 2 * nf : 8;
            }

            // A coupled array draws 1, 2 and a pin on each shorted or loaded end, which its N, Form, Feed and Ends set.
            // Plain words and a plain N only — anything else is the default array's pins, as for MWPD.
            if (Symbol is SymbolKind.Mcla)
            {
                string? Text(string name) => Parameters.FirstOrDefault(q => q.Name == name)?.Expression;
                return CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.PinCountOf(Text("N"), Text("Form"), Text("Feed"),
                           Text("Ends")) ?? CircuitRF.Core.Devices.Microstrip.CoupledArrayPlan.DefaultPinCount;
            }

            // The Combiner's N is its number of PATHS; it draws N + 1 pins, the common port with them.
            if (Symbol is SymbolKind.Combiner)
            {
                var ways = Parameters.FirstOrDefault(q => q.Name == "N");
                return ways is not null && int.TryParse(ways.Expression, out int nw) && nw >= 2 ? nw : 2;
            }

            if (Symbol is SymbolKind.ZPort or SymbolKind.Sdd or SymbolKind.Snp or SymbolKind.EmFieldData or SymbolKind.Deembed)
            {
                var p = Parameters.FirstOrDefault(q => q.Name == "NumPorts");
                if (p is not null && int.TryParse(p.Expression, out int n) && n >= 1)
                    return n;
                return 2; // default for variadic types when NumPorts not yet set
            }
            return SymbolPortDefs.For(Symbol).Length;
        }
    }

    /// <summary>
    /// True for a vendor library part drawn as the built-in C or L — the parts whose value is shown on
    /// a label row of its own, <c>C = 1.5 pF</c> (<see cref="ToRenderComponent"/>). Decided from the instance's own
    /// parameters, so the row exists whether or not the library is indexed yet.
    /// </summary>
    private string VendorGlyphLetter()
        => (Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.GlyphParameter)?.Expression ?? "").Trim().ToUpperInvariant();

    /// <summary>True when this instance draws a vendor part's value on a label row of its own — the
    /// row after the parameter rows, before the footprint row. The hit-test and the label-block
    /// gestures count it from here so they cannot disagree with <see cref="ToRenderComponent"/>.</summary>
    public bool HasVendorValueRow => HasVendorCaptionRow();

    private bool HasVendorCaptionRow()
    {
        if (Symbol != SymbolKind.SpiceModel) return false;
        string? Param(string name) => Parameters.FirstOrDefault(p => p.Name == name)?.Expression;
        return VendorLibraries.VendorPartPlacement.GlyphKind(Param(SpiceModelSymbolProvider.GlyphParameter)) is not null
            && VendorLibraries.VendorLibraryRefs.IsVendorRef(Param(SpiceModelSymbolProvider.FileParameter));
    }

    /// <summary>
    /// The type-label text exactly as it renders — the cell folder name for a cell reference
    /// (derived from CellRef, never a second persisted field that could drift), the registry
    /// display name otherwise.
    ///
    /// <para>One definition, shared by <see cref="ToRenderComponent"/>, the label hit-test, and the
    /// inline editor's seed value. They MUST agree: the hit-test sizes the clickable zone from the
    /// text's own length, so a second copy here puts the zone somewhere the text is not — which is
    /// exactly how a kit part's Type label became unclickable.</para>
    /// </summary>
    public string TypeLabelText()
    {
        if (CellRef is not null) return Path.GetFileName(CellRef.Replace('\\', '/').TrimEnd('/'));   // a file saved on Windows holds backslashes

        // A SpiceModel labels itself with the DEFINITION it runs, for the same reason a cell
        // reference labels itself with the cell folder: "SPICE" on every one of them says nothing a
        // reader needs, and the model's own name is the one fact that distinguishes two instances
        // sitting side by side. Derived, never a second persisted field that could drift. Falls back
        // to the file's own stem while the definition is unset (a single-definition file is the
        // common case and never needs one typed), and to the registry name while both are blank.
        if (Symbol == SymbolKind.SpiceModel)
        {
            string name = (Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.NameParameter)
                               ?.Expression ?? "").Trim();
            if (name.Length > 0) return name;

            string file = (Parameters.FirstOrDefault(p => p.Name == SpiceModelSymbolProvider.FileParameter)
                               ?.Expression ?? "").Trim();
            if (file.Length > 0)
            {
                string stem = Path.GetFileNameWithoutExtension(file.Replace('\\', '/'));
                if (stem.Length > 0) return stem;
            }
        }

        return ComponentTypeRegistry.DisplayName(Symbol, PortCount);
    }

    /// <summary>Convert to the immutable render type, with port connection state.</summary>
    /// <param name="isPointConnected">World-coordinate connectivity predicate.</param>
    /// <param name="cellRefResolution">
    /// Non-null for cell-reference components (CellRef != null).
    /// Resolved → use resolved symbol pins+primitives; NotFound/PrimaryMissing → no pins, glyph placeholder.
    /// Null → built-in component path (unchanged).
    /// </param>
    public SchematicComponent ToRenderComponent(
        Func<double, double, bool>? isPointConnected = null,
        CellSymbolResolution? cellRefResolution = null)
    {
        List<SchematicPortDef> ports;
        CellSymbolState? cellRefState = null;
        IReadOnlyList<SymbolPrimitive>? cellRefPrimitives = null;
        Symbol? instanceSymbol = null;

        // Per-instance glyph: SnP varies by RefNode/PinConfig/Pitch; the Tuner family varies by
        // ShowBias; Match varies by Form and Bands (match.md §8.4); the circulator, the two
        // switches and the filter vary by Direction / State / Form (brief-sys-1).
        if (cellRefResolution is null) instanceSymbol = InstanceGlyph();

        if (cellRefResolution is not null)
        {
            cellRefState = cellRefResolution.State;
            // A symbol on ANY state, not only Resolved: a NotFound that states its own glyph (a vendor
            // part whose library is missing) keeps its pins, so its wires still connect.
            if (cellRefResolution is { Symbol: { } resolvedSym })
            {
                cellRefPrimitives = resolvedSym.Primitives;
                ports = resolvedSym.Pins.Select(pin =>
                {
                    PortConnectionState state;
                    if (IsPortDetached(pin.PortIndex))
                    {
                        state = PortConnectionState.Unconnected;
                    }
                    else
                    {
                        var (wx, wy) = SchematicGeometry.LocalToWorld(
                            (float)pin.LocalX, (float)pin.LocalY, X, Y, Rotation, MirrorX);
                        state = (isPointConnected?.Invoke(wx, wy) ?? false)
                            ? PortConnectionState.Connected
                            : PortConnectionState.Unconnected;
                    }
                    // The pin's NAME, drawn on the schematic. Built-in components carry their pin
                    // labels as text inside their own artwork; a symbol read from a component
                    // library carries them here instead, and before this they were simply never
                    // drawn once the part was placed. Decided once, here, rather than per frame.
                    return new SchematicPortDef(
                        pin.Name ?? $"P{pin.PortIndex + 1}",
                        (float)pin.LocalX, (float)pin.LocalY,
                        state,
                        pin.NameAlign,
                        // A SpiceModel's box is generated by circuitRF with each port's name already
                        // written inside it (BuiltInSymbols.PrimitivesForNamedPortBox), so naming the
                        // pin again outside put every port name on the sheet twice.
                        ShowPinNames ?? (Symbol != SymbolKind.SpiceModel && SymbolPinNames.IsStated(pin.Name)),
                        Optional: Symbol == SymbolKind.ComposedFET && pin.PortIndex == 3,
                        Optical: PinTypes.IsOptical(pin));
                }).ToList();
            }
            else
            {
                // NotFound / PrimaryMissing: no pin geometry
                ports = [];
            }
        }
        else
        {
            var portDefs = instanceSymbol is not null
                ? instanceSymbol.Pins.Select(pin => (
                    Name: pin.Name ?? $"P{pin.PortIndex + 1}",
                    LocalX: (float)pin.LocalX,
                    LocalY: (float)pin.LocalY)).ToArray()
                : SymbolPortDefs.For(this);
            ports = portDefs.Select((p, i) =>
            {
                PortConnectionState state;
                if (IsPortDetached(i))
                {
                    state = PortConnectionState.Unconnected;
                }
                else
                {
                    var (wx, wy) = SchematicGeometry.LocalToWorld(p.LocalX, p.LocalY, X, Y, Rotation, MirrorX);
                    state = (isPointConnected?.Invoke(wx, wy) ?? false)
                        ? PortConnectionState.Connected
                        : PortConnectionState.Unconnected;
                }
                return new SchematicPortDef(p.Name, p.LocalX, p.LocalY, state);
            }).ToList();
        }

        // Labels in display order: type, instance name, then ShowOnSchematic params.
        // ShowTypeLabel/ShowInstanceName suppress the respective label (stored as ""); renderer skips empty strings.
        // For cell-reference components the type label is the cell folder name (derived from CellRef —
        // single source of truth, never a separate persisted field that could drift).
        // For built-ins the type label comes from the component registry.
        // Param format: "<Name> = <Expression> <Unit>" (spaces around =; unit omitted when empty).
        string typeLabel = ShowTypeLabel ? TypeLabelText() : "";
        var labels = new List<string>
        {
            typeLabel,
            ShowInstanceName ? InstanceName : "",
        };
        foreach (var p in LabelParameters())
        {
            if (string.IsNullOrEmpty(p.Expression)) continue;
            string expr = ShowFileNameOnly && p.Name == "File" ? FileNameOf(p.Expression) : p.Expression;
            string val = string.IsNullOrEmpty(p.Unit) ? expr : $"{expr} {p.Unit}";
            labels.Add(string.IsNullOrEmpty(p.Name) ? val : $"{p.Name} = {val}");
        }
        // A vendor part's value (the symbol's caption, from the library's index) on a line of its own
        // under the part number, where a built-in C or L shows its value. APPENDED after the parameter
        // rows, for R-fp2-5c's reason below: rows 0 and 1 are type and name in every stored LabelOffsets.
        // The row is held even while the index is still building (an empty label draws nothing), so the
        // rows after it do not move when the value arrives.
        if (HasVendorCaptionRow())
            labels.Add(ShowTypeLabel && cellRefResolution?.Caption is { Length: > 0 } value
                ? $"{VendorGlyphLetter()} = {value}"   // "C = 1.5 pF", the built-in value row's format
                : "");
        // R-fp2-5c: APPENDED, never inserted at 2. The existing convention is 0 = type, 1 = name,
        // 2+ = params, and putting the footprint among them would shift every stored
        // parameter-label offset in every .csch ever written by one row.
        string footprintLabel = FootprintLabelText();
        if (footprintLabel.Length > 0) labels.Add(footprintLabel);
        // A composed FET with a part of its model switched off says so, always (brief-modelcomposer-21 R-mc21-7) — appended
        // last for the footprint's reason, and drawn whatever its rows' ShowOnSchematic says.
        string switchesLabel = SwitchesLabelText();
        if (switchesLabel.Length > 0) labels.Add(switchesLabel);

        var bb = GetBoundingBox();
        var (glyphMinX, glyphMinY, glyphMaxX, glyphMaxY) = cellRefPrimitives is not null
            ? ComputeGlyphBb(cellRefPrimitives)
            : cellRefResolution is not null
                ? (X - 160, Y - 60, X + 160, Y + 60)   // NotFound / PrimaryMissing placeholder
                : instanceSymbol is not null
                    ? ComputeGlyphBb(instanceSymbol.Primitives)
                    : ComputeGlyphBb(null);

        // FullBb: glyph BB unioned with every label's actual world position including offsets.
        // Computed once here so the spatial index and the renderer in-loop cull share a single
        // pre-baked value and cannot drift from each other.
        // Also union with the glyph BB so tall symbols (SDD/ZPort with many ports) don't vanish
        // when only their center scrolls off screen.
        double fullMinX = Math.Min(bb.MinX, glyphMinX), fullMinY = Math.Min(bb.MinY, glyphMinY);
        double fullMaxX = Math.Max(bb.MaxX, glyphMaxX), fullMaxY = Math.Max(bb.MaxY, glyphMaxY);
        for (int li = 0; li < labels.Count; li++)
        {
            if (string.IsNullOrEmpty(labels[li])) continue;
            var (oDx, oDy) = SchematicComponent.LabelOffsetAt(LabelOffsets, li);
            double lx  = X + SchematicComponent.LabelBaseXFor(Symbol) + oDx;
            double ly  = Y + SchematicComponent.LabelBaseYFor(Symbol, PortCount, glyphMaxY - Y) + oDy + li * SchematicComponent.LabelWorldStep;
            fullMinX = Math.Min(fullMinX, lx);
            fullMinY = Math.Min(fullMinY, ly - SchematicComponent.LabelWorldHeight);
            fullMaxX = Math.Max(fullMaxX, lx + SchematicComponent.LabelWidthFor(labels[li]));
            fullMaxY = Math.Max(fullMaxY, ly + 20.0);
        }

        return new SchematicComponent
        {
            Id               = Id,
            InstanceName     = InstanceName,
            Symbol           = Symbol,
            X = X, Y = Y,
            Rotation         = Rotation,
            MirrorX          = MirrorX,
            DisableState     = Disable,
            Ports            = ports,
            Labels           = labels,
            LabelOffsets     = LabelOffsets.Count > 0 ? LabelOffsets.ToList() : [],
            BbMinX = bb.MinX, BbMinY = bb.MinY,
            BbMaxX = bb.MaxX, BbMaxY = bb.MaxY,
            GlyphBbMinX = glyphMinX, GlyphBbMinY = glyphMinY,
            GlyphBbMaxX = glyphMaxX, GlyphBbMaxY = glyphMaxY,
            FullBbMinX = fullMinX, FullBbMinY = fullMinY,
            FullBbMaxX = fullMaxX, FullBbMaxY = fullMaxY,
            CellRefState     = cellRefState,
            CellRefPrimitives = cellRefPrimitives,
            ExternalAlias    = ExternalCellRef.TryParse(CellRef, out string extAlias, out _) ? extAlias : null,
            InterfaceChanged = InterfaceChanged,
            MovedThroughRedirect = MovedRedirect is not null,
            InstanceSymbol   = instanceSymbol,
        };
    }

    /// <summary>Axis-aligned bounding box of the symbol geometry in world coordinates.</summary>
    /// <param name="overridePrimitives">
    /// When non-null, use these primitives instead of the built-in symbol primitives.
    /// Used by the cell-reference Resolved render path to compute the glyph BB from the
    /// resolved .csym primitives without re-querying BuiltInSymbols.
    /// When null, falls back to the built-in BuiltInSymbols.Primitives(Symbol) path.
    /// </param>
    public (double MinX, double MinY, double MaxX, double MaxY) ComputeGlyphBb(
        IReadOnlyList<SymbolPrimitive>? overridePrimitives = null)
    {
        IReadOnlyList<SymbolPrimitive> prims;
        if (overridePrimitives is not null)
            prims = overridePrimitives;
        else
            prims = (InstanceGlyph() ?? BuiltInSymbols.Primitives(Symbol, PortCount)).Primitives;

        if (prims.Count == 0) return (X - 160, Y - 60, X + 160, Y + 60);

        var (lMinX, lMinY, lMaxX, lMaxY) = SymbolGeometry.ComputeBb(prims);

        // Variadic port-lead extension applies only to built-in types, not cell-ref symbols.
        if (overridePrimitives is null && Symbol is SymbolKind.ZPort or SymbolKind.Sdd)
        {
            foreach (var (_, lx, ly) in SymbolPortDefs.For(Symbol, PortCount))
            {
                if (lx < lMinX) lMinX = lx;
                if (ly < lMinY) lMinY = ly;
                if (lx > lMaxX) lMaxX = lx;
                if (ly > lMaxY) lMaxY = ly;
            }
        }
        const float pad = 15f;
        // Transform all four local corners and take world BB.
        var corners = new[]
        {
            SchematicGeometry.LocalToWorld((float)(lMinX - pad), (float)(lMinY - pad), X, Y, Rotation, MirrorX),
            SchematicGeometry.LocalToWorld((float)(lMaxX + pad), (float)(lMinY - pad), X, Y, Rotation, MirrorX),
            SchematicGeometry.LocalToWorld((float)(lMinX - pad), (float)(lMaxY + pad), X, Y, Rotation, MirrorX),
            SchematicGeometry.LocalToWorld((float)(lMaxX + pad), (float)(lMaxY + pad), X, Y, Rotation, MirrorX),
        };
        return (
            corners.Min(c => c.X),
            corners.Min(c => c.Y),
            corners.Max(c => c.X),
            corners.Max(c => c.Y));
    }

    public EditableComponent Clone()
    {
        var c = new EditableComponent
        {
            InstanceName     = InstanceName, Symbol = Symbol,
            X = X, Y = Y, Rotation = Rotation, MirrorX = MirrorX, Disable = Disable,
            ShowTypeLabel    = ShowTypeLabel,
            ShowInstanceName = ShowInstanceName,
            ShowFootprintLabel = ShowFootprintLabel,
            ShowFileNameOnly = ShowFileNameOnly,
            ShowPinNames     = ShowPinNames,
            CellRef          = CellRef,
            // SL3 R-sl3-10: a clone carries the recorded interface hash, and it must. Copy/paste,
            // Duplicate and every command that rebuilds a component go through here — dropping it
            // would erase the evidence that the design was authored against a different interface,
            // silently, on an ordinary edit. The clone still names the same cell, so the recorded
            // statement is still about the right thing.
            CellInterfaceHash = CellInterfaceHash,
            // brief-pcd-0 §4.2: records, shared and never mutated in place.
            Offset           = Offset,
            Stretch          = Stretch,
        };
        foreach (var p in Parameters)    c.Parameters.Add(p.Clone());
        foreach (var o in LabelOffsets) c.LabelOffsets.Add(o);
        foreach (var d in DetachedPorts) c.DetachedPorts.Add(d);
        return c;
    }
}

// ── Wire ─────────────────────────────────────────────────────────────────────

/// <summary>An editable wire (polyline).</summary>
public sealed class EditableWire
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public List<(double X, double Y)> Points { get; } = new();

    public (double MinX, double MinY, double MaxX, double MaxY) GetBoundingBox()
    {
        if (Points.Count == 0) return (0, 0, 0, 0);
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (x, y) in Points)
        {
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
        }
        return (minX - 5, minY - 5, maxX + 5, maxY + 5);
    }

    public SchematicWire ToRenderWire(Func<EditableWire, double, double, bool>? isEndpointConnected = null)
    {
        var bb = GetBoundingBox();
        bool startConn = Points.Count > 0 && (isEndpointConnected?.Invoke(this, Points[0].X, Points[0].Y) ?? false);
        bool endConn   = Points.Count > 1 && (isEndpointConnected?.Invoke(this, Points[^1].X, Points[^1].Y) ?? false);
        return new SchematicWire
        {
            Id             = Id,
            Points         = Points.ToList(),
            BbMinX         = bb.MinX, BbMinY = bb.MinY,
            BbMaxX         = bb.MaxX, BbMaxY = bb.MaxY,
            StartConnected = startConn,
            EndConnected   = endConn,
        };
    }

    public EditableWire Clone()
    {
        var w = new EditableWire();
        w.Points.AddRange(Points);
        return w;
    }
}

// ── Net label ────────────────────────────────────────────────────────────────

/// <summary>A user-placed net label (§4.4), anchored to the wire it was created on. Its draw position
/// (X,Y) is DERIVED from the owner wire's geometry each build (see RecomputePosition).</summary>
public sealed class EditableNetLabel
{
    public string Id   { get; } = Guid.NewGuid().ToString("N")[..12];
    public double X    { get; set; }   // DERIVED draw origin (recomputed from the anchor each build)
    public double Y    { get; set; }

    /// <summary>The net's name. Normalised on every write by <see cref="NormalizeName"/>: a .cnl is
    /// whitespace-delimited, so a label "to pin1" became two nets on the instance line and the part
    /// read as wired to one net too many.</summary>
    public string Name { get => _name; set => _name = NormalizeName(value); }
    private string _name = "";

    /// <summary>Trims, turns each run of whitespace into one '_', and replaces the three characters
    /// a .cnl net token cannot hold (<c>"</c> quotes, <c>=</c> starts a parameter, <c>;</c> starts a
    /// comment) with '_'. Idempotent; a name that was already legal is returned unchanged.</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var s = name.Trim();
        var sb = new System.Text.StringBuilder(s.Length);
        bool inSpace = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) { if (!inSpace) sb.Append('_'); inSpace = true; continue; }
            inSpace = false;
            sb.Append(c is '"' or '=' or ';' ? '_' : c);
        }
        return sb.ToString();
    }

    // ── Wire anchor (source of truth for position) ──
    public string OwnerWireId  { get; set; } = "";
    public int    SegmentIndex { get; set; }
    public double AlongT       { get; set; }   // foot parameter on the segment, 0..1
    public double OffsetX      { get; set; }   // world offset foot → draw origin (the perpendicular gap)
    public double OffsetY      { get; set; }

    public bool IsAnchored => OwnerWireId.Length > 0;

    /// <summary>Anchors this label to <paramref name="wire"/> by projecting (px,py) onto its nearest
    /// segment: stores SegmentIndex + AlongT (foot parameter) and the residual as a world offset.</summary>
    public void AnchorToWire(EditableWire wire, double px, double py)
    {
        OwnerWireId = wire.Id;
        var pts = wire.Points;
        int bestSeg = 0; double bestT = 0, bestDsq = double.PositiveInfinity, fx = px, fy = py;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var (ax, ay) = pts[i]; var (bx, by) = pts[i + 1];
            double dx = bx - ax, dy = by - ay, lenSq = dx * dx + dy * dy;
            double t  = lenSq < 1e-10 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0, 1);
            double cx = ax + t * dx, cy = ay + t * dy;
            double dsq = (px - cx) * (px - cx) + (py - cy) * (py - cy);
            if (dsq < bestDsq) { bestDsq = dsq; bestSeg = i; bestT = t; fx = cx; fy = cy; }
        }
        SegmentIndex = bestSeg; AlongT = bestT;
        OffsetX = px - fx; OffsetY = py - fy;
        X = px; Y = py;
    }

    /// <summary>Recomputes X,Y from the owner wire's current segment geometry. Returns false when the
    /// stored SegmentIndex no longer exists (the wire was shortened) — caller treats it as an orphan
    /// and skips it.</summary>
    public bool RecomputePosition(EditableWire wire)
    {
        var pts = wire.Points;
        if (SegmentIndex < 0 || SegmentIndex >= pts.Count - 1) return false;
        var (ax, ay) = pts[SegmentIndex]; var (bx, by) = pts[SegmentIndex + 1];
        double fx = ax + AlongT * (bx - ax), fy = ay + AlongT * (by - ay);
        X = fx + OffsetX; Y = fy + OffsetY;
        return true;
    }
}

// ── Junction dot ─────────────────────────────────────────────────────────────

/// <summary>A user-placed junction dot (§5.1). Marks a wire-wire crossing as connected.</summary>
public sealed class EditableDot
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public double X  { get; set; }
    public double Y  { get; set; }
}

// ── Edit model ───────────────────────────────────────────────────────────────

/// <summary>
/// The mutable editing state for one schematic.
/// Commands hold a reference to this model and call NotifyChanged() after mutating it.
/// SchematicViewModel listens to Changed and rebuilds the immutable render snapshot.
/// </summary>
public sealed class SchematicEditModel
{
    /// <summary>
    /// Absolute path to the directory containing this schematic's .csch file.
    /// Set by SchematicPersistence.LoadFromFile; null for unsaved schematics.
    /// Used as the base directory for resolving CellRef relative paths.
    /// </summary>
    public string? SchematicDirectory { get; set; }

    /// <summary>
    /// The workspace this schematic is being worked on and run from when it belongs to NO workspace
    /// of its own — a Known File kept outside the workspace folder — and null otherwise. Runtime
    /// only, never persisted: which workspace that is depends on where the file is OPENED, not on
    /// the file, so one loose file open in two windows has two answers.
    ///
    /// <para>A cell reference that names nothing is looked for here last of all
    /// (<see cref="CircuitRF.Design.Workspace.ExternalCellRef.FindInHostWorkspace"/>), and kit parts
    /// resolve against it. A schematic inside a workspace ignores it: its references are relative to
    /// where it is, and nothing re-reads them against another workspace.</para>
    /// </summary>
    public string? HostWorkspaceRoot { get; set; }

    /// <summary>What the read ignored, misread or dropped (<see cref="SchematicLoadAudit"/>). Set by
    /// <see cref="SchematicPersistence.Deserialize"/>; empty for a model built in memory. The GUI
    /// posts these on a fresh load and <c>circuitrf check</c> reports them, in the same words.</summary>
    public IReadOnlyList<SchematicLoadFinding> LoadFindings { get; set; } = [];

    public List<EditableComponent>  Components   { get; } = new();
    public List<EditableWire>       Wires        { get; } = new();
    public List<EditableNetLabel>   NetLabels    { get; } = new();
    public List<EditableDot>        Dots         { get; } = new();
    public List<EditableCanvasObject> CanvasObjects { get; } = new();

    // ── Analysis authoring (persisted in .csch) ───────────────────────────────
    public List<Analysis>    Analyses     { get; } = new();
    public List<Measurement> Measurements { get; } = new();

    /// <summary>
    /// The tunable entries, presets, goals and optimizer settings (docs/design/tuning-optimization.md).
    /// Null — and absent from the file — for a schematic that never had any. Held on the TUNED
    /// schematic, even for a tunable that lives in a sub-cell (overview D5).
    /// </summary>
    public TuningSetup? Tuning { get; set; }

    /// <summary>
    /// The schematic's own technology, relative to its <c>.csch</c> (the <c>.clay</c>'s spelling) — null, the
    /// normal case, takes the workspace default exactly as before (brief-artsch-6 R-as6-1, D20). Resolved by
    /// <see cref="SchematicTechnology"/>, ahead of the workspace default, by every stackup injection.
    /// </summary>
    public string? TechRef { get; set; }

    /// <summary>brief-pcd-13 D1: a designed cell's operation history, in order; null for every other schematic.</summary>
    public List<CircuitRF.Design.PCellDesigner.Operations.PCellOperation>? PCellOperations { get; set; }

    /// <summary>Where a schematic Create Schematic from Artwork wrote came from (D12); null for every other
    /// schematic. Its presence is what lets a re-run replace this schematic (D4).</summary>
    public ArtworkProvenance? ArtworkSource { get; set; }

    /// <summary>Where a schematic Create Schematic from Image wrote came from (brief-img-2 R-im2-5); null for every
    /// other schematic. Its presence is what lets a re-run replace this schematic (AS D4's rule).</summary>
    public Imaging.ImageProvenance? ImageSource { get; set; }

    /// <summary>Where a schematic Import Schematic wrote came from (brief-schimp-1 R-si1-8); null for every other
    /// schematic. Its presence is what lets a re-import offer Replace, with a history checkpoint first.</summary>
    public Import.SchematicImportProvenance? SchematicImportSource { get; set; }

    /// <summary>
    /// User-specified results file name (schematic-level — a run writes ONE grouped file for the
    /// whole testbench, so this is not per-analysis). Null/blank means the default,
    /// <c>&lt;schematicKey&gt;.npy</c>. When set, always inside the workspace's <c>results/</c>
    /// directory — never a path (path separators are sanitized on commit, see
    /// AnalysesListViewModel.CommitResultsFileName). ".npy" is appended if absent.
    /// </summary>
    public string? ResultsFileName { get; set; }

    /// <summary>
    /// Which corner is selected on each axis a referenced kit offers, keyed by
    /// <see cref="WorkspaceCornerAxis.Key"/> (kit + kit-relative file). Empty means "the kit's own
    /// defaults", which is what every design that never opens the Corners block stays at.
    ///
    /// <para><b>Per testbench, deliberately.</b> A corner is a statement about the run, and two
    /// schematics in one workspace legitimately want different ones — an amplifier checked at slow
    /// and a bias network left at typical. Putting it on the workspace would make that unsayable.</para>
    ///
    /// <para>The KEY is recorded, never a resolved path: the selection has to outlive the kit moving.
    /// A key the workspace no longer offers is reported at run time rather than dropped on load — see
    /// <see cref="WorkspaceCorners.BindingsFor"/>.</para>
    /// </summary>
    public Dictionary<string, string> CornerSelections { get; } = new(StringComparer.Ordinal);

    public double GridSize          { get; set; } = 100.0;
    public bool   GridSnap          { get; set; } = true;
    /// <summary>Fine authoring grid divisor k: p = P/k (default k=20 → p=5).
    /// Governs label offsets, net-label positions, and canvas objects only — never connection points.</summary>
    public int    AuthorGridDivisor { get; set; } = 20;

    /// <summary>Fine authoring grid pitch p = GridSize / AuthorGridDivisor (default 5).</summary>
    public double AuthorGridSize => GridSize / AuthorGridDivisor;

    // View state (saved/restored with .csch)
    public double ViewPanX { get; set; }
    public double ViewPanY { get; set; }
    public double ViewZoom { get; set; } = 1.0;

    // Fired by commands after each mutation; SchematicViewModel subscribes.
    public event EventHandler? Changed;
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Snap to the connection grid P. Use for all electrical points (pins, wires, dots).</summary>
    public double SnapToGrid(double v)
        => GridSnap ? Math.Round(v / GridSize) * GridSize : v;

    /// <summary>Snap to the fine authoring grid p = P/k. Use for labels, net-labels, canvas objects only.</summary>
    public double SnapToAuthorGrid(double v)
        => GridSnap ? Math.Round(v / AuthorGridSize) * AuthorGridSize : v;

    // ── Render model build ────────────────────────────────────────────────────

    /// <summary>Float-dust guard for geometric coincidence checks (world units).
    /// Connection is established at input by snapping to P (R3/R4 — not by this tolerance).
    /// Public so editing code uses the same guard as the connectivity pass.</summary>
    public const double ConnectTolerance = 0.5;

    /// <summary>
    /// Builds an immutable SchematicModel + spatial index from current state.
    /// Port connection state is determined by local geometric adjacency (§4.3).
    /// Called by SchematicViewModel after each model change.
    /// Connectivity pass is O(N) via spatial hash (not O(N²) linear scan).
    /// </summary>
    public (SchematicModel Model, SchematicSpatialIndex Index) BuildRenderModel()
    {
        // Pre-resolve all cell-refs before the connectivity pass so pin positions are available.
        var cellRefResolutions = ResolveAllCellRefs();

        // Connectivity geometry (vertex hashes, T-junctions, crossing predicate) is computed by
        // a shared helper so the live dot preview during drags reuses the identical logic.
        var cg = ComputeConnectivityGeometry(cellRefResolutions);

        var portTest     = PortConnectionTest(cg);
        var endpointTest = EndpointConnectionTest(cg);

        bool IsConnected(double wx, double wy) => portTest(wx, wy);
        bool IsEndpointConnected(EditableWire _, double wx, double wy) => endpointTest(wx, wy);

        // brief-paa-5 — the VARs a Phased Antenna Array's symbol resolves its lattice and steering against, once per render.
        // An MRADIAL's sector follows its Angle, which may name a VAR, the same way.
        SchematicNominal? nominal = Components.Any(c => c.Symbol is SymbolKind.PhasedArray or SymbolKind.MRadial or SymbolKind.Bump) ? SchematicNominal.Of(Components) : null;
        var comps = Components.Select(c =>
        {
            if (c.Symbol is SymbolKind.PhasedArray or SymbolKind.MRadial or SymbolKind.Bump) c.Nominal = nominal;
            // An SnP's port names, from its file's header (a stat per render; the header is read when the file changes).
            if (c.Symbol is SymbolKind.Snp or SymbolKind.Deembed)
                c.SnpPortLabels = RfCore.TouchstonePortNames.FromFile(
                    SnpPathPolicy.Resolve(c.Parameters.FirstOrDefault(p => p.Name == "File")?.Expression,
                                          HostWorkspaceRoot, SchematicDirectory),
                    c.PortCount);
            // An EM Field Data block's pins are named by its record (brief-cosim-pattern-2 R-cp2-2).
            else if (c.Symbol == SymbolKind.EmFieldData)
                c.SnpPortLabels = CircuitRF.Core.Devices.EmFieldDataRecord.ReadPortNames(
                    SnpPathPolicy.Resolve(c.Parameters.FirstOrDefault(p => p.Name == "File")?.Expression,
                                          HostWorkspaceRoot, SchematicDirectory));
            CellSymbolResolution? res = c.ExternalSymbolRef is not null && cellRefResolutions is not null
                && cellRefResolutions.TryGetValue(c.Id, out var r) ? r : null;
            return c.ToRenderComponent(IsConnected, res);
        }).ToList();
        var wires = Wires.Select(w => w.ToRenderWire(IsEndpointConnected)).ToList();
        var dots  = AssembleConnectionDots(cg);
        var netLabels = new List<SchematicNetLabel>(NetLabels.Count);
        foreach (var l in NetLabels)
        {
            if (l.IsAnchored)
            {
                var ow = FindWire(l.OwnerWireId);
                if (ow is null || !l.RecomputePosition(ow))
                    continue;   // orphan (owner gone / segment shortened) — not rendered; Brief 2 removes it
            }
            netLabels.Add(new SchematicNetLabel { Id = l.Id, X = l.X, Y = l.Y, Name = l.Name });
        }
        var bitmaps   = CanvasObjects
            .OfType<EditableBitmap>()
            .OrderBy(b => b.ZOrder)
            .Select(b => new SchematicBitmap(
                b.Id,
                b.ImagePath,
                b.X - b.Width  / 2.0,
                b.Y - b.Height / 2.0,
                b.Width, b.Height,
                1.0 - b.Transparency))
            .ToList();

        var texts = CanvasObjects
            .OfType<EditableText>()
            .OrderBy(t => t.ZOrder)
            .Select(t => new SchematicText(t.Id, t.ToPrimitive()))
            .ToList();

        var shapes = CanvasObjects
            .OfType<EditablePrimitive>()
            .OrderBy(p => p.ZOrder)
            .Select(p => p.ToShape())
            .ToList();

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;

        foreach (var sh in shapes)
        {
            var (x0, y0, x1, y1) = SymbolGeometry.BboxOf(sh.Primitive);
            if (x0 < minX) minX = x0; if (x1 > maxX) maxX = x1;
            if (y0 < minY) minY = y0; if (y1 > maxY) maxY = y1;
        }
        foreach (var t in texts)
        {
            var (x0, y0, x1, y1) = SymbolGeometry.BboxOf(t.Primitive);
            if (x0 < minX) minX = x0; if (x1 > maxX) maxX = x1;
            if (y0 < minY) minY = y0; if (y1 > maxY) maxY = y1;
        }
        foreach (var c in comps)
        {
            if (c.BbMinX < minX) minX = c.BbMinX; if (c.BbMaxX > maxX) maxX = c.BbMaxX;
            if (c.BbMinY < minY) minY = c.BbMinY; if (c.BbMaxY > maxY) maxY = c.BbMaxY;
        }
        foreach (var w in wires)
        {
            if (w.BbMinX < minX) minX = w.BbMinX; if (w.BbMaxX > maxX) maxX = w.BbMaxX;
            if (w.BbMinY < minY) minY = w.BbMinY; if (w.BbMaxY > maxY) maxY = w.BbMaxY;
        }

        if (minX == double.MaxValue) { minX = minY = -500; maxX = maxY = 500; }

        var model = new SchematicModel
        {
            Components     = comps,
            Wires          = wires,
            ConnectionDots = dots,
            NetLabels      = netLabels,
            Bitmaps        = bitmaps,
            Texts          = texts,
            Shapes         = shapes,
            GridSize       = GridSize,
            BbMinX = minX - 200, BbMinY = minY - 200,
            BbMaxX = maxX + 200, BbMaxY = maxY + 200,
        };

        return (model, new SchematicSpatialIndex(model));
    }

    // ── Cell-ref resolution ───────────────────────────────────────────────────

    /// <summary>
    /// Resolves all CellRef values on Components using SchematicDirectory as the base path.
    /// Returns null when there are no cell-ref components or SchematicDirectory is not set.
    /// </summary>
    private Dictionary<string, CellSymbolResolution>? ResolveAllCellRefs()
    {
        Dictionary<string, CellSymbolResolution>? result = null;
        foreach (var comp in Components)
        {
            if (comp.ExternalSymbolRef is not { } symRef) continue;
            if (ResolveSymbolRef(symRef) is not { } resolution) continue;
            result ??= new Dictionary<string, CellSymbolResolution>(StringComparer.Ordinal);
            result[comp.Id] = resolution;
        }
        return result;
    }

    /// <summary>
    /// One reference resolved, or null when it has nothing to be relative to. A cell reference is relative to the
    /// schematic's own directory, so an unsaved schematic has no base for it; a VIRTUAL reference (a part
    /// library's, say) carries its own resolution rule and needs none. Which forms those are is the resolver's own
    /// question. Drawing, pin geometry and hit-testing all ask here, so a part cannot draw pins that a drag or a wire
    /// does not see.
    /// </summary>
    private CellSymbolResolution? ResolveSymbolRef(string symRef)
        => SchematicDirectory is null && !CellSymbolResolver.NeedsNoBaseDirectory(symRef)
            ? null
            : CellSymbolResolver.Resolve(symRef, SchematicDirectory, HostWorkspaceRoot);

    // ── Cell-ref-aware pin-geometry accessor (single source of truth) ────────────

    /// <summary>
    /// Single source of a component's pin geometry. Cell-ref-aware:
    ///   CellRef + Resolved  → resolved .csym Symbol.Pins (via <paramref name="cellRefResolutions"/> or CellSymbolResolver)
    ///   CellRef + NotFound/PrimaryMissing → empty (matches the no-pins render), unless the
    ///                                       resolution still carries a symbol (a vendor part's glyph)
    ///   built-in            → SymbolPortDefs.For(Symbol, PortCount), PortIndex = slot
    /// Per-frame callers should use a pre-built snapshot to avoid per-frame resolver calls.
    /// </summary>
    internal IReadOnlyList<(float LocalX, float LocalY, int PortIndex)> PortDefsOf(
        EditableComponent comp,
        Dictionary<string, CellSymbolResolution>? cellRefResolutions = null)
    {
        if (comp.ExternalSymbolRef is { } symRef)
        {
            CellSymbolResolution? res = null;
            if (cellRefResolutions is not null)
                cellRefResolutions.TryGetValue(comp.Id, out res);
            else
                res = ResolveSymbolRef(symRef);

            if (res is { Symbol: { } sym })
            {
                // R-wbb2-2: pins are returned in PIN-NUMBER order, not list order. For a wBond the
                // two coincide today (the generator emits them in order), but NetBindings[k] is
                // read positionally by WBondModel's stamp, so a transposition here is a circuit
                // that solves, converges, and reports the wrong array's inductance on the wrong
                // net. Sorting removes the coincidence the contract would otherwise rest on.
                var pins = sym.Pins.OrderBy(p => p.PortIndex).ToList();
                var r = new (float LocalX, float LocalY, int PortIndex)[pins.Count];
                for (int i = 0; i < pins.Count; i++)
                    r[i] = ((float)pins[i].LocalX, (float)pins[i].LocalY, pins[i].PortIndex);
                return r;
            }
            return [];
        }

        // SnP: use RefNode/PinConfig/Pitch-aware port defs (may include N+1 ports when RefNode=true).
        if (comp.IsSnpBox)
        {
            var snpDefs = comp.GetEffectiveSnpPortDefs();
            var snpResult = new (float LocalX, float LocalY, int PortIndex)[snpDefs.Length];
            for (int i = 0; i < snpDefs.Length; i++)
                snpResult[i] = (snpDefs[i].LocalX, snpDefs[i].LocalY, i);
            return snpResult;
        }

        var portDefs = SymbolPortDefs.For(comp);
        var result   = new (float LocalX, float LocalY, int PortIndex)[portDefs.Length];
        for (int i = 0; i < portDefs.Length; i++)
            result[i] = (portDefs[i].LocalX, portDefs[i].LocalY, i);
        return result;
    }

    /// <summary>World coords of one pin def for a component (applies LocalToWorld with rotation/mirror).</summary>
    internal (double X, double Y) PortWorldOf(
        EditableComponent comp,
        (float LocalX, float LocalY, int PortIndex) def)
        => SchematicGeometry.LocalToWorld(def.LocalX, def.LocalY, comp.X, comp.Y, comp.Rotation, comp.MirrorX);

    /// <summary>
    /// Resolved symbol primitives for a cell-ref component (Resolved state), or null for built-ins
    /// or unresolved cell-refs. Null for a cell-ref means NotFound/PrimaryMissing — the caller
    /// should use placeholder bounds, consistent with what the renderer draws.
    /// </summary>
    internal IReadOnlyList<SymbolPrimitive>? EffectivePrimitivesOf(
        EditableComponent comp,
        Dictionary<string, CellSymbolResolution>? cellRefResolutions = null)
    {
        if (comp.ExternalSymbolRef is not { } symRef) return null;

        CellSymbolResolution? res = null;
        if (cellRefResolutions is not null)
            cellRefResolutions.TryGetValue(comp.Id, out res);
        else
            res = ResolveSymbolRef(symRef);

        return res is { Symbol: { } sym } ? sym.Primitives : null;
    }

    /// <summary>
    /// The glyph bounding box as DRAWN: the resolved cell symbol's for a cell reference (falling
    /// back to the same placeholder bounds the renderer uses when it does not resolve), and the
    /// instance-varying built-in glyph's otherwise.
    ///
    /// <para>The one definition of "how tall is this component's glyph", shared by the label
    /// hit-test and the inline editor's anchor. Both size a clickable/positioned zone from it, so a
    /// second copy — especially a per-SymbolKind list, which is what both of them used to carry —
    /// puts the zone somewhere the text is not. That is precisely why a cell-reference component's
    /// Type and Name labels could not be clicked or edited at all.</para>
    /// </summary>
    internal (double MinX, double MinY, double MaxX, double MaxY) EffectiveGlyphBbOf(
        EditableComponent comp,
        Dictionary<string, CellSymbolResolution>? cellRefResolutions = null)
    {
        if (comp.ExternalSymbolRef is null) return comp.ComputeGlyphBb();

        var prims = EffectivePrimitivesOf(comp, cellRefResolutions);
        return prims is not null
            ? comp.ComputeGlyphBb(prims)
            : (comp.X - 160, comp.Y - 60, comp.X + 160, comp.Y + 60);
    }

    // ── Connectivity helpers (shared by BuildRenderModel and the live dot preview) ──

    /// <summary>Quantize a point to the connection-grid cell (P = GridSize).
    /// Exact P-multiples map to their integer index; float-dust rounds to the same cell.</summary>
    private (long, long) QuantKey(double x, double y)
        => ((long)Math.Round(x / GridSize), (long)Math.Round(y / GridSize));

    /// <summary>
    /// Is there anything at (x, y) for a PORT to be connected to?
    ///
    /// <para>O(1) against <c>ConPointCounts</c>: the port itself contributes 1, so a count of 2 or
    /// more means something else — another port, or a wire vertex — shares its cell. The linear
    /// fallback catches the one case a vertex hash cannot, a port sitting on a wire's BODY.</para>
    ///
    /// <para>Handed out as a closure so the live drag preview can ask the SAME question of the SAME
    /// pass that <see cref="BuildRenderModel"/> asks — the two used to be one local function here,
    /// and a second copy for the drag is exactly how a pin comes to render connected while the model
    /// says otherwise.</para>
    /// </summary>
    private Func<double, double, bool> PortConnectionTest(ConnectivityGeometry cg) => (wx, wy) =>
    {
        var key = QuantKey(wx, wy);
        if (cg.ConPointCounts.TryGetValue(key, out int cnt) && cnt >= 2) return true;
        // A net label sitting on the pin IS the connection — see FreeNetLabelKeys.
        if (cg.FreeNetLabelKeys.Contains(key)) return true;
        // Fallback: port on wire body interior (not at any vertex/endpoint).
        foreach (var w in Wires)
        {
            var pts = w.Points;
            for (int i = 0; i < pts.Count - 1; i++)
                if (SchematicGeometry.PointOnSegment(wx, wy, pts[i].X, pts[i].Y,
                                                      pts[i + 1].X, pts[i + 1].Y, ConnectTolerance)) return true;
        }
        return false;
    };

    /// <summary>
    /// Is a WIRE ENDPOINT at (x, y) holding on to anything? O(1): another vertex sits there (a
    /// shared corner) or it is an auto-junction (it lands on another wire's body — a T).
    /// The companion to <see cref="PortConnectionTest"/>, and shared for the same reason.
    /// </summary>
    private Func<double, double, bool> EndpointConnectionTest(ConnectivityGeometry cg) => (wx, wy) =>
    {
        var key = QuantKey(wx, wy);
        if (cg.ConPointCounts.TryGetValue(key, out int cnt) && cnt > 1) return true;
        return cg.AutoDotKeys.Contains(key);
    };

    /// <summary>
    /// The junction dots AND the two connection tests, from ONE connectivity pass — what a live drag
    /// needs to draw a frame that tells the truth about what is attached to what.
    ///
    /// <para>Connectivity here is deferred to drag-end for everything else, and that is right for
    /// everything else: a component takes its wires with it, so a pin that was connected when the
    /// drag started is still connected at every frame in between, and the stale answer is the
    /// correct one. It stops being true the moment something can come OFF mid-drag — a
    /// <see cref="SymbolKind.VProbe"/>, which is the one kind that does — and a pin that reads
    /// "connected" while it visibly sits in empty space is the sort of thing a user believes.</para>
    ///
    /// <para>One pass rather than three: the dots and both tests are all derived from the same
    /// <c>ConnectivityGeometry</c>, so a frame cannot draw a junction dot where its own port test
    /// says nothing is attached.</para>
    /// </summary>
    public readonly record struct LiveConnectivity(
        IReadOnlyList<SchematicDot>  Dots,
        Func<double, double, bool>   IsPortConnected,
        Func<double, double, bool>   IsWireEndpointConnected);

    /// <summary>Computes <see cref="LiveConnectivity"/> from the geometry as it stands right now.
    /// O(N), like the full connectivity pass — the caller decides how big is too big.</summary>
    public LiveConnectivity ComputeLiveConnectivity()
    {
        var cg = ComputeConnectivityGeometry();
        return new LiveConnectivity(
            AssembleConnectionDots(cg), PortConnectionTest(cg), EndpointConnectionTest(cg));
    }

    /// <summary>Geometry derived for the connectivity pass: vertex hashes, auto-junction points
    /// (3+ segment meetings with a vertex), and a crossing predicate. Shared so the render model,
    /// the live drag preview, and the net extractor (6e) agree.</summary>
    internal readonly record struct ConnectivityGeometry(
        HashSet<(long, long)> WirePointHash,
        Dictionary<(long, long), int> ConPointCounts,
        HashSet<(long, long)> AutoDotKeys,
        List<(double X, double Y)> AutoDotPts,
        Func<double, double, bool> IsCrossingAtDot,
        HashSet<(long, long)> FreeNetLabelKeys);

    /// <summary>
    /// Computes the connectivity geometry from the current Wires/Components in O(N) via a
    /// segment cell-hash. This is the single source of truth for T-junction and 4-way crossing
    /// detection; both BuildRenderModel and ComputeConnectionDots() call it.
    /// </summary>
    /// <param name="cellRefResolutions">
    /// Optional pre-resolved cell-ref map from BuildRenderModel.
    /// When provided and a component has a Resolved CellRef, its symbol pins are used
    /// instead of SymbolPortDefs for the connectivity port-position pass.
    /// Null (default) is safe — callers that don't need cell-ref connectivity can omit it.
    /// </param>
    internal ConnectivityGeometry ComputeConnectivityGeometry(
        Dictionary<string, CellSymbolResolution>? cellRefResolutions = null)
    {
        // Hash of all wire vertex positions → fast port-connection detection.
        var wirePointHash = new HashSet<(long, long)>(Wires.Count * 4);
        foreach (var w in Wires)
            foreach (var (px, py) in w.Points)
                wirePointHash.Add(QuantKey(px, py));

        // Count of all connection points (wire vertices + component port positions).
        // A wire endpoint with count > 1 is connected to at least one other object.
        // Deduplicate points within each wire so a zero-length or repeated interior point
        // in one wire cannot falsely inflate the count and hide an unconnected dot.
        var conPointCounts = new Dictionary<(long, long), int>(Wires.Count * 4 + Components.Count * 3);
        void AddConPoint(double x, double y)
        {
            var key = QuantKey(x, y);
            conPointCounts[key] = conPointCounts.GetValueOrDefault(key, 0) + 1;
        }
        foreach (var w in Wires)
        {
            var seenInWire = new HashSet<(long, long)>();
            foreach (var (px, py) in w.Points)
            {
                var key = QuantKey(px, py);
                if (seenInWire.Add(key)) AddConPoint(px, py);
            }
        }
        foreach (var comp in Components)
        {
            foreach (var def in PortDefsOf(comp, cellRefResolutions))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = PortWorldOf(comp, def);
                AddConPoint(px, py);
            }
        }

        // ── T-junction detection (§5.1) ───────────────────────────────────────
        // A wire endpoint that lands on the *interior* of another wire's segment
        // (strictly between that segment's two vertices, within tolerance) forms a
        // 3-way T-junction: an unambiguous connection that auto-shows a junction dot.
        // This is distinct from a 4-way crossing (two wires crossing, neither ending
        // on the other), which stays ambiguous and connects only via a user-placed
        // EditableDot (§5.1).
        //
        // 6e extraction note: the electrical meaning — one node shared by the three
        // incident wire-ends — is realized at net extraction (6e, union-find over
        // geometry). When 6e is built, the union step MUST treat a point lying on a
        // wire's segment interior as splitting that wire at the T and unioning all
        // three incident wire-ends into one net. This is the same rule §5.1 step 2
        // already states for "a port lying on a wire segment unions with that wire";
        // a wire endpoint on another wire's segment is the same coincidence. The 6d
        // connection visuals and the 6e extraction must agree that an endpoint-on-segment
        // is a connection — do NOT implement extraction here.
        //
        // O(N) via a segment cell-hash: index each segment by the grid cells its
        // tolerance-expanded bbox covers, then test each endpoint only against the
        // few segments sharing its cell (never an O(N²) all-pairs scan).
        const double SegCell = 100.0;
        // Wi = owning wire index — lets crossing detection require two *distinct* wires.
        var segList  = new List<(int Wi, double ax, double ay, double bx, double by)>();
        var segIndex = new Dictionary<(long, long), List<int>>();
        for (int wi = 0; wi < Wires.Count; wi++)
        {
            var pts = Wires[wi].Points;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                int si = segList.Count;
                segList.Add((wi, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y));
                long cMinX = (long)Math.Floor((Math.Min(pts[i].X, pts[i + 1].X) - ConnectTolerance) / SegCell);
                long cMaxX = (long)Math.Floor((Math.Max(pts[i].X, pts[i + 1].X) + ConnectTolerance) / SegCell);
                long cMinY = (long)Math.Floor((Math.Min(pts[i].Y, pts[i + 1].Y) - ConnectTolerance) / SegCell);
                long cMaxY = (long)Math.Floor((Math.Max(pts[i].Y, pts[i + 1].Y) + ConnectTolerance) / SegCell);
                for (long cx = cMinX; cx <= cMaxX; cx++)
                    for (long cy = cMinY; cy <= cMaxY; cy++)
                    {
                        var ck = (cx, cy);
                        if (!segIndex.TryGetValue(ck, out var lst)) segIndex[ck] = lst = new List<int>();
                        lst.Add(si);
                    }
            }
        }

        // ── Auto junction dots (§5.1) — the standard EDA rule ─────────────────
        // A junction dot is drawn wherever 3+ wire segments meet AND at least one wire has a
        // vertex (endpoint or bend) there. This covers, with one rule:
        //   • a wire ending on another wire's body  → classic T-junction;
        //   • a wire ending on another wire's CORNER (bend vertex) → corner junction;
        //   • 3+ wire-ends meeting at one point.
        // A pure 4-way crossing (two wires passing through, neither with a vertex) is NOT a
        // candidate — it has no vertex, so it never auto-connects; it joins only via a user dot.
        //
        // incident(P) = (segment-ends at P) + 2·(segments whose interior passes through P):
        //   a wire endpoint contributes 1, an interior vertex (bend) contributes 2, a segment
        //   split by P contributes 2. Evaluated only at wire vertices (a dot needs a vertex), so
        //   crossings are excluded by construction. ≥3 ⇒ a real junction ⇒ dot.
        //
        // A dot is drawn only when the incident segments form a real BRANCH — i.e. they are not all
        // collinear. Three+ collinear segments meeting (two wires overlapping/abutting on the same
        // line) is NOT a junction: it is redundant wire that should merge, so no dot is drawn there.
        // The branch test is "incident segments span both axes" (a horizontal AND a vertical one).
        //
        // 6e extraction note: every auto-dot is one node uniting the incident wire-ends/segments
        // (the through-wire is split at P). Do NOT implement extraction here.
        //
        // For each candidate vertex P, enumerate the segments incident at P (via the cell index):
        //   a segment with an ENDPOINT at P contributes 1; a segment whose interior P splits
        //   contributes 2. incident ≥ 3 ⇒ a connection point (autoDotKeys, for endpoint-connected
        //   state); additionally requiring both a horizontal and a vertical incident segment ⇒ a
        //   visible junction dot (autoDotPts).
        (int Incident, bool HasH, bool HasV) IncidentAt(double px, double py)
        {
            int incident = 0; bool hasH = false, hasV = false;
            var ck = ((long)Math.Floor(px / SegCell), (long)Math.Floor(py / SegCell));
            if (segIndex.TryGetValue(ck, out var cands))
                foreach (int si in cands)
                {
                    var s = segList[si];
                    int contrib;
                    if (SchematicGeometry.CoincidentPoints(px, py, s.ax, s.ay, ConnectTolerance) ||
                        SchematicGeometry.CoincidentPoints(px, py, s.bx, s.by, ConnectTolerance))
                        contrib = 1;                                   // segment ends at P
                    else if (SchematicGeometry.PointOnSegmentInterior(px, py, s.ax, s.ay, s.bx, s.by, ConnectTolerance))
                        contrib = 2;                                   // P splits the segment
                    else continue;                                     // not incident
                    incident += contrib;
                    if (Math.Abs(s.bx - s.ax) < Math.Abs(s.by - s.ay)) hasV = true; else hasH = true;
                }
            return (incident, hasH, hasV);
        }

        var autoDotKeys = new HashSet<(long, long)>();
        var autoDotPts  = new List<(double X, double Y)>();
        var evaluated   = new HashSet<(long, long)>();
        foreach (var w in Wires)
            foreach (var (px, py) in w.Points)
            {
                var key = QuantKey(px, py);
                if (!evaluated.Add(key)) continue;   // each distinct point judged once
                var (incident, hasH, hasV) = IncidentAt(px, py);
                if (incident < 3) continue;
                autoDotKeys.Add(key);                 // a connection point (endpoint-connected)
                if (hasH && hasV) autoDotPts.Add((px, py));   // a real branch → a visible dot
            }

        // ── 4-way crossing detection (§5.1) ───────────────────────────────────
        // Two wires whose segment interiors intersect at a point where NEITHER wire has a
        // vertex/endpoint is an ambiguous crossing: by EDA convention it connects ONLY if the
        // user places a junction dot there (the complement of the T, which auto-connects). The
        // wirePointHash guard makes this mutually exclusive with the endpoint-coincidence (merge)
        // and T cases — if any vertex sits at the point, it is handled by those paths, not here.
        //
        // 6e extraction note: at net extraction (6e), a user dot at a 4-way crossing unions the
        // two crossing wires into ONE node; a crossing WITHOUT a dot leaves them as two separate
        // nets (the wires pass over each other unconnected) — the dot-gated union, the complement
        // of the T's automatic union. Because the editor maintains the §5.1 invariant (a user dot
        // EXISTS iff it sits on a real crossing — rejected at placement, auto-removed when the
        // crossing dissolves), the extractor can treat every dot as a valid crossing-union with no
        // validity check. This predicate is the single definition of "valid crossing" reused by
        // dot rendering (AssembleConnectionDots) and re-validation (FindInvalidDots). Do NOT
        // implement extraction here.
        bool IsCrossingAtDot(double px, double py)
        {
            // A vertex here means it is a merge/T, not a pure crossing — defer to those paths.
            if (wirePointHash.Contains(QuantKey(px, py))) return false;
            var ck = ((long)Math.Floor(px / SegCell), (long)Math.Floor(py / SegCell));
            if (!segIndex.TryGetValue(ck, out var cands)) return false;
            int firstWi = -1;
            foreach (int si in cands)
            {
                var s = segList[si];
                if (!SchematicGeometry.PointOnSegmentInterior(px, py, s.ax, s.ay, s.bx, s.by, ConnectTolerance))
                    continue;
                if (firstWi == -1) firstWi = s.Wi;
                else if (s.Wi != firstWi) return true;   // two distinct wires cross here
            }
            return false;
        }

        // ── Port-coincidence dots ─────────────────────────────────────────────
        // Emit a junction dot wherever a component port coincides with another
        // connection endpoint (another port, a wire vertex, or a wire body interior).
        // Skips P-cells already covered by a wire auto-dot (no double-dots). O(N) via
        // the already-built segment cell-hash and conPointCounts.
        var portDotSeen = new HashSet<(long, long)>();

        void AddPortDot(double px, double py)
        {
            var pdKey = QuantKey(px, py);
            if (autoDotKeys.Contains(pdKey)) return;   // already covered by wire auto-dot
            if (!portDotSeen.Add(pdKey)) return;        // already processed this P-cell

            // Case 1: another endpoint (port or wire vertex) shares the P-cell.
            bool connected = conPointCounts.TryGetValue(pdKey, out int pdCnt) && pdCnt >= 2;

            // Case 2: port lands on a wire body interior (P-cell has no wire vertex).
            if (!connected)
            {
                var ck = ((long)Math.Floor(px / SegCell), (long)Math.Floor(py / SegCell));
                if (segIndex.TryGetValue(ck, out var cands))
                    foreach (int si in cands)
                    {
                        var s = segList[si];
                        if (SchematicGeometry.PointOnSegmentInterior(
                                px, py, s.ax, s.ay, s.bx, s.by, ConnectTolerance))
                        { connected = true; break; }
                    }
            }

            if (!connected) return;
            autoDotKeys.Add(pdKey);
            autoDotPts.Add((px, py));
        }

        foreach (var comp in Components)
        {
            foreach (var def in PortDefsOf(comp, cellRefResolutions))
            {
                if (comp.IsPortDetached(def.PortIndex)) continue;
                var (px, py) = PortWorldOf(comp, def);
                AddPortDot(px, py);
            }
        }

        // ── Net labels that stand alone (§2.1.6) ──────────────────────────────
        // A label with no owner wire names the net at the point it SITS on, which is how a component
        // terminal gets connected by name with no wire drawn at all — SubcircuitCellBuilder emits
        // exactly this for a terminal its router could not reach, and NetExtractor already reads it
        // as a real connection (FindLabelNetKey finds the pin's own key, which is seeded into the
        // union-find for every pin). Recorded here so the CONNECTION VISUALS agree with the netlist:
        // without it a labelled pin was drawn with the unconnected warning while extracting as a
        // named net, which says the schematic is broken when it is not (owner, 2026-09-01).
        //
        // Only the unanchored ones. A label anchored to a wire rides that wire's geometry, so the
        // pin under it already counts as connected through the wire — and its X/Y here is the
        // PREVIOUS build's, since RecomputePosition runs later in BuildRenderModel.
        var freeNetLabelKeys = new HashSet<(long, long)>();
        foreach (var lbl in NetLabels)
            if (!lbl.IsAnchored) freeNetLabelKeys.Add(QuantKey(lbl.X, lbl.Y));

        return new ConnectivityGeometry(wirePointHash, conPointCounts, autoDotKeys, autoDotPts,
                                        IsCrossingAtDot, freeNetLabelKeys);
    }

    /// <summary>
    /// Assembles the connection-dot list from connectivity geometry. By the §5.1 invariant a dot
    /// is rendered only where it marks a real connection:
    ///  • a user dot that sits on a genuine 4-way crossing (≥2 distinct wires' interiors meet, no
    ///    vertex there) — a user dot anywhere else is inert and is NOT rendered (and the matching
    ///    EditableDot is removed on the next geometry edit; see DotRevalidationCommand);
    ///  • a derived auto-dot at every junction where 3+ wire segments meet with a vertex present
    ///    (T, corner, or 3-way endpoint — NOT persisted, geometry-derived each build).
    /// Auto-dots and crossing dots are mutually exclusive (an auto-dot needs a vertex; a crossing
    /// has none), so the two sets never overlap.
    /// </summary>
    private List<SchematicDot> AssembleConnectionDots(ConnectivityGeometry cg)
    {
        var dots = new List<SchematicDot>(Dots.Count + cg.AutoDotPts.Count);
        foreach (var d in Dots)
            if (cg.IsCrossingAtDot(d.X, d.Y))           // invariant: render a user dot only on a real crossing
                dots.Add(new SchematicDot(d.X, d.Y));
        foreach (var (tx, ty) in cg.AutoDotPts)
            dots.Add(new SchematicDot(tx, ty));
        return dots;
    }

    /// <summary>
    /// Returns the user EditableDots that violate the §5.1 invariant — i.e. no longer sit on a
    /// genuine 4-way crossing (the crossing dissolved because a wire moved/was deleted, or the
    /// point became a T/merge, or the dot was never on a crossing). Callers remove these as part
    /// of the same undoable edit that dissolved the crossing. O(N): one connectivity pass.
    /// </summary>
    public List<EditableDot> FindInvalidDots()
    {
        if (Dots.Count == 0) return [];
        var cg = ComputeConnectivityGeometry();
        var invalid = new List<EditableDot>();
        foreach (var d in Dots)
            if (!cg.IsCrossingAtDot(d.X, d.Y)) invalid.Add(d);
        return invalid;
    }

    /// <summary>Snapshot of a net label's anchor before revalidation changed it (for undo).</summary>
    public readonly record struct NetLabelAnchorSnap(
        EditableNetLabel Label,
        string OwnerWireId, int SegmentIndex, double AlongT,
        double OffsetX, double OffsetY, double X, double Y);

    /// <summary>What a net-label revalidation pass changed (for undo by the wrapping command).</summary>
    public readonly record struct NetLabelRevalidation(
        List<(EditableNetLabel Label, int Index)> Removed,
        List<NetLabelAnchorSnap> Reanchored);

    /// <summary>
    /// The points strictly INSIDE one segment of <paramref name="wire"/> where something else joins it —
    /// another wire's vertex (a T, or a corner meeting it), a component pin, a user junction dot, or the
    /// foot of a net label anchored to that segment — ordered from the segment's first vertex to its
    /// second. Empty when nothing joins the segment between its own two vertices.
    ///
    /// <para>A wire that runs THROUGH a junction is still one polyline: the schematic never splits it,
    /// because the T connects by geometry (<see cref="ComputeConnectivityGeometry"/>). These points are
    /// what lets the editor treat each stretch between two junctions as its own span — select one and
    /// delete it, and the rest of the wire still reaches every pin it reached (designer feedback round 11).</para>
    /// </summary>
    public IReadOnlyList<(double X, double Y)> JunctionsOnSegment(EditableWire wire, int segmentIndex)
    {
        var pts = wire.Points;
        if (segmentIndex < 0 || segmentIndex >= pts.Count - 1) return [];
        var (ax, ay) = pts[segmentIndex];
        var (bx, by) = pts[segmentIndex + 1];
        var found = new Dictionary<(long, long), (double X, double Y)>();
        void Consider(double x, double y)
        {
            if (SchematicGeometry.PointOnSegmentInterior(x, y, ax, ay, bx, by, ConnectTolerance))
                found.TryAdd(QuantKey(x, y), (x, y));
        }

        foreach (var w in Wires)
        {
            if (ReferenceEquals(w, wire)) continue;
            foreach (var (x, y) in w.Points) Consider(x, y);
        }
        foreach (var comp in Components)
            foreach (var def in PortDefsOf(comp))
                if (!comp.IsPortDetached(def.PortIndex))
                {
                    var (x, y) = PortWorldOf(comp, def);
                    Consider(x, y);
                }
        foreach (var d in Dots) Consider(d.X, d.Y);
        foreach (var l in NetLabels)
            if (l.OwnerWireId == wire.Id && l.SegmentIndex == segmentIndex)
                Consider(ax + l.AlongT * (bx - ax), ay + l.AlongT * (by - ay));

        return [.. found.Values.OrderBy(p => (p.X - ax) * (p.X - ax) + (p.Y - ay) * (p.Y - ay))];
    }

    /// <summary>First wire whose body passes through (px,py) within <paramref name="tol"/>, else null.</summary>
    public EditableWire? WireUnderPoint(double px, double py, double tol)
    {
        foreach (var w in Wires)
        {
            var pts = w.Points;
            for (int i = 0; i < pts.Count - 1; i++)
                if (SchematicGeometry.PointOnSegment(px, py, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, tol))
                    return w;
        }
        return null;
    }

    /// <summary>
    /// Re-enforces the net-label invariant after a geometry edit (no label hangs unassigned):
    ///  • valid anchor (owner exists, segment in range) → untouched (BuildRenderModel keeps X,Y fresh);
    ///  • owner exists but segment renumbered/shortened → re-anchor on the same wire at the current draw point;
    ///  • owner gone (deleted / merged / split) → re-home to a wire under the label's foot if one exists
    ///    (merge &amp; split preserve geometry, so the foot still lands on the surviving wire), else remove it.
    /// Returns the changes so the wrapping command can undo them. Mutates in place.
    /// </summary>
    public NetLabelRevalidation RevalidateNetLabels()
    {
        List<(EditableNetLabel, int)> removed    = [];
        List<NetLabelAnchorSnap>      reanchored = [];

        for (int i = NetLabels.Count - 1; i >= 0; i--)
        {
            var l = NetLabels[i];
            if (!l.IsAnchored) continue;   // legacy free label — leave alone

            var owner = FindWire(l.OwnerWireId);
            if (owner is not null && l.SegmentIndex >= 0 && l.SegmentIndex < owner.Points.Count - 1)
                continue;                  // valid anchor — no change needed

            var snap = new NetLabelAnchorSnap(
                l, l.OwnerWireId, l.SegmentIndex, l.AlongT, l.OffsetX, l.OffsetY, l.X, l.Y);

            if (owner is not null)
            {
                // Owner exists but its segment list changed under the label — re-anchor on it,
                // keeping the label's current draw position.
                l.AnchorToWire(owner, l.X, l.Y);
                reanchored.Add(snap);
                continue;
            }

            // Owner gone. Re-home to a wire coincident with the label's foot (merge/split keep geometry);
            // if the foot lies on no wire, the node is gone → remove the label.
            double footX = l.X - l.OffsetX, footY = l.Y - l.OffsetY;
            var host = WireUnderPoint(footX, footY, ConnectTolerance);
            if (host is not null)
            {
                l.AnchorToWire(host, l.X, l.Y);
                reanchored.Add(snap);
            }
            else
            {
                removed.Add((l, i));
                NetLabels.RemoveAt(i);
            }
        }

        return new NetLabelRevalidation(removed, reanchored);
    }

    /// <summary>
    /// Computes just the connection dots from the current geometry — the same result as
    /// BuildRenderModel's ConnectionDots, without building the full render model. Used for the
    /// live dot preview during drags (the geometry is live-mutated as the drag progresses).
    /// O(N) like the full connectivity pass.
    /// </summary>
    public IReadOnlyList<SchematicDot> ComputeConnectionDots()
        => AssembleConnectionDots(ComputeConnectivityGeometry());

    // ── Factory: convert from legacy demo render model ────────────────────────

    /// <summary>
    /// Import an existing immutable SchematicModel (from SchematicModelBuilder demos)
    /// into this editable model. Parameters are synthesized from the labels.
    /// </summary>
    public static SchematicEditModel FromRenderModel(SchematicModel src)
    {
        var m = new SchematicEditModel
        {
            GridSize = src.GridSize,
        };

        foreach (var rc in src.Components)
        {
            var info = ComponentTypeRegistry.Get(rc.Symbol);
            var c = new EditableComponent
            {
                InstanceName     = rc.InstanceName,
                Symbol           = rc.Symbol,
                X = rc.X, Y = rc.Y,
                Rotation         = rc.Rotation,
                MirrorX          = rc.MirrorX,
                ShowTypeLabel    = info.DefaultShowTypeLabel,
                ShowInstanceName = info.DefaultShowInstanceName,
            };
            // For variadic types derive N from the type label ("Z1P"→1, "SDD2"→2).
            // Fallback by pin count: ZPort and SDD both use 2N pins (N = pins/2).
            int portCount = 0;
            if (rc.Symbol is SymbolKind.ZPort or SymbolKind.Sdd)
            {
                if (rc.Labels.Count > 0 &&
                    ComponentTypeRegistry.TryParseCode(rc.Labels[0], out _, out int parsed) && parsed >= 1)
                    portCount = parsed;
                else
                    portCount = Math.Max(1, rc.Ports.Count / 2);
            }
            var template = ComponentTypeRegistry.DefaultParameters(rc.Symbol, portCount);

            // Match shown labels to shown template slots; skip hidden params (e.g. NumPorts).
            // Without the skip, slot 0 (NumPorts, hidden) would consume Labels[2] (the first
            // visible param label), assigning the impedance value to NumPorts and corrupting PortCount.
            int li = 2;   // next label to consume: Labels[0]=type, Labels[1]=name, Labels[2+]=shown params
            foreach (var tp in template)
            {
                string expr;
                if (tp.ShowOnSchematic)
                    expr = li < rc.Labels.Count ? ExtractExpressionFromLabel(rc.Labels[li++]) : "";
                else
                    expr = tp.Expression;   // hidden: use template default, never a label
                c.Parameters.Add(new EditableParameter
                    { Name = tp.Name, Expression = expr, Unit = tp.Unit, ShowOnSchematic = tp.ShowOnSchematic, Dimension = tp.Dimension });
            }
            m.Components.Add(c);
        }

        foreach (var rw in src.Wires)
        {
            var w = new EditableWire();
            w.Points.AddRange(rw.Points);
            m.Wires.Add(w);
        }

        foreach (var rd in src.ConnectionDots)
            m.Dots.Add(new EditableDot { X = rd.X, Y = rd.Y });

        return m;
    }

    // ── Selection helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// Extracts the bare expression from a pre-formatted parameter label.
    /// Labels produced by MakeComponent/ToRenderComponent have the form:
    ///   "Name = Expr Unit", "Name = Expr", "Expr Unit", or "Expr".
    /// The "Name = " prefix is stripped; the trailing unit token (if any) is stripped;
    /// only the expression portion is returned.
    /// </summary>
    private static string ExtractExpressionFromLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "";

        // Strip "Name = " prefix (produced by ToRenderComponent when Name is non-empty)
        int eqIdx = label.IndexOf(" = ", StringComparison.Ordinal);
        string exprUnit = eqIdx >= 0 ? label[(eqIdx + 3)..].TrimStart() : label.Trim();

        // Strip trailing unit token: last whitespace-separated token starting with a letter
        int lastSpace = exprUnit.LastIndexOf(' ');
        if (lastSpace > 0)
        {
            string tail = exprUnit[(lastSpace + 1)..];
            if (tail.Length > 0 && char.IsLetter(tail[0]))
                return exprUnit[..lastSpace].Trim();
        }
        return exprUnit;
    }

    public EditableComponent?  FindComponent(string id) => Components.FirstOrDefault(c => c.Id == id);
    public EditableWire?       FindWire(string id)      => Wires.FirstOrDefault(w => w.Id == id);
    public EditableDot?        FindDot(string id)       => Dots.FirstOrDefault(d => d.Id == id);
    public EditableCanvasObject? FindCanvasObject(string id) => CanvasObjects.FirstOrDefault(o => o.Id == id);
    public EditableNetLabel?   FindNetLabel(string id)  => NetLabels.FirstOrDefault(n => n.Id == id);

    // ── Shared name-generation helper ─────────────────────────────────────────

    /// <summary>
    /// Returns the next available instance name for <paramref name="prefix"/>: the lowest
    /// positive integer N such that "{prefix}{N}" is not in <paramref name="existingNames"/>.
    /// Example: existing = {"R1","R2","R5"}, prefix = "R" → "R3".
    /// Shared by the place path, type-change path, and paste path so only one implementation exists.
    /// </summary>
    public static string NextAvailableName(IEnumerable<string> existingNames, string prefix)
    {
        var used = existingNames
            .Where(n => n.StartsWith(prefix))
            .Select(n => n[prefix.Length..])
            .Where(s => int.TryParse(s, out _))
            .Select(int.Parse)
            .ToHashSet();
        int i = 1;
        while (used.Contains(i)) i++;
        return prefix + i;
    }

    /// <summary>Convenience overload: scans component instance names.</summary>
    public static string NextAvailableName(IEnumerable<EditableComponent> existing, string prefix)
        => NextAvailableName(existing.Select(c => c.InstanceName), prefix);

    /// <summary>Convenience overload: derives the prefix from the registry.</summary>
    public static string NextAvailableName(IEnumerable<EditableComponent> existing, SymbolKind kind)
        => NextAvailableName(existing, ComponentTypeRegistry.InstancePrefix(kind));
}
