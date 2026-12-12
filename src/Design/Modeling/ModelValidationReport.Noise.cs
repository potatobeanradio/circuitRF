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
    internal static ReportSection NoNoise(params string[] more) => Note(NoiseSection, [NoNoiseMeasurements, .. more]) with
    {
        Scores = [new ScoreRow(NoiseSection, "NFmin, Γopt, Rn", "no noise measurements", Grade.NotTested,
                               "Not compared: list measured noise parameters in the Noise step to grade the model's noise.")],
    };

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
            lines.Add($"Noise {biases[k].File}: not compared — no gate voltage within {G(NoiseFit.NoiseMatchShift)} V of {G(biases[k].Vgs)} V " +
                      $"draws its {G(1e3 * biases[k].Id!.Value)} mA at Vds {G(biases[k].Vds)} V in the model.");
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
        return new ReportSection(NoiseSection, data, lines, files) { Conditions = conditions, Scores = scores };
    }

    /// <summary>One measured noise bias: its file, the stated bias, the size and drain current its line names, its rows.</summary>
    internal sealed record NoiseBias(string File, double Vgs, double Vds, int? N, double? W, double? Id,
                                     IReadOnlyList<(double Hz, TwoPortNoise P)> Rows);

    /// <summary>A model's noise at each bias: its noise parameters per row (null where no gate voltage biased it at the
    /// file's current), the gate voltage it ran at, each bench, and the nonlinear parts it had no noise for.</summary>
    internal sealed record NoiseRun(TwoPortNoise[]?[] Model, double[] VgsAt, string?[] Benches, IReadOnlyList<string> Silent);

    /// <summary>Every bias the Noise step lists, and a line for each file that could not be read.</summary>
    internal static (List<NoiseBias> Biases, List<string> Lines) NoiseBiases(ModelValidation.Context ctx)
    {
        var biases = new List<NoiseBias>();
        var lines = new List<string>();
        foreach (var source in NoiseFit.Settings(ctx.Doc).Sources)
        {
            try
            {
                foreach (var (vgs, vds, rows) in NoiseFit.Read(source, ctx.Dir))
                    biases.Add(new NoiseBias(Path.GetFileName(source.Path), vgs, vds, source.Fingers, source.UnitWidth, source.Id, rows));
            }
            catch (ModelingException ex) { lines.Add($"Noise: {source.Path} not compared — {ex.Message}"); }
        }
        return (biases, lines);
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
        IReadOnlyList<string>? silent = null;
        System.Threading.Tasks.Parallel.For(0, biases.Count,
            new ParallelOptions { CancellationToken = ctx.Rc?.Token ?? CancellationToken.None, MaxDegreeOfParallelism = Environment.ProcessorCount },
            k =>
            {
                var b = biases[k];
                double[] f = [.. b.Rows.Select(r => r.Hz)];
                var at = b.N is { } n && b.W is { } w ? ctx with { At = new DeviceSize(n, w) } : ctx;
                string device = at.Device(false, "g", "d");
                double vgs = b.Id is { } id
                    ? ModelValidation.GateVoltageFor(device, ambientC, b.Vds, id, b.Vgs, NoiseFit.NoiseMatchShift, b.File) ?? double.NaN
                    : b.Vgs;
                vgsAt[k] = vgs;
                if (!double.IsFinite(vgs)) { ctx.Rc?.TickStage(); return; }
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
                }
                model[k] = row;
                ctx.Rc?.TickStage();
            });
        ctx.Rc?.ThrowIfCancellationRequested();
        return new NoiseRun(model, vgsAt, benches, silent ?? []);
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
