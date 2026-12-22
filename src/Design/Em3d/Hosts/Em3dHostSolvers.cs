// brief-em3d-145 R-em3d145-8 — the 3D solvers a host has: Test's table, `solver list --host` and the solver step of `remote check`.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.ThreeD;

namespace CircuitRF.Design.Em3d;

/// <summary>A program some of a document's setups need, and what stops them having it: <paramref name="Solver"/>'s own refusal.</summary>
public sealed record Em3dSetupGap(SolverReadiness Solver, IReadOnlyList<string> Setups)
{
    /// <summary>"Setups 'a' and 'b' cannot run on lab-box. Palace was not found on lab-box. …"</summary>
    public string Sentence(string host)
        => $"Setup{(Setups.Count == 1 ? "" : "s")} {string.Join(", ", Setups.Select(s => $"'{s}'"))} cannot run on {host}. {Solver.Refusal}";
}

public static class Em3dHostSolvers
{
    /// <summary>The programs a host is asked for: the solvers, then Gmsh, which a thermal or a Palace run there can do without.</summary>
    public static IReadOnlyList<SolverTool> Tools { get; } = [.. Em3dSolvers.Tools.Where(t => t != SolverTool.Gmsh), SolverTool.Gmsh];

    public static IReadOnlyList<SolverReadiness> Check(SshSession session)
        => [.. Tools.Select(t => SolverDiscovery.For(t).CheckOn(session, SolverDiscovery.CapabilitiesFor(t)))];

    /// <summary><paramref name="onHost"/> with the Gmsh a run sent there would use: the host's, or this computer's where it has none.</summary>
    public static IReadOnlyList<SolverReadiness> ForRuns(IReadOnlyList<SolverReadiness> onHost)
        => onHost.Any(r => r is { Tool: SolverTool.Gmsh, Proceeds: true }) ? onHost
         : [.. onHost.Where(r => r.Tool != SolverTool.Gmsh), SolverDiscovery.Gmsh.Check(SolverDiscovery.CapabilitiesFor(SolverTool.Gmsh))];

    private static IReadOnlyList<SolverReadiness> CheckHere()
        => [.. Tools.Select(t => SolverDiscovery.For(t).Check(SolverDiscovery.CapabilitiesFor(t)))];

    /// <summary>"Palace 0.18.1", "Palace: not found", or the version with what is wrong with it.</summary>
    public static string Line(SolverReadiness r)
        => r.Installation is not { } i ? $"{r.Name}: not found" : $"{r.Name} {i.DescribeVersion()}" + (r.Proceeds ? "" : ", which cannot be used");

    /// <summary>One item a solver. One of them is enough, so with one there the others are not required.</summary>
    internal static IReadOnlyList<RemoteCheckItem> Items(SshSession? session)
    {
        bool windows = session is null ? OperatingSystem.IsWindows() : Remote.Hosted.HostedLine.Is(session.Host);
        // A Windows host has circuitRF, which is enough for circuits and planar EM, so it needs none of these.
        var found = session is null ? CheckHere() : Check(session);
        bool any = found.Any(r => r.Proceeds && r.Tool != SolverTool.Gmsh);
        bool circuitRf = session is null || Remote.Hosted.HostedLine.Is(session.Host) || session.OnLoginPath("circuitrf") is not null || session.OnLoginPath("circuitRF") is not null;
        // brief VCK-3 R-vck3-7: VACASK, for a circuit run with Solver=vacask. Reported, and required by no run that does not name it.
        var vacask = session is null ? SolverDiscovery.Vacask.Check(SolverDiscovery.CapabilitiesFor(SolverTool.Vacask))
                                     : SolverDiscovery.Vacask.CheckOn(session, SolverDiscovery.CapabilitiesFor(SolverTool.Vacask));
        var vacaskItem = vacask.Proceeds
            ? new RemoteCheckItem(RemoteCheck.Solver, vacask.Name, CheckState.Ok, $"{Line(vacask)} at {vacask.Installation!.Path}. A circuit run with Solver=vacask runs there.", Required: false)
            : new RemoteCheckItem(RemoteCheck.Solver, vacask.Name, CheckState.Missing,
                vacask.Installation is null ? "Not found. A circuit run with Solver=vacask is refused for this host." : vacask.Refusal ?? "It cannot be used.",
                circuitRf ? "circuitrf solver install vacask --yes" : $"install it there by hand: {SolverDiscovery.ManualInstallPage}", Required: false);
        return [.. found.Select(r => r.Proceeds
            ? new RemoteCheckItem(RemoteCheck.Solver, r.Name, CheckState.Ok, $"{Line(r)} at {r.Installation!.Path}.")
            : new RemoteCheckItem(RemoteCheck.Solver, r.Name, CheckState.Missing, r.Installation is null ? r.Tool == SolverTool.Gmsh ? windows ? "Not found. A Palace run needs it there. The mesh of a thermal run is made on the sender's computer without it, and sent."
                                                               : "Not found. Without it the mesh of a thermal or a Palace run is made on the sender's computer and sent."
                                                               : windows && r.Tool == SolverTool.Palace ? r.Refusal ?? "Not found." : "Not found." : r.Refusal ?? "It cannot be used.",
                                  circuitRf ? $"circuitrf solver install {Install.SolverHomes.ToolId(r.Tool)} --yes"
                                            : $"install it there by hand: {SolverDiscovery.ManualInstallPage}", Required: !any && !windows && r.Tool != SolverTool.Gmsh)), vacaskItem];
    }

    /// <summary>R-em3d145-36 — everything setting up a host puts in place, for <paramref name="session"/>'s host or this computer.</summary>
    public static IReadOnlyList<RemoteCheckItem> CheckHost(SshSession? session, CancellationToken ct = default)
        => RemoteCheck.Run(session, _ => Items(session), ct);

    /// <summary>The 3D EM solves a document holds: a <c>.cem</c>'s one setup, or every one a <c>.c3d</c> embeds. What cannot be read
    /// is left out: the run or <c>check</c> says so.</summary>
    /// <param name="text">A <c>.c3d</c>'s document as it is being edited, in place of the file's.</param>
    public static IReadOnlyList<EmSetup> SetupsIn(string? path, string? text = null) => [.. AllSetupsIn(path, text).Where(s => s is { Is3D: true, IsThermal: false })];

    /// <summary>Every setup a document holds, planar and thermal ones too.</summary>
    public static IReadOnlyList<EmSetup> AllSetupsIn(string? path, string? text = null)
    {
        try
        {
            if (path is null) return [];
            IEnumerable<EmSetup> all = Path.GetExtension(path).Equals(".c3d", StringComparison.OrdinalIgnoreCase)
                ? C3dSetups.Read(text is null ? C3dPersistence.LoadFromFile(path) : C3dPersistence.Deserialize(text)).Select(s => s.Setup).OfType<EmSetup>()
                : [EmSetupPersistence.LoadFromFile(path)];
            return [.. all];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>Every program <paramref name="setups"/> need that they cannot have with <paramref name="session"/>'s host solving, each
    /// looked for once however many setups need it: all of a document's solves are known about before the first one is started.</summary>
    public static IReadOnlyList<Em3dSetupGap> Missing(IEnumerable<EmSetup> setups, SshSession session, PalaceDevice device = PalaceDevice.Cpu)
    {
        var found = new Dictionary<string, (SolverReadiness Ready, List<string> Setups)>();
        foreach (var setup in setups)
            foreach (var tool in SolverDiscovery.ToolsFor(setup.Solver3D))
            {
                var needs = SolverDiscovery.CapabilitiesFor(tool, setup, device);
                string key = tool + ":" + string.Join(",", needs.Order());
                if (!found.TryGetValue(key, out var at))
                    found[key] = at = (SolverDiscovery.For(tool).CheckOn(session, needs) is var there && (tool != SolverTool.Gmsh || there.Proceeds) ? there : SolverDiscovery.For(tool).Check(needs), []);
                at.Setups.Add(setup.Name);
            }
        // One sentence for one thing wrong, whichever capability it was met under.
        return [.. found.Values.Where(f => !f.Ready.Proceeds).GroupBy(f => f.Ready.Refusal)
                        .Select(g => new Em3dSetupGap(g.First().Ready, [.. g.SelectMany(f => f.Setups).Distinct()]))];
    }

    /// <summary>Which of the saved choices says where <paramref name="setup"/> runs.</summary>
    public static RemoteWork WorkOf(EmSetup? setup) => setup is null ? RemoteWork.Em3d : setup.IsThermal ? RemoteWork.Thermal : setup.Is3D ? RemoteWork.Em3d : RemoteWork.Planar;

    /// <summary>Where a run of this kind goes: <paramref name="flag"/> as typed, else the saved choice.</summary>
    public static RemoteHost? HostFor(string? flag, RemoteWork work, out string? refusal) => RemoteSettings.Load().Resolve(flag, work, out refusal);
}
