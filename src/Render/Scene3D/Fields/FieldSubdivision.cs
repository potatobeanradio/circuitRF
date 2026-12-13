// brief-em3d-144 R-em3d144-1 — the ONE subdivision of a drawn field's triangles, shared by the glTF export (GltfExport.Field) and the
// 3D view's vector picture (Em3dFieldBands). The view maps the value per fragment of the interpolated CHANNELS, so a triangle's
// colour is not linear across it: a magnitude of interpolated complex components bends, and a dB scale bends further. Each triangle
// is therefore split in four — its channels interpolated as the GPU interpolates them — until no edge spans more than `span` of the
// colour range, at most `levels` times. What comes out is each final triangle's corners, as positions (scene-local metres) and
// their places in the range (FieldColorScale.Position: 0-1, clamped as the view clamps).
//
// glTF passes GltfExport.FieldSpan and FieldLevels; the vector picture passes a finer span. One rule, two parameters.

namespace CircuitRF.Render.Scene3D.Fields;

/// <summary>A corner of a subdivided field triangle: its position (scene-local metres) and its place in the colour range, 0-1.</summary>
public readonly record struct FieldCorner(double X, double Y, double Z, double T);

public static class FieldSubdivision
{
    /// <summary>
    /// Splits each triangle of <paramref name="vertices"/> (three per triangle, as FieldView.Pack lays them out) until no edge spans
    /// more than <paramref name="span"/> of the range of <paramref name="scale"/>, at most <paramref name="levels"/> times, and hands each
    /// final triangle to <paramref name="emit"/>, corners in the order the split made them. Returns how many reached the level cap
    /// with an edge still spanning more than <paramref name="span"/>.
    /// </summary>
    public static long Subdivide(FieldVertex[] vertices, FieldQuantity quantity, FieldColorScale scale, double phase, double span, int levels,
                                 Action<FieldCorner, FieldCorner, FieldCorner> emit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(quantity);
        ArgumentNullException.ThrowIfNull(scale);
        ArgumentNullException.ThrowIfNull(emit);
        var q = quantity;
        int channels = q.Array.Components * (q.Array.IsComplex ? 2 : 1);
        long capped = 0;
        var v = vertices;
        for (int t = 0; t + 2 < v.Length; t += 3)
        {
            if ((t & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            capped += Split(Corner(v[t]), Corner(v[t + 1]), Corner(v[t + 2]), 0);
        }
        return capped;

        // a corner: its position and its channels, as FieldView.Pack laid them out (real parts, then imaginary)
        double[] Corner(in FieldVertex f)
        {
            var c = new double[3 + channels];
            c[0] = f.X; c[1] = f.Y; c[2] = f.Z;
            int comps = q.Array.Components;
            c[3] = f.R0;
            if (comps == 3) { c[4] = f.R1; c[5] = f.R2; }
            if (q.Array.IsComplex)
            {
                c[3 + comps] = f.I0;
                if (comps == 3) { c[3 + comps + 1] = f.I1; c[3 + comps + 2] = f.I2; }
            }
            return c;
        }

        double At(double[] c) => scale.Position(q.Evaluate(c.AsSpan(3), phase));

        static double[] Mid(double[] a, double[] b)
        {
            var m = new double[a.Length];
            for (int i = 0; i < m.Length; i++) m[i] = 0.5 * (a[i] + b[i]);
            return m;
        }

        long Split(double[] a, double[] b, double[] c, int level)
        {
            double ta = At(a), tb = At(b), tc = At(c);
            double widest = Math.Max(Math.Abs(ta - tb), Math.Max(Math.Abs(tb - tc), Math.Abs(tc - ta)));
            if (widest > span && level < levels)
            {
                var ab = Mid(a, b); var bc = Mid(b, c); var ca = Mid(c, a);
                return Split(a, ab, ca, level + 1) + Split(ab, b, bc, level + 1) + Split(ca, bc, c, level + 1) + Split(ab, bc, ca, level + 1);
            }
            emit(new FieldCorner(a[0], a[1], a[2], ta), new FieldCorner(b[0], b[1], b[2], tb), new FieldCorner(c[0], c[1], c[2], tc));
            return widest > span ? 1 : 0;
        }
    }
}
