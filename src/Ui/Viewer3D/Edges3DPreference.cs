// Show Edge (Settings ▸ General ▸ 3D View): whether the default 3D view draws every body's edges in a dark ink, and whether Copy Window's
// Filled Lines and Copy as Vector draw them. Per user, in AppPreferences, never in the .c3d. The shape of Interaction3DPreference,
// test seam included; a change is announced, so every open view redraws at once. The realistic view keeps its own Edges row.

using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Viewer3D;

public static class Edges3DPreference
{
    internal static bool? TestOverrideStore;
    internal static bool TestOverrideActive;

    private static bool? _cached;

    /// <summary>Raised on the UI thread when <see cref="Show"/> changes.</summary>
    public static event Action? Changed;

    /// <summary>Settings ▸ General ▸ 3D View ▸ Show Edge. On by default.</summary>
    public static bool Show
    {
        get
        {
            if (TestOverrideActive) return TestOverrideStore ?? true;
            return _cached ??= AppPreferencesIo.Load().View3DShowEdges ?? true;
        }
        set
        {
            if (value == Show) return;
            if (TestOverrideActive) TestOverrideStore = value;
            else
            {
                _cached = value;
                AppPreferencesIo.Update(p => p.View3DShowEdges = value ? null : false);
            }
            Changed?.Invoke();
        }
    }
}
