using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;

namespace CircuitRF.Ui.Layout.Em;

/// <summary>brief-em3d-145 — the computer 3D EM runs go to, for the windows that show it: Settings ▸ Remote's choice, read once and
/// again whenever it changes.</summary>
public static class EmRunHost
{
    private static RemoteHost? _host;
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
    public static RemoteHost? Current { get { if (!_read) Read(); return _host; } }

    private static void Read() => (_host, _read) = (RemoteSettings.Load().HostFor(RemoteWork.Em3d), true);

    /// <summary>Whether a run of <paramref name="setup"/> can go to a host at all: a 3D EM solve, not a planar or thermal one.</summary>
    public static bool Applies(EmSetup? setup) => setup is { Is3D: true, IsThermal: false };

    /// <summary>"on lab-box" beside Simulate, or null when the run stays here.</summary>
    public static string? Label(EmSetup? setup) => Applies(setup) && Current is { } h ? $"on {h.Display}" : null;
}
