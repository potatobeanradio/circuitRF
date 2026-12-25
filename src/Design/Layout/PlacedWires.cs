// The bond wires of the cells a layout places, for a plan view. A cell's wires are its .wBond, beside its layout: they are not shapes
// in it, so nothing that walks shapes meets them, and a packaged die on a board would show its pads and no wires between them.

using System.Runtime.CompilerServices;
using CircuitRF.Design.Cells;
using CircuitRF.WBond;

namespace CircuitRF.Design.Layout;

/// <summary>One wire's axis in plan, x0,y0,x1,y1…, in nanometres and in the frame of the cell it was asked for.</summary>
public sealed record PlacedWire(double[] XyNm, double DiameterNm);

/// <param name="MinX">What the wires span, nanometres.</param>
public sealed record PlacedWires(IReadOnlyList<PlacedWire> Wires, double MinX, double MinY, double MaxX, double MaxY)
{
    public static readonly PlacedWires None = new([], 0, 0, 0, 0);

    private sealed class Known
    {
        public required PlacedWires Wires { get; init; }
        public required long Generation { get; init; }
        public required (string Path, DateTime Stamp)[] Files { get; init; }
        public long CheckedAt { get; set; }
    }

    private static readonly ConditionalWeakTable<LayoutView, Known> _known = new();

    /// <summary>How often the files are asked whether they have changed: this is called for every frame.</summary>
    private const long RecheckMs = 500;

    /// <summary>The wires of <paramref name="cell"/> and of every cell it places, at any depth.</summary>
    public static PlacedWires Of(LayoutView cell, string cellDir)
    {
        if (_known.TryGetValue(cell, out var known) && known.Generation == CellLayoutResolver.Generation)
        {
            if (Environment.TickCount64 - known.CheckedAt < RecheckMs) return known.Wires;
            if (known.Files.All(f => File.GetLastWriteTimeUtc(f.Path) == f.Stamp))
            {
                known.CheckedAt = Environment.TickCount64;
                return known.Wires;
            }
        }
        long generation = CellLayoutResolver.Generation;
        var wires = new List<PlacedWire>();
        var files = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        Collect(cell, cellDir, [], wires, files);
        var (x0, y0, x1, y1) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        foreach (var w in wires)
            for (int i = 0; i < w.XyNm.Length; i += 2)
                (x0, y0, x1, y1) = (Math.Min(x0, w.XyNm[i]), Math.Min(y0, w.XyNm[i + 1]), Math.Max(x1, w.XyNm[i]), Math.Max(y1, w.XyNm[i + 1]));
        var made = wires.Count == 0 ? None : new PlacedWires(wires, x0, y0, x1, y1);
        _known.AddOrUpdate(cell, new Known { Wires = made, Generation = generation, CheckedAt = Environment.TickCount64, Files = [.. files.Select(f => (f.Key, f.Value))] });
        return made;
    }

    /// <summary>The <c>.wBond</c> of the cell in <paramref name="cellDir"/>, or null when it has none that can be read.</summary>
    public static WBondDesign? DesignOf(string cellDir) => ClayOf(cellDir) is { } clay ? Read(WBondCell.FindFor(clay)) : null;

    public static WBondDesign? Read(string? wbond)
    {
        if (wbond is null) return null;
        // What is wrong with it is said where it is opened, checked or built in 3D.
        try { return WBondIo.ReadFile(wbond); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException or NotSupportedException) { return null; }
    }

    private static string? ClayOf(string cellDir)
        => CellFolder.ResolvePrimary(cellDir, ViewType.Layout).ResolvedName is { } name ? Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), name) : null;

    private static void Collect(LayoutView cell, string cellDir, HashSet<string> above, List<PlacedWire> into, Dictionary<string, DateTime> files)
    {
        if (!above.Add(cellDir)) return;
        if (ClayOf(cellDir) is { } clay)
        {
            // One that is not there yet is watched where it would be.
            string wbond = WBondCell.FindFor(clay) ?? Path.ChangeExtension(clay, WBondCell.FileExtension);
            foreach (string f in new[] { clay, wbond }) files.TryAdd(f, File.GetLastWriteTimeUtc(f));
            if (File.Exists(wbond) && Read(wbond) is { } design)
                foreach (var wire in design.AllWires())
                    if (wire.Points.Count >= 2)
                        into.Add(new PlacedWire([.. wire.Points.SelectMany(p => new double[] { p.X, p.Y })], wire.DiameterNm));
        }
        string baseDir = CellHierarchy.LayoutBaseDirOf(cellDir);
        var inside = new Dictionary<string, List<PlacedWire>>(StringComparer.Ordinal);
        foreach (var inst in cell.Instances)
        {
            if (!inside.TryGetValue(inst.CellRef, out var own))
            {
                inside[inst.CellRef] = own = [];
                var step = CellHierarchy.ResolveForWalk(inst, baseDir, above, above.Count, tech: null);
                if (step.State == InstanceResolutionState.Resolved) Collect(step.SourceView!, step.ResolvedCellDir!, above, own, files);
            }
            if (own.Count == 0) continue;
            for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                    foreach (var w in own)
                        into.Add(new PlacedWire(Through(w.XyNm, inst, row, col, cell.DbuPerMicron), w.DiameterNm * inst.Mag));
        }
        above.Remove(cellDir);
    }

    /// <summary><paramref name="xyNm"/> through one element of a placement, whose own numbers are in <paramref name="dbuPerMicron"/>:
    /// <see cref="LayoutInstanceTransform.TransformPoint"/> without its rounding to that unit.</summary>
    public static double[] Through(double[] xyNm, LayoutInstance inst, int row, int col, int dbuPerMicron)
    {
        double nmPerDbu = 1000.0 / Math.Max(1, dbuPerMicron), sx = inst.MirrorX ? -inst.Mag : inst.Mag;
        var (ox, oy) = LayoutInstanceTransform.ArrayCellOrigin(inst, row, col);
        var (c, s) = LayoutAngle.CosSin(inst.RotationDegrees);
        var to = new double[xyNm.Length];
        for (int i = 0; i < to.Length; i += 2)
        {
            double x = sx * xyNm[i], y = inst.Mag * xyNm[i + 1];
            (to[i], to[i + 1]) = (ox * nmPerDbu + x * c - y * s, oy * nmPerDbu + x * s + y * c);
        }
        return to;
    }
}
