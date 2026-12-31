using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>
/// The amplifier's board in microstrip, trimmed until it presents the product with what the design's lines do. The design's lines are ideal ones; the
/// board's have steps, corners, a tee and chip parts between them, and each moves the loads. The widths and lengths are fitted to the design's own
/// S-parameters at the product's leads over the band, both sides simulated by circuitRF, before the first harmonic-balance run is made.
/// </summary>
internal static class BoardStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>What the trim matches, in the order of its S-parameters' ports from the third.</summary>
    private static string[] Seen(int paths) => paths == 1 ? ["gate", "drain"] : ["main gate", "peaking gate", "main drain", "peaking drain"];

    /// <summary>What a stored board was trimmed for: every number it starts from.</summary>
    internal static string Key(BoardSpec b, SplitterDesign? s) => string.Join("|", new[] { b.Main, b.Peaking, b.Common, b.Runs, b.Gates, b.Arms, b.Outs, [b.GateFeed] }
        .Select(l => string.Join(",", l.Select(q => $"{F(q.Width, "R")}x{F(q.Length, "R")}"))).Append(string.Join(",", b.GateWidths.Append(b.GateShort).Append(b.GateDamp).Append(b.LagDeg).Append(s?.PowerRatio ?? 1).Append(b.OutputShunt).Concat(b.GateBlock == default ? [] : [b.GateBlock.Main, b.GateBlock.Peaking]).Concat(b.OutBlock > 0 ? [b.OutBlock] : []).Concat(b.Dampers.SelectMany(d => new[] { d.Feed, d.FeedR, d.R, d.L, d.C })).Concat(b.Caps.SelectMany(c => new[] { c.Gate, c.Splitter })).Select(v => F(v, "R"))))) + (b.RealChips ? "|chips" : "");

    /// <summary>Whether two keys state one board: their numbers to a part in 10⁹, so the last digit of a calculation throws no trim away.</summary>
    internal static bool Same(string? was, string now)
    {
        if (was is null) return false;
        string[] a = was.Split('|', ',', 'x'), b = now.Split('|', ',', 'x');
        return a.Length == b.Length && a.Zip(b).All(p => p.First == p.Second
            || double.TryParse(p.First, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && double.TryParse(p.Second, NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                && Math.Abs(x - y) <= 1e-9 * Math.Max(Math.Abs(x), Math.Abs(y)));
    }

    /// <summary>The worst VSWR the last trim left, from the table it wrote; 1 without one.</summary>
    private static double Reached(JsonNode? state) => state?["board"]?["match"]?["rows"] is not JsonArray rows ? 1
        : rows.OfType<JsonArray>().Where(r => Seen(2).Concat(Seen(1)).Contains((string?)r[0])).SelectMany(r => ((string?)r[2] ?? "").Split('/'))
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 1).DefaultIfEmpty(1).Max();

    /// <summary>The board as it was trimmed, or as it is where it never was or the design has changed since.</summary>
    public static BoardSpec Trimmed(BoardSpec b, SplitterDesign? s, JsonNode? state)
    {
        return Held(b, s, state) is { } held ? With(held.Start, held.X) : b;
    }

    /// <summary>The board the last trim started from and what the trim made of it, where the design still starts from one like it: the same lines, each number within a tenth and a capacitor
    /// within a quarter. The trimmed board is then kept as it was cut, though the wires or a typed value moved its start. A DC block typed since is taken as typed. Null when it is another board.</summary>
    private static (BoardSpec Start, double[] X, bool Moved)? Held(BoardSpec b, SplitterDesign? s, JsonNode? state)
    {
        if (state?["board"] is not JsonObject o || (string?)o["key"] is not { } was || o["x"] is not JsonArray xs) return null;
        double[] x = [.. xs.Select(v => (double)v!)];
        string now = Key(b, s);
        if (Same(was, now)) return (b, x, false);
        string[] p = was.Split('|'), q = now.Split('|');
        if (p.Length != q.Length || p.Length < 9) return null;
        static double[] Of(string f) => [.. f.Split(',', 'x').Where(v => v.Length > 0).Select(v => double.Parse(v, CultureInfo.InvariantCulture))];
        static bool Alike(double u, double v, double part) => Math.Abs(u - v) <= part * Math.Max(Math.Abs(u), Math.Abs(v));
        for (int i = 0; i < 8; i++)
            if (Of(p[i]) is var u && Of(q[i]) is var v && (u.Length != v.Length || u.Zip(v).Any(z => !Alike(z.First, z.Second, 0.1)))) return null;
        // the widths at the gates, two of the gates' bias, the lag, the splitter's ratio and the output's capacitors; the typed blocks; the dampers; the gates' capacitors
        double[] a = Of(p[8]), c = Of(q[8]);
        int head = b.GateWidths.Count + 5, damp = 5 * b.Dampers.Count, caps = 2 * b.Caps.Count, typed = a.Length - head - damp - caps;
        if (typed is < 0 or > 3 || p[9..].Length != q[9..].Length) return null;
        int lag = b.GateWidths.Count + 2;
        for (int i = 0; i < head; i++) if (i == lag ? Math.Abs(a[i] - c[i]) > 5 : !Alike(a[i], c[i], i == head - 1 ? 0.25 : 0.1)) return null;
        double[] had = a[^caps..], has = c[^caps..];
        if (caps > 0 && had.Zip(has).Any(z => !Alike(z.First, z.Second, 0.25))) return null;
        Strip[] Lines(int i) => [.. Of(p[i]).Chunk(2).Select(r => new Strip(r[0], r[1]))];
        var (gates, output) = (typed >= 2 ? (a[head], a[head + 1]) : (0.0, 0.0), typed % 2 == 1 ? a[head + typed - 1] : 0);
        if (x.Length > OutBlock)
        {
            if (b.GateBlock.Main != gates.Item1) x[Out + In] = 1;
            if (b.GateBlock.Peaking != gates.Item2) x[Out + In + 1] = 1;
            if (b.OutBlock != output) x[OutBlock] = 1;
        }
        return (b with
        {
            Main = Lines(0), Peaking = Lines(1), Common = Lines(2), Runs = Lines(3), Gates = Lines(4), Arms = Lines(5), Outs = Lines(6), GateFeed = Lines(7)[0], LagDeg = a[lag], OutputShunt = a[head - 1],
            Caps = [.. had.Chunk(2).Select(c => (c[0], c[1]))],
        }, x, true);
    }

    /// <summary>Why a board as it is first cut cannot be made to work by any trim, or null: Design board stops on it, and nothing is placed or reviewed on such a board.</summary>
    public static string? Refusal(BoardSpec start, Inputs inp)
    {
        if (inp.OnePath && start.Unmatched is [var alone])
            return $"No capacitor match for the input can be drawn: the gate shows {F(alone.Real, "0.0")}{(alone.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(alone.Imaginary), "0.0")} Ω. Shorten G2, make the input capacitor smaller, narrow the line at the gate lead, or raise the board's input limit.";
        if (start.Unmatched.Count > 1)
        {
            string gates = string.Join(" and ", start.Unmatched.Select(z => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")} Ω"));
            return $"No capacitor match for the input can be drawn: the gates show {gates}, the peaking one {F(start.Asked.LagDeg, "0")}° later on {F(10 * Math.Log10(start.Asked.Power), "0.0")} dB more power. Shorten G2, make the input capacitors smaller, narrow the line at the gate lead, or raise the input limit ({F(start.MostInput * 1e3, "0.0")} mm).";
        }
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            if (!(start.Damper(k).R > 0) || !(start.Damper(k).C > 0)) continue;
            double fr = start.Damper(k).Resonance(PaBoard.DamperLines(Networks.LineOf(inp)));
            // off the band its resistor is in the signal's way, and no trim gets that back
            if (Math.Abs(fr / start.Centre - 1) >= 0.08)
                return $"The {(inp.OnePath ? "gate" : inp.Paths[k].Path.Id)} damper's L and C resonate at {F(fr / 1e9, "0.00")} GHz with their board lines, not {F(start.Centre / 1e9, "0.00")} GHz. Change L or C in Gate damping.";
        }
        return null;
    }

    public static bool Stale(BoardSpec? b, SplitterDesign? s, JsonNode? state) => b is not null && state?["board"] is JsonObject && Held(b, s, state) is null;

    // the output's ten: width and length of the main's last line, the peaking's first and last, and the two after the node
    private const int Out = 10, In = 7;
    // then what only a rematch on 3D moves: the two gates' and the output's DC blocks, the gate capacitors in the package, the peaking gate's voltage. By what they are, so 1 is as designed
    private const int More = 6, OutBlock = Out + In + 2, GateC = Out + In + 3, Bias = Out + In + 5, Wired = Out + In + More;

    private static BoardSpec With(BoardSpec b, double[] x)
    {
        static Strip By(Strip s, double w, double l) => new(s.Width * w, s.Length * l);
        List<Strip> main = [.. b.Main], peak = [.. b.Peaking], common = [.. b.Common];
        if (main.Count > 0) main[^1] = By(main[^1], x[0], x[1]);
        if (main.Count > 0 && main[0].Length < b.LeastFirst) main[0] = main[0] with { Length = b.LeastFirst };
        if (peak.Count > 1) peak[0] = By(peak[0], x[2], x[3]);
        if (peak.Count > 0) peak[^1] = By(peak[^1], x[4], x[5]);
        if (common.Count > 0) common[0] = By(common[0], x[6], x[7]);
        if (common.Count > 1) common[^1] = By(common[^1], x[8], x[9]);
        double Block(double c, int k) => x.Length <= k || x[k] == 1 ? c : Farads((c > 0 ? c : PaBoard.Short(b)) * x[k]);
        return b with
        {
            GateBlock = (Block(b.GateBlock.Main, Out + In), Block(b.GateBlock.Peaking, Out + In + 1)), OutBlock = Block(b.OutBlock, OutBlock),
            Main = main, Peaking = peak, Common = common, OutputShunt = Farads(b.OutputShunt * x[8]),
            // with capacitors the first four are theirs, to a femtofarad: a trim's own steps are small
            Caps = [.. b.Caps.Select((c, k) => (Farads(c.Gate * x[Out + 2 * k]), Farads(c.Splitter * x[Out + 2 * k + 1])))],
            Gates = b.Caps.Count > 0 ? [] : [.. b.Gates.Select((g, k) => By(g, x[Out + 2 * k], x[Out + 2 * k + 1]))],
            Runs = [.. b.Runs.Select((r, k) => By(r, 1, x[Out + 4 + k]))], LagDeg = b.LagDeg + 90 * (x[Out + 6] - 1),
        };
    }

    /// <summary>Whether a design has what a number of the trim moves: one path has no peaking line, gate or bias, and no lag.</summary>
    private static bool Moves(BoardSpec b, int k) => b.Runs.Count > 1
        || k is not (2 or 3 or 4 or 5 or Out + 2 or Out + 3 or Out + 5 or Out + In - 1 or Out + In + 1 or GateC + 1 or Bias) && (k is not (6 or 7) || b.Common.Count > 0) && (k is not (8 or 9) || b.Common.Count > 1 || b.OutputShunt > 0);

    /// <summary>A product with the board and the gate capacitors a rematch on 3D made.</summary>
    private static PackagedSpec With(PackagedSpec s, BoardSpec start, double[] x) => s with { Board = With(start, x), InputMatch = Gates(s.InputMatch, x) };

    private static IReadOnlyList<PackageInput?> Gates(IReadOnlyList<PackageInput?> match, double[] x) => x.Length <= GateC + 1 ? match : [.. match.Select((m, k) => m is null || x[GateC + k] == 1 ? m : m with { CGate = Farads(m.CGate * x[GateC + k]) })];

    /// <summary>The gate capacitors as the board's last trim has them: a rematch on 3D moves them with the board, and they last as long as it does. One typed since is taken as typed.</summary>
    public static IReadOnlyList<PackageInput?> Gates(Inputs inp, IReadOnlyList<PackageInput?> match, BoardSpec? cut, SplitterDesign? s, JsonNode? state)
        => cut is null || Held(cut, s, state) is not { } held ? match : Gates(match, OnGates(inp, match, held.X, state));

    /// <summary>A trim's numbers with the gate capacitors' as they are now: a capacitor sized to other wires keeps the farads it was given.</summary>
    private static double[] OnGates(Inputs inp, IReadOnlyList<PackageInput?> match, double[] x, JsonNode? state)
    {
        if (x.Length <= GateC + 1 || state?["board"]?["gates"] is not JsonArray had || state["board"]!["typed"] is not JsonArray typed) return x;
        double[] y = [.. x];
        for (int k = 0; k < inp.Paths.Count; k++)
            if (match[k] is { CGate: > 0 } m) y[GateC + k] = Math.Abs(Typed(inp)[k] - (double)typed[k]!) > 1e-15 ? 1 : (double)had[k]! / m.CGate is var r && Math.Abs(r - 1) < 1e-9 ? 1 : r;
        return y;
    }

    private static double[] Typed(Inputs inp) => [.. inp.Paths.Select(q => q.Path.Id).Select(d => inp.InParts.FirstOrDefault(r => r.Device == d).C)];

    private static double Farads(double c) => Math.Round(c * 1e15) / 1e15;

    /// <param name="onEm">Rematch on 3D: from the board as it is, on the solved package.</param>
    /// <param name="tune">Tune parts: from the board as it is, on the models, its capacitors, the package's, the wires and the peaking gate's voltage as well as its lines.</param>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages, bool onEm = false, JsonObject? set = null, bool tune = false)
    {
        bool from = onEm || tune;
        void Error(string s) => messages.Add(Designer.Msg("error", s));
        if (Designer.Host is null || Designer.Staging is null) { Error("Designing the board runs inside circuitRF."); return null; }
        if (Networks.PackagedPlan(inp, h, id) is not { } plan) { Error("The board needs a package."); return null; }
        var p4 = Networks.Compute(inp, h, state);
        var q = InputStep.Compute(inp, p4, state);
        var spec = CircuitStep.Spec(inp, p4, q);
        var bare = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        bare.Remove("board");
        // said now, not after a trim that cannot put it right
        if (Networks.Start(inp, p4, spec, from ? state : null) is { } cutFirst && Refusal(cutFirst, inp) is { } no) { Error(no); return null; }
        var s = Networks.Packaged(inp, p4, bare, plan, spec);
        if (from) s = s with { Board = Networks.Start(inp, p4, spec, state) };
        if (s.Board is not { } start || !Networks.Fed(inp, spec, out var split))
        {
            Error(inp.OnePath ? "The board needs a PCB technology and a designed input." : "The board needs a PCB technology, a designed input and a Wilkinson splitter.");
            return null;
        }

        // Design board goes on from its last trim of this very board; a rematch from the board as it was cut, though other wires or values have moved its start since
        var held = Held(start, split, state);
        bool on = held is { Moved: false } || from && held is not null;
        if (on && held is { } kept0) (start, held) = (kept0.Start, kept0 with { X = OnGates(inp, s.InputMatch, kept0.X, state) });
        (Func<string, double[], string> Package, Func<string, double[], string> All, (string Name, double L)[] Loops, Func<Func<IReadOnlyList<PlacedCell>, string, double[], string>?> Lines)? solved = null;
        if (onEm)
        {
            if (!on || spec.Models is null) { Error("Press Design board first."); return null; }
            if (EmStep.ByHand(inp, state) is { } hand) { Error(hand); return null; }
            if ((solved = EmStep.Trial(inp, id, state, PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)), start.Centre, messages)) is null) { Error(ShieldStep.On(inp) ? "Rematch without the shield: turn Shield off, Place and Run 3D EM, then turn it on to check the result under it." : "Run 3D EM first, on the design as it is."); return null; }
        }
        if (tune)
        {
            if (!on || spec.Models is null) { Error(spec.Models is null ? "Tune parts needs a Device model." : "Press Design board first."); return null; }
            if ((solved = EmStep.OnModels(inp, id, PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)), start.Centre, messages)) is null) { if (messages.Count == 0) Error("The package's wires could not be read from this design."); return null; }
        }
        double lo = p4.Spec.Low, hi = p4.Spec.High;
        const int Points = 3;
        Complex[][,]? Run(string cnl, string stem)
        {
            if (TuneStep.Run(inp, id, cnl, stem, messages, "Design board") is not { } npy) return null;
            var sm = npy.SMatrix("S", 2 + 2 * inp.Paths.Count).S;
            if (sm.Count == Points) return [.. sm];
            Error($"{stem} gave {sm.Count} of {Points} frequencies.");
            return null;
        }
        if (PackagedPlacement.BoardBench(s, false, lo, hi, Points) is not { } wantCnl || Run(wantCnl, "pa-board-design") is not { } want)
        {
            if (messages.Count == 0) Error("The board could not be drawn from this design.");
            return null;
        }
        int runs = 0;
        Complex[][,]? Got(double[] x) { runs++; return PackagedPlacement.BoardBench(With(s, start, x), true, lo, hi, Points) is { } cnl ? Run(cnl, "pa-board") : null; }

        double[] at = [.. Enumerable.Repeat(1.0, Wired)];
        if (Got(at) is not { } first) { if (messages.Count == 0) Error("The board could not be drawn from this design."); return null; }

        // ports: 1 in, 2 out, 3 and 4 the gates' leads, 5 and 6 the drains', or with one path 3 the gate's and 4 the drain's. A delay common to both paths is no matter, so what reaches the two is compared as a ratio
        static double[] Parts(Complex c, double weight) => [weight * c.Real, weight * c.Imaginary];
        double[] Residual(Complex[][,] g, int a, int b, int far, double[] x, int from, int n) =>
        [
            .. Enumerable.Range(0, Points).SelectMany(i => a == b ? Parts(g[i][a, a] - want[i][a, a], 1) : (double[])
            [
                .. Parts(g[i][a, a] - want[i][a, a], 1), .. Parts(g[i][b, b] - want[i][b, b], 1), .. Parts(g[i][a, b] - want[i][a, b], 1),
                .. Parts(g[i][a, far] / g[i][b, far] - want[i][a, far] / want[i][b, far], 0.5),
            ]),
            .. Enumerable.Range(from, n).Select(k => 0.01 * (x[k] - 1)),       // with nothing to move it, a number stays where it is
            2 * PaBoard.NodeShort(With(start, x)), .. start.Caps.Count == 0 ? [] : PaBoard.Undrawable(With(start, x), Networks.GateRise(start)).Select(v => 0.5 * v),
        ];
        double widest = Networks.WidestAtLead(inp);
        bool failed = false;
        void Fit(int a, int b, int far, int from, int n, double[] low, double[] high)
        {
            var x = at.Skip(from).Take(n).ToArray();
            TwoWayFit.Solve(v =>
            {
                double[] full = [.. at];
                v.CopyTo(full, from);
                if (failed || Got(full) is not { } g) { failed = true; return [.. Enumerable.Repeat(double.NaN, Points * (a == b ? 2 : 8) + n + (start.Caps.Count == 0 ? 1 : a == b ? 2 : 4))]; }
                return Residual(g, a, b, far, full, from, n);
            }, x, low, high);
            x.CopyTo(at, from);
        }
        double Wide(Strip l) => Math.Max(1, Math.Min(1.6, widest / l.Width));
        // a peaking path of one line has that line at the lead
        double onlyPeaking = start.Peaking.Count == 1 ? Wide(start.Peaking[0]) : 1.8;
        Designer.Say("Trimming the board's output lines", 0.1);
        // pressed again on the same design, the lines go on from where the last run left them
        if (on) at = [.. held!.Value.X.Concat(Enumerable.Repeat(1.0, Wired)).Take(Wired)];
        // unless what is drawn from them has changed since: a trim that far off is no place to go on from
        double left = Math.Max(2.5, 1.1 * Reached(state));
        if (on && !from && (Got(at) is not { } kept || Enumerable.Range(2, 2 * inp.Paths.Count).Any(port => Enumerable.Range(0, Points).Any(i => Off(kept, port, i) > left))))
        {
            (on, at) = (false, [.. Enumerable.Repeat(1.0, Wired)]);
            messages.Add(Designer.Msg("info", "The last trim no longer fits this board: started again."));
        }
        var (gateA, gateB, drainA, drainB) = inp.OnePath ? (2, 2, 3, 3) : (2, 3, 4, 5);
        if (!on) Fit(drainA, drainB, 1, 0, Out, [0.6, 0.6, 0.6, 0.4, 0.5, 0.7, 0.5, 0.6, 0.5, 0.4], [start.Main.Count == 0 ? 1.4 : Wide(start.Main[^1]), 1.4, start.Peaking.Count == 0 ? 1.4 : Wide(start.Peaking[0]), 1.6, onlyPeaking, 1.4, 1.5, 1.4, 2, 1.8]);
        Designer.Say("Trimming the board's input lines", 0.6);
        if (on) { }
        else if (start.Caps.Count == 0) Fit(gateA, gateB, 0, Out, In, [0.5, 0.6, 0.5, 0.6, 0.6, 0.6, 0.5], [2, 1.4, 2, 1.4, 1.6, 1.6, 1.6]);
        else
        {
            // one path has no lag to keep on the line between its capacitors, and a gate of high Q has more than one place to stop: from three lengths, the shortest of the good ones
            double line = inp.OnePath ? 2.6 : 1.6;
            var (fits, before0) = (new List<(double Worst, double[] At)>(), at);
            foreach (double length in inp.OnePath ? new[] { 1.0, 1.5, 2.1 } : [1.0])
            {
                at = [.. before0];
                at[Out + 4] = length;
                Fit(gateA, gateB, 0, Out, In, [0.2, 0.2, 0.2, 0.2, 0.7, 0.7, 0.5], [3, 3, 3, 3, line, line, 1.6]);
                if (failed || !inp.OnePath) break;
                if (Got(at) is not { } tried) { failed = true; break; }
                fits.Add((Enumerable.Range(0, Points).Max(i => Off(tried, 2, i)), at));
            }
            if (fits.Count > 0 && !failed) at = fits.Where(q => q.Worst <= Math.Max(1.5, 1.1 * fits.Min(v => v.Worst))).MinBy(q => q.At[Out + 4]).At;
            // the capacitors to a tenth of a picofarad, as they are sold, and the lines once more around them
            double[] of = [.. start.Caps.SelectMany(c => new[] { c.Gate, c.Splitter })];
            for (int k = 0; k < of.Length; k++) at[Out + k] = Math.Max(0.1e-12, Math.Round(of[k] * at[Out + k] * 1e13) / 1e13) / of[k];
            Fit(gateA, gateB, 0, Out + 4, 3, [0.7, 0.7, 0.5], [line, line, 1.6]);
        }
        if (failed || Got(at) is not { } last) { if (messages.Count == 0) Error("The board could not be simulated."); return null; }

        // capacitors to a tenth of a picofarad, as they are sold
        double[] Snapped(double[] x)
        {
            double[] v = [.. x];
            double[] of = [.. start.Caps.SelectMany(c => new[] { c.Gate, c.Splitter })];
            for (int k = 0; k < of.Length; k++) v[Out + k] = Math.Max(0.1e-12, Math.Round(of[k] * v[Out + k] * 1e13) / 1e13) / of[k];
            double Tenth(double farads, double x) => x == 1 || !(farads > 0) ? x : Math.Max(0.1e-12, Math.Round(farads * x * 1e13) / 1e13) / farads;
            var b = s.Board!;
            v[Out + In] = Tenth(b.GateBlock.Main > 0 ? b.GateBlock.Main : PaBoard.Short(b), v[Out + In]); v[Out + In + 1] = Tenth(b.GateBlock.Peaking > 0 ? b.GateBlock.Peaking : PaBoard.Short(b), v[Out + In + 1]);
            v[OutBlock] = Tenth(b.OutBlock > 0 ? b.OutBlock : PaBoard.Short(b), v[OutBlock]);
            for (int k = 0; k < inp.Paths.Count; k++) v[GateC + k] = Tenth(s.InputMatch[k]?.CGate ?? 0, v[GateC + k]);
            v[Bias] = v[Bias] == 1 ? 1 : Math.Round(inp.Peaking.Vgs * v[Bias] * 100) / 100 / inp.Peaking.Vgs;
            return v;
        }
        double needed = inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10);     // the signal's own peak, W
        // what the transistor makes of it: from here the lines go where the model gives the peak power and the efficiency, not where the ideal network does
        var (before, after) = (Array.Empty<OnModel>(), Array.Empty<OnModel>());
        (double Mu, double At, string Class)? least1 = null;
        if (spec.Models is not null)
        {
            double[] low = [0.6, 0.6, 0.6, 0.4, 0.5, 0.7, 0.5, 0.6, 0.5, 0.4], high = [start.Main.Count == 0 ? 1.4 : Wide(start.Main[^1]), 1.4, start.Peaking.Count == 0 ? 1.4 : Wide(start.Peaking[0]), 1.6, onlyPeaking, 1.4, 1.5, 1.4, 2, 1.8];
            // on 3D the wires move with the board: the loops' lengths follow the board's numbers, 1 as they are
            double[] has = [.. solved?.Loops.Select(l => l.L) ?? []];
            string[] arrays = [.. solved?.Loops.Select(l => l.Name) ?? []];
            bool wires = has.Length > 0;
            var loops = Networks.Loops(p4, state);
            var known = wires ? arrays.Select(n => loops.GetValueOrDefault(n)).ToArray() : [];
            if (known.Any(h => !(h > 0))) { Error("Press Simulate wires first."); return null; }
            // a loop's length follows its height by about half
            double[] least = [.. known.Select(h => Math.Max(0.6, 1 - 0.55 * (1 - Networks.LoopMin / h)))];
            // and how short they get is simulated once: a search that counts on less than the lowest loop gives lost 2 dB when it was built
            if (wires && Networks.Physical(inp, h, id, state, [], messages, grow: arrays.Select((n, k) => (n, L: -has[k])).ToDictionary(g => g.n, g => g.L)) is { } lowest)
                least = [.. least.Select((v, k) => Math.Clamp(1 + (double)lowest["grown"]![arrays[k]]! / has[k], v, 1))];
            low = [.. low, .. least];
            high = [.. high, .. known.Select((h, k) => inp.Low.Contains(arrays[k]) ? 1 : Math.Clamp(1 + 0.55 * (Networks.LoopMax / h - 1), 1, 1.4))];
            double[]? Made(double[] x)
            {
                double[] v = Snapped(x);
                if (!wires) return v;
                if (Networks.Physical(inp, h, id, state, [], messages, grow: arrays.Select((n, k) => (n, L: has[k] * (x[Wired + k] - 1))).ToDictionary(g => g.n, g => g.L)) is not { } made) return null;
                for (int k = 0; k < arrays.Length; k++) v[Wired + k] = 1 + (double)made["grown"]![arrays[k]]! / has[k];
                bare["emLoops"] = Networks.Kept(p4, made["loops"]!);
                var said = arrays.Select(n => (n, Was: F((double)made["was"]![n]! * 1e3, "0.00"), Now: F((double)made["loops"]![n]! * 1e3, "0.00"))).Where(g => g.Was != g.Now).Select(g => $"{g.n} {g.Was} → {g.Now}");
                if (string.Join(", ", said) is { Length: > 0 } text) messages.Add(Designer.Msg("info", $"Loop heights, mm: {text}."));
                if (string.Join(", ", arrays.Where(n => (double)made["loops"]![n]! <= Networks.LoopMin + 1e-6)) is { Length: > 0 } low0) messages.Add(Designer.Msg("info", $"As low as they go: {low0}. For less inductance add a wire."));
                return v;
            }
            double[] all = [.. at, .. known.Select(_ => 1.0)];
            if (Polish(inp, id, v => With(s, start, v), v => [2 * PaBoard.NodeWall(With(start, v)), .. start.Caps.Count == 0 ? [] : PaBoard.Walls(With(start, v), Networks.GateRise(start))], all, low, high, needed, [lo, (lo + hi) / 2, hi],
                state?["tuned"] is not null && !TuneStep.Stale(inp, p4, state) ? 1.05 : 1.5, messages, solved, from ? Made : Snapped, state?["board"]?["design"], tune ? Kept(inp, state!) : null) is not { } polished) return null;
            at = all[..Wired];
            if (from)
            {
                var (drawn, tuned) = (With(s, start, held!.Value.X), With(s, start, at));
                double[] Of(PackagedSpec q) => [.. new[] { q.Board!.GateBlock.Main, q.Board.GateBlock.Peaking, q.Board.OutBlock }.Select(c => c > 0 ? c : PaBoard.Short(q.Board)), .. q.InputMatch.Select(m => m?.CGate ?? 0)];
                string parts = string.Join(", ", (inp.OnePath ? new[] { "gate block", "", "output block", "gate in the package" } : ["main gate block", "peaking gate block", "output block", "main gate in the package", "peaking gate in the package"])
                    .Zip(Of(drawn).Zip(Of(tuned))).Where(q => Math.Abs(q.Second.First - q.Second.Second) > 0.04e-12).Select(q => $"{q.First} {F(q.Second.First * 1e12, "0.0")} → {F(q.Second.Second * 1e12, "0.0")}"));
                if (parts.Length > 0) messages.Add(Designer.Msg("info", $"Capacitors, pF: {parts}."));
                if (at[Bias] != 1 && set is not null)
                {
                    string volts = $"{F(inp.Peaking.Vgs * at[Bias], "0.00")} V";
                    messages.Add(Designer.Msg("info", $"Peaking Vgs {F(inp.Peaking.Vgs, "0.00")} → {volts}."));
                    set["peakVgs"] = volts;
                }
                at[Bias] = 1;       // the parameter has it now
            }
            (before, after, least1) = polished;
        }

        // the worst mismatch over the band between what the design and the board show each lead
        double Off(Complex[][,] g, int p, int i)
        {
            var (u, v) = (g[i][p, p], want[i][p, p]);
            double r = ((u - v) / (1 - u * Complex.Conjugate(v))).Magnitude;
            return r < 1 ? (1 + r) / (1 - r) : double.PositiveInfinity;
        }
        double Apart(Complex[][,] g, int p) => Enumerable.Range(0, Points).Max(i => Off(g, p, i));
        string Over(Complex[][,] g, int p) => string.Join(" / ", Enumerable.Range(0, Points).Select(i => F(Off(g, p, i), "0.00")));
        var rows = Seen(inp.Paths.Count).Select((name, k) => new[] { name, Over(first, k + 2), Over(last, k + 2) }).ToArray();
        if (after.Length > 0)
            rows = [.. rows, .. after.Select((m, i) => new[] { $"{F(m.F / 1e6, "0")} MHz, η avg / peak", $"{F(before[i].Eff, "0.0")} % / {F(Dbm(before[i].Peak), "0.0")} dBm", $"{F(m.Eff, "0.0")} % / {F(Dbm(m.Peak), "0.0")} dBm" })];
        var b = With(start, at);
        var cut = new List<string[]>();
        void Line(string name, Strip l) => cut.Add([name, F(l.Width * 1e3, "0.00"), F(l.Length * 1e3, "0.0")]);
        foreach (var (name, lines) in inp.OnePath ? new[] { ("output", (IReadOnlyList<Strip>)[.. b.Main, .. b.Common]) } : [("main", b.Main), ("peaking", b.Peaking), ("after the node", b.Common)])
            for (int i = 0; i < lines.Count; i++) Line($"{name} {i + 1}", lines[i]);
        if (b.OutputShunt > 0) cut.Add(["output capacitors", $"2 × {F(b.OutputShunt * 1e12, "0.0")} pF", ""]);
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            string t = inp.OnePath ? "gate" : inp.Paths[k].Path.Id + " gate";
            if (b.Caps.Count == 0) { Line($"{t} 1", b.Runs[k]); Line($"{t} 2", b.Gates[k]); continue; }
            Line(t, b.Runs[k] with { Length = PaBoard.Way(b, k) });
            cut.Add([$"{t} capacitors", $"{F(b.Caps[k].Gate * 1e12, "0.0")} pF", $"{F(b.Caps[k].Splitter * 1e12, "0.0")} pF"]);
        }
        bare["board"] = new JsonObject
        {
            ["key"] = Key(start, split), ["gates"] = new JsonArray([.. With(s, start, at).InputMatch.Select(m => (JsonNode)(m?.CGate ?? 0))]), ["blocks"] = new JsonArray(inp.GateBlock.Main, inp.GateBlock.Peaking), ["typed"] = new JsonArray([.. Typed(inp).Select(c => (JsonNode)c)]), ["x"] = new JsonArray([.. at.Select(v => (JsonNode)v)]),
            ["match"] = Designer.Table(["Seen at the", "VSWR as drawn", "trimmed"], ["", "", ""], rows), ["cut"] = Designer.Table(["Board line", "Wide mm", "Long mm"], ["", "", ""], [.. cut]),
        };
        if (after.Length > 0)
            bare["board"]!["model"] = new JsonObject { ["eta"] = Math.Round(after.Min(m => m.Eff), 2), ["tone"] = Math.Round(after.Min(m => m.Tone), 2), ["peakDbm"] = Math.Round(Dbm(after.Min(m => m.Peak)), 2), ["from"] = onEm ? "3D EM, Rematch" : null, ["mu"] = least1 is { } l1 ? Math.Round(l1.Mu, 4) : null };
        // what the design gave on its line models, for a rematch to come back to
        if (after.Length > 0) bare["board"]!["design"] = onEm ? state!["board"]!["design"]?.DeepClone() ?? (state["board"]!["model"] is JsonObject { } m0 && m0["from"] is null ? new JsonObject { ["eta"] = m0["eta"]?.DeepClone() } : null) : new JsonObject { ["eta"] = Math.Round(after.Min(m => m.Eff), 2), ["gain"] = Math.Round(after.Min(m => m.Gain), 2), ["atPeak"] = Math.Round(after.Min(m => m.AtPeak), 1) };
        var leads = Enumerable.Range(2, 2 * inp.Paths.Count);
        double worst = leads.Max(p => Apart(last, p));
        if (onEm) messages.Add(Designer.Msg("info", $"Rematched on the solved package: gain {F(before.Min(m => m.Gain), "0.0")} → {F(after.Min(m => m.Gain), "0.0")} dB, worst in band. Place, then Run 3D EM to check it."));
        else if (tune) messages.Add(Designer.Msg("info", $"Parts tuned: worst in band η {F(before.Min(m => m.Eff), "0.0")} → {F(after.Min(m => m.Eff), "0.0")} %, peak {F(Dbm(before.Min(m => m.Peak)), "0.0")} → {F(Dbm(after.Min(m => m.Peak)), "0.0")} dBm, gain {F(before.Min(m => m.Gain), "0.0")} → {F(after.Min(m => m.Gain), "0.0")} dB. Place writes them."));
        else messages.Add(Designer.Msg(worst > 1.5 ? "warning" : "info", $"Board trimmed in {runs} runs: worst VSWR {F(worst, "0.00")} against the design, {F(leads.Max(p => Apart(first, p)), "0.00")} before. Place writes it."));
        if (PackagedPlacement.Cells(With(s, start, at)).FirstOrDefault(c => c.Size is not null) is { Size: { } size } placed)
        {
            messages.Add(Designer.Msg("info", $"Board: input side {F(size.Input * 1e3, "0.0")} mm (longest {F(b.MostInput * 1e3, "0.0")}), output side {F(size.Output * 1e3, "0.0")} mm ({F(b.MostOutput * 1e3, "0.0")}), {F(size.Width * 1e3, "0.0")} mm wide."));
            foreach (string n in placed.Notes) messages.Add(Designer.Msg("warning", n));
        }
        if (least1 is { } mu)
            messages.Add(Designer.Msg(mu.Mu < 1 ? "error" : "info", mu.Mu >= 1 ? $"Unconditionally stable on the board, {(inp.OnePath ? "as biased, pinched off and with more quiescent current" : "class AB and C")}: μ {F(mu.Mu, "0.000")} at least."
                : $"Not unconditionally stable on the board: μ {F(mu.Mu, "0.00")} at {F(mu.At / 1e9, "0.00")} GHz {(inp.OnePath ? mu.Class : $"with the peaking gate in class {mu.Class}")}." + (mu.At < 0.4 * inp.F0 ? " So far below the band, more Gate feed R steadies it." : tune ? " More Added gate R or a lower Gate wire loop steadies it." : onEm ? "" : " Press Tune parts.")));
        if (after.Length > 0)
        {
            double short_ = Dbm(needed) - Dbm(after.Min(m => m.Peak));
            messages.Add(Designer.Msg(short_ > 0.05 ? "warning" : "info", $"{(onEm ? "On 3D EM, expected" : "On the model")}: η {F(after.Min(m => m.Eff), "0.0")} % with the signal, peak {F(Dbm(after.Min(m => m.Peak)), "0.0")} dBm, worst in band"
                + (short_ > 0.05 ? $"; {F(short_, "0.0")} dB short of the peak." : ".")));
        }
        return bare;
    }

    private static double Dbm(double w) => 10 * Math.Log10(w * 1000);

    /// <summary>The board's amplifier on the model at one frequency: efficiency with the signal at average power and on one tone at it, %, and the most power it gives, W.</summary>
    private readonly record struct OnModel(double F, double Eff, double Tone, double Peak, double Gain)
    {
        /// <summary>How far the gain falls from its highest to the signal's peak, dB.</summary>
        public double Drop { get; init; }
        /// <summary>The efficiency at the most power, %.</summary>
        public double AtPeak { get; init; }
    }

    /// <summary>What a search in hand has found, and for which design: Stop drops its answer, and the next press takes this.</summary>
    private static (string For, double[] Now, OnModel[] Best)? _best;
    /// <summary>Whether a search on this design was stopped and has something to give.</summary>
    public static bool Stopped(Inputs inp, JsonNode? state) => _best is { } b && state is not null && b.For == Kept(inp, state);
    private static string Kept(Inputs inp, JsonNode state) => inp.HeavyKey() + state["board"]?.ToJsonString() + state["emLoops"]?.ToJsonString();

    /// <summary>The combiner's lines and the input's lag moved for the worst of the band on the transistor model: the peak power first, then the efficiency with
    /// the signal. The drive runs up to <paramref name="most"/> of the source's: a tuned one is deep in compression at 1 already. Each round simulates all its trial boards in one run, side by side. Null when stopped or failed, with its message.</summary>
    private static (OnModel[] Before, OnModel[] After, (double Mu, double At, string Class)? Least)? Polish(Inputs inp, JsonNode? id, Func<double[], PackagedSpec> board, Func<double[], double[]> walls, double[] at, double[] low, double[] high, double peak,
        double[] fs, double most, JsonArray messages, (Func<string, double[], string> Package, Func<string, double[], string> All, (string Name, double L)[] Loops, Func<Func<IReadOnlyList<PlacedCell>, string, double[], string>?> Lines)? solved, Func<double[], double[]?> snapped, JsonNode? design, string? wide)
    {
        // a solved package shows the gates something else too, so a rematch moves the input as well
        var has = board(at);
        IEnumerable<int> parts = [.. has.Board!.RealChips ? Enumerable.Range(Out + In, GateC - Out - In) : [], .. Enumerable.Range(0, inp.Paths.Count).Where(k => has.InputMatch[k] is { HasSeries: false }).Select(k => GateC + k), Bias];
        parts = [.. parts.Where(k => Moves(has.Board, k))];
        int[] moved = solved is null ? [.. Enumerable.Range(0, Out), Out + In - 1] : [.. Enumerable.Range(0, Out + In - 1), .. parts, .. Enumerable.Range(Wired, at.Length - Wired), Out + In - 1];     // the lag last
        moved = [.. moved.Where(k => k >= Wired || Moves(has.Board, k))];
        double Lo(int k) => k < Out ? solved is null ? low[k] : 0.7 * low[k] : k >= Wired ? low[k - Wired + Out] : k == Bias ? 0.75 : k == OutBlock ? 0.1 : k >= Out + In || k < Out + 4 ? 0.3 : 0.5;
        double Hi(int k) => k < Out ? high[k] : k >= Wired ? high[k - Wired + Out] : k == Bias ? 1.4 : k >= Out + In || k < Out + 4 ? 3 : 1.6;
        Func<string, double[], string> plain = (cnl, _) => cnl, on = solved is { } sol ? (cnl, x) => sol.Package(Gate(cnl, x[Bias]), x[Wired..]) : plain;
        Func<IReadOnlyList<PlacedCell>, string, double[], string>? lines = null;      // the half boards as solved, their lines moved as the models say
        // how far it is from unconditionally stable, class AB and class C, over what a solve can be trusted to; 0 where it is
        double? Unsteady(double[] x) => Least(x) is { } u ? Math.Max(0, 1.01 - u.Mu) : null;
        (double Mu, double At, string Class)? Least(double[] x)
        {
            var cells = PackagedPlacement.Cells(board(x)).ToList();
            if (cells.FirstOrDefault(c => c.Name.EndsWith("_board_driveup", StringComparison.Ordinal)) is not { } bench) return null;
            string text = lines is null ? on(bench.Cnl, x) : lines(cells, Gate(bench.Cnl, x[Bias]), x[Wired..]);
            return ReportStep.Whole(inp, id, text, fs[fs.Length / 2], messages, inp.OnePath ? null : inp.Peaking.Vgs * x[Bias]) is not { } runs ? null
                : runs.SelectMany((r, k) => r.Run.F.Zip(r.Run.Both).Where(q => q.First > (solved is null || wide is not null ? 0.09 : 0.2) * fs[0]).Select(q => (Math.Min(q.Second.Load, q.Second.Source), q.First, inp.BiasStates[k].Short))).MinBy(q => q.Item1);
        }
        OnModel[][]? Run(IReadOnlyList<double[]> boards, bool fine = false)
        {
            var texts = new List<string>();
            foreach (var x in boards)
            {
                var cells = PackagedPlacement.Cells(board(x)).ToList();
                if (cells.FirstOrDefault(c => c.Name.EndsWith("_board_driveup", StringComparison.Ordinal)) is not { } bench) return null;
                texts.Add(lines is null ? on(bench.Cnl, x) : lines(cells, Gate(bench.Cnl, x[Bias]), x[Wired..]));
            }
            return Simulate(texts, fine, () =>
            {
                var each = new List<OnModel[]>();
                foreach (var x in boards) if (Run([x], fine) is { } one) each.Add(one[0]); else return null;
                return [.. each];
            });
        }
        OnModel[][]? Simulate(IReadOnlyList<string> texts, bool fine, Func<OnModel[][]?> apart)
        {
            if (Together(texts, fs, fine ? $"Start=0.05 Stop={F(most, "R")} Step=0.05" : $"Values=\"{Drives(most)}\"") is not { } cnl)
            {
                // a longer or shorter way round has other corners, so these boards are not one netlist: each on its own
                if (texts.Count == 1) { messages.Add(Designer.Msg("error", "Design board: the board's bench could not be read.")); return null; }
                return apart();
            }
            if (TuneStep.Run(inp, id, cnl, "pa-board-model", messages, "Design board", partial: true) is not { } npy) return null;
            var (p, shape) = npy.Reals("Pout_W");
            var (dc, _) = npy.Reals("Pdc_W");
            var (db, _) = npy.Reals("Gain_dB");
            int nd = shape[^1];
            return [.. Enumerable.Range(0, texts.Count).Select(c => fs.Select((f, i) =>
            {
                var (pw, pd) = (p[((c * fs.Length + i) * nd)..((c * fs.Length + i + 1) * nd)], dc[((c * fs.Length + i) * nd)..((c * fs.Length + i + 1) * nd)]);
                // a drive that did not converge is left out; a board with too few left is no better than one that gives nothing
                var good = Enumerable.Range(0, nd).Where(j => double.IsFinite(pw[j]) && double.IsFinite(pd[j])).ToArray();
                if (good.Length < 3) return new OnModel(f, 0, 0, 1, 0);
                double[] gain = [.. good.Select(j => db[(c * fs.Length + i) * nd + j])];
                (pw, pd) = ([.. good.Select(j => pw[j])], [.. good.Select(j => pd[j])]);
                // short of the average power there is no efficiency at it, and near no current the ratio is any number
                if (pw.Max() < inp.AveragePower) return new OnModel(f, 0, 0, Math.Max(pw.Max(), 1e-3), gain.Max());
                return new OnModel(f, 100 * TuneStep.Averaged(pw, pd, inp.AveragePower, inp.Distribution),
                    100 * TuneStep.AtPower(pw, [.. pw.Zip(pd, (a, b) => b > 0 ? a / b : 0)], inp.AveragePower), pw.Max(), TuneStep.AtPower(pw, gain, inp.AveragePower))
                    { Drop = gain.Max() - TuneStep.AtPower(pw, gain, Math.Min(peak, pw.Max())), AtPeak = 100 * pw.Max() / Math.Max(pd[Array.IndexOf(pw, pw.Max())], 1e-9) };
            }).ToArray())];
        }
        double[] now = [.. at], at0 = [.. at];
        double aim = inp.OnePath ? 40 : 66;      // a little more than such an amplifier gives with a signal of 8 dB: there is always something to gain
        const double Wall = 20;
        // a tenth of a dB of peak power is worth a few points of efficiency until there is enough of it: it is what the board was asked for
        double goal = Dbm(peak) + (Networks.Leadless ? 0.3 : 0.15);      // short wires, and few of them: their spread costs a small product more
        double[]? gains = null;     // what the line models gave, for a rematch to come back to
        OnModel[]? aims = null;
        var off = fs.Select(_ => (Eff: 0.0, Tone: 0.0, Db: 0.0, Gain: 0.0, Top: 0.0)).ToArray();
        // what the board's own solves add to its line models, as it was at the board solved
        OnModel[] Moved(OnModel[] m) => [.. m.Select((q, i) => q with { Eff = q.Eff + off[i].Eff, Tone = q.Tone + off[i].Tone, Peak = q.Peak * Math.Pow(10, off[i].Db / 10), Gain = q.Gain + off[i].Gain, AtPeak = q.AtPeak + off[i].Top })];
        // a rematch steers by the efficiency at the peak and the gain as well, each as the line models gave it: by average efficiency and peak power alone it stopped 1 to 2 dB short
        double[] Miss(OnModel[] raw, double[] x) => Moved(raw) is var m ? [.. m.Select((q, i) => aims is { } a ? Math.Max(-0.2, (a[i].Eff + 1 - q.Eff) / 3) : (aim - q.Eff) / 10), .. m.Select(q => Math.Max(0, goal - Dbm(q.Peak)) * 6), .. m.Select((q, i) => gains is null ? 0 : 2 * Math.Max(0, gains[i] - q.Gain)),
            .. m.Select((q, i) => aims is { } a ? Math.Max(0, a[i].AtPeak - q.AtPeak) / 5 : 0), .. m.Select(q => inp.BoardAmAm > 0 ? 1.5 * Math.Max(0, q.Drop - inp.BoardAmAm) : 0), .. moved.Select(k => 0.1 * (x[k] - at0[k])), .. m.Select(q => Networks.Leadless ? 1.5 * Math.Max(0, inp.GainGoal + 0.2 - q.Gain) : 0), .. walls(x).Select(v => Wall * Math.Max(0, v))] : [];
        double Cost(double[] r) => r.Sum(v => v * v);
        // a result on every solve as one the offsets are still to be added to
        OnModel[] Told(OnModel[] m) => [.. m.Select((q, i) => q with { Eff = q.Eff - off[i].Eff, Tone = q.Tone - off[i].Tone, Peak = q.Peak * Math.Pow(10, -off[i].Db / 10), Gain = q.Gain - off[i].Gain, AtPeak = q.AtPeak - off[i].Top })];
        // as good as the design was on its line models: the peak it needs, a point of efficiency, 0.7 dB of gain
        bool Enough(OnModel[] m) => design?["eta"] is { } eta && m.Min(q => q.Eff) > (double)eta - 1 && Dbm(m.Min(q => q.Peak)) > Dbm(peak) && m.Min(q => q.Gain) > gains!.Min() - 0.7;
        // a step that would go through a wall of what can be drawn is solved again with that wall in it, so it goes along
        double[] Stepped(double[] now, double[][] slope, double[] miss, double damping)
        {
            double[] at = walls(now);
            int first = miss.Length - at.Length;
            var rise = moved.Select(k => { double[] v = [.. now]; v[k] += 1e-3; return walls(v).Select((w, i) => 1e3 * (w - at[i])).ToArray(); }).ToArray();
            bool[] hit = [.. at.Select(w => w > 0)];
            double[] to = now;
            for (int pass = 0; pass <= at.Length; pass++)
            {
                double[] r = [.. miss.Select((v, i) => i < first ? v : hit[i - first] ? Wall * at[i - first] : 0)];
                double[][] g = [.. slope.Select((q, j) => q.Select((v, i) => i < first ? v : hit[i - first] ? Wall * rise[j][i - first] : 0).ToArray())];
                if (TwoWayFit.Step(g, r, damping) is not { } dx) return [.. now];
                to = [.. now.Select((v, k) => Array.IndexOf(moved, k) is >= 0 and int j ? Math.Clamp(v + Math.Clamp(dx[j], -0.15, 0.15), Lo(k), Hi(k)) : v)];
                double[] then = walls(to);
                bool more = false;
                for (int i = 0; i < hit.Length; i++) if (then[i] > 0 && !hit[i]) hit[i] = more = true;
                if (!more) break;
            }
            return to;
        }

        Designer.Say("The board on the model", 0.75);
        // on 3D, the parts and the wires are searched on every solve as it is: another chip value changes no geometry. The lines come after, where that is not enough
        Func<string, double[], string> partly = on, whole = solved is { } every3 ? (cnl, x) => every3.All(Gate(cnl, x[Bias]), x[Wired..]) : on;
        if (wide is not null)
        {
            // no design to come back to: more than such an amplifier gives, so that there is always something to gain
            on = whole;
            gains = [.. fs.Select(_ => inp.GainGoal)];
            aims = [.. fs.Select(f => new OnModel(f, aim + 3, 0, 1, 0))];
        }
        else if (solved is not null)
        {
            on = plain;
            if (Run([now]) is not { } circuit) return null;
            // the design's own gain, kept from before any rematch: the line models read wrong after one
            gains = design?["gain"] is { } g ? [.. fs.Select(_ => (double)g)] : [.. circuit[0].Select(q => q.Gain)];
            aims = [.. circuit[0].Select(q => q with { Eff = design?["eta"] is { } eta ? (double)eta : q.Eff, AtPeak = design?["atPeak"] is { } top ? (double)top : q.AtPeak })];
            on = whole;
        }
        if (Run([now]) is not { } first) return null;
        var (best, miss) = (first[0], Miss(first[0], now));
        const double Step = 0.03;
        int Rounds = solved is null ? 4 : wide is not null ? 8 : 20;
        // the wires alone first: they have no corners to run into, where a board at the edge of a layout holds back whatever moves with it
        int[] every = moved, loops = [.. moved.Where(k => k >= Wired)], values = solved is null ? [] : [.. Enumerable.Range(Out, 4).Where(k => has.Board!.Caps.Count > 0 && Moves(has.Board, k)), .. parts, .. loops];
        // a small product's gates are far from the devices the input was matched on, so its input goes where the model wants it as well
        int[] input = solved is null && Networks.Leadless ? [.. Enumerable.Range(0, Out + In).Where(k => Moves(has.Board!, k))] : [];
        if (wide is not null && _best is { } had && had.For == wide)
        {
            (now, best) = (had.Now, had.Best);
            messages.Add(Designer.Msg("info", "The best before Stop. Press again to search on from it."));
        }
        else had = default;
        foreach (var set in had.For is not null ? Array.Empty<int[]>() : wide is not null ? [values, every] : solved is not null ? [loops, values, every] : [every, input])
        {
            if (set.Length == 0) continue;
            double[] back = now;
            var stood = best;
            if (solved is not null && set == every)
            {
                if (Enough(best)) break;
                // each half board is its solve while its lines stay, and moves with its line models from there; what is left between the two at the start is carried along
                on = partly;
                lines = solved.Value.Lines();
                if (Run([now]) is not { } part) return null;
                off = [.. best.Zip(part[0], (a, b) => (a.Eff - b.Eff, a.Tone - b.Tone, Dbm(a.Peak) - Dbm(b.Peak), a.Gain - b.Gain, a.AtPeak - b.AtPeak))];
                best = part[0];
            }
            if (solved is not null && set == values && !Enough(best))
            {
                // step by step it ends in whichever corner is near: chips, wires and bias trade against each other in a narrow valley, so they are searched wide from the best so far
                if (Wide() is not { } found) return null;
                messages.Add(Designer.Msg("info", $"Searched wide: η {F(best.Min(m => m.Eff), "0.0")} → {F(found.Best.Min(m => m.Eff), "0.0")} %, peak {F(Dbm(best.Min(m => m.Peak)), "0.0")} → {F(Dbm(found.Best.Min(m => m.Peak)), "0.0")} dBm."));
                (now, best) = found;
                (back, stood) = (now, best);
            }
            moved = set;
            int rounds = set == input ? 2 * Rounds : Rounds;
            miss = Miss(best, now);
            double damping = 0.3;
            for (int round = 0; round < rounds; round++)
            {
                Designer.Say($"{(set == loops ? "The wires" : set == values ? "Parts and wires" : "The board's lines")} on the model, round {round + 1} of {rounds}: η {F(Moved(best).Min(m => m.Eff), "0.0")} %, peak {F(Dbm(Moved(best).Min(m => m.Peak)), "0.0")} dBm", 0.78 + 0.17 * round / rounds);
                var steps = moved.Select(k => now[k] + Step <= Hi(k) ? Step : -Step).ToArray();
                double[] Aside(int j, double step) { double[] v = [.. now]; v[moved[j]] += step; return v; }
                int lag = moved.Length - 1;
                if (Run([.. steps.Select((step, j) => Aside(j, step)), Aside(lag, -steps[lag])]) is not { } around) return null;
                // the lag is another line's either way, so each way has a slope of its own: the better one counts
                if (Cost(Miss(around[^1], Aside(lag, -steps[lag]))) < Cost(Miss(around[lag], Aside(lag, steps[lag])))) (steps[lag], around[lag]) = (-steps[lag], around[^1]);
                var slope = moved.Select((k, j) => { var m = Miss(around[j], Aside(j, steps[j])); return m.Select((q, i) => (q - miss[i]) / steps[j]).ToArray(); }).ToArray();
                double[] dampings = [damping / 9, damping / 3, damping, damping * 3, damping * 9, damping * 40];
                var trials = dampings.Select(d => Stepped(now, slope, miss, d)).ToList();
                if (Run(trials) is not { } tried) return null;
                int pick = Enumerable.Range(0, trials.Count).MinBy(i => Cost(Miss(tried[i], trials[i])));
                var got = Miss(tried[pick], trials[pick]);
                double gain = Cost(miss) - Cost(got);
                if (gain <= 0) { damping *= 40; if (damping > 1e3) break; continue; }
                (now, best, miss, damping) = (trials[pick], tried[pick], got, dampings[pick]);
                if (wide is not null && set == values) _best = (wide, now, best);
                if (gain < 0.01) break;
            }
            if (solved is not null) messages.Add(Designer.Msg("info", $"{(set == loops ? "Wires" : set == values ? "Parts and wires" : "Lines")}: η {F(Moved(stood).Min(m => m.Eff), "0.0")} → {F(Moved(best).Min(m => m.Eff), "0.0")} %, peak {F(Dbm(Moved(stood).Min(m => m.Peak)), "0.0")} → {F(Dbm(Moved(best).Min(m => m.Peak)), "0.0")} dBm."));
            // step by step nobody looks at the stability
            if (solved is not null && set == values && back != now && !(Unsteady(now) <= Math.Max(1e-3, Unsteady(back) ?? 0))) (now, best) = (back, stood);
            // other lines are a new solve on a guess: they have to promise something
            if (solved is not null && set == every && (Unsteady(now) is not 0.0 || Cost(Miss(best, now)) > (wide is null ? 0.85 : 1) * Cost(Miss(Told(stood), back)))) (now, on, lines, off) = (back, whole, null, [.. off.Select(_ => (0.0, 0.0, 0.0, 0.0, 0.0))]);
        }
        // the parts and the wires on every solve as it is, a generation at a time
        (double[] Now, OnModel[] Best)? Wide()
        {
            double Unit(int k) => k == Bias ? 0.06 : k >= Wired ? 0.08 : 0.15;      // the valley is narrow: twice these steps found nothing in it
            double[] from = now;
            double[] At(double[] u) { double[] v = [.. from]; for (int j = 0; j < values.Length; j++) v[values[j]] = Math.Clamp(from[values[j]] * Math.Exp(Unit(values[j]) * u[j]), Lo(values[j]), Hi(values[j])); return v; }
            // outside its range a part stays at the end, and costs by how far it asked to go: the search turns back by itself
            double Past(double[] u, double[] v) => values.Select((k, j) => Math.Log(from[k] * Math.Exp(Unit(k) * u[j]) / v[k]) / Unit(k)).Sum(d => 0.1 * d * d);
            (double[] Now, OnModel[] Best) top = (now, best);
            const int Turns = 60, Many = 18;
            const double Steadier = 100;      // a hundredth of μ is worth as much as a tenth of a dB of peak power
            if (Unsteady(now) is not { } first0) return null;
            double least = Cost(Miss(best, now)) + Steadier * first0;
            var search = new CovarianceSearch(new double[values.Length], 0.6, Many);
            for (int turn = 0, idle = 0; turn < Turns && idle < 18; turn++)
            {
                Designer.Say($"Parts and wires, searched wide, {turn + 1} of {Turns}: η {F(top.Best.Min(m => m.Eff), "0.0")} %, peak {F(Dbm(top.Best.Min(m => m.Peak)), "0.0")} dBm", 0.8 + 0.12 * turn / Turns);
                var asked = search.Ask();
                double[][] trials = [.. asked.Select(At)];
                if (Run(trials) is not { } got) return null;
                double[] cost = [.. got.Select((m, i) => Cost(Miss(m, trials[i])))];
                // a two-port run each, class AB and C: only for what could lead
                int[] ahead = [.. Enumerable.Range(0, cost.Length).OrderBy(i => cost[i]).Take(4)];
                foreach (int i in ahead) { if (Unsteady(trials[i]) is not { } u) return null; cost[i] += Steadier * u; }
                search.Tell([.. cost.Select((c, i) => c + Past(asked[i], trials[i]))]);
                int pick = ahead.MinBy(i => cost[i]);
                idle = cost[pick] < 0.98 * least ? 0 : idle + 1;
                if (cost[pick] < least) (least, top) = (cost[pick], (trials[pick], got[pick]));
                if (wide is not null) _best = (wide, top.Now, top.Best);
            }
            return top;
        }
        if (snapped(now) is not { } real) return null;
        if (wide is not null) _best = null;
        now = real;
        now.CopyTo(at, 0);
        // the trials' coarse drives miss the efficiency's peak near the average power: what is told is simulated once more in fine ones
        Designer.Say("The board on the model, before and after", 0.97);
        return Run([at0, now], true) is { } told ? (Moved(told[0]), Moved(told[1]), Least(now)) : null;
    }

    /// <summary>A bench with its peaking gate's voltage by <paramref name="by"/> of what it is.</summary>
    private static string Gate(string cnl, double by) => by == 1 ? cnl : System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^(Vg_peak\s*=\s*)(-?[\d.]+)", m => m.Groups[1].Value + F(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * by, "R"));

    /// <summary>A trial's drives up to <paramref name="most"/>: close where the signal spends its time, wide above. Seven even ones read the efficiency over the signal 3 to 5 points low,
    /// and not by the same amount everywhere, so a search was led by the wrong differences; these are within 0.1 of drives 0.05 apart.</summary>
    internal static string Drives(double most)
        => string.Join(",", new[] { 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.35, 0.4, 0.5, 0.6, 0.75, 0.95, 1.25 }.Where(v => v < 0.9 * most).Append(most).Select(v => F(v, "R")));

    /// <summary>Netlists that differ only in numbers as one, its variable <c>cand</c> picking whose numbers it takes, swept around the band and the drive.</summary>
    private static string? Together(IReadOnlyList<string> texts, double[] fs, string drives)
    {
        var lines = texts.Select(t => t.Split('\n')).ToArray();
        if (lines.Any(l => l.Length != lines[0].Length)) return null;
        var made = new StringBuilder();
        for (int i = 0; i < lines[0].Length; i++)
        {
            string line = lines[0][i];
            if (line.StartsWith("analysis SWF", StringComparison.Ordinal))
                line = $"analysis SWC type=parametric_sweep Var=cand Start=0 Stop={lines.Length - 1} Step=1 Inner=SWF\n"
                     + $"analysis SWF type=parametric_sweep Var=RFfreq Start={F(fs[0], "R")} Stop={F(fs[^1], "R")} Step={F((fs[^1] - fs[0]) / (fs.Length - 1), "R")} Inner=SWD";
            else if (line.StartsWith("analysis SWD", StringComparison.Ordinal)) line = $"analysis SWD type=parametric_sweep Var=vn {drives} Inner=HB1";
            else if (line.StartsWith("analysis HB1", StringComparison.Ordinal)) line = "analysis HB1 type=hb Tone=RFfreq MaxHarm=4 FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary MaxIter=40";
            else if (line.StartsWith("RFfreq", StringComparison.Ordinal)) line += "\ncand=0";
            else if (!line.StartsWith(';') && lines.Any(l => l[i] != line))
            {
                var words = lines.Select(l => l[i].Split(' ')).ToArray();
                if (words.Any(w => w.Length != words[0].Length)) return null;
                line = string.Join(' ', Enumerable.Range(0, words[0].Length).Select(w =>
                {
                    if (words.All(q => q[w] == words[0][w])) return words[0][w];
                    var parts = words.Select(q => q[w].Split('=', 2)).ToArray();
                    if (parts.Any(q => q.Length != 2 || q[0] != parts[0][0] || !double.TryParse(q[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))) return null;
                    string pick = parts[^1][1];
                    for (int c = parts.Length - 2; c >= 0; c--) pick = $"if(cand<{c}.5,{parts[c][1]},{pick})";
                    return $"{parts[0][0]}={pick}";
                }).TakeWhile(q => q is not null));
                if (line.Split(' ').Length != words[0].Length) return null;
            }
            made.Append(line).Append('\n');
        }
        return made.ToString();
    }

    /// <summary>The scoreboard and the ledger take what the transistor model gave on the board, where Design board has run on this design: the evaluator's
    /// answers are an estimate of it.</summary>
    public static void Judge(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps)
    {
        if (state?["board"]?["model"] is not JsonObject m || Networks.PackagedPlan(inp, h, id) is null) return;
        var spec = CircuitStep.Spec(inp, p4, q);
        if (Networks.Board(inp, p4, spec) is not { } b || !Networks.Fed(inp, spec, out var s) || Held(b, s, state) is not { Moved: false }) return;
        string From = (string?)m["from"] ?? "Circuit, Design board";
        double eta = (double)m["eta"]!, tone = (double)m["tone"]!, peak = (double)m["peakDbm"]!, need = Dbm(inp.AveragePower) + inp.Distribution.PaprDb;
        // a rematch's figures are a forecast on moved solves: once the design it made is solved itself, that is what counts
        if (EmStep.Retuned(state) && (string?)steps["em3d"] == "done" && EmStep.WorstOf(state?["em3d"], 1, inp) is [var solvedPeak, var solvedEta, var solvedTone, _] && double.IsFinite(solvedEta) && double.IsFinite(solvedTone))
            (peak, eta, tone, From) = (solvedPeak, solvedEta, solvedTone, EmStep.On3dEm);
        if (ro["score"]?["rows"] is JsonArray rows)
        {
            rows[0] = new JsonArray("Peak power", Designer.Judged($"{F(peak, "0.0")} dBm", Designer.Grade(Math.Round(need - peak, 1), 0.5, 1.5)), $"{F(need, "0.0")} dBm", From);
            rows[1] = new JsonArray("η, one tone at average power", Designer.Judged($"{F(tone, "0")} %", Designer.Grade(Math.Round(inp.Floor - tone, 1), 3, 8)), $"{F(inp.Floor, "0")} %", From);
            rows[2] = new JsonArray("Average η, with the signal", $"{F(eta, "0")} %", "—", From);
            if (m["mu"] is { } mu) rows.Add(new JsonArray("Stability on the board, μ", Designer.Judged(F((double)mu, "0.000"), Designer.Grade(Math.Round(1 - (double)mu, 4), 0, 0)), "1", (string?)m["from"] ?? "Circuit, Design board"));
            steps["score"] = Designer.Worst(rows);
        }
        if (ro["effLedger"]?["rows"] is JsonArray led)
        {
            foreach (var r in led.Where(r => r![1] is null && (string?)r[0] is "harmonics" or "nonlinear models").ToArray()) led.Remove(r);
            int at = led.ToList().FindIndex(r => ((string?)r![0])?.StartsWith("L3 ", StringComparison.Ordinal) == true);
            led.Insert(at < 0 ? led.Count : at, new JsonArray("board on the transistor model, with the signal", Designer.Round(eta, 1), null, From));
        }
    }

    /// <summary>The step's two tables; empty until the board is designed.</summary>
    public static void Show(JsonObject readouts, JsonNode? state)
    {
        foreach (var (name, part) in new[] { ("boardMatch", "match"), ("boardLines", "cut") })
            readouts[name] = state?["board"]?[part]?.DeepClone() ?? Designer.Table([""], [""], []);
    }
}
