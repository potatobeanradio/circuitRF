// P13 — the multi-level fill's smooth remainder, once per (translation class, level pair).
//
// P5 evaluates the one-level fill's remainder once per translation class. The multi-level fill kept evaluating it per PAIR:
// one double quadrature per cell pair in the scalar block and four per basis pair in the vector block. A remainder is a
// function of ρ and of the two heights, so it depends on a pair through its translation class and its two levels only, and
// the kernels are symmetric in the two heights — so the key is (class, unordered level pair).
//
// WHICH KEYS EXIST is a property of the mesh (LevelClassMap, built once per mesh on its first multi-level fill): a class
// is a shape and an offset, and most classes occur on one level pair only, so evaluating every class at every level pair
// would be about three times the work on a two-level mesh. The scalar keys are the pairs of cells; the vector keys are the
// ORDERED cell pairs some same-direction rooftop pair i ≤ j reads, which on most meshes are fewer.
//
// THE VALUES are per frequency (LevelRemainders): the pulse sum for the scalar block, P4's seven sums for the vector one,
// both on the class's representative with the class's rule, exactly as ClassPulseRemainders and ClassRemainders do on one
// level. The entry loops then read arrays only. A pair with a cut or otherwise unclassifiable cell keeps its own quadrature.
//
// NEAR OR FAR (MIM-8's cost tier) is read off the class: the class key carries the τ band, whose far edge IS the fill's
// FarRatio, computed with the same arithmetic from the member's own floats. So a class has one scalar kernel view, and
// with ShareShallowImages its closed-form shallow images are summed into the class's value once, not once per member.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>P13 — which (class, level pair) keys a mesh's multi-level fill reads. Frequency-independent; one per mesh.</summary>
internal sealed class LevelClassMap
{
    /// <summary>(la, lb), either order → the unordered level pair's slot.</summary>
    public readonly int[,] Slot;
    /// <summary>Per slot: class → its position in <see cref="ScalarClasses"/> / <see cref="VectorClasses"/>, or −1.</summary>
    public readonly int[][] ScalarAt, VectorAt;
    /// <summary>Per slot: the classes that occur there, ascending.</summary>
    public readonly int[][] ScalarClasses, VectorClasses;

    private LevelClassMap(int[,] slot, int[][] scalarClasses, int[][] vectorClasses, int classCount)
    {
        Slot = slot; ScalarClasses = scalarClasses; VectorClasses = vectorClasses;
        ScalarAt = Invert(scalarClasses, classCount); VectorAt = Invert(vectorClasses, classCount);
    }

    /// <summary>How many keys each block evaluates per frequency.</summary>
    public long ScalarKeys => ScalarClasses.Sum(c => (long)c.Length);
    public long VectorKeys => VectorClasses.Sum(c => (long)c.Length);

    private static int[][] Invert(int[][] classes, int count)
    {
        var at = new int[classes.Length][];
        for (int s = 0; s < at.Length; s++)
        {
            if (classes[s].Length == 0) { at[s] = []; continue; }
            Array.Fill(at[s] = new int[count], -1);
            for (int k = 0; k < classes[s].Length; k++) at[s][classes[s][k]] = k;
        }
        return at;
    }

    public static LevelClassMap Build(PlanarFillCores cores)
    {
        var mesh = cores.Mesh;
        int m = mesh.Cells.Count, classes = cores.ClassCount;
        int layers = 1;
        foreach (var c in mesh.Cells) layers = Math.Max(layers, c.LayerIndex + 1);

        var slot = new int[layers, layers];
        int slots = 0;
        for (int a = 0; a < layers; a++)
            for (int b = a; b < layers; b++) slot[a, b] = slot[b, a] = slots++;

        // Per direction and cell, the first and last basis index among the rooftops the classes serve: outer cell a and
        // inner cell c are read together exactly when some i on a and j on c have i ≤ j.
        int[] firstX = Filled(m, int.MaxValue), firstY = Filled(m, int.MaxValue), lastX = Filled(m, -1), lastY = Filled(m, -1);
        for (int i = 0; i < mesh.Bases.Count; i++)
        {
            var b = mesh.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z || !cores.Memoised[i]) continue;
            var (first, last) = b.Direction == PlanarBasisDirection.X ? (firstX, lastX) : (firstY, lastY);
            var (ha, hb) = cores.Topology.Halves[i];
            first[ha.CellIndex] = Math.Min(first[ha.CellIndex], i); first[hb.CellIndex] = Math.Min(first[hb.CellIndex], i);
            last[ha.CellIndex] = Math.Max(last[ha.CellIndex], i); last[hb.CellIndex] = Math.Max(last[hb.CellIndex], i);
        }

        // Every worker writes the same 1 to the same byte, so the marks do not depend on who came first.
        var scalar = new byte[slots][]; var vector = new byte[slots][];
        for (int s = 0; s < slots; s++) { scalar[s] = new byte[classes]; vector[s] = new byte[classes]; }
        PlanarFill.ForRowsOf(cores.Settings, m, a =>
        {
            int la = mesh.Cells[a].LayerIndex;
            for (int c = cores.Topology.MinInner[a]; c < m; c++)
            {
                int v = cores.BandClass![cores.BandIndex(a, c)];
                if (v < 0) continue;
                int s = slot[la, mesh.Cells[c].LayerIndex];
                if (c >= a) scalar[s][v >> 1] = 1;
                if (firstX[a] <= lastX[c] || firstY[a] <= lastY[c]) vector[s][v >> 1] = 1;
            }
        });
        return new LevelClassMap(slot, Marked(scalar), Marked(vector), classes);
    }

    private static int[] Filled(int n, int v) { var r = new int[n]; Array.Fill(r, v); return r; }

    private static int[][] Marked(byte[][] marks)
        => [.. marks.Select(b => Enumerable.Range(0, b.Length).Where(k => b[k] != 0).ToArray())];
}

public static partial class PlanarFill
{
    /// <summary>P13 — one frequency's remainder values, by level-pair slot and position in <see cref="LevelClassMap"/>.</summary>
    internal sealed class LevelRemainders
    {
        public readonly LevelClassMap Map;
        /// <summary>The scalar block's pulse sums, on the kernel view the class's band selects.</summary>
        public readonly Complex[][] Q;
        /// <summary>The vector block's seven sums; empty until <see cref="AddVector"/>.</summary>
        public CellPairRemainders[][] A = [];
        /// <summary>True when <see cref="Q"/> holds the class's shallow images too.</summary>
        public readonly bool HasShallow;

        private LevelRemainders(LevelClassMap map, bool shallow)
        {
            Map = map; HasShallow = shallow;
            Q = [.. map.ScalarClasses.Select(c => new Complex[c.Length])];
        }

        /// <summary>Whether a class takes the two-dimensional offset rule (PlanarFillOffsetRemainder.cs): near and mid.</summary>
        private static bool ByOffset(PlanarFillSettings st, long key)
            => st.OffsetRemainders && PairClassifier.BandOf(key) != PairClassifier.FarBand;

        /// <summary>The scalar half. Null when the cores hold no classes (the reference builders' triangles) or the
        /// settings ask for the per-pair reference.</summary>
        public static LevelRemainders? Scalar(PlanarFillCores cores, MultiLevelPairings pr)
        {
            var st = cores.Settings;
            if (st.PairwiseRemainders || cores.Layout == PlanarCoreLayout.Triangles || !cores.HasPairCores) return null;
            var map = cores.LevelClasses;
            var r = new LevelRemainders(map, st.ShareShallowImages);
            for (int la = 0; la < map.Slot.GetLength(0); la++)
                for (int lb = la; lb < map.Slot.GetLength(0); lb++)
                {
                    int s = map.Slot[la, lb];
                    var classes = map.ScalarClasses[s];
                    if (classes.Length == 0) continue;
                    var near = pr.RemQ[la, lb]!; var far = pr.RemQFar[la, lb]!; var images = pr.ShallowQ[la, lb];
                    var into = r.Q[s];
                    ForRows(st, classes.Length, k =>
                    {
                        long key = cores.ClassKey![classes[k]];
                        bool shallow = images.Count > 0 && PairClassifier.BandOf(key) != PairClassifier.FarBand;
                        var (outer, inner) = cores.Classifier.Representative(key);
                        int nodes = PairClassifier.RemainderNodes(key, st);
                        var rem = shallow ? near : far;
                        var v = ByOffset(st, key) ? OffsetPulseRemainder(outer, inner, nodes, rem)
                                                  : CellPairPulseRemainder(outer, inner, nodes, rem);
                        if (shallow && r.HasShallow)
                            foreach (var im in images)
                                v += im.Amplitude / (4.0 * Math.PI) * cores.ShallowClassMean(classes[k], im.Depth);
                        into[k] = v;
                    });
                }
            return r;
        }

        /// <summary>The vector half, kept apart so the scalar block can be formed and dropped before it exists.</summary>
        public void AddVector(PlanarFillCores cores, MultiLevelPairings pr)
        {
            var st = cores.Settings;
            A = [.. Map.VectorClasses.Select(c => new CellPairRemainders[c.Length])];
            for (int la = 0; la < Map.Slot.GetLength(0); la++)
                for (int lb = la; lb < Map.Slot.GetLength(0); lb++)
                {
                    int s = Map.Slot[la, lb];
                    var classes = Map.VectorClasses[s];
                    if (classes.Length == 0) continue;
                    var rem = pr.RemA[la, lb]!;
                    var into = A[s];
                    ForRows(st, classes.Length, k =>
                    {
                        long key = cores.ClassKey![classes[k]];
                        var (outer, inner) = cores.Classifier.Representative(key);
                        int nodes = PairClassifier.RemainderNodes(key, st);
                        into[k] = ByOffset(st, key) ? OffsetRemainder(outer, inner, nodes, rem)
                                                    : CellPairRemainder(outer, inner, nodes, rem);
                    });
                }
        }
    }

    /// <summary>P13 — <see cref="BandSource"/> with the remainder of one level pair.</summary>
    private readonly struct LevelSource(PlanarFillCores cores, int[] at, CellPairRemainders[] values) : IPairSource
    {
        public void Get(int outer, int inner, out CellPairMoments moments, out bool rotated)
        {
            int v = cores.BandClass![cores.BandIndex(outer, inner)];
            rotated = (v & 1) != 0;
            moments = cores.ClassMoments(v >> 1);
        }

        public CellPairRemainders Remainder(int outer, int inner)
            => values[at[cores.BandClass![cores.BandIndex(outer, inner)] >> 1]];
    }
}
