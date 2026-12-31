using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>One value a module is made to: its name in the cell, what it is, and the range a tune may take it over, SI.</summary>
public sealed record ModuleValue(string Name, string What, double Start, double Low, double High, string Unit);

/// <summary>The laminate as a module uses it: the metals by the names its lines and vias take, the layer each is drawn on, and the vias between them.</summary>
/// <param name="Metals">Top to bottom. The first carries the parts, the last the pads; the second and the last but one are grounds, and with five or more
/// what lies between those is for bias.</param>
/// <param name="Levels">The round via's layer between each metal and the next, and <paramref name="Bars"/> its bar via's where the board has one.</param>
/// <param name="Height">The top face of the top metal over the first ground, m; <paramref name="Total"/> from the top metal to the pads.</param>
/// <param name="Under">The top face of the first ground over that of the lowest one, m. A bond wire's z counts from the lowest ground of the stack, and
/// its image is in the first: so a wire is written that much higher, and its array says its plane.</param>
/// <param name="Inner">How thick the inner metal is, and <paramref name="Gap"/> how far the grounds either side of it stand apart, m.</param>
public sealed record ModuleBoard(IReadOnlyList<(string Name, int[] Layer)> Metals, IReadOnlyList<int[]> Levels, IReadOnlyList<int[]> Bars, int[]? Edge, double Height, double Total, double Under = 0, double Inner = 18e-6, double Gap = 0.14e-3)
{
    public string Top => Metals[0].Name;
    public string Pads => Metals[^1].Name;
    /// <summary>The metal a bias line runs on between two grounds; the pads' own where there is none.</summary>
    public string Bias => Metals.Count >= 5 ? Metals[2].Name : Pads;
    /// <summary>The ground a wide output line is given: the lower one, so it is wide enough to carry its current with little loss.</summary>
    public string Deep => Metals[^2].Name;
}

/// <summary>One pin of a module: its number, the net on it (GND, or NC for none), and where its middle is from the module's, mm.</summary>
public sealed record ModulePin(int Number, string Name, double X, double Y);

/// <summary>One supply's or gate's way on the inner metal from its pin to the part it feeds, mm.</summary>
public sealed record ModuleRoute(string Pin, double Wide, double Length)
{
    /// <summary>From the part to the pin, corner by corner, mm.</summary>
    public IReadOnlyList<(double X, double Y)> By { get; init; } = [];
    /// <summary>What it has in series: a flat strip between the two grounds, warm copper, and its via at either end.</summary>
    public double Ohms(ModuleBoard b) => 1.72e-8 * (1 + 0.0039 * 80) * (Length / Wide / b.Inner + 2 * b.Total / 2 / (Math.PI / 4 * (Wide > 0.3 ? 4 : 1) * 75e-6 * 75e-6));
    public double Henries(ModuleBoard b) => 4e-7 * Math.PI * b.Gap / 4 / (Wide * 1e-3 + 0.44 * b.Gap) * Length * 1e-3 + 2 * 0.05e-9;
}

/// <summary>A second harmonic resonator at a final gate: a MOS capacitor on the die's own ground pad, on wires of its own from the gate pad. Its
/// capacitor (F; 0 is what resonates with the wires as drawn at <paramref name="At"/> times 2f0), its wires, and what a square metre of it holds, F.</summary>
public sealed record ModuleTrap(double C, double At, int Wires, double Density);

/// <summary>A two-stage amplifier in one laminate module (<see cref="PaModule"/>): a driver before a Doherty's two devices, or before a single path's one.</summary>
public sealed record ModuleSpec
{
    /// <summary>The design's name, models (one to each path), band, temperature and DPD.</summary>
    public required PlaceSpec Place { get; init; }
    public bool One => Place.Problem.Devices.Count == 1;
    /// <summary>What the names of the dies and of what belongs to each begin or end with: the driver's, then each path's.</summary>
    public string Letters => One ? "DF" : "DMP";
    public required PlacedModel Driver { get; init; }
    public required double Vdd { get; init; }
    public required ModuleBoard Board { get; init; }
    public required DieLayers Layers { get; init; }
    /// <summary>What differs from <see cref="PaModule.Values"/>'s starts, SI.</summary>
    public IReadOnlyDictionary<string, double> Set { get; init; } = new Dictionary<string, double>();
    /// <summary>Available power at full drive, W, into the line-up.</summary>
    public double Drive { get; init; } = 0.6;
    public double DieMmPerMm { get; init; } = 0.15;
    /// <summary>The pins; what the module has unless told otherwise.</summary>
    public IReadOnlyList<ModulePin> Pins { get; init; } = PaModule.Pins;
    public ModulePin Pin(string net) => Pins.FirstOrDefault(q => q.Name == net) ?? throw new ArgumentException($"No pin of the module is {net}.");
    /// <summary>The second harmonic's resonator at the main's and the peaking's gate; null without one.</summary>
    public IReadOnlyList<ModuleTrap?> Gate2f0 { get; init; } = [null, null];
    /// <summary>The wires are asked for as low as possible, and the drawings say so.</summary>
    public bool Low { get; init; }
    public double DieDepth { get; init; } = 0.8e-3;
    public double DieTop { get; init; } = 0.1e-3;
    public double PadTempC { get; init; } = 90;
    public double WireDiameter { get; init; } = 25.4e-6;

    public double this[string name] => Set.TryGetValue(name, out double v) ? v : PaModule.ValuesOf(One).First(q => q.Name == name).Start;
}

/// <summary>
/// The module of <see cref="ModuleSpec"/>: a driver, a lumped splitter with the phase the combiner needs, the two gates' matches, the final's dies, a
/// combiner that takes the devices' own drain capacitance into its quarter wave, and the match to 50 Ω, on a 10 × 6 mm laminate in chip parts, microstrip and
/// bond wires. The schematic is what is simulated and the layout is made from it. The signal comes in at the left, goes right to left through the driver
/// along the lower edge, up the left side, and left to right through the final above it. Every pin is reached by the laminate's own copper and vias; a wire goes
/// from a die to its land and nowhere else. The chips are soldered first, then the dies attached, then the wires bonded.
/// </summary>
public static partial class PaModule
{
    public const double Width = 10e-3, Height = 6e-3;

    /// <summary>The pins, top view, from the upper left counter-clockwise: 0.4 mm square at a pitch of 1 mm, mm from the middle. One ground pad under the
    /// module, 8 × 4 mm, carries the heat and the source current. The output has a ground pad on both sides. The input is the last pad of the left side: its
    /// neighbours are two bias pins, quiet at RF, and the ground pad is beside it.</summary>
    public static readonly IReadOnlyList<ModulePin> Pins =
    [
        .. new[] { "GND", "NC", "VDD_P", "VDD_D", "RF" }.Select((n, i) => new ModulePin(i + 1, n, -4.65, 2.0 - i)),
        .. new[] { "VG_P", "NC", "VG_D", "VG_M", "NC", "VDD_M", "NC", "GND" }.Select((n, i) => new ModulePin(i + 6, n, i - 3.5, -2.65)),
        .. new[] { "GND", "OUT", "GND", "GND", "GND" }.Select((n, i) => new ModulePin(i + 14, n, 4.65, i - 2.0)),
        .. Enumerable.Range(0, 8).Select(i => new ModulePin(i + 19, "GND", 3.5 - i, 2.65)),
    ];
    /// <summary>The same for a single path: the pins a second device would have are not connected.</summary>
    public static readonly IReadOnlyList<ModulePin> PinsOfOne = [.. Pins.Select(q => q with { Name = q.Name switch { "VDD_P" or "VG_P" => "NC", "VDD_M" => "VDD_F", "VG_M" => "VG_F", var n => n } })];
    public static IReadOnlyList<ModulePin> PinsOf(bool one) => one ? PinsOfOne : Pins;
    public const double PinSize = 0.4, PadX = 4, PadY = 2;
    private const double P = 1e-12, H = 1e-9, U = 1e-3;

    /// <summary>Every value the module is made to, with where a 3.5 GHz, 50 W/12 W class of design starts.</summary>
    public static readonly IReadOnlyList<ModuleValue> Values =
    [
        new("Cid", "Driver input, shunt C", 0.9 * P, 0.1 * P, 6 * P, "F"), new("Lid", "Driver input, series L", 1.85 * H, 0.2 * H, 6 * H, "H"), new("Rbd", "Driver gate bias R", 100, 10, 1000, "Ohm"),
        new("Lfd", "Driver drain feed", 2 * H, 0.5 * H, 8 * H, "H"), new("Cdd", "Interstage, series C", 0.4 * P, 0.2 * P, 10 * P, "F"),
        new("Cin", "Splitter input, shunt C", 0.66 * P, 0.1 * P, 3 * P, "F"), new("La", "Splitter arm to the main", 2.6 * H, 0.3 * H, 8 * H, "H"), new("Lb", "Splitter arm to the peaking", 2.8 * H, 0.3 * H, 8 * H, "H"),
        new("Rw", "Splitter isolation", 100, 20, 300, "Ohm"), new("Cwm", "Main arm, shunt C", 0.1 * P, 0.1 * P, 3 * P, "F"), new("Cwp", "Peaking arm, shunt C", 1.2 * P, 0.1 * P, 3 * P, "F"),
        new("Chm", "Main phase, series C", 1.5 * P, 0.2 * P, 10 * P, "F"),
        new("Llp", "Peaking phase, series L", 0.5 * H, 0.3 * H, 8 * H, "H"), new("Clp", "Peaking phase, shunt C", 1.8 * P, 0.1 * P, 5 * P, "F"),
        new("Cgm", "Main gate, shunt C", 1.65 * P, 0.2 * P, 10 * P, "F"), new("Lgm", "Main gate, series L", 0.4 * H, 0.2 * H, 3 * H, "H"), new("Rbm", "Main gate bias R", 50, 5, 1000, "Ohm"),
        new("Cgp", "Peaking gate, shunt C", 2.75 * P, 0.2 * P, 10 * P, "F"), new("Lgp", "Peaking gate, series L", 0.2 * H, 0.2 * H, 3 * H, "H"), new("Rbp", "Peaking gate bias R", 22, 5, 1000, "Ohm"),
        new("Lfm", "Main drain feed", 6.5 * H, 1 * H, 15 * H, "H"), new("Lfp", "Peaking drain feed", 0.4 * H, 0.4 * H, 10 * H, "H"),
        new("Wl", "Combiner line width", 0.47 * U, 0.15 * U, 0.9 * U, "m"), new("Ll", "Combiner line length", 4.46 * U, 2.2 * U, 7.4 * U, "m"),
        new("Wo", "Output line width", 0.82 * U, 0.2 * U, 1 * U, "m"), new("Lo", "Output line length", 4.3 * U, 2.9 * U, 4.5 * U, "m"), new("Co", "Output, shunt C", 1.1 * P, 0.2 * P, 4 * P, "F"),
        new("Cbl", "Output DC block", 1 * P, 1 * P, 20 * P, "F"),
        new("Hg", "Gate wires' loop height", 0.31 * U, 0.3 * U, 0.4 * U, "m"), new("Hd", "Drain wires' loop height", 0.31 * U, 0.3 * U, 0.4 * U, "m"),
    ];

    /// <summary>The values of a single path's module, with where a 3.5 GHz, 12 W peak final starts, and those of a module of either kind.</summary>
    public static readonly IReadOnlyList<ModuleValue> ValuesOfOne =
    [
        .. Values.Where(v => v.Name is "Cid" or "Lid" or "Rbd" or "Lfd" or "Cdd"),
        new("Cgf", "Final gate, shunt C", 1.65 * P, 0.2 * P, 10 * P, "F"), new("Lgf", "Final gate, series L", 0.6 * H, 0.2 * H, 6 * H, "H"), new("Rbf", "Final gate bias R", 50, 5, 1000, "Ohm"),
        new("Lff", "Final drain feed", 4 * H, 1 * H, 15 * H, "H"),
        new("Wo", "Output line width", 0.4 * U, 0.15 * U, 1 * U, "m"), new("Lo", "Output line length", 7 * U, 5 * U, 9 * U, "m"), new("Co", "Output, shunt C", 0.5 * P, 0.1 * P, 4 * P, "F"),
        .. Values.Where(v => v.Name is "Cbl" or "Hg" or "Hd"),
    ];
    public static IReadOnlyList<ModuleValue> ValuesOf(bool one) => one ? ValuesOfOne : Values;

    private static string N(double v) => Placement.N(v);
    private static string Mm(double m) => PaBoard.Mm(m);
    private static long Nm(double m) => (long)Math.Round(m * 1e9);
    private static double Even(double m) => Math.Round(m * 5e5) / 5e5;

    public static string Product(string name) => name + "_module";
    /// <summary>The module without its driver, from the splitter's input: what the final stage does by itself.</summary>
    public static string Final(string name) => name + "_final";

    /// <summary>Half the span between a chip's pads, m, on the least land its case has, and what its body takes along and across.</summary>
    private static (double Half, double Along, double Across, double Esl) Chip(string size) => size switch
    {
        "01005" => (0.185e-3, 0.4e-3, 0.2e-3, 0.18e-9), "0201" => (0.25e-3, 0.6e-3, 0.3e-3, 0.22e-9), "0402" => (0.375e-3, 1e-3, 0.5e-3, 0.33e-9), _ => throw new ArgumentException($"No {size} chip here."),
    };

    /// <summary>The quality of a chip inductor at the centre frequency (assumed): wound 0402 parts, thin-film 0201 and 01005.</summary>
    private static double Quality(string size) => size switch { "0402" => 55, "0201" => 35, _ => 25 };

    private sealed class Sheet
    {
        public readonly StringBuilder Body = new();
        public readonly List<string> Place = [], Rows = [];
        public readonly List<(string Net, double X, double Y, string From, string To)> Through = [];
        public readonly List<(double X, double Y, double W, double H, int Metal, string? Net)> Metal = [];

        private static string Pose(string name, double x, double y, double turn) => string.Create(CultureInfo.InvariantCulture, $"{name}={x:0.####}mm,{y:0.####}mm,{(turn % 360 + 360) % 360:0}");
        public void Row(string names) => Rows.Add(names);
        public void Put(string line, string name, double x, double y, double turn) { Body.AppendLine("  " + line); Place.Add(Pose(name, x, y, turn)); }

        /// <summary>A line from (x, y) along <paramref name="turn"/>, millimetres; where it ends.</summary>
        public (double X, double Y) Line(string name, string a, string b, string w, double wide, double length, double x, double y, double turn, string plane = "", bool put = true)
        {
            var (dx, dy) = Way(turn);
            Put($"MLIN:{name} {a} {b} W={w} L={Mm(length * U)}{(plane.Length > 0 ? $" GroundReference=\"{plane}\"" : "")}", name, x, y, turn);
            return (x + dx * length, y + dy * length);
        }

        /// <summary>A chip whose first pad stands at (x, y) and its second along <paramref name="turn"/>; where that one is.</summary>
        public (double X, double Y) Part(string line, string name, string size, double x, double y, double turn)
        {
            var (dx, dy) = Way(turn);
            double h = Chip(size).Half * 1e3;
            Put($"{line} Footprint=smt:{size}@L", name, x + dx * h, y + dy * h, turn);
            return (x + dx * 2 * h, y + dy * 2 * h);
        }

        public (double X, double Y) C(string name, string a, string b, string value, string size, double x, double y, double turn)
            => Part($"SRLC:{name} {a} {b} R={(size == "01005" ? "0.0875+0.1375" : "0.07+0.11")}/sqrt({value}*1e12) L={N(Chip(size).Esl)} C={value}", name, size, x, y, turn);

        public (double X, double Y) L(string name, string a, string b, string value, string size, double x, double y, double turn)
            => Part($"SRL:{name} {a} {b} R=2*pi*F0*{value}/{N(Quality(size))} L={value}", name, size, x, y, turn);

        public (double X, double Y) R(string name, string a, string b, string value, string size, double x, double y, double turn) => Part($"R:{name} {a} {b} R={value}", name, size, x, y, turn);

        /// <summary>The room a part branching off keeps to the part in line beside it, beyond the land they share, mm: their bodies then stand about 0.1 mm apart.</summary>
        private const double Clear = 0.115;

        /// <summary>A capacitor to a ground via under its far pad; <paramref name="clear"/> stands it off the part in line it branches from.</summary>
        public void Shunt(string name, string net, string value, string size, double x, double y, double turn, string ground = "", bool clear = false)
        {
            string g = name.ToLowerInvariant();
            if (clear)
            {
                var (dx, dy) = Way(turn);
                double w = Chip(size).Across * 1e3 / 2;
                Land(x - dx * w - w * Math.Abs(dy), y - dy * w - w * Math.Abs(dx), x + dx * Clear + w * Math.Abs(dy), y + dy * Clear + w * Math.Abs(dx));
                (x, y) = (x + dx * Clear, y + dy * Clear);
            }
            var (gx, gy) = C(name, net, g, value, size, x, y, turn);
            Ground("V" + name, g, gx, gy, ground);
        }

        public void Ground(string name, string net, double x, double y, string ground = "")
        {
            Put($"VIAGND:{name} {net} 0{(ground.Length > 0 ? $" FromLayer=\"{Top}\" GroundLayer=\"{ground}\"" : "")}", name, x, y, 0);
            Stitches.Add((x, y));
        }

        /// <summary>Copper of a land's own shape at the end of its line, so that what stands on it, and its wires' feet, are on that end.</summary>
        public void Land(double x0, double y0, double x1, double y1) => Metal.Add(((x0 + x1) / 2, (y0 + y1) / 2, Math.Abs(x1 - x0), Math.Abs(y1 - y0), 0, null));

        /// <summary>A supply or bias net from the top to the inner metal at (x, y), along it through square corners to its pin, and down to that.</summary>
        public void Bias(string name, string a, string pin, string inner, string pads, double x, double y, double wide, params (double X, double Y)[] by)
        {
            var end = Pin(pin);
            string net = name.ToLowerInvariant();
            bool much = wide > 0.3;      // a supply's current takes a via of twice the drill
            Via(name + "1", a, net, Top, inner, x, y, much);
            double length = 0;
            var at = (X: x, Y: y);
            foreach (var to in by.Append((end.X, end.Y)))
            {
                if (Math.Abs(to.Item1 - at.X) + Math.Abs(to.Item2 - at.Y) < 1e-6) continue;
                Metal.Add(((at.X + to.Item1) / 2, (at.Y + to.Item2) / 2, Math.Abs(to.Item1 - at.X) + wide, Math.Abs(to.Item2 - at.Y) + wide, 2, net));
                length += Math.Abs(to.Item1 - at.X) + Math.Abs(to.Item2 - at.Y);
                at = to;
            }
            Via(name + "2", net, pin, inner, pads, end.X, end.Y, much);
            Routes.Add(new(pin, wide, length) { By = [(x, y), .. by, (end.X, end.Y)] });
        }

        public readonly List<ModuleRoute> Routes = [];
        public readonly List<(double X, double Y)> Stitches = [];
        public required string Top { get; init; }
        public required Func<string, ModulePin> Pin { get; init; }

        /// <summary>A via through to another metal, with a clearance in the planes it passes.</summary>
        public void Via(string name, string a, string b, string from, string to, double x, double y, bool much = false)
        {
            Put($"VIA:{name} {a} {b} FromLayer=\"{from}\" ToLayer=\"{to}\"{(much ? " Drill=0.15 mm Pad=0.25 mm" : "")}", name, x, y, 0);
            Through.Add((b, x, y, from, to));
        }

        public static (double X, double Y) Way(double turn) => (((int)turn % 360 + 360) % 360) switch { 0 => (1, 0), 90 => (0, 1), 180 => (-1, 0), _ => (0, -1) };

        /// <summary>A line of one width through square corners from net to net: signed runs along x and y in turn.</summary>
        public void Path(string name, string a, string b, string w, double wide, double x, double y, bool alongX, string plane, params double[] runs)
        {
            string at = a, on = plane.Length > 0 ? $" GroundReference=\"{plane}\"" : "";
            // each corner on the 0.1 um that a length is written to: rounded one by one, a leg could end that much short of its bend, which is an open
            double ex = x, ey = y;
            double[] r = [.. runs.Select((q, i) =>
            {
                ref double along = ref (i % 2 == 0) == alongX ? ref ex : ref ey;
                double was = Math.Round(along, 4);
                along += q;
                return Math.Round(along, 4) - was;
            }).Where(q => Math.Abs(q) > 1e-6)];
            for (int i = 0; i < r.Length; i++, alongX = !alongX)
            {
                bool last = i == r.Length - 1;
                double sign = Math.Sign(r[i]), before = i > 0 ? wide / 2 : 0, after = last ? 0 : wide / 2, heading = alongX ? (sign > 0 ? 0 : 180) : sign > 0 ? 90 : 270;
                var (dx, dy) = Way(heading);
                string next = last ? b : $"{name.ToLowerInvariant()}{i}a";
                Put($"MLIN:{name}{i + 1} {at} {next} W={w} L={Mm((Math.Abs(r[i]) - before - after) * U)}{on}", $"{name}{i + 1}", x + dx * before, y + dy * before, heading);
                (x, y, at) = (x + dx * Math.Abs(r[i]), y + dy * Math.Abs(r[i]), next);
                if (last) return;
                double to = !alongX ? (r[i + 1] > 0 ? 0 : 180) : r[i + 1] > 0 ? 90 : 270, turn = ((to - heading) % 360 + 540) % 360 - 180;
                next = $"{name.ToLowerInvariant()}{i}b";
                Put($"MMITER:{name}B{i + 1} {at} {next} W={w} Angle={turn:0} deg M=0.5{on}", $"{name}B{i + 1}", x - dx * wide / 2, y - dy * wide / 2, heading);
                at = next;
            }
        }
    }

    /// <summary>The module's cells: its dies, itself, the same without its driver, each on its supplies, and their benches.</summary>
    public static IReadOnlyList<PlacedCell> Cells(ModuleSpec s)
    {
        if (s.Place.Models is not { } models || models.Count != s.Letters.Length - 1) throw new ArgumentException(s.One ? "A module needs a transistor model." : "A module needs a transistor model for the main and the peaking device.");
        if (s.Board.Metals.Count < 4) throw new ArgumentException("A module needs a laminate of four metals or more.");
        var cells = new List<PlacedCell>();
        string nm = s.Place.Name;
        cells.AddRange(Dies(s));
        cells.AddRange(Traps(s));
        var routes = new List<ModuleRoute>();
        var whole = Product(s, cells, true, routes);
        var final = Product(s, cells, false, []);
        cells.Add(whole);
        cells.Add(final);
        var on = OnSupplies(s, whole, routes, true);
        var alone = OnSupplies(s, final, routes, false);
        cells.Add(on);
        cells.Add(alone);
        var place = s.Place with { DrivePower = s.Drive };
        // the driver's own supply power, so what the final stage takes can be told from it
        var lineup = Placement.DriveUpAround(place with { Drives = Placement.BenchDrives }, on.Name, on.Cnl, $"{Product(nm)}_driveup")!;
        cells.Add(lineup with { Cnl = lineup.Cnl.TrimEnd('\n') + "\nmeasure Pdrv_W = Vdd*real(HB1.I(\"X1.IDRV\",0))\n" });
        cells.Add(Placement.DriveUpAround(place with { DrivePower = s.Drive * Math.Pow(10, 1.5), Drives = Placement.BenchDrives }, alone.Name, alone.Cnl, $"{Final(nm)}_driveup")!);
        foreach (var (amp, name) in new[] { (on, Product(nm)), (alone, Final(nm)) })
            if (s.Place.Dpd is not null && Placement.DriveUpAround(amp == on ? place with { Dpd = s.Place.Dpd with { Finer = 2 } } : place, amp.Name, amp.Cnl, $"{name}_dpd", "dpd") is { } dpd)
                cells.Add(dpd);
        return [.. cells.Select(c => c with { Cnl = s.Place.Warm(c.Cnl) })];
    }

    /// <summary>The dies where the module has them, the driver and each path's, with the strip each heats and the copper bars drawn under it, m.</summary>
    public static IReadOnlyList<BarDie> Heated(ModuleSpec s, double finger, out double padPast)
    {
        string[] poses = [];
        Product(s, [.. Dies(s)], true, [], a => poses = [.. a.Place.Where(q => q.StartsWith('X'))]);
        double past = 0;
        var dies = new BarDie[s.Letters.Length];
        foreach (string pose in poses)
        {
            int k = s.Letters.IndexOf(pose[1]);
            double[] at = [.. pose[(pose.IndexOf('=') + 1)..].Split(',').Take(2).Select(q => double.Parse(q.Replace("mm", ""), CultureInfo.InvariantCulture) * U)];
            double deep = s.DieDepth, wide = DieWidth(s, k) * U;
            // the die lies on its side here: its row of fingers along y
            var (row, length, pad) = PackagedPlacement.Heated(new PartRect("", 0, 0, wide, deep), finger);
            past = pad;
            dies[k] = new(at[0], at[1], deep, wide, length, row, [.. BarsAt(s).Select(x => (at[0] + x * U, at[1], 0.1 * U, wide))]);
        }
        padPast = past;
        return dies;
    }

    /// <summary>Where the bars under a die stand across it, mm from its middle.</summary>
    private static double[] BarsAt(ModuleSpec s)
    {
        int n = (int)((s.DieDepth * 1e3 + 0.15) / 0.25);
        return [.. Enumerable.Range(0, n).Select(j => (j - (n - 1) / 2.0) * 0.25)];
    }

    /// <summary>The way each supply and gate voltage takes on the inner metal, for a report.</summary>
    public static IReadOnlyList<ModuleRoute> Ways(ModuleSpec s)
    {
        var routes = new List<ModuleRoute>();
        Product(s, [.. Dies(s)], true, routes);
        return routes;
    }

    private static string Device(ModuleSpec s, int k) => k == 0 ? "driver" : PaPath.Of(s.Letters.Length - 1)[k - 1].Tag;
    private static PlacedModel Model(ModuleSpec s, int k) => k == 0 ? s.Driver : s.Place.Models![k - 1];
    /// <summary>How wide each die is, mm.</summary>
    private static double DieWidth(ModuleSpec s, int k) => Math.Max(PackagedPlacement.MinDieWidth * 1e3, Math.Round(Model(s, k).Fingers * 0.25 * s.DieMmPerMm, 2));

    /// <summary>The bond wires, mm: the ball in from the die's edge, the foot out from it, the foot in from its land's edge, and the least pitch of the feet.
    /// A capillary 150 µm wide at its tip and opening 30° a side then keeps 135 µm at each foot to the die, to the wires beside it and to a chip whose body begins 0.4 mm away.</summary>
    public const double Inside = 0.14, Outside = 0.5, FootIn = 0.1, Pitch = 0.225;

    /// <summary>How many wires each side of a die has: two, and one more to each 2.5 mm of gate, up to five.</summary>
    internal static int Wires(ModuleSpec s, int k) => Math.Clamp(2 + (int)(Model(s, k).Fingers * 0.25 / 2.5), 2, 5);
    /// <summary>The balls' pitch on the die: as the feet's where the die is wide enough.</summary>
    internal static double Spread(ModuleSpec s, int k) => Math.Min(Pitch, (DieWidth(s, k) - 0.3) / (Wires(s, k) - 1));

    // the second harmonic's capacitor stands between the die and the gate's land, on the die's own ground pad, mm: from the die to it, how deep it is, and from it to the land
    private const double TrapOff = 0.15, TrapDeep = 0.25, TrapLand = 0.2;
    private static ModuleTrap? TrapOf(ModuleSpec s, int k) => k > 0 ? s.Gate2f0[k - 1] : null;
    /// <summary>From the die's gate side to its wires' feet, mm: farther where the second harmonic's capacitor stands between.</summary>
    public static double GateFoot(ModuleSpec s, int k) => TrapOf(s, k) is null ? Outside : TrapOff + TrapDeep + TrapLand + FootIn;
    /// <summary>From the die's gate side to the middle of that capacitor, mm.</summary>
    public const double TrapMiddle = TrapOff + TrapDeep / 2;
    public const double TrapDepth = TrapDeep;

    /// <summary>How many wires its resonator has: as many as asked for, or as the gate's pad has room for beside the ones that feed it.</summary>
    public static int TrapWires(ModuleSpec s, int k) =>
        TrapOf(s, k) is not { } t ? 0 : Math.Clamp(t.Wires, 1, Math.Max(1, 1 + (int)((DieWidth(s, k) - 0.3) / (2 * s.WireDiameter * 1e3) + 1e-6) - Wires(s, k)));

    /// <summary>The wires on a gate's pad, across it from its middle, mm: where each has its ball and its foot, and whether it is the resonator's. The two
    /// kinds take turns, and none crosses another on its way out.</summary>
    private static (double Ball, double Foot, bool Trap)[] OnGate(ModuleSpec s, int k)
    {
        int n = Wires(s, k), all = n + TrapWires(s, k);
        double spread = Math.Min(Pitch, (DieWidth(s, k) - 0.3) / (all - 1)), feet = Math.Max(Pitch, spread), part = (Inside + TrapMiddle) / (Inside + GateFoot(s, k));
        double Ball(int rank) => (rank - (all - 1) / 2.0) * spread;
        int[] rank = [.. Enumerable.Range(0, n).Select(i => (int)Math.Floor((i + 0.5) / n * all + 1e-9))];
        (double Ball, double Foot)[] feed = [.. rank.Select((r, i) => (Ball(r), (i - (n - 1) / 2.0) * feet))];
        return [.. Enumerable.Range(0, all).Select(r =>
        {
            if (Array.IndexOf(rank, r) is var own && own >= 0) return (feed[own].Ball, feed[own].Foot, false);
            // between its neighbours' ways as it is between their balls; past the last of them, beside it
            double y = Ball(r);
            double Way((double Ball, double Foot) q) => q.Ball + (q.Foot - q.Ball) * part;
            int after = Array.FindIndex(feed, q => q.Ball > y);
            return (y, after < 0 ? Way(feed[^1]) + y - feed[^1].Ball : after == 0 ? Way(feed[0]) + y - feed[0].Ball
                : Way(feed[after - 1]) + (Way(feed[after]) - Way(feed[after - 1])) * (y - feed[after - 1].Ball) / (feed[after].Ball - feed[after - 1].Ball), true);
        })];
    }

    private static (double X, double Y, double Z)[] TrapWire(ModuleSpec s, double x, double y, int side, double ball, double foot) =>
        s.Board.Under + s.Board.Height + s.DieTop is var z ? BondLoop.Tall(((x - side * Inside) * U, (y + ball) * U, z), ((x + side * TrapMiddle) * U, (y + foot) * U, z), Inside * U, z + s["Hg"]) : [];

    /// <summary>The second harmonic's resonator as it is built: its capacitor, F, its wires' inductance, H, where the two resonate, Hz, its wires, and the
    /// capacitor's middle and width across the gate, mm; null without one.</summary>
    public static (double C, double L, double F, int Wires, double Y, double Wide)? Trap(ModuleSpec s, int k)
    {
        if (TrapOf(s, k) is not { } t) return null;
        var own = OnGate(s, k).Where(q => q.Trap).ToArray();
        double l = BondLoop.Inductance([.. own.Select(q => TrapWire(s, 0, 0, -1, q.Ball, q.Foot))], s.WireDiameter, s.Board.Under);
        double c = t.C > 0 ? t.C : Math.Max(1, Math.Round(1e13 * GateTrap.Of(l, t.At * 2 * s.Place.Problem.Centre))) / 1e13;
        double low = own.Min(q => q.Foot), high = own.Max(q => q.Foot);
        return (c, l, 1 / (2 * Math.PI * Math.Sqrt(l * c)), own.Length, (low + high) / 2, Math.Max(Math.Max(0.2, high - low + 0.15), Math.Ceiling(c / t.Density * 1e6 / (TrapDeep - 0.1) * 100) / 100 + 0.1));
    }

    private static IEnumerable<PlacedCell> Traps(ModuleSpec s)
    {
        for (int k = 1; k < s.Letters.Length; k++)
            if (Trap(s, k) is { } t)
                yield return PackagedPlacement.Cap(s.Layers, $"{s.Place.Name}_c2f_{Device(s, k)}", new("C2f0", 0, 0, t.Wide * U, TrapDeep * U), "  C:C1 T 0 C=C2f0", new() { ["C2f0"] = N(t.C) });
    }

    private static IEnumerable<PlacedCell> Dies(ModuleSpec s)
    {
        for (int k = 0; k < s.Letters.Length; k++)
        {
            string name = $"{s.Place.Name}_die_{Device(s, k)}";
            var (b, v) = Placement.ModelDie(name, "G D", Model(s, k), s.Place.Problem.Centre);
            yield return Placement.End(b, name, "die", v) with
            {
                Arrange = Sheets.Of(["G RIN M1 D"]), Files = new Dictionary<string, string> { [name + ".clay"] = PackagedPlacement.DieClay(s.Layers, DieWidth(s, k) * U, s.DieDepth) },
            };
        }
    }

    private static PlacedCell Product(ModuleSpec s, IReadOnlyList<PlacedCell> dies, bool driver, List<ModuleRoute> routes, Action<Sheet>? drawn = null)
    {
        string nm = s.Place.Name, name = driver ? Product(nm) : Final(nm);
        var a = new Sheet { Top = s.Board.Top, Pin = s.Pin };
        string pads = s.Board.Pads, top = s.Board.Top, deep = s.Board.Deep, bias = s.Board.Bias;
        double depth = s.DieDepth * 1e3;
        double wl = s.One ? 0 : Even(s["Wl"]) * 1e3, wo = Even(s["Wo"]) * 1e3;
        var arrays = new JsonArray();
        var pairs = new List<(string, string)>();
        var notes = new List<string>();

        double Row(int k) => (Wires(s, k) - 1) * Math.Max(Pitch, Spread(s, k));
        // a die with its gate side's land ending at x and its drain toward the way it faces, and its wires to the lands either side; where its drain's land begins
        double Die(int k, double x, double y, int way, string g, string gl, string d, string dl)
        {
            string t = s.Letters[k].ToString();
            double away = Outside - FootIn, near = GateFoot(s, k) - FootIn, centre = x + way * (near + depth / 2), z1 = s.Board.Under + s.Board.Height, z0 = z1 + s.DieTop;
            a.Put($"{nm}_die_{Device(s, k)}:X{t}1 {g} {d} F=F Heat=Heat", $"X{t}1", centre, y, way > 0 ? 270 : 90);
            var gates = OnGate(s, k);
            int n = Wires(s, k);
            void Array(string what, string from, string to, IEnumerable<(double X, double Y, double Z)[]> wires)
            {
                var made = new JsonObject
                {
                    ["Name"] = t + what, ["PlaneZNm"] = Nm(s.Board.Under),
                    ["StartLanding"] = PackagedPlacement.LandingWord(false), ["EndLanding"] = PackagedPlacement.LandingWord(what != "G3"),
                    ["Wires"] = new JsonArray([.. wires.Select(w => (JsonNode)new JsonObject { ["DiameterNm"] = Nm(s.WireDiameter), ["Material"] = "Gold", ["Points"] = new JsonArray([.. w.Select(p => (JsonNode)new JsonArray(Nm(p.X), Nm(p.Y), Nm(p.Z)))]) })]),
                };
                if (s.Low) made["AsLowAsPossible"] = true;
                arrays.Add(made);
                pairs.Add((from, to));
            }
            IEnumerable<(double X, double Y, double Z)[]> Out(int side, double out_, double loop, IEnumerable<(double Ball, double Foot)> at) =>
                at.Select(q => BondLoop.Tall(((centre + side * (depth / 2 - Inside)) * U, (y + q.Ball) * U, z0), ((centre + side * (depth / 2 + out_)) * U, (y + q.Foot) * U, z1), Inside * U, z0 + loop));
            Array("G1", g, gl, Out(-way, GateFoot(s, k), s["Hg"], gates.Where(q => !q.Trap).Select(q => (q.Ball, q.Foot))));
            if (Trap(s, k) is { } trap)
            {
                string c = $"c2{char.ToLowerInvariant(t[0])}";
                double edge = centre - way * depth / 2;
                a.Put($"{nm}_c2f_{Device(s, k)}:CT{t} {c}", $"CT{t}", edge - way * TrapMiddle, y + trap.Y, way > 0 ? 270 : 90);
                Array("G3", g, c, gates.Where(q => q.Trap).Select(q => TrapWire(s, edge, y, -way, q.Ball, q.Foot)));
                if (trap.Wires < TrapOf(s, k)!.Wires) notes.Add($"{(s.One ? "Final" : k == 1 ? "Main" : "Peaking")} gate: {trap.Wires} wires fit to its 2nd harmonic capacitor, not {TrapOf(s, k)!.Wires}.");
            }
            Array("D1", d, dl, Out(way, Outside, s["Hd"], Enumerable.Range(0, n).Select(i => (i - (n - 1) / 2.0) is var at ? (at * Spread(s, k), at * Math.Max(Pitch, Spread(s, k))) : default)));
            return x + way * (near + away + depth);
        }

        const double yd = -1.6, ym = -0.1, yp = 1.25, left = -4.67;
        double Trunk = ym - (yd + 0.35 + 2 * Chip("0201").Half * 1e3);      // from where the interstage capacitor ends
        const double fifty = 0.22, low = -2.65;      // a 50 ohm line, mm wide, and the free way along the lower edge
        if (driver)
        {
            // the signal comes in along the lower edge and goes right to left through the driver
            double entry = s.Pin("RF").X;
            a.Via("VRF", "rfi", "RF", top, pads, entry, low);
            a.Path("TLRF", "rfi", "d0", Mm(fifty * U), fifty, entry, low, true, "", -0.35 - entry, yd - low - 0.1);
            a.Land(-0.35 - 0.16, yd - 0.16, -0.35 + 0.11, yd + 0.16);
            var (x, _) = a.C("CDI", "d0", "d1", "10e-12", "0201", -0.35, yd, 180);
            a.Shunt("CID", "d1", "Cid", "01005", x, yd - 0.2, 270, clear: true);
            (x, _) = a.Line("TLD1", "d1", "d2", Mm(0.2 * U), 0.2, 0.45, x, yd, 180);
            (x, _) = a.L("LID", "d2", "d3", "Lid", "0201", x, yd, 180);
            (x, _) = a.Line("LDGD", "d3", "d4", Mm(0.5 * U), 0.5, 0.55, x - 0.05, yd, 180);
            // the gate's bias: its resistor down from the land, its capacitor beside it, and the inner metal to its pin
            a.Land(x, yd - 0.25, x + 0.3, yd + 0.25);
            var (bx, by) = a.R("RBD", "d3", "vgdi", "Rbd", "01005", -1.9, yd - 0.35, 270);
            a.Land(-2.05, yd - 0.45, -1.75, yd + 0.2);
            a.Shunt("CVD", "vgdi", "100e-12", "01005", bx + 0.17, by, 0, clear: true);
            a.Line("TLVD", "vgdi", "vgdv", Mm(0.15 * U), 0.15, 0.3, bx, by, 180);
            a.Bias("VGD", "vgdv", "VG_D", bias, pads, bx - 0.3, by, 0.1, [(bx - 0.3, s.Pin("VG_D").Y)]);
            double dl = Die(0, x, yd, -1, "gd", "d4", "dd", "d5");
            a.Line("LDDD", "d5", "d6", Mm(0.5 * U), 0.5, 4.82 + dl, dl, yd, 180);
            a.Land(dl - 0.28, yd - 0.25, dl, yd + 0.25);
            a.Land(-4.82, yd - 0.25, left + 0.15, yd + 0.25);
            // the drain's feed over the die's upper edge, clear of the wires' feet, and its supply out to the left; the interstage's series capacitor up to the splitter
            a.Land(-4.35, yd + 0.2, -4.05, yd + 0.86);
            var (fx, fy) = a.L("LFD", "d5", "VDDI", "Lfd", "0201", -4.2, yd + 0.71, 0);
            a.Shunt("CFD", "VDDI", "10e-12", "0201", fx + 0.26, fy, 0, clear: true);
            a.Line("TLFD", "VDDI", "vddv", Mm(0.3 * U), 0.3, 0.3, fx, fy, 90);
            a.Bias("VVD", "vddv", "VDD_D", bias, pads, fx, fy + 0.3, 0.25, [(s.Pin("VDD_D").X, fy + 0.3)]);
            var (cx, cy) = a.C("CDD", "d6", "sin", "Cdd", "0201", left, yd + 0.35, 90);
            if (!s.One) a.Line("TI1", "sin", "s0", Mm(0.2 * U), 0.2, ym - cy, cx, cy, 90);
        }
        else if (!s.One)
        {
            double trunk = Trunk;
            a.Line("TI1", "RF", "s0", Mm(0.2 * U), 0.2, trunk, left, ym - trunk, 90);
        }

        if (s.One) Alone();
        else Both();

        // one device, where a Doherty's main stands: its gate's match straight off the interstage's line, its drain feed below it, and the output line over the free half
        void Alone()
        {
            const double turnAt = 1.4, far = 4.2;
            double gate = -1.9 - (GateFoot(s, 1) - Outside), w = Even(Math.Max(Row(1) + 0.15, 0.75) * U) * 1e3, edge = w / 2;
            // the interstage's capacitor keeps the gate's bias off the driver; with no driver one here keeps it off the pin
            double block = driver ? 0 : 0.2 + 2 * Chip("01005").Half * 1e3;
            a.Path("TI", driver ? "sin" : "RF", driver ? "gf1" : "gf0", Mm(0.2 * U), 0.2, left, ym - Trunk, false, "", Trunk, gate - block - left);
            if (!driver)
            {
                var (bx, _) = a.C("CBF", "gf0", "gf1", "10e-12", "01005", gate - block, ym, 0);
                a.Land(bx, ym - 0.1, gate, ym + 0.1);
            }
            double x = Gate(1, "F", ym, w, -1, gate);
            double dl = Die(1, x, ym, 1, "gf", "gf3", "df", "lf");
            var (e, _) = a.Line("LDDF", "lf", "lf1", Mm(w * U), w, 1.1, dl, ym, 0);
            var (fx, fy, _) = Feed("F", ym, dl, edge, -1);
            a.Line("TLFF", "VDDFI", "vddfv", Mm(0.4 * U), 0.4, 0.55, fx, fy, 270);
            a.Bias("VVDF", "vddfv", "VDD_F", bias, pads, fx, fy - 0.55, 0.35, [(fx, -2.3), (s.Pin("VDD_F").X, -2.3)]);
            // out, up as far as its length asks, over, and down the right side to the output capacitor above the pin
            double lo = s["Lo"] * 1e3, goal = s.Pin("OUT").Y, last = goal + 0.15 + 2 * Chip("0402").Half * 1e3, end = last + 0.35, direct = far - e + ym - end, up = (lo - direct) / 2, high = ym + up;
            string Say(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
            double most = 2.9 - wo / 2 - ym, least = 1.05 * wo + 0.05;
            if (up < least || up > most) notes.Add($"The output line is {Say(lo)} mm: its room is {Say(direct + 2 * least)} to {Say(direct + 2 * most)}.");
            up = Math.Clamp(up, least, most);
            a.Path("TLO", "lf1", "o1", "Wo", wo, e, ym, true, deep, Math.Max(turnAt - e, 0.55 * wo), up, far - e - Math.Max(turnAt - e, 0.55 * wo), -(up + ym - end));
            Out(far, end, last, goal);
        }

        // the output's capacitor at the line's end, the block, and the pin
        void Out(double far, double end, double block, double goal)
        {
            a.Shunt("CO", "o1", "Co", "0402", far, end + 0.26, 180, deep);      // its pad on the line's end, clear of the rise beside it
            a.Land(far - 0.15, end, far + 0.15, end + 0.26);
            a.Line("TLO9", "o1", "o2", Mm(fifty * U), fifty, Math.Max(0.05, end - block), far, end, 270);
            a.C("CBL", "o2", "o3", "Cbl", "0402", far, block, 270);
            a.Via("VOUT", "o3", "OUT", top, pads, far, goal);
            a.Land(far - 0.15, goal - 0.08, far + 0.15, goal + 0.1);
        }

        // a gate's match and its bias, from (gate, y) to where its wires' land ends
        double Gate(int k, string t, double y, double w, double away, double gate)
        {
            string l = t.ToLowerInvariant();
            double turn = 90 * away;
            a.Shunt("CG" + t, $"g{l}1", "Cg" + l, "01005", t == "P" ? gate : gate - 0.2, y + away * 0.2, turn, clear: true);
            var (x, _) = a.L("LG" + t, $"g{l}1", $"g{l}2", "Lg" + l, "0201", gate, y, 0);
            (x, _) = a.Line("LDG" + t, $"g{l}2", $"g{l}3", Mm(w * U), w, 0.55, x + 0.05, y, 0);
            double edge = w / 2, first = edge + 0.225;
            var (rx, ry) = a.R("RB" + t, $"g{l}2", $"vg{l}i", "Rb" + l, "01005", x - 0.45, y + away * first, turn);
            a.Land(x - 0.55, y + away * (edge - 0.05), x - 0.35, y + away * (first + 0.1));
            a.Shunt("CV" + t, $"vg{l}i", "100e-12", "01005", rx + 0.17, ry, 0, clear: true);
            a.Line($"TLV{t}", $"vg{l}i", $"vg{l}v", Mm(0.15 * U), 0.15, 0.25, rx, ry, 180);
            a.Bias("VG" + t, $"vg{l}v", "VG_" + t, bias, pads, rx - 0.25, ry, 0.1, t == "P" ? [(-2.5, ry), (-2.5, s.Pin("VG_P").Y)] : [(rx - 0.25, -2.25), (s.Pin("VG_" + t).X, -2.25)]);
            a.Land(x - 0.3, y - edge, x, y + edge);
            return x;
        }

        // a drain's feed and its capacitors, from where the wires' land begins
        (double X, double Y, double Behind) Feed(string t, double y, double dl, double edge, double away)
        {
            string l = t.ToLowerInvariant();
            double turn = 90 * away;
            // the drain's feed away from the other device and clear of the wires' feet, its capacitors behind it, and the inner metal to its pin
            a.Land(dl, y - edge, dl + 0.3, y + edge);
            double lx = dl + 0.85, ly = y + away * (edge + 0.125);
            a.Land(lx - 0.25, y + away * (edge - 0.05), lx + 0.25, ly + away * 0.15);
            var (fx, fy) = a.L("LF" + t, $"l{l}1", $"VDD{t}I", "Lf" + l, "0402", lx, ly, turn);
            double cf = fy + away * (t == "P" ? 0.02 : 0.05), ce = cf - 0.4;
            a.Land(fx - 0.62, Math.Min(cf, ce) - 0.15, fx - 0.4, Math.Max(cf, ce) + 0.15);
            a.Land(fx - 0.62, cf - 0.15, fx + 0.25, cf + 0.15);
            a.Shunt("CF" + t, $"VDD{t}I", "10e-12", "0201", fx - 0.52, cf, 180);
            a.Shunt("CE" + t, $"VDD{t}I", "1e-9", "0201", fx - 0.52, ce, 180);
            return (fx, fy, cf);
        }

        void Both()
        {
            // the splitter: its two arms from a trunk up the left side, the resistor between their ends
            const double bar = -3.65, mid = (ym + yp) / 2 + 0.05;
            double half = Chip("0201").Half * 1e3;
            a.Line("TI2", "s0", "s1", Mm(0.2 * U), 0.2, yp - ym, left, ym, 90);
            a.L("LA", "s0", "wm", "La", "0201", left + 0.2, ym, 0);
            a.L("LB", "s1", "wp", "Lb", "0201", left + 0.2, yp, 0);
            a.Shunt("CIN", "s1", "Cin", "01005", left, yp + 0.18, 90, clear: true);
            a.R("RW", "rwm", "rwp", "Rw", "0201", bar, mid - half, 90);
            a.Line("TWM", "wm", "rwm", Mm(0.2 * U), 0.2, mid - half - ym, bar, ym, 90);
            a.Line("TWP", "wp", "rwp", Mm(0.2 * U), 0.2, yp - mid - half, bar, yp, 270);
            a.Land(left + 0.6, ym - 0.1, bar + 0.1, ym + 0.1);
            a.Land(left + 0.6, yp - 0.1, bar + 0.3, yp + 0.1);
            a.Shunt("CWM", "wm", "Cwm", "01005", -4.0, ym + 0.15, 90, clear: true);
            a.Shunt("CWP", "wp", "Cwp", "01005", bar, yp + 0.15, 90, clear: true);
            // the main's phase leads through a series capacitor, which also keeps its gate bias off the splitter; the peaking's lags through a series inductor
            // the peaking's row has no line to spare: the block stands closer to the gate's match and the inductor closer to the splitter
            double closer = (GateFoot(s, 2) - Outside) / 2, apart = 0.3 - closer;
            // the dies stay where they are: what the second harmonic's capacitor takes is taken off the way to the gate
            double[] gates = [.. new[] { 1, 2 }.Select(k => -1.9 - (GateFoot(s, k) - Outside))];
            var (hx, _) = a.C("CHM", "wm", "om", "Chm", "01005", bar + 0.18, ym, 0);
            a.Line("TGM1", "om", "gm1", Mm(0.2 * U), 0.2, gates[0] - 0.1 - hx, hx, ym, 0);
            var (px, _) = a.L("LLP", "wp", "op", "Llp", "0201", bar + 0.22 - closer, yp, 0);
            // the block's far pad is the gate match's own
            var (qx, _) = a.Line("TGP1", "op", "op1", Mm(0.2 * U), 0.2, gates[1] - apart - 2 * Chip("01005").Half * 1e3 - px, px, yp, 0);
            a.Shunt("CLP", "op", "Clp", "01005", px, yp + 0.2, 90, clear: true);
            a.C("CBP", "op1", "gp1", "10e-12", "01005", qx, yp, 0);
            a.Land(gates[1] - apart, yp - 0.15, gates[1], yp + 0.15);

            // the final's gates and dies: the main's bias and drain feed below its row, the peaking's above its own
            foreach (var (k, t, y, w, away) in new[] { (1, "M", ym, Even(Math.Max(Row(1) + 0.15, 0.75) * U) * 1e3, -1), (2, "P", yp, Even(Row(2) * U + 0.15e-3) * 1e3, 1) })
            {
                string l = t.ToLowerInvariant();
                double gate = gates[k - 1];
                double x = Gate(k, t, y, w, away, gate), edge = w / 2;
                double dl = Die(k, x, y, 1, $"g{l}", $"g{l}3", $"d{l}", $"l{l}");
                var (e, _) = a.Line("LDD" + t, $"l{l}", $"l{l}1", Mm(w * U), w, 1.1, dl, y, 0);
                var (fx, fy, cf) = Feed(t, y, dl, edge, away);
                if (t == "M")
                {
                    a.Line("TLFM", "VDDMI", "vddmv", Mm(0.4 * U), 0.4, 0.55, fx, fy, 270);
                    a.Bias("VVDM", "vddmv", "VDD_M", bias, pads, fx, fy - 0.55, 0.35, [(fx, -2.3), (s.Pin("VDD_M").X, -2.3)]);
                }
                else
                {
                    a.Bias("VVDP", "VDDPI", "VDD_P", bias, pads, fx + 0.1, cf, 0.35, [(s.Pin("VDD_P").X, cf)]);
                    // the peaking's land runs into the combining tee's branch; the main's line comes up into it from below and the output leaves above
                    double tee = 2.7, branch = Math.Max(wl, wo) / 2 + 0.2, ll = s["Ll"] * 1e3, lo = s["Lo"] * 1e3, bend = 1.02 * wl, up = yp - edge - ym, begin = 2.4;
                    // the output goes over the top and down the right side; what is left of the way to its pin is a 50 ohm line
                    double high = Math.Min(2.55, 2.9 - wo / 2), far = 4.2, drop = lo - (high - yp - edge) - (far - tee), end = high - drop, goal = s.Pin("OUT").Y, block = goal + 0.15 + 2 * Chip("0402").Half * 1e3;
                    // the way back to the tee is under the ground land of the output's capacitor, a little off it
                    // down, over, and back up into the tee: the loop is as wide as it may be, and narrower where the line is short for that
                    double right = Math.Clamp((ll - 2 * bend - up + e + tee) / 2, tee + bend, 3.3), dip = (ll - (2 * right - e - tee + up)) / 2;
                    // too short for the dip: straight out, up, and back over the tee
                    bool straight = dip < bend - 1e-6;
                    double level = Math.Min(0.4, Math.Max(end - 0.11 - wl / 2, ym + 2 * bend - (straight ? 0 : dip)));
                    if (straight) right = (ll - up + e + tee) / 2;
                    if (straight && (right < tee + 2 * bend || right > 3.6)) notes.Add($"The combiner line is {ll.ToString("0.00", CultureInfo.InvariantCulture)} mm: its bends at {wl.ToString("0.00", CultureInfo.InvariantCulture)} mm wide need between {(2 * (tee + 2 * bend) - e - tee + up).ToString("0.00", CultureInfo.InvariantCulture)} and {(7.2 - e - tee + up).ToString("0.00", CultureInfo.InvariantCulture)} mm.");
                    // the rise beside it has to stay under the ground land of the output's capacitor
                    if (level + wl / 2 + 0.1 > end + 1e-6) notes.Add($"The combiner line, {ll.ToString("0.00", CultureInfo.InvariantCulture)} mm, and the output line, {lo.ToString("0.00", CultureInfo.InvariantCulture)} mm, do not fit together: the combiner line would lie on the output capacitor's ground.");
                    a.Line("TPN", "lp1", "pn", Mm(w * U), w, tee - branch - e, e, y, 0, deep);
                    a.Put($"MTEE:TEE cn mn pn W1=Wo W2=Wl W3={Mm(w * U)} L1={Mm(w / 2 * U)} L2={Mm(w / 2 * U)} L3={Mm(branch * U)} GroundReference=\"{deep}\"", "TEE", tee, yp + w / 2, 270);
                    double[] legs = straight ? [right - e, level - ym, tee - right, yp - edge - level] : [begin - e, -dip, right - begin, dip + level - ym, tee - right, yp - edge - level];
                    a.Path("TLM", "lm1", "mn", "Wl", wl, e, ym, true, deep, legs);
                    a.Path("TLO", "cn", "o1", "Wo", wo, tee, yp + edge, false, deep, high - yp - edge, far - tee, -drop);
                    if (end - block - 0.1 < 0.05 || drop < 0.05 + wo / 2) notes.Add($"The output line is {lo.ToString("0.00", CultureInfo.InvariantCulture)} mm: its room is {(high - yp - edge + far - tee + wo / 2 + 0.05).ToString("0.00", CultureInfo.InvariantCulture)} to {(high - yp - edge + far - tee + high - block - 0.15).ToString("0.00", CultureInfo.InvariantCulture)} mm.");
                    Out(far, end, block, goal);
                }
            }
        }

        var design = new JsonObject
        {
            ["FormatVersion"] = 1, ["GroundPlaneEnabled"] = true, ["IncludeCapacitance"] = true, ["OvermoldEr"] = 3.8,
            ["ReadoutFrequencyGHz"] = Math.Round(s.Place.Problem.Centre / 1e9, 3), ["OperatingTempC"] = 125, ["Arrays"] = arrays,
        };
        routes.AddRange(a.Routes);
        drawn?.Invoke(a);
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(design.ToJsonString())).TrimEnd('=');
        a.Body.AppendLine($"  wBond:W1 {string.Join(" ", pairs.Select(q => $"{q.Item1} {q.Item2}"))} Design={payload} FixedTemp=no TempStart={N(s.PadTempC)} TempEnd={N(s.PadTempC)}");

        string[] own = [.. s.Letters.Where(c => driver || c != 'D').Select(c => c.ToString())], pins = ["RF", "OUT", .. own.Select(c => "VDD_" + c), .. own.Select(c => "VG_" + c)];
        var values = ValuesOf(s.One).Where(q => q.Name is not ("Ll" or "Lo" or "Hg" or "Hd") && (driver || Regex.IsMatch(a.Body.ToString(), $@"\b{q.Name}\b"))).ToDictionary(q => q.Name, q => N(q.Name[0] == 'W' ? Even(s[q.Name]) : s[q.Name]));
        var b = new StringBuilder();
        foreach (var d in dies.Where(c => c.Role is "die" or "part" && (driver || !c.Name.EndsWith("_driver", StringComparison.Ordinal)))) b.Append(d.Cnl);
        b.AppendLine($"define {name} ({string.Join(" ", pins)})");
        b.AppendLine($"  parameters F={N(s.Place.Problem.Centre)} F0={N(s.Place.Problem.Centre)} Heat=1");
        foreach (var (key, value) in values) b.AppendLine($"  {key}={value}");
        b.Append(a.Body);
        b.AppendLine($"end {name}");
        return new PlacedCell(name, driver ? "product" : "variant", b.ToString(), values)
        {
            Derive = new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. a.Place.Select(q => (JsonNode)q)]), ["view3d"] = driver, ["ports3d"] = "none" }.ToJsonString(),
            Files = new Dictionary<string, string> { [name + ".clay"] = Artwork(s, a, driver) },
            Notes = notes,
            Arrange = Sheets.Of(Rows(a.Place, pairs, driver, s.One), ("RF " + string.Join(" ", own.Select(c => "VG_" + c)), "OUT", string.Join(" ", own.Select(c => "VDD_" + c)), "")),
        };
    }

    /// <summary>The schematic's rows: the driver, the splitter with the main's way, the peaking's way (or one final's), and under them the shunt parts and the bias.</summary>
    private static IEnumerable<string> Rows(List<string> place, List<(string, string)> pairs, bool driver, bool one)
    {
        var names = place.Select(p => p[..p.IndexOf('=')]).ToList();
        string Named(string begins) => string.Join(" ", names.Where(n => n.StartsWith(begins, StringComparison.Ordinal)));
        string[] rows = one ?
        [
            .. driver ? new[] { $"VRF {Named("TLRF")} CDI TLD1 LID LDGD XD1 LDDD CDD" } : [],
            $"{Named("TI")} CBF LGF LDGF XF1 LDDF {Named("TLO")} CBL VOUT",
        ] :
        [
            .. driver ? new[] { "VRF " + Named("TLRF") + " CDI TLD1 LID LDGD XD1 LDDD CDD TI1" } : ["TI1"],
            "TI2 LA TWM CHM TGM1 LGM LDGM XM1 LDDM " + Named("TLM"),
            "LB TWP LLP TGP1 CBP LGP LDGP XP1 LDDP TPN TEE " + Named("TLO") + " CBL VOUT",
        ];
        var used = rows.SelectMany(r => r.Split(' ')).ToHashSet();
        var rest = names.Where(n => !used.Contains(n)).ToList();
        return [.. rows, "W1", .. rest.Chunk(16).Select(c => string.Join(" ", c))];
    }

    /// <summary>What a module's drawn metal is before the parts stand on it: the outline, the grounds with an opening round everything that passes through
    /// them or runs over a deeper one, the bias lines, the pads, and the metal and vias under the dies.</summary>
    private static string Artwork(ModuleSpec s, Sheet a, bool driver)
    {
        static JsonObject L(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
        var m = s.Board.Metals;
        int last = m.Count - 1;
        var shapes = new JsonArray();
        void Rect(double x0, double y0, double x1, double y1, int[]? layer, string? net = null)
        {
            if (layer is null || x1 - x0 < 1e-6 || y1 - y0 < 1e-6) return;
            shapes.Add(new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(x0 * U), ["Y1"] = Nm(y0 * U), ["X2"] = Nm(x1 * U), ["Y2"] = Nm(y1 * U), ["Layer"] = L(layer) });
            if (net is not null)
                shapes.Add(new JsonObject { ["$type"] = "Label", ["X"] = Nm((x0 + 0.02) * U), ["Y"] = Nm((y0 + y1) / 2 * U), ["Text"] = net, ["Height"] = 100000, ["Rotation"] = "R0", ["Style"] = "Regular", ["Font"] = "Sans", ["Layer"] = L(layer) });
        }
        void Ground(double x0, double y0, double x1, double y1, int[] layer, IReadOnlyList<(double X0, double Y0, double X1, double Y1)> holes)
        {
            static JsonArray Ring((double X, double Y)[] r) => new([.. r.SelectMany(q => new[] { Nm(q.X * U), Nm(q.Y * U) }).Select(v => (JsonNode)v)]);
            foreach (var piece in Plane.Of(x0, y0, x1, y1, holes))
            {
                var shape = new JsonObject { ["$type"] = "Poly", ["Xy"] = Ring(piece.Outline), ["Layer"] = L(layer) };
                if (piece.Holes.Count > 0) shape["Holes"] = new JsonArray([.. piece.Holes.Select(h => (JsonNode)Ring(h))]);
                shapes.Add(shape);
            }
        }
        foreach (var q in a.Metal.Where(q => q.Metal == 0)) Rect(q.X - q.W / 2, q.Y - q.H / 2, q.X + q.W / 2, q.Y + q.H / 2, m[0].Layer);
        double w = Width * 1e3 / 2, h = Height * 1e3 / 2;
        Rect(-w, -h, w, h, s.Board.Edge);
        int Metal(string name) => m.Select((q, i) => (q.Name, i)).First(q => q.Name == name).i;
        var lines = Openings(s, a);
        List<(double X0, double Y0, double X1, double Y1)> opened = [.. lines];
        for (int i = 1; i < last; i++)
        {
            bool isBias = last >= 4 && i > 1 && i < last - 1;
            // round a via only in the metals it passes on its way
            List<(double X0, double Y0, double X1, double Y1)> holes = [.. a.Through.Where(q => Metal(q.From) < i && Metal(q.To) > i).Select(q => (q.X - 0.22, q.Y - 0.22, q.X + 0.22, q.Y + 0.22)), .. i < last - 1 ? lines : []];
            if (isBias) foreach (var q in a.Metal.Where(q => q.Metal > 0)) { Rect(q.X - q.W / 2, q.Y - q.H / 2, q.X + q.W / 2, q.Y + q.H / 2, m[i].Layer, q.Net); holes.Add((q.X - q.W / 2 - 0.1, q.Y - q.H / 2 - 0.1, q.X + q.W / 2 + 0.1, q.Y + q.H / 2 + 0.1)); }
            Close(holes, 0.11);
            Ground(-w + 0.1, -h + 0.1, w - 0.1, h - 0.1, m[i].Layer, holes);
            opened.AddRange(holes);
        }
        // the pins, each reached from a via of its own net in it or beside it, and one whole ground pad under the middle
        void Via(double x, double y, int[] layer) => shapes.Add(new JsonObject { ["$type"] = "Via", ["X"] = Nm(x * U), ["Y"] = Nm(y * U), ["PadSize"] = 150000, ["DrillSize"] = 75000, ["Layer"] = L(layer) });
        foreach (var (_, net, x, y) in s.Pins)
        {
            Rect(x - PinSize / 2, y - PinSize / 2, x + PinSize / 2, y + PinSize / 2, m[last].Layer, net == "NC" ? null : net);
            if (net == "GND") foreach (int q in new[] { -1, 1 }) Via(x + q * 0.1, y + q * 0.1, s.Board.Levels[last - 1]);
            foreach (var q in a.Through.Where(q => q.Net == net && Math.Abs(q.X - x) + Math.Abs(q.Y - y) > 1e-6)) Rect(Math.Min(x, q.X) - 0.1, Math.Min(y, q.Y) - 0.1, Math.Max(x, q.X) + 0.1, Math.Max(y, q.Y) + 0.1, m[last].Layer);
        }
        Rect(-PadX, -PadY, PadX, PadY, m[last].Layer);
        // the metal under each die, and bar vias from it to the ground pad, one below the other
        var bars = new List<(double X0, double Y0, double X1, double Y1)>();
        foreach (string pose in a.Place.Where(p => p.StartsWith('X')))
        {
            int k = s.Letters.IndexOf(pose[1]);
            double[] at = [.. pose[(pose.IndexOf('=') + 1)..].Split(',').Take(2).Select(q => double.Parse(q.Replace("mm", ""), CultureInfo.InvariantCulture))];
            double dx = s.DieDepth * 1e3 / 2, dy = DieWidth(s, k) / 2;
            Rect(at[0] - dx - 0.08, at[1] - dy - 0.08, at[0] + dx + 0.08, at[1] + dy + 0.08, m[0].Layer);
            bars.Add((at[0] - dx - 0.1, at[1] - dy - 0.1, at[0] + dx + 0.1, at[1] + dy + 0.1));
            void Bar(double x, double y, double half)
            {
                if (s.Board.Bars.Count == last) foreach (var bar in s.Board.Bars) Rect(x - 0.05, y - half, x + 0.05, y + half, bar);
                else for (double v = -half + 0.1; v <= half - 0.1 + 1e-9; v += 0.25) foreach (var level in s.Board.Levels) Via(x, y + v, level);
            }
            foreach (double x in BarsAt(s)) Bar(at[0] + x, at[1], dy);
            // the second harmonic's capacitor on the same ground, with a bar via of its own
            if (Trap(s, k) is { } trap)
            {
                double x = at[0] - dx - TrapMiddle, y = at[1] + trap.Y, deep = TrapDeep / 2, wide = trap.Wide / 2;
                Rect(x - deep - 0.08, Math.Min(y - wide, at[1] - dy) - 0.08, at[0] - dx, Math.Max(y + wide, at[1] + dy) + 0.08, m[0].Layer);
                bars.Add((x - deep - 0.1, y - wide - 0.1, at[0] - dx, y + wide + 0.1));
                Bar(x, y, wide);
            }
        }
        // the grounds stitched to each other and to the ground pad wherever nothing else passes
        bool Free(double x, double y, IEnumerable<(double X0, double Y0, double X1, double Y1)> of) => !of.Any(q => x > q.X0 - 0.1 && x < q.X1 + 0.1 && y > q.Y0 - 0.1 && y < q.Y1 + 0.1);
        var stitched = new List<(double X, double Y)>();
        for (double x = -4.75; x < 4.8; x += 0.25)
            for (double y = -2.75; y < 2.8; y += 0.25)
            {
                if (!Free(x, y, bars) || stitched.Any(q => Math.Abs(q.X - x) < 0.49 && Math.Abs(q.Y - y) < 0.49)) continue;
                bool under = Math.Abs(x) < PadX - 0.1 && Math.Abs(y) < PadY - 0.1, free = Free(x, y, opened);
                if (!free && !under) continue;
                stitched.Add((x, y));
                if (under) Via(x, y, s.Board.Levels[last - 1]);
                if (free) for (int i = 1; i < last - 1; i++) Via(x, y, s.Board.Levels[i]);
            }
        return new JsonObject { ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 5000, ["AngleMode"] = "AnyAngle", ["Shapes"] = shapes, ["Instances"] = new JsonArray() }.ToJsonString();
    }

    /// <summary>What the grounds above the lower one are open for: the wide lines, which see that one, a height either side, mm.</summary>
    private static List<(double X0, double Y0, double X1, double Y1)> Openings(ModuleSpec s, Sheet a)
    {
        const double air = 0.25;
        List<(double X0, double Y0, double X1, double Y1)> lines = [.. Body(a.Place, a.Body.ToString(), s.One ? 0 : s["Wl"] * 1e3, s["Wo"] * 1e3).Select(r => (r.X0 - air, r.Y0 - air, r.X1 + air, r.Y1 + air))];
        Close(lines, 1.3);
        Close(lines, 1.3);
        return lines;
    }

    /// <summary>What would be left standing between two openings, or an opening and the edge, narrower than <paramref name="least"/> goes with them, mm.</summary>
    private static void Close(List<(double X0, double Y0, double X1, double Y1)> of, double least)
    {
        for (int i = 0; i < of.Count; i++)
        {
            var q = of[i];
            double w = Width * 1e3 / 2, h = Height * 1e3 / 2, e = w - 0.1, f = h - 0.1;
            of[i] = (q.X0 < -e + 0.1 ? -w : q.X0, q.Y0 < -f + 0.1 ? -h : q.Y0, q.X1 > e - 0.1 ? w : q.X1, q.Y1 > f - 0.1 ? h : q.Y1);
        }
        foreach (var (p, q) in of.SelectMany(p => of.Select(q => (p, q))).ToList())
        {
            double y0 = Math.Max(p.Y0, q.Y0), y1 = Math.Min(p.Y1, q.Y1), x0 = Math.Max(p.X0, q.X0), x1 = Math.Min(p.X1, q.X1);
            if (q.X0 - p.X1 is var gx && gx > 0 && gx < least && y1 > y0 + 0.05) of.Add((p.X1, y0, q.X0, y1));
            if (q.Y0 - p.Y1 is var gy && gy > 0 && gy < least && x1 > x0 + 0.05) of.Add((x0, p.Y1, x1, q.Y0));
        }
    }

    /// <summary>The metal of every line that has the lower ground, as boxes, mm.</summary>
    private static IEnumerable<(double X0, double Y0, double X1, double Y1)> Body(List<string> place, string body, double wl, double wo)
    {
        foreach (Match q in Regex.Matches(body, @"^  M(LIN|TEE):(\S+) .*?GroundReference=", RegexOptions.Multiline))
        {
            string pose = place.First(p => p.StartsWith(q.Groups[2].Value + "=", StringComparison.Ordinal));
            double[] at = [.. pose[(pose.IndexOf('=') + 1)..].Split(',').Select(v => double.Parse(v.Replace("mm", ""), CultureInfo.InvariantCulture))];
            var length = Regex.Match(q.Value, @" L=([\d.]+) mm");
            double l = length.Success ? double.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture) : 0.9, w = q.Groups[2].Value.StartsWith("TLM", StringComparison.Ordinal) ? wl : q.Groups[2].Value.StartsWith("TPN", StringComparison.Ordinal) ? 0.9 : wo;
            var (dx, dy) = Sheet.Way(at[2]);
            double x1 = at[0] + dx * l, y1 = at[1] + dy * l, sx = dx == 0 ? w / 2 : w / 2 * 0, sy = dy == 0 ? w / 2 : 0;
            yield return (Math.Min(at[0], x1) - sx, Math.Min(at[1], y1) - sy, Math.Max(at[0], x1) + sx, Math.Max(at[1], y1) + sy);
        }
    }

    /// <summary>The module on its supplies: what the board round it holds, as parts with their loss and inductance. The driver has a probe of its own, so its
    /// share of the supply's power can be told from the final's.</summary>
    private static PlacedCell OnSupplies(ModuleSpec s, PlacedCell product, IReadOnlyList<ModuleRoute> routes, bool driver)
    {
        string name = product.Name + "amp";
        var b = new StringBuilder(product.Cnl);
        var paths = PaPath.Of(s.Letters.Length - 1);
        string[] of = [.. s.Letters.Where(c => driver || c != 'D').Select(c => c.ToString())];
        string Each(string to) => string.Join(" ", of.Select(c => string.Format(CultureInfo.InvariantCulture, to, c)));
        string gates = string.Join(" ", paths.Select(q => "VG" + q.Tag.ToUpperInvariant()));
        b.AppendLine($"define {name} (RF OUT VDD {gates})");
        b.AppendLine($"  parameters F={N(s.Place.Problem.Centre)} Heat=1 Vgd={N(s.Driver.Vgs)}");
        b.AppendLine($"  {product.Name}:XP RF OUT {Each("w{0}").ToLowerInvariant()} {Each("h{0}").ToLowerInvariant()} F=F Heat=Heat");
        foreach (string t in of)
        {
            // the way from each pin to the part it feeds, in series with it: outside the pin here, which is the same to the circuit
            foreach (var (pin, inside, board) in new[] { ("VDD_" + t, "w", "v"), ("VG_" + t, "h", "g") })
            {
                var way = routes.First(q => q.Pin == pin);
                b.AppendLine($"  SRL:{(inside == "w" ? "WD" : "WG")}{t} {board}{t.ToLowerInvariant()} {inside}{t.ToLowerInvariant()} R={N(way.Ohms(s.Board))} L={N(way.Henries(s.Board))}");
            }
            string l = t.ToLowerInvariant(), gate = t == "D" ? "vgd" : "VG" + paths.First(q => q.Upper == t).Tag.ToUpperInvariant();
            // 1 µF at the pad and 10 µF behind it on the board; then the supply's own lead, short and lossy enough to settle within a microsecond:
            // a choke here rings with the 10 µF for longer than the signal lasts, and the supply current then says nothing about the signal
            b.AppendLine($"  SRLC:CS{t} v{l} 0 R=0.01 L=0.3e-9 C=1e-6");
            b.AppendLine($"  SRLC:CB{t} v{l} 0 R=0.01 L=1.2e-9 C=10e-6");
            b.AppendLine($"  L:LCH{t} {(t == "D" ? "vdrv" : "VDD")} c{l} L=3e-9");
            b.AppendLine($"  R:RCH{t} c{l} v{l} R=0.02");
            b.AppendLine($"  SRLC:CG{t} g{l} 0 R=0.01 L=0.3e-9 C=1e-6");
            b.AppendLine($"  R:RG{t} g{l} {gate} R=1");
        }
        if (driver)
        {
            b.AppendLine("  IProbe:IDRV VDD vdrv");
            b.AppendLine("  Vdc:VGD vgd 0 Vdc=Vgd");
        }
        b.AppendLine($"end {name}");
        return new PlacedCell(name, "amplifier", b.ToString(), new Dictionary<string, string>())
        {
            Arrange = Sheets.Of([(driver ? "IDRV " : "") + Each("RCH{0} LCH{0} WD{0}"), "RF XP OUT", (driver ? "VGD " : "") + Each("RG{0} WG{0}")], ("RF", "OUT", "VDD", gates)),
        };
    }
}
