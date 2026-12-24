using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// What a line with <c>FieldSolve=yes</c> takes from its technology beyond the substrate its formula reads: the solder mask
/// or dielectric over its conductor, and the conductor's roughness. Shared by a schematic's extraction and a hand-written
/// netlist's binding, so one line means the same in both. A line without the switch is given nothing new.
/// </summary>
public static class LineFieldInjection
{
    public static bool Applies(SymbolKind kind) => LineFields.Applies(ComponentTypeRegistry.EngineReference(kind));

    /// <summary>A parameter only the field solve reads: never the artwork's.</summary>
    public static bool IsFieldParameter(SymbolKind kind, string name) =>
        Applies(kind) && (name is LineFields.Parameter or LineFields.EtchParameter || LineFields.CoatParameters.Contains(name));

    /// <summary>A field parameter that is a length.</summary>
    public static bool IsLength(SymbolKind kind, string name) => Applies(kind) && name is (LineFields.EtchParameter or "MaskH" or "CoverH");

    /// <summary><paramref name="text"/>, the instance's own <c>FieldSolve</c>, reads as yes. Anything else is left for the
    /// elaborator, which refuses a word that is neither.</summary>
    public static bool IsOn(SymbolKind kind, string? text) =>
        text is not null && Applies(kind) && BooleanParameter.TrueSpellings.Contains(text.Trim().Trim('"').Trim(), StringComparer.OrdinalIgnoreCase);

    /// <param name="stated">Whether the instance, or the substrate already injected, has a parameter. A line that states any
    /// coat has stated all of it.</param>
    public static IReadOnlyList<ParameterAssignment> Build(Technology? technology, SymbolKind kind, string? signalLayer,
        string? groundReference, Func<string, bool> stated)
    {
        string? signal = kind switch
        {
            SymbolKind.Slin or SymbolKind.Sclin => SubstrateResolver.ResolveStripline(technology, signalLayer).Stripline?.SignalConductorName,
            SymbolKind.Cpw => SubstrateResolver.ResolveOpenCoplanar(technology, signalLayer).Substrate?.SignalConductorName,
            _ => SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(signalLayer, groundReference)).Substrate?.SignalConductorName,
        };
        if (technology is null || signal is null) return [];

        var found = new List<ParameterAssignment>();
        void Add(string name, double value) => found.Add(new(name, value.ToString("R", CultureInfo.InvariantCulture)));

        double rough = technology.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.Name == signal)?.RoughnessRmsM ?? 0;
        if (rough > 0 && !stated(MicrostripSubstrateInjection.RoughnessParameter)) Add(MicrostripSubstrateInjection.RoughnessParameter, rough);

        var board = LineBoardDetails.Of(technology, signal, 0);
        if (board.Cover != LineCover.Air && !LineFields.CoatParameters.Any(stated))
        {
            string coat = board.Cover == LineCover.SolderMask ? "Mask" : "Cover";
            Add(coat + "H", board.CoverH); Add(coat + "Er", board.CoverEr); Add(coat + "TanD", board.CoverTanD);
        }
        return found;
    }
}
