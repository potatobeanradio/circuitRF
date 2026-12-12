// The report's Noise section (KN-3): the model's two-port noise parameters against each measured bias the document's
// Noise step lists. One bench per bias — the model between 50 Ω ports through ideal tees, the S-parameter analysis with
// Noise=yes — for a composed model and for a model part alike, each placed at the size its file was measured on.

using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using NumFlat;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Design.Modeling;

public static partial class ModelValidationReport
{
    /// <summary>The section's name, and its line when the document lists no noise measurements.</summary>
    public const string NoiseSection = "Noise";
    public const string NoNoiseMeasurements = "Not reported: no noise measurements. The Noise step lists none.";

    /// <summary>The section without measurements: its note, and a grey scorecard row saying noise is a comparison the
    /// report makes when the Noise step lists data.</summary>
    internal static ReportSection NoNoise(params string[] more) => Note(NoiseSection,
        [more.Length == 0 ? NoNoiseMeasurements : NoneCompared, .. more]) with
    {
        Scores = [more.Length == 0
            ? new ScoreRow(NoiseSection, "NFmin, Γopt, Rn", "no noise measurements", Grade.NotTested,
                           "Not compared: list measured noise parameters in the Noise step to grade the model's noise.")
            : new ScoreRow(NoiseSection, "NFmin, Γopt, Rn", "none of the listed noise measurements could be compared", Grade.NotTested,
                           "Not compared: the Noise section says why for each file.")],
    };

    /// <summary>The note's first line when the Noise step lists measurements and none of them could be compared.</summary>
    public const string NoneCompared = "Not reported: none of the noise measurements the Noise step lists could be compared.";

    /// <summary>Whether <paramref name="doc"/> lists noise measurements: what the section, and the dialog's checkbox, need.</summary>
    public static bool HasNoiseMeasurements(CmcDocument doc)
    {
        try { return NoiseFit.Settings(doc).Sources.Count > 0; }
        catch (CmcFormatException) { return false; }
    }

    /// <summary>
    /// The Noise section: per measured bias, NFmin, Γopt and Rn against frequency, measured and modelled, cubes under
    /// <c>b&lt;k&gt;.</c>; the bias, size and file per bias on the <c>bias</c> axis. Γopt is on 50 Ω on both sides.
    /// </summary>
    internal static ReportSection Noise(ModelValidation.Context ctx)
    {
        var settings = NoiseFit.Settings(ctx.Doc);
        var (biases, lines) = NoiseBiases(ctx);
        if (biases.Count == 0) return NoNoise([.. lines]);
        var run = RunNoise(ctx, biases, settings.AmbientC, "Report: noise");
        var (model, vgsAt, benches) = (run.Model, run.VgsAt, run.Benches);
        IReadOnlyList<string> table = run.Silent;

        var data = new DataSet();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var conditions = new List<string>
        {
            $"Measured at {G(settings.AmbientC)} °C; the model placed at the size each file names (the base periphery where it names " +
            "none), at the gate voltage that draws the file's drain current where it states one, else at the stated gate voltage",
            "S-parameter analysis with noise, the device between 50 Ω ports through ideal bias tees; Γopt on 50 Ω",
        };
        // Each bias compared, in order; one no gate voltage could bias at its current is named and left out.
        int[] compared = [.. Enumerable.Range(0, biases.Count).Where(k => model[k] is not null)];
        foreach (int k in Enumerable.Range(0, biases.Count).Where(k => model[k] is null))
            lines.Add(run.NotCompared(biases[k], k, "the model"));
        if (compared.Length == 0) return NoNoise([.. lines]);
        var bias = new Axis("bias", [.. Enumerable.Range(0, compared.Length).Select(j => (double)j)]);
        data.Add("Vgs", new DataCube([bias], [.. compared.Select(k => vgsAt[k])]));
        data.Add("Vds", new DataCube([bias], [.. compared.Select(k => biases[k].Vds)]));
        data.Add("Id", new DataCube([bias], [.. compared.Select(k => biases[k].Id ?? double.NaN)]));
        data.Add("Fingers", new DataCube([bias], [.. compared.Select(k => (double)(biases[k].N ?? 0))]));
        data.Add("UnitWidth", new DataCube([bias], [.. compared.Select(k => biases[k].W ?? 0)]));
        var dNf = new List<double>();
        var vswr = new List<double>();
        var dGamma = new List<double>();
        var dRn = new List<double>();
        var rows = new List<IReadOnlyList<string>>();
        var biasRows = new List<IReadOnlyList<string>>();
        int general = conditions.Count;
        for (int j = 0; j < compared.Length; j++)
        {
            int k = compared[j];
            var b = biases[k];
            var freq = new Axis("freq", [.. b.Rows.Select(r => r.Hz)], "Hz");
            var mk = model[k]!;
            Complex[] gm = [.. b.Rows.Select(r => On50(r.P))], gf = [.. mk.Select(On50)];
            data.Add($"b{j}.NFmin.meas", new DataCube([freq], [.. b.Rows.Select(r => r.P.NFminDb)]));
            data.Add($"b{j}.NFmin.model", new DataCube([freq], [.. mk.Select(p => p.NFminDb)]));
            data.Add($"b{j}.Gopt.meas", new DataCube([freq], gm));
            data.Add($"b{j}.Gopt.model", new DataCube([freq], gf));
            data.Add($"b{j}.Rn.meas", new DataCube([freq], [.. b.Rows.Select(r => r.P.Rn)]));
            data.Add($"b{j}.Rn.model", new DataCube([freq], [.. mk.Select(p => p.Rn)]));

            var nf = b.Rows.Select((r, q) => mk[q].NFminDb - r.P.NFminDb).ToList();
            var vs = gm.Select((g, q) => RfHelpers.VswrFromGamma(g, gf[q])).ToList();
            var rn = b.Rows.Select((r, q) => mk[q].Rn / r.P.Rn - 1).ToList();
            dNf.AddRange(nf); vswr.AddRange(vs); dRn.AddRange(rn);
            dGamma.AddRange(gm.Select((g, q) => Complex.Abs(gf[q] - g)));
            string size = SizeText(b.N, b.W);
            string bench = $"Noise.b{j}.cnl";
            files[bench] = benches[k]!;
            string at = b.Id is { } id
                ? $"Id {G(1e3 * id)} mA (model Vgs {G(vgsAt[k])} V{(Math.Abs(vgsAt[k] - b.Vgs) >= 5e-4 ? $", stated {G(b.Vgs)} V" : "")})"
                : $"Vgs {G(b.Vgs)} V";
            conditions.Add($"'{b.File}' at {at}, Vds {G(b.Vds)} V{size} — testbench {bench}");
            lines.Add($"Noise {b.File} at {at}, Vds {G(b.Vds)} V{size}: NFmin RMS {G(Rms(nf))} dB (mean {Signed(nf.Average())} dB), " +
                      $"Γopt VSWR median {G(Median(vs))}, Rn RMS {G(100 * Rms(rn))} %");
            string sz = SizeText(b.N, b.W).TrimStart(',', ' '), idText = b.Id is { } i ? G(1e3 * i) : "—";
            rows.Add([b.File, sz, idText, G(Rms(nf)), Signed(nf.Average()), G(Median(vs)), G(100 * Rms(rn))]);
            biasRows.Add([b.File, sz, idText, G(vgsAt[k]), Math.Abs(vgsAt[k] - b.Vgs) >= 5e-4 ? G(b.Vgs) : "—", G(b.Vds), bench]);
        }

        // A device the noise analysis found nothing to make noise of: the finding, in one line, ahead of the numbers.
        var silent = table.ToList();
        if (silent.Count > 0)
            lines.Insert(0, $"Noise: {string.Join(", ", silent)} {(silent.Count == 1 ? "has" : "have")} no noise of {(silent.Count == 1 ? "its" : "their")} own; " +
                            "the model's figures are its network's thermal noise only.");

        double nfRms = Rms(dNf), vMed = Median(vswr), vMax = vswr.Max(), rnRms = Rms(dRn);
        lines.Insert(silent.Count > 0 ? 1 : 0,
            $"Noise over {compared.Length} bias(es): NFmin RMS {G(nfRms)} dB (mean {Signed(dNf.Average())} dB), Γopt VSWR median {G(vMed)}, " +
            $"largest {G(vMax)} (|ΔΓ| median {G(Median(dGamma))}, largest {G(dGamma.Max())}), Rn RMS {G(100 * rnRms)} %");
        var scores = new List<ScoreRow>
        {
            Score("NFmin", $"RMS {G(nfRms)} dB, mean {Signed(dNf.Average())} dB (Green ≤ {G(ReportGrades.NoiseNfGreen)} dB, Yellow ≤ {G(ReportGrades.NoiseNfYellow)} dB)",
                  ReportGrades.Banded(nfRms, ReportGrades.NoiseNfGreen, ReportGrades.NoiseNfYellow),
                  "The minimum noise figure a low-noise design can reach", dNf.Average() < 0 ? "optimistic" : "pessimistic"),
            Score("Γopt", $"VSWR median {G(vMed)}, largest {G(vMax)}; |ΔΓ| median {G(Median(dGamma))} (Green ≤ {G(ReportGrades.NoiseVswrGreen)}, Yellow ≤ {G(ReportGrades.NoiseVswrYellow)})",
                  ReportGrades.Banded(vMed - 1, ReportGrades.NoiseVswrGreen - 1, ReportGrades.NoiseVswrYellow - 1),
                  "The source match a low-noise design is built to", null),
            Score("Rn", $"RMS {G(100 * rnRms)} % (Green ≤ {G(100 * ReportGrades.NoiseRnGreen)} %, Yellow ≤ {G(100 * ReportGrades.NoiseRnYellow)} %)",
                  ReportGrades.Banded(rnRms, ReportGrades.NoiseRnGreen, ReportGrades.NoiseRnYellow),
                  "How fast the noise figure rises away from Γopt", null),
        };
        var results = new ReportTable("", ["File", "Size", "Id (mA)", "NFmin RMS (dB)", "NFmin mean (dB)", "Γopt VSWR median", "Rn RMS (%)"],
                                      rows).WithoutEmptyColumns();
        var biasTable = new ReportTable("", ["File", "Size", "Id (mA)", "Model Vgs (V)", "Stated Vgs (V)", "Vds (V)", "Testbench"], biasRows)
                     .WithoutEmptyColumns();
        return new ReportSection(NoiseSection, data, lines, files)
        {
            Conditions = conditions, Scores = scores,
            ResultTables = [results], ResultNotes = [.. lines.Take(lines.Count - compared.Length)],
            ConditionTables = [biasTable], ConditionNotes = [.. conditions.Take(general)],
        };
    }

    /// <summary>One measured noise bias: its file, the stated bias, the size and drain current its line names, its rows.</summary>
    internal sealed record NoiseBias(string File, double Vgs, double Vds, int? N, double? W, double? Id,
                                     IReadOnlyList<(double Hz, TwoPortNoise P)> Rows);

    /// <summary>A model's noise at each bias: its noise parameters per row (null where no gate voltage biased it at the
    /// file's current), the gate voltage it ran at, each bench, and the nonlinear parts it had no noise for.</summary>
    internal sealed record NoiseRun(TwoPortNoise[]?[] Model, double[] VgsAt, string?[] Benches, IReadOnlyList<string> Silent, string?[] Why)
    {
        /// <summary>Why bias <paramref name="k"/> has no model noise: its simulation's failure, else no gate voltage drew its current.</summary>
        public string NotCompared(NoiseBias b, int k, string model) => Why[k] is { } why
            ? $"Noise {b.File}: not compared — {model}: {why}"
            : $"Noise {b.File}: not compared — no gate voltage within {G(NoiseFit.NoiseMatchShift)} V of {G(b.Vgs)} V " +
              $"draws its {G(1e3 * (b.Id ?? 0))} mA at Vds {G(b.Vds)} V in {model}.";
    }

    /// <summary>Every bias the Noise step lists, and a line for each file that could not be read.</summary>
    internal static (List<NoiseBias> Biases, List<string> Lines) NoiseBiases(ModelValidation.Context ctx)
    {
        var biases = new List<NoiseBias>();
        var lines = new List<string>();
        foreach (var source in NoiseFit.Settings(ctx.Doc).Sources)
        {
            try
            {
                var left = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (var (vgs, vds, rows) in NoiseFit.Read(source, ctx.Dir))
                {
                    var kept = Usable(rows, left);
                    if (kept.Count > 0)
                        biases.Add(new NoiseBias(Path.GetFileName(source.Path), vgs, vds, source.Fingers, source.UnitWidth, source.Id, kept));
                }
                if (left.Count > 0)
                    lines.Add($"Noise: {source.Path}: {left.Values.Sum()} row(s) left out — " +
                              string.Join(", ", left.Select(kv => $"{kv.Value} {kv.Key}")) + ".");
            }
            catch (ModelingException ex) { lines.Add($"Noise: {source.Path} not compared — {ex.Message}"); }
        }
        return (biases, lines);
    }

    /// <summary>
    /// The rows a comparison can use, in frequency order: every value finite, a frequency above zero and not already read,
    /// NFmin at least 0 dB, |Γopt| below 1 and Rn above zero. What is left out is counted in <paramref name="left"/> by reason,
    /// so the section says so rather than grading a NaN or drawing an impossible point.
    /// </summary>
    internal static List<(double Hz, TwoPortNoise P)> Usable(IReadOnlyList<(double Hz, TwoPortNoise P)> rows, IDictionary<string, int> left)
    {
        var kept = new List<(double Hz, TwoPortNoise P)>();
        var seen = new HashSet<double>();
        foreach (var r in rows)
        {
            string? why =
                !double.IsFinite(r.Hz) || !double.IsFinite(r.P.NFminDb) || !double.IsFinite(r.P.Rn)
                || !double.IsFinite(r.P.GammaOpt.Real) || !double.IsFinite(r.P.GammaOpt.Imaginary) ? "not a finite number"
                : r.Hz <= 0 ? "at a frequency of zero or below"
                : r.P.NFminDb < 0 ? "with NFmin below 0 dB"
                : r.P.GammaOpt.Magnitude >= 1 ? "with |Γopt| of 1 or more"
                : r.P.Rn <= 0 ? "with Rn of zero or below"
                : !seen.Add(r.Hz) ? "repeating a frequency"
                : null;
            if (why is null) kept.Add(r);
            else left[why] = left.TryGetValue(why, out int c) ? c + 1 : 1;
        }
        return kept;
    }

    /// <summary>
    /// <paramref name="ctx"/>'s model at every bias: placed at the bias's size, at the gate voltage drawing the bias's drain
    /// current when it states one, between 50 Ω ports through ideal tees with the S-parameter analysis's noise.
    /// </summary>
    internal static NoiseRun RunNoise(ModelValidation.Context ctx, IReadOnlyList<NoiseBias> biases, double ambientC, string stage)
    {
        ctx.Rc?.BeginStage(stage, biases.Count);
        var model = new TwoPortNoise[]?[biases.Count];
        var vgsAt = new double[biases.Count];
        var benches = new string?[biases.Count];
        var why = new string?[biases.Count];
        IReadOnlyList<string>? silent = null;
        System.Threading.Tasks.Parallel.For(0, biases.Count,
            new ParallelOptions { CancellationToken = ctx.Rc?.Token ?? CancellationToken.None, MaxDegreeOfParallelism = Environment.ProcessorCount },
            k =>
            {
                var b = biases[k];
                // One bias's failure leaves that bias out with its reason; it never takes the report down with it.
                try { Bias(k, b); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    model[k] = null;
                    why[k] = ex.Message.Length > 0 ? ex.Message : ex.GetType().Name;
                }
                ctx.Rc?.TickStage();
            });
        ctx.Rc?.ThrowIfCancellationRequested();
        return new NoiseRun(model, vgsAt, benches, silent ?? [], why);

        void Bias(int k, NoiseBias b)
        {
                double[] f = [.. b.Rows.Select(r => r.Hz)];
                var at = b.N is { } n && b.W is { } w ? ctx with { At = new DeviceSize(n, w) } : ctx;
                string device = at.Device(false, "g", "d");
                double vgs = b.Id is { } id
                    ? ModelValidation.GateVoltageFor(device, ambientC, b.Vds, id, b.Vgs, NoiseFit.NoiseMatchShift, b.File) ?? double.NaN
                    : b.Vgs;
                vgsAt[k] = vgs;
                if (!double.IsFinite(vgs)) return;
                string cnl = ValidationBench.Noise(b.File, device, ambientC, vgs, b.Vds, f, NoiseFit.ReferenceOhm);
                benches[k] = cnl;
                var (lib, tb) = new CnlReader().Read(cnl);
                using var nl = new Elaborator(lib).Elaborate(tb);
                var ds = SParameterEngine.Run(nl, lib, tb, null, f, HbCircuitRun.Settings().WithNoise(true));
                // The devices among the silent rows: a nonlinear part the noise analysis has no noise for. A linear helper
                // inside a part (a controlled source, a resistor the part quiets) is the part's own design, not a finding.
                if (Volatile.Read(ref silent) is null)
                {
                    var devices = nl.Components.Where(ec => ec.IsNonlinear).Select(ec => ec.InstancePath).ToHashSet(StringComparer.Ordinal);
                    Interlocked.CompareExchange(ref silent,
                        [.. SParameterNoise.Table(nl, f).Where(r => r.Kind == NoiseModelKind.Noiseless && !r.ByDefinition
                                                                    && r.Label.Split('+').Any(devices.Contains)).Select(r => r.Label)], null);
                }
                var s = ds["S"];
                var cs = ds["Cs"];
                var z0 = new[] { new Complex(NoiseFit.ReferenceOhm, 0), new Complex(NoiseFit.ReferenceOhm, 0) };
                var row = new TwoPortNoise[f.Length];
                for (int q = 0; q < f.Length; q++)
                {
                    var sm = new Mat<Complex>(2, 2);
                    var cm = new Mat<Complex>(2, 2);
                    for (int i = 0; i < 2; i++)
                        for (int j = 0; j < 2; j++) { sm[i, j] = (Complex)s[q, i, j]; cm[i, j] = (Complex)cs[q, i, j]; }
                    row[q] = NoiseMetrics.FromWaves(sm, cm, z0, NoiseFit.ReferenceOhm);
                    if (!double.IsFinite(row[q].NFminDb) || !double.IsFinite(row[q].Rn) || !double.IsFinite(row[q].GammaOpt.Real)
                        || !double.IsFinite(row[q].GammaOpt.Imaginary))
                        throw new ModelingException(b.File, $"the model's noise parameters are not finite at {G(f[q] / 1e9)} GHz.");
                }
                model[k] = row;
        }
    }

    private static ScoreRow Score(string test, string result, Grade grade, string what, string? side) =>
        new(NoiseSection, test, result, grade, grade switch
        {
            Grade.Green => $"{what} matches the measurement.",
            Grade.Yellow => $"{what} is somewhat off{(side is null ? "" : $" ({side})")}: check a low-noise design against the data.",
            _ => $"{what} disagrees with the measurement{(side is null ? "" : $" ({side})")}: do not design a low-noise stage on it.",
        });

    /// <summary>Γopt on 50 Ω, whatever impedance the file stated it on.</summary>
    internal static Complex On50(TwoPortNoise p)
    {
        var y = p.Yopt * NoiseFit.ReferenceOhm;
        return (1 - y) / (1 + y);
    }

    internal static string SizeText(int? n, double? w) =>
        n is { } fingers && w is { } width ? string.Create(CultureInfo.InvariantCulture, $", {fingers}x{width * 1e6:G4} µm") : "";

    internal static double Rms(IReadOnlyCollection<double> v) => Math.Sqrt(v.Sum(x => x * x) / v.Count);

    internal static string Signed(double v) => (v >= 0 ? "+" : "−") + G(Math.Abs(v));
}
