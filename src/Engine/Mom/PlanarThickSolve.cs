// PlanarSolveContext on a mesh with thick metal: the two faces are a context of their own, filled as any two-level mesh is, and
// PlanarThickFill adds the walls. See PlanarThickMetal.cs.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

public sealed partial class PlanarSolveContext
{
    /// <summary>The sentence an accelerated run with thick metal stops with.</summary>
    public const string ThickAcceleratedRefusal =
        "The accelerated solve cannot carry thick metal yet. Turn Accelerated solve off, or turn thick metal off for every level.";

    private readonly PlanarThickMesh? _thickMesh;
    private readonly PlanarSolveContext? _faces;
    private readonly Lazy<PlanarThickFill>? _thickFill;
    private readonly List<(double FHz, Vec<Complex> Currents, PlanarConductorPower Power)> _thickPower = [];

    /// <summary>The walls' fill, or null on a mesh of sheets.</summary>
    internal PlanarThickFill? ThickFill => _thickFill?.Value;

    /// <summary>Unknowns this context factors: thick metal has two faces and its walls where the mesh has one sheet.</summary>
    public int SolvedUnknowns => _thickMesh?.UnknownCount ?? Mesh.SolvedUnknownCount;

    /// <summary>Unknowns on thick metal's side walls, and panels they stand on; zero on sheets.</summary>
    public (int Unknowns, int Panels) Walls => _thickMesh is { } t ? (t.WallUnknowns.Count, t.Panels.Count) : (0, 0);

    internal PlanarGram FacesGram => _faces!.Gram;

    private static (PlanarSolveContext, Lazy<PlanarThickFill>) ThickParts(PlanarThickMesh mesh, PlanarThickProblem problem,
                                                                         PlanarFillSettings st, double slabHeightM)
    {
        if (st.Aim is not null) throw new PlanarThickMetalRefusedException(ThickAcceleratedRefusal);
        var facesSt = st with
        {
            ConductorLoss = st.ConductorLoss is null ? null : PlanarConductorLoss.For(problem.Faces),
            CloseFaces = true, ShallowImageCells = Math.Max(st.ShallowImageCells, 1.0),
        };
        return (new PlanarSolveContext(mesh.Faces, [], facesSt, mesh.Levels, slabHeightM),
                new Lazy<PlanarThickFill>(() => new PlanarThickFill(mesh, problem.Source.EffectiveStack, st)));
    }

    private PlanarPortSolution SolveThickAt(PlanarFrequencyKernel kernel, double fHz)
    {
        var mesh = _thickMesh!; var faces = _faces!; var fill = _thickFill!.Value;
        double omega = 2.0 * Math.PI * fHz;
        var set = (kernel.Set ?? throw new InvalidOperationException("Thick metal needs the general kernel.")).For(faces.Cores);
        var lower = faces._band is { } bc
            ? PlanarBandFill.FillMultiLevelLower(bc.Value, set, mesh.Levels, omega)
            : PlanarFill.FillMultiLevelLower(faces.Cores, set, mesh.Levels, omega);
        var walls = fill.KernelsAt(set);
        var charge = faces.OwnCharge(set);
        var system = PlanarSystem.Wrap(fill.Append(lower, walls, charge, omega), Settings);

        var ports = Ports.Select(mesh.Extend).ToArray();
        bool all = Settings.EdgePortGroundedAt(fHz) && _hasGroundedEdgePort;
        PlanarPortSolution Driven(bool every)
        {
            var grounded = ports.Where(p => PlanarGroundedEdgePort.Applies(p)
                                            && (every || p.Uncalibrated || Settings.EdgePortAlwaysGrounded(p.Number))).ToList();
            return grounded.Count == 0 ? PlanarExcitation.Solve(system, ports)
                                       : SolveGrounded(system, ports, grounded, charge, walls, omega, set.Stack);
        }
        var sol = Driven(all);
        var seriesY = all && Settings.HandsOverAt(fHz) ? Driven(false).Y : (Mat<Complex>?)null;

        var onSheet = sol.Currents.Select(mesh.OntoSheet).ToArray();
        if (Settings.ConductorLoss is not null || mesh.Faces.Films.Count > 0) BookPower(fHz, sol.Currents, onSheet);
        return new PlanarPortSolution(sol.Y, onSheet) { Surfaces = sol.Currents, SeriesGapY = seriesY };
    }

    /// <summary>PlanarGroundedEdgePort's update, with a port's cut crossing both faces and the walls: the outer half of every
    /// unknown it cuts hands its charge to ground.</summary>
    private PlanarPortSolution SolveGrounded(PlanarSystem system, PlanarPortResolution[] ports, List<PlanarPortResolution> grounded,
                                             PlanarThickFill.FaceCharge charge, PlanarThickFill.Kernels walls, double omega, LayerStack medium)
    {
        var fill = _thickFill!.Value;
        int n = system.Size, nf = _thickMesh!.Faces.Bases.Count;
        var outer = new List<PlanarThickFill.Outer>();
        var at = new List<int>(); var posts = new List<PlanarPortPost.Post>();
        foreach (var p in grounded)
            foreach (int b in p.BasisIndices)
            {
                outer.Add(fill.OuterHalf(b, p.Direction == PlanarBasisDirection.X, p.OuterEdgeM));
                double top = Levels!.Of(p.LayerIndex);
                if (!p.Uncalibrated || !PlanarPortPost.Matters(medium, top, omega / (2.0 * Math.PI))) continue;
                var (x, y) = fill.CentreOf(outer[^1]);
                at.Add(outer.Count - 1); posts.Add(new PlanarPortPost.Post(x, y, top));
            }

        int k = outer.Count;
        var l = new Vec<Complex>[2 * k];
        var rows = new Complex[k][];
        PlanarFill.ForRowsOf(Settings, k, t =>
        {
            var o = outer[t];
            var u = new Vec<Complex>(n); u[o.Unknown] = o.Sign;
            var w = rows[t] = new Complex[n];
            for (int i = 0; i < n; i++)
                w[i] = i < nf && o.FaceCell >= 0 ? charge.Of(i, o.FaceCell) : fill.PulseOf(o, i, walls, charge);
            l[t] = u;
        }, serialAtOrBelow: 1);
        var q = new Mat<Complex>(k, k);
        for (int t = 0; t < k; t++)
            for (int u = 0; u < k; u++)
                q[t, u] = outer[t].FaceCell >= 0 && outer[u].FaceCell >= 0
                    ? charge.Pulse(outer[t].FaceCell, outer[u].FaceCell) : fill.PulseBetween(outer[t], outer[u], walls);
        if (posts.Count > 0)
        {
            _portPost ??= new PlanarPortPost(fill.MomentsOf());
            PlanarPortPost.Into(_portPost.At(medium, omega / (2.0 * Math.PI), posts, Settings), at, rows, q, omega);
        }
        for (int t = 0; t < k; t++) l[k + t] = new Vec<Complex>(rows[t]);
        return PlanarGroundedEdgePort.Update(system, ports, l, q, omega);
    }

    /// <summary>This mesh's own scalar potentials, for the walls' rows: the numbers its fill holds, wherever the charge comes from.</summary>
    internal PlanarThickFill.FaceCharge OwnCharge(PlanarKernelSet set)
    {
        // the fill's own numbers, not the ports' copy of them: a wall's fold and the rooftop beside it charge the same cells
        var grid = PlanarFill.GridPotential(Cores, set, Levels!) ?? MultiLevelPulse(EntryCores, set);
        var (pulse, ownRow) = _band is { } bc ? BandPort(bc.Value, PlanarBandFill.Pairings(bc.Value, set, Levels!), grid) : (grid, null);
        return new PlanarThickFill.FaceCharge(Mesh, pulse, ownRow);
    }

    private void BookPower(double fHz, IReadOnlyList<Vec<Complex>> surfaces, Vec<Complex>[] onSheet)
    {
        var faces = _faces!; var fill = _thickFill!.Value;
        int nf = faces.Mesh.Bases.Count;
        var rest = new PlanarConductorLossInputs(faces.Settings.ConductorLoss, faces.Gram, faces.Levels);
        for (int j = 0; j < surfaces.Count; j++)
        {
            var x = new Vec<Complex>(nf);
            for (int i = 0; i < nf; i++) x[i] = surfaces[j][i];
            var other = rest.PowerOf(faces.Mesh, x, fHz);            // vias, films and the levels that stay sheets
            var metal = fill.PowerOf(surfaces[j], 2.0 * Math.PI * fHz);
            double thick = metal.FacesW + metal.WallsW;
            var power = other with { TotalW = other.TotalW + thick, SheetW = other.SheetW + thick, WallsW = metal.WallsW };
            lock (_thickPower) _thickPower.Add((fHz, onSheet[j], power));
        }
    }

    /// <summary>The metal's power for one of this context's own solutions, summed on both faces and the walls when it was solved.</summary>
    internal PlanarConductorPower ThickPowerOf(Vec<Complex> currents, double fHz)
    {
        lock (_thickPower)
            foreach (var (f, x, power) in _thickPower)
            {
                if (f != fHz || x.Count != currents.Count) continue;
                int i = 0;
                while (i < x.Count && x[i] == currents[i]) i++;
                if (i == x.Count) return power;
            }
        throw new InvalidOperationException("These currents were not solved by this thick-metal mesh, so their loss is not known.");
    }
}
