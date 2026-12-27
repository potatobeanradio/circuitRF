// Wires drawn in a 3D view stay stuck to the pads they land on (the 3D half of BondPads, which does it for a layout's
// own .wBond). An end on a pad records the pad's name through the layout instance that places it (U1/BP1) and where on the
// pad it is, in the pad's own frame; when the die moves (its instance, or the pad inside its layout) the end is put back
// where that point now is and the wire is re-shaped to its feet (WireEdits.MoveFeet), keeping its loop height.
//
// Only a layout instance placed directly in the view, and not as an array, is looked into: a pad in a nested 3D view or in
// one element of an array has no name here a wire could keep.

using System.Collections.Concurrent;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Workspace;
using CircuitRF.WBond;

namespace CircuitRF.Design.ThreeD;

/// <summary>A pad in a layout a 3D view places: its name in the view (<c>U1/BP1</c>) and the way from its frame to the
/// view's. <paramref name="Placement"/> is the instance's, in the view's DBU.</summary>
public sealed record C3dBondPad(string Path, PlacedBondPad Pad, int LayoutDbuPerMicron, C3dTransform Placement, int DocumentDbuPerMicron)
{
    private double Scale => (double)DocumentDbuPerMicron / LayoutDbuPerMicron;

    /// <summary>A point on the pad (nm: x, y in the pad's frame, z above the layout's origin) in the view, DBU.</summary>
    public C3dPoint3 ToDocument(C3dPoint3 atNm)
    {
        var (lx, ly) = Pad.ToLayout(R(atNm.X * LayoutDbuPerMicron / 1000.0), R(atNm.Y * LayoutDbuPerMicron / 1000.0));
        var local = new C3dPoint3(R(lx * Scale), R(ly * Scale), R(atNm.Z * DocumentDbuPerMicron / 1000.0));
        var (x, y, z) = Placement.Apply(local);
        return new C3dPoint3(R(x), R(y), R(z));
    }

    /// <summary>A point of the view (DBU) on the pad: <see cref="ToDocument"/>'s inverse.</summary>
    public C3dPoint3 FromDocument(C3dPoint3 p)
    {
        var (x, y, z) = Placement.Inverse().Apply(p);
        var (px, py) = Pad.ToPad(x / Scale, y / Scale);
        return new C3dPoint3(R(px * 1000.0 / LayoutDbuPerMicron), R(py * 1000.0 / LayoutDbuPerMicron), R(z * 1000.0 / DocumentDbuPerMicron));
    }

    /// <summary>Whether the view point is over the pad's metal, in plan.</summary>
    public bool Covers(C3dPoint3 p)
    {
        var (x, y, _) = Placement.Inverse().Apply(p);
        return Pad.Covers(R(x / Scale), R(y / Scale));
    }

    private static long R(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);
}

public static class C3dBondPads
{
    /// <summary>A layout's pads, with the files they were read from (the layout, its sub-cells, its technology) and those
    /// files' stamps then.</summary>
    private sealed record Read(IReadOnlyList<string> Files, string Stamps, int DbuPerMicron, IReadOnlyList<PlacedBondPad> Pads);

    private static readonly ConcurrentDictionary<string, Read> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Every pad (<see cref="BondPads"/>) in the layouts <paramref name="doc"/> places directly (a <see cref="C3dInstanceView.Layout"/> instance,
    /// not an array). <paramref name="docPath"/> is where the view is, which its cell references resolve from. A layout that
    /// cannot be read has no pads here: elaboration is what says why.
    /// </summary>
    public static IReadOnlyList<C3dBondPad> Of(C3dDocument doc, string? docPath, string? fallbackCws, TechnologyCache technologies)
    {
        var found = new List<C3dBondPad>();
        if (docPath is null) return found;
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(docPath)) ?? "";
        foreach (var inst in doc.Instances)
        {
            if (inst.View != C3dInstanceView.Layout || inst.Array is { Counts: var n } && n.Any(c => c != 1)) continue;
            if (ExternalCellRef.ResolveCellDir(inst.CellRef, baseDir) is not { } cellDir || !Directory.Exists(cellDir)) continue;
            if (CellFolder.ResolvePrimary(cellDir, ViewType.Layout).ResolvedName is not { } file) continue;
            string clay = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Layout), file);
            if (PadsOf(clay, fallbackCws, technologies) is not { } read) continue;
            var placement = inst.Placement.ToTransform();
            foreach (var pad in read.Pads)
                found.Add(new C3dBondPad(pad.Path.StartsWith(':') ? inst.Name + pad.Path : inst.Name + "/" + pad.Path, pad, read.DbuPerMicron, placement, doc.DbuPerMicron));
        }
        return found;
    }

    /// <summary>A layout's pads, kept while the files they came from are unchanged: run on every edit, so a hit reads nothing.</summary>
    private static Read? PadsOf(string clay, string? fallbackCws, TechnologyCache technologies)
    {
        if (Cache.TryGetValue(clay, out var hit) && hit.Stamps == Stamps(hit.Files)) return hit;
        try
        {
            var view = LayoutPersistence.LoadFromFile(clay);
            var (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, fallbackCws, technologies);
            List<string> files = [clay, .. LayoutFlatten.FilesRead(view, clay), .. tech.ResolvedPath is { } t ? [t] : Array.Empty<string>()];
            var read = new Read(files, Stamps(files), view.DbuPerMicron, BondPads.OfDie(view, Path.GetDirectoryName(clay) ?? "", tech.Tech));
            Cache[clay] = read;
            return read;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Stamps(IEnumerable<string> files) => string.Join("|", files.Select(Stamp));

    private static string Stamp(string? path)
    {
        if (path is null || !File.Exists(path)) return "-";
        var info = new FileInfo(path);
        return info.LastWriteTimeUtc.Ticks + ":" + info.Length;
    }

    /// <summary>The pad under the view point, the smallest where pads overlap, or null.</summary>
    public static C3dBondPad? At(IReadOnlyList<C3dBondPad> pads, C3dPoint3 p)
        => pads.Where(q => q.Covers(p)).MinBy(q => q.Pad.Area);

    /// <summary>Where an end's pad now puts it, view DBU; null when it is bonded to none, or to a pad no longer there (the
    /// end then stays where it is).</summary>
    public static C3dPoint3? Where(IReadOnlyList<C3dBondPad> pads, C3dWireEnd end)
        => end is { Pad: { } name, PadAt: { } at } && pads.FirstOrDefault(p => p.Path == name) is { } pad ? pad.ToDocument(at) : null;

    /// <summary>
    /// Each following wire with an end bonded to a pad that now puts it elsewhere, re-shaped to its feet in place: the wires
    /// that moved. <paramref name="padMoved"/>, when given, is asked first whether the pad moved since the end was last
    /// bound (an editor knows; a file read does not, and then the pad is the truth). A wire holding its
    /// span (which would pull the end off again) is left alone. A bound point keeps its expression, offset by the step.
    /// </summary>
    public static List<C3dWire> Follow(IEnumerable<C3dWire> wires, IReadOnlyList<C3dBondPad> pads, LayoutUnit unit, int dbuPerMicron,
                                       Func<C3dWire, bool, C3dPoint3, bool>? padMoved = null)
    {
        var moved = new List<C3dWire>();
        foreach (var w in wires)
        {
            if (!w.FollowPads || w.Span is not null || w.Points.Count < 2) continue;
            var a = w.Points[0];
            var b = w.Points[^1];
            C3dPoint3 Target(C3dWireEnd end, bool start, C3dPoint3 now)
                => Where(pads, end) is { } at && !Near(at, now) && padMoved?.Invoke(w, start, at) != false ? at : now;
            var s = Target(w.Start, true, a);
            var e = Target(w.End, false, b);
            if (s == a && e == b) continue;
            var was = (C3dWire)C3dPersistence.DeserializeObject(C3dPersistence.SerializeObject(w));
            var points = WireEdits.MoveFeet([.. w.Points.Select(p => new Point3(p.X, p.Y, p.Z))], new Point3(s.X, s.Y, s.Z), new Point3(e.X, e.Y, e.Z));
            w.Points = [.. points.Select(p => new C3dPoint3(p.X, p.Y, p.Z))];
            C3dWires.OffsetBoundPoints(was, w, unit, dbuPerMicron);
            moved.Add(w);
        }
        return moved;
    }

    /// <summary>
    /// Each end bonded to the pad under it, or to none: an end already where its pad puts it keeps its bond (so a pad that
    /// overlaps another does not swap it), any other takes the pad under it. A wire that does not follow pads keeps none.
    /// Returns whether anything changed.
    /// </summary>
    public static bool Bind(IEnumerable<C3dWire> wires, IReadOnlyList<C3dBondPad> pads)
    {
        bool changed = false;
        foreach (var w in wires)
        {
            if (w.Points.Count < 2) continue;
            changed |= BindEnd(w.Start, w.Points[0], w.FollowPads);
            changed |= BindEnd(w.End, w.Points[^1], w.FollowPads);
        }
        return changed;

        bool BindEnd(C3dWireEnd end, C3dPoint3 foot, bool follow)
        {
            (string?, C3dPoint3?) bond = (null, null);
            if (follow)
            {
                // A pad that is not found (deleted, renamed, or its layout unreadable just now) is no reason to forget it.
                if (end.Pad is { } name && pads.All(p => p.Path != name)) return false;
                if (Where(pads, end) is { } at && Near(at, foot)) return false;
                if (At(pads, foot) is { } pad) bond = (pad.Path, pad.FromDocument(foot));
            }
            if (end.Pad == bond.Item1 && end.PadAt == bond.Item2) return false;
            (end.Pad, end.PadAt) = bond;
            return true;
        }
    }

    /// <summary>Within one DBU on every axis: a pad frame read back through the view's rounding.</summary>
    private static bool Near(C3dPoint3 a, C3dPoint3 b) => Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1 && Math.Abs(a.Z - b.Z) <= 1;
}
