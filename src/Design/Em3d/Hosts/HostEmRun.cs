// brief-em3d-146 M2 — a planar, a thermal or a whole 3D EM run by a host's own circuitRF: what the run reads, the `em` call, and the
// result as a run here would have returned it. A 3D run has brief 145's route as well, which needs no circuitRF there, only the solver.

using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Thermal;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

/// <summary>An EM setup and what it is solved on, as the window or the command line has them.</summary>
internal sealed record HostEm(EmSetup Setup, string ResultsRoot, EmRunTarget Target)
{
    public EmLayoutSource? Layout { get; init; }
    public C3dDocument? Document { get; init; }
    public string? DocumentPath { get; init; }
    public string? WorkspaceCws { get; init; }
    public bool FromCem { get; init; }
    public IReadOnlyList<(string Name, string Expr)> Sets { get; init; } = [];
    public PalaceDevice Device { get; init; }
    public EmergeDevice EmergeDevice { get; init; }

    /// <summary>The file the host runs: the 3D view the setup is embedded in, else the <c>.cem</c>.</summary>
    public string Path => System.IO.Path.GetFullPath(Document is not null && !FromCem ? DocumentPath!
        : Target.SetupPath ?? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Layout?.AbsolutePath ?? DocumentPath!)!, EmRunService.ResolveResultKey(Setup) + ".cem"));

    /// <summary>The setup inside <see cref="Path"/>, when it is embedded.</summary>
    public string? Embedded => Document is not null && !FromCem ? Target.EmbeddedSetup : null;
    public string Kind => Setup.IsThermal ? "thermal" : Setup.Is3D ? "3d" : "planar";

    /// <summary>The folder a run of <see cref="Path"/> writes its results in when nothing else is said, which is what the host does.</summary>
    public string DefaultResults => System.IO.Path.Combine(WorkspaceRootFinder.WorkspaceDirOf(System.IO.Path.GetDirectoryName(Path)) ?? System.IO.Path.GetDirectoryName(Path)!, "results");
}

public static class HostEmRun
{
    /// <summary>The setup's own Output name, when it is a full path: below the results there, so it can be told from what is not.</summary>
    private const string Aside = ".output";

    /// <summary>Written by the circuitRF a run was sent to; nothing otherwise.</summary>
    public static void KeepForCaller(EmRunResult result) => EmRunReport.KeepForCaller(result);

    /// <summary>The run on <paramref name="request"/>'s host. Null when it is to be made otherwise: here, or a 3D run by brief 145's route.</summary>
    internal static EmRunResult? Run(RemoteRunRequest request, HostEm em, RunControl? control, CancellationToken ct)
    {
        bool whole = em.Kind == "3d";
        if (request.CollectOnly) return null;
        // A Hertzon project's design has no file of its own, and a .cem whose file is not known cannot be sent.
        if (whole && (em.Document is not null && !File.Exists(em.Path) || em.Document is null && em.Target.SetupPath is null)) return null;
        C3dRunInputs? read = null;
        string title = em.Setup.Name is { Length: > 0 } n ? n : EmRunService.ResolveResultKey(em.Setup);
        string aside = em.Setup.SnpOutputPathOverride is { Length: > 0 } o && Path.IsPathRooted(o) ? o : "";
        var call = new JsonObject { ["analysis"] = "em", ["path"] = em.Path };
        if (em.Embedded is { } embedded) call["setup"] = embedded;
        if (em.Sets.Count > 0) call["set"] = new JsonArray([.. em.Sets.Select(s => (JsonNode)$"{s.Name}={s.Expr}")]);
        if (whole && (em.Device == PalaceDevice.Gpu || em.EmergeDevice == EmergeDevice.Gpu)) call["device"] = "gpu";
        string? touchstone = em.Target.TouchstoneDestination;
        if (touchstone is not null) call["output"] = HostServe.Own + "/out/" + Path.GetFileName(touchstone);
        Action<string>? warn = null;
        var late = new List<string>();
        warn = late.Add;
        bool meshHere = false;
        EmRunResult? unmade = null;

        var answer = HostServe.Run(request, new HostCall(Path.Combine(em.ResultsRoot, EmRunService.ResolveResultKey(em.Setup) + "." + em.Kind), title, em.Kind, rid =>
            {
                var inputs = Inputs(em, rid);
                if (em.Document is { } d) read = C3dRunInputs.Take(d, em.DocumentPath!, inputs.Paths);
                return inputs;
            }, call)
        {
            Needs = "run em", Optional = whole, Check = (session, app, stop) => Lacks(em, session, app, request, warn, out meshHere, stop),
            Make = inputs =>
            {
                if (!meshHere) return true;
                var made = new List<string>();
                var r = ThermalRunService.MeshToSend(em.Setup, em.Document!, em.DocumentPath!, em.WorkspaceCws, em.ResultsRoot, control, ct, made);
                if (r.Status != EmRunStatus.Ok) { unmade = r; return false; }
                foreach (string dir in made)
                    foreach (string f in PalaceRun.SentFiles.Select(n => Path.Combine(dir, n)).Where(File.Exists))
                        inputs.Data(f, Path.Combine(em.DefaultResults, Path.GetRelativePath(em.ResultsRoot, f)));
                return true;
            },
            Ask = new(em.Kind, em.Kind == "3d" ? "3D EM" : em.Kind + " EM", 0, 1, 0),
            Outputs = touchstone is null ? new Dictionary<string, string>() : new() { [HostServe.Own + "/out"] = Path.GetDirectoryName(Path.GetFullPath(touchstone))! },
            Skip = Unwanted,
            Record = r => r with
            {
                WorkspaceCws = em.WorkspaceCws ?? WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(em.Path)), ResultsRoot = Path.GetFullPath(em.ResultsRoot),
                SetupText = EmSetupPersistence.Serialize(em.Setup), DocumentText = em.Document is { } doc ? C3dPersistence.Serialize(doc) : null,
                Options = new Dictionary<string, string>(r.Options)
                {
                    ["document"] = em.DocumentPath ?? "", ["layout"] = em.Layout?.AbsolutePath ?? "", ["setupPath"] = em.Target.SetupPath ?? "", ["embedded"] = em.Target.EmbeddedSetup ?? "",
                    ["touchstone"] = touchstone ?? "", ["cem"] = em.FromCem ? "1" : "", ["read"] = read is null ? "" : JsonSerializer.Serialize(read.Files),
                },
            },
        }, control, ct);
        // What kept the mesh from being made is the run's own refusal, not the host's.
        if (unmade is not null) { answer.Clear(); return unmade; }
        if (answer.RunHere) { answer.Clear(); return null; }
        if (answer.Unfit is { } why)
        {
            request.FirstNote = $"The mesh is made on this computer and each solve is sent to {request.Host.Display} by itself, so the run needs this computer: {why}.";
            return null;
        }
        request.NotRun = answer is { Refusal: not null, Started: false };
        if (meshHere && answer.Refusal is null) answer = answer with { Notes = [$"The mesh was made on this computer and sent: {request.Host.Display} has no Gmsh it can use.", .. answer.Notes] };
        return Result(answer with { Warnings = [.. answer.Warnings, .. late.Distinct()] }, em, read?.Files, request.Host.Display);
    }

    /// <summary>R-em3d146-7: the result of a run sent earlier, as that run would have returned it.</summary>
    internal static EmRunResult Collect(RemoteRunRequest request, RunControl? control, CancellationToken ct)
    {
        var r = request.Collect!;
        string? O(string key) => r.Options.GetValueOrDefault(key) is { Length: > 0 } v ? v : null;
        var em = new HostEm(EmSetupPersistence.Deserialize(r.SetupText), r.ResultsRoot, new() { SetupPath = O("setupPath"), EmbeddedSetup = O("embedded"), TouchstoneDestination = O("touchstone") })
        {
            Document = r.DocumentText is { } text ? C3dPersistence.Deserialize(text) : null, DocumentPath = O("document"), WorkspaceCws = r.WorkspaceCws, FromCem = O("cem") == "1",
            Layout = O("layout") is { } clay && File.Exists(clay) && LayoutPersistence.LoadFromFile(clay) is var view ? new(clay, view, Technology(view, clay).Tech, view.DbuPerMicron) : null,
        };
        var answer = HostServe.Collect(request, null, control, ct);
        return Result(answer with { Files = Wanted(answer) }, em, O("read") is { } files ? JsonSerializer.Deserialize<List<C3dRunInput>>(files) : null, r.Host.Display);
    }

    private static IReadOnlyList<(string Name, string Copy)> Wanted(HostAnswer answer) => [.. answer.Files.Where(f => !Unwanted(f.Name))];

    /// <summary>What the host made for itself: solved results it keeps by geometry, and the artwork of its generated cells.</summary>
    private static bool Unwanted(string name) => ("/" + name).Contains("/em-cache/", StringComparison.Ordinal) || ("/" + name).Contains("/" + ReservedFolders.GeneratedCells + "/", StringComparison.Ordinal);

    // ── what is sent ─────────────────────────────────────────────────────────────────────────

    private static (Technology? Tech, string? Path) Technology(LayoutView view, string clay)
    {
        var (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay)), new TechnologyCache());
        return (tech.Tech, tech.ResolvedPath);
    }

    /// <summary>The files the run reads (R-em3d146-21, 22).</summary>
    internal static RunInputs Inputs(HostEm em, string rid)
    {
        var also = new List<string>();
        var texts = new Dictionary<string, string>();
        if (em.Layout is { } layout)
        {
            string clay = Path.GetFullPath(layout.AbsolutePath);
            also.Add(clay);
            texts[clay] = LayoutPersistence.Serialize(layout.View);
            if (Technology(layout.View, clay).Path is { } tech) also.Add(tech);
            also.AddRange((layout.Technology?.LibraryMaterials ?? []).Select(m => m.SourcePath).OfType<string>());
            also.AddRange(LayoutFlatten.FilesRead(layout.View, clay));
            if (CellFolder.SiblingView(clay, ViewType.Layout, ViewType.Schematic).TargetPath is { Length: > 0 } schematic && File.Exists(schematic)) also.Add(schematic);
        }
        if (em.Document is { } document)
        {
            string path = Path.GetFullPath(em.DocumentPath!);
            also.AddRange(new C3dElaborator().Elaborate(document, path, em.WorkspaceCws, new(null, em.Setup.OperatingTempC ?? EmSetup.DefaultOperatingTempC)).FilesRead);
            if ((em.Setup.Thermal?.Currents ?? []).FirstOrDefault(c => c.FromCircuit is not null)?.FromCircuit is { Schematic: { Length: > 0 } driven })
            {
                string circuit = ThermalCircuitLink.SchematicPath(path, driven);
                also.Add(circuit);
                if (ThermalCircuitLink.Read(circuit, out _) is { } c) also.AddRange(c.Files);
                if (SchematicTechnology.Resolve(Path.GetDirectoryName(circuit)!, null) is { Error: null, Path: { } tech }) also.Add(tech);
            }
            if (em.FromCem) { also.Add(path); texts[path] = C3dPersistence.Serialize(document); }
        }
        return RunInputs.Of(em.Path, em.Embedded is { } name ? Sent(em, name) : EmSetupPersistence.Serialize(Sent(em.Setup)), also, rid, texts);
    }

    /// <summary>The setup as the host runs it: it makes no schematic there, since the cell may be here already and be the user's own.</summary>
    private static EmSetup Sent(EmSetup setup)
    {
        var s = setup.Clone();
        s.CreateSnpSchematic = false;
        if (s.SnpOutputPathOverride is { Length: > 0 } o && Path.IsPathRooted(o)) s.SnpOutputPathOverride = Aside + "/" + Path.GetFileName(o);
        return s;
    }

    /// <summary>The 3D view with the setup in it as it is run.</summary>
    private static string Sent(HostEm em, string name)
    {
        var document = C3dPersistence.Deserialize(C3dPersistence.Serialize(em.Document!));
        if (C3dSetups.Read(document).FirstOrDefault(s => s.Name == name) is not { Setup: { } inside, Index: var at }) return C3dPersistence.Serialize(document);
        // The run's own copy has the run's name and full paths. What the caller changed in it for this run is what differs otherwise.
        var asRun = C3dSetups.ForRun(inside, em.Path);
        var own = em.Setup.Clone();
        (own.Name, own.LayoutRef) = (inside.Name, inside.LayoutRef);
        if (JsonSerializer.Serialize(own.OpenEms) == JsonSerializer.Serialize(asRun.OpenEms)) own.OpenEms = inside.OpenEms;
        document.Setups[at] = EmSetupPersistence.ToEmbedded(Sent(own));
        return C3dPersistence.Serialize(document);
    }

    /// <summary>What the host must have besides circuitRF: Gmsh for a thermal run, and each solver and the mesher for a whole 3D one.</summary>
    private static string? Lacks(HostEm em, SshSession session, HostApp app, RemoteRunRequest request, Action<string> warn, out bool meshHere, CancellationToken ct)
    {
        string? Blocked(SolverReadiness r) => r.Proceeds ? null : r.Refusal;
        meshHere = false;
        if (em.Setup.IsThermal)
        {
            bool circuit = DrivenFromCircuit(em.Setup) || em.Document is { } d && ThermalRunService.WholeModelOf(em.Setup, d, em.DocumentPath!) is { } whole && DrivenFromCircuit(whole);
            string? none = NoThermalMesh(circuit, session, app, out meshHere, out string? untested, ct);
            if (untested is not null) warn(untested);
            return none;
        }
        if (!em.Setup.Is3D) return null;
        var missing = SolverDiscovery.ToolsFor(em.Setup.Solver3D).Select(t => Blocked(SolverDiscovery.For(t).CheckOn(session, SolverDiscovery.CapabilitiesFor(t, em.Setup, em.Device)))).FirstOrDefault(r => r is not null);
        if (missing is null && em.Embedded is { } own && !request.OthersChecked)
        {
            request.OthersChecked = true;
            foreach (var gap in Em3dHostSolvers.Missing(Em3dHostSolvers.SetupsIn(em.Path, C3dPersistence.Serialize(em.Document!)).Where(s => s.Name != own), session, em.Device)) warn(gap.Sentence(session.Name));
        }
        return missing;
    }

    /// <summary>What keeps <paramref name="session"/>'s host from a planar or thermal run, which its circuitRF makes; null: nothing.</summary>
    public static string? Missing(EmSetup setup, SshSession session, CancellationToken ct = default)
        => HostApp.Find(session, out string? none, ct) is not { } app ? none
         : setup.IsThermal ? NoThermalMesh(DrivenFromCircuit(setup), session, app, out _, out _, ct) : null;

    private static bool DrivenFromCircuit(EmSetup setup) => (setup.Thermal?.Currents ?? []).Any(c => c.FromCircuit is not null);

    /// <summary>Why a thermal run on <paramref name="session"/>'s host could have no mesh; null: it can. A host with Gmsh makes it, whatever its
    /// circuitRF's version. For one without, this computer does (<paramref name="here"/>), as for a Palace run.</summary>
    /// <param name="untested">What to say of the Gmsh here.</param>
    private static string? NoThermalMesh(bool circuit, SshSession session, HostApp app, out bool here, out string? untested, CancellationToken ct)
    {
        (here, untested) = (false, null);
        var needs = SolverDiscovery.CapabilitiesFor(SolverTool.Gmsh);
        var there = SolverDiscovery.Gmsh.CheckOn(session, needs);
        if (there.Proceeds) return null;
        if (circuit)
            return there.Refusal + " This setup takes its currents from a circuit, which is simulated before the mesh is made, so its mesh cannot be made on this computer and sent.";
        var own = SolverDiscovery.Gmsh.Check(needs);
        if (!own.Proceeds) return there.Refusal + " This computer has no Gmsh it can use either, so the mesh cannot be made here and sent.";
        if (!app.Takes(HostApp.ThermalMesh, session, out string? lost, ct))
            return lost ?? there.Refusal + $" Its circuitRF {app.Version} cannot use a mesh made on this computer either: install Gmsh there, or a newer circuitRF.";
        (here, untested) = (true, own.Warning);
        return null;
    }

    // ── what comes back ──────────────────────────────────────────────────────────────────────

    private static EmRunResult Result(HostAnswer answer, HostEm em, IReadOnlyList<C3dRunInput>? read, string host)
    {
        try
        {
            if (answer.Cancelled || answer.Refusal is not null)
            {
                var d = answer.Cancelled ? EmDiagnostics.Cancelled() : EmDiagnostics.Forwarded(Em3dHostRun.Source, answer.Refusal);
                return new(answer.Cancelled ? EmRunStatus.Cancelled : EmRunStatus.Refused, null, null, null, null, null, d.Render(), [.. answer.Warnings], Notes: [.. answer.Notes], Diagnostic: d);
            }
            // Where the results are here, whatever folder the host wrote them in.
            string there = answer.Places.There(em.DefaultResults);
            var pairs = new List<RunPlace> { new(Path.GetFullPath(em.ResultsRoot), there, RunPlaceKind.Output) };
            if (em.Setup.SnpOutputPathOverride is { Length: > 0 } o && Path.IsPathRooted(o)) pairs.Add(new(Path.GetDirectoryName(Path.GetFullPath(o))!, there + "/" + Aside, RunPlaceKind.Output));
            answer = answer with { Places = answer.Places with { Pairs = [.. pairs, .. answer.Places.Pairs] } };

            var report = EmRunReport.Of(answer);
            var left = new List<string>();
            var written = (answer with { Folder = null, Files = [.. answer.Files.Where(f => !f.Name.StartsWith(HostServe.Own + "/", StringComparison.Ordinal) || f.Name.StartsWith(HostServe.Own + "/out/", StringComparison.Ordinal))] }).Publish(left.Add);
            answer = answer with { Warnings = [.. answer.Warnings, .. left] };
            foreach (string file in written) Settle(file, em, read, answer.Places, host, report);
            var result = report.ToResult(answer);
            if (em.Kind == "3d") result = result with { Notes = [$"The whole run was made on {host}, by its circuitRF {answer.Version}: the mesh, the solve and the checks.", .. result.Notes ?? []] };
            // The schematic cell is made here, where a cell of that name may be already.
            string cell = em.Document is null || em.FromCem && em.Layout is not null ? em.Layout!.AbsolutePath : em.DocumentPath!;
            return EmRunService.WithCell(result, em.Setup, em.ResultsRoot, CellFolder.SiblingView(cell, em.Document is null ? ViewType.Layout : ViewType.ThreeD, ViewType.Schematic).CellDir, result.ResultPorts,
                () => em.Document is { } d ? EmSnpSchematic.FacesOf(d) : em.Layout is { } l ? EmSnpSchematic.FacesOf(l, em.Setup) : new Dictionary<int, EmPortFace>());
        }
        finally { answer.Clear(); }
    }

    /// <summary>A file that says what the run was made from says it as it is here.</summary>
    private static void Settle(string file, HostEm em, IReadOnlyList<C3dRunInput>? read, RunPlaces places, string host, EmRunReport report)
    {
        string name = Path.GetFileName(file);
        if (name.EndsWith(EmResultNames.RecordExtension, StringComparison.Ordinal))
        {
            if (EmResultRecord.Load(file).Record is not { } record) return;
            if (record.Setup is { } setup)
            {
                var s = EmSetupPersistence.FromEmbedded(setup);
                (s.CreateSnpSchematic, s.SnpOutputPathOverride, s.LayoutRef) = (em.Setup.CreateSnpSchematic, em.Setup.SnpOutputPathOverride, em.Setup.LayoutRef);
                record.Setup = EmSetupPersistence.ToEmbedded(s);
            }
            if (record.ThreeDView is not null && em.Document is { } document) record.ThreeDView = C3dPersistence.Serialize(document);
            record.Solver.Host ??= host;
            record.SetupSource = em.Target.SetupPath is { } source ? new() { File = EmResultRecord.Relative(file, source), Embedded = em.Target.EmbeddedSetup } : null;
            if (em.Target.TouchstoneDestination is not null && report.SnpPath is { } snp) record.Files.Snp = EmResultRecord.Relative(file, snp);
            AtomicFile.WriteAllText(file, record.Serialize());
        }
        else if (name == C3dRunDocument.InputsFileName && em.Document is { } document && C3dRunDocument.ReadManifest(Path.GetDirectoryName(file)!) is { } theirs)
        {
            // The host read copies with its own paths in them: what it read is known from there, and what those files are from here.
            var used = theirs.Files.Select(f => places.Here(f.Path)).ToHashSet(StringComparer.Ordinal);
            string? root = C3dRunDocument.WorkspaceRootOf(em.DocumentPath!);
            C3dRunInputs.Of(document, [.. (read ?? []).Where(f => used.Contains(f.Path) || used.Contains(C3dRunDocument.Resolve(f.Path, root)))]).KeepIn(Path.GetDirectoryName(file)!);
        }
        else if (TouchstoneName(name))
        {
            string was = File.ReadAllText(file), text = places.Here(was);
            // The line a run sent solve by solve has: the circuitRF there took itself for this computer. Second, below what wrote the file.
            string at = "! circuitRF-EM solved on: " + Em3dRunService.Ascii(host);
            if (em.Kind == "3d" && !text.Contains("\n" + at, StringComparison.Ordinal) && text.StartsWith('!') && text.IndexOf('\n') is > 0 and var end) text = text.Insert(end + 1, at + "\n");
            if (text != was) AtomicFile.WriteAllText(file, text);
        }
    }

    private static bool TouchstoneName(string name) => Path.GetExtension(name) is { Length: >= 4 } e && e.StartsWith(".s", StringComparison.OrdinalIgnoreCase) && e.EndsWith('p') && e[2..^1].All(char.IsAsciiDigit);
}
