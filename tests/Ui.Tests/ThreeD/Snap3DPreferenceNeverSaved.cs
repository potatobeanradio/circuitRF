using System.Runtime.CompilerServices;
using CircuitRF.Ui.ThreeD;

namespace CircuitRF.Ui.Tests.ThreeD;

/// <summary>A 3D editor saves its snap switches as they change, so a test that turns snapping off turned it off in the developer's own
/// application. Every test in this project gets the in-memory store, whether or not its class asks for it.</summary>
internal static class Snap3DPreferenceNeverSaved
{
    [ModuleInitializer]
    internal static void Install() => Snap3DPreference.TestOverrideActive = true;
}
