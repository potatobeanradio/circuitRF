// L8e — D5/R-res-7: the per-cell current density, reduced IN THE ENGINE and documented once, next
// to the basis it reduces.
//
// L8b left exactly one provision for §10.5's heat map — "one per-cell scalar on
// LayoutRenderer.DrawPlanarMeshOverlay" — and nothing else. L8d returns per-BASIS currents
// (PlanarPortSolution.Currents), so the reduction from those to a per-cell |J| is this slice's, and
// it belongs here rather than in the renderer: a renderer-side approximation would be a second,
// undocumented definition of a physical quantity, and the first time it disagreed with the solve
// nobody would know which one was wrong.
//
// ════════════════════════════════════════════════════════════════════════════════════════════════
// THE REDUCTION, STATED ONCE
// ════════════════════════════════════════════════════════════════════════════════════════════════
//
// L8c normalises each rooftop to UNIT TOTAL CURRENT ACROSS ITS SHARED EDGE (PlanarBasisFunctions'
// own header), so a basis coefficient I_b is in AMPERES: it is the whole current crossing that edge,
// not a density. Along its own direction the rooftop is a linear ramp — 0 at the far edge of cell A,
// I_b at the shared edge, 0 again at the far edge of cell B — so the current crossing a cell's own
// CENTRE plane is exactly half of each covering rooftop's coefficient:
//
//     I_x(cell) = ½ · Σ_{x-rooftops covering the cell} I_b          [A]
//     J_x(cell) = I_x(cell) / (the cell's TRANSVERSE extent)        [A/m]
//
// and the same in y. |J| is the magnitude of the complex vector (J_x, J_y):
//
//     |J| = sqrt(|J_x|² + |J_y|²)                                   [A/m]
//
// Two consequences worth having written down rather than rediscovered:
//
//   • AN OUTERMOST CELL CARRIES HALF, AND THAT IS CORRECT, NOT A BUG. The end cell of a line is
//     covered by ONE rooftop, so its centre plane carries ½·I_port. Half the port current really
//     does cross the middle of the outermost half-cell; a map that showed the full port current
//     there would be the wrong picture.
//   • THE EXACT IDENTITY IS AGAINST THE TWO ADJACENT EDGE CURRENTS, NOT AGAINST THE PORT CURRENT.
//     Summing J_x·(transverse extent) across one transverse column gives exactly the MEAN of the
//     currents crossing that column's two bounding edges — which is what PlanarExcitation.LineCurrent
//     reports. On an electrically short uniform line those two are both ≈ the port current, which is
//     why the map reads flat along the line; the exact statement is the mean, and it is what Tier 4
//     pins to machine precision.
//
// D5's three scoping rules are enforced by the SIGNATURE rather than by discipline: this takes ONE
// solution column (one driven port) at ONE frequency, so a map that superposed every port — a map of
// nothing — or that spanned a sweep is not expressible here.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// A per-cell current-density map for ONE driven port at ONE frequency, indexed by L8b's own cell
/// order (R-msh-2) — the order the mesh, the fill, the port excitation and the overlay all share.
/// </summary>
/// <param name="Magnitude">|J| per cell, A/m.</param>
/// <param name="Jx">The x component per cell, A/m — kept because a direction-resolved map is what
/// tells a user whether current is turning a corner or crowding along an edge.</param>
/// <param name="Jy">The y component per cell, A/m.</param>
/// <param name="MaxMagnitude">The largest |J| on the mesh, A/m — the map's own normalisation, which
/// R-res-8 requires be SHOWN rather than implied.</param>
/// <param name="Iz">
/// <b>L9d/D4 — the VERTICAL map, and it is a different OBJECT rather than a third component.</b>
///
/// <para>A via basis's coefficient is the whole current crossing its shared FOOTPRINT — an AREA, not
/// an edge — so the quantity that is well defined per cell is a CURRENT in amperes, not a sheet
/// density in A/m. Dividing it by the footprint area to make it look like <paramref name="Jx"/> and
/// <paramref name="Jy"/> would produce A/m², and <c>sqrt(|Jx|² + |Jy|² + |Jz|²)</c> would then be
/// adding two different dimensions and colouring the result — the map would mean one thing on a cell
/// with a via under it and another on every cell without. So the via current is carried separately,
/// in amperes, and is <b>never folded into <paramref name="Magnitude"/></b>.</para>
///
/// <para>Indexed by L8b's own cell order like everything else, and non-zero on exactly the two FOOT
/// cells of each vertical basis — the same current leaves the lower level and arrives at the upper
/// one, so both feet carry it with the same sign. It is an annotation on the two levels a via joins,
/// which is what it physically is.</para>
/// </param>
/// <param name="MaxViaCurrent">The largest |I_z| anywhere, amperes. Zero when the mesh has no via.</param>
public sealed record PlanarCurrentDensityMap(
    IReadOnlyList<double>  Magnitude,
    IReadOnlyList<Complex> Jx,
    IReadOnlyList<Complex> Jy,
    double                 MaxMagnitude,
    int                    DrivenPort,
    double                 FrequencyHz,
    IReadOnlyList<Complex>? Iz = null,
    double                 MaxViaCurrent = 0)
{
    /// <summary>Whether this mesh carried any vertical (via) current at all.</summary>
    public bool HasVerticalCurrent => MaxViaCurrent > 0;

    /// <summary>
    /// <b>PMS-6 R-pms6-2 — the map on a local-grid mesh, per SUPPORT PIECE</b>, or null on a mesh with no block (every
    /// tensor-grid map). A coarse block carries several rooftop halves whose supports are strips of it, and the current
    /// at its centre plane is different on each strip, so one number per block would average the very structure a
    /// refinement step exists to resolve. A piece is a rectangle of one cell cut at every edge of every support on it:
    /// the coarsest partition on which each support is a union of pieces, so <c>J</c> is exact per piece and the pieces
    /// tile the cell. The per-cell <see cref="Jx"/>/<see cref="Jy"/>/<see cref="Magnitude"/> are the pieces'
    /// AREA-WEIGHTED means (equal to the piece on a cell that is one piece), and <see cref="MaxMagnitude"/> is the
    /// largest piece, which is what the overlay draws and normalises.
    /// </summary>
    public IReadOnlyList<PlanarCurrentPiece>? Pieces { get; init; }

    /// <summary>
    /// Per cell, in L8b's cell order: whether the cell lies on metal the user DREW. Null means every
    /// cell does, which is the case whenever the solver grew nothing.
    ///
    /// <para>The mesh a solve runs on is the EXTENDED problem — <see cref="PlanarFeedExtension"/>
    /// grows a uniform calibration lead outward from a port's drawn end face, and the currents on it
    /// are real and are part of the answer. But the lead is not artwork, so a display of the map can
    /// use this to leave it out. Nothing numeric reads it: <see cref="Magnitude"/>,
    /// <see cref="MaxMagnitude"/> and the normalisation still cover every meshed cell.</para>
    /// </summary>
    public IReadOnlyList<bool>? OnDrawnMetal { get; init; }

    /// <summary>Whether cell <paramref name="cell"/> lies on drawn metal; true when no mask was
    /// recorded. See <see cref="OnDrawnMetal"/>.</summary>
    public bool IsOnDrawnMetal(int cell)
        => OnDrawnMetal is not { } m || cell < 0 || cell >= m.Count || m[cell];

    /// <summary>The via current in cell <paramref name="cell"/>, amperes; zero where there is no via.</summary>
    public Complex ViaCurrent(int cell)
        => Iz is { } iz && cell >= 0 && cell < iz.Count ? iz[cell] : Complex.Zero;

    /// <summary>R-res-8 for the vertical map, whose units are deliberately NOT the horizontal
    /// map's — see <see cref="Iz"/> for why the two are not one quantity.</summary>
    public string VerticalScaleCaption =>
        HasVerticalCurrent
            ? $"Via current |I_z|, 0 … {SurfaceMesher.Eng(MaxViaCurrent)}A, at the two foot cells of " +
              $"each via. This is a CURRENT in amperes, not a sheet density — a via's unit current " +
              $"crosses an area rather than an edge — so it is reported and normalised separately " +
              $"from |J| and is never added into it."
            : "No via current: this mesh carries no vertical basis.";

    /// <summary>0…1 for the colour ramp. A flat (all-zero) map normalises to 0 rather than NaN.</summary>
    public double Normalised(int cell)
        => MaxMagnitude > 0 && cell >= 0 && cell < Magnitude.Count
            ? Math.Clamp(Magnitude[cell] / MaxMagnitude, 0, 1)
            : 0;

    /// <summary>
    /// R-res-8 — the scale, with its UNITS and its NORMALISATION, as one line the panel prints
    /// verbatim. An unlabelled rainbow over an unstated normalisation is decoration; §10.5 asks for
    /// a diagnostic.
    /// </summary>
    public string ScaleCaption =>
        $"Surface current density |J|, 0 … {SurfaceMesher.Eng(MaxMagnitude)}A/m " +
        $"(normalised to this map's own peak), port {DrivenPort} driven at 1 V, " +
        $"{SurfaceMesher.Eng(FrequencyHz)}Hz. One port at a time and one frequency: a map that " +
        "superposed every excitation would be a map of nothing.";
}

/// <summary>PMS-6 — one piece of a local-grid map: a rectangle of cell <paramref name="Cell"/>, metres, with its density.
/// See <see cref="PlanarCurrentDensityMap.Pieces"/>.</summary>
public sealed record PlanarCurrentPiece(
    int Cell, int LayerIndex, double XMin, double YMin, double XMax, double YMax,
    Complex Jx, Complex Jy, double Magnitude)
{
    public double Area
    {
        get
        {
            if (Ring is not { } r) return (XMax - XMin) * (YMax - YMin);
            double a = 0;
            for (int i = 0, j = r.Count - 1; i < r.Count; j = i++) a += r[j].X * r[i].Y - r[i].X * r[j].Y;
            return 0.5 * Math.Abs(a);
        }
    }

    /// <summary>PCM-6 — a band element's own polygon (its XMin…YMax are the ring's bounding box), or null for a
    /// rectangle. An overlay draws the ring when it has one, never the box.</summary>
    public IReadOnlyList<EmPoint>? Ring { get; init; }
}

public static class PlanarCurrentDensity
{
    /// <summary>
    /// The reduction above, over one solution column.
    /// </summary>
    /// <param name="basisCurrents">One column of <see cref="PlanarPortSolution.Currents"/> — the
    /// basis currents when a single port is driven at 1 V.</param>
    public static PlanarCurrentDensityMap Compute(
        PlanarMesh mesh, Vec<Complex> basisCurrents, int drivenPortNumber, double fHz)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.BlockSource is { } source) mesh = source;   // a support mesh maps as the mesh it supports
        if (basisCurrents.Count != mesh.Bases.Count)
            throw new ArgumentException(
                $"The solution has {basisCurrents.Count} unknowns and the mesh has " +
                $"{mesh.Bases.Count} basis functions — these are not the same solve.",
                nameof(basisCurrents));

        int n = mesh.Cells.Count;
        var ix = new Complex[n];
        var iy = new Complex[n];
        var iz = new Complex[n];

        // ½ per covering rooftop — the ramp's own value at the cell centre.
        //
        // L9d/D4: the three directions are switched on EXPLICITLY. Before L9d this was an if/else on
        // "is it X", which silently counted a vertical basis as a Y one the moment a mesh had a via
        // — a wrong picture rather than a missing one, which is the failure mode worth spelling out.
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bs = mesh.Bases[b];
            Complex i = basisCurrents[b];
            Complex half = 0.5 * i;
            switch (bs.Direction)
            {
                case PlanarBasisDirection.X:
                    ix[bs.CellA] += half;
                    ix[bs.CellB] += half;
                    break;
                case PlanarBasisDirection.Y:
                    iy[bs.CellA] += half;
                    iy[bs.CellB] += half;
                    break;
                case PlanarBasisDirection.Edge:
                    // §PCM review — a band basis is in-plane and is mapped exactly below (R-pcm6-1); in the default arm
                    // it read as a via current on its two elements, and every band mesh reported vertical current.
                    break;
                default:
                    // A via's current does not ramp: it is the SAME current at both feet, so both
                    // carry the whole of it rather than half. That is not the rooftop's ½ with a
                    // different constant — it is a different quantity (see PlanarCurrentDensityMap.Iz).
                    //
                    // A GROUND ATTACHMENT has ONE meshed foot and names it as both cells, so adding
                    // to both would report twice the current that is actually there. Its other foot
                    // is the ground plane, which is not meshed and has no cell to colour.
                    iz[bs.CellA] += i;
                    if (!bs.AttachesToGround) iz[bs.CellB] += i;
                    break;
            }
        }

        var jx  = new Complex[n];
        var jy  = new Complex[n];
        var mag = new double[n];
        double max = 0;

        // PMS-6 — a mesh with a block or a step rooftop is mapped per support piece; every tensor-grid mesh takes the loop
        // below, unchanged.
        List<PlanarCurrentPiece>? pieces = mesh.HasBlocks ? Pieces(mesh, basisCurrents, jx, jy, mag, out max) : null;

        // PCM-6 R-pcm6-1 — a band basis's halves are affine currents on polygons, so its contribution to a cell is exact:
        // ∫f over the half is f at the half's centroid times its area, and the cell's mean J is that over the cell's area.
        // A band element's whole current is this; a grid cell carrying a strip of one gets it added to its grid rooftops'.
        Complex[]? bx = null, by = null;
        if (PlanarBandMesh.HasBand(mesh))
        {
            bx = new Complex[n]; by = new Complex[n];
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                if (!mesh.Bases[b].IsEdge) continue;
                var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[b]);
                foreach (var h in (PlanarBasisHalf[])[ha, hb])
                {
                    var (cx, cy) = PlanarPolygonSpectrum.Centroid(h.Ring);
                    var (fx, fy) = h.Current.At(cx, cy);
                    double w = h.Area / mesh.Cells[h.CellIndex].Area;
                    bx[h.CellIndex] += basisCurrents[b] * (fx * w);
                    by[h.CellIndex] += basisCurrents[b] * (fy * w);
                }
            }
        }

        for (int c = 0; c < n && pieces is null; c++)
        {
            var cell = mesh.Cells[c];
            // A current flowing in x spreads across the cell's y extent, and vice versa.
            //
            // §4 — ON A CUT CELL THAT EXTENT IS NOT Height, AND THE HEAT MAP IS EXACTLY WHERE THAT
            // WOULD SHOW. A conformal boundary cell's transverse extent varies along the flow, so the
            // honest single number is its MEAN: Area ÷ (the longitudinal extent). It reduces to
            // Height on a whole rectangle — Area/Width = (W·H)/W — so nothing in the shipped path
            // moves, and on a cut cell it stops reporting a density spread over metal that is not
            // there. Getting this wrong is wrong precisely on the RIM, which is the part anyone looks
            // at.
            double tranY = cell.Width  > 0 ? cell.Area / cell.Width  : 0.0;   // extent across x-flow
            double tranX = cell.Height > 0 ? cell.Area / cell.Height : 0.0;   // extent across y-flow
            jx[c] = tranY > 0 ? ix[c] / tranY : Complex.Zero;
            jy[c] = tranX > 0 ? iy[c] / tranX : Complex.Zero;
            if (bx is not null)
            {
                if (cell.IsBand) { jx[c] = 0; jy[c] = 0; }      // a band element carries band halves only
                jx[c] += bx[c]; jy[c] += by![c];
            }

            double m = Math.Sqrt(jx[c].Magnitude * jx[c].Magnitude + jy[c].Magnitude * jy[c].Magnitude);
            mag[c] = m;
            if (m > max) max = m;
        }

        // PCM-6 — on a band mesh the map is always drawn by pieces, so a band element is coloured as its polygon. A
        // block mesh's pieces gain the band elements (its grid pieces already carry the strips' share through the cells
        // the band ring keeps elementary, which are whole pieces).
        if (bx is not null)
        {
            if (pieces is null)
            {
                pieces = new List<PlanarCurrentPiece>(n);
                for (int c = 0; c < n; c++)
                {
                    var cell = mesh.Cells[c];
                    if (cell.IsBand) continue;
                    pieces.Add(new PlanarCurrentPiece(c, cell.LayerIndex, cell.XMin, cell.YMin, cell.XMax, cell.YMax,
                                                      jx[c], jy[c], mag[c]));
                }
            }
            else
                for (int k = 0; k < pieces.Count; k++)
                {
                    var pc = pieces[k];
                    if (bx[pc.Cell] == Complex.Zero && by![pc.Cell] == Complex.Zero) continue;
                    var pjx = pc.Jx + bx[pc.Cell]; var pjy = pc.Jy + by![pc.Cell];
                    double pm = Math.Sqrt(pjx.Magnitude * pjx.Magnitude + pjy.Magnitude * pjy.Magnitude);
                    pieces[k] = pc with { Jx = pjx, Jy = pjy, Magnitude = pm };
                    max = Math.Max(max, pm);
                }
            if (pieces is not null && mesh.HasBlocks)
                for (int c = 0; c < n; c++)
                {
                    if (mesh.Cells[c].IsBand || (bx[c] == Complex.Zero && by![c] == Complex.Zero)) continue;
                    jx[c] += bx[c]; jy[c] += by![c];        // a strip's cell is elementary: one piece, so its mean is the piece
                    mag[c] = Math.Sqrt(jx[c].Magnitude * jx[c].Magnitude + jy[c].Magnitude * jy[c].Magnitude);
                }
            for (int c = 0; c < n; c++)
            {
                var cell = mesh.Cells[c];
                if (!cell.IsBand) continue;
                if (mesh.HasBlocks)
                {
                    jx[c] = bx[c]; jy[c] = by![c];
                    mag[c] = Math.Sqrt(jx[c].Magnitude * jx[c].Magnitude + jy[c].Magnitude * jy[c].Magnitude);
                }
                pieces!.Add(new PlanarCurrentPiece(c, cell.LayerIndex, cell.XMin, cell.YMin, cell.XMax, cell.YMax,
                                                  jx[c], jy[c], mag[c]) { Ring = cell.Shape!.Ring });
                max = Math.Max(max, mag[c]);
            }
        }

        double maxVia = 0;
        bool anyVia = false;
        for (int c = 0; c < n; c++)
        {
            double m = iz[c].Magnitude;
            if (m > 0) anyVia = true;
            if (m > maxVia) maxVia = m;
        }

        return new PlanarCurrentDensityMap(mag, jx, jy, max, drivenPortNumber, fHz,
                                           anyVia ? iz : null, maxVia) { Pieces = pieces };
    }

    /// <summary>
    /// <b>R-pms6-2 — the pieces of a block mesh.</b> Each rooftop half (<see cref="PlanarLocalGrid.SupportsAnyCell"/>)
    /// is a rectangle spanning its cell's full depth along its current, so at the cell's centre plane it carries
    /// ½·I_b spread over its own transverse width — the tensor rule with the SUPPORT's width in place of the cell's. A
    /// cell is cut at every transverse edge of its x-halves (in y) and of its y-halves (in x); on each piece J_x sums
    /// the x-halves covering it and J_y the y-halves. A cell all of whose halves are whole (every cut cell among them —
    /// the local grid keeps those elementary) is one piece with exactly the tensor formula.
    /// </summary>
    private static List<PlanarCurrentPiece> Pieces(
        PlanarMesh mesh, Vec<Complex> currents, Complex[] jx, Complex[] jy, double[] mag, out double max)
    {
        int n = mesh.Cells.Count;
        var halves = new List<(PlanarStepSupport S, Complex I, bool X)>[n];
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bs = mesh.Bases[b];
            if (bs.Direction == PlanarBasisDirection.Z || bs.IsEdge) continue;   // PCM-6: a band basis is mapped apart
            var (ha, hb) = PlanarLocalGrid.SupportsAnyCell(mesh, bs);
            bool x = bs.Direction == PlanarBasisDirection.X;
            (halves[ha.CellIndex] ??= []).Add((ha, currents[b], x));
            (halves[hb.CellIndex] ??= []).Add((hb, currents[b], x));
        }

        var list = new List<PlanarCurrentPiece>(n);
        max = 0;
        for (int c = 0; c < n; c++)
        {
            var cell = mesh.Cells[c];
            if (cell.IsBand) continue;                      // PCM-6: a band element is its own polygon piece
            var hs = halves[c];
            bool whole = true;
            if (hs is not null)
                foreach (var h in hs)
                    if (h.S.XMin != cell.XMin || h.S.XMax != cell.XMax || h.S.YMin != cell.YMin || h.S.YMax != cell.YMax)
                    { whole = false; break; }

            if (whole)
            {
                Complex ix = 0, iy = 0;
                if (hs is not null) foreach (var h in hs) { if (h.X) ix += 0.5 * h.I; else iy += 0.5 * h.I; }
                double tranY = cell.Width  > 0 ? cell.Area / cell.Width  : 0.0;
                double tranX = cell.Height > 0 ? cell.Area / cell.Height : 0.0;
                jx[c] = tranY > 0 ? ix / tranY : Complex.Zero;
                jy[c] = tranX > 0 ? iy / tranX : Complex.Zero;
                mag[c] = Math.Sqrt(jx[c].Magnitude * jx[c].Magnitude + jy[c].Magnitude * jy[c].Magnitude);
                list.Add(new PlanarCurrentPiece(c, cell.LayerIndex, cell.XMin, cell.YMin, cell.XMax, cell.YMax,
                                                jx[c], jy[c], mag[c]));
                max = Math.Max(max, mag[c]);
                continue;
            }

            var xs = new SortedSet<double> { cell.XMin, cell.XMax };
            var ys = new SortedSet<double> { cell.YMin, cell.YMax };
            foreach (var h in hs!)
            {
                if (h.X) { ys.Add(h.S.YMin); ys.Add(h.S.YMax); }
                else     { xs.Add(h.S.XMin); xs.Add(h.S.XMax); }
            }
            var xa = xs.ToArray(); var ya = ys.ToArray();
            Complex sx = 0, sy = 0; double sm = 0, area = 0;
            for (int j = 0; j + 1 < ya.Length; j++)
                for (int i = 0; i + 1 < xa.Length; i++)
                {
                    double px = 0.5 * (xa[i] + xa[i + 1]), py = 0.5 * (ya[j] + ya[j + 1]);
                    Complex px_ = 0, py_ = 0;
                    foreach (var h in hs)
                    {
                        if (px < h.S.XMin || px > h.S.XMax || py < h.S.YMin || py > h.S.YMax) continue;
                        if (h.X) px_ += 0.5 * h.I / (h.S.YMax - h.S.YMin);
                        else     py_ += 0.5 * h.I / (h.S.XMax - h.S.XMin);
                    }
                    double m = Math.Sqrt(px_.Magnitude * px_.Magnitude + py_.Magnitude * py_.Magnitude);
                    double a = (xa[i + 1] - xa[i]) * (ya[j + 1] - ya[j]);
                    list.Add(new PlanarCurrentPiece(c, cell.LayerIndex, xa[i], ya[j], xa[i + 1], ya[j + 1], px_, py_, m));
                    sx += a * px_; sy += a * py_; sm += a * m; area += a;
                    max = Math.Max(max, m);
                }
            jx[c] = area > 0 ? sx / area : 0;
            jy[c] = area > 0 ? sy / area : 0;
            mag[c] = area > 0 ? sm / area : 0;
        }
        return list;
    }

    /// <summary>
    /// Records <see cref="PlanarCurrentDensityMap.OnDrawnMetal"/>: a cell is on drawn metal when its
    /// metal centroid lies inside a polygon of <paramref name="drawn"/> on the cell's own level.
    /// Returns <paramref name="map"/> unchanged when <paramref name="drawn"/> is the problem that was
    /// meshed, since then nothing was grown.
    /// </summary>
    /// <param name="drawn">The artwork as drawn, before any feed was grown. Its levels are the
    /// meshed problem's levels, index for index — the feed extension replaces polygons, never
    /// levels.</param>
    public static PlanarCurrentDensityMap MarkDrawnMetal(
        PlanarCurrentDensityMap map, PlanarMesh mesh, PlanarProblem drawn, PlanarProblem meshed)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(drawn);
        if (ReferenceEquals(drawn.Layers, meshed.Layers)) return map;

        var mask = new bool[mesh.Cells.Count];
        for (int c = 0; c < mask.Length; c++)
        {
            var cell = mesh.Cells[c];
            if (cell.LayerIndex < 0 || cell.LayerIndex >= drawn.Layers.Count) { mask[c] = true; continue; }
            foreach (var poly in drawn.Layers[cell.LayerIndex].Polygons)
                if (poly.Contains(cell.CentroidX, cell.CentroidY)) { mask[c] = true; break; }
        }
        return map with { OnDrawnMetal = mask };
    }

    /// <summary>
    /// The total current crossing one transverse column's centre plane, <c>Σ J·(transverse
    /// extent)</c> over the given cells — the quantity Tier 4 checks against
    /// <see cref="PlanarExcitation.LineCurrent"/>'s two adjacent edge currents.
    /// </summary>
    public static Complex ColumnCurrent(
        PlanarMesh mesh, PlanarCurrentDensityMap map,
        IEnumerable<int> cells, PlanarBasisDirection direction)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(map);

        Complex sum = Complex.Zero;
        foreach (int c in cells)
        {
            var cell = mesh.Cells[c];
            // The same mean transverse extent the density was formed with, so the two are exact
            // inverses on a cut cell as well as on a whole one.
            sum += direction == PlanarBasisDirection.X
                ? map.Jx[c] * (cell.Width  > 0 ? cell.Area / cell.Width  : 0.0)
                : map.Jy[c] * (cell.Height > 0 ? cell.Area / cell.Height : 0.0);
        }
        return sum;
    }

    /// <summary>
    /// <b>PCM-6 R-pcm6-1 — the current crossing a straight cut</b>, <c>∫ J·n̂ dℓ</c> along the segment from
    /// <paramref name="p0"/> to <paramref name="p1"/> on level <paramref name="layerIndex"/>, n̂ the cut's right-hand normal
    /// (its direction turned −90°). Exact on any mesh whose halves are affine on convex polygons — a tensor grid or a band —
    /// because each half's share is its own clipped piece of the cut times the current at that piece's midpoint. A cut
    /// that runs along a cell edge counts that edge from both sides; choose one through cell interiors.
    /// </summary>
    public static Complex CutCurrent(PlanarMesh mesh, Vec<Complex> basisCurrents, EmPoint p0, EmPoint p1,
                                     int layerIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        double dx = p1.X - p0.X, dy = p1.Y - p0.Y, len = Math.Sqrt(dx * dx + dy * dy);
        double nx = dy / len, ny = -dx / len;
        Complex sum = 0;
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bs = mesh.Bases[b];
            if (bs.Direction == PlanarBasisDirection.Z || bs.AttachesToGround || bs.LayerIndex != layerIndex) continue;
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, bs);
            foreach (var h in (PlanarBasisHalf[])[ha, hb])
            {
                if (Clip(h.Ring, p0, dx, dy) is not var (t0, t1) || !(t1 > t0)) continue;
                double tm = 0.5 * (t0 + t1);
                var (fx, fy) = h.Current.At(p0.X + tm * dx, p0.Y + tm * dy);
                sum += basisCurrents[b] * ((fx * nx + fy * ny) * (t1 - t0) * len);
            }
        }
        return sum;
    }

    /// <summary>The parameter interval [t0, t1] ⊂ [0, 1] of the segment p0 + t·d inside the convex polygon, or null.</summary>
    private static (double, double)? Clip(IReadOnlyList<EmPoint> ring, EmPoint p0, double dx, double dy)
    {
        int n = ring.Count;
        double area = 0;
        for (int i = 0, j = n - 1; i < n; j = i++) area += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
        double s = area >= 0 ? 1 : -1;
        double t0 = 0, t1 = 1;
        for (int i = 0; i < n; i++)
        {
            var a = ring[i]; var c = ring[(i + 1) % n];
            double ex = c.X - a.X, ey = c.Y - a.Y;
            // inside: s·cross(e, p − a) ≥ 0
            double f0 = s * (ex * (p0.Y - a.Y) - ey * (p0.X - a.X));
            double fd = s * (ex * dy - ey * dx);
            if (fd == 0) { if (f0 < 0) return null; continue; }
            double t = -f0 / fd;
            if (fd > 0) t0 = Math.Max(t0, t); else t1 = Math.Min(t1, t);
            if (t0 >= t1) return null;
        }
        return (t0, t1);
    }

    /// <summary>
    /// Every cell whose own axis-index along <paramref name="direction"/> equals
    /// <paramref name="index"/> — one transverse column (or row) of the tensor grid, in L8b's cell
    /// order. A convenience for the callers that need a cut, so nobody re-derives the index rule.
    /// </summary>
    public static IReadOnlyList<int> Column(
        PlanarMesh mesh, PlanarBasisDirection direction, int index, int layerIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var list = new List<int>();
        for (int c = 0; c < mesh.Cells.Count; c++)
        {
            var cell = mesh.Cells[c];
            if (cell.LayerIndex != layerIndex) continue;
            int i = direction == PlanarBasisDirection.X ? cell.IX : cell.IY;
            if (i == index) list.Add(c);
        }
        return list;
    }
}
