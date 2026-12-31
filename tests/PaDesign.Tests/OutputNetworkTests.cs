using System.Text.Json.Nodes;
using CircuitRF.Design.Plugins;

namespace CircuitRF.PaDesign.Tests;

/// <summary>DOH-10 keeps three tests (the third, the host call reading an integer, from DOH-10b); the §8.7, §8.9 and §8.10 tables were checked once and are in
/// brief-doh-10-output-network.md's findings.</summary>
public sealed class OutputNetworkTests
{
    private const double F0 = 1.98e9;

    /// <summary>§8.7's Cshunt table, 100 pF row: the 25 mm main, 10 nF through 0.3 nH and 0.5 Ω, two 90° bias lines of
    /// 30 Ω. Shunt wires retuned with Cshunt and the decoupling branch in series: 0.82 nH; below 1 Ω up to 212 MHz; 27 %
    /// of the shunt current in the 10 nF branch. The feeds sit at the drain, as the note's numbers were taken.</summary>
    [Fact]
    public void BasebandImpedance_CshuntRow_MatchesTheNote()
    {
        var p = new OutputPath
        {
            Name = "main", Mm = 25, Arrangement = Arrangement.ShuntWires, SeriesL = 0.12e-9, Cshunt = 100e-12,
            Decoupling = new Decoupling { AddedL = 0.3e-9, AddedR = 0.5 },
            Bias = new BiasFeed { Lines = 2, Z0 = 30, Degrees = 90, Q = 0 },
        };
        p = p with { ShuntL = p.ResonantShuntL(F0) };
        var r = Baseband.Report(p, F0, feedsAtLead: false);
        Assert.InRange(p.ShuntL * 1e9, 0.81, 0.83);
        Assert.InRange(r.BelowLimitUpTo / 1e6, 210, 214);
        Assert.InRange(100 * r.RfShare, 26, 28);
    }

    /// <summary>§8.9: the 25 mm main's shunt wires carry 3.5 A at average power (80 % of their peak). Four 1.5 mil wires
    /// 2.5 mm long pass 225 °C there (270 °C); six 2 mil wires do not (157 °C). Currents from the evaluator, temperatures
    /// from the temperature host call.</summary>
    [Fact]
    public void ShuntWires_FourThin_FlaggedAtAveragePower()
    {
        double v = 40, pk = 631, lam = TwoWay.Lambda(8), a = TwoWay.ClassicAlpha(8);
        double im = 2 * pk / (1 + a) / v;
        var main = new OutputPath
        {
            Name = "main", Mm = im / 0.5, Arrangement = Arrangement.ShuntWires, Cshunt = 1e-6, Decoupling = new Decoupling { On = false },
            LeadL = 0, QL = 0, Lines = [Element.Line(v / im, 90, F0)],
        };
        main = main with { ShuntL = main.ResonantShuntL(F0) };
        var d = new OutputDesign
        {
            Centre = F0, Main = main, Peaking = new OutputPath { Name = "peaking", LeadL = 0, QL = 0 }, Termination = v * v / 2 / pk, Vdd = v,
            MainPeakCurrent = im, PeakingPeakCurrent = a * im, SpecifiedPeak = pk,
            PeakingDrive = new DriveLaw { Law = ConductionLaw.Linear, TurnOn = 1 / Math.Sqrt(lam), PhaseDeg = 90 },
        };
        var g = Evaluator.Solve(d.Problem(), [F0], Evaluator.Linspace(0.0025, 1, 400));
        var shunt = WireHeat.Currents(d, g, SignalDistribution.ClippedRayleigh(8), pk / lam).Single(c => c.Array == "main shunt");
        Assert.InRange(shunt.AverageRf, 3.3, 3.7);

        JsonObject Wire(int n, double mil) => new()
        {
            ["name"] = $"{n}", ["diameter"] = mil * 25.4e-6, ["length"] = 2.5e-3, ["count"] = (double)n, ["material"] = "Gold",
            ["startC"] = 150.0, ["endC"] = 110.0, ["dc"] = 0.0,
            ["rf"] = new JsonArray(new JsonObject { ["freq"] = F0, ["peak"] = shunt.AverageRf }),
        };
        var r = (JsonArray)ConductorTemperatureCall.Answer(new JsonObject { ["wires"] = new JsonArray(Wire(4, 1.5), Wire(6, 2)) })["wires"]!;
        Assert.InRange((double)r[0]!["tempC"]!, 255, 285);
        Assert.InRange((double)r[1]!["tempC"]!, 150, 170);
    }

    /// <summary>A call built in process: a <c>JsonObject</c> holding an <c>int</c> is a number to the host call, not an
    /// absent key (12 wires were solved as one, a runaway, and an integer startC was refused).</summary>
    [Fact]
    public void TemperatureCall_IntegerIsANumber()
    {
        JsonObject Wire(JsonNode count, JsonNode start) => new()
        {
            ["diameter"] = 50.8e-6, ["length"] = 2.5e-3, ["count"] = count, ["startC"] = start, ["endC"] = 110.0,
            ["rf"] = new JsonArray(new JsonObject { ["freq"] = F0, ["peak"] = 8.0 }),
        };
        var r = (JsonArray)ConductorTemperatureCall.Answer(new JsonObject { ["wires"] = new JsonArray(Wire(12, 150), Wire(12.0, 150.0)) })["wires"]!;
        Assert.Equal("solved", (string?)r[0]!["state"]);
        Assert.Equal((double)r[1]!["tempC"]!, (double)r[0]!["tempC"]!);
    }
}
