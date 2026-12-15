using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;

namespace CircuitRF.Ui.Layout.Em;

/// <summary>brief-em3d-145 — the computer each kind of run goes to, for the windows that show it: Settings ▸ Remote's choices, read once and
/// again whenever it changes.</summary>
public static class EmRunHost
{
    private static RemoteSettings _settings = new();
    private static bool _read;

    static EmRunHost() => RemoteSettings.Changed += () =>
    {
        Read();
        Changed?.Invoke();
        // Which solvers can run depends on where they run.
        _ = Em3dSolverInstallState.RefreshAsync();
    };

    /// <summary>Raised after the choice changed, on the thread that changed it.</summary>
    public static event Action? Changed;

    /// <summary>The host, or null for this computer.</summary>
    public static RemoteHost? Current => For(RemoteWork.Em3d);

    /// <summary>The host <paramref name="work"/> goes to, or null for this computer.</summary>
    public static RemoteHost? For(RemoteWork work) { if (!_read) Read(); return _settings.HostFor(work); }

    /// <summary>The saved hosts, as Settings ▸ Remote lists them.</summary>
    public static IReadOnlyList<RemoteHost> Hosts { get { if (!_read) Read(); return _settings.Hosts; } }

    private static void Read() => (_settings, _read) = (RemoteSettings.Load(), true);

    /// <summary>Whether <paramref name="setup"/> is solved by a 3D EM solver, which the host it goes to must have.</summary>
    public static bool Is3DEm(EmSetup? setup) => setup is { Is3D: true, IsThermal: false };

    /// <summary>The host a run of <paramref name="setup"/> goes to, or null for this computer.</summary>
    public static RemoteHost? Of(EmSetup setup) => For(CircuitRF.Design.Em3d.Em3dHostSolvers.WorkOf(setup));
}
