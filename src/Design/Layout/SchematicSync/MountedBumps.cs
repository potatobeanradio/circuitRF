// The bumps under each part a layout mounts, as a BUMPS carries them (docs/design/flip-chip.md §6.3), and whether a BUMPS still has them.
//
// The list is in the part's own frame, so moving or turning the part changes nothing in it. A net is named for the part's pin, whichever side
// the bump is drawn on.

using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Schematic;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.SchematicSync;

/// <summary>The bumps under one part.</summary>
/// <param name="HeightM">Where they are not as high as their type says: a gap set by hand, or a ball that settled on other pads.</param>
/// <param name="FillEr">Of the material in the gap, when it has one.</param>
public sealed record MountedBumps(string Part, BumpMap Map, TechBump Type, double? HeightM, double? FillEr)
{
    /// <summary>Every part of a layout that stands on bumps. An array of one part is left out: its elements are parts of their own, with one name.</summary>
    public static IReadOnlyList<MountedBumps> Of(LayoutView view, string clayPath, Technology? tech)
    {
        var made = new List<MountedBumps>();
        if (view.Instances.Count == 0) return made;
        foreach (var part in PackageBonds.WithParts(view, clayPath, tech).Parts.Parts)
        {
            var joints = part.Joints.Where(j => j.Touches).ToList();
            if (joints.Count == 0 || part.Path.Contains('/') || part.Placement.Rows > 1 || part.Placement.Cols > 1) continue;
            if (PinsOf(part) is not var (pins, pinAt)) continue;
            var type = joints.GroupBy(j => j.Bump.Type.Name).MaxBy(g => g.Count())!.First().Bump.Type;
            double usual = Bumps.Nm(type.DiameterDbu) * 1e-9, high = joints.Average(j => (j.ToNm - j.FromNm) * 1e-9), stated = BumpInjection.HeightNm(type) * 1e-9;
            var bumps = joints.Select(j =>
            {
                var (x, y) = LayoutInstanceTransform.InverseTransformPoint(j.At.X, j.At.Y, part.Placement, 0, 0);
                double um = 1.0 / view.DbuPerMicron, across = j.Bump.AcrossM(j.OfPart ? part.DbuPerMicron : view.DbuPerMicron) * Math.Abs(j.OfPart ? part.Placement.Mag : 1);
                // The part's own pin, through its copper; a bump on none still takes its place in the list.
                string net = (j.OfPart ? pinAt(Bumps.OnPad(j.Bump), j.Bump.Type.On) ?? j.Bump.Net : pinAt(Met(j), j.On?.Name)) ?? "";
                return (Net: net, X: Round(x * um), Y: Round(y * um), Across: Math.Abs(across - usual) < 0.01 * usual ? (double?)null : Math.Round(across * 1e6, 1));
            }).ToList();

            // Where a bump drawn on the board meets the part's own metal: its middle can be past that metal's edge.
            (long X, long Y) Met(BumpJoint j)
            {
                var c = j.Contacts is [var first, ..] ? first : j.At;
                var (x, y) = LayoutInstanceTransform.InverseTransformPoint(c.X, c.Y, part.Placement, 0, 0);
                return ((long)Math.Round(x), (long)Math.Round(y));
            }

            var order = pins.Select(BumpMap.Clean).Distinct().ToList();
            int unnamed = 0;
            var listed = bumps.Select(b => new MappedBump(b.Net.Length > 0 ? BumpMap.Clean(b.Net) : $"open{++unnamed}", b.X * 1e-6, b.Y * 1e-6, b.Across * 1e-6))
                              .OrderBy(b => order.IndexOf(b.Net) is >= 0 and var k ? k : int.MaxValue).ThenBy(b => b.Net, StringComparer.Ordinal).ThenBy(b => b.Y).ThenBy(b => b.X);
            var fill = part.Placement.GapFill is { Length: > 0 } name ? MaterialLibraries.Find(name, tech, part.Tech) : null;
            made.Add(new MountedBumps(part.Path, new BumpMap([.. listed]), type, Math.Abs(high - stated) < 0.01 * stated ? null : Math.Round(high * 1e6, 1) * 1e-6, fill?.Epsr));
        }
        return made;

        static double Round(double um) => Math.Round(um, 1) + 0.0;   // no -0
    }

    private static (IReadOnlyList<string> Names, Func<(long X, long Y), string?, string?> At)? PinsOf(InsidePart part)
        => CellLayoutResolver.Resolve(part.Placement, part.BaseDir, part.Tech) is { SourceView: { } cell }
            ? ([.. CellPins.Resolve(cell, part.Tech).Select(p => p.Name)], Bumps.PinsAt(cell, part.Clay, part.Tech)) : null;

    /// <summary>The bumps a BUMPS stands for: those of the part it names, or of the only part there is.</summary>
    public static MountedBumps? For(EditableComponent bumps, IReadOnlyList<MountedBumps> mounted)
        => Text(bumps, BumpInjection.PartParam) is { Length: > 0 } part ? mounted.FirstOrDefault(m => m.Part == part) : mounted.Count == 1 ? mounted[0] : null;

    /// <summary>The rows of <paramref name="bumps"/> that are not as the layout has them, each with what it should say.</summary>
    public IEnumerable<(EditableParameter Row, string Expression, string Unit)> Differences(EditableComponent bumps)
    {
        foreach (var (name, want) in new (string, string)[] { (BumpInjection.PartParam, Part), (BumpsModel.MapParameter, Map.ToString()), (BumpInjection.TypeParam, Type.Name) })
            if (Row(bumps, name) is { } row && row.Expression.Trim().Trim('"') != want) yield return (row, want, row.Unit);
        // An expression in Height or Er is the user's, and so is an Er with no fill in the layout to say otherwise.
        if (Row(bumps, BumpInjection.HeightParam) is { } height && Plain(height) is var says && says is not double.NaN
            && (HeightM is null ? says is not null : says is null || Math.Abs(says.Value - HeightM.Value) > 1e-9))
            yield return (height, HeightM is { } m ? (m * 1e6).ToString("0.###", CultureInfo.InvariantCulture) : "", "µm");
        if (FillEr is { } er && Row(bumps, "Er") is { } fill && Plain(fill) is var had && had is not double.NaN && Math.Abs((had ?? 1) - er) > 1e-6)
            yield return (fill, er.ToString("0.####", CultureInfo.InvariantCulture), "");
    }

    // A row's number in SI; null when it is empty, NaN when it is an expression.
    private static double? Plain(EditableParameter row)
    {
        string text = row.Expression.Trim();
        if (text.Length == 0) return null;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return double.NaN;
        return v * CircuitRF.Core.Expressions.Units.SuffixScale(CircuitRF.Core.Expressions.UnitNormalizer.ToEngineUnit(row.Unit));
    }

    private static EditableParameter? Row(EditableComponent c, string name) => c.Parameters.FirstOrDefault(p => p.Name == name);
    private static string Text(EditableComponent c, string name) => Row(c, name)?.Expression.Trim().Trim('"') ?? "";

    /// <summary>What a run says when a BUMPS no longer has the bumps of the saved layout beside its schematic, or null.</summary>
    public static string? Unsynced(EditableComponent bumps, string? schematicDirectory)
    {
        if (Text(bumps, BumpInjection.WarnParam).Equals("false", StringComparison.OrdinalIgnoreCase) || Text(bumps, BumpInjection.PartParam).Length == 0
            || schematicDirectory is null || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(schematicDirectory)) is not { Length: > 0 } cell
            || CellFolder.ResolvePrimary(cell, ViewType.Layout).ResolvedName is not { } name) return null;
        string clay = Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Layout), name);
        LayoutView view;
        try { view = LayoutPersistence.LoadFromFile(clay); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }   // check's to report
        var tech = TechnologyResolver.ResolveForDocument(view.TechRef, clay, Workspace.WorkspaceRootFinder.FindAncestorCws(cell), new TechnologyCache()).Resolution.Tech;
        if (For(bumps, Of(view, clay, tech)) is not { } mounted)
            return $"{bumps.InstanceName}: {Text(bumps, BumpInjection.PartParam)} stands on no bumps in the layout.";
        return mounted.Differences(bumps).Select(d => d.Row.Name).ToList() is { Count: > 0 } rows
            ? $"{bumps.InstanceName}: the layout's bumps under {mounted.Part} are not these ({string.Join(", ", rows)}). Run Update Schematic from Layout." : null;
    }
}
