using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Theming;

namespace CircuitRF.Design.Interchange.Abl;

/// <summary>
/// What a microstrip part is on, in SI units. An ABL file states it in a block of its own that the parts name; circuitRF's
/// parts take it from the schematic's technology, so the import writes a technology that says the same.
/// </summary>
internal sealed record AblSubstrate(double Height, double Thickness, double Permittivity, double Conductivity, double LossTangent, double Roughness)
{
    public static readonly AblSubstrate Default = new(
        ComponentModelFactory.DefaultSubstrateHMeters, ComponentModelFactory.DefaultSubstrateTMeters, ComponentModelFactory.DefaultSubstrateEpsR,
        ComponentModelFactory.DefaultSubstrateSigmaSPerM, ComponentModelFactory.DefaultSubstrateTanD, 0);

    private static readonly string[] Names = ["H", "T", "Er", "Sigma", "TanD", MicrostripSubstrateInjection.RoughnessParameter];

    /// <summary>The substrate values, by circuitRF's names.</summary>
    public IEnumerable<(string Name, double Value)> Values => Names.Zip([Height, Thickness, Permittivity, Conductivity, LossTangent, Roughness]);

    /// <summary>From circuitRF's names; null when none of them is given.</summary>
    public static AblSubstrate? From(Func<string, double?> value)
    {
        double?[] v = [.. Names.Select(value)];
        if (v.All(x => x is null)) return null;
        double At(int i, double missing) => v[i] ?? missing;
        return new AblSubstrate(At(0, Default.Height), At(1, Default.Thickness), At(2, Default.Permittivity), At(3, Default.Conductivity), At(4, Default.LossTangent), At(5, 0));
    }

    /// <summary>A substrate block. Its values may be written with the variables of the schematic it is in.</summary>
    public static AblSubstrate? Read(AblInstance block, AblSchematicView view, List<string> notes)
    {
        var scope = new Scope("substrate");
        foreach (var (name, text) in AblSchematicBuild.Variables(view))
            if (AblValue.Parse(text) is { } v) scope.Bind(name, v.Expression, v.Unit.Length > 0 ? v.Unit : null);
        var evaluator = new Evaluator();
        bool read = true;
        double Value(string name, double missing)
        {
            string text = block.Parameters.FirstOrDefault(p => p.Name == name)?.Value.Trim() ?? "";
            if (text.Length == 0) return missing;
            try { if (AblValue.Parse(text) is { } v) return evaluator.Eval(v.Expression, scope, v.Unit.Length > 0 ? v.Unit : null).AsReal(); }
            catch (Exception e) when (e is ExpressionException or InvalidOperationException) { }
            notes.Add($"{block.Name}: circuitRF cannot read {name}={text}.");
            read = false;
            return missing;
        }
        const double mil = 25.4e-6;
        // The defaults are the block's own, for a value the file leaves out.
        var s = new AblSubstrate(Value("H", 10 * mil), Value("T", 0), Value("Er", 9.6), Value("Cond", 1e50), Value("TanD", 0), Value("Rough", 0));
        if (Value("Mur", 1) is var mur && mur != 1) notes.Add($"{block.Name}: Mur={mur.ToString(CultureInfo.InvariantCulture)} was not carried; circuitRF's microstrip is on a non-magnetic substrate.");
        if (Value("Hu", 1e30) < 100 * s.Height) notes.Add($"{block.Name}: the cover at Hu was not carried; circuitRF's microstrip is open above.");
        return read && s.Height > 0 && s.Permittivity >= 1 ? s : null;
    }

    public bool Same(AblSubstrate other) => Values.Zip(other.Values).All(p => Math.Abs(p.First.Value - p.Second.Value) <= 1e-6 * Math.Max(Math.Abs(p.First.Value), Math.Abs(p.Second.Value)));

    /// <summary>The conductors a part on the substrate of that name uses, in a technology holding several.</summary>
    public static (string Signal, string Ground) Conductors(string name) => ($"{name} conductor", $"{name} ground");

    /// <summary>
    /// One technology for all of them. A single substrate is an ordinary two-layer board; several are stacked, and then no
    /// conductor is the ground for the rest, so every part on one says which conductors it uses.
    /// </summary>
    public static Technology Technology(string name, IReadOnlyList<(string Name, AblSubstrate Substrate)> substrates)
    {
        static long Dbu(double meters) => (long)Math.Round(meters * 1e6 * LayoutUnits.DefaultDbuPerMicron);
        Rgba[] colors = [new(0xC8, 0x3C, 0x3C), new(0x3C, 0x78, 0xC8), new(0x3C, 0xA0, 0x5A), new(0xB4, 0x82, 0x28)];
        var tech = new Technology
        {
            Name = name, DefaultDisplayUnit = LayoutUnit.Mil, DefaultSnapDbu = 25400, DefaultFlattenTolDbu = 1000, DefaultLabelHeightDbu = 508000,
            DefaultViaDrillDbu = 304800, DefaultViaPadDbu = 609600,
            Stackup = new Stackup { Top = BoundaryCondition.Open, Bottom = substrates.Count == 1 ? BoundaryCondition.Ground : BoundaryCondition.Open },
        };
        int layer = 0;
        LayerKey Drawn(string n)
        {
            var key = new LayerKey(++layer, 0);
            tech.Layers.Add(new LayerDef { Key = key, Name = n, Color = colors[(layer - 1) % colors.Length], ZOrder = layer });
            return key;
        }
        foreach (var (n, s) in substrates)
        {
            var (signal, ground) = Conductors(n);
            StackupLayer Metal(string metal, bool reference) => new()
            {
                Kind = StackupKind.Conductor, Name = metal, ThicknessDbu = Dbu(s.Thickness), SigmaSm = s.Conductivity, IsGroundReference = reference,
                RoughnessRmsM = s.Roughness > 0 ? s.Roughness : null, DrawingLayers = [Drawn(metal)],
            };
            tech.Stackup.Layers.Add(Metal(signal, false));
            tech.Stackup.Layers.Add(new StackupLayer { Kind = StackupKind.Dielectric, Name = $"{n} dielectric", ThicknessDbu = Dbu(s.Height), Epsr = s.Permittivity, TanD = s.LossTangent });
            tech.Stackup.Layers.Add(Metal(ground, substrates.Count == 1));
            tech.Stackup.Layers.Add(new StackupLayer
            {
                Kind = StackupKind.Via, Name = $"{n} via", SigmaSm = 5.8e7, Fill = ViaFillKind.Plated, WallThicknessDbu = 25000, SpanFromLayer = signal, SpanToLayer = ground,
                DrawingLayers = [Drawn($"{n} via")],
            });
        }
        return tech;
    }
}
