// Quadrature weights, built once per mesh, for the grid fill's via × horizontal (mixed) entries.
//
// A mixed entry integrates the via span's z-averaged radial derivative dG(ρ) over the via cell and a rooftop half with a
// graded four-dimensional rule (MixedEntry, MixedHalf). With UseRadialTable on, dG is read from a Catmull-Rom table whose
// spacing h and length come from the mesh alone (MixedTable), and each sample's four interpolation weights depend only
// on ρ/h. So the entry is exactly Σ_t W_t·dG_t, up to summation order, where the real weights W_t depend on the geometry
// and the rule but not on the frequency: the frequency reaches the entry only through the table's samples dG_t.
//
// A near half is where the rule spends its samples — (TouchPanels·NearNodes)² nodes on each cell, about 8·10⁵ per half
// at the defaults — while its ρ range spans only hundreds to a few thousand table samples. So for every pair with a near
// half this holds W as a first table index and a contiguous run of weights, collected by running MixedHalf itself with a
// sink that adds weights instead of values (the rule cannot drift from the entry's), and each later frequency's entry is
// one short dot product. A pair with no near half keeps the direct path: its rule is already cheaper than the dot product.
//
// THE SWITCH. PlanarFillSettings.ReuseViaWeights, default OFF: with it off nothing here is built and the fill is the
// direct path bit for bit. With it on, a run is charged for the weights before they exist (ViaWeightBytes, an upper
// bound counted from the cells' boxes), so the memory check asks about a run they would push past its limit.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

public static partial class PlanarFill
{
    /// <summary>
    /// What <see cref="PlanarFillSettings.ReuseViaWeights"/> holds for <paramref name="mesh"/>'s grid vias from the first
    /// frequency to the last, as an upper bound counted without integrating anything; 0 with the setting off or no via.
    /// The memory check charges a run with it (<see cref="PlanarMeshReport.ViaWeightBytes"/>).
    /// </summary>
    public static long ViaWeightBytes(PlanarMesh mesh, PlanarFillSettings? settings)
        => settings is { ReuseViaWeights: true } st ? ViaWeights.EstimateBytes(mesh, st) : 0;

    /// <summary>What <see cref="MixedHalf{TSink}"/> does with each quadrature sample: its two weights, ρ and the
    /// direction factor (u − u′)/ρ.</summary>
    private interface IMixedSink
    {
        void Add(double wc, double wq, double rho, double du);
    }

    /// <summary>The direct path: the sample's value, accumulated exactly as the entry always has been.</summary>
    private struct MixedSum(Func<double, Complex> dG) : IMixedSink
    {
        public Complex Sum;
        public void Add(double wc, double wq, double rho, double du) => Sum += wc * wq * Complex.ImaginaryOne * dG(rho) * du;
    }

    /// <summary>The weights path: the sample's Catmull-Rom weights on the table grid, exactly as
    /// <see cref="RadialRemainderTable.Evaluate"/> forms them (the mirror at i = 0, the clamp past the end), times the
    /// sample's quadrature weight, added into <paramref name="acc"/>. Lo and Hi bound what was touched.</summary>
    private struct MixedWeightSink(double[] acc, double h) : IMixedSink
    {
        public int Lo = int.MaxValue, Hi = -1;

        public void Add(double wc, double wq, double rho, double du)
        {
            double c = wc * wq * du;
            double t = rho / h;
            int i = (int)t;
            if (i >= acc.Length - 2)
            {
                acc[^1] += c;
                Lo = Math.Min(Lo, acc.Length - 1);
                Hi = acc.Length - 1;
                return;
            }
            t -= i;
            double t2 = t * t, t3 = t2 * t;
            acc[i == 0 ? 1 : i - 1] += 0.5 * c * (2 * t2 - t - t3);
            acc[i]                  += 0.5 * c * (2 - 5 * t2 + 3 * t3);
            acc[i + 1]              += 0.5 * c * (t + 4 * t2 - 3 * t3);
            acc[i + 2]              += 0.5 * c * (t3 - t2);
            Lo = Math.Min(Lo, Math.Max(i - 1, 0));
            Hi = Math.Max(Hi, i + 2);
        }
    }

    /// <summary>
    /// The mixed block's weights for one mesh: per (vertical basis, horizontal basis) pair with a near half, the first
    /// table index and the run of weights from there. See the file header.
    /// </summary>
    internal sealed class ViaWeights
    {
        private readonly int[] _row;            // basis → its row among the vertical bases, or −1
        private readonly int _n;                // basis count, the row length
        private readonly int[] _first;
        private readonly double[]?[] _w;        // null: the pair keeps the direct path

        /// <summary>The table grid the weights are on; a table on any other grid is not read.</summary>
        public double Spacing { get; }
        public int SampleCount { get; }
        /// <summary>How many pairs carry weights.</summary>
        public int Pairs { get; }
        /// <summary>What this holds, arrays and their headers included.</summary>
        public long Bytes { get; }

        private ViaWeights(int[] row, int n, int[] first, double[]?[] w, double spacing, int samples)
        {
            _row = row; _n = n; _first = first; _w = w;
            Spacing = spacing; SampleCount = samples;
            long bytes = 4L * (row.Length + first.Length) + 8L * w.Length;
            foreach (var a in w)
                if (a is not null) { Pairs++; bytes += 24 + 8L * a.Length; }
            Bytes = bytes;
        }

        public static ViaWeights Build(PlanarFillCores cores)
        {
            var mesh = cores.Mesh;
            var st = cores.Settings;
            int n = mesh.Bases.Count;
            var row = new int[n];
            var verticals = new List<int>();
            for (int b = 0; b < n; b++)
            {
                row[b] = mesh.Bases[b].Direction == PlanarBasisDirection.Z ? verticals.Count : -1;
                if (row[b] >= 0) verticals.Add(b);
            }
            var grid = MixedTable(_ => Complex.Zero, cores);     // the grid every frequency's table is built on
            var first = new int[verticals.Count * n];
            var w = new double[]?[verticals.Count * n];
            double floor = Math.Max(cores.RhoFloorM, 1e-30);     // MixedEntry's own

            // Over the HORIZONTAL bases, each writing only its own slots; one scratch table per worker, cleared as used.
            if (verticals.Count > 0)
                ForRowsLocal(st, n, () => new double[grid.SampleCount], (h, acc) =>
                {
                    var bh = mesh.Bases[h];
                    if (bh.Direction == PlanarBasisDirection.Z) return;
                    var (ha, hb) = RampHalves(mesh, bh);
                    bool alongX = bh.Direction == PlanarBasisDirection.X;
                    foreach (int vb in verticals)
                    {
                        var v = mesh.Cells[mesh.Bases[vb].CellA];
                        if (!(SeparationRatio(v, mesh.Cells[ha.CellIndex]) < st.NearRatio
                              || SeparationRatio(v, mesh.Cells[hb.CellIndex]) < st.NearRatio)) continue;
                        var sink = new MixedWeightSink(acc, grid.Spacing);
                        MixedHalf(mesh, v, ha, bh.Direction, alongX, floor, st, ref sink);
                        MixedHalf(mesh, v, hb, bh.Direction, alongX, floor, st, ref sink);
                        int slot = row[vb] * n + h;
                        if (sink.Hi < sink.Lo) { w[slot] = []; continue; }
                        int count = sink.Hi - sink.Lo + 1;
                        first[slot] = sink.Lo;
                        w[slot] = acc.AsSpan(sink.Lo, count).ToArray();
                        Array.Clear(acc, sink.Lo, count);
                    }
                }, _ => { });
            return new ViaWeights(row, n, first, w, grid.Spacing, grid.SampleCount);
        }

        /// <summary>
        /// An upper bound on <see cref="Bytes"/> for the weights <see cref="Build"/> makes on <paramref name="mesh"/>, with
        /// nothing integrated. Every quadrature node of a pair lies inside the via cell's and the rooftop cell's bounding
        /// boxes, so the pair's ρ, and with it the run of table samples it touches, lies between the two boxes' nearest and
        /// farthest points. On a band mesh the weights cover the grid block only, so a basis on a band element is skipped.
        /// </summary>
        public static long EstimateBytes(PlanarMesh mesh, PlanarFillSettings st)
        {
            if (!PlanarBandMesh.HasBand(mesh)) mesh = PlanarLocalGridFill.ForFill(mesh);   // the mesh BuildCores fills
            int n = mesh.Bases.Count;
            var verticals = new List<int>();
            for (int b = 0; b < n; b++)
                if (mesh.Bases[b].Direction == PlanarBasisDirection.Z) verticals.Add(b);
            if (verticals.Count == 0) return 0;

            // MixedTable's grid, as RadialRemainderTable.BuildFrom sizes it.
            var (minEdge, extent, _) = MeshGeometry(mesh, st);
            double h = st.TableCellFraction * minEdge, rhoMax = Math.Max(extent, h * 8);
            int samples = (int)Math.Ceiling(rhoMax / h) + 4;
            if (samples > st.MaxTableSamples) { samples = st.MaxTableSamples; h = rhoMax / (samples - 4); }
            samples = Math.Max(samples, 8);

            long bytes = 4L * (n + (long)verticals.Count * n) + 8L * verticals.Count * n;
            foreach (var bh in mesh.Bases)
            {
                if (bh.Direction == PlanarBasisDirection.Z || mesh.Cells[bh.CellA].IsBand || mesh.Cells[bh.CellB].IsBand) continue;
                var (ha, hb) = PlanarBasisFunctions.Halves(mesh, bh);
                var ca = mesh.Cells[ha.CellIndex];
                var cb = mesh.Cells[hb.CellIndex];
                foreach (int vb in verticals)
                {
                    var v = mesh.Cells[mesh.Bases[vb].CellA];
                    if (!(SeparationRatio(v, ca) < st.NearRatio || SeparationRatio(v, cb) < st.NearRatio)) continue;
                    double lo = Math.Min(Nearest(v, ca), Nearest(v, cb)), hi = Math.Max(Farthest(v, ca), Farthest(v, cb));
                    int first = Math.Min(Math.Max((int)(lo / h) - 1, 0), samples - 1);   // MixedWeightSink's i − 1 … i + 2
                    int last = Math.Min((int)(hi / h) + 2, samples - 1);
                    bytes += 24 + 8L * (last - first + 1);
                }
            }
            return bytes;

            static double Nearest(PlanarCell a, PlanarCell b)
                => Math.Sqrt(Sq(Math.Max(0, Math.Max(a.XMin - b.XMax, b.XMin - a.XMax)))
                           + Sq(Math.Max(0, Math.Max(a.YMin - b.YMax, b.YMin - a.YMax))));
            static double Farthest(PlanarCell a, PlanarCell b)
                => Math.Sqrt(Sq(Math.Max(a.XMax - b.XMin, b.XMax - a.XMin)) + Sq(Math.Max(a.YMax - b.YMin, b.YMax - a.YMin)));
            static double Sq(double x) => x * x;
        }

        /// <summary>The mixed entry of <paramref name="vertical"/> and <paramref name="horizontal"/> as Σ W_t·dG_t on
        /// <paramref name="table"/>; false when the pair carries no weights or the table is not on their grid.</summary>
        public bool TryEntry(int vertical, int horizontal, RadialRemainderTable? table, out Complex entry)
        {
            entry = Complex.Zero;
            int slot = _row[vertical] * _n + horizontal;
            if (_w[slot] is not { } w || table is null
                || table.Spacing != Spacing || table.SampleCount != SampleCount) return false;
            var dG = table.Samples.Slice(_first[slot], w.Length);
            double re = 0, im = 0;
            for (int k = 0; k < w.Length; k++)
            {
                re += w[k] * dG[k].Real;
                im += w[k] * dG[k].Imaginary;
            }
            entry = new Complex(-im, re);       // j·Σ, the j every sample carries on the direct path
            return true;
        }
    }
}
