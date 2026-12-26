// THE VERTICAL CURRENT OF A GROUNDED PORT.
//
// PlanarGroundedEdgePort takes a port rooftop's outer charge pulse out of the matrix: the source supplies that charge, and
// its other terminal is the ground plane. The current that carries the charge up from the plane was left out. On a thin
// substrate that is a short stub and nothing is lost. Past about a quarter wavelength of substrate it is not: the current
// the matrix describes then stops at the port, Re Z is no longer the power of any real current, and a passive spiral read
// sigma_max 1.03 (RESOLVED.md, ICF-4 Part A).
//
// THE CURRENT. One post per port rooftop: the port's own current, uniform from the plane to the metal, on the outer cell. Its
// only charge is at its top, where it cancels the pulse already removed, so the scalar part of the solve is complete as it
// is and what is missing is the vector part alone: post against post (G_A^zz) and post against every other current (the
// mixed component, and G_A^zz for a via).
//
// ONLY THE POWER IS ADDED. A post 750 um tall is most of a nanohenry, and an Uncalibrated Port has never reported one: a port
// is a pair of terminals, not a wire, and what its reactance would be is the post's shape and nothing of the circuit's. So
// the real part of each post term goes in and the imaginary part does not. j times a real symmetric matrix is a lossless
// reactance, so leaving it out changes the power no current delivers: Re Z is that of the whole, continuous current. Taking
// off the static inductance alone was tried and is not enough: between ports 140 um apart the posts' wave reactance still
// read as 8.5 pH on a 37 pH line at 40 GHz (RESOLVED.md, "The vertical current of an Uncalibrated Port").
//
// WHY ONE RADIAL FUNCTION IS ENOUGH. Everything singular in the kernels is reactive too. The dissipative part is smooth at
// rho = 0 and varies over a wavelength, so a current acts on it through its moment and its centroid, whatever its cell looks
// like: a grid rooftop, a band half, a face of thick metal or its wall. No core, no near rule, no unknown.
//
// THE KERNELS are integrated directly, on a path lifted into the first quadrant clear of the surface-wave poles (e^{jwt}:
// they lie on or below the real axis), with the average over a post's height taken inside the integral. In a lossless stack
// nothing past the largest wavenumber dissipates, so the tail matters only to a lossy one.

using System.Numerics;
using RfCore.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>The vertical current of the Uncalibrated Ports of one mesh. See the file header.</summary>
internal sealed class PlanarPortPost
{
    /// <summary>One post: where it stands, and the height it reaches.</summary>
    internal readonly record struct Post(double X, double Y, double TopZ);

    /// <summary>One current of the mesh as a post sees it: its centroid, its horizontal moment (A·m per ampere) at a height, or
    /// its vertical moment (its length) about the middle of its span.</summary>
    internal readonly record struct Moment(double X, double Y, double Z, double Mx, double My, double Length);

    private readonly IReadOnlyList<Moment> _moments;
    private readonly double _rhoMax;

    public PlanarPortPost(IReadOnlyList<Moment> moments)
    {
        _moments = moments;
        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = x0, y1 = x1;
        foreach (var m in moments)
        {
            x0 = Math.Min(x0, m.X); x1 = Math.Max(x1, m.X);
            y0 = Math.Min(y0, m.Y); y1 = Math.Max(y1, m.Y);
        }
        _rhoMax = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
    }

    /// <summary>The electrical height, in wavelengths, below which a post is left out: it moves S by a few parts in 1e6 there, on
    /// 10 S/m silicon and on a half-wave line alike, which is less than the kernel fit does.</summary>
    internal const double LeastHeight = 0.003;

    internal static bool Matters(LayerStack stack, double topZ, double fHz) =>
        PlanarThickSubstrate.OpticalHeightM(stack, topZ) * fHz / EmConstants.C0 >= LeastHeight;

    /// <summary>The port rooftops of the Uncalibrated Ports among <paramref name="terms"/>, as posts; null for every other.</summary>
    internal static Post?[] PostsOf(PlanarMesh mesh, IReadOnlyList<PlanarPortResolution> ports,
                                    IReadOnlyList<PlanarGroundedEdgePort.Terminal> terms, Func<int, double> levelZ)
    {
        var own = new HashSet<int>(ports.Where(p => p.Uncalibrated && PlanarGroundedEdgePort.Applies(p)).SelectMany(p => p.BasisIndices));
        var posts = new Post?[terms.Count];
        for (int t = 0; t < posts.Length; t++)
        {
            if (!own.Contains(terms[t].Basis)) continue;
            var c = mesh.Cells[terms[t].OuterCell];
            posts[t] = new Post(0.5 * (c.XMin + c.XMax), 0.5 * (c.YMin + c.YMax), levelZ(c.LayerIndex));
        }
        return posts;
    }

    /// <summary>What the posts add to the matrix, ohms (real: see the file header): against every current of the mesh, and against each other.</summary>
    internal readonly record struct Reaction(double[][] OnCurrents, double[,] OnPosts);

    /// <param name="stack">The medium, its ground plane at the first interface.</param>
    /// <param name="parallel">The fill's settings, whose row loop this runs on.</param>
    public Reaction At(LayerStack stack, double fHz, IReadOnlyList<Post> posts, PlanarFillSettings parallel)
    {
        double omega = 2.0 * Math.PI * fHz;
        double ground = stack.InterfaceZ[0];
        var tops = posts.Select(p => p.TopZ).Distinct().Order().ToArray();
        var flats = _moments.Where(m => m.Length == 0).Select(m => m.Z).Distinct().Order().ToArray();
        var rises = _moments.Where(m => m.Length != 0).Select(m => m.Z).Distinct().Order().ToArray();
        var g = Kernels.Build(stack, fHz, ground, tops, flats, rises, _rhoMax + 1e-9, parallel);

        double vector = -omega * EmConstants.Mu0;        // Re(j w mu0 G) = -w mu0 Im G
        var on = new double[posts.Count][];
        var each = new double[posts.Count, posts.Count];
        PlanarFill.ForRowsOf(parallel, posts.Count, t =>
        {
            var p = posts[t];
            int top = Array.BinarySearch(tops, p.TopZ);
            double h = p.TopZ - ground;
            var col = new double[_moments.Count];
            for (int i = 0; i < col.Length; i++)
            {
                var m = _moments[i];
                double dx = p.X - m.X, dy = p.Y - m.Y, rho = Math.Sqrt(dx * dx + dy * dy);
                if (m.Length != 0) col[i] = vector * h * m.Length * g.Rise(top, Array.BinarySearch(rises, m.Z), rho);
                else if (rho > 0) col[i] = vector * h * g.Flat(top, Array.BinarySearch(flats, m.Z), rho) * ((dx * m.Mx + dy * m.My) / rho);
            }
            on[t] = col;
            for (int u = 0; u < posts.Count; u++)
            {
                var q = posts[u];
                double r = Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
                each[t, u] = vector * h * (q.TopZ - ground) * g.Posts(top, Array.BinarySearch(tops, q.TopZ), r);
            }
        });
        return new Reaction(on, each);
    }

    /// <summary>
    /// Puts the posts into the grounded port's update. That update is σ(−UWᵀ − WUᵀ + UQUᵀ) and a post adds
    /// UVᵀ + VUᵀ + UPUᵀ on the same port rooftops, so W takes −V/σ and Q takes P/σ: no more right-hand sides than before.
    /// </summary>
    internal static void Into(Reaction r, IReadOnlyList<int> at, Complex[][] w, NumFlat.Mat<Complex> q, double omega)
    {
        Complex perSigma = Complex.ImaginaryOne * omega * EmConstants.Eps0;
        for (int t = 0; t < at.Count; t++)
        {
            var col = w[at[t]]; var v = r.OnCurrents[t];
            for (int i = 0; i < v.Length; i++) col[i] -= perSigma * v[i];
            for (int u = 0; u < at.Count; u++) q[at[t], at[u]] += perSigma * r.OnPosts[t, u];
        }
    }

    /// <summary>Every basis of <paramref name="mesh"/>, in order. A grid rooftop, strip or cut cell is read through the fill's own
    /// weights; a band half, whose current turns, through its transform near k = 0.</summary>
    internal static List<Moment> MomentsOf(PlanarMesh mesh, PlanarLevels levels)
    {
        double extent = 1e-9;
        foreach (var c in mesh.Cells)
            extent = Math.Max(extent, Math.Max(Math.Max(Math.Abs(c.XMin), Math.Abs(c.XMax)), Math.Max(Math.Abs(c.YMin), Math.Abs(c.YMax))));
        double e = 1e-5 / extent;
        var list = new List<Moment>(mesh.Bases.Count);
        foreach (var b in mesh.Bases)
        {
            if (b.Direction == PlanarBasisDirection.Z)
            {
                double lo = b.AttachesToGround ? levels.GroundZ : levels.Of(b.LayerIndex);
                double hi = b.AttachesToGround ? levels.Of(b.LayerIndex) : levels.Of(b.LayerIndex + 1);
                var c = mesh.Cells[b.CellA];
                var (x, y) = b.IsWall ? (0.5 * (b.EdgeStart!.Value.X + b.EdgeEnd!.Value.X), 0.5 * (b.EdgeStart!.Value.Y + b.EdgeEnd!.Value.Y))
                                      : (0.5 * (c.XMin + c.XMax), 0.5 * (c.YMin + c.YMax));
                list.Add(new Moment(x, y, 0.5 * (lo + hi), 0, 0, hi - lo));
                continue;
            }
            if (b.IsEdge)
            {
                var halves = PlanarBasisFunctions.HalfSupports(mesh, b);
                var (mx, my) = RooftopSpectrum.Vector(mesh, b, 0, 0, halves);
                double sq = mx.Real * mx.Real + my.Real * my.Real;
                double Along((Complex X, Complex Y) v) => sq > 0 ? (v.X.Imaginary * mx.Real + v.Y.Imaginary * my.Real) / (sq * e) : 0;
                list.Add(new Moment(Along(RooftopSpectrum.Vector(mesh, b, e, 0, halves)), Along(RooftopSpectrum.Vector(mesh, b, 0, e, halves)),
                                    levels.Of(b.LayerIndex), mx.Real, my.Real, 0));
                continue;
            }
            double m = 0, sx = 0, sy = 0;
            var (ha, hb) = PlanarFill.RampHalvesOf(mesh, b);
            foreach (var half in new[] { ha, hb })
                foreach (var (x, y, w) in PlanarFill.WeightNodes(mesh.Cells[half.CellIndex], half, b.Direction, 1, 2)) { m += w; sx += w * x; sy += w * y; }
            list.Add(new Moment(sx / m, sy / m, levels.Of(b.LayerIndex), b.Direction == PlanarBasisDirection.X ? m : 0,
                                b.Direction == PlanarBasisDirection.X ? 0 : m, 0));
        }
        return list;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The imaginary part of the kernels, averaged over a post's height, against rho
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal sealed class Kernels
    {
        private const int PanelNodes = 10;

        private readonly double _step;
        private readonly double[][,] _posts, _flat, _rise;       // [sample][top, other]
        private readonly int _count;

        private Kernels(double step, int count, int tops, int flats, int rises)
        {
            _step = step; _count = count;
            _posts = new double[count][,]; _flat = new double[count][,]; _rise = new double[count][,];
            for (int i = 0; i < count; i++)
            { _posts[i] = new double[tops, tops]; _flat[i] = new double[tops, flats]; _rise[i] = new double[tops, rises]; }
        }

        public double Posts(int a, int b, double rho) => At(_posts, a, b, rho);
        public double Flat(int a, int l, double rho) => At(_flat, a, l, rho);
        public double Rise(int a, int s, double rho) => At(_rise, a, s, rho);

        /// <summary>Four-point Lagrange on the uniform table: the functions vary over a wavelength and the step is a fraction of one.</summary>
        private double At(double[][,] f, int a, int b, double rho)
        {
            double u = rho / _step;
            int i = Math.Clamp((int)u - 1, 0, _count - 4);
            double t = u - i;
            double c0 = -(t - 1) * (t - 2) * (t - 3) / 6, c1 = t * (t - 2) * (t - 3) / 2;
            double c2 = -t * (t - 1) * (t - 3) / 2, c3 = t * (t - 1) * (t - 2) / 6;
            return c0 * f[i][a, b] + c1 * f[i + 1][a, b] + c2 * f[i + 2][a, b] + c3 * f[i + 3][a, b];
        }

        public static Kernels Build(LayerStack stack, double fHz, double ground, double[] tops, double[] flats, double[] rises,
                                    double rhoMax, PlanarFillSettings parallel)
        {
            var wave = new LayeredSpectralGreens(stack, fHz);
            double kTop = wave.K0;
            for (int r = 0; r < wave.Stack.RegionCount; r++) kTop = Math.Max(kTop, Complex.Sqrt(wave.RegionWavenumberSquared(r)).Real);

            double h = tops[^1] - ground;
            int count = Math.Max(24, (int)Math.Ceiling(rhoMax * kTop * 6) + 4);
            var k = new Kernels(rhoMax / (count - 3), count, tops.Length, flats.Length, rises.Length);

            var (path, end) = Path(kTop, h, rhoMax);
            var nodes = tops.Select(z => Heights(wave.Stack, ground, z, kTop)).ToArray();
            var mean = new (Complex[,] P, Complex[,] F, Complex[,] R)[path.Count];
            PlanarFill.ForRowsOf(parallel, path.Count, n => mean[n] = Averages(wave, path[n].K, nodes, flats, rises));

            PlanarFill.ForRowsOf(parallel, count, i =>
            {
                double rho = i * k._step;
                static void Add(double[,] sum, Complex j, Complex[,] m)
                {
                    for (int a = 0; a < sum.GetLength(0); a++)
                        for (int b = 0; b < sum.GetLength(1); b++) sum[a, b] += j.Real * m[a, b].Imaginary + j.Imaginary * m[a, b].Real;
                }
                for (int n = 0; n < path.Count; n++)
                {
                    var (kr, w) = path[n];
                    if (kr.Imaginary == 0)
                    {
                        // The tail's panels widen, so it stops for a rho once J0 has turned over a few times: a smooth
                        // integrand cancels past there.
                        double turns = (kr.Real - end) * rho / 10;
                        if (turns > 2) break;
                        w *= Math.Exp(-turns * turns * turns * turns);
                    }
                    Complex j0 = w * kr * Bessel.J0(kr * rho) / (2 * Math.PI);
                    // j G'(rho): the mixed component is the scalar whose j d/dx is the dyadic entry
                    Complex j1 = -Complex.ImaginaryOne * w * kr * kr * Bessel.J1(kr * rho) / (2 * Math.PI);
                    Add(k._posts[i], j0, mean[n].P);
                    Add(k._flat[i], j1, mean[n].F);
                    Add(k._rise[i], j0, mean[n].R);
                }
            });
            return k;
        }

        /// <summary>The nodes of k_rho: an arch over the real axis past the largest wavenumber of the stack, then the axis itself
        /// until a post's own average has died. The arch is no higher than 1/rho, where J0 would start to grow.</summary>
        private static (List<(Complex K, Complex W)> Nodes, double ArchEnd) Path(double kTop, double h, double rhoMax)
        {
            double end = 1.6 * kTop, lift = Math.Min(0.35 * kTop, 1.0 / rhoMax);
            var (x, w) = SommerfeldIntegral.LegendreNodes(PanelNodes);
            var path = new List<(Complex, Complex)>();
            int arch = Math.Max(6, (int)Math.Ceiling(end / Math.Min(lift, 3.0 / rhoMax) * 0.75));
            for (int p = 0; p < arch; p++)
                for (int i = 0; i < PanelNodes; i++)
                {
                    double t = (p + 0.5 * (1 + x[i])) / arch, s = Math.Sin(Math.PI * t);
                    path.Add((new Complex(end * t, lift * s),
                              new Complex(end, lift * Math.PI * Math.Cos(Math.PI * t)) * (0.5 * w[i] / arch)));
                }
            double stop = 160 * Math.Max(kTop, 1.0 / h);
            for (double a = end, width = Math.Min(4.0 / rhoMax, 0.7 * end); a < stop; width *= 1.6)
            {
                double b = Math.Min(a + width, stop);
                for (int i = 0; i < PanelNodes; i++) path.Add((a + 0.5 * (b - a) * (1 + x[i]), 0.5 * (b - a) * w[i]));
                a = b;
            }
            return (path, end);
        }

        /// <summary>Gauss points up a post, region by region; the weights sum to 1.</summary>
        private static (double Z, double W)[] Heights(LayerStack stack, double lo, double hi, double kTop)
        {
            var list = new List<(double, double)>();
            foreach (var s in ViaZIntegral.SubSpans(new ViaZIntegral.Span(lo, hi), stack))
            {
                int n = Math.Clamp((int)Math.Ceiling(3 * kTop * s.Length) + (s.Length > 0.05 * (hi - lo) ? 5 : 2), 2, 24);
                var (z, w) = ViaZIntegral.Nodes(s, n);
                for (int i = 0; i < n; i++) list.Add((z[i], w[i] / (hi - lo)));
            }
            return [.. list];
        }

        private static (Complex[,], Complex[,], Complex[,]) Averages(LayeredSpectralGreens g, Complex kr,
                                                                     (double Z, double W)[][] nodes, double[] flats, double[] rises)
        {
            Complex d = kr * kr;
            int n = nodes.Length;
            var p = new Complex[n, n]; var f = new Complex[n, flats.Length]; var r = new Complex[n, rises.Length];
            for (int a = 0; a < n; a++)
            {
                for (int b = a; b < n; b++)
                {
                    Complex v = Complex.Zero;
                    for (int i = 0; i < nodes[a].Length; i++)
                        for (int j = a == b ? i : 0; j < nodes[b].Length; j++)
                            v += (a == b && i != j ? 2 : 1) * nodes[a][i].W * nodes[b][j].W * g.VerticalKernel(d, nodes[a][i].Z, nodes[b][j].Z);
                    p[a, b] = p[b, a] = v;
                }
                foreach (var (z, w) in nodes[a])
                {
                    for (int l = 0; l < flats.Length; l++) f[a, l] += w * g.MixedKernel(d, z, flats[l]);
                    for (int s = 0; s < rises.Length; s++) r[a, s] += w * g.VerticalKernel(d, z, rises[s]);
                }
            }
            return (p, f, r);
        }
    }
}
