using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign;

/// <summary>The package as the <c>package</c> host call gives it: the type, its leads in pin order, its pad pin, each lead's
/// inner end (centre and size, m, package frame) and the height a lead's top stands at.</summary>
/// <param name="Lands">How wide each lead's land on the board is, m: the width its board line is drawn at.</param>
public sealed record PackageFrame(string Type, IReadOnlyList<string> Leads, string Pad,
    IReadOnlyDictionary<string, (double X, double Y, double W, double H)> InnerEnds, double LeadTop, IReadOnlyDictionary<string, double> Lands)
{
    /// <summary>The lead each role is (<c>G1</c> → <c>1</c>), in a package whose leads are numbered; null where they are named for what they do.</summary>
    public PackageRoles? Roles { get; init; }

    /// <summary>The moulding compound round the wires: conductivity, W/(m·K), and permittivity. Zero and one in an air cavity.</summary>
    public double MouldK { get; init; }
    public double MouldEr { get; init; } = 1;

    /// <summary>The middle of each land's outer edge, m, package frame.</summary>
    public IReadOnlyDictionary<string, (double X, double Y)> LandEnds { get; init; } = new Dictionary<string, (double, double)>();

    /// <summary>No package: the dies stand on a laminate and <see cref="InnerEnds"/> are the landings of its lines, planned as a leadless
    /// package is and drawn turned back.</summary>
    public bool Laminate { get; init; }

    /// <summary>The pads of a lead that has several, across the lead and in order, each its middle and its width, m; none where it has one.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(double X, double W)>> PadsOf { get; init; } = new Dictionary<string, IReadOnlyList<(double, double)>>();

    /// <summary>Where a wire of an array from <paramref name="lo"/> to <paramref name="hi"/> lands on a lead of several pads, m, and on which: the array spreads over
    /// those it can reach as if they were one pad with no gaps.</summary>
    public static double OnPads(IReadOnlyList<(double X, double W)> all, double x, double lo, double hi)
    {
        const double margin = 0.1e-3;
        var pads = Reached(all, lo, hi);
        if (pads.Count == 1) return PackagedPlacement.OnLead(x, lo, hi, pads[0].X, pads[0].W);
        double whole = pads.Sum(p => p.W), u = whole / 2 + (hi > lo ? (x - (lo + hi) / 2) / (hi - lo) * (whole - 2 * margin) : 0);
        int i = 0;
        while (i < pads.Count - 1 && u > pads[i].W + 1e-9) u -= pads[i++].W;
        return pads[i].X + Math.Clamp(u - pads[i].W / 2, -pads[i].W / 2 + margin, pads[i].W / 2 - margin);
    }

    /// <summary>The pads an array that wide lands on: wires that fan out further leave no room for the bonding tool between them where they start.</summary>
    public static IReadOnlyList<(double X, double W)> Reached(IReadOnlyList<(double X, double W)> pads, double lo, double hi) =>
        pads.Where(p => p.X - p.W / 2 <= hi + Fan && p.X + p.W / 2 >= lo - Fan).ToList() is { Count: > 0 } near ? near : [pads.MinBy(p => Math.Abs(p.X - (lo + hi) / 2))];
    private const double Fan = 0.5e-3;      // assumed

    /// <summary>A role's pads by name, in the order of <see cref="PadsOf"/>.</summary>
    internal IReadOnlyList<string> PadNames(string role) => [.. Roles!.Pads(role).OrderBy(p => PadAt[p])];
    /// <summary>Where each pad that shares a role stands across its side, m.</summary>
    public IReadOnlyDictionary<string, double> PadAt { get; init; } = new Dictionary<string, double>();

    /// <summary>A lead's net on the board, or inside the package.</summary>
    internal string Net(string lead, bool inner)
    {
        string name = Roles?.Leads.FirstOrDefault(r => r.Value == lead).Key ?? (inner ? null : Roles?.Shared.GetValueOrDefault(lead)) ?? lead;
        return (char.IsDigit(name[0]) ? "p" : "") + name.ToLowerInvariant() + (inner && !Laminate ? "i" : "");
    }

    /// <summary>A point of the plan in the package's own frame, and a turn.</summary>
    internal (double X, double Y) At(double x, double y) => Roles is null && !Laminate ? (x, y) : PackageRoles.Out(x, y);
    internal double Turn(double degrees) => Roles is null && !Laminate ? degrees : (degrees + 270) % 360;
}

/// <summary>
/// What each numbered lead of a leadless package is: gates on the left side, drains on the right, the main device at the top. Parts are planned
/// with the drains along +y, as in a package with named leads, so such a package is planned a quarter turn anticlockwise and drawn turned back.
/// </summary>
public sealed record PackageRoles(IReadOnlyDictionary<string, string> Leads)
{
    /// <summary>With one path the other pads of the gate's and the drain's side, each with the role it shares.</summary>
    public IReadOnlyDictionary<string, string> Shared { get; init; } = new Dictionary<string, string>();

    /// <summary>A role's pads: its own, and those that share it.</summary>
    public IEnumerable<string> Pads(string role) => Shared.Where(p => p.Value == role).Select(p => p.Key).Append(Leads[role]);

    /// <summary>A point or a size of the package in the plan, and back.</summary>
    public static (double X, double Y) In(double x, double y) => (-y, x);
    public static (double X, double Y) Out(double x, double y) => (y, -x);

    /// <summary>The leads of a package by what they do: the outermost of each side, or as <paramref name="typed"/> says (<c>G1 1, D1 8, G2 4,
    /// D2 5, V1 7</c>). Null where a side has fewer than two. With <paramref name="paths"/> 1 there is one gate and one drain, the middle ones.</summary>
    public static PackageRoles? Of(IReadOnlyList<(string Name, string Side, double Y)> leads, string typed, out string? problem, int paths = 2)
    {
        problem = null;
        var roles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (side, role) in new[] { ("left", "G"), ("right", "D") })
        {
            var row = leads.Where(l => l.Side == side).OrderByDescending(l => l.Y).ToList();
            if (paths == 1 && row.Count > 0) { roles[role + "1"] = row[(row.Count - 1) / 2].Name; continue; }
            if (row.Count < 2) return null;
            (roles[role + "1"], roles[role + "2"]) = (row[0].Name, row[^1].Name);
        }
        foreach (string pair in typed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] w = pair.Split([' ', '='], StringSplitOptions.RemoveEmptyEntries);
            string role = w[0].ToUpperInvariant();
            if (role == "AUTO") continue;
            if (paths == 1 && role is "G" or "D" or "V") role += "1";
            if (w.Length != 2 || role is not ("G1" or "D1" or "V1") && (paths == 1 || role is not ("G2" or "D2" or "V2")) || leads.All(l => l.Name != w[1]))
            {
                problem = paths == 1 ? $"\"{pair}\" is not a pad: write G {roles["G1"]}, D {roles["D1"]}." : $"\"{pair}\" is not a pad: write G1 {roles["G1"]}, D1 {roles["D1"]}, G2 {roles["G2"]}, D2 {roles["D2"]}.";
                continue;
            }
            roles[role] = w[1];
        }
        if (roles.Values.Distinct().Count() < roles.Count) problem = "One pad has two uses.";
        // one path has the whole side, up to a pad that does something else
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        if (paths == 1)
            foreach (string role in new[] { "G1", "D1" })
            {
                var row = leads.Where(l => l.Side == leads.First(q => q.Name == roles[role]).Side).OrderByDescending(l => l.Y).Select(l => l.Name).ToList();
                foreach (int step in new[] { -1, 1 })
                    for (int i = row.IndexOf(roles[role]) + step; i >= 0 && i < row.Count && !roles.ContainsValue(row[i]); i += step) shared[row[i]] = role;
            }
        return new PackageRoles(roles) { Shared = shared };
    }
}

/// <summary>The layers a die is drawn on, each a layer and a datatype: its bond pads, and where the technology has them its back metal, its
/// edge and the opening of its passivation.</summary>
public sealed record DieLayers(int[] Pad, int[]? Back, int[]? Edge, int[]? Opening);

/// <summary>A part's place in the package frame, m: the die plan's bars (<c>main die</c>, <c>main Cshunt</c>, <c>main Cmatch</c>, …).</summary>
public sealed record PartRect(string Name, double X, double Y, double W, double H);

/// <summary>A series L-C from a gate pad to ground, resonant near the second harmonic: the capacitor (F), and the inductance (H) that is missing from
/// the wires as drawn while a search tries values the wires have not been drawn for; 0 in what is placed.</summary>
public sealed record GateTrap(double C, double Missing = 0)
{
    /// <summary>The wires' inductance that resonates <paramref name="c"/> at <paramref name="f"/>.</summary>
    public static double L(double c, double f) => 1 / (Math.Pow(2 * Math.PI * f, 2) * c);
    /// <summary>The capacitor that resonates wires of <paramref name="l"/> at <paramref name="f"/>.</summary>
    public static double Of(double l, double f) => L(l, f);

    /// <summary>The capacitor a design starts from, F: 10 pF at 2 GHz, less at a higher frequency, and no more than half of the gate's own, which
    /// it loads at the fundamental.</summary>
    public static double Usual(double f0, double gateC) => Math.Min(10e-12 * 2e9 / f0, gateC / 2);
}

/// <summary>What packaged Place writes (§8.10, §9.1): the phase-4 output design's in-package parts, the level-1 dies, the
/// package, its wire arrays and a short board line on each lead, as DOH-7's product was drawn by hand.</summary>
public sealed record PackagedSpec
{
    public required PlaceSpec Place { get; init; }
    public required PackageFrame Package { get; init; }
    /// <summary>The die plan's bars, as the room check takes them.</summary>
    public required IReadOnlyList<PartRect> Parts { get; init; }
    /// <summary>Wire count and diameter (m) of each array the network names: <c>main series</c>, <c>main shunt</c>, …</summary>
    public required IReadOnlyDictionary<string, (int Count, double Diameter)> Wires { get; init; }
    /// <summary>The die technology's layers. The dies and capacitors are both drawn in it.</summary>
    public required DieLayers Layers { get; init; }
    /// <summary>What the bond wires' feet are at, °C.</summary>
    public double PadTempC { get; init; } = PackagedPlacement.PadTempC;
    /// <summary>How high a bond pad stands over the flange, m.</summary>
    public double DieTop { get; init; } = 0.1e-3;
    /// <summary>The chip size (<c>01005</c>) of a laminate's lumped input parts, which then have a layout of their own; null for none.</summary>
    public string? ChipSize { get; init; }
    /// <summary>A laminate's artwork, a <c>.clay</c> the product's parts are laid out on; null in a package.</summary>
    public string? Artwork { get; init; }
    /// <summary>The start of each device's first output line, main then peaking, on the product's board: its width (m) and what its
    /// <see cref="LineLength"/> is worth, degrees at the centre. The lines after the product go on from there. Empty: a line as wide as the lead's
    /// land, on top of the network's.</summary>
    public IReadOnlyList<(double Width, double Degrees)> DrainLines { get; init; } = [];
    /// <summary>The board line on each gate lead, m wide; the lead's own land when zero.</summary>
    public double GateWidth { get; init; }
    /// <summary>How far each gate and drain line runs back under its lead toward the board's cut-out, m, on top of <see cref="LineLength"/>.</summary>
    public double UnderLead { get; init; }
    /// <summary>The line on a passive die that joins the paths inside the package; null for lines on the board.</summary>
    public PackageCombiner? Combiner { get; init; }
    /// <summary>The amplifier's board: the splitter, input matches and combiner around the product in microstrip; null places none.</summary>
    public BoardSpec? Board { get; init; }
    /// <summary>The product ends at its leads, with no board on them: the package's own reference plane.</summary>
    public bool AtLeads { get; init; }
    /// <summary>What a 3D EM run solves: the 3D views are then set up for it, and the board has its two sides as cells of their own where it is solved in parts.</summary>
    public EmPlan? Em { get; init; }
    /// <summary>A metal cover over the board; null for none.</summary>
    public ShieldSpec? Shield { get; init; }
    /// <summary>The package's body over the board in the plan's frame, m wide and long, and how high it stands over the board's copper.</summary>
    public (double X, double Y, double Tall) Body { get; init; }
    /// <summary>What the product's 3D view is fed by: <c>sheet</c>s under its lines' ends, <c>wave</c> or <c>wall</c> ports at the board's edge.</summary>
    public string PortKind { get; init; } = "sheet";

    /// <summary>The package's bias leads, and so their board lines and ports: "bent" beside the drain's, or "straight" out of its ends.</summary>
    public string BiasLeads { get; init; } = "bent";
    public double Loop { get; init; } = 0.3e-3;
    /// <summary>How far the wires from the gate lead to the input match rise over the lead, m.</summary>
    public double LeadLoop { get; init; } = 0.3e-3;
    /// <summary>The arrays asked for as low as possible, by the same names and "main lead" for a gate lead's own, and how low that is, m.</summary>
    public IReadOnlySet<string> Low { get; init; } = new HashSet<string>();
    public double LowLoop { get; init; } = 0.3e-3;
    /// <summary>Make physical's loop heights by array ("main series", "peaking shunt", …), m; an array not named here
    /// takes <see cref="Loop"/>.</summary>
    public IReadOnlyDictionary<string, double> Loops { get; init; } = new Dictionary<string, double>();
    /// <summary>The input match inside the package, main then peaking; null for wires straight from the gate lead to the die. Its bar in the
    /// die plan is <c>main Cin</c>, its gate wires' array <c>main gate</c>.</summary>
    public IReadOnlyList<PackageInput?> InputMatch { get; init; } = [null, null];
    /// <summary>The second-harmonic resonator at each gate, main then peaking: a MOS capacitor beside the die and wires of its own from the gate pad;
    /// null for none. Its bar in the die plan is <c>main C2f0</c>, its wires' array <c>main 2f0</c>.</summary>
    public IReadOnlyList<GateTrap?> Gate2f0 { get; init; } = [null, null];
    /// <summary>The decoupling part's side, m (assumed 1 mm).</summary>
    public double DecapSize { get; init; } = 1e-3;
    /// <summary>How far each lead's board line runs, at its land's width, to the board's edge, m (assumed 100 mil).</summary>
    public double LineLength { get; init; } = 2.54e-3;
    /// <summary>How wide a line on a laminate is, m: 50 Ω. Only its landing under the wires is as wide as they are.</summary>
    public double LineWidth { get; init; } = 0.2e-3;
}

/// <summary>
/// Packaged Place: the cells of a two-device design inside one package — a die cell per device (one die of its dies, D-9),
/// a capacitor cell for each Cshunt and Cmatch and one for the decoupling part, each with its layout in the die technology,
/// and the product cell drawing the package, the dies and capacitors inside it and every wire array between them, with a
/// board line on each lead to the product's pins. The product asks circuitRF (<c>derive</c>) to make its layout with the
/// parts placed in the package's frame, carry the wires onto it and make its 3D view: none of that placement is here.
/// </summary>
public static class PackagedPlacement
{
    /// <summary>A bond wire group's name: the device (M; P; P2 for a second peaking one; F for a design's only one), then the wire. G1 runs from the gate lead to the first thing
    /// it lands on, G2 on from the input capacitor to the die; D1 from the drain to the lead (or a T match's capacitor), D2 is the shunt L, D3 a T match's
    /// second wires; G3 runs from the gate to the second harmonic's capacitor; B1 joins the blocking and baseband capacitors, B2 the baseband capacitor and its lead. A device of several dies adds _1, _2.</summary>
    public static string WireGroup(string device, string wire) => (device == "main" ? "M" : device == "final" ? "F" : device.StartsWith("peak2", StringComparison.Ordinal) ? "P2" : "P") + wire;

    private static string N(double v) => Placement.N(v);
    private static long Nm(double m) => (long)Math.Round(m * 1e9);
    /// <summary>What the pads the wires stand on are taken to be at when the wires' own temperature is solved, °C, where the design says no other.</summary>
    public const double PadTempC = 125;

    /// <summary>The strip of a die that heats, m: along it as wide as its bond pads, across it a gate finger's length (the room between the pads where
    /// <paramref name="finger"/> is zero or more than that), and from its edge to a bond pad's middle.</summary>
    public static (double Width, double Depth, double ToPad) Heated(PartRect die, double finger)
    {
        double room = Math.Max(die.H - 2 * (DieMargin + PadDepth), 0.05e-3), depth = finger > 0 ? Math.Min(finger, room) : room;
        return (Math.Max(die.W - 2 * DieMargin, DieMargin), depth, (room - depth + PadDepth) / 2);
    }

    /// <summary>A bench with its microstrip lines on a board of a temperature of its own, °C, for their heating; without it they take the bench's <c>temp</c>, the dies'.</summary>
    public static string OnBoardAt(string cnl, double boardC) => System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^(\s*M[A-Z]+:\S+ [^\r\n]*\bW1?=[^\r\n]*)$", $"$1 TempBase={N(boardC)}");
    private const double Gap = 0.2e-3, DieMargin = 0.1e-3, PadDepth = 0.2e-3, FootIn = 0.04e-3, CapInset = 0.05e-3, Landing = 0.4e-3, OpeningIn = 5e-6, ToolTip = 0.17e-3;    // ToolTip: feet side by side, a bonding tool's tip and a little

    /// <summary>Between the feet of two wires that leave a pad in different directions, m: the bonding tool's cone passes the other wire's rise with 0.135 mm to spare.</summary>
    public const double ToolRoom = 0.31e-3;
    /// <summary>The least between two feet of one array, m: half a tool's tip and the wire.</summary>
    public const double LeastPitch = 0.105e-3;

    /// <summary>Where the wires of a series and a shunt array that share a die's drain pad land on it, as fractions of the pad's width: evenly
    /// spaced over it and shared out along it, so no wire of one crosses or touches a wire of the other.</summary>
    public static (double[] Series, double[] Shunt) Share(int series, int shunt)
    {
        int n = series + shunt;
        var (a, b) = (new List<double>(), new List<double>());
        for (int i = 0; i < n; i++)
        {
            bool isShunt = shunt > 0 && (i + 1) * shunt / n > i * shunt / n;
            (isShunt ? b : a).Add((i + 0.5) / n);
        }
        return ([.. a], [.. b]);
    }

    /// <summary>The same where the shunt's capacitor stands beside the die: its wires have the end of the pad next to it and leave sideways.
    /// <paramref name="leadless"/>: a wider step between the two arrays, whose wires leave in different directions, for the bonder's tool: on a pad
    /// <paramref name="padWidth"/> wide never less than <see cref="ToolRoom"/>, however many wires there are.</summary>
    public static (double[] Series, double[] Shunt) ShareBeside(int series, int shunt, double outward, bool leadless = false, double padWidth = 0)
    {
        int n = series + shunt, first = outward < 0 ? shunt : series;
        double step = leadless ? 0.4 : 0;
        if (leadless && padWidth > ToolRoom && (ToolRoom * n - padWidth) / (padWidth - ToolRoom) is var wider && padWidth / (n + wider) >= LeastPitch) step = Math.Max(step, wider);
        double[] at = [.. Enumerable.Range(0, n).Select(i => (i + 0.5 + (i < first ? 0 : step)) / (n + step))];
        return outward < 0 ? (at[shunt..], at[..shunt]) : (at[..series], at[series..]);
    }

    /// <summary>Whether a capacitor stands beside its die and not before it, and which way: 0 for before it.</summary>
    public static double Beside(PartRect die, PartRect cap) => Math.Abs(cap.X - die.X) >= (die.W + cap.W) / 2 ? Math.Sign(cap.X - die.X) : 0;

    /// <summary>The feet of wires from a die's drain pad to a capacitor beside it: they land one behind the other along the capacitor, the one that leaves
    /// farthest from it nearest the lead, so none crosses another. <paramref name="ends"/>: kept free at each end of the capacitor, m.</summary>
    public static (double X0, double X1, double Y1)[] Sideways(PartRect die, PartRect cap, double[] share, double padWidth, double sign, double ends = CapInset + FootIn)
    {
        double outward = Beside(die, cap);
        int n = share.Length;
        // a capacitor back toward the gate turns the order round
        bool back = sign * cap.Y + cap.H / 2 < sign * die.Y + die.H / 2 - 0.1e-3;
        return [.. share.Select((at, i) =>
        {
            int fromFar = outward > 0 != back ? i : n - 1 - i;
            return (die.X + (at - 0.5) * padWidth, cap.X - outward * cap.W / 4, cap.Y + sign * (0.5 - (fromFar + 0.5) / n) * (cap.H - 2 * ends));
        })];
    }

    /// <summary>Kept free of a sideways array's feet at each end of its capacitor on a leadless package, m: the bias lead's wires and the decoupling part's start there,
    /// and the bonder's tool needs room between them.</summary>
    private const double CapEnds = 0.34e-3, CapFirst = CapInset + 2 * FootIn + ToolRoom + 0.05e-3;
    /// <remarks><paramref name="wires"/> on a capacitor <paramref name="height"/> long: the first foot stands off its end by the decoupling wires' own place and the tool's room.</remarks>
    public static double EndsKept(bool leadless, bool decoupled, int wires, double height)
        => !leadless || !decoupled ? CapInset + FootIn : wires < 2 ? CapEnds : Math.Min(Math.Max(CapEnds, (CapFirst - height / (2 * wires)) / (1 - 1.0 / wires)), Math.Max(CapEnds, height / 2 - 0.1e-3));

    /// <summary>How much farther from the pad's edge a wire that leaves sideways has its foot, m: a wedge foot lies along its wire, so near the edge it would
    /// hang over it. Leadless packages only; a flanged product keeps the wires it was tuned with.</summary>
    public static double SideFoot(bool leadless) => leadless ? PadDepth / 2 - FootIn : 0;

    /// <summary>Where a wire's foot stands on a lead whose inner end is centred at <paramref name="y"/>: its middle, or on a leadless package's longer pad a
    /// quarter millimetre in from the end that faces the die.</summary>
    public static double LeadFoot(double y, double height, bool leadless) => leadless ? y - Math.Sign(y) * Math.Max(0, height / 2 - 0.25e-3) : y;

    /// <summary>What one end of a wire array stands on, as the wBond has it: a line, a strip or a lead, else a die or a chip part, through which the
    /// current goes on down to the plane.</summary>
    public static string LandingWord(bool line) => line ? "LineOrLead" : "DieOrChip";

    /// <summary>Where a wire that starts at <paramref name="x"/> lands across a lead: straight ahead, or, when the array runs from <paramref name="lo"/> to
    /// <paramref name="hi"/> and that is past the lead's edges, drawn in so all its feet are on it.</summary>
    public static double OnLead(double x, double lo, double hi, double leadX, double leadWidth)
    {
        double half = Math.Max(leadWidth / 2 - 0.1e-3, 0);
        if (lo >= leadX - half && hi <= leadX + half) return x;
        double span = Math.Min(hi - lo, 2 * half), middle = Math.Clamp((lo + hi) / 2, leadX - half + span / 2, leadX + half - span / 2);
        return hi > lo ? middle + (x - (lo + hi) / 2) * span / (hi - lo) : middle;
    }

    /// <summary>The least width a die is drawn at, m: a bond pad of a few wires and its margins (assumed).</summary>
    public const double MinDieWidth = 0.6e-3;

    /// <summary>The width of a device's dies side by side, m: <paramref name="mm"/> of gate at <paramref name="mmPerMm"/> of edge each.</summary>
    public static double DiesWidth(double mm, double mmPerMm, int dies) => dies * Math.Max(MinDieWidth, mm * mmPerMm * 1e-3 / dies) + (dies - 1) * Gap;

    /// <summary>How many wires fit side by side on the pads of a device's dies: a wire's diameter between two of them.</summary>
    public static int WiresThatFit(double width, int dies, double diameter) =>
        dies * Math.Max(2, (int)(((width - (dies - 1) * Gap) / dies - 2 * DieMargin + diameter) / (2 * diameter) + 1e-6));

    /// <summary>The drain leads of the main and the peaking device: the first, and the one farthest from it, so a package with more than two
    /// has each device at its own end, beside a bias lead of its own. The second is null in a package of one.</summary>
    public static (string Main, string? Peaking)? DrainLeads(IEnumerable<(string Name, double X)> leads)
    {
        var d = leads.Where(l => l.Name.Length > 0 && char.ToUpperInvariant(l.Name[0]) == 'D').OrderBy(l => l.Name, StringComparer.Ordinal).ToList();
        if (d.Count == 0) return null;
        return (d[0].Name, d.Count == 1 ? null : d.Skip(1).OrderByDescending(l => Math.Abs(l.X - d[0].X)).First().Name);
    }

    /// <summary>Each device's bias lead: the nearest one, never one lead for both while there are two.</summary>
    private static string?[] VideoLeads(PackageFrame pk, IReadOnlyList<string> drains)
    {
        var v = pk.InnerEnds.Where(e => e.Key.Length > 0 && char.ToUpperInvariant(e.Key[0]) == 'V').Select(e => (e.Key, e.Value.X)).ToList();
        if (drains.Count == 1) return [v.OrderBy(e => Math.Abs(e.X - pk.InnerEnds[drains[0]].X)).FirstOrDefault().Key];
        if (v.Count < 2) return [v.FirstOrDefault().Key, v.FirstOrDefault().Key];
        double[] x = [.. drains.Select(d => pk.InnerEnds[d].X)];
        var best = (from a in v from b in v where a.Key != b.Key orderby Math.Abs(a.X - x[0]) + Math.Abs(b.X - x[1]) select (a, b)).First();
        return [best.a.Key, best.b.Key];
    }

    /// <summary>The product cell's name.</summary>
    public static string Product(PackagedSpec s) => s.Place.Name + (s.Package.Laminate ? "_module" : "_pkg");

    public static IReadOnlyList<PlacedCell> Cells(PackagedSpec s) => [.. Build(s, probe: false).Cells.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];

    /// <summary>The product's S-parameter bench (DOH-13): the product with its dies taken out, a 50 Ω port on each product
    /// pin and on each die's gate and drain pad, the video pins on a choke; <c>analysis SP1</c> over
    /// <paramref name="f0"/>..<paramref name="f1"/>. The port numbers come back in <see cref="PackagedPorts"/>, so
    /// <see cref="PackagedPaths.FromS"/> can reduce the answer to each device's gate path and drain path.</summary>
    public static (string Cnl, PackagedPorts Ports) PathBench(PackagedSpec s, double f0, double f1, int points)
    {
        var (_, prodCnl, pins) = Build(s, probe: true);
        string prod = Product(s);
        var b = new StringBuilder($"; {prod}_paths: the product's S-parameters with its dies taken out, written by the PA Designer\n");
        b.Append(prodCnl);
        var ports = new Dictionary<string, int>();
        foreach (string pin in pins)
        {
            if (pin.StartsWith("VID", StringComparison.Ordinal)) { b.AppendLine($"L:L{pin} {pin.ToLowerInvariant()} 0 L=1e-5"); continue; }
            ports[pin] = ports.Count + 1;
            b.AppendLine($"Port:P{ports[pin]} {pin.ToLowerInvariant()} 0 Num={ports[pin]} Z=50 Ohm");
        }
        b.AppendLine($"{prod}:XP {string.Join(" ", pins.Select(x => x.ToLowerInvariant()))}");
        b.AppendLine($"analysis SP1 type=sparam start={N(f0)} stop={N(f1)} npts={points}");
        int P(string pin) => ports[pin] - 1;
        int[] Pads(string pre) => [.. ports.Keys.Where(k => k.StartsWith(pre, StringComparison.Ordinal)).Select(P)];
        if (s.Place.Problem.Devices.Count == 1) return (b.ToString(), new PackagedPorts([P("IN_F")], [P("OUT_F")], [Pads("GPAD_F")], [Pads("DPAD_F")], ports.Count));
        return (b.ToString(), new PackagedPorts([P("IN_M"), P("IN_P")], [P(ports.ContainsKey("OUT_M") ? "OUT_M" : "OUT_P"), P("OUT_P")],
            [Pads("GPAD_M"), Pads("GPAD_P")], [Pads("DPAD_M"), Pads("DPAD_P")], ports.Count));
    }

    private static (IReadOnlyList<PlacedCell> Cells, string ProductCnl, List<string> Pins) Build(PackagedSpec s, bool probe)
    {
        var ps = s.Place;
        var p = ps.Problem;
        if (p.Devices.Count > 2) throw new ArgumentException("Packaged Place writes a design of one or two devices.");
        if (ps.Output is not { } od) throw new ArgumentException("Packaged Place needs the output network design.");
        var devs = p.Devices.Select(d => d as Level1Device ?? throw new ArgumentException("Place writes level-1 devices; choose a level under Model and Level 2 first.")).ToArray();
        string nm = ps.Name, prod = Product(s);
        var pk = s.Package;
        var cells = new List<PlacedCell>();
        var body = new StringBuilder();
        var defs = new StringBuilder();
        var place = new List<string>();
        var arrays = new JsonArray();
        var pairs = new List<(string A, string B)>();
        var pins = new List<string>();
        // a lead's line is as wide as its land, and all are one length, so every line ends on one edge of the board
        string Line(string lead) => string.Create(CultureInfo.InvariantCulture, $"W={Math.Round((pk.Lands.TryGetValue(lead, out double w) ? w : 1.1e-3) * 1e3, 3):0.###} mm L={s.LineLength * 1e3:0.###} mm");
        static string Mm(double w, double l) => string.Create(CultureInfo.InvariantCulture, $"W={w * 1e3:0.###} mm L={l * 1e3:0.###} mm");
        string Net(string lead, bool inner) => pk.Net(pk.Roles?.Leads.GetValueOrDefault(lead) ?? lead, inner);
        string Pose(string part, double x, double y, double rot) { var (px, py) = pk.At(x, y); return PackagedPlacement.Pose(part, px, py, pk.Turn(rot)); }
        JsonArray Pt(double x, double y, double z) { var (px, py) = pk.At(x, y); return new(Nm(px), Nm(py), Nm(z)); }

        var ways = PaPath.Of(p.Devices.Count);
        string[] path = [.. ways.Select(q => q.Id)];
        if (DrainLeads(pk.InnerEnds.Select(e => (e.Key, e.Value.X))) is not var (d0, d1)) throw new ArgumentException($"{pk.Type} has no drain lead.");
        if (ways.Count > 1 && d1 is null) throw new ArgumentException($"{pk.Type} has fewer than two drain leads.");
        string[] drains = ways.Count == 1 ? [d0] : [d0, d1!];
        var videos = VideoLeads(pk, drains);
        for (int k = 0; k < ways.Count; k++)
        {
            var o = od.Paths[k];
            string t = ways[k].Tag, T = ways[k].Upper, drain = drains[k];
            var de = pk.InnerEnds[drain];
            string gate = Nearest(pk, 'G', de.X) ?? throw new ArgumentException($"{pk.Type} has no gate lead.");
            string? video = videos[k];
            var ge = pk.InnerEnds[gate];
            double sign = Math.Sign(de.Y) is 0 ? 1 : Math.Sign(de.Y);
            double df = LeadFoot(de.Y, de.H, pk.Roles is not null), gf = LeadFoot(ge.Y, ge.H, pk.Roles is not null);
            double loop = s.Loop;
            PartRect Whole(string name) => s.Parts.FirstOrDefault(r => r.Name == name) ?? throw new ArgumentException($"The die plan has no {name}.");
            PartRect Bar(string what) => s.Parts.FirstOrDefault(r => r.Name == $"{path[k]} {what}")
                ?? throw new ArgumentException($"The die plan has no {path[k]} {what}.");

            // the die cell: one die of the device's dies, gate pad toward the gate lead, drain pad toward the drain lead
            int dies = Placement.Dies(ps, k);
            var bar = Bar("die");
            double dw = (bar.W - (dies - 1) * Gap) / dies;
            string dieCell = $"{nm}_die_{t}";
            // the output design's Cds is the die's own: in the product it sits on the die (the bare amplifier's output
            // block carries it instead)
            var dk = devs[k].PerMm.Cds > 0 || o.Cds <= 0 ? devs[k] : devs[k] with { PerMm = devs[k].PerMm with { Cds = o.Cds / devs[k].WidthMm } };
            var (db, dv) = ps.Models is { } models ? Placement.ModelDie(dieCell, "G D", models[k], p.Centre)
                : Placement.Device(dieCell, "G D", dk, dies, ps.Soft, p.Centre, supply: false);
            var die = Placement.End(db, dieCell, "die", dv) with { Arrange = Sheets.Of(["G RIN M1 D"]), Files = new Dictionary<string, string> { [dieCell + ".clay"] = DieClay(s.Layers, dw, bar.H) } };
            cells.Add(die);
            defs.Append(die.Cnl);
            var dieX = new double[dies];
            for (int j = 0; j < dies; j++)
            {
                dieX[j] = bar.X - bar.W / 2 + (j + 0.5) * dw + j * Gap;
                string u = $"X{T}{j + 1}";
                // each die its own gate and drain net: two dies' pads are two pieces of metal, joined only through their wires
                string sfx = dies > 1 ? (j + 1).ToString(CultureInfo.InvariantCulture) : "";
                if (probe)
                {
                    // the S-parameter bench: the die's pads are the product's pins
                    body.AppendLine($"  R:RGP{T}{j + 1} g{t}{sfx} GPAD_{T}{j + 1} R=1e-6");
                    body.AppendLine($"  R:RDP{T}{j + 1} d{t}{sfx} DPAD_{T}{j + 1} R=1e-6");
                    pins.AddRange([$"GPAD_{T}{j + 1}", $"DPAD_{T}{j + 1}"]);
                }
                // the die's ideal harmonic short follows the frequency (F), as in the bare amplifier: left at the centre it
                // shorts the drain a few percent off it
                else body.AppendLine($"  {dieCell}:{u} g{t}{sfx} d{t}{sfx} F=F{(ps.Models is null ? "" : " Heat=Heat")}");
                place.Add(Pose(u, dieX[j], bar.Y, sign > 0 ? 0 : 180));
            }
            // the feet stand near the pad's outer side: a wedge runs back from its foot, 2·d, and stays on the pad
            double inPad = DieMargin + FootIn, padW = dw - 2 * DieMargin;
            double padG = bar.Y - sign * (bar.H / 2 - inPad), padD = bar.Y + sign * (bar.H / 2 - inPad);

            // which array the next group is, for the ones asked for as low as possible
            string group = "";
            void Array(string name, string from, string to, int count, double dia, Func<int, int, (double X0, double Y0, double Z0, double X1, double Y1, double Z1)> foot, int n)
            {
                // to a lead of several pads, an array to each: a terminal is one connection
                if (pk.PadsOf.FirstOrDefault(p => Net(p.Key, true) == to) is { Key: { } lead, Value: { } pads })
                {
                    var by = Enumerable.Range(0, n).GroupBy(i => pads.Index().MinBy(p => Math.Abs(p.Item.X - foot(i, n).X1)).Index).ToList();
                    foreach (var g in by)
                    {
                        int[] own = [.. g];
                        Draw($"{name}_{g.Key + 1}", from, pk.Net(pk.PadNames(lead)[g.Key], true), (i, _) => foot(own[i], n), own.Length);
                    }
                    return;
                }
                Draw(name, from, to, foot, n);

            void Draw(string name, string from, string to, Func<int, int, (double X0, double Y0, double Z0, double X1, double Y1, double Z1)> foot, int n)
            {
                var wires = new JsonArray();
                for (int i = 0; i < n; i++)
                {
                    var (x0, y0, z0, x1, y1, z1) = foot(i, n);
                    double zt = Math.Max(z0, z1) + loop;
                    wires.Add(new JsonObject
                    {
                        ["DiameterNm"] = Nm(dia), ["Material"] = "Gold",
                        ["Points"] = new JsonArray([.. BondLoop.Arch((x0, y0, z0), (x1, y1, z1), zt).Select(p => (JsonNode)Pt(p.X, p.Y, p.Z))]),
                    });
                }
                var (_, _, start, _, _, end) = foot(0, n);
                var made = new JsonObject
                {
                    ["Name"] = name, ["StartLanding"] = LandingWord(from == "lo" || start == pk.LeadTop), ["EndLanding"] = LandingWord(to == "li" || end == pk.LeadTop), ["Wires"] = wires,
                };
                if (group.Length > 0 && s.Low.Contains($"{path[k]} {group}")) made["AsLowAsPossible"] = true;
                arrays.Add(made);
                pairs.Add((from, to));
            }
            }
            // one array per die (a terminal is one connection, and two dies' pads are two pieces of metal), its wires across the
            // die's pad, each at its share of the pad's width (Share)
            int OnDie(int count, int j) => Math.Max(1, count / dies + (j < count % dies ? 1 : 0));
            void PerDie(string name, string from, string to, int count, double dia, double y0, double z0, double y1, double z1, Func<int, double[]> at, string? lead = null)
            {
                var all = Enumerable.Range(0, dies).SelectMany(j => at(j).Select(q => dieX[j] + (q - 0.5) * padW)).ToArray();
                for (int j = 0; j < dies; j++)
                {
                    double[] share = at(j);
                    double xj = dieX[j];
                    Array(dies > 1 ? $"{name}_{j + 1}" : name, dies > 1 ? $"{from}{j + 1}" : from, to, count, dia, (i, n) =>
                    {
                        double x = xj + (share[i] - 0.5) * padW;
                        return (x, y0, z0, lead is null ? x : Land(lead, x, all.Min(), all.Max()), y1, z1);
                    }, share.Length);
                }
            }
            (double X0, double Y0, double Z0, double X1, double Y1, double Z1) ToLead(PartRect part, int i, int n, double y0, double y1, string lead)
            {
                double At(int q) => part.X + ((q + 0.5) / n - 0.5) * (part.W - 2 * DieMargin);
                return (At(i), y0, s.DieTop, Land(lead, At(i), At(0), At(n - 1)), y1, pk.LeadTop);
            }
            double Land(string lead, double x, double least, double most)
            {
                var end = pk.InnerEnds[lead];
                return pk.PadsOf.TryGetValue(lead, out var pads) ? PackageFrame.OnPads(pads, x, least, most) : OnLead(x, least, most, end.X, end.W);
            }
            bool leaves = s.Combiner is null || k == 1;      // it has a lead of its own
            var joint = s.Combiner is null ? default : PackageCombiner.Feet(Whole("main die"), Whole("main line"), Whole("peaking die"), sign, Wire(s, "main series").Count, Wire(s, s.Wires.ContainsKey("main onward") ? "main onward" : "main series").Count, Wire(s, "peaking series").Count,
                Wire(s, "peaking shunt").Count, Beside(Whole("peaking die"), Whole("peaking Cshunt")), DieMargin, DieMargin + FootIn);
            Use("");
            // the height of the next group's loops, and which array it is, so that one asked for as low as possible is drawn and marked so
            void Use(string array, double? height = null)
            {
                group = array;
                string whole = $"{path[k]} {array}";
                loop = array.Length == 0 ? s.Loop : s.Low.Contains(whole) ? s.LowLoop : height ?? (s.Loops.TryGetValue(whole, out var h) && h > 0 ? h : s.Loop);
            }
            var (sc, sd) = Wire(s, $"{path[k]} series");
            var (hc, hd) = Wire(s, $"{path[k]} shunt");
            double aside = o.HasShunt ? Beside(bar, Bar("Cshunt")) : 0;     // its capacitor beside the die, not before it
            double[] SeriesAt(int j) => s.Combiner is not null ? joint.Series : aside != 0 ? ShareBeside(OnDie(sc, j), OnDie(hc, j), aside, pk.Roles is not null, padW).Series : Share(OnDie(sc, j), o.HasShunt ? OnDie(hc, j) : 0).Series;
            double[] ShuntAt(int j) => Share(OnDie(sc, j), OnDie(hc, j)).Shunt;

            // the second harmonic's wires share the gate pad with the ones that feed it, as the shunt L's share the drain's
            var trap = s.Gate2f0[k];
            var (tc, td) = trap is null ? (0, 0) : Wire(s, $"{path[k]} 2f0");
            // straight from the lead there are as many as the drain has, less the room these take
            int fc = trap is null ? sc : Math.Clamp(WiresThatFit(bar.W, dies, Math.Max(sd, td)) - tc, dies, sc);
            double[] GateAt(int n, int j) => Share(OnDie(n, j), trap is null ? 0 : OnDie(tc, j)).Series;
            if (trap is not null)
            {
                var ch = Bar("C2f0");
                string chCell = $"{nm}_c2f_{t}";
                cells.Add(trap.Missing == 0 ? Cap(s.Layers, chCell, ch, "  C:C1 T 0 C=C2f0", new() { ["C2f0"] = N(trap.C) })
                    : Cap(s.Layers, chCell, ch, "  L:L1 T n1 L=Lmore\n  C:C1 n1 0 C=C2f0", new() { ["Lmore"] = N(trap.Missing), ["C2f0"] = N(trap.C) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {chCell}:CH{T} ch{t}");
                place.Add(Pose($"CH{T}", ch.X, ch.Y, sign > 0 ? 0 : 180));
                int others = s.InputMatch[k] is null ? fc : Wire(s, $"{path[k]} gate").Count;
                Use("2f0");
                PerDie(WireGroup(t, "G3"), $"g{t}", $"ch{t}", tc, td, padG, s.DieTop, ch.Y, s.DieTop, j => Share(OnDie(others, j), OnDie(tc, j)).Shunt);
                Use("");
            }
            if (s.InputMatch[k] is { } im)
            {
                // the gate lead's wires land on the capacitor's (or the IPD's) lead side and the gate's leave its die side
                var ci = Bar("Cin");
                var (gc, gd) = Wire(s, $"{path[k]} gate");
                bool two = im.Pads == 2;
                string at = two ? $"ig{t}" : $"ci{t}", from = two ? $"ia{t}" : at, ciCell = im.Ipd ? $"{nm}_ipd_{t}" : $"{nm}_cin_{t}";
                // two rows end to end on one plate: each wedge runs back 2·d from its foot, and a diameter stays free between them
                double foot = two ? PadCentre(ci.H) : Math.Max(InFoot(ci.H), Math.Min(2.5 * gd, ci.H / 2 - CapInset - gd / 2));
                cells.Add(two && !im.HasSeries
                    ? Two(s, ciCell, ("IN", "G"), ci, alongX: false, 1, "  R:RJ IN G R=max(Rjoin,1e-6)\n  C:C1 G 0 C=Cin", "IN RJ G", new() { ["Rjoin"] = "0", ["Cin"] = N(im.CGate) })
                    : two
                    ? Two(s, ciCell, ("IN", "G"), ci, alongX: false, 1, "  C:C1 IN 0 C=Clead\n  L:L1 IN n1 L=Lser\n  R:R1 n1 G R=max(Rser,1e-6)\n  C:C2 G 0 C=Cgate", "IN L1 R1 G",
                        new() { ["Clead"] = N(im.CLead), ["Lser"] = N(im.Lser), ["Rser"] = N(im.Rser), ["Cgate"] = N(im.CGate) })
                    : Cap(s.Layers, ciCell, ci, "  C:C1 T 0 C=Cin", new() { ["Cin"] = N(im.CGate) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine(two ? $"  {ciCell}:CI{T} {from} {at}" : $"  {ciCell}:CI{T} {at}");
                place.Add(Pose($"CI{T}", ci.X, ci.Y, sign > 0 ? 0 : 180));
                Use("lead", s.LeadLoop);
                Array(WireGroup(t, "G1"), from, Net(gate, true), gc, gd, (i, n) => ToLead(ci, i, n, ci.Y - sign * foot, gf, gate), gc);
                Use("gate");
                PerDie(WireGroup(t, "G2"), $"g{t}", at, gc, gd, padG, s.DieTop, ci.Y + sign * foot, s.DieTop, j => GateAt(gc, j));
                Use("");
            }
            else { Use("lead", s.Loop); PerDie(WireGroup(t, "G1"), $"g{t}", Net(gate, true), fc, sd, padG, s.DieTop, gf, pk.LeadTop, j => GateAt(fc, j), gate); Use(""); }
            if (!leaves)
            {
                // to the line between the dies, and from its far end onto the peaking die's drain pad: that pad is the node
                var line = s.Combiner!;
                string lineCell = $"{nm}_ipd_line";
                cells.Add(LineCell(lineCell, line, s.Layers));
                defs.Append(cells[^1].Cnl);
                double way = Math.Sign(Whole("peaking die").X - bar.X);
                body.AppendLine($"  {lineCell}:TI{T} li lo");
                place.Add(Pose($"TI{T}", Whole("main line").X, Whole("main line").Y, way > 0 ? 0 : 180));
                foreach (var (name, array, from, to, stand) in new[] { ("D1", "series", $"d{t}", "li", joint.In), ("D3", "onward", "lo", "dpeak", joint.Onward) })
                {
                    Use(array);
                    Array(WireGroup(t, name), from, to, stand.Length, sd, (i, n) => (stand[i].X0, stand[i].Y0, s.DieTop, stand[i].X1, stand[i].Y1, s.DieTop), stand.Length);
                }
            }
            else if (o.HasCmatch)
            {
                var cm = Bar("Cmatch");
                string cmCell = $"{nm}_cm_{t}";
                cells.Add(Cap(s.Layers, cmCell, cm, $"  C:C1 T 0 C=Cmatch", new() { ["Cmatch"] = N(o.Cmatch) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {cmCell}:CM{T} cm{t}");
                place.Add(Pose($"CM{T}", cm.X, cm.Y, 0));
                Use("series");
                PerDie(WireGroup(t, "D1"), $"d{t}", $"cm{t}", sc, sd, padD, s.DieTop, cm.Y - sign * cm.H / 5, s.DieTop, SeriesAt);
                // the T match's second wires leave the capacitor on its lead side, clear of the feet that arrive
                Array(WireGroup(t, "D3"), $"cm{t}", Net(drain, true), sc, sd, (i, n) => ToLead(cm, i, n, cm.Y + sign * cm.H / 5, df, drain), sc);
            }
            else { Use("series"); PerDie(WireGroup(t, "D1"), $"d{t}", Net(drain, true), sc, sd, padD, s.DieTop, df, pk.LeadTop, SeriesAt, drain); }
            Use("");

            if (o.HasShunt && aside != 0)
            {
                var cs = Bar("Cshunt");
                string csCell = $"{nm}_csh_{t}";
                cells.Add(Cap(s.Layers, csCell, cs, "  C:C1 T 0 C=Csh", new() { ["Csh"] = N(o.Cshunt) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {csCell}:CS{T} cs{t}");
                place.Add(Pose($"CS{T}", cs.X, cs.Y, 0));
                var feet = Sideways(bar, cs, s.Combiner is not null ? joint.Shunt : ShareBeside(sc, hc, aside, pk.Roles is not null, padW).Shunt, padW, sign, EndsKept(pk.Roles is not null, o.Decoupling.On, hc, cs.H));
                Use("shunt");
                Array(WireGroup(t, "D2"), $"d{t}", $"cs{t}", hc, hd, (i, n) => (feet[i].X0, padD - sign * SideFoot(pk.Roles is not null), s.DieTop, feet[i].X1, feet[i].Y1, s.DieTop), hc);
                Use("");
                if (o.Decoupling.On)
                {
                    // the decoupling part behind the capacitor, away from the lead; the bias lead's own wires leave the capacitor's outer half
                    // or before it, where the capacitor stands far enough back
                    double to = sign * cs.Y + cs.H / 2 + Gap + s.DecapSize <= sign * bar.Y + bar.H / 2 + 1e-9 ? sign : -sign, dy = cs.Y + to * (cs.H / 2 + Gap + s.DecapSize / 2);
                    string decCell = $"{nm}_dec_{t}";
                    cells.Add(Cap(s.Layers, decCell, new PartRect("decap", cs.X, dy, cs.W, s.DecapSize), "  R:RS T n1 R=max(Rdec,1e-6)\n  C:C1 n1 0 C=Cdec", new() { ["Rdec"] = N(o.Decoupling.TotalR), ["Cdec"] = N(o.Decoupling.C) }));
                    defs.Append(cells[^1].Cnl);
                    body.AppendLine($"  {decCell}:DC{T} dc{t}");
                    place.Add(Pose($"DC{T}", cs.X, dy, 0));
                    int nc = Math.Max(2, hc / 2);
                    double most = cs.W - 2 * (CapInset + FootIn);
                    Array(WireGroup(t, "B1"), $"cs{t}", $"dc{t}", nc, hd, (i, n) => { double x = cs.X + ((i + 0.5) / n - 0.5) * most; return (x, cs.Y + to * (cs.H / 2 - CapInset - 2 * FootIn), s.DieTop, x, dy - to * s.DecapSize / 4, s.DieTop); }, nc);
                    var from = to == sign ? new PartRect("decap", cs.X, dy, cs.W, s.DecapSize) : cs;
                    if (video is not null)
                    {
                        var ve = pk.InnerEnds[video];
                        Array(WireGroup(t, "B2"), to == sign ? $"dc{t}" : $"cs{t}", Net(video, true), 2, hd, (i, n) =>
                            (cs.X + aside * (cs.W / 2 - CapInset - FootIn - (1 - i) * Math.Max(cs.W / 6, ToolTip)), from.Y + sign * (from.H / 2 - CapInset - 2 * FootIn), s.DieTop, ve.X + (i - 0.5) * aside * 0.3e-3, LeadFoot(ve.Y, ve.H, pk.Roles is not null), pk.LeadTop), 2);
                    }
                }
            }
            else if (o.HasShunt)
            {
                // with a decoupling part beside it the capacitor runs on toward that part by a landing of its own, past the last
                // series wire, so the wires that join the two pass under none
                // toward the bias lead it feeds, so no wire passes over a die
                double outward = Math.Sign((video is null ? 0 : pk.InnerEnds[video].X) - (video is null ? 0 : Bar("Cshunt").X)), more = o.Decoupling.On ? Landing : 0;
                if (outward == 0) outward = Math.Sign(Bar("Cshunt").X) is 0 ? -1 : Math.Sign(Bar("Cshunt").X);
                var cs = Bar("Cshunt") with { X = Bar("Cshunt").X + outward * more / 2, W = Bar("Cshunt").W + more };
                string csCell = $"{nm}_csh_{t}";
                cells.Add(Cap(s.Layers, csCell, cs, "  C:C1 T 0 C=Csh", new() { ["Csh"] = N(o.Cshunt) }));
                defs.Append(cells[^1].Cnl);
                body.AppendLine($"  {csCell}:CS{T} cs{t}");
                place.Add(Pose($"CS{T}", cs.X, cs.Y, 0));
                Use("shunt");
                PerDie(WireGroup(t, "D2"), $"d{t}", $"cs{t}", hc, hd, padD, s.DieTop, cs.Y, s.DieTop, ShuntAt);
                Use("");

                if (o.Decoupling.On)
                {
                    // the decoupling part beside Cshunt, toward the bias lead: Cshunt's wires land on one bond pad and the bias lead's on a second,
                    // with a gap between, so a network can go across it. The bias lead's current passes from one to the other.
                    double dx = cs.X + outward * (cs.W / 2 + Gap + s.DecapSize / 2);
                    // clear of the drain lead's inner end, which runs on past the capacitor
                    double lead = de.Y - sign * (de.H / 2 + Gap + s.DecapSize / 2), dy = sign * Math.Min(sign * cs.Y, sign * lead);
                    var decRect = new PartRect("decap", dx, dy, s.DecapSize, s.DecapSize);
                    string decCell = $"{nm}_dec_{t}";
                    var decV = new Dictionary<string, string> { ["Rdec"] = N(o.Decoupling.TotalR), ["Cdec"] = N(o.Decoupling.C) };
                    double foot = video is null ? s.DecapSize / 4 : PadCentre(s.DecapSize);
                    if (video is null) cells.Add(Cap(s.Layers, decCell, decRect, "  R:RS T n1 R=max(Rdec,1e-6)\n  C:C1 n1 0 C=Cdec", decV));
                    else
                    {
                        decV["Rjoin"] = "0";
                        cells.Add(Two(s, decCell, ("C", "V"), decRect, alongX: true, outward, "  R:RS C n1 R=max(Rdec,1e-6)\n  C:C1 n1 0 C=Cdec\n  R:RJ C V R=max(Rjoin,1e-6)", "C RJ V", decV));
                    }
                    defs.Append(cells[^1].Cnl);
                    body.AppendLine(video is null ? $"  {decCell}:DC{T} dc{t}" : $"  {decCell}:DC{T} dc{t} dv{t}");
                    place.Add(Pose($"DC{T}", dx, dy, 0));
                    int nc = Math.Max(2, hc / 2);
                    // where both parts have metal at one height along the leads
                    double y0 = Math.Max(cs.Y - cs.H / 2, dy - s.DecapSize / 2) + CapInset + 0.05e-3, y1 = Math.Min(cs.Y + cs.H / 2, dy + s.DecapSize / 2) - CapInset - 0.05e-3;
                    double xs = cs.X + outward * (cs.W / 2 - Landing / 2);
                    Array(WireGroup(t, "B1"), $"cs{t}", $"dc{t}", nc, hd, (i, n) =>
                    {
                        double y = y0 + (i + 0.5) * (y1 - y0) / n;
                        return (xs, y, s.DieTop, dx - outward * foot, y, s.DieTop);
                    }, nc);
                    if (video is not null)
                    {
                        var ve = pk.InnerEnds[video];
                        double yv = Math.Clamp(dy, ve.Y - ve.H / 2 + 0.3e-3, ve.Y + ve.H / 2 - 0.3e-3);
                        Array(WireGroup(t, "B2"), $"dv{t}", Net(video, true), 2, hd, (i, n) =>
                            (dx + outward * foot, dy + (i - 0.5) * 0.3e-3, s.DieTop, ve.X, yv + (i - 0.5) * 0.3e-3, pk.LeadTop), 2);
                    }
                }
            }

            // the board: a line on each lead to the product's pins
            string OnBoard(string lead, string pin) => pk.Laminate ? $"  MLIN:TL{char.ToUpperInvariant(lead[0])}{T} {Net(lead, false)}o {pin} {Mm(s.LineWidth, s.LineLength)}" : $"  MLIN:TL{char.ToUpperInvariant(lead[0])}{T} {Net(lead, false)} {pin} {Line(lead)}";
            if (s.AtLeads)
            {
                body.AppendLine($"  R:RLG{T} {Net(gate, false)} IN_{T} R=1e-6");
                if (leaves) body.AppendLine($"  R:RLD{T} {Net(drain, false)} OUT_{T} R=1e-6");
            }
            else body.AppendLine(!pk.Laminate && s.GateWidth > 0 ? $"  MLIN:TLG{T} {Net(gate, false)} IN_{T} {Mm(s.GateWidth, s.LineLength + s.UnderLead)}" : OnBoard(gate, $"IN_{T}"));
            if (!s.AtLeads && leaves) body.AppendLine(k < s.DrainLines.Count ? $"  MLIN:TLD{T} {Net(drain, false)} OUT_{T} {Mm(s.DrainLines[k].Width, s.LineLength + s.UnderLead)}" : OnBoard(drain, $"OUT_{T}"));
            pins.AddRange(leaves ? [$"IN_{T}", $"OUT_{T}"] : [$"IN_{T}"]);
            // the line begins at the cut-out, under the lead, and not at the land's outer edge where Update Layout would join it
            // the same for a lead of several pads: Update Layout would start its line at one of them
            if (!s.AtLeads)
                foreach (var (part, lead) in new[] { ("G", gate), ("D", drain) }.Where(q => s.UnderLead > 0 || pk.PadsOf.ContainsKey(q.Item2)))
                    if ((leaves || part == "G") && pk.LandEnds.TryGetValue(lead, out var end) && (part == "G" ? s.GateWidth > 0 : k < s.DrainLines.Count))
                        place.Add(Pose($"TL{part}{T}", end.X, end.Y - Math.Sign(end.Y) * s.UnderLead, 90 * Math.Sign(end.Y)));
            if (pk.Laminate)
            {
                // on a laminate a landing under the wires' feet, as wide as they spread, and the line on from it, away from the die
                double wide = Bar("die").W - 2 * DieMargin + 2 * FootIn;
                body.AppendLine($"  MLIN:LDG{T} {Net(gate, false)} {Net(gate, false)}o {Mm(wide, ge.H)}");
                body.AppendLine($"  MLIN:LDD{T} {Net(drain, false)} {Net(drain, false)}o {Mm(wide, de.H)}");
                foreach (var (part, e, away) in new[] { ("G", ge, -sign), ("D", de, sign) })
                {
                    place.Add(Pose($"LD{part}{T}", e.X, e.Y - away * e.H / 2, 90 * away));
                    place.Add(Pose($"TL{part}{T}", e.X, e.Y + away * e.H / 2, 90 * away));
                }
            }
            if (video is not null && o.HasShunt && o.Decoupling.On)
            {
                body.AppendLine($"  MLIN:TLV{T} {Net(video, false)} VID_{T} {Line(video)}");
                pins.Add($"VID_{T}");
            }
        }

        // the package: outer pins, its pad on ground, the inner pins, the inner pad
        string outer = string.Join(" ", pk.Leads.Select(l => pk.Net(l, false))), inner = string.Join(" ", pk.Leads.Select(l => pk.Net(l, true)));
        if (!pk.Laminate) body.Insert(0, $"  Package:PKG1 {outer} 0 {inner} {pk.Net(pk.Pad, true)} Package={pk.Type}{(s.BiasLeads == "straight" ? " BiasLeads=Straight" : "")}\n");

        var design = new JsonObject
        {
            ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = true, ["OvermoldEr"] = pk.MouldEr,
            ["ReadoutFrequencyGHz"] = Math.Round(p.Centre / 1e9, 3), ["OperatingTempC"] = 125, ["Arrays"] = arrays,
        };
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(design.ToJsonString())).TrimEnd('=');
        body.AppendLine($"  wBond:W1 {string.Join(" ", pairs.Select(q => $"{q.A} {q.B}"))} Design={payload}{(pk.MouldK > 0 ? $" MouldK={N(pk.MouldK)}" : "")}{(ps.Models is null || probe ? "" : $" FixedTemp=no TempStart={N(s.PadTempC)} TempEnd={N(s.PadTempC)}")}");

        var cnl = new StringBuilder();
        cnl.Append(defs);
        pins.Sort((a, b) => Order(a).CompareTo(Order(b)));
        cnl.AppendLine($"define {prod} ({string.Join(" ", pins)})");
        cnl.AppendLine("  parameters F=" + N(p.Centre) + (ps.Models is null || probe ? "" : " Heat=1"));
        cnl.Append(body);
        cnl.AppendLine($"end {prod}");
        var derive = new JsonObject
        {
            ["place"] = new JsonArray([.. place.Select(x => (JsonNode)x)]), ["wiresIn"] = "PKG1", ["view3d"] = true, ["ports3d"] = Close(s) ? "sheet" : s.PortKind,
        };
        if (pk.Laminate) { derive.Remove("wiresIn"); derive.Remove("ports3d"); derive["frame"] = "layout"; }
        // gates at the south and drains at the north, as a package with named leads stands; one a board is drawn round stands gates left, as it is
        if (pk.Roles is not null && pk.LandEnds.Count == 0) derive["turn"] = new JsonObject { ["PKG1"] = 90 };
        // where the board around it (OnBoard) takes it to stand: its gate lines start at x = 0
        if (!pk.Laminate && pk.LandEnds.Count > 0)
            derive["at"] = new JsonObject { ["PKG1"] = string.Create(CultureInfo.InvariantCulture, $"{Middle(pk, s.LineLength) * 1e3:0.####}mm,0mm") };
        // one path's lines are joined to their leads by a piece of the lands' own copper: a lead may have several pads, and a line that starts under its lead ends on no land
        string? drawn = s.Artwork;
        if (ways.Count == 1 && !pk.Laminate && !s.AtLeads && pk.LandEnds.Count > 0)
        {
            double left = pk.LandEnds.Values.Min(l => l.Y), deep = Math.Max(s.UnderLead, 0.1e-3);
            var joins = pk.LandEnds.Where(e => e.Key[0] is 'G' or 'D').Select(e =>
            {
                double end = e.Value.Y - left + s.LineLength, half = pk.PadsOf.TryGetValue(e.Key, out var pads) ? (pads[^1].X - pads[0].X) / 2 : 0.05e-3;
                return e.Key[0] == 'G' ? (end, -e.Value.X - half, end + deep, -e.Value.X + half) : (end - deep, -e.Value.X - half, end, -e.Value.X + half);
            });
            var art = JsonNode.Parse(drawn ?? """{"FormatVersion":1,"DbuPerMicron":1000,"DisplayUnit":"Mm","SnapDbu":10000,"AngleMode":"AnyAngle","Instances":[],"Shapes":[]}""")!;
            foreach (var shape in PaBoard.Copper(joins)) art["Shapes"]!.AsArray().Add(shape);
            drawn = art.ToJsonString();
        }
        if (!pk.Laminate && drawn is not null) derive["artwork"] = true;
        // its fed edges and its flange keep the walls the view gives them
        if (s.Em is not null && !pk.Laminate && s.PortKind is "sheet" or "wave" or "wall")
            derive["em"] = Leadless(s) && s.PortKind != "wall" ? EmBlocks.Edges(EmBlocks.Setup(s.Em!, p.Centre, [], "XMin", "XMax", "YMin", "YMax", "ZMax"), s.Em!)
                // a flanged package's many wires hold its mesh fine already, and board edges as fine double it, past 16 GB
                : s.PortKind == "sheet" ? EmBlocks.Twice(EmBlocks.Setup(s.Em!, p.Centre, [], "XMin", "XMax", "YMin", "YMax", "ZMax")) : EmBlocks.Setup(s.Em!, p.Centre, [], "YMin", "YMax", "ZMax");
        if (s.Shield is { } cover && derive["em"] is JsonObject over) Shield.OverPackage(over, cover, s.Body.Tall);
        if (probe) return (cells, cnl.ToString(), pins);
        IEnumerable<string> PartsOf(string t) => place.Select(x => x[..x.IndexOf('=')]).Where(x => x.StartsWith("X" + t, StringComparison.Ordinal) || x.Length == 3 && x[2..] == t);
        cells.Add(new PlacedCell(prod, "product", cnl.ToString(), new Dictionary<string, string>())
        {
            Derive = derive.ToJsonString(),
            Files = drawn is { } copper ? new Dictionary<string, string> { [prod + ".clay"] = copper } : new Dictionary<string, string>(),
            // the board on top, gates left and drains right of the package; under it the wires with the parts they join by name
            Arrange = ways.Count == 1
                ? Sheets.Of([.. pins.Contains("VID_F") ? new[] { "VID_F TLVF" } : [], pk.Laminate ? "IN_F TLGF LDGF . LDDF TLDF OUT_F" : "IN_F TLGF PKG1 TLDF OUT_F", "W1 " + string.Join(" ", PartsOf("F"))],
                    ("IN_F", "OUT_F", string.Join(" ", pins.Where(p => p.StartsWith("VID"))), ""),
                    string.Join(" ", pairs.SelectMany(q => new[] { q.A, q.B }).Concat(pk.Laminate ? [] : pk.Leads.Prepend(pk.Pad).Select(l => pk.Net(l, true))).Distinct()))
                : Sheets.Of([.. pins.Contains("VID_M") ? new[] { "VID_M TLVM" } : [], .. pk.Laminate ? new[] { "IN_M TLGM LDGM . LDDM TLDM OUT_M", "IN_P TLGP LDGP . LDDP TLDP OUT_P" } : s.Combiner is not null ? ["IN_M TLGM PKG1 . .", "IN_P TLGP . TLDP OUT_P"] : ["IN_M TLGM PKG1 TLDM OUT_M", "IN_P TLGP . TLDP OUT_P"],
                .. pins.Contains("VID_P") ? new[] { "VID_P TLVP" } : [],
                "W1 " + string.Join(" ", PartsOf("M")), ". " + string.Join(" ", PartsOf("P"))],
                (string.Join(" ", pins.Where(p => p.StartsWith("IN"))), string.Join(" ", pins.Where(p => p.StartsWith("OUT"))), string.Join(" ", pins.Where(p => p.StartsWith("VID"))), ""),
                string.Join(" ", pairs.SelectMany(q => new[] { q.A, q.B }).Concat(pk.Laminate ? [] : pk.Leads.Prepend(pk.Pad).Select(l => pk.Net(l, true))).Distinct())),
        });
        cells.AddRange(Wired(ps, prod, cnl.ToString(), pins, pk.Laminate ? s.ChipSize : null, s, [.. Enumerable.Range(0, ways.Count).Select(k => k < s.DrainLines.Count ? s.DrainLines[k].Degrees : 0)]));
        return (cells, cnl.ToString(), pins);

        static int Order(string pin) => pin.StartsWith("IN") ? 0 : pin.StartsWith("OUT") ? 1 : pin.StartsWith("VID") ? 2 : 3;
    }

    /// <summary>Where a leadless package's middle stands in the product's layout, m: its gate lines start at x = 0.</summary>
    public static double Middle(PackageFrame frame, double line) => line - frame.LandEnds.Values.Min(l => l.Y);

    /// <summary>A leadless package's lines are too near each other for wave ports, whose fields run into one another's.</summary>
    private static bool Close(PackagedSpec s) => s.PortKind == "wave" && Leadless(s);
    private static bool Leadless(PackagedSpec s) => s.Package.LandEnds.Count > 0 && s.Package.Roles is not null;

    /// <summary>The packaged product inside the amplifier (DOH-12c): each input block and bias block to the product's gate
    /// pin, the rest of each output path (its lines) from the product's drain pin to the combiner, the drain supply through a
    /// choke onto the video lead (onto the drain pin when the path has none), and the drive-up bench around it. The
    /// unpackaged amplifier stays as it is beside it.</summary>
    private static IEnumerable<PlacedCell> Wired(PlaceSpec ps, string prod, string prodCnl, List<string> pins, string? chip, PackagedSpec packaged, double[] onProduct)
    {
        string nm = ps.Name, amp = prod + "amp";
        // the input the product was matched for, in cells of its own beside the bare amplifier's
        bool own = ps.Packaged is not null;
        if (own) ps = ps with { Problem = ps.Packaged! with { Network = ps.Problem.Network }, Splitter = ps.PackagedSplitter };
        string inOf = own ? $"{prod}in" : $"{nm}_in", splitOf = own ? $"{prod}split" : $"{nm}_split";
        // a drain with no bias lead is supplied on the board, and what that line shows it is part of the design
        BiasFeed? Feed(OutputPath? path, string pin) => pins.Contains(pin) || path is not { Bias: { On: true, Lines: > 0 } f } ? null : f;
        var ways = PaPath.Of(ps.Problem.Devices.Count);
        bool alone = ways.Count == 1;
        var lines = ways.Select(q => Placement.LinesBlock(ps, q.Index, $"{nm}_lines_{q.Tag}", onProduct[q.Index], Feed(ps.Output?.Paths[q.Index], "VID_" + q.Upper))).ToArray();
        if (packaged.Combiner is not null) lines = [Placement.CommonBlock(ps, $"{nm}_lines_peak", onProduct[1])];     // the board's lines after the one lead
        foreach (var l in lines) yield return l;
        var blocks = Placement.Cells(ps with { Goals = null }).Where(c => c.Role == "block" && !c.Name.StartsWith($"{nm}_dev_", StringComparison.Ordinal)
            && !c.Name.StartsWith($"{nm}_out_", StringComparison.Ordinal)).ToList();
        var b = new StringBuilder();
        foreach (var c in blocks)
        {
            string name = !own ? c.Name : c.Name.StartsWith($"{nm}_in_", StringComparison.Ordinal) ? inOf + c.Name[$"{nm}_in".Length..] : c.Name == $"{nm}_split" ? splitOf : c.Name;
            var mine = name == c.Name ? c : c with { Name = name, Cnl = c.Cnl.Replace($"define {c.Name} ", $"define {name} ").Replace($"end {c.Name}\n", $"end {name}\n") };
            // the product's own input match and splitter in chip parts: the inductors, capacitors and resistors get a land pattern, and the cell a layout
            if (chip is not null && name != c.Name)
                mine = mine with
                {
                    Role = "chips", Derive = new JsonObject { ["frame"] = "layout", ["place"] = ChipPoses(mine.Cnl, chip) }.ToJsonString(),
                    Cnl = System.Text.RegularExpressions.Regex.Replace(mine.Cnl, @"^(  [LCR]:\S+ [^\r\n]*?)(\r?)$", $"$1 Footprint=smt:{chip}@N$2", System.Text.RegularExpressions.RegexOptions.Multiline),
                };
            b.Append(mine.Cnl);
            if (name != c.Name) yield return mine;
        }
        foreach (var l in lines) b.Append(l.Cnl);
        b.Append(prodCnl);
        bool split = ps.Splitter is not null;
        string Rf(PaPath q) => split ? "sp" + q.Tag : alone ? "RF" : "RF" + q.Tag.ToUpperInvariant();
        string inputs = split || alone ? "RF" : "RFMAIN RFPEAK", gateBias = string.Join(" ", ways.Select(q => "VG" + q.Tag.ToUpperInvariant()));
        bool two = Placement.TwoRails(ps.Problem);
        b.AppendLine($"define {amp} ({inputs} OUT VDD {(two ? "VDDP " : "")}{gateBias})");
        b.AppendLine("  parameters F=" + N(ps.Problem.Centre) + (ps.Models is null ? "" : " Heat=1"));
        var nets = new List<string>();
        foreach (string pin in pins)
        {
            string t = ways.First(q => pin.EndsWith("_" + q.Upper, StringComparison.Ordinal)).Tag;
            nets.Add(pin.StartsWith("IN", StringComparison.Ordinal) ? "g" + t : pin.StartsWith("OUT", StringComparison.Ordinal) ? "d" + t : "v" + t);
        }
        for (int k = 0; k < ways.Count; k++)
        {
            string t = ways[k].Tag, T = t.ToUpperInvariant();
            b.AppendLine($"  {inOf}_{t}:XI{T} {Rf(ways[k])} a{t}");
            b.AppendLine($"  {nm}_bias:XB{T} a{t} g{t} VG{T}");
            // the drain supply, not on the product's board: a choke onto the video lead, or onto the drain pin
            if (!nets.Contains("d" + t)) continue;       // supplied through the other device
            string feed = nets.Contains("v" + t) ? "v" + t : "d" + t;
            b.AppendLine($"  L:LCH{T} {(two && k > 0 ? "VDDP" : "VDD")} c{t} L=1e-5");
            b.AppendLine($"  R:RCH{T} c{t} {feed} R=1e-3");
            b.AppendLine($"  {nm}_lines_{t}:XL{T} d{t} {(alone ? "OUT" : two && k > 0 ? "np" : "node")}");
            if (two && k > 0) b.AppendLine(Placement.RailBlock(ps.Problem, "np", "node"));
        }
        b.AppendLine($"  {prod}:XP {string.Join(" ", nets)} F=F{(ps.Models is null ? "" : " Heat=Heat")}");
        if (!alone) b.AppendLine(packaged.Combiner is not null ? "  R:XC node OUT R=1e-6" : $"  {nm}_comb:XC node OUT");
        if (split) b.AppendLine($"  {splitOf}:XS RF spmain sppeak");
        b.AppendLine($"end {amp}");
        // main over peaking, each supply's choke above the product
        string sheet = alone ? Sheets.Of(["RF XIFINAL XBFINAL XP XLFINAL OUT"], ("RF", "OUT", "VDD", "VGFINAL")) : Sheets.Of([$"{(split ? "RF XS" : "RFMAIN .")} XIMAIN XBMAIN XP {(packaged.Combiner is null ? "XLMAIN" : ".")} {(two ? ". " : "")}XC OUT", $"{(split ? ". ." : "RFPEAK .")} XIPEAK XBPEAK . XLPEAK{(two ? " CDCP" : "")}"],
            (split ? "RF" : "RFMAIN RFPEAK", "OUT", two ? "VDD VDDP" : "VDD", "VGMAIN VGPEAK"));
        yield return new PlacedCell(amp, "amplifier", b.ToString(), new Dictionary<string, string>()) { Arrange = sheet };
        yield return Placement.DriveUpAround(ps with { Drives = Placement.BenchDrives }, amp, b.ToString(), $"{prod}_driveup")!;
        if (packaged.Board is { } board)
            foreach (var c in OnBoard(ps, packaged, board, prod, prodCnl, pins)) yield return c;
        // what DPD makes of the packaged amplifier: with the models in it, the answer the design is for
        if (ps.Models is not null && ps.Dpd is not null && Placement.DriveUpAround(ps, amp, b.ToString(), $"{prod}_dpd", "dpd") is { } dpd) yield return dpd;
    }

    /// <summary>One device of the product alone (its models in it), S-parameters at the package's leads: port 1 its gate lead, port 2 its drain
    /// lead, each supply through a choke, the other device pinched off with 50 Ω on both its leads.</summary>
    public static string DeviceBench(PackagedSpec s, int k, double vgs, double f0, double f1, int points, bool bias = false)
    {
        s = s with { AtLeads = true, Board = null, Em = null };     // the board is no part of it
        var (_, cnl, pins) = Build(s, probe: false);
        var devs = s.Place.Problem.Devices;
        var b = new StringBuilder($"; {Product(s)}: the {PaPath.Of(devs.Count)[k].Id} device at the package's leads\n");
        b.Append(cnl);
        b.AppendLine($"temp={N(s.Place.DieTempC)}");
        b.AppendLine($"{Product(s)}:XP {string.Join(" ", pins.Select(x => x.ToLowerInvariant()))} F={N(s.Place.Problem.Centre)} Heat=0");
        for (int j = 0; j < devs.Count; j++)
        {
            string t = PaPath.Of(devs.Count)[j].Letter, T = t.ToUpperInvariant();
            b.AppendLine($"Vdc:VG{T} vg{t} 0 Vdc={N(j == k ? vgs : -10)}");
            b.AppendLine($"L:LG{T} vg{t} in_{t} L=1e-5");
            b.AppendLine($"Vdc:VD{T} {(bias && j == (s.Combiner is null ? k : 1) ? "sup" : $"vd{t}")} 0 Vdc={N(devs[j].Vdd)}");
            if (bias && j == (s.Combiner is null ? k : 1)) b.AppendLine($"IProbe:IDQ sup vd{t}");
            // joined in the package, both devices have the one drain lead and the one supply
            string lead = pins.Contains($"OUT_{T}") ? t : "p";
            if (lead == t) b.AppendLine($"L:LD{T} vd{t} {(pins.Contains($"VID_{T}") ? $"vid_{t}" : $"out_{t}")} L=1e-5");
            b.AppendLine($"C:CI{T} in_{t} a{t} C=1e-6");
            if (lead != t && j != k) { b.AppendLine($"R:RI{T} a{t} 0 R=50"); continue; }
            if (lead == t && s.Combiner is not null && j != k) { b.AppendLine($"R:RI{T} a{t} 0 R=50"); continue; }
            b.AppendLine($"C:CO{T} out_{lead} b{t} C=1e-6");
            b.AppendLine(j == k ? $"Port:P1 a{t} 0 Num=1 Z=50 Ohm" : $"R:RI{T} a{t} 0 R=50");
            b.AppendLine(j == k ? $"Port:P2 b{t} 0 Num=2 Z=50 Ohm" : $"R:RO{T} b{t} 0 R=50");
        }
        b.AppendLine(bias ? "analysis DC1 type=dc\nmeasure Idq = DC1.I(\"IDQ\")" : $"analysis SP1 type=sparam start={N(f0)} stop={N(f1)} npts={points}");
        return s.Place.Warm(b.ToString());
    }

    /// <summary>The packaged amplifier's output with a source on each gate lead's line, HB over frequency, the peaking gate bias, the peaking lag
    /// (degrees at the centre) and drive: what the input is tuned on. Each source is a resistance and a reactance (Ω at the centre) with its EMF at full drive.</summary>
    public static string TuneBench(PackagedSpec s, IReadOnlyList<(double R, double X, double Emf)> source, IReadOnlyList<double> fs,
        IReadOnlyList<double> biases, IReadOnlyList<double> lags, IReadOnlyList<double> drives)
    {
        var (cells, _, pins) = Build(s, probe: false);
        var ps = s.Place;
        if (Placement.TwoRails(ps.Problem)) throw new ArgumentException("Tuning on the model takes one supply for both devices.");
        string nm = ps.Name, prod = Product(s);
        double w0 = 2 * Math.PI * ps.Problem.Centre;
        var b = new StringBuilder($"; {prod}: the packaged amplifier, a source on each gate\n");
        b.Append(cells.First(c => c.Role == "amplifier").Cnl);
        b.AppendLine($"RFfreq={N(fs[0])}\nlag={N(lags[0])}\nVgP={N(biases[0])}\nvn=1\ntemp={N(ps.DieTempC)}");
        b.AppendLine($"Vdc:VD sup 0 Vdc={N(ps.Problem.Devices[0].Vdd)}\nIProbe:IDD sup vdd");
        var ways = PaPath.Of(ps.Problem.Devices.Count);
        bool alone = ways.Count == 1;      // its own gate bias is the one the sweep moves
        for (int k = 0; k < ways.Count; k++)
        {
            string t = ways[k].Letter, T = ways[k].Upper, tag = ways[k].Tag;
            var q = source[k];
            b.AppendLine($"V_1Tone:S{T} s{t} 0 Freq=RFfreq V={N(q.Emf)}*vn Phase={(k == 0 ? "0" : $"-lag*RFfreq/{N(ps.Problem.Centre)}")} deg Vdc=0");
            b.AppendLine($"R:RS{T} s{t} q{t} R={N(q.R)}");
            b.AppendLine(q.X >= 0 ? $"L:XS{T} q{t} r{t} L={N(Math.Max(q.X, 1e-6) / w0)}" : $"C:XS{T} q{t} r{t} C={N(-1 / (w0 * q.X))}");
            b.AppendLine($"IProbe:IG{T} r{t} a{t}");
            b.AppendLine($"Vdc:VG{T} vg{t} 0 Vdc={(k == 0 && !alone ? N(ps.Models![0].Vgs) : "VgP")}");
            b.AppendLine($"{nm}_bias:XB{T} a{t} in_{t} vg{t}");
            if (!pins.Contains($"OUT_{T}")) continue;
            b.AppendLine($"L:LCH{T} vdd {(pins.Contains($"VID_{T}") ? $"vid_{t}" : $"out_{t}")} L=1e-5");
            b.AppendLine($"{nm}_lines_{tag}:XL{T} out_{t} {(alone ? "out" : "node")}");
        }
        b.AppendLine($"{prod}:XP {string.Join(" ", pins.Select(x => x.ToLowerInvariant()))} F=RFfreq Heat=0");
        b.AppendLine($"{(alone ? "; one path" : s.Combiner is not null ? "R:XC node out R=1e-6" : $"{nm}_comb:XC node out")}\nIProbe:IOUT out o2\nR:RL o2 0 R={N(((StarNetwork)ps.Problem.Network).Termination.R)}");
        b.AppendLine("analysis HB1 type=hb Tone=RFfreq MaxHarm=4 FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary MaxIter=40");
        // a list with other steps in it is written as it is: from its ends alone the results stood under the wrong values
        bool Even(IReadOnlyList<double> v) => Enumerable.Range(1, Math.Max(0, v.Count - 1)).All(i => Math.Abs(v[i] - v[i - 1] - (v[^1] - v[0]) / (v.Count - 1)) < 1e-6 * Math.Abs(v[^1] - v[0]));
        string Sweep(string name, string var, IReadOnlyList<double> v, string inner) => !Even(v) ? $"analysis {name} type=parametric_sweep Var={var} Values=\"{string.Join(",", v.Select(x => N(x)))}\" Inner={inner}" :
            $"analysis {name} type=parametric_sweep Var={var} Start={N(v[0])} Stop={N(v[^1])} Step={N(v.Count > 1 ? (v[^1] - v[0]) / (v.Count - 1) : 1)} Inner={inner}";
        b.AppendLine(Sweep("SWD", "vn", drives, "HB1"));
        b.AppendLine(Sweep("SWL", "lag", lags, "SWD"));
        b.AppendLine(Sweep("SWB", "VgP", biases, "SWL"));
        b.AppendLine(Sweep("SWF", "RFfreq", fs, "SWB"));
        b.AppendLine("measure Pout_W = real(0.5*HB1.V(\"out\",1)*conj(HB1.I(\"IOUT\",1)))");
        b.AppendLine($"measure Pdc_W = {N(ps.Problem.Devices[0].Vdd)}*real(HB1.I(\"IDD\",0))");
        foreach (string t in ways.Select(q => q.Letter))
        {
            string z = $"(HB1.V(\"a{t}\",1)/HB1.I(\"IG{t.ToUpperInvariant()}\",1))";
            b.AppendLine($"measure Zr_{t} = real({z})\nmeasure Zi_{t} = imag({z})");
        }
        b.AppendLine($"measure Ph_deg = phase(HB1.V(\"out\",1)/HB1.V(\"s{ways[0].Letter}\",1))");
        return ps.Warm(b.ToString());
    }

    /// <summary>
    /// What stands round the product, simulated without it: the design's ideal lines, matches and splitter, or (<paramref name="board"/>) the microstrip
    /// board. Ports: 1 the input, 2 the output, then the gates' leads and the drains' (3 and 4, 5 and 6, or 3 and 4 with one path), all at the product's edge. <c>analysis SP1</c>.
    /// </summary>
    public static string? BoardBench(PackagedSpec s, bool board, double f0, double f1, int points)
    {
        var cells = Cells(s);
        string product = cells.First(c => c.Role == "product").Name, name = board ? $"{s.Place.Name}_board" : product + "amp";
        if (cells.FirstOrDefault(c => c.Name == name) is not { } cell) return null;
        var lines = cell.Cnl.Split('\n').ToList();
        int at = lines.FindLastIndex(l => l.StartsWith($"  {product}:XP ", StringComparison.Ordinal)), head = lines.FindLastIndex(l => l.StartsWith($"define {name} (", StringComparison.Ordinal));
        if (at < 0 || head < 0) return null;
        // the product's pins become the cell's, in its order: gates, drains, bias leads
        bool one = s.Combiner is not null;       // one output lead: the port of the main's stands by itself
        string[] ways = [.. PaPath.Of(s.Place.Problem.Devices.Count).Select(q => q.Letter)];
        string[] nets = lines[at].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..(one ? 4 : 1 + 2 * ways.Length)];
        lines.RemoveAt(at);
        lines[head] = lines[head].TrimEnd().TrimEnd(')') + " " + string.Join(" ", nets) + ")";
        var b = new StringBuilder(string.Join("\n", lines));
        int own = lines[head][lines[head].IndexOf('(')..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - nets.Length - 2;
        b.AppendLine($"{name}:X1 rf out {string.Join(" ", Enumerable.Repeat("0", own))} {string.Join(" ", ways.Select(t => "g" + t))} {(one ? "dp" : string.Join(" ", ways.Select(t => "d" + t)))}");
        if (one) b.AppendLine("R:RDM dm 0 R=10");
        foreach (var (i, (net, z)) in new[] { ("rf", 50), ("out", 50) }.Concat(ways.Select(t => ("g" + t, 50))).Concat(ways.Select(t => ("d" + t, 10))).Index().Select(q => (q.Index + 1, q.Item))) b.AppendLine($"Port:P{i} {net} 0 Num={i} Z={z} Ohm");
        b.AppendLine($"analysis SP1 type=sparam start={N(f0)} stop={N(f1)} npts={points}");
        return b.ToString();
    }

    /// <summary>The amplifier on its board (<see cref="PaBoard"/>), with its supplies and the drive-up bench around it.</summary>
    private static IEnumerable<PlacedCell> OnBoard(PlaceSpec ps, PackagedSpec s, BoardSpec board, string prod, string prodCnl, List<string> pins)
    {
        var paths = PaPath.Of(ps.Problem.Devices.Count);
        var split = ps.Splitter;
        if (paths.Count > 1 && split is null || split?.Kind == SplitterKind.Coupler || Placement.TwoRails(ps.Problem)) yield break;
        double centre = split?.Centre ?? board.Centre;
        string name = $"{ps.Name}_board", amp = name + "amp";
        var frame = s.Package;
        // the product's pins on its layout: gates on its left edge, drains and bias leads on its right
        if (frame.LandEnds.Count == 0) yield break;
        double left = frame.LandEnds.Values.Min(l => l.Y);
        (double, double) Pin(string pin)
        {
            var (x, y) = frame.LandEnds[Nearest(frame, pin[0] == 'I' ? 'G' : pin[0] == 'O' ? 'D' : 'V', pin.EndsWith("_M", StringComparison.Ordinal) ? -1 : 1)!];
            return (pin[0] == 'I' ? 0 : y - left + 2 * s.LineLength, -x);
        }
        var notes = new List<string>();
        var cell = PaBoard.Cell(name, prod, prodCnl, pins, Pin, board, split, ps.Models is not null, notes);
        cell = cell with { Notes = notes, Derive = s.Em is { } em ? PaBoard.In3D(cell.Derive!, em, centre, EmBlocks.Chips(cell.Cnl, name)) : cell.Derive };
        // along the board the package reaches as far from its lands either way
        if (s.Shield is { } shield) { double mid = s.LineLength - left; cell = Shield.On(cell, shield, new(mid - s.Body.Y / 2, -s.Body.X / 2, mid + s.Body.Y / 2, s.Body.X / 2), s.Body.Tall); }
        yield return cell;
        if (s.Em is { } parts)
        {
            var sides = EmBlocks.Sides(ps.Name, cell, prod, s.LineLength + s.UnderLead, parts, centre);
            foreach (var side in s.Shield is null ? sides : [.. sides, Shield.Boards(ps.Name, sides, cell)]) yield return side;
        }
        // the supplies, which are not on the board: a lead to each drain connection, a choke to each gate's
        var b = new StringBuilder(cell.Cnl);
        b.AppendLine($"define {amp} (RF OUT VDD {string.Join(" ", paths.Select(q => $"VG{q.Tag.ToUpperInvariant()}"))})");
        b.AppendLine("  parameters F=" + N(ps.Problem.Centre) + (ps.Models is null ? "" : " Heat=1"));
        var vd = paths.Select(q => q.Upper).Where((t, k) => pins.Contains("VID_" + t) || k < board.DrainFeeds.Count && pins.Contains("OUT_" + t))
            .SelectMany(t => paths.Count == 1 && board.DrainFeeds.Count > 1 && !pins.Contains("VID_" + t) ? new[] { t, t + "2" } : [t]).Select(t => "vd" + t.ToLowerInvariant()).ToList();
        b.AppendLine($"  {name}:XB RF OUT {string.Join(" ", vd)} {string.Join(" ", paths.Select(q => "vg" + q.Letter))} F=F{(ps.Models is null ? "" : " Heat=Heat")}");
        // a lead with its loss, not a choke: 10 uH and the board's 10 uF swing at 16 kHz, and a modulated run then keeps the drain current it started with
        foreach (string v in vd) b.AppendLine($"  L:LD{v[^1..].ToUpperInvariant()} VDD {v}l L=3e-9\n  R:RD{v[^1..].ToUpperInvariant()} {v}l {v} R=0.005");
        foreach (var q in paths) b.AppendLine($"  L:LG{q.Upper} VG{q.Tag.ToUpperInvariant()} vg{q.Letter} L=1e-5");
        b.AppendLine($"end {amp}");
        yield return new PlacedCell(amp, "amplifier", b.ToString(), new Dictionary<string, string>());
        yield return Placement.DriveUpAround(ps with { Drives = Placement.BenchDrives }, amp, b.ToString(), $"{name}_driveup")!;
        if (ps.Models is not null && ps.Dpd is not null && Placement.DriveUpAround(ps, amp, b.ToString(), $"{name}_dpd", "dpd") is { } dpd) yield return dpd;
    }

    /// <summary>Where a lumped splitter's chips go: the signal from left to right, the main path above the peaking one, each shunt part standing outward
    /// from its path and the isolation resistor between the two. Any other cell's are left to Update Layout.</summary>
    private static JsonArray ChipPoses(string cnl, string chip)
    {
        double step = chip switch { "008004" => 0.6e-3, "01005" => 0.8e-3, "0201" => 1.1e-3, _ => 1.7e-3 };
        (string Names, double X, double Y, double Turn)[] at =
        [
            ("Cin", 0, 1.35, 90), ("La", 1, 1, 0), ("Lb", 1, -1, 0), ("Rw", 2, 0, 270), ("Cwm Lwm", 2, 1.7, 90), ("Cwp Lwp", 2, -1.7, 270),
            ("Lm Cm", 3, 1, 0), ("Lp Cp", 3, -1, 0), ("Cgm Lgm", 4, 1.7, 90), ("Cgp Lgp", 4, -1.7, 270),
        ];
        return !cnl.Contains(":Rw w1 w2 ", StringComparison.Ordinal) ? [] : new JsonArray([.. at
            .Select(a => (Name: a.Names.Split(' ').FirstOrDefault(n => cnl.Contains($":{n} ", StringComparison.Ordinal)), a.X, a.Y, a.Turn)).Where(a => a.Name is not null)
            .Select(a => (JsonNode)Pose(a.Name!, a.X * step, a.Y * step, a.Turn))]);
    }

    private static (int Count, double Diameter) Wire(PackagedSpec s, string array) =>
        s.Wires.TryGetValue(array, out var w) && w.Count > 0 ? w : (8, 2 * 25.4e-6);

    /// <summary>The lead named <paramref name="kind"/>… whose inner end is nearest <paramref name="x"/>.</summary>
    private static string? Nearest(PackageFrame pk, char kind, double x) =>
        pk.InnerEnds.Where(e => e.Key.Length > 0 && char.ToUpperInvariant(e.Key[0]) == kind)
                    .OrderBy(e => Math.Abs(e.Value.X - x)).Select(e => e.Key).FirstOrDefault();

    private static string Pose(string part, double x, double y, double rot) =>
        string.Create(CultureInfo.InvariantCulture, $"{part}={x * 1e3:0.####}mm,{y * 1e3:0.####}mm,{rot:0}");

    /// <summary>A capacitor die: a one-pin block (T, to its grounded back) and its layout, one pad over the whole top.</summary>
    internal static PlacedCell Cap(DieLayers layers, string name, PartRect r, string body, Dictionary<string, string> v)
    {
        var b = Placement.Block(name, "T", v);
        b.AppendLine(body);
        long hw = Nm(r.W / 2), hh = Nm(r.H / 2), inset = Nm(CapInset);
        string clay = Clay(layers, hw, hh, [("T", 0, 0, -hw + inset, -hh + inset, hw - inset, hh - inset, 90)]);
        return Placement.End(b, name, "part", v) with { Arrange = Sheets.Of([], ("", "", "T", "")), Files = new Dictionary<string, string> { [name + ".clay"] = clay } };
    }

    /// <summary>How far each side of the middle of an input capacitor with one pad its two rows of feet stand, m: 0.2 mm, so the bonding tool has room for
    /// the second row beside the first, or as far as a shorter capacitor's pad allows.</summary>
    public static double InFoot(double length) => Math.Clamp(length / 2 - CapInset - 2 * FootIn, length / 5, Math.Max(length / 5, 0.2e-3));

    /// <summary>How far each bond pad of a two-pad part <paramref name="length"/> long has its centre from the part's, m.</summary>
    public static double PadCentre(double length) => (length / 2 - CapInset + Gap / 2) / 2;

    /// <summary>A die with a bond pad at each end and a gap between: its first pin toward −x (−y), its second toward +x (+y), or the other way
    /// round where <paramref name="way"/> is negative.</summary>
    private static PlacedCell Two(PackagedSpec s, string name, (string First, string Second) pin, PartRect r, bool alongX, double way, string body, string row, Dictionary<string, string> v)
    {
        var b = Placement.Block(name, $"{pin.First} {pin.Second}", v);
        b.AppendLine(body);
        long hw = Nm(r.W / 2), hh = Nm(r.H / 2), inset = Nm(CapInset), gap = Nm(Gap / 2);
        (string, long, long, long, long, long, long, int) Pad(string n, int side) => alongX
            ? (n, side * Nm(PadCentre(r.W)), 0, side < 0 ? -hw + inset : gap, -hh + inset, side < 0 ? -gap : hw - inset, hh - inset, side < 0 ? 180 : 0)
            : (n, 0, side * Nm(PadCentre(r.H)), -hw + inset, side < 0 ? -hh + inset : gap, hw - inset, side < 0 ? -gap : hh - inset, side < 0 ? 270 : 90);
        int first = way < 0 ? 1 : -1;
        return Placement.End(b, name, "part", v) with { Arrange = Sheets.Of([row]), Files = new Dictionary<string, string> { [name + ".clay"] = Clay(s.Layers, hw, hh, [Pad(pin.First, first), Pad(pin.Second, -first)]) } };
    }

    /// <summary>A die's layout, centred: gate pad along its −y edge, drain pad along its +y edge, back metal under all. How far a real die runs
    /// past its pads is not known, so its edge is drawn <see cref="DieMargin"/> outside them.</summary>
    internal static string DieClay(DieLayers layers, double w, double h)
    {
        long hw = Nm(w / 2), hh = Nm(h / 2), depth = Nm(PadDepth), edge = Nm(DieMargin);
        return Clay(layers, hw, hh,
        [
            ("G", 0, -hh + edge + depth / 2, -hw + edge, -hh + edge, hw - edge, -hh + edge + depth, 270),
            ("D", 0, hh - edge - depth / 2, -hw + edge, hh - edge - depth, hw - edge, hh - edge, 90),
        ]);
    }

    /// <summary>A line on a die of its own between two bond pads, its first pin A toward −x.</summary>
    internal static PlacedCell LineCell(string name, PackageCombiner c, DieLayers layers)
    {
        static string Mm(double m) => PaBoard.Mm(m);
        var v = new Dictionary<string, string> { ["Wl"] = Mm(c.Width), ["Ll"] = Mm(c.Length) };
        var b = Placement.Block(name, "A B", v);
        string on = $"H={N(PackageCombiner.Thickness)} T={N(PackageCombiner.Metal)} Er={N(PackageCombiner.Er)} Sigma={N(PackageCombiner.Sigma)} TanD={N(PackageCombiner.TanD)}";
        b.AppendLine($"  MLIN:TA A n1 W={Mm(c.PadHeight)} L={Mm(PackageCombiner.Pad)} {on}");
        b.AppendLine($"  MLIN:TL n1 n2 W=Wl L=Ll {on}");
        b.AppendLine($"  MLIN:TB n2 B W={Mm(c.PadHeight)} L={Mm(PackageCombiner.Pad)} {on}");
        long hw = Nm(c.DieWidth / 2), hh = Nm(c.DieHeight / 2), edge = Nm(PackageCombiner.Margin), pad = Nm(PackageCombiner.Pad), h2 = Nm(c.PadHeight / 2), w2 = Nm(c.Width / 2);
        string clay = Clay(layers, hw, hh,
            [("A", -hw + edge + pad / 2, 0, -hw + edge, -h2, -hw + edge + pad, h2, 180), ("B", hw - edge - pad / 2, 0, hw - edge - pad, -h2, hw - edge, h2, 0)], [(-hw + edge + pad, -w2, hw - edge - pad, w2)]);
        return Placement.End(b, name, "part", v) with { Arrange = Sheets.Of(["A TA TL TB B"]), Files = new Dictionary<string, string> { [name + ".clay"] = clay } };
    }

    internal static string Clay(DieLayers on, long hw, long hh, (string Name, long X, long Y, long X1, long Y1, long X2, long Y2, int Out)[] pads, (long X1, long Y1, long X2, long Y2)[]? metal = null)
    {
        // DBU are nm here (1000 per µm): the layout's own units
        static JsonObject L(int[] layer) => new() { ["Layer"] = layer[0], ["Datatype"] = layer[1] };
        static JsonObject Rect(long x1, long y1, long x2, long y2, int[] layer) =>
            new() { ["$type"] = "Rect", ["X1"] = x1, ["Y1"] = y1, ["X2"] = x2, ["Y2"] = y2, ["Layer"] = L(layer) };
        var shapes = new JsonArray();
        if (on.Edge is { } edge) shapes.Add(Rect(-hw, -hh, hw, hh, edge));
        if (on.Back is { } back) shapes.Add(Rect(-hw, -hh, hw, hh, back));
        foreach (var (x1, y1, x2, y2) in metal ?? []) shapes.Add(Rect(x1, y1, x2, y2, on.Pad));
        long open = Nm(OpeningIn);
        var pinList = new JsonArray();
        foreach (var pd in pads)
        {
            shapes.Add(Rect(pd.X1, pd.Y1, pd.X2, pd.Y2, on.Pad));
            if (on.Opening is { } opening) shapes.Add(Rect(pd.X1 + open, pd.Y1 + open, pd.X2 - open, pd.Y2 - open, opening));
            shapes.Add(new JsonObject
            {
                ["$type"] = "Label", ["X"] = pd.X, ["Y"] = pd.Y, ["Text"] = pd.Name, ["Height"] = 20000, ["Rotation"] = "R0",
                ["IsPort"] = true, ["PortDirection"] = "R0", ["Style"] = "Regular", ["Layer"] = L(on.Pad),
            });
            pinList.Add(new JsonObject
            {
                ["Name"] = pd.Name, ["X"] = pd.X, ["Y"] = pd.Y, ["WidthDbu"] = pd.X2 - pd.X1, ["OutwardDeg"] = pd.Out, ["Layer"] = L(on.Pad),
            });
        }
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Um", ["SnapDbu"] = 1000, ["AngleMode"] = "AnyAngle",
            ["Pins"] = pinList, ["Shapes"] = shapes,
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}
