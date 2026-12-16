// brief-em3d-73 R-em3d73-6b — `explain x.c3d --analysis [name]`: what a thermal setup would solve, resolved, and nothing
// solved. Every row comes from the code a run reads — the document's resolved scope (C3dResolver), the elaboration
// (C3dElaborator), the technology's interfaces and the one σ(T)/k(T) resolver (ThermalProperties) — so what explain says
// is what brief 74's run will use.

using System.Globalization;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using RfCore.Export;

namespace CircuitRF.Cli;

internal static class ExplainThermal
{
    /// <summary>One row per fact of each thermal setup (or of the one <paramref name="name"/> names). Returns the exit code:
    /// 1 when the name matches no thermal setup, or the document has none.</summary>
    public static int Walk(string path, string? name, IReadOnlyList<(string Name, string Expr)> sets, List<ResolutionStepJson> walks)
    {
        string full = Path.GetFullPath(path);
        C3dDocument doc;
        try { doc = C3dPersistence.LoadFromFile(full); }
        catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.ExplainUnreadable(path, ex.Message)); }

        var thermal = C3dSetups.Read(doc).Where(s => s.Setup is { IsThermal: true }).ToList();
        if (thermal.Count == 0)
            return JsonRun.Fail(CliDiagnostics.ExplainNoRunnableAnalysis("This 3D view embeds no thermal setup (Problem3D: Thermal)."));
        if (name is not null)
        {
            thermal = [.. thermal.Where(s => s.Name == name)];
            if (thermal.Count == 0)
                return JsonRun.Fail(CliDiagnostics.ExplainNoRunnableAnalysis(
                    $"This 3D view has no thermal setup named '{name}'; it has {string.Join(", ", C3dSetups.Read(doc).Where(s => s.Setup is { IsThermal: true }).Select(s => $"'{s.Name}'"))}."));
        }

        var e = C3dElaborator.ElaborateOnce(doc, full, null);
        foreach (var embedded in thermal)
            Setup(doc, full, embedded.Name, embedded.Setup!, e, sets, walks);
        return 0;
    }

    private static CircuitRF.Design.Thermal.ThermalSizeEstimate Estimate(CircuitRF.Design.Em3d.GmshThermalInput input, CemThermal t)
        => CircuitRF.Design.Thermal.ThermalSizeEstimate.Of(input, new CircuitRF.Thermal.ThermalSolveOptions
        {
            Solver = t.Mesh?.Solver switch
            {
                ThermalMeshSolver.Direct => CircuitRF.Thermal.ThermalSolverKind.Direct,
                ThermalMeshSolver.Iterative => CircuitRF.Thermal.ThermalSolverKind.Iterative,
                _ => CircuitRF.Thermal.ThermalSolverKind.Auto,
            },
        });

    /// <summary>A thermal setup's row of <c>em3d.size</c>: what its own solver takes, where Palace's and openEMS's would be an EM solve's
    /// of the same geometry. A host's queue is told this figure.</summary>
    internal static Em3dSizeJson Size(Em3dSetupSource src)
    {
        Em3dSizeJson None(string why) => new(Backend, "unavailable", null, null, null, null, why);
        C3dDocument doc;
        try { doc = C3dPersistence.LoadFromFile(src.Path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException) { return None(ex.Message); }
        var t = src.Setup.Thermal ?? new CemThermal();
        var e = src.Elaboration ?? C3dElaborator.ElaborateOnce(doc, src.Path, null);
        if (!e.Ok) return None(string.Join(" ", e.Refusals));
        if (CircuitRF.Design.Thermal.ThermalLowerings.Build(doc, e, t, 1, out string? why) is not { } low) return None(why ?? "the run refuses it.");
        var size = Estimate(low.Input, t);
        return new(Backend, "estimate", size.Elements, size.Unknowns, null, size.MemoryBytes,
            $"about {size.Elements:N0} tetrahedra and {size.Unknowns:N0} unknowns, about {CircuitRF.Design.Em3d.MachineMemory.Format(size.MemoryBytes)} for the solve");
    }

    internal const string Backend = "thermal";

    private static void Setup(C3dDocument doc, string full, string name, EmSetup setup, C3dElaboration e,
                              IReadOnlyList<(string Name, string Expr)> sets, List<ResolutionStepJson> walks)
    {
        var t = setup.Thermal ?? new CemThermal();
        string at = $"thermal setup '{name}'";
        var sweep = t.Sweep ?? [];

        // The first sweep point: what "resolved at the first sweep point" means. Its Start is evaluated as the run evaluates it
        // (a trailing unit lifted, "100 mW" is 0.1) and bound as that number. --set is NOT applied to the document: `em` hands
        // it to the linked circuit's globals only, and an explain that applied it here would describe a run `em` never makes.
        var baseRes = C3dResolver.Resolve(doc, C3dCell.Of(full), null, []);
        // brief-em3d-143 — an axis of segments starts at its lowest value, as the run expands it
        var axisValues = sweep.Select(s => C3dThermal.SweepAxis(s, baseRes, C3dThermal.SweepUnitFamily(doc, baseRes, s.Var), [])).ToList();
        var first = sweep.Select((s, i) => (s.Var, axisValues[i] is [var v, ..]
            ? v.ToString("R", CultureInfo.InvariantCulture) : C3dThermal.Evaluate(baseRes, s.Start ?? "", out _) is { } v0
            ? v0.ToString("R", CultureInfo.InvariantCulture) : s.Start ?? "")).ToList();
        var res = first.Count == 0 ? baseRes : C3dResolver.Resolve(doc, C3dCell.Of(full), null, first);
        if (sets.Count > 0)
            walks.Add(new ResolutionStepJson($"thermal setup '{name}': --set", full,
                (t.Currents ?? []).Any(c => c.FromCircuit is not null)
                    ? $"{string.Join(", ", sets.Select(x => x.Name))} set globals of the circuit the currents come from, not the 3D view's variables"
                    : $"{string.Join(", ", sets.Select(x => x.Name))} not applied: this setup takes no currents from a circuit",
                "as `em` applies it to a thermal setup"));

        walks.Add(new ResolutionStepJson(at, full,
            $"{doc.HeatSources.Count} heat source(s), {(t.Boundaries ?? []).Count} boundary(ies), {doc.Probes.Count} probe(s), " +
            $"{sweep.Count} sweep axis(es), {(t.Measures ?? []).Count} measure(s); solved by circuitRF's thermal solver",
            "an embedded setup with Problem3D: Thermal; its places are the document's, its values the setup's"));

        // ── brief-em3d-79 R-em3d79-1 — a circuit link, resolved as far as it goes with nothing run: the file, the chain, the
        //    instance and port ↔ pin ↔ net. `em` resolves it exactly so (ThermalCircuitLink.Describe / Run share the rules). ──
        if ((t.Currents ?? []).FirstOrDefault(c => c.FromCircuit is not null)?.FromCircuit is { } link)
        {
            string root = ResultsRoot.For(full, DocumentKinds.AncestorCws(full));
            var s = CircuitRF.Design.Thermal.ThermalCircuitLink.Describe(link, doc, full, root);
            string answer = s.Problem is { } why ? $"does not resolve: {why}"
                : $"runs '{s.Analysis}' and takes instance '{s.Instance}': " +
                  string.Join(", ", s.Mapping.Select(m => $"port {m.Port} ({m.PortName}) ↔ pin {m.Port} ↔ net '{m.Net}'"));
            walks.Add(new ResolutionStepJson($"{at}: currents from a circuit", s.SchematicPath, answer,
                "the schematic relative to the .c3d's folder; the HB chain as `hb` selects it (an inner analysis runs its sweep); the " +
                "instance whose SnP file is one of this view's EM result paths; port p is pin p"));
        }

        // ── brief-em3d-74 R-em3d74-6 — the size: from the lowering a run would write, before any mesher runs ──
        if (e.Ok)
        {
            var low = CircuitRF.Design.Thermal.ThermalLowerings.Build(doc, e, t, 1, out string? lowWhy);
            if (low is null)
                walks.Add(new ResolutionStepJson($"{at}: size", null, $"not estimated: {lowWhy}", "the run refuses the same"));
            else
            {
                var size = Estimate(low.Input, t);
                walks.Add(new ResolutionStepJson($"{at}: size", null,
                    $"about {size.Elements.ToString("N0", CultureInfo.InvariantCulture)} tetrahedra of order {low.Input.Sizing.Order}, " +
                    $"{size.Unknowns.ToString("N0", CultureInfo.InvariantCulture)} unknowns; the " +
                    $"{(size.Solver == CircuitRF.Thermal.ThermalSolverKind.Direct ? "direct (Cholesky)" : "iterative (PCG + AMG)")} solver; " +
                    $"about {size.MemoryBytes / 1048576.0:F0} MB for the solve" + (size.MemoryWarning() is { } tooBig ? ". " + tooBig : ""),
                    "an estimate from the sizing rules (each solid at its own element size, each heat source's graded shell, each " +
                    "mesh region's box); the direct solver below 5,000 unknowns (brief 72's crossover), unless the setup's " +
                    "Mesh.Solver says otherwise"));

                // ── brief-em3d-76 — effective blocks, symmetry, a submodel: what the lowering decided ──
                foreach (var block in low.Effective.Values)
                    walks.Add(new ResolutionStepJson($"{at}: effective block {block.Name}", null, block.Note(),
                        "an APPROXIMATION: per layer, k_z = f_Cu·k_Cu + f_d·k_d and k_xy by Rayleigh's formula for parallel cylinders; " +
                        "k_z in series over the layers, k_xy in parallel. Disabled, the geometry is solved as drawn"));
                foreach (var b in doc.EffectiveBlocks.Where(b => !b.Enabled))
                    walks.Add(new ResolutionStepJson($"{at}: effective block {b.Name}", null, "disabled: the geometry under it is solved as drawn",
                        "a block is never on by default"));
                if (doc.SymmetryPlanes.Count > 0)
                    walks.Add(new ResolutionStepJson($"{at}: symmetry", null,
                        $"{string.Join(", ", doc.SymmetryPlanes.Select(p => $"{p.Axis} = {G(p.At / (double)doc.DbuPerMicron)} µm"))}; " +
                        $"SymmetryFactor = {low.SymmetryFactor}",
                        "the faces on a mirror plane are insulated; sources carry the modelled part's power; a measure multiplies by " +
                        "SymmetryFactor itself — nothing is multiplied silently"));
                if (t.Submodel is { } sm)
                    walks.Add(new ResolutionStepJson($"{at}: submodel", null,
                        $"the region '{sm.Region}' cut from the model, its cut faces fixed to setup '{sm.From}''s solution; " +
                        $"{low.Regions.Count} solid(s) inside, {low.SourcesOutside.Count} heat source(s) outside",
                        "the From result is reused when its inputs (the document and every file it was solved from) are unchanged, else solved first; the run compares the heat " +
                        "crossing the cut faces with the whole model's"));
            }
        }

        // ── the sweep: base SI, with the variable's unit and scale (CLAUDE.md: a mark read without its scale ran at 2 Hz) ──
        for (int i = 0; i < sweep.Count; i++)
        {
            var s = sweep[i];
            // the unit is the VAR's own, read before the sweep binds it (a bound value carries none)
            string unit = baseRes.Names.TryGetValue(s.Var, out var n) ? n.Unit ?? "(none)" : "(not a variable)";
            double scale = n?.Unit is { } u ? CircuitRF.Core.Expressions.Units.Scale(u) ?? 1 : 1;
            if (s.Plan is null)
            {
                walks.Add(new ResolutionStepJson($"{at}: sweep {s.Var}", null,
                    $"{Eval(baseRes, s.Start ?? "")} to {Eval(baseRes, s.Stop ?? "")} in {s.Points ?? 1} point(s), base SI; unit {unit}, scale {G(scale)}",
                    "linear from Start to Stop; two axes make a product"));
                continue;
            }
            // brief-em3d-143 — a plan: each segment as written, then what they expand to together
            string segments = string.Join("; ", s.Plan.Select((g, k) => $"{k + 1}: " + Segment(g)));
            string values = axisValues[i] is { Length: > 0 } a
                ? $"{a.Length} value(s) from {G(a[0])} to {G(a[^1])}, base SI"
                : "does not expand (check says why)";
            walks.Add(new ResolutionStepJson($"{at}: sweep {s.Var}", null,
                $"{values}; unit {unit}, scale {G(scale)}; segments {segments}",
                "the segments' values unioned, rising, without repeats; two axes make a product"));
        }

        // ── sources, with the power each resolves to at the first sweep point ──
        foreach (var h in doc.HeatSources)
        {
            var over = (t.Sources ?? []).FirstOrDefault(s => s.Name == h.Name);
            string? text = over?.Power ?? h.Power;
            string unit = h.Density switch { C3dHeatDensity.PerArea => "W/m²", C3dHeatDensity.PerVolume => "W/m³", _ => "W" };
            string where = h.Solid is { } solid ? $"through the solid '{solid}'" : $"on a {h.Sheet?.Plane} sheet";
            walks.Add(new ResolutionStepJson($"{at}: source {h.Name}", null,
                text is null ? $"{where}; no power (check refuses this)" : $"{where}; {text} = {Eval(res, text, ThermalQuantity.Power)} {unit}",
                over is not null ? "the setup's Sources override" : "the heat source's own default Power"));
        }

        // ── boundaries ──
        foreach (var b in t.Boundaries ?? [])
            walks.Add(new ResolutionStepJson($"{at}: boundary {b.Face}", null,
                b.Kind == ThermalBoundaryKind.FixedT
                    ? $"FixedT at {Eval(res, b.TempC ?? "", ThermalQuantity.Temperature)} °C"
                    : $"Convection, h = {Eval(res, b.H ?? "", ThermalQuantity.Plain)} W/(m²·K) to {Eval(res, b.AmbientC ?? "", ThermalQuantity.Temperature)} °C",
                b.Face == C3dThermal.ExposedFaces ? "every face touching no other solid and not otherwise conditioned" : "a named face; every other face is insulated"));

        // ── interfaces in force: every touching pair of solids with a material-pair value or a contact override ──
        if (e.Ok)
        {
            var solids = e.Solids.Where(s => !CircuitRF.Design.Thermal.ThermalMaterials.NotMeshed(s.Role, s.Material)).Take(400).ToList();
            var tech = e.Technology;
            for (int i = 0; i < solids.Count; i++)
                for (int j = i + 1; j < solids.Count; j++)
                {
                    var a = solids[i];
                    var b = solids[j];
                    if (!Touch(Em3dProblem.Bounds(a.Primitive), Em3dProblem.Bounds(b.Primitive))) continue;
                    var over = doc.ContactResistances.FirstOrDefault(c => c.Between.Count == 2 &&
                        (c.Between[0] == a.Name && c.Between[1] == b.Name || c.Between[0] == b.Name && c.Between[1] == a.Name));
                    string ma = a.Material.Split('@')[0], mb = b.Material.Split('@')[0];
                    var pair = tech?.FindThermalInterface(ma, mb);
                    if (over is null && pair is null) continue;
                    walks.Add(new ResolutionStepJson($"{at}: interface '{a.Name}' | '{b.Name}'", null,
                        over is not null ? $"{G(over.ResistanceM2KW)} m²·°C/W, the document's ContactResistances override"
                                         : $"{G(pair!.ResistanceM2KW)} m²·°C/W, the pair '{pair.MaterialA}' / '{pair.MaterialB}'",
                        "applied: the contact's nodes are duplicated and the two sides joined through R″ (a contact override wins over " +
                        "the technology's material pair, for that contact only). Listed where the bounding boxes touch; the run " +
                        "reports the area the mesh actually shares"));
                }

            // ── each meshed material's k at 25 °C, through the run's own lookup (each solid's own technology, and the look-through
            //    to a library record that states k) ──
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var solid in solids)
            {
                if (!seen.Add(solid.Material)) continue;
                string material = solid.Material.Split('@')[0];
                var rec = CircuitRF.Design.Thermal.ThermalMaterials.For(e, solid.Name, solid.Material);
                var tm = rec?.Material;
                var k = tm is null ? null : ThermalProperties.ThermalKAt(tm, 25);
                walks.Add(new ResolutionStepJson($"{at}: material {material}", e.TechnologyPath,
                    k is { } kv ? $"k(25 °C) = {G(kv.Value)} W/(m·K)" + (tm!.ThermalKVsTemp is { Count: > 0 } ? " from its ThermalKVsTemp table" : " (ThermalK, constant)") +
                                  (tm.ThermalKTensor is { Length: 3 } kt ? $"; the volume solve reads its ThermalKTensor {G(kt[0])} / {G(kt[1])} / {G(kt[2])} along x / y / z" : "") +
                                  (rec!.LookThroughNote is { } note ? $" — {note}" : "")
                                : "states no thermal conductivity (check refuses this)",
                    "the table wins over the constant when both are stated"));
            }
        }

        // ── probes and measures ──
        foreach (var p in doc.Probes)
            walks.Add(new ResolutionStepJson($"{at}: probe {p.Name}", null,
                $"{string.Join("/", p.Kinds())}{(p.Stat is { } st ? $", {st}" : "")}{(p.LimitC is { } lim ? $", limit {G(lim)} °C" : "")}",
                "read after the solve; a measure calls Tmax, Tmin, Tavg or T on it"));
        foreach (string m in t.Measures ?? [])
            walks.Add(new ResolutionStepJson($"{at}: measure", null, m, "evaluated after the solve, at every sweep point"));
    }

    /// <summary>brief-em3d-143 — one plan segment as written: <c>Single 0.5 W</c>, <c>Points Linear 1 W to 2 W ×3</c>,
    /// <c>Step Log 0.1 to 10 by 10</c>.</summary>
    private static string Segment(CemSweepSegment g) => g.Mode switch
    {
        SweepSegmentMode.Single => $"Single {g.Start}",
        SweepSegmentMode.Points => $"Points {g.Kind} {g.Start} to {g.Stop} ×{g.Points?.ToString(CultureInfo.InvariantCulture) ?? "?"}",
        _                       => $"Step {g.Kind} {g.Start} to {g.Stop} by {g.Step}",
    };

    private static string Eval(C3dResolution res, string text, ThermalQuantity quantity = ThermalQuantity.Any)
    {
        return C3dThermal.Evaluate(res, text, out string? error, quantity) is { } v ? G(v) : $"'{text}' (does not resolve: {error})";
    }

    private static string G(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

    private static bool Touch((double X0, double Y0, double Z0, double X1, double Y1, double Z1) a,
                              (double X0, double Y0, double Z0, double X1, double Y1, double Z1) b)
    {
        const double tol = 1e-12;
        return a.X0 <= b.X1 + tol && b.X0 <= a.X1 + tol && a.Y0 <= b.Y1 + tol && b.Y0 <= a.Y1 + tol && a.Z0 <= b.Z1 + tol && b.Z0 <= a.Z1 + tol;
    }
}
