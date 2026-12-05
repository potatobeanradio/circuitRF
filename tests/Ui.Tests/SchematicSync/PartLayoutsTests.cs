using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells.Wire;
using Xunit;

namespace CircuitRF.Ui.Tests.SchematicSync;

/// <summary>
/// A technology that draws a built-in part with another generator (<c>Technology.PartLayouts</c>) — a process kit's own cell
/// in place of circuitRF's. The schematic-driven layout set's C1 (three MLINs between two ports) with MLIN mapped to an
/// invented generator offered by a stand-in resolver, and F16's ground vias mapped to one that draws what VIAGND draws under
/// another id; one test per claim.
/// </summary>
public sealed class PartLayoutsTests : IDisposable
{
    private const string Invented = "INVENTED_PARTLAYOUT_LINE";
    private const string InventedGroundVia = "INVENTED_PARTLAYOUT_GROUNDVIA";
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "crf-partlayouts-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        try { Directory.Delete(_scratch, recursive: true); } catch { /* best-effort */ }
    }

    /// <summary>Draws a W × L strip on the technology's first layer with MLIN's two pins, from the part's own W and L; and a
    /// ground via exactly as VIAGND draws it, drill included, under an id of its own.</summary>
    private sealed class Offering : IPCellGeneratorResolver
    {
        public IReadOnlyCollection<string> KnownGeneratorIds => [Invented, InventedGroundVia];
        public string Describe() => "test";
        public string? ContentKeyFor(string generatorId) => KnownGeneratorIds.Contains(generatorId) ? "1" : null;
        public PCellGenerator? Resolve(string generatorId) => generatorId switch
        {
            Invented => Line,
            InventedGroundVia => PCellRegistry.TryGet("VIAGND", out var via) ? via : null,
            _ => null,
        };

        private static readonly PCellGenerator Line = (parameters, technology, _) =>
        {
            static long Dbu(double metres) => (long)Math.Round(metres * 1e6 * LayoutUnits.DefaultDbuPerMicron);
            long w = Dbu(parameters["W"].AsReal()), l = Dbu(parameters["L"].AsReal());
            var layer = technology!.Layers[0].Key;
            return new PCellResult([new RectShape { Layer = layer, X1 = 0, Y1 = -w / 2, X2 = l, Y2 = w / 2 }],
                                   [new PCellPin("1", 0, 0, layer, w, 180.0), new PCellPin("2", l, 0, layer, w, 0.0)]);
        };
    }

    /// <summary>Plans <paramref name="design"/> with <paramref name="part"/> mapped to <paramref name="generator"/> — in the
    /// technology on disk too, which is the one LVS reads — and hands the result to <paramref name="then"/>.</summary>
    private T Run<T>(string design, string part, string generator, bool offered,
                     Func<SdlChecker.Prepared, SchematicLayoutPlan, LayoutView, T> then)
    {
        var p = SdlChecker.Prepare(design, _scratch);
        p.Tech.PartLayouts = new() { [part] = generator };
        TechPersistence.SaveToFile(p.TechPath, p.Tech);
        var resolver = new Offering();
        if (offered) PCellRegistry.AddResolver(resolver);
        try
        {
            var plan = p.Plan();
            return then(p, plan, p.Applied(plan));
        }
        finally { PCellRegistry.RemoveResolver(resolver); }
    }

    private (SchematicLayoutPlan Plan, IReadOnlyList<string> Generators) Run(bool offered)
        => Run("C1-through-line", "MLIN", Invented, offered, (p, plan, layout) =>
            (plan, (IReadOnlyList<string>)layout.Instances.Where(i => i.SchematicId.StartsWith("TL", StringComparison.Ordinal))
                .Select(i => CellLayoutResolver.Resolve(i.CellRef, p.LayoutDir).View!.PCellOrigin!.GeneratorId).ToList()));

    /// <summary>Every line is drawn by the generator the technology names, at the part's own values.</summary>
    [Fact]
    public void APartTheTechnologyMaps_IsDrawnByItsGenerator()
    {
        var (_, generators) = Run(offered: true);
        Assert.Equal(3, generators.Count);
        Assert.All(generators, g => Assert.Equal(Invented, g));
    }

    /// <summary>A generator not registered here leaves the part drawn by its own, and Update Layout says which.</summary>
    [Fact]
    public void AnUnregisteredGenerator_FallsBackToThePartsOwn_AndSaysSo()
    {
        var (plan, generators) = Run(offered: false);
        Assert.All(generators, g => Assert.Equal("MLIN", g));
        Assert.Contains(plan.Lines, l => l.Text.Contains($"\"{Invented}\", which is not registered", StringComparison.Ordinal));
    }

    /// <summary>LVS reads a part the mapped generator drew as that part: the lines compare as lines, not as cells that
    /// state another generator's parameters.</summary>
    [Fact]
    public void Lvs_ReadsAMappedGeneratorsCell_AsThePartItDraws()
    {
        var findings = Run("C1-through-line", "MLIN", Invented, offered: true, (p, _, layout) =>
        {
            Assert.Empty(SdlChecker.Verify(p, layout));
            return LvsRun.Run(p.CellDir).Findings;
        });
        Assert.DoesNotContain(findings, f => f.Id == "lvs.property.missing");
    }

    /// <summary>A ground via the technology draws with another generator is still a ground via: its drill is the device,
    /// not copper shorting its pad to ground.</summary>
    [Fact]
    public void Lvs_ReadsAMappedGroundVia_AsAGroundVia()
        => Run("F16-gysel-divider", "VIAGND", InventedGroundVia, offered: true,
               (p, _, layout) => { Assert.Empty(SdlChecker.Verify(p, layout)); return 0; });

    /// <summary>A mapping keyed by something that is not a built-in part's generator replaces nothing, and the technology's
    /// check says so.</summary>
    [Fact]
    public void AKeyThatIsNoBuiltInPart_IsFlagged()
    {
        var tech = new Technology { PartLayouts = new() { ["INVENTED_NO_SUCH_PART"] = Invented, ["MLIN"] = Invented } };
        Assert.Single(TechValidation.Analyze(tech), p => p.Id == TechValidation.Ids.PartLayoutInvalid);
    }
}
