// Rematch on 3D for a laminate module: its chips and gate voltages, tuned on the solved metal until it reads what it read on circuit models. Nothing is solved
// again: every trial is a harmonic-balance run with the solve in it, and a whole generation of trials is one netlist swept over the trial's number.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class ModuleStep
{
    /// <summary>What a drive-up reads at one frequency: efficiency over the signal, of all it draws; peak power, dB; gain at the average power, dB; and how much that gain
    /// moves over drive, dB rms; and how far the gain falls from its highest to small signal, dB. A main gate nearer to pinch-off gives that away: the efficiency likes it and
    /// one tone at the average does not show it, but a signal passes through there all the time, and a fall of 9 dB instead of 2 costs a linearizer about 5 dB.</summary>
    private readonly record struct Reads(double Efficiency, double Peak, double Gain, double Ripple, double Fall);

    private const int Trials = 16, Generations = 26;

    // close where the signal is: these give the efficiency over the signal of the placed bench's 32 within 0.01 points; as many at even steps read it 1 to 3 points low, a solved module's less than the circuit's. The first is small signal, for the fall alone
    private const string Drives = "0.004,0.05,0.1,0.15,0.2,0.25,0.3,0.35,0.4,0.5,0.6,0.75,0.95,1.25,1.6";

    /// <summary>How far under the goals a run is, each in units of what would be noticed: a point of efficiency, 0.3 dB of peak power, 0.7 dB of gain.</summary>
    private static double[] Misses(Reads now, Reads goal) =>
        [(goal.Efficiency - now.Efficiency) / 0.01, (goal.Peak - now.Peak) / 0.3, (goal.Gain - now.Gain) / 0.7, 0.5 * (now.Ripple - Math.Max(goal.Ripple, 0.35)) / 0.2, now.Fall - Math.Max(goal.Fall, 3)];

    /// <summary>A miss as the search adds it up, squared: the third power, so that the worst of them counts most, and smooth where the goal is met.</summary>
    private static double Weighed(double miss) => Math.Pow(0.15 * Math.Log(1 + Math.Exp(Math.Clamp(miss / 0.15, -50, 500))), 1.5);

    /// <summary>One netlist of several trials: each value that differs is chosen by the trial's number, and the sweep over it goes around the others, side by side.</summary>
    internal static string Together(string cnl, IReadOnlyList<IReadOnlyDictionary<string, double>> trials)
    {
        string Chosen(string name) => trials.Select(t => t[name]).Distinct().Count() == 1 ? F(trials[0][name], "R")
            : string.Concat(trials.SkipLast(1).Select((t, i) => $"if(trial=={i},{F(t[name], "R")},")) + F(trials[^1][name], "R") + new string(')', trials.Count - 1);
        foreach (string name in trials[0].Keys)
            cnl = name switch
            {
                "Vgm" or "Vgp" or "Vgf" when name switch { "Vgm" => "Vg_main", "Vgp" => "Vg_peak", _ => "Vg_final" } is var gate => Regex.Replace(cnl, $@"(?m)^{gate}=\S+", _ => $"{gate}={Chosen(name)}"),
                "Vgd" => Regex.Replace(cnl, @"(?m)(?<=^  parameters .*\bVgd=)\S+", _ => Chosen(name)),
                _ => Regex.Replace(cnl, $@"(?m)^  {name}=\S+$", _ => $"  {name}={Chosen(name)}"),
            };
        return Regex.Replace(cnl, @"(?m)^(?=RFfreq=)", "trial=0\n").TrimEnd() + $"\nanalysis SWT type=parametric_sweep Var=trial Start=0 Stop={trials.Count - 1} Step=1 Inner=SWF\n";
    }

    /// <summary>The Rematch button: the final stage by least squares, then by a covariance search, then the final and the line-up together. The values go to the panel; the
    /// state keeps the goals, which are what the circuit read at the first rematch, until the design they were read from changes.</summary>
    public static JsonObject? Rematch(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        const string Button = "Rematch on 3D";
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (Designer.Host is null || Designer.Staging is null) return No($"{Button} works inside circuitRF.");
        var p4 = Networks.Compute(inp, h, state);
        var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
        if (EmStep.OnSolved(inp, p4, place, state) is not { } on) return No("Place the module and run 3D EM first.");

        bool one = inp.OnePath;
        var own = PaModule.ValuesOf(one);
        var values = own.ToDictionary(v => v.Name, v => inp.ModuleParts.FirstOrDefault(q => q.Part == v.Name) is { Part: not null } typed ? typed.Value * Unit(v.Name) : v.Start);
        string name = CircuitStep.Name(inp);
        double low = p4.Spec.Low, high = p4.Spec.High, average = inp.AveragePower;
        double[] band = [low, (low + high) / 2, high];
        string Bench(bool whole)
        {
            string cell = (whole ? PaModule.Product(name) : PaModule.Final(name)) + "_driveup";
            // as far past full drive as the placed bench goes: at 1.15 a solved module may be 0.2 dB short of the most it gives, and the search would buy that with efficiency
            return Regex.Replace(PaModule.Cells(Spec(inp, place, values)).First(c => c.Name == cell).Cnl, @"(?m)^analysis (\w+) .*$", m => m.Groups[1].Value switch
            {
                "HB1" => "analysis HB1 type=hb Tone=RFfreq MaxHarm=6 FFTOverSample=2 Tol=1e-5 DriveStepping=IfNecessary",
                "SWD" => $"analysis SWD type=parametric_sweep Var=vn Values=\"{Drives}\" Inner=HB1",
                _ => $"analysis SWF type=parametric_sweep Var=RFfreq Start={F(low, "R")} Stop={F(high, "R")} Step={F((high - low) / 2, "R")} Inner=SWD",
            });
        }
        // a solve has no data above its last harmonic: the placed bench on it stops there, so this does
        string[] circuit = [Bench(false), Bench(true)], solved = [.. circuit.Select(c => on(c).Replace("MaxHarm=6", $"MaxHarm={EmStep.Harmonics(p4)}"))];
        double driver = double.Parse(Regex.Match(circuit[1], @"\bVgd=(-?[\d.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        // what moves: a chip by 5 % a step, a gate by a twentieth of its range; the metal, the wires and the resistors stay
        var free = new List<ModuleValue>();
        foreach (string part in (string[])[.. FinalsOf(one).Except(Lines), .. one ? (string[])[] : ["Cwm"], "Cbl"]) free.Add(own.First(v => v.Name == part));
        void Gate(string part, double at, double by) { values[part] = at; free.Add(new(part, "", at, at - by, at + by, "V")); }
        foreach (var (k, q) in inp.Paths.Index()) Gate(GatesOf(one)[k], q.Vgs, k == 0 ? 0.2 : 0.4);
        int finals = free.Count;
        foreach (string part in Drivers) free.Add(own.First(v => v.Name == part));
        Gate("Vgd", driver, 0.15);
        double Moved(int k, double steps) => Math.Clamp(free[k].Unit == "V" ? values[free[k].Name] + steps * (free[k].High - free[k].Low) / 20 : values[free[k].Name] * Math.Pow(1.05, steps), free[k].Low, free[k].High);
        Dictionary<string, double> At(double[] x) => free.Select((v, k) => (v.Name, Value: Moved(k, x[k]))).ToDictionary(q => q.Name, q => q.Value);

        // each trial's reads at the three frequencies; null for one that did not solve
        Reads[]?[] Run(string bench, IReadOnlyList<Dictionary<string, double>> trials)
        {
            if (Designer.Cancelled()) throw new OperationCanceledException();
            var asked = trials.Count > 1 ? trials : [trials[0], trials[0]];
            var quiet = new JsonArray();
            var npy = TuneStep.Run(inp, id, Together(bench, asked), "pa-rematch", quiet, Button, partial: true);
            if (Designer.Cancelled()) throw new OperationCanceledException();
            if (npy is null) return new Reads[trials.Count][];
            double[] p = npy.Reals("Pout_W").Values, dc = npy.Reals("Pdc_W").Values, g = npy.Reals("Gain_dB").Values;
            int n = p.Length / asked.Count / band.Length;
            return [.. trials.Select((_, t) =>
            {
                var r = new Reads[band.Length];
                for (int f = 0; f < band.Length; f++)
                {
                    var part = ((t * band.Length + f) * n)..((t * band.Length + f + 1) * n);
                    if (Solved(p[part], dc[part], g[part]) is not { } ok || ok.P.Max() <= average) return null;
                    r[f] = Read(ok.P, ok.Dc, ok.G, average, inp.Distribution);
                }
                return r;
            })];
        }

        double[] x = new double[free.Count];
        string key = string.Join("|", new[] { low, high, average, inp.Vdd, inp.ModuleDrive }.Select(v => F(v, "R"))) + "|" + Drives;
        Reads[][] goals;
        if (state?["module"]?["goals"] is JsonArray kept && (string?)state["module"]!["goalsFor"] == key)
            goals = [.. kept.Select(b => (Reads[])[.. b!.AsArray().Select(r => new Reads((double)r![0]!, (double)r[1]!, (double)r[2]!, (double)r[3]!, (double)r[4]!))])];
        else
        {
            Designer.Say($"{Button}: the goals, on the circuit", 0);
            var read = circuit.Select(b => Run(b, [At(x)])[0]).ToArray();
            if (read.Any(r => r is null)) return No("The module did not simulate on the circuit.");
            goals = [.. read.Select(r => r!)];
        }

        double[]? Residuals(params (Reads[]? Now, Reads[] Goal)[] runs) => runs.Any(r => r.Now is null) ? null
            : [.. runs.SelectMany(r => r.Now!.Zip(r.Goal, Misses).SelectMany(m => m.Select(Weighed)))];
        double[]?[] Score(IReadOnlyList<double[]> trials, bool both)
        {
            Dictionary<string, double>[] sets = [.. trials.Select(At)];
            var final = Run(solved[0], sets);
            var whole = both ? Run(solved[1], sets) : null;
            return [.. trials.Select((_, t) => whole is null ? Residuals((final[t], goals[0])) : Residuals((final[t], goals[0]), (whole[t], goals[1])))];
        }
        static double Cost(double[]? r) => r is null ? double.PositiveInfinity : r.Sum(v => v * v);

        // least squares: every value a step to its side in one run, then four lengths of the step they ask for in another
        void Descend(int count, int steps, bool both, double from, double to)
        {
            var r = Score([x], both)[0];
            double damp = 0.03;
            for (int step = 0; step < steps; step++)
            {
                Designer.Say($"{Button}: {(both ? "line-up and final" : "final stage")}, step {step + 1} of {steps}", from + (to - from) * step / steps);
                double[][] beside = [.. Enumerable.Range(0, count).Select(k => { var y = (double[])x.Clone(); y[k] += Moved(k, x[k] + 1) != Moved(k, x[k]) ? 1 : -1; return y; })];
                var moved = Score(beside, both);
                r ??= moved.FirstOrDefault(m => m is not null);
                if (r is null) return;
                var j = new double[r.Length, count];
                for (int k = 0; k < count; k++)
                    for (int i = 0; i < r.Length && moved[k] is not null; i++) j[i, k] = (moved[k]![i] - r[i]) * (beside[k][k] - x[k]);
                double[] damps = [0.1 * damp, damp, 10 * damp, 100 * damp];
                double[][] tried = [.. damps.Select(m => { var d = Step(j, r, m); return (double[])[.. x.Select((v, k) => k < count ? Inside(k, v + Math.Clamp(d[k], -6, 6)) : v)]; })];
                var got = Score(tried, both);
                int best = Enumerable.Range(0, got.Length).MinBy(i => Cost(got[i]));
                if (!(Cost(got[best]) < 0.995 * Cost(r))) { if (damp > 3) return; damp *= 100; continue; }
                (x, r, damp) = (tried[best], got[best], Math.Clamp(damps[best], 1e-4, 10));
            }
        }
        // a step count that asks for more than the value may have is the one that reaches its limit
        double Inside(int k, double steps)
        {
            var v = free[k];
            double Of(double at) => v.Unit == "V" ? (at - values[v.Name]) * 20 / (v.High - v.Low) : Math.Log(at / values[v.Name]) / Math.Log(1.05);
            return Math.Clamp(steps, Of(v.Low), Of(v.High));
        }
        void Search(int count, int generations, double from, double to)
        {
            var search = new CovarianceSearch(x[..count], 1.2, Trials);
            double least = Cost(Score([x], false)[0]);
            for (int g = 0; g < generations; g++)
            {
                Designer.Say($"{Button}: final stage, search {g + 1} of {generations}", from + (to - from) * g / generations);
                double[][] ask = search.Ask(), full = [.. ask.Select(a => (double[])[.. a.Select((v, k) => Inside(k, v)), .. x[count..]])];
                double[] cost = [.. Score(full, false).Select(Cost)];
                search.Tell([.. cost.Select((c, i) => c + 0.02 * ask[i].Select((v, k) => Math.Pow(v - full[i][k], 2)).Sum())]);
                int best = Array.IndexOf(cost, cost.Min());
                if (cost[best] < least) (x, least) = (full[best], cost[best]);
            }
        }

        var before = Run(solved[0], [At(x)])[0];
        Descend(finals, 5, false, 0.01, 0.15);
        Search(finals, Generations, 0.15, 0.7);
        Descend(free.Count, 6, true, 0.7, 0.98);

        // what a table can hold, and what that reads
        foreach (var (part, value) in At(x)) values[part] = Math.Round(value / (Bias(part) ? 1 : Unit(part)), 2) * (Bias(part) ? 1 : Unit(part));
        Reads[]?[] last = [.. solved.Select(b => Run(b, [free.ToDictionary(v => v.Name, v => values[v.Name])])[0])];
        set[Inputs.TableOf(inp.Type, "moduleParts")] = new JsonArray([.. own.Select(v => (JsonNode)new JsonArray(v.Name, F(values[v.Name] / Unit(v.Name), "0.####")))]);
        foreach (var (k, q) in inp.Paths.Index()) set[q.Path.Param + "Vgs"] = $"{F(values[GatesOf(one)[k]], "0.00")} V";
        set["drvVgs"] = F(values["Vgd"], "0.00");
        messages.Add(Designer.Msg("info", $"Gate voltages: {string.Join(", ", inp.Paths.Select((q, k) => $"{q.Path.Id} {F(q.Vgs, "0.00")} → {F(values[GatesOf(one)[k]], "0.00")} V"))}, driver {F(driver, "0.00")} → {F(values["Vgd"], "0.00")} V."));
        string Against(Reads[]? now, Reads[] goal) => now is null ? "did not simulate" :
            $"{F(now.Zip(goal, (a, b) => a.Peak - b.Peak).Min(), "+0.0;-0.0")} dB of peak power, {F(100 * now.Zip(goal, (a, b) => a.Efficiency - b.Efficiency).Min(), "+0.0;-0.0")} points, {F(now.Zip(goal, (a, b) => a.Gain - b.Gain).Min(), "+0.0;-0.0")} dB of gain, which falls {F(now.Max(r => r.Fall), "0.0")} dB to small signal";
        messages.Add(Designer.Msg("info", $"Against the circuit, each at its worst in the band: final stage {Against(before, goals[0])} before, {Against(last[0], goals[0])} now; line-up {Against(last[1], goals[1])}."));
        messages.Add(Designer.Msg("info", "Place, then Run 3D EM. The metal has not changed, so it is not solved again."));
        return new JsonObject
        {
            ["module"] = new JsonObject
            {
                ["at"] = F((low + high) / 2, "R"), ["goalsFor"] = key,
                ["goals"] = new JsonArray([.. goals.Select(b => (JsonNode)new JsonArray([.. b.Select(r => (JsonNode)new JsonArray(Math.Round(r.Efficiency, 5), Math.Round(r.Peak, 4), Math.Round(r.Gain, 4), Math.Round(r.Ripple, 4), Math.Round(r.Fall, 4)))]))]),
            },
        };

        static bool Bias(string part) => part.StartsWith("Vg", StringComparison.Ordinal);
    }

    /// <summary>A sweep with the levels that did not solve read between their neighbours: a design far from tuned loses a few, and the search needs a direction only. Null
    /// where more than two are missing.</summary>
    private static (double[] P, double[] Dc, double[] G)? Solved(double[] p, double[] dc, double[] g)
    {
        int[] ok = [.. Enumerable.Range(0, p.Length).Where(i => double.IsFinite(p[i]) && double.IsFinite(dc[i]) && double.IsFinite(g[i]))];
        if (ok.Length < p.Length - 2) return null;
        double[] Fill(double[] v) => [.. v.Select((y, i) =>
        {
            int b = Array.FindIndex(ok, k => k >= i);
            if (b >= 0 && ok[b] == i) return y;
            return b <= 0 ? v[b == 0 ? ok[0] : ok[^1]] : v[ok[b - 1]] + (v[ok[b]] - v[ok[b - 1]]) * (i - ok[b - 1]) / (ok[b] - ok[b - 1]);
        })];
        return (Fill(p), Fill(dc), Fill(g));
    }

    private static Reads Read(double[] p, double[] dc, double[] gain, double average, SignalDistribution signal)
    {
        int top = Array.IndexOf(p, p.Max());
        double[] up = p[..(top + 1)];
        double Gain(double w) => TuneStep.AtPower(up, gain[..(top + 1)], w);
        double Db(double w) => 10 * Math.Log10(w);
        // from 7 dB under the average to 0.7 dB under the peak, as far as the sweep has it
        double from = Math.Max(Db(average) - 7, Db(p[0]) + 0.01), to = Math.Min(Db(average) + 7, Db(p[top]) - 0.7);
        double[] g = [.. Enumerable.Range(0, 30).Select(i => Gain(Math.Pow(10, (from + (to - from) * i / 29) / 10)))];
        double mean = g.Average();
        return new(TuneStep.Averaged(p, dc, average, signal), Db(p[top]), Gain(average), Math.Sqrt(g.Average(v => (v - mean) * (v - mean))), gain[..(top + 1)].Max() - gain[0]);
    }
}
