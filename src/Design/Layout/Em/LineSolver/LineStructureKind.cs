namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// PCB transmission-line cross-sections solved by the 2D BEM Line Field Solver.
/// The first values are the original catalog. The rest are the named structures of a
/// field-solver library: layer counts, coatings, coplanar grounds and cut-outs.
/// </summary>
public enum LineStructureKind
{
    SurfaceMicrostrip,
    CoatedMicrostrip,
    EmbeddedMicrostrip,
    EdgeCoupledSurfaceMicrostrip,
    EdgeCoupledCoatedMicrostrip,
    CentredStripline,
    OffsetStripline,
    DualDielectricStripline,
    EdgeCoupledOffsetStripline,
    BroadsideCoupledStripline,
    CoatedCpwg,
    EdgeCoupledCpwg,

    SurfaceMicrostrip1B,
    SurfaceMicrostrip2B,
    CoatedMicrostrip1B,
    CoatedMicrostrip2B,
    DualCoatedMicrostrip1B,
    DualCoatedMicrostrip2B,
    EmbeddedMicrostrip1B1A,
    EmbeddedMicrostrip1B2A,
    EmbeddedMicrostrip1E1B1A,
    EmbeddedMicrostrip1E1B2A,
    EmbeddedMicrostrip2B1A,
    EmbeddedMicrostrip2B2A,
    OffsetStripline1B1A,
    OffsetStripline1B2A,
    OffsetStripline2B1A,
    OffsetStripline2B2A,

    EdgeCoupledSurfaceMicrostrip1B,
    EdgeCoupledSurfaceMicrostrip2B,
    EdgeCoupledCoatedMicrostrip1B,
    EdgeCoupledCoatedMicrostrip2B,
    EdgeCoupledDualCoatedMicrostrip1B,
    EdgeCoupledDualCoatedMicrostrip2B,
    EdgeCoupledEmbeddedMicrostrip1B1A,
    EdgeCoupledEmbeddedMicrostrip1B2A,
    EdgeCoupledEmbeddedMicrostrip1E1B1A,
    EdgeCoupledEmbeddedMicrostrip1E1B2A,
    EdgeCoupledEmbeddedMicrostrip2B1A,
    EdgeCoupledEmbeddedMicrostrip2B2A,
    EdgeCoupledEmbeddedMicrostrip1B1A1R,
    EdgeCoupledEmbeddedMicrostrip1B2A1R,
    EdgeCoupledEmbeddedMicrostrip2B1A1R,
    EdgeCoupledEmbeddedMicrostrip2B2A1R,
    EdgeCoupledOffsetStripline1B1A,
    EdgeCoupledOffsetStripline1B2A,
    EdgeCoupledOffsetStripline2B1A,
    EdgeCoupledOffsetStripline2B2A,
    EdgeCoupledOffsetStripline1B1A1R,
    EdgeCoupledOffsetStripline1B2A1R,
    EdgeCoupledOffsetStripline2B1A1R,
    BroadsideStripline2S,
    BroadsideStripline1E2S,
    BroadsideStripline3S,
    BroadsideStripline1E3S,

    EdgeCoupledSurfaceWithoutGnd1B,
    EdgeCoupledSurfaceWithoutGnd2B,
    EdgeCoupledCoatedWithoutGnd1B,
    EdgeCoupledCoatedWithoutGnd2B,
    EdgeCoupledEmbeddedWithoutGnd1B1A,
    EdgeCoupledEmbeddedWithoutGnd1B2A,
    EdgeCoupledEmbeddedWithoutGnd2B1A,
    BroadsideWithoutGnd2S,

    SurfaceCoplanarStrips1B,
    SurfaceCoplanarStrips2B,
    SurfaceCoplanarStripsWithLowerGnd1B,
    SurfaceCoplanarStripsWithLowerGnd2B,
    SurfaceCoplanarWaveguide1B,
    SurfaceCoplanarWaveguide2B,
    SurfaceCoplanarWaveguideWithLowerGnd1B,
    SurfaceCoplanarWaveguideWithLowerGnd2B,

    CoatedCoplanarStrips1B,
    CoatedCoplanarStrips2B,
    CoatedCoplanarStripsWithLowerGnd1B,
    CoatedCoplanarStripsWithLowerGnd2B,
    DualCoatedCoplanarStripsWithLowerGnd1B,
    DualCoatedCoplanarStripsWithLowerGnd2B,
    CoatedCoplanarWaveguide1B,
    CoatedCoplanarWaveguide2B,
    CoatedCoplanarWaveguideWithLowerGnd1B,
    CoatedCoplanarWaveguideWithLowerGnd2B,
    DualCoatedCoplanarWaveguideWithLowerGnd1B,
    DualCoatedCoplanarWaveguideWithLowerGnd2B,

    EmbeddedCoplanarStrips1B1A,
    EmbeddedCoplanarStrips2B1A,
    EmbeddedCoplanarStripsWithLowerGnd1B1A,
    EmbeddedCoplanarStripsWithLowerGnd2B1A,
    EmbeddedCoplanarWaveguide1B1A,
    EmbeddedCoplanarWaveguide2B1A,
    EmbeddedCoplanarWaveguideWithLowerGnd1B1A,
    EmbeddedCoplanarWaveguideWithLowerGnd2B1A,

    OffsetCoplanarStrips1B1A,
    OffsetCoplanarStrips1B2A,
    OffsetCoplanarStrips2B1A,
    OffsetCoplanarStrips2B2A,
    OffsetCoplanarWaveguide1B1A,
    OffsetCoplanarWaveguide1B2A,
    OffsetCoplanarWaveguide2B1A,
    OffsetCoplanarWaveguide2B2A,

    DiffSurfaceCoplanarStrips1B,
    DiffSurfaceCoplanarStrips2B,
    DiffSurfaceCoplanarStripsWithLowerGnd1B,
    DiffSurfaceCoplanarStripsWithLowerGnd2B,
    DiffSurfaceCoplanarWaveguide1B,
    DiffSurfaceCoplanarWaveguide2B,
    DiffSurfaceCoplanarWaveguideWithLowerGnd1B,
    DiffSurfaceCoplanarWaveguideWithLowerGnd2B,
    DiffCoatedCoplanarStrips1B,
    DiffCoatedCoplanarStrips2B,
    DiffCoatedCoplanarStripsWithLowerGnd1B,
    DiffCoatedCoplanarStripsWithLowerGnd2B,
    DiffDualCoatedCoplanarStripsWithLowerGnd1B,
    DiffDualCoatedCoplanarStripsWithLowerGnd2B,
    DiffCoatedCoplanarWaveguide1B,
    DiffCoatedCoplanarWaveguide2B,
    DiffCoatedCoplanarWaveguideWithLowerGnd1B,
    DiffCoatedCoplanarWaveguideWithLowerGnd2B,
    DiffDualCoatedCoplanarWaveguideWithLowerGnd1B,
    DiffDualCoatedCoplanarWaveguideWithLowerGnd2B,
    DiffEmbeddedCoplanarStrips1B1A,
    DiffEmbeddedCoplanarStrips2B1A,
    DiffEmbeddedCoplanarStripsWithLowerGnd1B1A,
    DiffEmbeddedCoplanarStripsWithLowerGnd2B1A,
    DiffEmbeddedCoplanarWaveguide1B1A,
    DiffEmbeddedCoplanarWaveguide2B1A,
    DiffEmbeddedCoplanarWaveguideWithLowerGnd1B1A,
    DiffEmbeddedCoplanarWaveguideWithLowerGnd2B1A,
    DiffOffsetCoplanarStrips1B1A,
    DiffOffsetCoplanarStrips1B2A,
    DiffOffsetCoplanarStrips2B1A,
    DiffOffsetCoplanarStrips2B2A,
    DiffOffsetCoplanarWaveguide1B1A,
    DiffOffsetCoplanarWaveguide1B2A,
    DiffOffsetCoplanarWaveguide2B1A,
    DiffOffsetCoplanarWaveguide2B2A,

    CoatedCoplanarWithCutoutGround2B,
    CoatedCoplanarWithCutoutGround3B,
    EmbeddedCoplanarWithCutoutGround1B2A,
    OffsetCoplanarWithCutoutGround1B2A,
    OffsetCoplanarWithCutoutGround2B1A,
    OffsetCoplanarWithCutoutGround2B2A,
    DiffCoatedCoplanarWithCutoutGround2B,
    DiffCoatedCoplanarWithCutoutGround3B,
    DiffEmbeddedCoplanarWithCutoutGround1B2A,
    DiffOffsetCoplanarWithCutoutGround1B2A,
    DiffOffsetCoplanarWithCutoutGround2B1A,
    DiffOffsetCoplanarWithCutoutGround2B2A,
}

/// <summary>Groups the structure picker uses, in the order the list shows them.</summary>
public enum LineStructureCategory
{
    SingleEnded,
    Differential,
    DifferentialWithoutGround,
    SurfaceCoplanarSingle,
    CoatedCoplanarSingle,
    EmbeddedCoplanarSingle,
    OffsetCoplanarSingle,
    CoplanarDifferential,
    CutoutSingle,
    CutoutDifferential,
}

/// <summary>Static descriptor telling UI/CLI which geometric dimensions apply to a given structure.</summary>
public sealed record LineStructureInfo(
    LineStructureKind     Kind,
    string                Name,
    string                ShortName,
    LineStructureCategory Category,
    bool                  IsDifferential,
    bool                  HasTopGround,
    bool                  HasCoplanarGround,
    bool                  HasH2,
    bool                  HasH3,
    bool                  HasSecondDielectric,
    bool                  HasThirdDielectric,
    bool                  HasSolderMask,
    double                DefaultTargetOhms,
    string                Description)
{
    public bool HasH4 { get; init; }
    public bool HasFourthDielectric { get; init; }
    public bool HasGroundStrips { get; init; }
    public bool HasBroadsideOffset { get; init; }
    public bool HasCutout { get; init; }
    public bool HasGapDielectric { get; init; }
    public bool HasSecondCoat { get; init; }
    public bool HasCoatC4 { get; init; }
    /// <summary>The structure is coated by definition. The coating switch does not apply.</summary>
    public bool InherentCoat { get; init; }

    /// <summary>Geometry controls this structure needs, in the sample file's order.</summary>
    public string GeometryKeys { get; init; } = "H1,Er1,W1,W2,T1";

    public string CategoryName => Category switch
    {
        LineStructureCategory.SingleEnded => "Single-ended",
        LineStructureCategory.Differential => "Differential",
        LineStructureCategory.DifferentialWithoutGround => "Differential without ground",
        LineStructureCategory.SurfaceCoplanarSingle => "Surface coplanar, single-ended",
        LineStructureCategory.CoatedCoplanarSingle => "Coated coplanar, single-ended",
        LineStructureCategory.EmbeddedCoplanarSingle => "Embedded coplanar, single-ended",
        LineStructureCategory.OffsetCoplanarSingle => "Offset coplanar, single-ended",
        LineStructureCategory.CoplanarDifferential => "Coplanar differential",
        LineStructureCategory.CutoutSingle => "Cut-out ground, single-ended",
        LineStructureCategory.CutoutDifferential => "Cut-out ground, differential",
        _ => Category.ToString(),
    };
}
