// The sizes of a document over several transistor sizes (brief MC-FAM R-mcfam-1, R-mcfam-2).
//
// A process declares a transistor family as one model scalable in finger count N and unit width W, measured at a few sizes.
// One .cmc holds them all: each data set states the size it was measured at (its Fingers and UnitWidth conditions), or its
// pattern reads one per file ({n}, {w:um}); a set that states neither is the document's base periphery, N0 × W0, which is
// also the size the model is written at. So every existing document is a one-size document, and reads as it always did.
//
// Every step sees a point as the device at its own size: the network it is embedded in is the base network with each
// variable scaled by its rule (PeripheryScaling, the rule the exported .cmodel applies when a schematic places another
// size), and its intrinsic currents, admittances and charges, once through that network, are divided by the point's
// periphery ratio N·W / (N0·W0) — the base core's own, since the core scales with the total periphery by construction.
// IntrinsicExtraction does both, so the steps that read its result fit the base core to every size at once.

using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using RfCore.Data;

namespace CircuitRF.Design.Modeling;

/// <summary>A transistor's size: its finger count and unit gate width (metres).</summary>
public sealed record DeviceSize(int Fingers, double UnitWidth)
{
    /// <summary>The core's width offset ΔW, metres, carried by a document's BASE size (<see cref="DeviceSizes.Base"/>) so
    /// that <see cref="DeviceSizes.Ratio"/> against it is the core's factor; 0 on every other size.</summary>
    public double WidthOffset { get; init; }

    /// <summary>The total periphery N·W, metres.</summary>
    public double Periphery => Fingers * UnitWidth;

    /// <summary>The same size within a picometre of width.</summary>
    public bool Same(DeviceSize other) => Fingers == other.Fingers && Math.Abs(UnitWidth - other.UnitWidth) <= 1e-12;

    /// <summary><c>4 × 75 µm</c>.</summary>
    public override string ToString() =>
        $"{Fingers} × {(UnitWidth * 1e6).ToString("G6", CultureInfo.InvariantCulture)} µm";

    /// <summary>A short key, <c>4x75um</c>, for a report's columns and a held-out size's spelling.</summary>
    public string Key => $"{Fingers}x{(UnitWidth * 1e6).ToString("G6", CultureInfo.InvariantCulture)}um";
}

public static class DeviceSizes
{
    /// <summary>The document's base periphery as a size, or null when it is not set.</summary>
    public static DeviceSize? Base(CmcDocument doc) =>
        doc.BasePeriphery is { } bp && CmodelFile.UnitWidthMetres(bp.UnitWidth) is { } w and > 0
            ? new DeviceSize(bp.Fingers, w) { WidthOffset = bp.WidthOffset is null || !double.IsFinite(bp.WidthOffsetMetres) ? 0.0 : bp.WidthOffsetMetres }
            : null;

    /// <summary>
    /// The size a point was measured at: the pattern's <c>{n}</c> and <c>{w}</c>, else the set's conditions, else the base.
    /// Null only when the document states no base and nothing else does.
    /// </summary>
    public static DeviceSize? Of(CmcDocument doc, CmcDataSet set, BiasPoint? point = null)
    {
        var b = Base(doc);
        int? n = point is { Fingers: var pf } && double.IsFinite(pf) ? (int)pf : set.Conditions.Fingers ?? b?.Fingers;
        double? w = point is { UnitWidth: var pw } && double.IsFinite(pw) ? pw : set.Conditions.UnitWidth ?? b?.UnitWidth;
        return n is { } nn && w is { } ww ? new DeviceSize(nn, ww) : null;
    }

    private static readonly System.Text.RegularExpressions.Regex SizeRx =
        new(@"^\s*(\d+)\s*[x×]\s*([0-9]*\.?[0-9]+(?:[eE][+-]?\d+)?)\s*(um|µm)\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A size as a held-out setting spells it, <c>4x75um</c> (or <c>4 × 75 µm</c>); null when it is not one.</summary>
    public static DeviceSize? Parse(string text)
    {
        var m = SizeRx.Match(text);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out int n) || n < 1) return null;
        double w = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 1e-6;
        return w > 0 ? new DeviceSize(n, w) : null;
    }

    /// <summary>
    /// The size held out of training (R-mcfam-8): the one the document names, none when it says <c>none</c>, else — with
    /// three sizes or more — the middle one by periphery, never the base.
    /// </summary>
    public static DeviceSize? HeldOut(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData>? data = null)
    {
        if (doc.Family.HeldOut == CmcFamily.None || Base(doc) is not { } b) return null;
        var all = All(doc, data);
        if (doc.Family.HeldOut is { } named)
            return Parse(named) is { } z ? all.FirstOrDefault(x => x.Same(z)) ?? z : null;
        if (all.Count < 3) return null;
        var byPeriphery = all.OrderBy(z => z.Periphery).ThenBy(z => z.Fingers).ToList();
        int mid = (byPeriphery.Count - 1) / 2;
        return byPeriphery[mid].Same(b) ? byPeriphery[mid + 1] : byPeriphery[mid];
    }

    /// <summary>Whether any point of the document is at a size other than the base — the documents MC-FAM reads otherwise.</summary>
    public static bool IsFamily(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData>? data = null) =>
        Base(doc) is { } b && doc.DataSets.Any(s =>
            Of(doc, s) is { } z && !z.Same(b)
            || data is not null && data.TryGetValue(s.Name, out var d) && d.Points.Any(p => Of(doc, s, p) is { } pz && !pz.Same(b)));

    /// <summary>Every size the document's data is at, the base first and then by periphery.</summary>
    public static IReadOnlyList<DeviceSize> All(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData>? data = null)
    {
        var list = new List<DeviceSize>();
        void Add(DeviceSize? z) { if (z is not null && !list.Any(x => x.Same(z))) list.Add(z); }
        foreach (var s in doc.DataSets)
        {
            if (data is not null && data.TryGetValue(s.Name, out var d)) foreach (var p in d.Points) Add(Of(doc, s, p));
            else Add(Of(doc, s));
        }
        var b = Base(doc);
        return [.. list.OrderBy(z => b is not null && z.Same(b) ? 0 : 1).ThenBy(z => z.Periphery).ThenBy(z => z.Fingers)];
    }

    /// <summary>A size's periphery ratio N·W / (N0·W0) against <paramref name="b"/>: what its core's currents, admittances and
    /// charges are divided by to be the base core's.</summary>
    public static double Ratio(DeviceSize size, DeviceSize b) =>
        PeripheryScaling.CoreFactor(size.Fingers, b.Fingers, size.UnitWidth / b.UnitWidth, b.WidthOffset / b.UnitWidth);

    /// <summary>A rule's factor at <paramref name="size"/> for a network written at <paramref name="b"/>.</summary>
    public static double Factor(string rule, DeviceSize size, DeviceSize b) =>
        PeripheryScaling.Factor(rule, size.Fingers, b.Fingers, size.UnitWidth / b.UnitWidth, b.WidthOffset / b.UnitWidth);

    /// <summary>
    /// The network values at <paramref name="size"/>: each of <paramref name="values"/> (base SI, at the base) multiplied by
    /// its variable's rule in <paramref name="rules"/> (a variable not named is fixed). The base size returns the values
    /// themselves, so a one-size document solves exactly the network it always did. The rules alone: a network is taken to a size
    /// by <see cref="PinNetwork.AtSize"/>, which adds its laws.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Scaled(IReadOnlyDictionary<string, double> values,
                                                             Func<string, string> rules, DeviceSize size, DeviceSize b)
    {
        if (size.Same(b)) return values;
        var scaled = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (name, v) in values) scaled[name] = v * Factor(rules(name), size, b);
        return scaled;
    }

    /// <summary>Each network variable's rule as the document states it: its <c>Scaling</c>, fixed when it has none.</summary>
    public static Func<string, string> Rules(NetworkSettings network) =>
        name => network.Variables.GetValueOrDefault(name)?.Scaling ?? PeripheryScaling.Fixed;

    // ── The intrinsic data's size cubes ──────────────────────────────────────

    /// <summary>The intrinsic data set's per-point periphery ratio (MC-FAM), present only when a point is at another size than
    /// the base.</summary>
    public const string RatioCube = "Periphery", FingersCube = "Fingers", WidthCube = "UnitWidth";

    /// <summary>Each point's periphery ratio from a set's intrinsic data: 1 for every point of a set at the base.</summary>
    public static double[] Ratios(DataSet intrinsic, int count) =>
        intrinsic.Contains(RatioCube) ? intrinsic[RatioCube].RealValues : [.. Enumerable.Repeat(1.0, count)];

    /// <summary>Each point's size from a set's intrinsic data, or <paramref name="fallback"/> where it carries none.</summary>
    public static DeviceSize[] SizesOf(DataSet intrinsic, int count, DeviceSize? fallback)
    {
        var sizes = new DeviceSize[count];
        if (!intrinsic.Contains(FingersCube))
        {
            Array.Fill(sizes, fallback ?? new DeviceSize(1, 1));
            return sizes;
        }
        double[] n = intrinsic[FingersCube].RealValues, w = intrinsic[WidthCube].RealValues;
        for (int p = 0; p < count; p++) sizes[p] = new DeviceSize((int)n[p], w[p]);
        return sizes;
    }
}
