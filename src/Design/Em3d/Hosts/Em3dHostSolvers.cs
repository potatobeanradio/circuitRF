// brief-em3d-145 R-em3d145-8 — the 3D solvers a host has: Test's table, `solver list --host` and the solver step of `remote check`.

using CircuitRF.Design.Remote;

namespace CircuitRF.Design.Em3d;

public static class Em3dHostSolvers
{
    /// <summary>The programs a host is asked for. The mesh is made here, so Gmsh is not among them.</summary>
    public static IReadOnlyList<SolverTool> Tools { get; } = [.. Em3dSolvers.Tools.Where(t => t != SolverTool.Gmsh)];

    public static IReadOnlyList<SolverReadiness> Check(SshSession session)
        => [.. Tools.Select(t => SolverDiscovery.For(t).CheckOn(session, SolverDiscovery.CapabilitiesFor(t)))];

    private static IReadOnlyList<SolverReadiness> CheckHere()
        => [.. Tools.Select(t => SolverDiscovery.For(t).Check(SolverDiscovery.CapabilitiesFor(t)))];

    /// <summary>"Palace 0.18.1", "Palace: not found", or the version with what is wrong with it.</summary>
    public static string Line(SolverReadiness r)
        => r.Installation is not { } i ? $"{r.Name}: not found" : $"{r.Name} {i.DescribeVersion()}" + (r.Proceeds ? "" : ", which cannot be used");

    /// <summary>One item a solver. One of them is enough, so with one there the others are not required.</summary>
    internal static IReadOnlyList<RemoteCheckItem> Items(SshSession? session)
    {
        var found = session is null ? CheckHere() : Check(session);
        bool any = found.Any(r => r.Proceeds);
        bool circuitRf = session is null || session.OnLoginPath("circuitrf") is not null || session.OnLoginPath("circuitRF") is not null;
        return [.. found.Select(r => r.Proceeds
            ? new RemoteCheckItem(RemoteCheck.Solver, r.Name, CheckState.Ok, $"{Line(r)} at {r.Installation!.Path}.")
            : new RemoteCheckItem(RemoteCheck.Solver, r.Name, CheckState.Missing, r.Installation is null ? "Not found." : r.Refusal ?? "It cannot be used.",
                                  circuitRf ? $"circuitrf solver install {Install.SolverHomes.ToolId(r.Tool)} --yes"
                                            : $"install it there by hand: {SolverDiscovery.ManualInstallPage}", Required: !any))];
    }

    /// <summary>R-em3d145-36 — everything setting up a host puts in place, for <paramref name="session"/>'s host or this computer.</summary>
    public static IReadOnlyList<RemoteCheckItem> CheckHost(SshSession? session, CancellationToken ct = default)
        => RemoteCheck.Run(session, _ => Items(session), ct);

    /// <summary>The one line 3D EM runs show for where they run: <paramref name="flag"/> as typed, else the saved choice.</summary>
    public static RemoteHost? HostFor(string? flag, out string? refusal) => RemoteSettings.Load().Resolve(flag, RemoteWork.Em3d, out refusal);
}
