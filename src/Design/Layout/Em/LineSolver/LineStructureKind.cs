namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// Canonical PCB transmission-line cross-section topologies solved by the 2D BEM Line Field Solver.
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
}

/// <summary>Display category for grouping structures in selectors and CLI listings.</summary>
public enum LineStructureCategory
{
    Microstrip,
    Stripline,
    Coplanar,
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
    string                Description);
