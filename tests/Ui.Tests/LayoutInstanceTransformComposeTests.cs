using CircuitRF.Ui.Layout;
using Xunit;

namespace CircuitRF.Ui.Tests;

// ──────────────────────────────────────────────────────────────────────────────
//  Phase L3c (brief-L3c-flatten-and-group.md §2) — LayoutInstanceTransform.ComposeInstances: composing
//  an outer instance's transform with one of its sub-cell's own (inner) instances must produce a
//  SINGLE equivalent LayoutInstance whose own TransformPoint reproduces exactly
//  outer.TransformPoint(inner.TransformPoint(local)) for every local point — this is what makes
//  Flatten Hierarchy pixel-identical when the sub-cell being flattened itself contains an instance.
// ──────────────────────────────────────────────────────────────────────────────

public sealed class LayoutInstanceTransformComposeTests
{
    private static readonly LayoutRotation[] AllRotations =
        [LayoutRotation.R0, LayoutRotation.R90, LayoutRotation.R180, LayoutRotation.R270];

    public static IEnumerable<object[]> AllCombos()
    {
        foreach (var rOuter in AllRotations)
        foreach (var mOuter in new[] { false, true })
        foreach (var rInner in AllRotations)
        foreach (var mInner in new[] { false, true })
        foreach (var magOuter in new[] { 1.0, 2.0 })
        foreach (var magInner in new[] { 1.0, 3.0 })
            yield return [rOuter, mOuter, rInner, mInner, magOuter, magInner];
    }

    [Theory]
    [MemberData(nameof(AllCombos))]
    public void ComposeInstances_MatchesNestedTransformPoint_ForEveryLocalPoint(
        LayoutRotation rOuter, bool mOuter, LayoutRotation rInner, bool mInner, double magOuter, double magInner)
    {
        var outer = new LayoutInstance { CellRef = "Outer", X = 1000, Y = -500, Rot = rOuter, MirrorX = mOuter, Mag = magOuter };
        var inner = new LayoutInstance { CellRef = "Inner", X = 300, Y = 700, Rot = rInner, MirrorX = mInner, Mag = magInner };

        var composed = LayoutInstanceTransform.ComposeInstances(outer, row: 0, col: 0, inner);

        // Several representative local points, including off-axis ones (rotation/mirror bugs often
        // only show up when both coordinates are non-zero and unequal).
        (long X, long Y)[] localPoints = [(0, 0), (100, 0), (0, 100), (137, -241), (-59, 83)];

        foreach (var (lx, ly) in localPoints)
        {
            var (sx, sy) = LayoutInstanceTransform.TransformPoint(lx, ly, inner, 0, 0);
            var expected = LayoutInstanceTransform.TransformPoint(sx, sy, outer, 0, 0);
            var actual = LayoutInstanceTransform.TransformPoint(lx, ly, composed, 0, 0);

            // Integer DBU rounding on each of the two separate transform steps vs. the one combined
            // step can legitimately differ by a rounding ULP — assert within 1 DBU, not bit-exact.
            Assert.True(Math.Abs(expected.X - actual.X) <= 1,
                $"X mismatch: expected {expected.X}, got {actual.X} (outer R{rOuter}/M{mOuter}/x{magOuter}, inner R{rInner}/M{mInner}/x{magInner}, local ({lx},{ly}))");
            Assert.True(Math.Abs(expected.Y - actual.Y) <= 1,
                $"Y mismatch: expected {expected.Y}, got {actual.Y} (outer R{rOuter}/M{mOuter}/x{magOuter}, inner R{rInner}/M{mInner}/x{magInner}, local ({lx},{ly}))");
        }
    }

    [Fact]
    public void ComposeInstances_MirrorXor_MagProduct()
    {
        var outer = new LayoutInstance { CellRef = "O", Rot = LayoutRotation.R0, MirrorX = true, Mag = 2.0 };
        var inner = new LayoutInstance { CellRef = "I", Rot = LayoutRotation.R0, MirrorX = true, Mag = 3.0 };
        var composed = LayoutInstanceTransform.ComposeInstances(outer, 0, 0, inner);

        Assert.False(composed.MirrorX);   // true XOR true = false
        Assert.Equal(6.0, composed.Mag, precision: 9);
    }

    /// <summary>An array in a turned, mirrored or scaled cell: each element is where the two placements, one after the other, put it. At a right
    /// angle it stays one array; at another it cannot, since an array's pitch is along the axes of the layout that holds it.</summary>
    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(90, false, 1)]
    [InlineData(180, false, 1)]
    [InlineData(270, true, 1)]
    [InlineData(0, true, 1)]
    [InlineData(30, false, 6)]
    public void ComposeEach_AnInnerArrayIsWhereItsElementsAre(double turn, bool mirror, int placements)
    {
        var outer = new LayoutInstance { CellRef = "O", X = 700, Y = -300, RotationDegrees = turn, MirrorX = mirror, Mag = 2.0 };
        var inner = new LayoutInstance { CellRef = "I", X = 5000, Y = 1000, Rows = 2, Cols = 3, PitchX = 1000, PitchY = 4000 };
        var expected = new List<(double, double)>();
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 3; c++)
            {
                var (x, y) = LayoutInstanceTransform.TransformPoint(0, 0, inner, r, c);
                expected.Add(LayoutInstanceTransform.TransformPoint(x, y, outer, 0, 0) is var (gx, gy) ? (gx, gy) : default);
            }
        var composed = LayoutInstanceTransform.ComposeEach(outer, 0, 0, inner).Select(e => e.Instance).ToList();
        Assert.Equal(placements, composed.Count);
        var found = new List<(double X, double Y)>();
        foreach (var i in composed)
            for (int r = 0; r < Math.Max(1, i.Rows); r++)
                for (int c = 0; c < Math.Max(1, i.Cols); c++) found.Add(LayoutInstanceTransform.TransformPoint(0, 0, i, r, c) is var (x, y) ? (x, y) : default);
        Assert.Equal(6, found.Count);
        Assert.All(expected, e => Assert.Contains(found, f => Math.Abs(f.X - e.Item1) <= 1.5 && Math.Abs(f.Y - e.Item2) <= 1.5));
    }

    [Fact]
    public void ComposeInstances_DoesNotSetCellRef_CallerMustRebase()
    {
        var outer = new LayoutInstance { CellRef = "Outer" };
        var inner = new LayoutInstance { CellRef = "../Sibling" };
        var composed = LayoutInstanceTransform.ComposeInstances(outer, 0, 0, inner);
        Assert.Equal("../Sibling", composed.CellRef);   // verbatim — caller rebases relative to the new parent
    }
}
