// A Mixer stage's spur table (its Spurs file): every m×RF ± n×LO product the mixer makes, where it lands and how strong
// it is, beside the budget's blockers and IM3. The table states each product's level in dBc, relative to the wanted
// 1×1 product, at a reference RF drive and LO drive; at the chain's own RF drive P_RF the level is
//
//   dBc(P_RF) = dBc_ref + (|m| − 1)·(P_RF − Prf_ref)          (an m-th order product grows m dB per dB of RF drive)
//
// and the LO drive is taken as the table's. Each product is carried through the stages after the mixer as a blocker is
// (ChainLevels.GainAt: a filter's own response there, a later mixer moving it), and flagged when it lands in the IF band
// (the wanted product ± half the bandwidth, where nothing can filter it) and when every later filter's passband holds
// it. The chart is the classic spur chart: each product's output frequency against the RF frequency, the IF band marked.
//
// File format, circuitRF's own: '#' starts a comment, "Prf = <dBm>" and "Plo = <dBm>" state the reference drives, and
// every other line is a row "m, n, dBc" (commas or spaces), m and n whole numbers from 0, not both 0, and not 1, 1 (the
// wanted product itself). A first line of words is a header and is skipped.

using System.Globalization;
using RfCore.Data;

namespace CircuitRF.Design.Chain;

/// <summary>A spur table: the RF and LO drives its levels hold at, dBm, and its rows.</summary>
public sealed record SpurTable(double PrfDbm, double PloDbm, IReadOnlyList<(int M, int N, double Dbc)> Rows)
{
    /// <summary>The table, or null with the reason added to <paramref name="why"/>.</summary>
    public static SpurTable? Read(string path, List<string> why)
    {
        string? Bad(string reason) { why.Add($"the spur table {path} cannot be read: {reason}."); return null; }
        if (!File.Exists(path)) { Bad("there is no such file"); return null; }
        double? prf = null, plo = null;
        var rows = new List<(int, int, double)>();
        int line = 0;
        foreach (string raw in File.ReadLines(path))
        {
            line++;
            int hash = raw.IndexOf('#');
            string text = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (text.Length == 0) continue;
            int eq = text.IndexOf('=');
            if (eq > 0)
            {
                string key = text[..eq].Trim();
                if (!ChainValue.TryParse(text[(eq + 1)..], out double v)) { Bad($"line {line}: {key} is not a number of dBm"); return null; }
                if (key.Equals("Prf", StringComparison.OrdinalIgnoreCase)) prf = v;
                else if (key.Equals("Plo", StringComparison.OrdinalIgnoreCase)) plo = v;
                else { Bad($"line {line}: '{key}' is not Prf or Plo"); return null; }
                continue;
            }
            var f = text.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var n = f.Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToArray();
            if (n.Length > 0 && double.IsNaN(n[0]) && rows.Count == 0) continue;   // a header
            if (n.Length != 3 || n.Any(double.IsNaN)) { Bad($"line {line} is not m, n, dBc"); return null; }
            if (n[0] < 0 || n[1] < 0 || n[0] != Math.Round(n[0]) || n[1] != Math.Round(n[1]) || n[0] + n[1] == 0)
            { Bad($"line {line}: m and n are whole numbers from 0, not both 0"); return null; }
            if (n[0] == 1 && n[1] == 1) { Bad($"line {line}: 1, 1 is the wanted product, the 0 dBc the others are stated against"); return null; }
            rows.Add(((int)n[0], (int)n[1], n[2]));
        }
        if (prf is null || plo is null) { Bad("it states its reference drives as Prf = <dBm> and Plo = <dBm>"); return null; }
        if (rows.Count == 0) { Bad("it lists no product"); return null; }
        return new SpurTable(prf.Value, plo.Value, rows);
    }
}

/// <summary>One product of a mixer stage.</summary>
/// <param name="Sign">+1 the sum m·fRF + n·fLO, −1 the difference |m·fRF − n·fLO|, 0 when m or n is 0 (one product).</param>
/// <param name="Dbc">Its level at the chain's RF drive, relative to the wanted product.</param>
/// <param name="MixerDbm">Its level at the mixer's output, dBm.</param>
/// <param name="OutDbm">Its level at the chain's output, carried through every later stage at its own frequency.</param>
/// <param name="InIf">It lands in the IF band: within half the bandwidth of the wanted product.</param>
/// <param name="Passes">Every later filter's passband holds it (true with no later filter).</param>
public sealed record ChainSpur(string Stage, int M, int N, int Sign, double FrequencyHz, double Dbc, double MixerDbm,
                               double OutDbm, bool InIf, bool Passes)
{
    public string Label => $"{Stage} {M}×{N}{(Sign > 0 ? " sum" : Sign < 0 ? " diff" : "")}";
}

public static class ChainSpurs
{
    /// <summary>A Mixer stage's spur table, or null when it names none or it cannot be read (added to
    /// <paramref name="refusals"/>).</summary>
    public static SpurTable? Table(ChainStage s, string? baseDirectory, List<string>? refusals)
    {
        string t = s.Get("Spurs").Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') t = t[1..^1].Trim();
        if (s.Part != ChainParts.Mixer || t.Length == 0) return null;
        var why = new List<string>();
        var table = SpurTable.Read(ChainSnp.Resolve(t, baseDirectory) ?? t, why);
        refusals?.AddRange(why.Select(w => $"Stage '{s.Name}': {w}"));
        return table;
    }

    /// <summary>Every product of every Mixer stage with a spur table, in stage order; empty when the budget is refused.</summary>
    public static IReadOnlyList<ChainSpur> Evaluate(ChainBudgetResult r, List<string>? notes = null)
    {
        if (r.Totals is null || r.Design is not { } d) return [];
        var spurs = new List<ChainSpur>();
        var inHz = d.StageInputFrequencies();
        for (int i = 0; i < d.Stages.Count; i++)
        {
            var st = d.Stages[i];
            if (Table(st, d.BaseDirectory, null) is not { } t) continue;
            double frf = inHz[i], flo = ChainValue.Or(st.Get("Flo"), 0), fif = r.Stages[i].FrequencyHz;
            double prf = i == 0 ? d.InputPowerDbm : r.Stages[i - 1].PoutDbm;
            if (Math.Abs(ChainValue.Or(st.Get("Plo"), t.PloDbm) - t.PloDbm) > 0.5)
                notes?.Add($"{st.Name}: its LO drive is not the spur table's {t.PloDbm:0.##} dBm; the table's levels are taken as they are.");
            foreach (var (m, n, dbc) in t.Rows)
                foreach (int sign in m == 0 || n == 0 ? new[] { 0 } : new[] { 1, -1 })
                {
                    double f = Math.Abs(m * frf + (sign < 0 ? -1 : 1) * n * flo);
                    double level = dbc + (m - 1) * (prf - t.PrfDbm);
                    double mix = r.Stages[i].PoutDbm + level, outDbm = mix;
                    bool passes = true;
                    double fc = f;
                    for (int j = i + 1; j < d.Stages.Count; j++)
                    {
                        if (d.Stages[j].Part == ChainParts.Filter && !ChainBudget.InPassband(d.Stages[j], fc)) passes = false;
                        outDbm += ChainLevels.GainAt(d.Stages[j], r.Stages[j].Stage, ref fc, d.BaseDirectory);
                    }
                    var spur = new ChainSpur(st.Name, m, n, sign, f, level, mix, outDbm, Math.Abs(f - fif) <= d.BandwidthHz / 2, passes);
                    spurs.Add(spur);
                    if (spur.InIf)
                        notes?.Add($"{st.Name}: its {m}×{n} product lands in the IF band at {ChainSnp.Hz(f)}, {level:0.#} dBc " +
                                   $"({outDbm:0.#} dBm at the output); no later filter can take it out.");
                }
        }
        return spurs;
    }

    /// <summary>The products as cubes over a <c>spur</c> axis labelled with each one: its frequency, its level in dBc and
    /// in dBm at the mixer and at the chain's output, and its two flags (1 or 0). Nothing when there are none.</summary>
    public static void AddTo(DataSet ds, IReadOnlyList<ChainSpur> spurs, string prefix = "Spur_")
    {
        if (spurs.Count == 0) return;
        var axis = new Axis("spur", [.. Enumerable.Range(0, spurs.Count).Select(i => (double)i)], "", [.. spurs.Select(s => s.Label)]);
        void Per(string name, string unit, Func<ChainSpur, double> pick)
            => ds.Add(prefix + name, new DataCube([axis], [.. spurs.Select(pick)]) { Unit = unit });
        Per("f_Hz", "Hz", s => s.FrequencyHz);
        Per("dBc", "dB", s => s.Dbc);
        Per("dBm", "dBm", s => s.MixerDbm);
        Per("out_dBm", "dBm", s => s.OutDbm);
        Per("inIF", "", s => s.InIf ? 1 : 0);
        Per("passes", "", s => s.Passes ? 1 : 0);
    }

    /// <summary>
    /// The spur chart of mixer stage <paramref name="stage"/>: over the RF frequency (the stage's ± half its IF, ± five
    /// bandwidths at least), each product's output frequency and the wanted 1×1, and the IF band's two edges; in GHz
    /// when the RF is 1 GHz or more, MHz otherwise. Cubes named <c>Desired</c>, <c>IF_lo</c>, <c>IF_hi</c> and
    /// <c>P0</c>, <c>P1</c>, … over a <c>rf</c> axis, with each product's label.
    /// </summary>
    public static (DataSet Data, IReadOnlyList<(string Cube, string Label)> Lines, string Unit, double Lo, double Hi, double IfTop)
        Chart(ChainBudgetResult r, int stage)
    {
        var d = r.Design!;
        var st = d.Stages[stage];
        var t = Table(st, d.BaseDirectory, null)!;
        double frf = d.StageInputFrequencies()[stage], flo = ChainValue.Or(st.Get("Flo"), 0), fif = r.Stages[stage].FrequencyHz;
        double scale = frf >= 1e9 ? 1e9 : 1e6, span = Math.Max(fif / 2, 5 * d.BandwidthHz);
        double lo = Math.Max(0, frf - span), hi = frf + span;
        var rf = Enumerable.Range(0, 201).Select(k => lo + k * (hi - lo) / 200).ToArray();
        var axis = new Axis("rf", [.. rf.Select(f => f / scale)], "");
        var ds = new DataSet();
        var lines = new List<(string, string)>();
        void Line(string name, string label, Func<double, double> hz)
        {
            ds.Add(name, new DataCube([axis], [.. rf.Select(f => hz(f) / scale)]));
            lines.Add((name, label));
        }
        Line("Desired", "1×1, wanted", f => Math.Abs(f - flo));
        Line("IF_lo", "IF band", _ => fif - d.BandwidthHz / 2);
        Line("IF_hi", "", _ => fif + d.BandwidthHz / 2);
        int k = 0;
        foreach (var (m, n, _) in t.Rows)
            foreach (int sign in m == 0 || n == 0 ? new[] { 0 } : new[] { 1, -1 })
                Line($"P{k++}", $"{m}×{n}{(sign > 0 ? " sum" : sign < 0 ? " diff" : "")}", f => Math.Abs(m * f + (sign < 0 ? -1 : 1) * n * flo));
        return (ds, lines, scale == 1e9 ? "GHz" : "MHz", lo / scale, hi / scale, Math.Max(3 * fif, fif + 10 * d.BandwidthHz) / scale);
    }
}
