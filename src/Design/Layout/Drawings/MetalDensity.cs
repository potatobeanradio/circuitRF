// How much of a board each of its metals covers: over the whole board, and in the window its technology's density rule is stated for. The numbers are the
// design-rule check's own, so what a drawing says and what Check Design Rules reports are one measurement.
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Em;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Drawings;

/// <summary>One level of the stackup. Ratios are 0 to 1; the limits are null where the technology has no density rule for it.</summary>
/// <param name="Copper">Its copper, mm on the board's axes.</param>
/// <param name="Out">The windows outside the limits, mm.</param>
public sealed record MetalLevel(string Name, bool Via, double Whole, double Least, double Most, double? Min, double? Max, double WindowMm, IReadOnlyList<(double X, double Y)[]> Copper, IReadOnlyList<(MmBox Box, bool High)> Out);

public static class MetalDensity
{
    /// <summary>The window a level without a density rule is measured in, mm.</summary>
    public const double Window = 2;

    /// <summary>Every metal of <paramref name="view"/> from the top down, then its vias; <paramref name="outline"/> is what the whole is measured against.</summary>
    public static IReadOnlyList<MetalLevel> Of(LayoutView view, string clayPath, Technology tech, BoardPlan plan)
    {
        double mm = 1.0 / (1000.0 * view.DbuPerMicron);
        var flat = EmGeometry.Flatten(view, clayPath, tech).Shapes.Where(s => s is not (LabelShape or BitmapShape)).ToList();
        var (_, regions) = DrcLayerGeometry.Build(flat, tech, _ => long.MaxValue, []);
        // the plan counts from its own lower left corner
        var origin = plan.Origin;
        (double X, double Y) At(Point64 p) => (p.X * mm - origin.X, p.Y * mm - origin.Y);
        double board = plan.Outline.W * plan.Outline.H;
        var levels = new List<MetalLevel>();
        foreach (var layer in tech.Stackup?.Layers.Where(l => l.Kind is StackupKind.Conductor or StackupKind.Via).OrderBy(l => l.Kind == StackupKind.Via) ?? Enumerable.Empty<StackupLayer>())
        {
            var region = new Paths64();
            foreach (var key in layer.DrawingLayers) if (regions.TryGetValue(key, out var on)) region.AddRange(on);
            if (region.Count == 0) continue;
            region = Clipper.Union(region, FillRule.NonZero);
            var rule = tech.DrcRules.FirstOrDefault(r => r.Kind == DrcRuleKind.Density && r.RegionA is null && layer.DrawingLayers.Contains(r.Layer));
            long window = rule?.WindowDbu is > 0 and { } w ? w : (long)(Window / mm);
            var seen = DrcEngine.DensityWindows(region, window).ToList();
            MmBox Box(Paths64 q) => q.SelectMany(p => p).Select(At).Aggregate(MmBox.Empty, (b, p) => b.With(p.X, p.Y));
            levels.Add(new MetalLevel(layer.Name, layer.Kind == StackupKind.Via, region.Sum(Clipper.Area) * mm * mm / board, seen.Count == 0 ? double.NaN : seen.Min(q => q.Ratio), seen.Count == 0 ? double.NaN : seen.Max(q => q.Ratio),
                rule?.MinRatio, rule?.MaxRatio, window * mm, [.. region.Select(p => p.Select(At).ToArray())],
                [.. seen.Where(q => rule?.MinRatio is { } lo && q.Ratio < lo || rule?.MaxRatio is { } hi && q.Ratio > hi).Select(q => (Box(q.Box), rule?.MaxRatio is { } most && q.Ratio > most))]));
        }
        return levels;
    }
}
