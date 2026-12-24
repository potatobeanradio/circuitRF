using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// What a line with <c>FieldSolve=yes</c> takes from its technology beyond the substrate its formula reads: the solder mask
/// or dielectric over its conductor, the conductor's roughness, and what is under its plane when that is cut. Shared by a schematic's extraction and a hand-written
/// netlist's binding, so one line means the same in both. A line without the switch is given nothing new.
/// </summary>
public static class LineFieldInjection
{
    public static bool Applies(SymbolKind kind) => LineFields.Applies(ComponentTypeRegistry.EngineReference(kind));

    /// <summary>A parameter only the field solve reads: never the artwork's.</summary>
    public static bool IsFieldParameter(SymbolKind kind, string name) =>
        Applies(kind) && (name is LineFields.Parameter or LineFields.EtchParameter || LineFields.CoatParameters.Contains(name)
                          || HasCutout(kind) && (name == LineFields.CutoutParameter || LineFields.UnderCutoutParameters.Contains(name)));

    /// <summary>The line is over one plane, which can be cut.</summary>
    public static bool HasCutout(SymbolKind kind) => LineFields.HasCutout(ComponentTypeRegistry.EngineReference(kind));

    /// <summary>A field parameter that is a length.</summary>
    public static bool IsLength(SymbolKind kind, string name) => Applies(kind) && name is (LineFields.EtchParameter or "MaskH" or "CoverH" or LineFields.CutoutParameter or "CutoutH");

    /// <summary><paramref name="text"/>, the instance's own <c>FieldSolve</c>, reads as yes. Anything else is left for the
    /// elaborator, which refuses a word that is neither.</summary>
    public static bool IsOn(SymbolKind kind, string? text) =>
        text is not null && Applies(kind) && BooleanParameter.TrueSpellings.Contains(text.Trim().Trim('"').Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The rows that name the line's two layers.</summary>
    public static (string Signal, string Ground) LayerRows(SymbolKind kind) => BroadsideSubstrateInjection.IsBroadsideKind(kind)
        ? (BroadsideSubstrateInjection.LayerAParam, BroadsideSubstrateInjection.LayerBParam) : ("SignalLayer", "GroundReference");

    /// <summary>The conductor the line's metal is on, or null where the technology has no place for the line.</summary>
    public static string? SignalOf(Technology? technology, SymbolKind kind, string? signalLayer, string? groundReference) => kind switch
    {
        _ when PlanarLineSubstrateInjection.IsStripline(kind) => SubstrateResolver.ResolveStripline(technology, signalLayer).Stripline?.SignalConductorName,
        // Its own layer rows, so signalLayer is LayerA here and groundReference LayerB
        _ when BroadsideSubstrateInjection.IsBroadsideKind(kind) =>
            SubstrateResolver.ResolveBroadsidePair(technology, signalLayer, groundReference, kind == SymbolKind.BCLine).Pair?.A.Name,
        SymbolKind.Cpw or SymbolKind.Cpwclin => SubstrateResolver.ResolveOpenCoplanar(technology, signalLayer).Substrate?.SignalConductorName,
        _ => SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(signalLayer, groundReference)).Substrate?.SignalConductorName,
    };

    /// <param name="signalLayer">What the instance says in the first of <see cref="LayerRows"/>, and
    /// <paramref name="groundReference"/> in the second.</param>
    /// <param name="stated">Whether the instance, or the substrate already injected, has a parameter. A line that states any
    /// coat has stated all of it.</param>
    public static IReadOnlyList<ParameterAssignment> Build(Technology? technology, SymbolKind kind, string? signalLayer,
        string? groundReference, Func<string, bool> stated)
    {
        string? signal = SignalOf(technology, kind, signalLayer, groundReference);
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

        if (HasCutout(kind) && stated(LineFields.CutoutParameter) && !LineFields.UnderCutoutParameters.Any(stated)
            && UnderPlane(technology, signalLayer, groundReference) is { HMeters: > 0 } under)
        {
            Add("CutoutH", under.HMeters); Add("CutoutEr", under.Er); Add("CutoutTanD", under.TanD); Add("CutoutPlane", under.Plane ? 1 : 0);
        }
        return found;
    }

    /// <summary>What is on the far side of the plane under a line: the dielectric as far as the next plane, or all that is left
    /// of the board when there is none.</summary>
    public static (double HMeters, double Er, double TanD, bool Plane, StackupLayer? Next)? UnderPlane(Technology technology, string? signalLayer, string? groundReference)
    {
        if (SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(signalLayer, groundReference)).Substrate is not { } s) return null;
        var layers = technology.Stackup.Layers;
        int signal = layers.FindIndex(l => l.Kind == StackupKind.Conductor && l.Name == s.SignalConductorName),
            plane = layers.FindIndex(l => l.Kind == StackupKind.Conductor && l.Name == s.GroundConductorName), way = Math.Sign(plane - signal);
        if (signal < 0 || plane < 0 || way == 0) return null;
        double h = 0, er = 0, tanD = 0;
        for (int i = plane + way; i >= 0 && i < layers.Count; i += way)
        {
            var l = layers[i];
            if (l.Kind == StackupKind.Conductor && l.IsGroundReference) return Of(true, l);
            if (l.Kind != StackupKind.Dielectric) continue;
            h += l.ThicknessDbu; er += l.Epsr * l.ThicknessDbu; tanD += l.TanD * l.ThicknessDbu;
        }
        return Of((way > 0 ? technology.Stackup.Bottom : technology.Stackup.Top) != BoundaryCondition.Open);

        (double, double, double, bool, StackupLayer?) Of(bool isPlane, StackupLayer? next = null) =>
            h > 0 ? (h * 1e-6 / LayoutUnits.DefaultDbuPerMicron, er / h, tanD / h, isPlane, next) : (0, 1, 0, isPlane, next);
    }
}
