using System.Text.Json;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

/// <summary>
/// The line field solver against closed-form references written outside circuitRF
/// (<c>testdata/line-solver/refs.json</c>, from <c>gen_refs.py</c>).
/// </summary>
public class LineFieldSolverTestdataTests
{
    private const double CopperSigma = 5.8e7;

    [Fact]
    public void ThinMicrostrip_MatchesTheCommittedHammerstadJensenReference()
    {
        var refs = Load();
        var line = refs.GetProperty("thinMicrostrip");
        double w = line.GetProperty("wMeters").GetDouble();
        double h = line.GetProperty("hMeters").GetDouble();
        double t = line.GetProperty("tMeters").GetDouble();
        double er = line.GetProperty("er").GetDouble();
        var sub = new DispersiveDielectric(er, 0.004);
        var prob = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w, h, 0.5 * w, h + t), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, h, sub), new DielectricSlab(h, double.PositiveInfinity, DispersiveDielectric.Air)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: null,
            LengthMeters: 0.05);

        var res = CrossSectionBemSolver.Solve(prob, [1e9]);
        double want = line.GetProperty("z0Ohms").GetDouble();
        double tol = line.GetProperty("z0Tolerance").GetDouble();
        double rel = Math.Abs(res.StaticZ0 - want) / want;
        Assert.True(rel < tol, $"Thin microstrip Z0 BEM={res.StaticZ0:F3} vs reference={want:F3} ({rel:P2})");
    }

    [Fact]
    public void CentredStripline_MatchesTheCommittedCohnReference()
    {
        var refs = Load();
        var line = refs.GetProperty("centredStripline");
        double w = line.GetProperty("wMeters").GetDouble();
        double h = line.GetProperty("hMeters").GetDouble();
        double t = line.GetProperty("tMeters").GetDouble();
        double er = line.GetProperty("er").GetDouble();
        double yTop = 2.0 * h + t;
        var prob = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w, h, 0.5 * w, h + t), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, yTop, new DispersiveDielectric(er, 0.004))],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: new CrossSectionPlane(yTop, CopperSigma),
            LengthMeters: 0.05);

        var res = CrossSectionBemSolver.Solve(prob, [1e9]);
        double wantZ = line.GetProperty("z0Ohms").GetDouble();
        double wantE = line.GetProperty("eeff").GetDouble();
        double relZ = Math.Abs(res.StaticZ0 - wantZ) / wantZ;
        double relE = Math.Abs(res.StaticEeff - wantE) / wantE;
        Assert.True(relZ < line.GetProperty("z0Tolerance").GetDouble(),
            $"Stripline Z0 BEM={res.StaticZ0:F3} vs reference={wantZ:F3} ({relZ:P2})");
        Assert.True(relE < line.GetProperty("eeffTolerance").GetDouble(),
            $"Stripline Eeff BEM={res.StaticEeff:F4} vs reference={wantE:F4}");
    }

    private static JsonElement Load()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "testdata", "line-solver")))
            dir = Directory.GetParent(dir)?.FullName;
        Assert.False(string.IsNullOrEmpty(dir));
        string path = Path.Combine(dir!, "testdata", "line-solver", "refs.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static IReadOnlyList<EmPoint> Rect(double x0, double y0, double x1, double y1) =>
        [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
}
