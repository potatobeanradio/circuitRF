// Conformal boundary cells — the closed-form INNER integrals over a general simple POLYGON, for an
// observation point lying in the same plane.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════
// WHY THIS FILE EXISTS
// ══════════════════════════════════════════════════════════════════════════════════════════════
//
// L8c's whole payoff is that the inner integral of the 4-D Galerkin double integral is CLOSED FORM
// (RectangleIntegrals) rather than numerical — "the classic near-singular difficulty comes from doing
// BOTH integrals numerically, and here only one of them is". A CUT cell is not a rectangle, so a
// conformal mesh either gives that payoff back or generalises it. This file generalises it.
//
// brief-conformal-boundary-cells.md §3 named three routes and asked for the measurement that chooses:
// (a) derive the same six over a TRIANGLE and express a cut cell as rectangle ± triangle,
// (b) a numerical inner integral for cut cells only,
// (c) keep the rectangle's closed form and correct only the WEIGHT.
//
// **This is (a), taken to its natural generality: the same six over an arbitrary simple polygon, of
// which BOTH a rectangle and a triangle are special cases.** The brief's own hint is what makes that
// no harder than the triangle — "the corner primitive generalises: the classic route is to reduce the
// surface integral to a sum over the polygon's EDGES". Once the reduction is per-EDGE there is no
// reason to stop at three of them, and expressing a cut cell as "rectangle minus triangle" (with its
// sign bookkeeping, its degenerate cases where the cut clips a corner versus a side, and its second
// closed-form family) simply disappears: the cut cell IS a polygon and is integrated as one.
//
// (b) was not taken, and (c) was not taken. (c) is refused on the argument the brief itself makes —
// it puts source where there is no metal. (b) is measured against this file rather than shipped; see
// PolygonIntegralTests, which is the Tier-1 ladder RectangleIntegralTests already runs, re-run here.
//
// ══════════════════════════════════════════════════════════════════════════════════════════════
// DERIVATION — from the polar reduction, not transcribed (the D4 rule L8a and L8c both followed)
// ══════════════════════════════════════════════════════════════════════════════════════════════
//
// Put the observation point at the origin. For any integrand that is a function of the RADIUS alone,
// polar coordinates separate the region from the integrand:
//
//     ∫∫_S f(ρ) dA = ∫ dθ ∫₀^{ρ(θ)} f(s)·s ds = ∫ g(ρ(θ)) dθ ,   g(ρ) ≡ ∫₀^ρ f(s)·s ds
//
// and a polygon's ρ(θ) is piecewise the distance to ONE edge's line. So the area integral collapses
// to a sum of one-dimensional integrals along the edges — the "sum over the polygon's edges" route.
// It is EXACT for any simple polygon: the signed fan from the observation point covers the interior
// once with sign +1 and everything outside an even number of times with cancelling signs, so it needs
// neither convexity nor the observation point being inside.
//
// ONE EDGE, IN ITS OWN FRAME. For the edge A → B let
//
//     ŝ = (B − A)/|B − A|,   n̂ = (−ŝ_y, ŝ_x)  (the LEFT normal),
//     d = A·n̂ = B·n̂         (signed perpendicular offset of the line from the origin),
//     t = P·ŝ               (arc coordinate along the line, ZERO at the foot of the perpendicular),
//     ρ(t) = √(d² + t²).
//
// A point of the line is P(t) = d·n̂ + t·ŝ. The polar angle sweeps with
//
//     dθ/dt = cross(P, ŝ)/ρ² = −d/ρ²      ⇒      dθ = −d·dt/ρ²
//
// so the edge's whole contribution is
//
//     T = −d ∫_{t_A}^{t_B} g(ρ(t)) / ρ(t)² dt.                                            (★)
//
// SANITY, and it is the check the code asserts first: f ≡ 1 gives g = ρ²/2 and T = −(d/2)(t_B − t_A),
// which is exactly ½·cross(A, B) — the signed area of the triangle (O, A, B). The fan reproduces the
// shoelace formula, so the machinery is right before any singular integrand is put through it.
//
// THE THREE PULSE-WEIGHTED FORMS, from (★):
//
//   (1) f = 1/ρ.   g = ρ.        T = −d·[ asinh(t/|d|) ].
//   (2) f = ln ρ.  g = ρ²(2ln ρ − 1)/4.
//                  T = −d·[ ½(t·ln ρ − t + |d|·atan(t/|d|)) − ¼t ]
//                  using ∫ln ρ dt = t·ln ρ − t + |d|·atan(t/|d|)  (from ∫½ln(d²+t²)dt).
//   (3) f = ρ.     g = ρ³/3.     T = −(d/6)·[ t·ρ + d²·asinh(t/|d|) ]   (∫ρ dt = ½[tρ + d²asinh(t/|d|)]).
//
// THE THREE FIRST MOMENTS. The weight is a CARTESIAN coordinate measured from the observation point,
// u = ρ·cos θ (or v = ρ·sin θ), so the radial integral gains one power of s:
//
//     ∫∫_S u·f(ρ) dA = ∫ cos θ · h(ρ(θ)) dθ ,   h(ρ) ≡ ∫₀^ρ f(s)·s² ds
//
// and on the edge cos θ = P_x/ρ = (d·n̂_x + t·ŝ_x)/ρ, so
//
//     T_u = −d ∫ (d·n̂_x + t·ŝ_x) · h(ρ)/ρ³ dt.                                           (★★)
//
//   (4) f = 1/ρ.   h/ρ³ = 1/(2ρ).            T_u = −(d/2)·[ d·n̂_x·asinh(t/|d|) + ŝ_x·ρ ].
//   (5) f = ln ρ.  h/ρ³ = (ln ρ)/3 − 1/9.
//                  T_u = −d·[ d·n̂_x·(⅓∫ln ρ dt − t/9) + ŝ_x·(⅓∫t·ln ρ dt − t²/18) ],
//                  with ∫t·ln ρ dt = ½[ρ²·ln ρ − ρ²/2].
//   (6) f = ρ.     h/ρ³ = ρ/4.               T_u = −(d/4)·[ d·n̂_x·∫ρ dt + ŝ_x·ρ³/3 ].
//
// The v-moments are the same expressions with n̂_y, ŝ_y — which is why they share one code path and a
// flag rather than being written twice.
//
// d = 0 IS NOT A SPECIAL CASE TO GUARD, IT IS A ZERO. Every T above carries the factor −d, and every
// bracket grows at worst like ln(1/|d|), so d·[…] → 0. The code returns 0 outright for a d that
// underflows, which is the same number without the inf × 0. **This is what makes an observation point
// lying exactly on a cell edge — which on a Manhattan layout is not a rare event — one case rather
// than three**, the same property L8c's corner primitive was built for.
//
// Nothing here knows about frequency, a Green's function, or a mesh. Pure geometry, exactly as
// RectangleIntegrals is, which is why D6's frequency-independent core survives a cut cell.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// The six geometric cores over one region, in the pairing the matrix fill consumes them: the
/// pulse-weighted integral and the first moment, for each of <c>1/ρ</c>, <c>ln ρ</c> and <c>ρ</c>.
/// The moment is along whichever axis the caller asked for.
/// </summary>
public readonly record struct PolygonCores(
    double Inverse, double InverseMoment,
    double Log,     double LogMoment,
    double Radius,  double RadiusMoment);

/// <summary>
/// The same six with <b>both</b> first moments rather than one, which is the form an AFFINE weight
/// needs: <c>∫∫(αu + βv + γ)·f(ρ)</c> is <c>α·MomentU + β·MomentV + γ·Plain</c>. A cut cell's rooftop
/// ramp is affine in BOTH coordinates (its zero line is the oblique rim), which is why one moment is
/// no longer enough — see <see cref="RooftopSupport"/>.
/// </summary>
public readonly record struct PolygonCoresXY(
    double Inverse, double InverseU, double InverseV,
    double Log,     double LogU,     double LogV,
    double Radius,  double RadiusU,  double RadiusV);

/// <summary>
/// The six closed-form integrals of <c>1/ρ</c>, <c>ln ρ</c> and <c>ρ</c> — each with and without a
/// linear weight — over an arbitrary simple polygon, for an observation point <b>in the same
/// plane</b>. See the file header for the derivation.
///
/// <para>Every entry point takes the ring in ABSOLUTE coordinates plus the observation point, rather
/// than a pre-translated ring, because the fill calls these once per outer quadrature node and
/// translating a vertex list per node would allocate in the O(N²) inner statement.</para>
///
/// <para><b>The ring's winding sets the sign.</b> Counter-clockwise gives a positive area; a hole is
/// passed clockwise (or negated by the caller). <see cref="RectangleIntegrals"/> stays the path for a
/// whole rectangle — it is cheaper and it is what every pre-conformal number in this repository was
/// produced by — and <c>PolygonIntegralTests</c> gates the two against each other on rectangles.</para>
/// </summary>
public static class PolygonIntegrals
{
    /// <summary>∫∫ dS′ — the signed area (shoelace), which is (★) with f ≡ 1 and is therefore the
    /// first check that the edge reduction itself is right.</summary>
    public static double Area(IReadOnlyList<EmPoint> ring, double ox, double oy)
    {
        double s = 0;
        for (int i = 0, n = ring.Count, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;
            s += ax * by - bx * ay;
        }
        return 0.5 * s;
    }

    /// <summary>∫∫ u dS′ (<paramref name="alongX"/>) or ∫∫ v dS′, measured FROM the observation
    /// point. Per triangle of the fan this is the signed area times the centroid, which needs no
    /// integral at all.</summary>
    public static double AreaMoment(IReadOnlyList<EmPoint> ring, double ox, double oy, bool alongX)
    {
        double s = 0;
        for (int i = 0, n = ring.Count, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;
            double cross = ax * by - bx * ay;
            s += cross * (alongX ? ax + bx : ay + by);
        }
        return s / 6.0;
    }

    /// <summary>
    /// <b>CL1 — the three SECOND moments <c>∫∫u² dS′</c>, <c>∫∫uv dS′</c> and <c>∫∫v² dS′</c></b>,
    /// measured FROM the observation point, and the one new closed form CL1 needed.
    ///
    /// <para>It is the same signed fan <see cref="Area"/> and <see cref="AreaMoment"/> already use:
    /// on the triangle (O, A, B) put P = s·A + t·B over the unit simplex, where the Jacobian is the
    /// cross product and the only integrals wanted are ∫s² = ∫t² = 1/12 and ∫st = 1/24. So
    /// <c>∫u² = cross·(a_u² + a_u b_u + b_u²)/12</c> and
    /// <c>∫uv = cross·(2a_u a_v + a_u b_v + b_u a_v + 2 b_u b_v)/24</c>, with no quadrature and no
    /// trigonometry — the integrand has no singularity in it, unlike the six that do.</para>
    ///
    /// <para><b>Why CL1 wants it.</b> The Gram matrix ⟨f_m, f_n⟩ of two rooftops sharing a CUT cell
    /// is the integral of a PRODUCT of two affine weights (<see cref="WeightStrip"/>), and a product
    /// of two affines is a quadratic. On a whole rectangle the ramp×ramp integral is elementary and
    /// the fill takes that path instead.</para>
    /// </summary>
    public static (double UU, double UV, double VV) AreaSecondMoments(
        IReadOnlyList<EmPoint> ring, double ox, double oy)
    {
        double uu = 0, uv = 0, vv = 0;
        for (int i = 0, n = ring.Count, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;
            double cross = ax * by - bx * ay;
            uu += cross * (ax * ax + ax * bx + bx * bx);
            vv += cross * (ay * ay + ay * by + by * by);
            uv += cross * (2.0 * ax * ay + ax * by + bx * ay + 2.0 * bx * by);
        }
        return (uu / 12.0, uv / 24.0, vv / 12.0);
    }

    /// <summary>∫∫ dS′/ρ.</summary>
    public static double Inverse(IReadOnlyList<EmPoint> ring, double ox, double oy)
        => Cores(ring, ox, oy, alongX: true, wantRadius: false).Inverse;

    /// <summary>∫∫ ln ρ dS′.</summary>
    public static double Log(IReadOnlyList<EmPoint> ring, double ox, double oy)
        => Cores(ring, ox, oy, alongX: true, wantRadius: false).Log;

    /// <summary>∫∫ ρ dS′.</summary>
    public static double Radius(IReadOnlyList<EmPoint> ring, double ox, double oy)
        => Cores(ring, ox, oy, alongX: true, wantRadius: true).Radius;

    /// <summary>∫∫ u dS′/ρ, or ∫∫ v dS′/ρ.</summary>
    public static double InverseMoment(IReadOnlyList<EmPoint> ring, double ox, double oy, bool alongX)
        => Cores(ring, ox, oy, alongX, wantRadius: false).InverseMoment;

    /// <summary>∫∫ u·ln ρ dS′, or the v form.</summary>
    public static double LogMoment(IReadOnlyList<EmPoint> ring, double ox, double oy, bool alongX)
        => Cores(ring, ox, oy, alongX, wantRadius: false).LogMoment;

    /// <summary>∫∫ u·ρ dS′, or the v form.</summary>
    public static double RadiusMoment(IReadOnlyList<EmPoint> ring, double ox, double oy, bool alongX)
        => Cores(ring, ox, oy, alongX, wantRadius: true).RadiusMoment;

    /// <summary>
    /// <b>All six in one edge walk</b> — which is how the fill wants them, because the per-edge
    /// trigonometry (<c>asinh</c>, <c>atan</c>, <c>ln</c>) is shared and is what the call costs.
    /// <paramref name="wantRadius"/> skips the two order-2 cores, exactly as
    /// <c>PlanarFill.PairCores</c> already skips <c>∫∫r</c> below extraction order 2.
    /// </summary>
    public static PolygonCores Cores(IReadOnlyList<EmPoint> ring, double ox, double oy,
                                     bool alongX, bool wantRadius)
    {
        var c = CoresXY(ring, ox, oy, wantRadius);
        return alongX
            ? new PolygonCores(c.Inverse, c.InverseU, c.Log, c.LogU, c.Radius, c.RadiusU)
            : new PolygonCores(c.Inverse, c.InverseV, c.Log, c.LogV, c.Radius, c.RadiusV);
    }

    /// <inheritdoc cref="Cores"/>
    public static PolygonCoresXY CoresXY(IReadOnlyList<EmPoint> ring, double ox, double oy,
                                         bool wantRadius)
    {
        double inv = 0, invU = 0, invV = 0;
        double lg = 0, lgU = 0, lgV = 0;
        double rad = 0, radU = 0, radV = 0;
        int n = ring.Count;

        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;

            double ex = bx - ax, ey = by - ay;
            double len = double.Hypot(ex, ey);
            if (!(len > 0)) continue;                       // a repeated vertex contributes nothing

            double sx = ex / len, sy = ey / len;            // ŝ
            double nx = -sy,      ny = sx;                  // n̂, the LEFT normal
            double d  = ax * nx + ay * ny;                  // the signed perpendicular offset

            // d = 0 is a ZERO, not a special case: the whole contribution carries the factor −d and
            // every bracket below diverges no faster than ln(1/|d|). Returning early is the same
            // number without the inf × 0 — see the file header.
            if (d == 0) continue;

            double tA = ax * sx + ay * sy;
            double tB = bx * sx + by * sy;
            double ad = Math.Abs(d);

            double rA = double.Hypot(d, tA), rB = double.Hypot(d, tB);
            double asA = Math.Asinh(tA / ad), asB = Math.Asinh(tB / ad);
            double lnA = Math.Log(rA),        lnB = Math.Log(rB);

            // rB − rA WITHOUT the subtraction. The two radii agree to many digits whenever the edge
            // is short against its own distance from the observation point — which is the ordinary
            // case for a far cell and the ONLY case for an edge-graded sliver. Measured on a 1 : 1e4
            // rectangle the naive difference loses eight digits and the v-moment came out 1.7e-10
            // relative from RectangleIntegrals' own (independently gated) value; this form closes it.
            // Same identity, one algebraic step: (rB−rA)(rB+rA) = tB² − tA².
            double dr = (tB - tA) * (tB + tA) / (rB + rA);

            // ── (1) ∫dt/ρ = asinh(t/|d|) ─────────────────────────────────────────────────────
            inv += -d * (asB - asA);

            // ── (2) ∫ln ρ dt = t·ln ρ + |d|·(atan(t/|d|) − t/|d|) ───────────────────────────
            //
            // Grouped that way rather than as "… − t + |d|·atan(t/|d|)", because those two terms
            // cancel to nothing whenever |t| ≪ |d| — the case of an edge-graded cell's SHORT side seen
            // from far along its long one. Measured on the 1 : 1e4 sliver the naive grouping put the
            // u-moment 2.4e-9 from RectangleIntegrals; atan(z) − z has its own series and closes it.
            double intLnB = tB * lnB + ad * AtanMinusX(tB / ad);
            double intLnA = tA * lnA + ad * AtanMinusX(tA / ad);
            lg += -d * (0.5 * (intLnB - intLnA) - 0.25 * (tB - tA));

            // ── (4) ∫t/ρ dt = ρ ─────────────────────────────────────────────────────────────
            invU += -0.5 * d * (d * nx * (asB - asA) + sx * dr);
            invV += -0.5 * d * (d * ny * (asB - asA) + sy * dr);

            // ── (5) ∫t·ln ρ dt = ¼·ρ²(ln ρ² − 1) ────────────────────────────────────────────
            //
            // Differenced ALGEBRAICALLY rather than numerically, for the same reason as `dr` above and
            // in the same measured case: on a 1 : 1e4 sliver both endpoints' values are ≈ ¼rA² and the
            // subtraction loses eight digits (measured at 1.0e-9 relative against RectangleIntegrals).
            // With S = rB² − rA² and x = S/rA²,
            //     ρB²lnρB² − ρA²lnρA² − S  =  rA²·(ln(1+x) − x)  +  S·ln ρB²
            // and the first term is evaluated by its own series, since ln(1+x) − x cancels too.
            double s2 = (tB - tA) * (tB + tA);                     // rB² − rA², without the squares
            // rA²·(ln(1+x) − x) with x = S/rA², by whichever of the two exact routes is conditioned:
            // the SERIES when the edge is short against its distance (x → 0), and 2(ln rB − ln rA)
            // when it is not — because there x → −1 and forming 1 + x cancels catastrophically.
            // (Measured: the single branch through 1 + x left the u-moment 2.4e-9 out on the sliver,
            // which is the same fixture and the same order as the two fixes above. This one is not a
            // small-argument guard; it is a LARGE-argument one, and it is the third distinct
            // cancellation this one 1 : 1e4 rectangle has caught.)
            double lp = Math.Abs(s2) <= 0.25 * rA * rA
                ? rA * rA * Log1PMinusXSmall(s2 / (rA * rA))
                : rA * rA * 2.0 * (lnB - lnA) - s2;
            double dTLn = 0.25 * (lp + s2 * 2.0 * lnB);
            double mLnN = (intLnB - intLnA) / 3.0 - (tB - tA) / 9.0;
            double mLnS = dTLn / 3.0 - s2 / 18.0;
            lgU += -d * (d * nx * mLnN + sx * mLnS);
            lgV += -d * (d * ny * mLnN + sy * mLnS);

            if (!wantRadius) continue;

            // ── (3)/(6) ∫ρ dt = ½[tρ + d²·asinh(t/|d|)],  ∫tρ dt = ρ³/3 ─────────────────────
            double intRhoB = 0.5 * (tB * rB + d * d * asB);
            double intRhoA = 0.5 * (tA * rA + d * d * asA);
            double dRho    = intRhoB - intRhoA;
            double dCube   = dr * (rB * rB + rB * rA + rA * rA) / 3.0;
            rad  += -(d / 3.0) * dRho;
            radU += -0.25 * d * (d * nx * dRho + sx * dCube);
            radV += -0.25 * d * (d * ny * dRho + sy * dCube);
        }

        return new PolygonCoresXY(inv, invU, invV, lg, lgU, lgV, rad, radU, radV);
    }

    /// <summary>
    /// <b>PCM-6b — <c>∫∫ dS′/√(ρ² + c²)</c> over the polygon at a COMPLEX offset <paramref name="c"/></b>: MIM-8's
    /// shallow-image core (<see cref="RectangleIntegrals.InverseAtComplexOffset"/>) on any polygon, which is what a band
    /// support needs. The same edge walk as <see cref="CoresXY"/>: per edge, with p the signed distance of the observation
    /// point from the edge's line (positive on the inner side of a counter-clockwise ring), t the coordinate along it and
    /// R₀ = √(p² + c²),
    ///
    /// <code>  p·[asinh(t/R₀)]  −  c·[atan(p·t / (R₀² + c·R))],   R = √(t² + R₀²)</code>
    ///
    /// from t_A to t_B. The first bracket is the planar <c>∫dt/ρ</c> with |d| replaced by R₀ and the second is the solid
    /// angle the offset removes; at c = 0 it is <see cref="Inverse"/>. Every root is taken on the branch with positive real
    /// part, and the arctangent is evaluated at whichever of z and 1/z has modulus ≤ 1, as
    /// <see cref="RectangleIntegrals.Corner0AtComplexOffset"/> does it.
    /// </summary>
    public static Complex InverseAtComplexOffset(IReadOnlyList<EmPoint> ring, double ox, double oy, Complex c)
    {
        if (c.Imaginary == 0 && c.Real > 0) return InverseAtOffset(ring, ox, oy, c.Real);
        return MomentsAtComplexOffset(ring, ox, oy, c, first: false).I0;
    }

    /// <summary><see cref="InverseAtComplexOffset"/> at a real offset c &gt; 0, in real arithmetic.</summary>
    internal static double InverseAtOffset(IReadOnlyList<EmPoint> ring, double ox, double oy, double c)
    {
        double sum = 0, c2 = c * c;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy, bx = ring[i].X - ox, by = ring[i].Y - oy;
            double ex = bx - ax, ey = by - ay, len = Math.Sqrt(ex * ex + ey * ey);
            if (!(len > 0)) continue;
            double sx = ex / len, sy = ey / len, p = ax * sy - ay * sx;
            if (p == 0) continue;
            double tA = ax * sx + ay * sy, tB = bx * sx + by * sy, r02 = p * p + c2;
            double rA = Math.Sqrt(tA * tA + r02), rB = Math.Sqrt(tB * tB + r02);
            // asinh(tB/r0) − asinh(tA/r0), from the end each root and its t add at
            double along = tA >= 0 ? Math.Log((tB + rB) / (tA + rA)) : tB <= 0 ? Math.Log((rA - tA) / (rB - tB)) : Math.Log((tB + rB) * (rA - tA) / r02);
            sum += p * along - c * (Math.Atan(p * tB / (r02 + c * rB)) - Math.Atan(p * tA / (r02 + c * rA)));
        }
        return sum;
    }

    /// <summary>
    /// <b>BST-13 — <c>∫∫ (1, x′ − ox, y′ − oy) dS′/√(ρ² + c²)</c> over the polygon at a COMPLEX offset c</b>: the zeroth
    /// moment is <see cref="InverseAtComplexOffset"/>, and the two first moments come from <c>∇′R = (r′ − r)/R</c> by the
    /// gradient theorem, <c>∫∫ (r′ − r)/R dS′ = ∮ R n̂ dl′</c>, with n̂ the outward normal and, along an edge at distance p
    /// from the point, <c>∫ √(t² + e²) dt = ½[t·R + e²·asinh(t/e)]</c>, e² = p² + c², every root on the branch with
    /// positive real part as the zeroth moment takes it. What the band's cross-level vector rows need for the near images
    /// they take out of the remainder (RESOLVED.md §BST-13).
    /// </summary>
    public static (Complex I0, Complex Ix, Complex Iy) InverseMomentsAtComplexOffset(IReadOnlyList<EmPoint> ring,
                                                                                     double ox, double oy, Complex c)
        => MomentsAtComplexOffset(ring, ox, oy, c, first: true);

    /// <summary>One walk for both: per edge three roots, one logarithm and two arctangents, written out in real arithmetic because this is the
    /// inner loop of a band's vector rows. The difference of the two asinh is one logarithm of a ratio, taken from the end where each root
    /// and its t add; each asinh has its imaginary part within ±π/2, so the ratio's principal logarithm is their difference.</summary>
    private static (Complex I0, Complex Ix, Complex Iy) MomentsAtComplexOffset(IReadOnlyList<EmPoint> ring, double ox, double oy, Complex c, bool first)
    {
        Complex i0 = Complex.Zero, gx = Complex.Zero, gy = Complex.Zero, c2 = c * c;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;
            double ex = bx - ax, ey = by - ay;
            double len = Math.Sqrt(ex * ex + ey * ey);
            if (!(len > 0)) continue;
            double sx = ex / len, sy = ey / len;
            double p = ax * sy - ay * sx;                  // −d of CoresXY: positive on the inner side
            if (p == 0 && !first) continue;                // the whole zeroth moment carries the factor p
            double tA = ax * sx + ay * sy, tB = bx * sx + by * sy;
            Complex e2 = p * p + c2;
            if (e2 == Complex.Zero)
            {
                double flat = 0.5 * (tB * Math.Abs(tB) - tA * Math.Abs(tA));
                gx += sy * flat; gy -= sx * flat;
                continue;
            }
            Complex rA = PositiveRoot(tA * tA + e2), rB = PositiveRoot(tB * tB + e2);
            Complex along = tA >= 0 ? LogRatio(tB + rB, tA + rA) : tB <= 0 ? LogRatio(rA - tA, rB - tB) : LogRatio((tB + rB) * (rA - tA), e2);
            if (p != 0)
            {
                i0 += p * along;
                if (c != Complex.Zero) i0 -= c * (Atan(p * tB / (e2 + c * rB)) - Atan(p * tA / (e2 + c * rA)));
            }
            if (!first) continue;
            Complex fr = 0.5 * (tB * rB - tA * rA + e2 * along);
            gx += sy * fr;                                  // the outward normal (sy, −sx) of a counter-clockwise ring
            gy -= sx * fr;
        }
        return (i0, gx, gy);
    }

    /// <summary>BST-13 — <see cref="InverseMomentsAtComplexOffset"/> at a REAL offset c ≥ 0, in real arithmetic: the
    /// crossing image MIM-12a peels has a real depth, and this is the band's cross-level fill's inner loop.</summary>
    public static (double I0, double Ix, double Iy) InverseMomentsAtOffset(IReadOnlyList<EmPoint> ring, double ox,
                                                                          double oy, double c)
    {
        double i0 = 0, gx = 0, gy = 0, c2 = c * c;
        int n = ring.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double ax = ring[j].X - ox, ay = ring[j].Y - oy;
            double bx = ring[i].X - ox, by = ring[i].Y - oy;
            double ex = bx - ax, ey = by - ay;
            double len = double.Hypot(ex, ey);
            if (!(len > 0)) continue;
            double sx = ex / len, sy = ey / len;
            double p = -(ax * -sy + ay * sx);
            double tA = ax * sx + ay * sy, tB = bx * sx + by * sy;
            double e2 = p * p + c2, e = Math.Sqrt(e2);
            double rA = Math.Sqrt(tA * tA + e2), rB = Math.Sqrt(tB * tB + e2);
            double fr;
            if (e > 0)
            {
                double asB = Math.Asinh(tB / e), asA = Math.Asinh(tA / e);
                if (p != 0)
                {
                    i0 += p * (asB - asA);
                    if (c != 0) i0 -= c * (Math.Atan(p * tB / (e2 + c * rB)) - Math.Atan(p * tA / (e2 + c * rA)));
                }
                fr = 0.5 * (tB * rB - tA * rA + e2 * (asB - asA));
            }
            else fr = 0.5 * (tB * Math.Abs(tB) - tA * Math.Abs(tA));
            gx += sy * fr;
            gy += -sx * fr;
        }
        return (i0, gx, gy);
    }

    /// <summary>√z with a real part that is not negative.</summary>
    private static Complex PositiveRoot(Complex z)
    {
        double x = z.Real, y = z.Imaginary, m = Math.Sqrt(x * x + y * y);
        if (m == 0) return Complex.Zero;
        if (x >= 0) { double u = Math.Sqrt(0.5 * (m + x)); return new Complex(u, 0.5 * y / u); }
        double v = Math.Sqrt(0.5 * (m - x));
        return new Complex(0.5 * Math.Abs(y) / v, y < 0 ? -v : v);
    }

    /// <summary>The principal ln(a / b).</summary>
    private static Complex LogRatio(Complex a, Complex b)
    {
        double re = a.Real * b.Real + a.Imaginary * b.Imaginary, im = a.Imaginary * b.Real - a.Real * b.Imaginary;
        double a2 = a.Real * a.Real + a.Imaginary * a.Imaginary, b2 = b.Real * b.Real + b.Imaginary * b.Imaginary;
        return new Complex(0.5 * Math.Log(a2 / b2), Math.Atan2(im, re));
    }

    /// <summary>The principal arctangent.</summary>
    private static Complex Atan(Complex z)
    {
        double x = z.Real, y = z.Imaginary, d = x * x + (y - 1.0) * (y - 1.0);
        return new Complex(0.5 * Math.Atan2(2.0 * x, 1.0 - x * x - y * y), 0.25 * double.LogP1(4.0 * y / d));
    }

    /// <summary>
    /// <c>ln(1 + x) − x = −x²/2 + x³/3 − …</c>, <b>for |x| ≤ ¼ only</b> — the caller picks this or the
    /// logarithm-difference form, because neither is conditioned over the whole range and the choice
    /// is what the measurement above turned on.
    /// </summary>
    private static double Log1PMinusXSmall(double x)
    {
        double sum = 0, p = x * x;
        for (int k = 2; k <= 24; k++)
        {
            double t = (k % 2 == 0 ? -1.0 : 1.0) * p / k;
            sum += t;
            if (Math.Abs(t) <= 1e-20 * Math.Abs(sum)) break;
            p *= x;
        }
        return sum;
    }

    /// <summary><c>atan(z) − z</c>, which is <c>−z³/3 + z⁵/5 − …</c> and cancels to nothing for small
    /// z if the two terms are computed and subtracted.</summary>
    private static double AtanMinusX(double z)
    {
        if (Math.Abs(z) > 0.25) return Math.Atan(z) - z;

        double sum = 0, p = z * z * z, z2 = z * z;
        for (int k = 1; k <= 24; k++)
        {
            double t = (k % 2 == 1 ? -1.0 : 1.0) * p / (2 * k + 1);
            sum += t;
            if (Math.Abs(t) <= 1e-20 * Math.Abs(sum)) break;
            p *= z2;
        }
        return sum;
    }
}
