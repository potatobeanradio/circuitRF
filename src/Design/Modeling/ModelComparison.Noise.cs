// A comparison's Noise section (KN-4): both models through the report's own noise bench at every bias the document's Noise
// step lists, against each other and against the measurement — NFmin, Γopt and Rn overlaid, and the pairwise differences
// A–B, A–measured and B–measured. A model the noise analysis finds no device noise in is named and not drawn: its figures
// are its network's thermal noise alone, which is not a noise model to compare.

using System.Numerics;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Design.Modeling;

public static partial class ModelComparison
{
    private const string NoChannelNoise = "no channel noise";

    /// <summary>The Noise section of a comparison; the report's own note and grey row when the document lists no noise.</summary>
    private static ReportSection Noise(ModelValidation.Context a, ModelValidation.Context b, string nameA, string nameB)
    {
        if (!ModelValidationReport.HasNoiseMeasurements(a.Doc)) return ModelValidationReport.NoNoise();
        var settings = NoiseFit.Settings(a.Doc);
        var (biases, lines) = ModelValidationReport.NoiseBiases(a);
        if (biases.Count == 0) return ModelValidationReport.NoNoise([.. lines]);
        var ra = ModelValidationReport.RunNoise(a, biases, settings.AmbientC, "Compare: noise, A");
        var rb = ModelValidationReport.RunNoise(b, biases, settings.AmbientC, "Compare: noise, B");
        bool quietA = ra.Silent.Count > 0, quietB = rb.Silent.Count > 0;
        if (quietA) lines.Insert(0, $"A {nameA}: {NoChannelNoise} ({string.Join(", ", ra.Silent)} has none) — not drawn or compared.");
        if (quietB) lines.Insert(0, $"B {nameB}: {NoChannelNoise} ({string.Join(", ", rb.Silent)} has none) — not drawn or compared.");

        int[] compared = [.. Enumerable.Range(0, biases.Count).Where(k => ra.Model[k] is not null && rb.Model[k] is not null)];
        foreach (int k in Enumerable.Range(0, biases.Count).Where(k => ra.Model[k] is null || rb.Model[k] is null))
            lines.Add(ra.Model[k] is null ? ra.NotCompared(biases[k], k, "A") : rb.NotCompared(biases[k], k, "B"));
        if (compared.Length == 0) return ModelValidationReport.NoNoise([.. lines]);

        var data = new DataSet();
        var bias = new Axis("bias", [.. Enumerable.Range(0, compared.Length).Select(j => (double)j)]);
        data.Add("Vgs", new DataCube([bias], [.. compared.Select(k => ra.VgsAt[k])]));
        data.Add("Vgs.B", new DataCube([bias], [.. compared.Select(k => rb.VgsAt[k])]));
        data.Add("Vds", new DataCube([bias], [.. compared.Select(k => biases[k].Vds)]));
        data.Add("Id", new DataCube([bias], [.. compared.Select(k => biases[k].Id ?? double.NaN)]));
        data.Add("Fingers", new DataCube([bias], [.. compared.Select(k => (double)(biases[k].N ?? 0))]));
        data.Add("UnitWidth", new DataCube([bias], [.. compared.Select(k => biases[k].W ?? 0)]));

        // The three pairs, each as (first, second) per bias row: A, B or the measurement.
        var pairs = new List<(string Name, Func<int, TwoPortNoise[]> X, Func<int, TwoPortNoise[]> Y, bool Graded)>();
        TwoPortNoise[] Meas(int k) => [.. biases[k].Rows.Select(r => r.P)];
        if (!quietA && !quietB) pairs.Add(("A–B", k => ra.Model[k]!, k => rb.Model[k]!, true));
        if (!quietA) pairs.Add(("A–measured", k => ra.Model[k]!, Meas, true));
        if (!quietB) pairs.Add(("B–measured", k => rb.Model[k]!, Meas, true));
        var stats = pairs.Select(_ => (Nf: new List<double>(), Vswr: new List<double>(), DGamma: new List<double>(), Rn: new List<double>())).ToList();
        var conditions = new List<string>
        {
            $"Measured at {G(settings.AmbientC)} °C; both models at each file's size, each at the gate voltage that draws the file's drain " +
            "current where it states one, else at the stated gate voltage; S-parameter analysis with noise, 50 Ω ports through ideal " +
            "bias tees; Γopt on 50 Ω",
            "Differences are first − second: NFmin in dB, Rn relative to the second; Γopt as the VSWR between the two answers, " +
            "s = (z₂ − z₁)/(z₂ + z₁*), (1 + |s|)/(1 − |s|), 1 where they agree, with |ΔΓ| beside it",
        };
        int general = conditions.Count;
        var biasRows = new List<IReadOnlyList<string>>();
        for (int j = 0; j < compared.Length; j++)
        {
            int k = compared[j];
            var bk = biases[k];
            var freq = new Axis("freq", [.. bk.Rows.Select(r => r.Hz)], "Hz");
            void Add(string tag, TwoPortNoise[] p)
            {
                data.Add($"b{j}.NFmin.{tag}", new DataCube([freq], [.. p.Select(x => x.NFminDb)]));
                data.Add($"b{j}.Gopt.{tag}", new DataCube([freq], [.. p.Select(ModelValidationReport.On50)]));
                data.Add($"b{j}.Rn.{tag}", new DataCube([freq], [.. p.Select(x => x.Rn)]));
            }
            Add("meas", Meas(k));
            if (!quietA) Add("A", ra.Model[k]!);
            if (!quietB) Add("B", rb.Model[k]!);
            for (int p = 0; p < pairs.Count; p++)
            {
                TwoPortNoise[] x = pairs[p].X(k), y = pairs[p].Y(k);
                for (int q = 0; q < x.Length; q++)
                {
                    Complex gx = ModelValidationReport.On50(x[q]), gy = ModelValidationReport.On50(y[q]);
                    stats[p].Nf.Add(x[q].NFminDb - y[q].NFminDb);
                    stats[p].Vswr.Add(RfHelpers.VswrFromGamma(gy, gx));
                    stats[p].DGamma.Add(Complex.Abs(gx - gy));
                    stats[p].Rn.Add(x[q].Rn / y[q].Rn - 1);
                }
            }
            string at = bk.Id is { } id ? $"Id {G(1e3 * id)} mA (Vgs A {G(ra.VgsAt[k])} V, B {G(rb.VgsAt[k])} V)" : $"Vgs {G(bk.Vgs)} V";
            conditions.Add($"'{bk.File}' at {at}, Vds {G(bk.Vds)} V{ModelValidationReport.SizeText(bk.N, bk.W)}");
            biasRows.Add([bk.File, ModelValidationReport.SizeText(bk.N, bk.W).TrimStart(',', ' '), bk.Id is { } ic ? G(1e3 * ic) : "—",
                          bk.Id is null ? G(bk.Vgs) : G(ra.VgsAt[k]), bk.Id is null ? G(bk.Vgs) : G(rb.VgsAt[k]), G(bk.Vds)]);
        }

        static double Med(List<double> v) { var s = v.Order().ToList(); return s.Count > 0 ? s[s.Count / 2] : double.NaN; }
        var rows = new List<IReadOnlyList<string>>();
        var scores = new List<ScoreRow>();
        for (int p = 0; p < pairs.Count; p++)
        {
            var s = stats[p];
            double nfRms = ModelValidationReport.Rms(s.Nf), vMed = Med(s.Vswr), rnRms = ModelValidationReport.Rms(s.Rn);
            rows.Add([pairs[p].Name, ModelValidationReport.Signed(s.Nf.Average()), G(nfRms), G(vMed), G(s.Vswr.Max()), G(Med(s.DGamma)),
                      G(100 * rnRms)]);
            lines.Add($"{pairs[p].Name}: NFmin Δ mean {ModelValidationReport.Signed(s.Nf.Average())} dB, RMS {G(nfRms)} dB; Γopt VSWR median " +
                      $"{G(vMed)}, largest {G(s.Vswr.Max())} (|ΔΓ| median {G(Med(s.DGamma))}); Rn Δ RMS {G(100 * rnRms)} %");
            var grade = ReportGrades.Worst(ReportGrades.Banded(nfRms, ReportGrades.NoiseNfGreen, ReportGrades.NoiseNfYellow),
                                           ReportGrades.Banded(vMed - 1, ReportGrades.NoiseVswrGreen - 1, ReportGrades.NoiseVswrYellow - 1),
                                           ReportGrades.Banded(rnRms, ReportGrades.NoiseRnGreen, ReportGrades.NoiseRnYellow));
            bool models = pairs[p].Name == "A–B";
            scores.Add(new ScoreRow("Noise", $"{pairs[p].Name} noise",
                $"NFmin RMS {G(nfRms)} dB, Γopt VSWR median {G(vMed)}, Rn RMS {G(100 * rnRms)} %", grade,
                models ? Meaning(grade, "noise parameters")
                       : grade switch
                       {
                           Grade.Green => "This model's noise matches the measurement.",
                           Grade.Yellow => "This model's noise is somewhat off the measurement: check a low-noise design against the data.",
                           _ => "This model's noise disagrees with the measurement: do not design a low-noise stage on it.",
                       }));
        }
        foreach (var (quiet, tag, name) in new[] { (quietA, "A", nameA), (quietB, "B", nameB) }.Where(x => x.Item1))
            scores.Add(new ScoreRow("Noise", $"{tag} noise", NoChannelNoise, Grade.NotTested,
                $"{name} has no noise model for its device: its noise is not compared."));
        return new ReportSection(ModelValidationReport.NoiseSection, data, lines, new Dictionary<string, string>())
        {
            Conditions = conditions,
            Scores = scores,
            // The pairs' lines are the table's rows: a page draws the table and the other lines.
            ResultTables = pairs.Count > 0
                ? [new ReportTable($"Noise over {compared.Length} bias(es)",
                       ["Pair", "NFmin Δ mean (dB)", "NFmin Δ RMS (dB)", "Γopt VSWR median", "Γopt VSWR max", "|ΔΓ| median", "Rn Δ RMS (%)"], rows)]
                : [],
            ResultNotes = [.. lines.Take(lines.Count - pairs.Count)],
            ConditionTables = [new ReportTable("", ["File", "Size", "Id (mA)", "Vgs A (V)", "Vgs B (V)", "Vds (V)"], biasRows).WithoutEmptyColumns()],
            ConditionNotes = [.. conditions.Take(general)],
        };
    }
}
