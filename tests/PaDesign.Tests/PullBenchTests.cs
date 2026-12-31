using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Tests;

/// <summary>A load-pull bench holds one device at the plane asked for, and nothing of the other one but its leads.</summary>
public sealed class PullBenchTests
{
    private static readonly string Design = Convert.ToBase64String(Encoding.UTF8.GetBytes(new JsonObject
    {
        ["Arrays"] = new JsonArray([.. new[] { "MG1", "MD1", "PG1", "PD1" }.Select(n => new JsonObject { ["Name"] = n })]),
    }.ToJsonString())).TrimEnd('=');

    private static readonly string Drive = $"""
        define DA_die_main (G D)
          R:R1 G D R=1
        end DA_die_main
        define DA_die_peak (G D)
          R:R1 G D R=2
        end DA_die_peak
        define DA_pkg (IN_M IN_P OUT_M OUT_P)
          parameters F=2.14e9 Heat=1
          Package:PKG1 IN_M IN_P OUT_M OUT_P 0 gim gip dim dip si Package=TEST
          DA_die_main:XM1 gm dm F=F Heat=Heat
          DA_die_peak:XP1 gp dp F=F Heat=Heat
          wBond:W1 gm gim dm dim gp gip dp dip Design={Design}
        end DA_pkg
        define DA_boardamp (RF OUT VDD VGM VGP)
          DA_pkg:XP RF RF OUT OUT F=F Heat=Heat
        end DA_boardamp
        Vdd=48
        Vg_main=-2.6
        Vg_peak=-5
        Vdc:VD vdd 0 Vdc=Vdd
        DA_boardamp:X1 rf out vdd vgm vgp Heat=0
        """;

    [Theory]
    [InlineData(PullPlane.Die), InlineData(PullPlane.Package)]
    public void ADevicePulledAtAPlane_StandsThereAlone_WithItsOwnBias(PullPlane plane)
    {
        Complex[] z = [new(5, 1), new(1, 2), new(1, 3)];
        string bench = PullBench.Bench(Drive, new PullSpec("DA", "peak", plane, [new PullTerms(2.14e9, z, z)], 3, "rect(R=1:1:3,X=0)", 20, 45));

        Assert.Contains("DA_die_peak:", bench);
        Assert.DoesNotContain("DA_die_main", bench);
        Assert.Matches(@"(?m)^Tuner:Source g .*Vbias=Vg_peak\b", bench);
        Assert.Matches(@"(?m)^Tuner:Load d ", bench);
        Assert.Equal(plane == PullPlane.Package, bench.Contains("Package=TEST", StringComparison.Ordinal));
        if (plane == PullPlane.Die) return;

        var wires = Regex.Match(bench, @"wBond:W1 (.*) Design=(\S+)");
        Assert.Equal("gp gip dp dip", wires.Groups[1].Value);
        string of = wires.Groups[2].Value;
        var arrays = JsonNode.Parse(Convert.FromBase64String(of.PadRight((of.Length + 3) / 4 * 4, '=')))!["Arrays"]!.AsArray();
        Assert.Equal(["PG1", "PD1"], arrays.Select(a => (string)a!["Name"]!));
    }
}
