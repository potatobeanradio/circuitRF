// What the dies, the bond wires' feet, the flange's solder and the board are at, from the heat sink's temperature and the dies' heat
// (src/Doherty/FlangeThermal.cs). The limit is on the hottest point of the solder between the package's flange and the heat sink.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static class Temperatures
{
    public const double RoomC = 25;
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    private static (string Key, FlangeThermal Model)? _last;
    private static (string Path, double M, double MostC)? _finger;

    /// <summary>The flange with <paramref name="main"/> and <paramref name="peaking"/> watts in its dies; null for a package with no flange.</summary>
    public static FlangeThermal? Of(Inputs inp, Heavy h, double main, double peaking)
    {
        if (Networks.OnFlange(inp, h) is not { } on) return null;
        double finger = Finger(inp);
        var (mw, md, pad) = PackagedPlacement.Heated(on.Main, finger);
        var (pw, pd, _) = PackagedPlacement.Heated(on.Peaking, finger);
        bool silicon = inp.ProcessName == "Typed" && inp.Density < 2.5;   // the die technology's own test
        var stack = new FlangeStack
        {
            X = on.Flange.X, Y = on.Flange.Y, FlangeThick = on.Flange.Thick, FlangeK = on.Flange.K, SolderThick = inp.SolderUm * 1e-6, SolderK = inp.SolderK,
            SinkThick = inp.SinkMm * 1e-3, SinkK = inp.SinkMetal == "aluminium" ? 240 : 393, DieThick = inp.DieThick, DieK = silicon ? FlangeThermal.SiliconK : FlangeThermal.SiliconCarbideK,
        };
        HeatStrip[] dies = [new(on.Main.X, on.Main.Y, mw, md, main), new(on.Peaking.X, on.Peaking.Y, pw, pd, peaking)];
        string key = string.Join("|", stack with { DieK = FlangeThermal.SiliconK }, silicon, pad, dies[0], dies[1]);
        if (_last is not { } l || l.Key != key) _last = l = (key, new FlangeThermal(stack, dies, pad));
        return l.Model;
    }

    /// <summary>A gate finger's length, m, from the model; 0 with none.</summary>
    private static double Finger(Inputs inp)
    {
        if (inp.Model.Length == 0) return 0;
        if (_finger is not { } f || f.Path != inp.Model)
        {
            double m = 0, most = double.PositiveInfinity;
            try { var info = ModelInfo.Read(inp.Model); (m, most) = (info.UnitWidthUm * 1e-6, info.MostC); }
            catch (Exception e) when (e is IOException or FormatException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            _finger = f = (inp.Model, m, most);
        }
        return f.M;
    }

    /// <summary>The dies' heat before anything is simulated, W, main then peaking: the efficiency ledger's at the average power, shared as the ideal
    /// amplifier shares it.</summary>
    public static (double Main, double Peaking)? Estimate(Inputs inp, Heavy h)
    {
        if (h.Heat.Length != 2 || !(h.Heat.Sum() > 0) || !(h.FinalEfficiency > 0)) return null;
        double all = Math.Max(h.Heat.Sum(), inp.AveragePower * (1 / h.FinalEfficiency - Math.Pow(10, inp.LossDb / 10)));
        return (h.Heat[0] / h.Heat.Sum() * all, h.Heat[1] / h.Heat.Sum() * all);
    }

    /// <summary>What was measured of the design's heat, as <see cref="DieHeatStep"/> left it; null for none, or of another design.</summary>
    private static double[]? Measured(Inputs inp, Heavy h, JsonNode? state) =>
        state?["dieHeat"] is JsonObject o && (string?)o["key"] == Key(inp, h) && o["watts"] is JsonArray w ? [.. w.Select(q => (double)q!)] : null;

    /// <summary>What the dies' heat depends on, but for what a tuning changes: that moves it by little, and is seen when the heat is measured again.</summary>
    internal static string Key(Inputs inp, Heavy h) => string.Join("|", inp.Package.Trim(), Path.GetFileName(inp.Model), F(h.First.MainMm, "R"), F(h.First.MainMm * Architecture.AlphaOf(inp.Architecture), "R"), F(inp.DrvMm, "R"),
        F(inp.MainVdd, "R"), F(inp.AveragePower, "R"), F(inp.Distribution.PaprDb, "R"), inp.TempAt);

    /// <summary>Each die's temperature, main, peaking and driver, and the hottest wire foot's, °C, with these watts in them and the sink at <paramref name="sinkC"/>:
    /// below the flange's solder, at the underside of the board, or at the module's pad. Null for a package nothing is known of.</summary>
    internal static (double[] Die, double Feet)? Dies(Inputs inp, Heavy h, Phase4 p4, double[] w, double sinkC)
    {
        if (ModuleStep.On(inp))
        {
            if (Bars(inp, p4) is not { } m) return null;
            var (die, feet) = m.Temperatures([w[2], w[0], w[1]], sinkC, FlangeThermal.SiliconCarbideK);
            return ([die[1], die[2], die[0]], feet.Max());
        }
        var t = (Of(inp, h, w[0], w[1]) ?? Leadless(inp, h, w[0], w[1]))?.At(sinkC);
        return t is null ? null : ([t.DieC[0], t.DieC[1], t.DieC[0]], t.PadC.Max());
    }

    private static FlangeThermal? Leadless(Inputs inp, Heavy h, double main, double peaking)
    {
        if (Networks.OnPad(inp, h) is not { } on) return null;
        double finger = Finger(inp);
        var (mw, md, pad) = PackagedPlacement.Heated(on.Main, finger);
        var (pw, pd, _) = PackagedPlacement.Heated(on.Peaking, finger);
        var stack = FlangeThermal.Leadless(on.X, on.Y, on.Board, on.Holes, PadVias.Drill, PadVias.Wall, inp.Coin) with { SolderThick = inp.SolderUm * 1e-6, SolderK = inp.SolderK, DieThick = inp.DieThick };
        HeatStrip[] dies = [new(on.Main.X, on.Main.Y, mw, md, main), new(on.Peaking.X, on.Peaking.Y, pw, pd, peaking)];
        string key = string.Join("|", stack with { DieK = FlangeThermal.SiliconK }, pad, dies[0], dies[1]);
        if (_last is not { } l || l.Key != key) _last = l = (key, new FlangeThermal(stack, dies, pad));
        return l.Model;
    }

    private static (string Key, BarThermal Model)? _bars;

    private static BarThermal? Bars(Inputs inp, Phase4 p4)
    {
        if (inp.PcbTechnology is not { } tech || ModelStep.Placed(inp, p4.Design.Main.Mm, p4.Design.Peaking.Mm) is not { } models) return null;
        try
        {
            var place = new PlaceSpec { Name = "T", Problem = p4.Design.Problem(), Output = p4.Design, Frequencies = [p4.Design.Centre], Drives = [1], Models = models };
            var dies = DohertyModule.Heated(ModuleStep.Spec(inp, place), Finger(inp), out double past);
            var layers = ModuleStep.Layers(tech);
            string key = string.Join("|", dies.Select(d => $"{d with { Bars = [] }}{string.Join(",", d.Bars)}")) + string.Join(",", layers) + F(inp.DieThick, "R");
            if (_bars is not { } b || b.Key != key) _bars = b = (key, new BarThermal(layers, dies, inp.DieThick, past));
            return b.Model;
        }
        catch (ArgumentException) { return null; }      // no module can be drawn of the settings, which the page says elsewhere
    }

    /// <summary>The board's temperature for the design, and with the dies in own heat theirs and the wire feet's: from the heat measured, or where none was yet from the
    /// estimate and then to 5 °C.</summary>
    public static void Settle(Inputs inp, Heavy h, Phase4 p4, JsonNode? state)
    {
        double[]? w = Watts(inp, h, state, out bool measured);
        if (w is null) return;
        if (Of(inp, h, w[0], w[1]) is { } flange) inp.BoardTempC = Math.Round(flange.At(inp.SinkC).BoardC);
        if (!inp.OwnHeat || Dies(inp, h, p4, w, inp.SinkC) is not { } t) return;
        double to = measured ? 1 : 5;
        inp.DieC = [.. t.Die.Select(c => to * Math.Round(c / to))];
        inp.PadTempC = to * Math.Round(t.Feet / to);
    }

    /// <summary>The dies' heat, W, main, peaking and driver: as measured, or estimated.</summary>
    internal static double[]? Watts(Inputs inp, Heavy h, JsonNode? state, out bool measured)
    {
        measured = Measured(inp, h, state) is not null;
        // a driver makes about a twenty-fifth of the output at a quarter's efficiency
        return Measured(inp, h, state) ?? (Estimate(inp, h) is { } e ? [e.Main, e.Peaking, inp.Lineup ? 0.12 * inp.AveragePower : 0] : null);
    }

    /// <summary>Where the heat sink's temperature holds, in words.</summary>
    internal static string SinkAt(Inputs inp) => ModuleStep.On(inp) ? "module's pad" : Networks.Leadless ? "underside of the board" : "heat sink";

    /// <summary>The page's line of the dies' temperatures, and what is wrong with them.</summary>
    public static (string Said, string? Past, string? Warning)? Line(Inputs inp, Heavy h, Phase4 p4, JsonNode? state)
    {
        if (Watts(inp, h, state, out bool measured) is not { } w || Dies(inp, h, p4, w, inp.SinkC) is not { } t) return null;
        string[] names = ["Main", "Peaking", "Driver"];
        int n = inp.Lineup ? 3 : 2;
        string from = $"{string.Join(" + ", w.Take(n).Select(q => F(q, "0.0")))} W, {(measured ? (bool?)state!["dieHeat"]!["settled"] == false ? "simulated, not settled in 4 rounds" : "simulated" : "estimated: press Find temperatures")}; {SinkAt(inp)} {F(inp.SinkC, "0")} °C";
        double most = Limit(inp);
        int hot = Enumerable.Range(0, n).MaxBy(k => inp.DieC[k]), off = Enumerable.Range(0, n).MaxBy(k => Math.Abs(t.Die[k] - inp.DieC[k]));
        return ($"Dies: {inp.DiesSaid}, {(inp.OwnHeat ? "from their own heat" : "typed")}\n{(inp.OwnHeat ? "" : $"Own heat: {string.Join(", ", names.Take(n).Select((q, k) => $"{q.ToLowerInvariant()} {F(t.Die[k], "0")} °C"))}\n")}Heat {from}",
            inp.DieC[hot] > most + 0.5 ? $"{names[hot]} die {F(inp.DieC[hot], "0")} °C, past the model's {F(most, "0")}." : null,
            !inp.OwnHeat && Math.Abs(t.Die[off] - inp.DieC[off]) > 25 ? $"{names[off]} die typed at {F(inp.DieC[off], "0")} °C; its own heat makes it {F(t.Die[off], "0")} °C." : null);
    }

    /// <summary>The highest temperature the transistor's model has a law for, °C.</summary>
    internal static double Limit(Inputs inp)
    {
        Finger(inp);
        return _finger is { } f && f.Path == inp.Model ? f.MostC : double.PositiveInfinity;
    }

    private static readonly string[] Rows = ["Heat sink", "Solder, hottest", "Flange top", "Main die", "Peaking die", "Wire feet", "Board"];
    private static double[] Values(FlangeTemperatures t) => [t.SinkC, t.SolderC, t.FlangeC, t.DieC[0], t.DieC[1], t.PadC.Max(), t.BoardC];

    /// <summary>Every temperature, a row each, with the heat sink at room, hot, and as hot as the solder allows, that one rounded down.</summary>
    public static string[][] Table(Inputs inp, FlangeThermal m)
    {
        double[][] at = [.. new[] { RoomC, inp.SinkC, m.MostSink(inp.SolderLimitC) }.Select(c => Values(m.At(c)))];
        return [.. Rows.Select((r, i) => (string[])[r, .. at.Select(v => F(i == 0 ? Math.Floor(v[0]) : v[i], "0"))])];
    }

    /// <summary>The panel's: the same from the estimated heat, and what is wrong when the solder is over its limit.</summary>
    public static (JsonObject Table, string? Problem)? Readout(Inputs inp, Heavy h)
    {
        if (Estimate(inp, h) is not { } w || Of(inp, h, w.Main, w.Peaking) is not { } m) return null;
        double solder = m.At(inp.SinkC).SolderC;
        return (Designer.Table(["Estimate, °C", "Room", "Hot", "At limit"], ["", "", "", ""], [.. Table(inp, m), ["Heat, W", $"{F(w.Main, "0")} + {F(w.Peaking, "0")}", "", ""]]),
            solder > inp.SolderLimitC ? $"Flange solder {F(solder, "0")} °C, over {F(inp.SolderLimitC, "0")} °C: heat sink at most {F(Math.Floor(m.MostSink(inp.SolderLimitC)), "0")} °C." : null);
    }
}
