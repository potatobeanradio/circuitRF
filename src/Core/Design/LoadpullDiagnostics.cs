using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Design;

/// <summary>The refusals of a loadpull's written grid and of a pursuit's start, as coded diagnostics.</summary>
public static class LoadpullDiagnostics
{
    public static Diagnostic GridMalformed(string grid) => Diagnostic.Create(
        "loadpull.grid.malformed", DiagnosticSeverity.Error,
        "Grid={grid} is not a grid. Write rect(R=2:0.5:6,X=-4:0.5:4), start:step:stop in Ω, or smith(Z0=5,C=4+j*1,R=0.6,N=13).", ("grid", grid));

    public static Diagnostic GridTooMany(string grid, int most) => Diagnostic.Create(
        "loadpull.grid.too-many", DiagnosticSeverity.Error,
        "Grid={grid} has more than {most} loads.", ("grid", grid), ("most", most));

    public static Diagnostic GridEmpty(string grid) => Diagnostic.Create(
        "loadpull.grid.empty", DiagnosticSeverity.Error,
        "Grid={grid} has no load with a positive resistance.", ("grid", grid));

    public static Diagnostic StartNotImpedance(string analysis, string start) => Diagnostic.Create(
        "loadpull.pursuit.start-not-impedance", DiagnosticSeverity.Error,
        "LoadpullPursuitAnalysis '{analysis}': Zstart={start} is not an impedance.", ("analysis", analysis), ("start", start));

    public static Diagnostic StartResistance(string analysis) => Diagnostic.Create(
        "loadpull.pursuit.start-resistance", DiagnosticSeverity.Error,
        "LoadpullPursuitAnalysis '{analysis}': Zstart needs a resistance above 0.", ("analysis", analysis));
}

/// <summary>A written grid that was refused, carrying its <see cref="Diagnostic"/>.</summary>
public sealed class LoadpullGridException(Diagnostic diagnostic) : FormatException(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>A pursuit's start that was refused, carrying its <see cref="Diagnostic"/>.</summary>
public sealed class LoadpullRefusalException(Diagnostic diagnostic) : InvalidOperationException(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}
