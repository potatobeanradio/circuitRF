using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>§7.1: whether the tool may design a segment.</summary>
public enum SegmentState { Locked, Free, Absent }

/// <summary>§7.1: what a segment is made of. Level 1 reads elements, lines and a wire array's estimate; a Touchstone
/// file, an EM result or a cell is kept with the segment and read from phase 4 on.</summary>
public enum SegmentContent { Element, Line, WireArray, Touchstone, Em, Cell }

/// <summary>One segment of a path: its elements in order from the generator, an optional branch to ground at its far
/// end (shunt wires to an in-package capacitor, §8.7), and the file or cell it stands for when it is not elements.</summary>
public sealed record Segment
{
    public required string Name { get; init; }
    public SegmentState State { get; init; } = SegmentState.Free;
    public SegmentContent Content { get; init; } = SegmentContent.Element;
    public IReadOnlyList<Element> Elements { get; init; } = [];
    /// <summary>A series R-L-C branch to ground at the segment's far end, or null.</summary>
    public Element? Shunt { get; init; }
    public string? Reference { get; init; }

    /// <summary>True when level 1 can evaluate it: elements, a line or a wire array's estimate.</summary>
    public bool Readable => Content is SegmentContent.Element or SegmentContent.Line or SegmentContent.WireArray;
}

/// <summary>A device's path from its current generator to the combining node (or, for an input, from the source to the
/// gate): segments in order, and the access plane — the index of the first segment the designer can connect to.
/// Segments before it are inside the part.</summary>
public sealed record Chain
{
    public required string Name { get; init; }
    public required IReadOnlyList<Segment> Segments { get; init; }
    public int Access { get; init; }

    /// <summary>The elements of the segments inside the part (before the access plane), absent ones left out.</summary>
    public IReadOnlyList<Element> Inside() => Flatten(Segments.Take(Access));

    /// <summary>The elements of every present segment.</summary>
    public IReadOnlyList<Element> All() => Flatten(Segments);

    /// <summary>Present segments level 1 cannot read; each is reported rather than silently left out.</summary>
    public IEnumerable<Segment> Unread => Segments.Where(s => s.State != SegmentState.Absent && !s.Readable);

    private static List<Element> Flatten(IEnumerable<Segment> segs)
    {
        var list = new List<Element>();
        foreach (var s in segs)
        {
            if (s.State == SegmentState.Absent || !s.Readable) continue;
            list.AddRange(s.Elements);
            if (s.Shunt is { } b) list.Add(b);
        }
        return list;
    }

    /// <summary>§7.1's output chain for a die of <paramref name="widthMm"/>: Cds locked, then drain wires, an in-package
    /// capacitor with its shunt wires, wires to the lead, the package lead and the match. Which segments exist and where
    /// the access plane sits follow the build: a bought part ends at its lead, a discrete or packaged design and a module
    /// at the die, an MMIC at the drain metal. Values are placeholders the designer replaces.</summary>
    public static Chain DefaultOutput(string name, double widthMm, PerMm perMm, string build)
    {
        bool board = build == "Discrete board";
        bool mmic = build == "MMIC";
        var cds = new Segment
        {
            Name = "Cds", State = SegmentState.Locked,
            Elements = [Element.ShuntBranch(c: perMm.Cds * widthMm)],
        };
        Segment Wire(string n, double lH, SegmentState st) => new() { Name = n, State = st, Content = SegmentContent.WireArray, Elements = [Element.SeriesBranch(l: lH)] };
        var segs = new List<Segment>
        {
            cds,
            Wire("Drain wires", mmic ? 0 : 0.1e-9, mmic ? SegmentState.Absent : board ? SegmentState.Locked : SegmentState.Free),
            new() { Name = "In-package C", State = SegmentState.Absent, Elements = [Element.ShuntBranch(c: 10e-12)] },
            Wire("Wires to lead", 0.1e-9, SegmentState.Absent),
            new() { Name = "Lead", State = mmic ? SegmentState.Absent : board ? SegmentState.Locked : SegmentState.Free, Elements = [Element.SeriesBranch(l: 0.2e-9)] },
            new() { Name = "Match", State = SegmentState.Free, Content = SegmentContent.Line, Elements = [] },
        };
        return new Chain { Name = name, Segments = segs, Access = board ? 5 : 1 };
    }

    /// <summary>The chain matrix of <paramref name="elements"/> at <paramref name="f"/>, generator side first.</summary>
    public static Abcd At(IReadOnlyList<Element> elements, double f, double centre) => Element.Chain(elements, f, centre);

    /// <summary>The electrical length of a chain, degrees: −arg S21 with <paramref name="reference"/> at both ends, so a
    /// lumped quarter-wave π of that impedance reads 90°. In [0°, 360°).</summary>
    public static double LengthDeg(IReadOnlyList<Element> elements, double f, double centre, double reference)
    {
        var m = At(elements, f, centre);
        var s21 = 2 / (m.A + m.B / reference + m.C * reference + m.D);
        double deg = -s21.Phase * 180 / Math.PI;
        return deg < -1e-9 ? deg + 360 : Math.Max(deg, 0);
    }

    /// <summary>The load at the far end that makes the generator see <paramref name="atGenerator"/> through the chain.</summary>
    public static Complex LoadAtFarEnd(Abcd m, Complex atGenerator) => (m.D * atGenerator - m.B) / (m.A - m.C * atGenerator);

    /// <summary>The impedance looking back into the chain from its far end, the generator end closed by <paramref name="y"/>.</summary>
    public static Complex LookingBack(Abcd m, Complex y) => (m.D + y * m.B) / (m.C + y * m.A);
}
