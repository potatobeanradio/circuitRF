// brief-em3d-144 R-em3d144-6 — the mesh's boundary wireframe in the 3D view's vector picture: MeshOverlay.BoundaryWireframe's edges as
// lines in the group colours the view uses, above the field and the fills, with hidden parts removed. Each edge goes through the
// splitter the outline's feature edges go through (Em3dOcclusion.Split), on the same query: a mesh edge lies on the surface it meshes,
// and the tolerance that keeps a feature edge from hiding behind its own faces keeps it visible.
//
// SIZE. A real mesh's boundary runs to hundreds of thousands of edges, so the visible pieces that meet end to end are joined into
// polylines, one path per colour, stroked thin. Over MaxEdges the mesh is left out with a note: it is never drawn without its hidden
// lines removed, and never written as a file no one can open.

using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>The view's boundary wireframe (pairs of scene-local vertices, each carrying its group colour) and the scene's origin.</summary>
public sealed record Em3dPictureMesh(Scene3DVertex[] Lines, (double X, double Y, double Z) Origin)
{
    /// <summary>R-em3d144-8 — the mesh's section edges (MeshOverlay.Section), drawn as the boundary is.</summary>
    public Scene3DVertex[] Section { get; init; } = [];
}

/// <summary>One colour of the mesh in a picture: its visible pieces joined into polylines, picture coordinates.</summary>
public sealed record Em3dMeshStroke(SKColor Colour, IReadOnlyList<IReadOnlyList<Uv>> Polylines);

public static class Em3dMeshLines
{
    /// <summary>The most edges drawn: measured, the largest boundary whose picture writes an SVG of about 10 MB.</summary>
    public const int MaxEdges = 400_000;

    /// <summary>The stroke, page units: thin enough that a dense mesh still reads as a mesh.</summary>
    public const float Stroke = 0.2f;

    /// <summary>
    /// <paramref name="mesh"/>'s edges as the picture draws them, hidden by <paramref name="occlusion"/>; with <paramref name="window"/>,
    /// only edges reaching into it. Over <see cref="MaxEdges"/>, or over the occluders' triangle budget, nothing — and
    /// <paramref name="note"/> says why.
    /// </summary>
    public static IReadOnlyList<Em3dMeshStroke> Build(Em3dPictureMesh mesh, Em3dOcclusion occlusion, (Uv Min, Uv Max)? window, out string? note,
                                                      int maxEdges = MaxEdges, CancellationToken ct = default)
    {
        note = null;
        var v = mesh.Section.Length == 0 ? mesh.Lines : [.. mesh.Lines, .. mesh.Section];
        int edges = v.Length / 2;
        if (edges == 0) return [];
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        if (edges > maxEdges)
        {
            note = string.Create(ci, $"The mesh was left out: it has {edges:N0} edges to draw, over the {maxEdges:N0} a picture draws.");
            return [];
        }
        if (occlusion.OverBudget)
        {
            note = string.Create(ci, $"The mesh was left out: the model has {occlusion.Triangles:N0} triangles, over the {occlusion.Budget:N0} this works hidden lines out for.");
            return [];
        }
        var p = occlusion.Projection;
        var o = mesh.Origin;
        var byColour = new Dictionary<uint, List<(Uv A, Uv B)>>();
        var order = new List<uint>();
        for (int e = 0; e < edges; e++)
        {
            if ((e & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            var va = v[2 * e]; var vb = v[2 * e + 1];
            // R-em3d144-8 — not cut on the section plane: the view's line pass (fs_line) never tests it, so the view draws the whole
            // wireframe, the removed side's included, and the picture draws what the view does
            if (p.ClipNear(new Point3(o.X + va.X, o.Y + va.Y, o.Z + va.Z), new Point3(o.X + vb.X, o.Y + vb.Y, o.Z + vb.Z)) is not { } seg) continue;
            if (window is { } w)
            {
                var ua = p.Project(seg.A); var ub = p.Project(seg.B);
                if (Math.Max(ua.U, ub.U) < w.Min.U || Math.Min(ua.U, ub.U) > w.Max.U || Math.Max(ua.V, ub.V) < w.Min.V || Math.Min(ua.V, ub.V) > w.Max.V)
                    continue;
            }
            if (!byColour.TryGetValue(va.Rgba, out var list)) { byColour[va.Rgba] = list = []; order.Add(va.Rgba); }
            occlusion.Split(seg.A, seg.B, (x, y, hidden) => { if (!hidden) list.Add((p.Project(x), p.Project(y))); });
        }
        return [.. order.Select(c => new Em3dMeshStroke(new SKColor((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF)),
                                                        Join(byColour[c], occlusion.Span * 1e-9)))];
    }

    /// <summary>Segments joined end to end into polylines (an end within <paramref name="eps"/> of another's is the same point).</summary>
    internal static IReadOnlyList<IReadOnlyList<Uv>> Join(List<(Uv A, Uv B)> segments, double eps)
    {
        (long, long) Key(Uv q) => ((long)Math.Round(q.U / eps), (long)Math.Round(q.V / eps));
        var at = new Dictionary<(long, long), List<int>>();
        for (int i = 0; i < segments.Count; i++)
        {
            foreach (var q in new[] { segments[i].A, segments[i].B })
            {
                var k = Key(q);
                if (!at.TryGetValue(k, out var l)) at[k] = l = new List<int>(2);
                l.Add(i);
            }
        }
        var used = new bool[segments.Count];
        var lines = new List<IReadOnlyList<Uv>>();
        for (int i = 0; i < segments.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var line = new List<Uv> { segments[i].A, segments[i].B };
            Extend(line);
            line.Reverse();
            Extend(line);
            lines.Add(line);
        }
        return lines;

        void Extend(List<Uv> line)
        {
            while (true)
            {
                var end = line[^1];
                int next = -1;
                foreach (int j in at[Key(end)]) if (!used[j]) { next = j; break; }
                if (next < 0) return;
                used[next] = true;
                var s = segments[next];
                line.Add(Key(s.A) == Key(end) ? s.B : s.A);
            }
        }
    }
}
