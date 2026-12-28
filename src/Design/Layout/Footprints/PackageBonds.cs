// Where a bond wire can land on the packages a layout places: each lead's inner end and the pad, with its height and its inside pin.
//
// A bond spot helps and never restricts: a foot may be put anywhere. It is not copper on a layer either, so no copper reader sees
// one; whoever reads a wire's foot asks here first.

using CircuitRF.Design.Layout.Drc;
using CircuitRF.WBond;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>One bond spot of a placed package.</summary>
/// <param name="Pin">Its inside pin: <c>1i</c>, <c>G1i</c>, <c>Si</c>.</param>
/// <param name="Port">That pin's number on the Package component, from 1.</param>
/// <param name="Region">Its outline in the layout's frame, DBU.</param>
/// <param name="TopNm">The height of its top, as a wire's points state heights (<see cref="WBondLayerHeights"/>). Below zero where the
/// slug of a cutout package hangs under the board's ground plane.</param>
/// <param name="IsPad">The pad or flange, which a die can stand on.</param>
public sealed record PackageBondSpot(PlacedPackage Package, string Pin, int Port, Path64 Region, long TopNm, bool IsPad)
{
    /// <summary><c>PKG1 G1i</c>.</summary>
    public string Name => $"{Package.Path} {Pin}";

    public bool Covers(long x, long y)
        => Clipper.PointInPolygon(new Point64(x, y), Region) != PointInPolygonResult.IsOutside;
}

/// <summary>What a wire's foot stands on: the height of its top, as a wire's points state heights, and its name.</summary>
public readonly record struct FootSeat(long TopNm, string Name);

/// <summary>The bond spots of every package a layout places, at any depth.</summary>
public sealed class PackageBonds
{
    public static readonly PackageBonds None = new([]);

    private readonly (PackageBondSpot Spot, Rect64 Box)[] _spots;

    private readonly Lazy<InsideParts> _parts;
    private readonly Func<PlacedPackage?, long> _datum;
    private long _bottomNm;

    private PackageBonds(IEnumerable<PackageBondSpot> spots, Func<InsideParts>? parts = null, Func<PlacedPackage?, long>? datum = null)
    {
        _spots = [.. spots.Select(s => (s, Clipper.GetBounds(s.Region)))];
        _parts = new(parts ?? (() => InsideParts.None));
        _datum = datum ?? (_ => 0);
    }

    public bool Any => _spots.Length > 0;

    /// <summary>The parts in the packages and on the board, read when first asked for.</summary>
    public InsideParts Parts => _parts.Value;

    /// <summary>A part's bottom and top above the bottom of the layout's stackup, where a 3D view has z = 0.</summary>
    public (long BottomNm, long TopNm) HeightOf(InsidePart part)
    {
        long datum = _datum(part.Package) - _bottomNm;
        return part.OnBottom ? (datum - part.TopNm, datum - part.RestsNm) : (datum + part.RestsNm, datum + part.TopNm);
    }

    public IEnumerable<PackageBondSpot> Spots => _spots.Select(s => s.Spot);

    /// <summary>The bond spots of a layout on disk, with the parts standing inside its packages.</summary>
    public static PackageBonds Of(LayoutView view, string? clayPath, Technology? tech)
    {
        var packages = PlacedPackages.Of(view, clayPath, tech);
        return packages.Count == 0 || string.IsNullOrEmpty(clayPath) ? Of(packages, tech, view.DbuPerMicron) : WithParts(view, clayPath, tech, packages);
    }

    /// <summary>The same, with the parts of a layout that places no package too.</summary>
    public static PackageBonds WithParts(LayoutView view, string clayPath, Technology? tech) => WithParts(view, clayPath, tech, PlacedPackages.Of(view, clayPath, tech));

    private static PackageBonds WithParts(LayoutView view, string clayPath, Technology? tech, IReadOnlyList<PlacedPackage> packages)
        => Of(packages, tech, view.DbuPerMicron, () => PartsOf(view, clayPath, tech, packages));

    /// <summary>The parts standing inside a layout's packages, and the chips on it.</summary>
    public static InsideParts PartsOf(LayoutView view, string clayPath, Technology? tech, IReadOnlyList<PlacedPackage>? placed = null)
    {
        var packages = placed ?? PlacedPackages.Of(view, clayPath, tech);
        string dir = Path.GetDirectoryName(Path.GetFullPath(clayPath))!;
        string? cws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(dir);
        var cache = new TechnologyCache();
        return InsideParts.Of(view.Instances, dir, tech, packages, view.DbuPerMicron,
                              (techRef, clay) => TechnologyResolver.ResolveForDocument(techRef, clay, cws, cache).Resolution.Tech,
                              without => tech is null ? [] : Em.EmGeometry.Flatten(view, clayPath, tech, without).Shapes);
    }

    /// <param name="parts">The parts inside those packages and the chips on the board, asked for when a foot is put somewhere. Null knows of none.</param>
    public static PackageBonds Of(IReadOnlyList<PlacedPackage> packages, Technology? tech, int dbuPerMicron, Func<InsideParts>? parts = null)
    {
        if (packages.Count == 0 && parts is null) return None;
        var heights = WBondLayerHeights.Resolve(tech);
        return new PackageBonds(packages.SelectMany(p => SpotsOf(p, heights, tech, dbuPerMicron)), parts,
                                p => p is null ? heights.StackBottomNm : UndersideNm(p, heights, tech)) { _bottomNm = heights.StackBottomNm };
    }

    /// <summary>The height of a package's underside. One on the bottom hangs from the underside of the copper its lands are on.</summary>
    private static long UndersideNm(PlacedPackage p, WBondLayerHeights heights, Technology? tech)
    {
        long seat = heights.ZNmOf(p.LandLayer);
        if (p.OnBottom && tech?.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(p.LandLayer)) is { } copper)
            seat -= LayoutUnits.DbuToNm(copper.ThicknessDbu, LayoutUnits.DefaultDbuPerMicron);
        return seat + (p.OnBottom ? -1 : 1) * (long)(p.Body.SeatMm * 1_000_000m);
    }

    private static IEnumerable<PackageBondSpot> SpotsOf(PlacedPackage p, WBondLayerHeights heights, Technology? tech, int dbuPerMicron)
    {
        var body = p.Body;
        if (PackageTypes.Find(body.Name) is not { } type) yield break;
        long under = UndersideNm(p, heights, tech);
        long Top(decimal mm) => under + (p.OnBottom ? -1 : 1) * (long)(mm * 1_000_000m);
        Path64 Region(IReadOnlyList<(decimal X, decimal Y)> plan) => [.. plan.Select(q =>
        {
            var (x, y) = p.At(q.X, q.Y, dbuPerMicron);
            return new Point64((long)Math.Round(x), (long)Math.Round(y));
        })];

        for (int k = 0; k < body.Leads.Count; k++)
            yield return new PackageBondSpot(p, type.PinNames[type.OuterPinCount + k], type.OuterPinCount + k + 1,
                                             Region(body.Leads[k].Bond), Top(body.LeadZMm + body.LeadTMm), false);
        if (body.PadBond is { } pad)
            yield return new PackageBondSpot(p, type.PinNames[^1], type.PinCount, Region(pad), Top(body.PadTopMm), true);
    }

    /// <summary>The spot a wire's foot at (<paramref name="x"/>, <paramref name="y"/>) is on, or null. Leads before pads, because a lead
    /// can overhang the pad under it. A package under the board takes only a foot below the board's ground plane: above it, the foot
    /// is on whatever the top holds there.</summary>
    /// <param name="zNm">The foot's height; null asks by position alone.</param>
    public PackageBondSpot? At(long x, long y, long? zNm = null)
    {
        PackageBondSpot? pad = null;
        foreach (var (spot, box) in _spots)
        {
            if (x < box.left || x > box.right || y < box.top || y > box.bottom || !spot.Covers(x, y)) continue;
            if (spot.Package.OnBottom && zNm is >= 0) continue;
            if (!spot.IsPad) return spot;
            pad ??= spot;
        }
        return pad;
    }

    /// <summary>What a foot at a point stands on: a bond spot, or a part inside the package or on the board where that is higher. Null off both.</summary>
    public FootSeat? SeatAt(long x, long y, long? zNm = null)
    {
        FootSeat? seat = At(x, y, zNm) is { } spot ? new FootSeat(spot.TopNm, spot.Name) : null;
        foreach (var part in _parts.Value.Parts)
        {
            if (part.OnBottom && zNm is >= 0 || !part.Covers(x, y)) continue;
            int up = part.OnBottom ? -1 : 1;
            long top = _datum(part.Package) + up * part.TopAt(x, y);
            if (seat is null || up * top > up * seat.Value.TopNm) seat = new FootSeat(top, part.Path);
        }
        return seat;
    }

    /// <summary>The placed parts that stand inside a package the same cell places, by name and extent.</summary>
    public static IReadOnlyList<(string Path, Bbox Box)> PartsInside(LayoutView view, string baseDir, Technology? tech, IReadOnlyList<PlacedPackage> packages)
        => packages.Count == 0 ? [] : [.. InsideParts.Find(view.Instances, baseDir, tech, packages, view.DbuPerMicron).Select(f => (f.Path, f.Box))];

    /// <summary>The nearest point of the nearest spot within <paramref name="tolerance"/>, DBU: the point itself when it is on one.</summary>
    public (PackageBondSpot Spot, long X, long Y)? Near(long x, long y, long tolerance)
    {
        if (At(x, y) is { } on) return (on, x, y);
        (PackageBondSpot Spot, long X, long Y)? best = null;
        double bestD2 = (double)tolerance * tolerance;
        foreach (var (spot, box) in _spots)
        {
            if (x < box.left - tolerance || x > box.right + tolerance || y < box.top - tolerance || y > box.bottom + tolerance) continue;
            for (int i = 0; i < spot.Region.Count; i++)
            {
                var (a, b) = (spot.Region[i], spot.Region[(i + 1) % spot.Region.Count]);
                double dx = b.X - a.X, dy = b.Y - a.Y, n = dx * dx + dy * dy;
                double t = n == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / n, 0, 1);
                double px = a.X + t * dx, py = a.Y + t * dy, d2 = (px - x) * (px - x) + (py - y) * (py - y);
                if (d2 > bestD2) continue;
                bestD2 = d2;
                // Rounding can put a point of a slanted edge outside; two units towards the middle cannot.
                double mx = (box.left + box.right) / 2.0 - px, my = (box.top + box.bottom) / 2.0 - py, m = Math.Max(1, Math.Sqrt(mx * mx + my * my));
                best = (spot, (long)Math.Round(px + 2 * mx / m), (long)Math.Round(py + 2 * my / m));
            }
        }
        return best;
    }

    /// <summary>The plane under <paramref name="array"/>: the top of a package's pad when every foot of every wire is inside that one
    /// package, or null for the board's own.</summary>
    public (long ZNm, string Name)? PlaneOf(WireArray array, int dbuPerMicron)
    {
        PlacedPackage? package = null;
        foreach (var wire in array.Wires)
        {
            if (wire.Points.Count < 2) return null;
            foreach (var foot in new[] { wire.Points[0], wire.Points[^1] })
            {
                if (At(LayoutUnits.NmToDbu(foot.X, dbuPerMicron), LayoutUnits.NmToDbu(foot.Y, dbuPerMicron), foot.Z) is not { } spot
                    || package is not null && !ReferenceEquals(package, spot.Package)) return null;
                package = spot.Package;
            }
        }
        // A package on the bottom has its pad above its wires, and the wires' images are taken below them.
        return package is { OnBottom: false } && Spots.FirstOrDefault(s => s.IsPad && ReferenceEquals(s.Package, package)) is { } pad
            ? (pad.TopNm, $"{package.Path} {(package.Body.Cutout ? "flange" : "pad")}") : null;
    }
}
