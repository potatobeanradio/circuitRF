// Find temperatures: each die's temperature from its own heat. The amplifier's drive-up is simulated with the dies as warm as they were last known to be, what each turns into heat is
// averaged over the signal, and the package's layers give the temperature that makes; round again until it stands. Kept in the state as the heat, so that another heat sink
// temperature or another package needs no simulation, and small changes of a design do not move its dies.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class DieHeatStep
{
    private const int Rounds = 4;
    private const double Within = 2;     // °C
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>The state with the heat found, or null with what is missing said. <paramref name="after"/> another action, a design that has no bench yet is left at the estimate without a word.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages, bool after = false)
    {
        if (Designer.Host is null || Designer.Staging is null) { if (!after) messages.Add(Designer.Msg("error", "Find temperatures works inside circuitRF.")); return null; }
        if (!inp.OwnHeat) { if (!after) messages.Add(Designer.Msg("info", "The die temperatures are typed.")); return null; }
        var merged = state is JsonObject had ? (JsonObject)had.DeepClone() : new JsonObject();
        var said = new JsonArray();
        bool settled = false, fits = true;
        string on = EmStep.EqModel;
        int round = 0;
        for (; round < Rounds && !settled; round++)
        {
            var p4 = Networks.Compute(inp, h, merged);
            double[] was = inp.DieC;
            if (Bench(inp, h, id, p4, merged, said) is not { } bench) { fits = false; break; }
            on = bench.On;
            Designer.Say($"Die temperatures, round {round + 1}: {inp.DiesSaid}");
            double lo = p4.Spec.Low, hi = p4.Spec.High;
            if (ReportStep.Drives(inp, id, bench.Cnl, bench.Product, [lo, (lo + hi) / 2, hi], said) is not { } run) { fits = false; break; }
            if (Worst(inp, h, p4, run.Sweeps, run.Npy) is not { } worst) { said.Add(Designer.Msg("warning", $"No die temperature from heat for {inp.Package}: type them.")); fits = false; break; }
            merged["dieHeat"] = new JsonObject { ["key"] = Temperatures.Key(inp, h), ["watts"] = new JsonArray([.. worst.Watts.Select(w => (JsonNode)Math.Round(w, 3))]), ["on"] = on };
            settled = Enumerable.Range(0, inp.Paths.Count + (inp.Lineup ? 1 : 0)).All(k => Math.Abs(worst.Die[k] - was[k]) <= Within);
            Temperatures.Settle(inp, h, p4, merged);
        }
        if (!fits) { if (!after) foreach (var m in said) messages.Add(m?.DeepClone()); return null; }
        merged["dieHeat"]!["settled"] = settled;
        messages.Add(Designer.Msg(settled ? "info" : "warning", $"Dies: {inp.DiesSaid}, from their own heat on {on}, {Temperatures.SinkAt(inp)} at {F(inp.SinkC, "0")} °C{(settled ? "" : $"; not settled in {Rounds} rounds, the last is used")}."));
        return new JsonObject { ["dieHeat"] = merged["dieHeat"]!.DeepClone() };
    }

    /// <summary>The dies' heat, W, and what it makes them, °C, at the frequency where one of them gets the hottest: the paths' and then the driver's. Null where no heat was measured.</summary>
    internal static (double[] Watts, double[] Die)? Worst(Inputs inp, Heavy h, Phase4 p4, ReportStep.Sweep[] sweeps, Npy npy)
    {
        int dies = inp.Paths.Count + 1;
        string[] cubes = [.. inp.Paths.Select(q => $"Heat_{q.Path.Tag}").Append("Heat_driver").Where(npy.Has)];
        if (cubes.Length < dies - 1) return null;
        var at = Enumerable.Range(0, sweeps.Length).Select(f => (double[])[.. cubes.Select(c => Over(inp, sweeps[f], npy.Reals(c).Item1, f)), .. new double[dies - cubes.Length]])
            .Where(w => w.All(double.IsFinite)).Select(w => (Watts: w, Temperatures.Dies(inp, h, p4, w, inp.SinkC)?.Die)).Where(q => q.Die is not null).ToArray();
        return at.Length == 0 ? null : at.Select(q => (q.Watts, q.Die!)).MaxBy(q => q.Item2.Max());
    }

    /// <summary>A die's heat at one frequency, W: over the signal, or the most a tone up to the peak power makes.</summary>
    internal static double Over(Inputs inp, ReportStep.Sweep s, double[] all, int f)
    {
        int n = s.Pout.Length;
        double[] q = all[(f * n)..((f + 1) * n)];
        if (inp.TempAt == "CW peak") return Enumerable.Range(0, n).Where(i => s.Pout[i] <= inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10) && double.IsFinite(q[i])).Select(i => q[i]).DefaultIfEmpty(double.NaN).Max();
        double a0 = Math.Sqrt(s.Pout[0]), a1 = Math.Sqrt(s.Pout[1]);
        return TuneStep.OverSignal(s.Pout, q, Math.Max(0, q[0] - (q[1] - q[0]) / (a1 - a0) * a0), inp.AveragePower, inp.Distribution);
    }

    /// <summary>The amplifier's drive-up as Place would write it now: on its 3D EM result where there is one of it, else on equations.</summary>
    private static (string Cnl, string Product, string On)? Bench(Inputs inp, Heavy h, JsonNode? id, Phase4 p4, JsonNode state, JsonArray said)
    {
        try
        {
            var spec = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
            bool module = ModuleStep.On(inp);
            if (spec.Models is null) { said.Add(Designer.Msg("warning", "Die temperatures from heat need a fitted transistor model.")); return null; }
            var cells = module ? ModuleStep.Cells(inp, spec) : Networks.PackagedPlan(inp, h, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)) : [];
            if (cells.FirstOrDefault(c => c.Role == "product")?.Name is not { } product
                || (cells.FirstOrDefault(c => c.Name == CircuitStep.Name(inp) + "_board_driveup") ?? cells.FirstOrDefault(c => c.Name == product + "_driveup")) is not { } bench)
            { said.Add(Designer.Msg("warning", "Die temperatures from heat need the packaged amplifier: Tune on model first.")); return null; }
            var (solved, _) = module || bench.Name.EndsWith("_board_driveup", StringComparison.Ordinal) ? EmStep.Ready(inp, p4, spec, module ? null : cells, state) : (null, null);
            return (solved is null ? bench.Cnl : solved.All(bench.Cnl), product, solved is null ? EmStep.EqModel : EmStep.EmModel);
        }
        catch (ArgumentException e) { said.Add(Designer.Msg("warning", e.Message)); return null; }
    }
}
