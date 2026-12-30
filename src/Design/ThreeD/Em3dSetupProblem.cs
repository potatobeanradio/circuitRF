// Framework-free. No Avalonia, no SkiaSharp.
//
// brief-lcp-5 R-lcp5-4 — the one answer to "the 3D problem this setup makes of its layout". A setup naming component ports is
// built through an in-memory 3D view of the layout (C3dHierarchy.ViewForSetup, then C3dProblemAssembly.Assemble with the .cem
// as its setup), so a .cem and a .c3d of one layout build their ports by one construction: landings, verification, connector
// shell bridges and the co-simulation data are the .c3d's. Every other setup is the generator's, unchanged.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Assembly;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Workspace;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.ThreeD;

public static class Em3dSetupProblem
{
    /// <summary>The note a problem built through the view carries first.</summary>
    public const string ThroughViewNote =
        "This setup names component ports, so its problem is built in a 3D view of the layout, made in memory as New 3D View " +
        "from Layout makes one; nothing is written.";

    private const string PlacedCellNotePrefix = "A placed cell contributes geometry only";

    /// <summary>Whether <paramref name="setup"/>'s problem is built through a 3D view of its layout rather than the generator. A list
    /// the setup cannot use (a thermal or electrostatic setup that kept one from before) is not a reason to go through the view:
    /// such a setup is the generator's, as it would be with no list.</summary>
    public static bool ThroughView(EmSetup setup) => setup.ComponentPorts.Count > 0 && EmComponentPorts.Inapplicable(setup) is null;

    /// <summary>
    /// The 3D problem <paramref name="setup"/> makes of <paramref name="source"/>. A setup with no component ports is
    /// <see cref="Em3dGenerator.Generate"/>'s, byte for byte.
    /// </summary>
    /// <param name="portsOptional">For a picture, never for a solve: on the generator, as <see cref="Em3dGenerator.Generate"/>
    /// takes it; through the view, a refusal draws the layout without component ports, the refusal in
    /// <see cref="Em3dGenerationResult.PortRefusal"/>.</param>
    /// <param name="reportOnly">For a picture: a bond wire inside something is a warning (<see cref="C3dProblemAssembly.Assemble"/>).</param>
    /// <param name="workspaceCws">The technology walk's fallback; null walks up from the layout.</param>
    public static Em3dGenerationResult Of(EmSetup setup, EmLayoutSource source, Technology tech, bool portsOptional = false,
                                          string? workspaceCws = null, TechnologyCache? cache = null, bool reportOnly = false)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tech);
        if (!ThroughView(setup))
        {
            var plain = setup;
            if (plain.ComponentPorts.Count > 0) { plain = setup.Clone(); plain.ComponentPorts = []; }
            var made = Em3dGenerator.Generate(plain, source, tech, portsOptional: portsOptional);
            if (made is not { Problem: { } solved, Wires.Count: > 0 }) return made;
            var wires = WireSolidCheck.Run(made.Wires, solved.Solids, solved.Sheets, solved.Materials, []);
            // The same words a .c3d gets. A picture shows the wire with what is wrong with it.
            return !portsOptional && !reportOnly && setup.BondWires != Em3dBondWires.None && WireSolidCheck.Refusal(wires) is { } inside ? made with { Problem = null, Refusal = inside }
                 : wires.Count == 0 ? made : made with { Warnings = [.. made.Warnings, .. wires.Select(w => w.Text)] };
        }
        var built = ThroughThreeDView(setup, source, tech, workspaceCws, cache, portsOptional || reportOnly);
        if (built.Problem is not null || !portsOptional) return built;
        var drawn = setup.Clone();
        drawn.ComponentPorts = [];
        var picture = Em3dGenerator.Generate(drawn, source, tech, portsOptional: true);
        return picture with { PortRefusal = built.Refusal };
    }

    /// <summary>Each port of the view with the net the layout's schematic gives it and, for a component port returning through a pin
    /// of its part, that pin, for the result's header (<see cref="Em3dPortMap.HeaderLines"/>): a drawn port by its label, a component
    /// port by its part and pin. A nested cut instance's part is in its parent's schematic, not this one's, so it says none.</summary>
    private static IReadOnlyList<Em3dPort> WithNets(IReadOnlyList<Em3dPort> ports, EmLayoutSource source, C3dComponentPortBuild? build)
    {
        var nets = EmPortHeader.SchematicNets(source.AbsolutePath);
        var labels = EmPortExtraction.NumberPorts([.. source.View.Shapes]).ToDictionary(x => x.Number, x => x.Label);
        var parts = (build?.Ports ?? []).Where(c => c.Ok && c.Port is not null).GroupBy(c => c.Port!.Number).ToDictionary(x => x.Key, x => x.First());
        return [.. ports.Select(p =>
            parts.TryGetValue(p.Number, out var c)
                ? p with
                {
                    Net = c.Cutout ? (c.Refdes.Contains('/') ? null : nets(c.SchematicId, c.Pin)) : c.Nets.Positive,
                    Reference = c.ReferencePin is { } rp ? $"{c.Refdes}.{rp}" : null,
                }
            : labels.TryGetValue(p.SourceNumber ?? p.Number, out var l) ? p with { Net = l.Net is { Length: > 0 } n ? n : nets(l.SchematicId, null) }
            : p)];
    }

    private static Em3dGenerationResult ThroughThreeDView(EmSetup setup, EmLayoutSource source, Technology tech, string? workspaceCws,
                                                         TechnologyCache? cache, bool reportOnly = false)
    {
        string clay = Path.GetFullPath(source.AbsolutePath);
        workspaceCws ??= WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay));
        cache ??= new TechnologyCache();
        var view = C3dHierarchy.ViewForSetup(setup, source, tech, workspaceCws, cache);
        if (view.Document is not { } document) return new(null, view.Refusal, view.Notes);
        // The layout the caller holds is the one solved — the open editor's, with its unsaved edits — not the file.
        // Its solve region is the view's layout's: only what it encloses is built, a drawn port outside it was refused above, and
        // a part outside it is left out as a Planar .cem leaves it out (designer feedback: the two used to be refused together).
        var elaborator = new C3dElaborator(cache)
        {
            LayoutsInMemory = new Dictionary<string, LayoutView> { [clay] = source.View },
            LayoutRegions = setup.SolveRegion is { } region ? new Dictionary<string, EmSolveRegion> { [clay] = region } : null,
        };
        var g = C3dProblemAssembly.Assemble(setup, document, view.Path, workspaceCws, elaborator, fromCem: true, reportOnly: reportOnly);
        // The elaborator's note that a placed cell brings no ports is about a .c3d's instance; here the setup's drawn ports were
        // carried into the view, so the note would say the opposite.
        return g with
        {
            Problem = g.Problem is { } problem ? problem with { Ports = WithNets(problem.Ports, source, g.ComponentPorts) } : null,
            Notes = [ThroughViewNote, .. view.Notes, .. g.Notes.Where(n => !n.StartsWith(PlacedCellNotePrefix, StringComparison.Ordinal))],
            // brief-icf-6 R-icf6-2 — a drawn port's tall sheet is the generator's to see; the view carried its warning over.
            Warnings = [.. view.Warnings, .. g.Warnings],
        };
    }
}
