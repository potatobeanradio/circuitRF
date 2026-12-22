using System.Globalization;
using CircuitRF.Engine.Mom;
using CircuitRF.Design.Em3d;
using RfCore.Export;
using RemoteSession = CircuitRF.Design.Remote.SshSession;

namespace CircuitRF.Cli;

/// <summary>
/// EMB-5 R-emb5-2 — <c>circuitrf em --dry-run</c>: what a run of this setup would cost, before committing to it.
///
/// <para><b>It computes nothing of its own.</b> It is <c>check</c> and <c>explain</c> of the same file in one
/// invocation, so every refusal <c>check</c> raises is here (a planar setup's extract and mesh, its memory check, its
/// near-field estimate; a 3D setup's port and solver refusals) and every number is the one those two report (a planar
/// setup's mesh figures from <c>check</c>; a 3D setup's size rows from <c>explain</c>, Palace's estimate after EMB-4's
/// correction, with its confidence sentence when imported outlines make it low). The one line it adds,
/// <c>em.dry-run.estimate</c>, restates those numbers so a caller reading one diagnostic has them without walking two
/// result sections. Nothing is solved and nothing is written: a planar dry run meshes as <c>check</c> does (a run meshes
/// first too); a 3D one lowers its geometry and starts no mesher.</para>
/// </summary>
internal static class EmDryRun
{
    /// <param name="componentPorts">brief-lcp-2 — <c>em --component-ports</c>'s list: the ports a run would build in place of the
    /// setup's own, walked by <c>explain --component-ports</c> (built and verified, nothing meshed for them, nothing written).
    /// <c>check</c>'s half reads a <c>.cem</c> with the same list, so the estimate is of the problem the run would solve.</param>
    public static int Run(string input, string? setupName, string? device, string? memoryLimit, int? maxCores = null,
                          string? componentPorts = null, string? portAt = null,
                          IReadOnlyList<(string Key, string Value)>? mesh = null, CircuitRF.Design.Remote.RemoteHost? host = null)
    {
        // The estimate is the run's: check meshes the problem with the list the run would build, not the file's own.
        List<CircuitRF.Design.Layout.Em.EmComponentPort>? entries = null;
        if (componentPorts is not null && (entries = ComponentPortSpellings.Parse(componentPorts, portAt, out string? why)) is null)
            return JsonRun.Fail(CliDiagnostics.EmComponentPorts(why!));
        // PCM-6 — `--mesh` is refused here as the run would refuse it, before check and explain read the setup with it.
        if (mesh is { Count: > 0 })
        {
            if (DocumentKinds.Classify(input) != DocumentKind.EmSetup)
                return JsonRun.Fail(CliDiagnostics.EmMeshOverride("--mesh sets a .cem's planar mesh, and this is not a .cem."));
            CircuitRF.Design.Layout.Em.EmSetup trial;
            try { trial = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(input); }
            catch (Exception ex) { return JsonRun.Fail(CliDiagnostics.EmMeshOverride(ex.Message)); }
            if (trial.Is3D || trial.IsThermal)
                return JsonRun.Fail(CliDiagnostics.EmMeshOverride(
                    $"--mesh sets a planar setup's mesh, and '{trial.Name}' is a {(trial.IsThermal ? "thermal" : "3D")} setup."));
            if (CircuitRF.Design.Layout.Em.EmSetupPersistence.ApplyPlanarMeshOverrides(trial, mesh) is { } meshWhy)
                return JsonRun.Fail(CliDiagnostics.EmMeshOverride(meshWhy));
            string said = string.Join(", ", mesh.Select(m => $"{m.Key}={m.Value}"));
            Console.Error.WriteLine($"[circuitRF] mesh for this run only (the .cem is not saved): {said}");
            JsonRun.Note(CliDiagnostics.EmMeshOverridden(said));
        }
        Check.PlanarMeshOverride.Value = mesh is { Count: > 0 } ? mesh : null;
        try { return Estimate(input, setupName, device, memoryLimit, maxCores, componentPorts, portAt, entries, host); }
        finally { Check.PlanarMeshOverride.Value = null; }
    }

    private static int Estimate(string input, string? setupName, string? device, string? memoryLimit, int? maxCores,
                                string? componentPorts, string? portAt,
                                List<CircuitRF.Design.Layout.Em.EmComponentPort>? entries, CircuitRF.Design.Remote.RemoteHost? host)
    {
        // brief-em3d-145 R-em3d145-25 — a solve that goes to another computer is judged on that one: reached first, then its solvers
        // for every setup in the file, its memory and its queue.
        var solves = host is null ? [] : Em3dHostSolvers.AllSetupsIn(input);
        RemoteSession? on = null;
        if (host is not null && solves.Count > 0)
        {
            on = new RemoteSession(host);
            var status = on.Status(out var failure, RunHost.Cancellation);
            if ((failure?.Sentence ?? status?.Unusable) is { } bad) return JsonRun.Fail(CliDiagnostics.RemoteFailed(bad));
        }

        Check.ComponentPortsOverride.Value = entries;
        int checkExit;
        try { checkExit = Check.Run([input]); }
        finally { Check.ComponentPortsOverride.Value = null; }
        RunHost.Control?.ThrowIfCancellationRequested();

        var explainArgs = new List<string> { input };
        if (setupName is not null) { explainArgs.Add("--setup"); explainArgs.Add(setupName); }
        if (device is not null) { explainArgs.Add("--device"); explainArgs.Add(device); }
        if (memoryLimit is not null) { explainArgs.Add("--memory-limit"); explainArgs.Add(memoryLimit); }
        if (maxCores is { } cores) { explainArgs.Add("--cores"); explainArgs.Add(cores.ToString(CultureInfo.InvariantCulture)); }
        if (componentPorts is not null) { explainArgs.Add("--component-ports"); explainArgs.Add(componentPorts); }
        if (portAt is not null) { explainArgs.Add("--port-at"); explainArgs.Add(portAt); }
        int explainExit;
        ExplainEm3d.SolvingOn.Value = on;
        try { explainExit = Explain.Run([.. explainArgs]); }
        finally { ExplainEm3d.SolvingOn.Value = null; }

        if (Line(JsonRun.Check, JsonRun.Explain, limits: on is null) is { } line)
        {
            Console.WriteLine("Estimate:  " + line);
            JsonRun.Note(CliDiagnostics.EmDryRunEstimate(line));
        }
        if (on is not null) return OnHost(on, solves, device, checkExit != 0 || explainExit != 0 ? 1 : 0);
        if (CircuitRF.Design.Em3d.ActiveSolves.RunningWarning(CircuitRF.Design.Em3d.MachineMemory.PhysicalBytes) is { } busy)
        {
            Console.Error.WriteLine("warning: " + busy);
            JsonRun.Note(CliDiagnostics.EmSolvesRunning(busy));
        }
        return checkExit != 0 || explainExit != 0 ? 1 : 0;
    }

    private static int OnHost(RemoteSession session, IReadOnlyList<CircuitRF.Design.Layout.Em.EmSetup> solves, string? device, int exit)
    {
        var host = session.Host;
        foreach (string gap in solves.Where(s => !s.Is3D || s.IsThermal).GroupBy(s => s.IsThermal).Select(g => HostEmRun.Missing(g.First(), session) is { } why
                     ? new Em3dSetupGap(new(SolverTool.Gmsh, "", null, [], [], why), [.. g.Select(s => s.Name)]).Sentence(host.Display) : null).OfType<string>())
            exit = JsonRun.Fail(CliDiagnostics.RemoteFailed(gap));
        foreach (var gap in Em3dHostSolvers.Missing(solves.Where(s => s is { Is3D: true, IsThermal: false }), session, EmergeDevices.Parse(device ?? "") == EmergeDevice.Gpu ? PalaceDevice.Gpu : PalaceDevice.Cpu))
            exit = JsonRun.Fail(CliDiagnostics.RemoteFailed(gap.Sentence(host.Display)));
        var status = session.Status(out var failure, RunHost.Cancellation);
        if (failure is not null || status is null) return JsonRun.Fail(CliDiagnostics.RemoteFailed(failure?.Sentence ?? ""));
        var em3d = JsonRun.Explain?.Em3d;
        long memory = em3d?.Size.Where(r => em3d.Solver.Contains(r.Backend, StringComparison.OrdinalIgnoreCase)).Max(r => r.MemoryBytes) ?? 0;
        if (memory == 0) memory = JsonRun.Check?.Documents.FirstOrDefault(d => d.Em is not null)?.Em?.MemoryBytes ?? 0;
        var says = new List<string> { $"On {host.Display}: {CircuitRF.Design.Remote.HostReport.Machine(status)}", CircuitRF.Design.Remote.HostReport.Queue(status) };
        if (memory > status.CapBytes)
        {
            says.Add($"The run is estimated at {CircuitRF.Design.Em3d.MachineMemory.Format(memory)}, so it cannot run there.");
            exit = 1;
        }
        string text = string.Join(" ", says);
        Console.WriteLine(text);
        JsonRun.Note(CliDiagnostics.RemoteEstimate(text));
        JsonRun.Remote = Remote.StatusJson(status);
        return exit;
    }

    /// <summary>The estimate, restated from the two reports in one line; null when neither carries one (a setup
    /// refused before it was meshed or lowered — the refusal is then the answer).</summary>
    internal static string? Line(CheckReportJson? check, ExplainReportJson? explain, bool limits = true)
    {
        var parts = new List<string>();

        if (check?.Documents.FirstOrDefault(d => d.Em is not null)?.Em is { } em)
        {
            string s = $"{em.Kernel}, {em.Unknowns:N0} unknowns";
            // PCM-9 — what of N the band and the wall vias are, when the mesh carries either.
            var within = new List<string>();
            if (em.BandBases > 0) within.Add($"{em.BandBases:N0} on {em.BandElements:N0} band elements");
            if (em.WallBases > 0) within.Add($"{em.WallBases:N0} on {em.WallVias:N0} wall vias");
            // BST-8 — the solid posts' verticals kept, of all their footprint cells.
            if (em.PostVerticalsDropped > 0)
                within.Add($"{em.PostVerticalsKept:N0} post verticals, of {em.PostVerticalsKept + em.PostVerticalsDropped:N0}");
            if (within.Count > 0) s += $" (of them {string.Join(", ", within)})";
            if (em.Ceiling is { } ceiling)
                s += $" against the {em.CeilingKind} ceiling of {ceiling:N0} ({em.Verdict})";
            if (em.MemoryBytes is { } b)
                s += $", {(em.MemoryIsLowerBound ? "at least" : "about")} {PlanarNearFieldEstimate.Size(b)} a frequency point" +
                     (em.Memory != "past-limit" ? ""
                      : em.MemoryIsLowerBound ? " (a lower bound, so it may not fit this machine's memory)"   // BST-8
                      : ", past this machine's memory");
            // An accelerated near set too large to analyse has no factor time: say so rather than leave it out, because a
            // line with no time reads as a quick run (brief-paa-1: a 6×6 patch array estimated this way ran past 30 minutes).
            if (em.MemoryIsLowerBound && em.FactorSecondsPerPoint is null)
                s += ", factor time not estimated (the near set is too large to analyse; it may take many minutes a point)";
            // The factor is the only part of a point's time known before the run: the fill, the calibration standards and the
            // core build depend on the geometry far more than on N (a fill pair cost 0.4 µs on a plain line and 70 µs beside
            // vias), so no total is given — a total of the factor alone once read as 41 s for a 45-minute run. The run states
            // the measured time of a point, and the rest of the sweep at that rate, after its second point.
            if (em.FactorSecondsPerPoint is { } t)
                s += $", factoring {(t < 1 ? "" : "about ")}{Duration(t)} a point; the fill, often far longer, is not estimated, and the run states" +
                     " the measured time per point after its second point";
            if (em.DirectVerticalSecondsPerPoint is { } dv)
                s += $", plus about {Duration(dv)} a point for the direct via-kernel tables" +
                     (em.Points is { } np ? $", about {Duration(dv * np)} for {np:N0} points" : "");
            parts.Add(s);
        }

        if (explain?.Em3d is { } em3d)
        {
            // The setup's own solvers only: an EMerge setup's estimate quoted Palace's and openEMS's figures, which no run of it
            // would see. A setup naming no solver keeps every row.
            var rows = em3d.Size.Where(r => r.Kind != "unavailable").ToList();
            var own = rows.Where(r => em3d.Solver.Contains(r.Backend, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var row in own.Count > 0 || em3d.Size.Any(r => em3d.Solver.Contains(r.Backend, StringComparison.OrdinalIgnoreCase)) ? own : rows)
                parts.Add($"{row.Backend}: {row.Note}");
            if (limits && em3d.Limits is { Count: > 0 } words) parts.Add(string.Join(" ", words));
        }

        return parts.Count == 0 ? null : string.Join(" ", parts.Select(p => p.TrimEnd('.') + "."));
    }

    /// <summary>Seconds in the words <see cref="SurfaceMesher.EstimatedFactorTime"/> uses.</summary>
    private static string Duration(double s)
    {
        var c = CultureInfo.InvariantCulture;
        return s < 1 ? "under a second"
             : s < 90 ? $"{s.ToString("0", c)} s"
             : s < 90 * 60 ? $"{(s / 60).ToString("0", c)} min"
             : $"{(s / 3600).ToString("0.0", c)} h";
    }
}
