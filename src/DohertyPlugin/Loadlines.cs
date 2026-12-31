// The report's loadlines: each transistor's channel current against its intrinsic drain voltage over one RF cycle, on its own IV curves. The
// voltages are the board bench's own harmonic balance; the current and the curves are the host's evaluation of the same model.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.Doherty.Plugin;

internal static partial class Loadlines
{
    /// <summary>One device at one drive: its loadline at the band's centre, volts and A/mm over the cycle, on the curves under it, and what its channel
    /// drives at f0, 2f0 and 3f0, each over the band.</summary>
    internal sealed record State(double Dbm, double[] V, double[] A, double Mm, double Top, double[] GridV, double[][] Curves, double Lowest, string Held, Complex[][] Loads)
    {
        /// <summary>At the band's centre and f0: the voltage across the channel, what the channel drives into its network, and at the combining node its voltage and the current this device's path brings; no node where the bench has no combining tee.</summary>
        public (Complex V, Complex I, Complex? Node, Complex Into) Phasors { get; init; }
        /// <summary>The device from its terminals to its channel there: its network's lines, their pins, and its capacitances.</summary>
        public JsonObject Device { get; init; } = [];
    }

    internal const int Harmonics = 8;
    private const int Samples = 240;
    /// <summary>The gate voltage between two IV curves, V.</summary>
    public const double Step = 0.5;
    /// <summary>The peaking device counts as off up to this share of its DC current near full power.</summary>
    public const double Off = 0.03;
    /// <summary>How far below the most power there is the near-full-power state stands, dB.</summary>
    public const double Below = 0.5;

    [GeneratedRegex(@"^define \S*_die_(main|peak|driver) .*?ComposedFET:M1 [^\n]*?File=""([^""]+)""([^\n]*)", RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex Fet();
    [GeneratedRegex(@"^RFfreq\s*=")] private static partial Regex Frequency();
    [GeneratedRegex(@"^temp\s*=\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Temperature();
    [GeneratedRegex(@"(\w+)=(\S+)")] private static partial Regex Setting();

    /// <summary>The bench at the band's centre over drive, from which the two drives are picked, or null where the transistors are not fitted models.</summary>
    public static string? Bench(string cnl, double f0) => Fet().Matches(cnl).Select(m => m.Groups[1].Value).Where(n => n != "driver").Distinct().Count() < 2 ? null
        : With(cnl, f0, 5, "analysis SWD type=parametric_sweep Var=vn Start=0.05 Stop=1.6 Step=0.025 Inner=HB1");

    // drives from the one to the other: each starts from the solution before, and one jump between them does not always converge
    private const int Walk = 8;

    /// <summary>The bench from the one drive to the other, over the band.</summary>
    public static string Bench(string cnl, double[] fs, double off, double full) => With(cnl, fs[fs.Length / 2], Harmonics,
        $"analysis SWD type=parametric_sweep Var=vn Start={N(off)} Stop={N(full)} Step={N((full - off) / Walk)} Inner=HB1",
        $"analysis SWF type=parametric_sweep Var=RFfreq Start={N(fs[0])} Stop={N(fs[^1])} Step={N((fs[^1] - fs[0]) / (fs.Length - 1))} Inner=SWD");

    /// <summary>The combining tee with a probe in each device's arm.</summary>
    [GeneratedRegex(@"(?m)^  (MTEE:TEE) mn cn pn (.*)$")]
    private static partial Regex Tee();

    private static string With(string cnl, double f0, int harmonics, params string[] sweeps)
        => string.Join('\n', Tee().Replace(cnl, "  IProbe:INODEM mn mnode\n  IProbe:INODEP pn pnode\n  $1 mnode cn pnode $2").TrimEnd('\n').Split('\n').Where(l => !l.StartsWith("analysis SW", StringComparison.Ordinal) && (!l.StartsWith("measure ", StringComparison.Ordinal) || l.StartsWith("measure Pout_W", StringComparison.Ordinal)))
            .Select(l => Frequency().IsMatch(l) ? $"RFfreq = {N(f0)}"
                : l.StartsWith("analysis HB1", StringComparison.Ordinal) ? string.Join('\n', [$"analysis HB1 type=hb Tone=RFfreq MaxHarm={harmonics} FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary", .. sweeps]) : l)) + "\n";

    /// <summary>The temperature the bench holds a die at, °C: its own, or the one all have.</summary>
    /// <param name="die"><c>main</c>, <c>peak</c> or <c>driver</c>.</param>
    public static double DieC(string cnl, string die = "main") => Regex.Match(cnl, $@"(?m)^T{die}\s*=\s*(\S+)") is { Success: true } own && Number(own) is { } c ? c
        : Temperature().Match(cnl) is { Success: true } m && Number(m) is { } t ? t : 100;
    /// <summary>Main's and peaking's in words.</summary>
    public static string DiesSaid(string cnl) => DieC(cnl) is var m && DieC(cnl, "peak") is var p && m == p ? $"{m:0} °C" : $"{m:0} °C (main) and {p:0} °C (peaking)";
    private static double? Number(Match m) => double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) ? t : null;

    /// <summary>The highest drive with the peaking device off, and the one near full power.</summary>
    internal static (int Off, int Full) Drives(double[] pout, double[] peakingDc)
    {
        double Db(int i) => 10 * Math.Log10(pout[i] / pout.Max());
        int[] ran = [.. Enumerable.Range(0, Array.IndexOf(pout, pout.Max()) + 1).Where(i => double.IsFinite(pout[i]))];    // a drive that did not converge is no drive to show
        int full = ran.MinBy(i => Math.Abs(Db(i) + Below));
        return (ran.TakeWhile(i => i == ran[0] || i <= full && peakingDc[i] <= Off * peakingDc[full]).Last(), full);
    }

    /// <summary>The two drives, as the source's own setting, from the run over drive.</summary>
    public static (double Off, double Full) Pick(Npy npy)
    {
        string drain = npy.Rows("I").First(l => l.EndsWith(".XP1.M1.core:di", StringComparison.Ordinal));
        double[] pout = npy.Reals("Pout_W").Values, vn = npy.Last("Pout_W");
        var (off, full) = Drives(pout, [.. Enumerable.Range(0, pout.Length).Select(p => npy.At("I", p, drain, 0).Real)]);
        return (vn[off], vn[full]);
    }

    /// <summary>The main device with the peaking device off and near full power, and the peaking device near full power, from the run at those two drives;
    /// then the driver's at the same two, where the bench has one: its load is what the final stage's input is while its own load is modulated.</summary>
    /// <param name="bands">How many frequencies the run has.</param>
    public static State[] Of(string cnl, Npy npy, int bands, Func<JsonObject, JsonObject> ask)
    {
        var fets = Fet().Matches(cnl).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First());
        double[] pout = npy.Reals("Pout_W").Values;
        string[] nets = npy.Rows("V");
        Complex[] Between(int point, string die, string net)
        {
            string Name(string n) => nets.First(l => l.EndsWith($".X{die}1.M1.{n}", StringComparison.Ordinal));
            return [.. Enumerable.Range(0, Harmonics + 1).Select(k => npy.At("V", point, Name(net), k) - npy.At("V", point, Name("si"), k))];
        }
        double[] Wave(Complex[] h) => [.. Enumerable.Range(0, Samples).Select(s => h[0].Real + Enumerable.Range(1, Harmonics).Sum(k => (h[k] * Complex.FromPolarCoordinates(1, 2 * Math.PI * k * s / Samples)).Real))];
        // a point of the run: the frequency, then the drive, the first or the last
        int drives = pout.Length / bands;
        int At(int f, bool full) => drives * f + (full ? drives - 1 : 0);
        (string Die, bool Full)[] states = [("M", false), ("M", true), ("P", true), .. fets.ContainsKey("driver") ? new[] { ("D", false), ("D", true) } : []];
        double most = states.Max(q => Wave(Between(At(bands / 2, q.Full), q.Die, "di")).Max());
        double[] grid = [.. Enumerable.Range(0, (int)Math.Ceiling(most / 10) * 10 + 1).Select(v => (double)v)];

        // a device's plots all have the same curves, up to the most its gate reaches in any of them
        var tops = states.GroupBy(q => q.Die).ToDictionary(g => g.Key, g => Step * Math.Ceiling(g.Max(q => Wave(Between(At(bands / 2, q.Full), q.Die, "gi")).Max()) / Step));

        return [.. states.Select(q =>
        {
            var fet = fets[q.Die switch { "M" => "main", "P" => "peak", _ => "driver" }];
            var set = new JsonObject();
            // what the run itself sets by a variable is whether the dies heat themselves, and here they are at the bench's temperature
            foreach (Match m in Setting().Matches(fet.Groups[3].Value)) if (m.Groups[1].Value is not ("SelfHeating" or "Temp")) set[m.Groups[1].Value] = m.Groups[2].Value;
            State? centre = null;
            // the combining tee's cell, wherever it is
            string? tee = npy.Rows("I").FirstOrDefault(l => l.EndsWith(".INODEM", StringComparison.Ordinal))?[..^"INODEM".Length];
            var loads = Enumerable.Range(1, 3).Select(_ => new Complex[bands]).ToArray();
            for (int f = 0; f < bands; f++)
            {
                int point = At(f, q.Full);
                var volts = Between(point, q.Die, "di");
                double[] g = Wave(Between(point, q.Die, "gi")), v = Wave(volts);
                double top = tops[q.Die];
                var call = new JsonObject { ["call"] = "deviceCurrent", ["model"] = fet.Groups[2].Value, ["params"] = set.DeepClone(), ["tempC"] = DieC(cnl, q.Die switch { "M" => "main", "P" => "peak", _ => "driver" }), ["vgs"] = Numbers(g), ["vds"] = Numbers(v) };
                bool drawn = f == bands / 2;
                if (drawn) call["network"] = true;
                if (drawn) call["grid"] = new JsonObject { ["vgs"] = Numbers([.. Enumerable.Range(0, 24).Select(k => top - k * Step)]), ["vds"] = Numbers(grid) };
                var r = ask(call);
                if ((string?)r["error"] is { } error) throw new FormatException(error);
                double mm = (double)r["periphery"]! * 1e3;
                double[] A(JsonNode n) => [.. n.AsArray().Select(x => x is null ? double.NaN : (double)x / mm)];
                double[] i = A(r["current"]!);
                // the channel is a current source: what it drives is −V/I, harmonic by harmonic
                for (int k = 1; k <= 3; k++)
                    loads[k - 1][f] = -volts[k] / (mm * i.Select((x, s) => x * Complex.FromPolarCoordinates(2.0 / Samples, -2 * Math.PI * k * s / Samples)).Aggregate(Complex.Zero, (a, b) => a + b));
                if (!drawn) continue;
                double[][] curves = [.. r["grid"]!.AsArray().Select(c => A(c!)).TakeWhile(c => c.Max() > 0.01)];
                string held = string.Join(", ", (r["held"] as JsonObject ?? []).Select(h => $"{((double)h.Value!).ToString("0", CultureInfo.InvariantCulture)} V"));
                centre = new State(10 * Math.Log10(pout[point] * 1000), v, i, mm, top, grid, curves, top - (curves.Length - 1) * Step, held, loads)
                {
                    Phasors = (volts[1], volts[1] / loads[0][f], tee is not null && nets.FirstOrDefault(l => l == tee + "cn") is { } cn ? npy.At("V", point, cn, 1) : null,
                        tee is not null && npy.Rows("I").FirstOrDefault(l => l == $"{tee}INODE{q.Die}") is { } arm ? npy.At("I", point, arm, 1) : 0),
                    Device = new JsonObject { ["network"] = r["network"]!.DeepClone(), ["pins"] = r["pins"]!.DeepClone(), ["capacitance"] = r["capacitance"]!.DeepClone() },
                };
            }
            return centre!;
        })];
    }

    private static JsonArray Numbers(double[] v) => new([.. v.Select(x => (JsonNode?)x)]);
    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
