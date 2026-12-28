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
    private static (string Path, double M)? _finger;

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
            double m = 0;
            try { m = ModelInfo.Read(inp.Model).UnitWidthUm * 1e-6; }
            catch (Exception e) when (e is IOException or FormatException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
            _finger = f = (inp.Model, m);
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

    /// <summary>The board's temperature for the design, and where they are asked for from the heat sink, the dies' and the wire feet's: to 5 °C, so that a
    /// small change of the design does not make every simulation of it stale.</summary>
    public static void Settle(Inputs inp, Heavy h)
    {
        if (Estimate(inp, h) is not { } w || Of(inp, h, w.Main, w.Peaking) is not { } m) return;
        var t = m.At(inp.SinkC);
        inp.BoardTempC = Math.Round(t.BoardC);
        if (!inp.DieFromSink) return;
        inp.DieTempC = 5 * Math.Round(t.DieC.Max() / 5);
        inp.PadTempC = 5 * Math.Round(t.PadC.Max() / 5);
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
