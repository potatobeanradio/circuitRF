// Thick metal — current on both faces and the side walls of a conductor level, instead of on one sheet.
//
// THE MESHER, THE PORTS AND THE DC SOLVE NEVER SEE THIS. They work on the sheet mesh they always had, and a thick solve is
// DERIVED from it inside PlanarSolveContext, for the structure and for every calibration standard alike:
//
//   • each thick level becomes two levels of the same cells and rooftops, at its bottom and its top face, and a via is
//     re-footed on the face it touches (the top of the metal below, the bottom of the metal above). That mesh is filled by
//     the multi-level fill every two-level layout takes;
//   • the outline of the level's metal, read from the cells and from the rooftops that join them, carries one row of upright
//     wall panels. Its unknowns — current along the wall, and current folding from each face onto it — follow all the others
//     and are filled by PlanarThickFill.
//
// So joins, bands, local-grid blocks and vias keep one source of geometry, and what a mesh with no thick level is solved by
// is untouched: nothing here runs.
//
// The solved currents are summed back onto the sheet mesh's own rooftops (bottom + top + the wall beside it), which is what
// the far field and the current map read.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>Where a thick level's two faces are, measured from the height its sheet would sit at.</summary>
public sealed record PlanarThickFaces(double BelowM, double AboveM)
{
    public double ThicknessM => BelowM + AboveM;
}

/// <summary>A thick-metal run asked for something the model does not carry yet. Never a fall-back to the sheet.</summary>
public sealed class PlanarThickMetalRefusedException(string message) : NotSupportedException(message);

/// <summary>
/// The artwork with every thick level split into its two faces: what the multi-level fill is given. Null-valued
/// (<see cref="For"/>) when no level is thick.
/// </summary>
public sealed class PlanarThickProblem
{
    /// <summary>The problem as it was meshed.</summary>
    public PlanarProblem Source { get; }

    /// <summary>The same problem with two levels per thick one. A thick level's faces declare no thickness, so the sheet
    /// impedance the fill would load on them is zero; <see cref="PlanarThickFill"/> loads theirs.</summary>
    public PlanarProblem Faces { get; }

    private PlanarThickProblem(PlanarProblem source, PlanarProblem faces) { Source = source; Faces = faces; }

    public static PlanarThickProblem? For(PlanarProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (!problem.HasThickMetal) return null;

        var layers = new List<PlanarConductorLayer>();
        var bottom = new int[problem.Layers.Count];
        var top    = new int[problem.Layers.Count];
        for (int i = 0; i < problem.Layers.Count; i++)
        {
            var l = problem.Layers[i];
            double z = problem.LevelZ(i);
            bottom[i] = top[i] = layers.Count;
            if (l.Faces is not { } f) { layers.Add(l with { ZM = z }); continue; }
            if (!(f.ThicknessM > 0))
                throw new PlanarThickMetalRefusedException($"'{l.Name}' is set to thick metal and has no thickness in the stackup.");
            layers.Add(l with { ZM = Snap(problem, z - f.BelowM), ThicknessM = 0, Faces = null });
            top[i] = layers.Count;
            layers.Add(l with { Name = TopName(l.Name), ZM = Snap(problem, z + f.AboveM), ThicknessM = 0, Faces = null, Films = [] });
        }
        for (int i = 1; i < layers.Count; i++)
            if (!(layers[i].ZM > layers[i - 1].ZM))
                throw new PlanarThickMetalRefusedException(
                    $"'{layers[i].Name}' would sit at or below '{layers[i - 1].Name}' once the metal has its thickness. " +
                    "Two levels that touch or overlap cannot both be thick metal.");

        var vias = problem.ViaList.Select(v => v with
        {
            LowerLayerIndex = v.ToGround ? v.LowerLayerIndex : top[v.LowerLayerIndex],
            UpperLayerIndex = bottom[v.UpperLayerIndex],
        }).ToList();
        return new PlanarThickProblem(problem, problem with { Layers = layers, Vias = vias.Count > 0 ? vias : null });
    }

    internal static string TopName(string name) => name + " (top face)";

    /// <summary>True when level <paramref name="lower"/> and the one above it are the two faces of one thick level.</summary>
    internal static bool IsOneMetal(PlanarProblem problem, int lower)
        => lower + 1 < problem.Layers.Count && problem.Layers[lower + 1].Name == TopName(problem.Layers[lower].Name);

    /// <summary>The source level a mesh's level is: by name first, as the metal's own lookup does, since a calibration
    /// standard holds one level at index 0 whatever level its port is on.</summary>
    internal PlanarConductorLayer LayerOf(PlanarMesh mesh, int index)
    {
        if (index < mesh.LayerNames.Count)
            foreach (var l in Source.Layers)
                if (string.Equals(l.Name, mesh.LayerNames[index], StringComparison.Ordinal)) return l;
        return Source.Layers[index];
    }

    internal double Snap(double z) => Snap(Source, z);

    private static double Snap(PlanarProblem p, double z)
    {
        foreach (double zi in p.EffectiveStack.InterfaceZ) if (Math.Abs(z - zi) <= 1e-12) return zi;
        return z;
    }
}

/// <summary>One upright panel: a stretch of a cell's outline, the whole thickness high.</summary>
internal sealed record PlanarWallPanel(int Level, int Cell, EmPoint Start, EmPoint End, double ZLo, double ZHi)
{
    public double Length { get; } = Math.Sqrt((End.X - Start.X) * (End.X - Start.X) + (End.Y - Start.Y) * (End.Y - Start.Y));
    public double Area => Length * (ZHi - ZLo);
}

internal enum PlanarWallUnknownKind { Along, FoldBottom, FoldTop }

/// <summary>
/// One unknown of the walls. <see cref="PlanarWallUnknownKind.Along"/> runs from panel <see cref="PanelA"/> into
/// <see cref="PanelB"/>; a fold runs from the face cell of <see cref="PanelA"/> onto that panel. Unit total current either way.
/// </summary>
/// <param name="SheetBasis">The sheet mesh's rooftop across the same joint, or −1: what a port's cut and the sum back onto the
/// sheet read.</param>
internal sealed record PlanarWallUnknown(PlanarWallUnknownKind Kind, int PanelA, int PanelB, int SheetBasis = -1);

/// <summary>
/// <b>The thick mesh of one sheet mesh</b>: the two-face mesh the multi-level fill takes, the wall panels, their unknowns, and
/// the maps back. Geometry only — no frequency, no material.
/// </summary>
internal sealed class PlanarThickMesh
{
    public PlanarMesh Sheet { get; }
    public PlanarMesh Faces { get; }
    public PlanarLevels Levels { get; }

    /// <summary>Per sheet-mesh level, or null where it stays a sheet.</summary>
    public PlanarConductorLayer?[] Thick { get; }

    public int[] BottomBasis { get; }
    public int[] TopBasis { get; }
    public int[] BottomCell { get; }
    public int[] TopCell { get; }
    public IReadOnlyList<PlanarWallPanel> Panels { get; }
    public IReadOnlyList<PlanarWallUnknown> WallUnknowns { get; }

    /// <summary>
    /// The sheet mesh's rooftops that cross metal a solid via stands on. The level's top face is inside metal there, and what
    /// radiates from that plane is one current: the level's and the via's together. One unknown more says how much of it is the
    /// level's own; it has no field, only the two metals' impedances.
    /// </summary>
    public IReadOnlyList<int> Buried { get; }

    public int UnknownCount => Faces.Bases.Count + WallUnknowns.Count + Buried.Count;

    /// <summary>The via metal standing on a thick cell: its conductivity and height, or null.</summary>
    public (double SigmaSm, double ThicknessM)? PostOn(int sheetCell)
    {
        var c = Sheet.Cells[sheetCell];
        return c.Stack >= 0 && Thick[c.LayerIndex] is not null && Sheet.Stacks[c.Stack] is { HasPostSheet: true } s
            ? (s.PostSigmaSm, s.PostThicknessM) : null;
    }

    /// <summary>What a mesh solves with <paramref name="problem"/>'s thick levels: the mesh its fill's cores are on, and its
    /// unknowns. The mesh itself when no level is thick.</summary>
    internal static (PlanarMesh Filled, int Unknowns) SolvedOn(PlanarThickProblem? problem, PlanarMesh mesh, PlanarLevels? levels)
        => Build(problem, mesh, levels) is { } t ? (t.Faces, t.UnknownCount) : (mesh, mesh.SolvedUnknownCount);

    /// <summary>The thick mesh, or null when no level of <paramref name="mesh"/> is thick.</summary>
    public static PlanarThickMesh? Build(PlanarThickProblem? problem, PlanarMesh mesh, PlanarLevels? levels)
    {
        if (problem is null) return null;
        var sheet = mesh.BlockSource ?? mesh;
        int n = Math.Max(sheet.LayerNames.Count, 1);
        var thick = new PlanarConductorLayer?[n];
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            var l = problem.LayerOf(sheet, i);
            if (l.Faces is null) continue;
            thick[i] = l; any = true;
        }
        if (!any) return null;
        if (levels is null) throw new InvalidOperationException("A thick level needs the heights of its mesh's levels.");
        return new PlanarThickMesh(problem, sheet, levels, thick);
    }

    private PlanarThickMesh(PlanarThickProblem problem, PlanarMesh sheet, PlanarLevels levels, PlanarConductorLayer?[] thick)
    {
        Sheet = sheet; Thick = thick;
        if (Unsupported(sheet, thick) is { } why) throw new PlanarThickMetalRefusedException(why);

        // ── the two faces ──
        int nl = thick.Length;
        var lower = new int[nl]; var upper = new int[nl];
        var z = new List<double>(); var names = new List<string>();
        for (int i = 0; i < nl; i++)
        {
            double zs = levels.Of(i);
            string name = i < sheet.LayerNames.Count ? sheet.LayerNames[i] : "";
            lower[i] = upper[i] = z.Count;
            names.Add(name);
            if (thick[i]?.Faces is not { } f) { z.Add(zs); continue; }
            z.Add(problem.Snap(zs - f.BelowM));
            upper[i] = z.Count;
            z.Add(problem.Snap(zs + f.AboveM));
            names.Add(PlanarThickProblem.TopName(name));
        }
        Levels = new PlanarLevels(z, levels.GroundZ);

        var cells = new List<PlanarCell>(2 * sheet.Cells.Count);
        BottomCell = new int[sheet.Cells.Count]; TopCell = new int[sheet.Cells.Count];
        Array.Fill(TopCell, -1);
        int runs = sheet.Cells.Where(c => c.Shape is not null).Select(c => c.Shape!.Run + 1).DefaultIfEmpty(0).Max();
        for (int l = 0; l < nl; l++)
            for (int face = 0; face < (thick[l] is null ? 1 : 2); face++)
                for (int c = 0; c < sheet.Cells.Count; c++)
                {
                    var cell = sheet.Cells[c];
                    if (cell.LayerIndex != l || (face == 1 && cell.Film >= 0)) continue;     // a film stays one sheet, on the bottom face
                    (face == 0 ? BottomCell : TopCell)[c] = cells.Count;
                    // a via's own metal is a slab on the top face here, not a sheet in parallel with each face
                    cells.Add(cell with { LayerIndex = face == 0 ? lower[l] : upper[l], Stack = thick[l] is null ? cell.Stack : -1,
                        // a run's repeated pairs share one number, and a run is on one level
                        Shape = face == 1 && cell.Shape is { Run: >= 0 } s ? s with { Run = s.Run + runs } : cell.Shape });
                }

        var bases = new List<PlanarBasis>(2 * sheet.Bases.Count);
        BottomBasis = new int[sheet.Bases.Count]; TopBasis = new int[sheet.Bases.Count];
        Array.Fill(TopBasis, -1);
        for (int l = 0; l < nl; l++)
            for (int face = 0; face < (thick[l] is null ? 1 : 2); face++)
                for (int i = 0; i < sheet.Bases.Count; i++)
                {
                    var b = sheet.Bases[i];
                    if (b.Direction == PlanarBasisDirection.Z || b.LayerIndex != l) continue;
                    var map = face == 0 ? BottomCell : TopCell;
                    if (map[b.CellA] < 0 || map[b.CellB] < 0) continue;
                    (face == 0 ? BottomBasis : TopBasis)[i] = bases.Count;
                    bases.Add(b with { LayerIndex = face == 0 ? lower[l] : upper[l], CellA = map[b.CellA], CellB = map[b.CellB] });
                }
        for (int i = 0; i < sheet.Bases.Count; i++)
        {
            var b = sheet.Bases[i];
            if (b.Direction != PlanarBasisDirection.Z) continue;
            BottomBasis[i] = bases.Count;
            if (b.AttachesToGround)
                bases.Add(b with { LayerIndex = lower[b.LayerIndex], CellA = BottomCell[b.CellA], CellB = BottomCell[b.CellB] });
            else
            {
                bool two = thick[b.LayerIndex] is not null;
                if (two && TopCell[b.CellA] < 0)
                    throw new PlanarThickMetalRefusedException(
                        $"A via stands on a resistive film on '{sheet.LayerNames[b.LayerIndex]}', which is set to thick metal. " +
                        "Turn thick metal off for that level.");
                bases.Add(b with
                {
                    LayerIndex = upper[b.LayerIndex],
                    CellA = two ? TopCell[b.CellA] : BottomCell[b.CellA],
                    CellB = BottomCell[b.CellB],
                });
            }
        }
        Faces = new PlanarMesh(cells, bases, names, sheet.GridX, sheet.GridY)
        {
            Films = [.. sheet.Films.Select(f => f with { LayerIndex = lower[f.LayerIndex] })],
            Stacks = [.. sheet.Stacks.Select(s => s with
            {
                LowerLayerIndex = lower[s.LowerLayerIndex], UpperLayerIndex = lower[s.UpperLayerIndex],
                KeptLayerIndex = lower[s.KeptLayerIndex],
            })],
        };

        Panels = Outline(sheet, thick, lower, upper, z);
        WallUnknowns = Unknowns(sheet, Panels);
        Buried = [.. Enumerable.Range(0, sheet.Bases.Count).Where(i => TopBasis[i] >= 0
                                                                       && PostOn(sheet.Bases[i].CellA) is not null && PostOn(sheet.Bases[i].CellB) is not null)];
    }

    /// <summary>What a thick level cannot carry yet, as the sentence the run stops with, or null.</summary>
    internal static string? Unsupported(PlanarMesh sheet, PlanarConductorLayer?[] thick)
    {
        foreach (var c in sheet.Cells)
            if (c.IsCut)
                return "Thick metal cannot be solved on conformal boundary cells. Set Boundary cells to Staircase, or turn thick metal off.";
        foreach (var s in sheet.Stacks)
            if (s.LowerLayerIndex != s.UpperLayerIndex) for (int l = s.LowerLayerIndex; l <= s.UpperLayerIndex; l++)
                if (thick[l] is not null)
                    return $"This mesh holds '{sheet.LayerNames[l]}' and another level as one stacked sheet, and thick metal needs " +
                           "each level's own. Turn Stacked regions off, or turn thick metal off.";
        return null;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The outline: every stretch of a metal cell's edge that no rooftop crosses
    // ══════════════════════════════════════════════════════════════════════════════════════════

    internal static EmPoint[] RingOf(PlanarCell c)
    {
        EmPoint[] r = c.Shape is { } s ? [.. s.Ring]
            : [new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)];
        double a = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) a += r[j].X * r[i].Y - r[i].X * r[j].Y;
        if (a < 0) Array.Reverse(r);
        return r;
    }

    private static List<PlanarWallPanel> Outline(PlanarMesh sheet, PlanarConductorLayer?[] thick, int[] lower, int[] upper,
                                                 List<double> z)
    {
        var joined = new List<(EmPoint A, EmPoint B)>?[sheet.Cells.Count];
        var support = PlanarLocalGridFill.ForFill(sheet);
        for (int i = 0; i < sheet.Bases.Count; i++)
        {
            var b = sheet.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z || thick[b.LayerIndex] is null) continue;
            if (sheet.Cells[b.CellA].Film >= 0 || sheet.Cells[b.CellB].Film >= 0) continue;
            var e = PlanarBandMesh.SharedEdge(support, support.Bases[i]);
            foreach (int c in new[] { b.CellA, b.CellB }) (joined[c] ??= []).Add(e);
        }

        var panels = new List<PlanarWallPanel>();
        for (int c = 0; c < sheet.Cells.Count; c++)
        {
            var cell = sheet.Cells[c];
            int l = cell.LayerIndex;
            if (thick[l] is null || cell.Film >= 0) continue;
            var ring = RingOf(cell);
            for (int i = 0; i < ring.Length; i++)
            {
                var p = ring[i]; var q = ring[(i + 1) % ring.Length];
                double dx = q.X - p.X, dy = q.Y - p.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (!(len > 0)) continue;
                double tol = 1e-7 * len + 1e-13;
                var cover = new List<(double Lo, double Hi)>();
                foreach (var (a, b) in joined[c] ?? [])
                {
                    double na = ((a.X - p.X) * dy - (a.Y - p.Y) * dx) / len, nb = ((b.X - p.X) * dy - (b.Y - p.Y) * dx) / len;
                    if (Math.Abs(na) > tol || Math.Abs(nb) > tol) continue;
                    double sa = ((a.X - p.X) * dx + (a.Y - p.Y) * dy) / len, sb = ((b.X - p.X) * dx + (b.Y - p.Y) * dy) / len;
                    cover.Add((Math.Min(sa, sb), Math.Max(sa, sb)));
                }
                cover.Sort();
                double at = 0;
                foreach (var (lo, hi) in cover)
                {
                    if (lo > at + tol) Add(at, lo);
                    at = Math.Max(at, hi);
                }
                if (len > at + tol) Add(at, len);

                void Add(double s0, double s1)
                {
                    EmPoint P(double s) => s <= tol ? p : s >= len - tol ? q : new EmPoint(p.X + dx * s / len, p.Y + dy * s / len);
                    panels.Add(new PlanarWallPanel(l, c, P(s0), P(s1), z[lower[l]], z[upper[l]]));
                }
            }
        }
        return panels;
    }

    private static List<PlanarWallUnknown> Unknowns(PlanarMesh sheet, IReadOnlyList<PlanarWallPanel> panels)
    {
        var joint = new Dictionary<(int, int), int>();
        for (int i = 0; i < sheet.Bases.Count; i++)
        {
            var b = sheet.Bases[i];
            if (b.Direction != PlanarBasisDirection.Z) joint.TryAdd((b.CellA, b.CellB), i);
        }

        // panels meeting at one corner of the outline
        const double Quantum = 1e-10;
        var at = new Dictionary<(int, long, long), List<int>>();
        List<int> Corner(int level, EmPoint p)
        {
            long x = (long)Math.Round(p.X / Quantum), y = (long)Math.Round(p.Y / Quantum);
            for (long i = -1; i <= 1; i++)
                for (long j = -1; j <= 1; j++)
                    if (at.TryGetValue((level, x + i, y + j), out var hit)) return hit;
            return at[(level, x, y)] = [];
        }
        var corners = new List<List<int>>();
        for (int k = 0; k < panels.Count; k++)
            foreach (var p in new[] { panels[k].Start, panels[k].End })
            {
                var c = Corner(panels[k].Level, p);
                if (c.Count == 0) corners.Add(c);
                c.Add(k);
            }

        var r = new List<PlanarWallUnknown>();
        foreach (var c in corners)
        {
            // two panels meet at an ordinary corner; four where two pieces of metal touch at a point, each then closing on itself
            var left = new List<int>(c);
            for (int i = 0; i < left.Count && c.Count > 2; i++)
                for (int j = i + 1; j < left.Count; j++)
                    if (panels[left[i]].Cell == panels[left[j]].Cell)
                    {
                        Join(left[i], left[j]);
                        left.RemoveAt(j); left.RemoveAt(i); i--;
                        break;
                    }
            while (left.Count >= 2) { Join(left[0], left[1]); left.RemoveRange(0, 2); }
        }
        for (int k = 0; k < panels.Count; k++)
        {
            r.Add(new PlanarWallUnknown(PlanarWallUnknownKind.FoldBottom, k, k));
            r.Add(new PlanarWallUnknown(PlanarWallUnknownKind.FoldTop, k, k));
        }
        return r;

        void Join(int a, int b)
        {
            int ca = panels[a].Cell, cb = panels[b].Cell;
            if (joint.TryGetValue((ca, cb), out int s)) r.Add(new PlanarWallUnknown(PlanarWallUnknownKind.Along, a, b, s));
            else if (joint.TryGetValue((cb, ca), out s)) r.Add(new PlanarWallUnknown(PlanarWallUnknownKind.Along, b, a, s));
            else r.Add(new PlanarWallUnknown(PlanarWallUnknownKind.Along, a, b));
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Ports in, currents out
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The port's cut on both faces and the walls: every unknown that crosses it, in the sheet rooftops' own sense.</summary>
    public PlanarPortResolution Extend(PlanarPortResolution port)
    {
        int nf = Faces.Bases.Count;
        IReadOnlyList<int> Cut(IReadOnlyList<int> sheetBases)
        {
            var r = new List<int>();
            foreach (int b in sheetBases)
            {
                r.Add(BottomBasis[b]);
                if (TopBasis[b] >= 0) r.Add(TopBasis[b]);
            }
            var on = sheetBases.ToHashSet();
            for (int k = 0; k < WallUnknowns.Count; k++)
                if (WallUnknowns[k].SheetBasis >= 0 && on.Contains(WallUnknowns[k].SheetBasis)) r.Add(nf + k);
            return r;
        }
        return port with
        {
            BasisIndices = Cut(port.BasisIndices),
            Negative = port.Negative is { } neg ? neg with { BasisIndices = Cut(neg.BasisIndices) } : null,
        };
    }

    /// <summary>The thick solution summed onto the sheet mesh's rooftops: both faces, and the wall beside them.</summary>
    public Vec<Complex> OntoSheet(Vec<Complex> x)
    {
        var r = new Vec<Complex>(Sheet.Bases.Count);
        for (int i = 0; i < Sheet.Bases.Count; i++)
        {
            r[i] = x[BottomBasis[i]];
            if (TopBasis[i] >= 0) r[i] += x[TopBasis[i]];
        }
        for (int k = 0; k < WallUnknowns.Count; k++)
            if (WallUnknowns[k].SheetBasis is var s and >= 0) r[s] += x[Faces.Bases.Count + k];
        return r;
    }
}
