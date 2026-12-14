using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Synthesis.Filters;
using CircuitRF.Core.Systems;
using CircuitRF.Design.Filters;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Synthesis;

/// <summary>
/// Polish (docs/design/filter-synthesis.md §6c) on the tapped hairpin the Filter Designer shows for a 0.1 dB Chebyshev
/// of order 5, 2.2 to 2.6 GHz, on the shipped 20 mil RO4350B with its loss: its worst return loss across the band is
/// at least 3 dB better once polished than as realised.
/// </summary>
public class FilterPolishTests(ITestOutputHelper output)
{
    [Fact]
    public void TheTappedHairpin_MatchesBetterOncePolished()
    {
        var board = new MicrostripSubstrate(0.508e-3, 35e-6, 3.66, 5.8e7, 0.0037);
        var spec = new FilterSpec(FilterResponse.Chebyshev, FilterBand.Bandpass, 5, 2.2e9, 2.6e9, 0.1);
        var realised = new TappedHairpinRealiser().Realise(spec, board);
        var (polished, history) = FilterPolish.Run(spec, realised, board);

        for (int i = 0; i < history.Count; i++)
        {
            var x = history[i].Extraction;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"pass {i}: RL {x.ReturnLossDb:F2} dB, f0 {x.CentreHz / 1e9:F4} GHz, BW {x.BandwidthHz / 1e6:F1} MHz, "
                + $"IL {x.InsertionLossDb:F2} dB, Qu {x.UnloadedQ:F0}"));
            output.WriteLine("  " + string.Join(", ", x.Checks.Skip(4).Select(c => string.Create(CultureInfo.InvariantCulture,
                $"{c.Name} {c.Value:G4}/{c.Target:G4}"))));
            output.WriteLine("  " + string.Join(" ", history[i].Parameters.Where(p => p.Key is "Tap" || p.Key.StartsWith('L')
                || p.Key.StartsWith('S')).Select(p => $"{p.Key}={p.Value}")));
        }
        output.WriteLine(polished.Notes[^1]);
        // Measured: 8.6 dB as realised, 15.5 dB after three passes, against the lossless prototype's 16.4 dB; the tuning
        // after them takes it to every check.
        int Fails(PolishStep h) => h.Extraction.Checks.Count(c => !c.Pass);
        var kept = history.Single(h => ReferenceEquals(h.Parameters, polished.Parameters));
        Assert.Equal(history.Min(Fails), Fails(kept));
        Assert.True(kept.Extraction.ReturnLossDb > history[0].Extraction.ReturnLossDb + 3.0);
    }

    /// <summary>A closed-form realiser, the edge-coupled line, which has no k and Qe curves to re-solve: Polish tunes its own
    /// lengths and gaps on the bench to every check, on 1.6 mm FR-4 kept to a 6 mil process, and every gap stays at or over
    /// that minimum.</summary>
    [Fact]
    public void TheEdgeCoupledLine_IsTunedToEveryCheck_WithinTheBoardsRules()
    {
        var board = new MicrostripSubstrate(1.6e-3, 35e-6, 4.4, 5.8e7, 0.02)
        {
            MinWidthMeters = FilterSynthesisService.StandardPcbMinimum,
            MinSpacingMeters = FilterSynthesisService.StandardPcbMinimum,
        };
        var spec = new FilterSpec(FilterResponse.Chebyshev, FilterBand.Bandpass, 3, 2.35e9, 2.45e9, 0.1);
        var realised = FilterSynthesisService.Realise(new EdgeCoupledRealiser(), spec, board);
        var (polished, history) = FilterPolish.Run(spec, realised, board);
        var kept = history.Single(h => ReferenceEquals(h.Parameters, polished.Parameters)).Extraction;
        output.WriteLine(string.Join(" ", polished.Parameters.Select(p => $"{p.Key}={p.Value}")));
        Assert.Contains(history[0].Extraction.Checks, c => !c.Pass);
        Assert.All(kept.Checks, c => Assert.True(c.Pass, $"{c.Name} {c.Value:G4} against {c.Target:G4}"));
        Assert.Null(FilterSynthesisService.FabRefusal(polished, board));
    }
}

/// <summary>What the Filter Designer offers must be a filter the board can make and a part can hold.</summary>
public class FilterRealismTests
{
    private static readonly MicrostripSubstrate Ro4350 = new(0.508e-3, 35e-6, 3.66, 5.8e7, 0.0037)
    {
        MinWidthMeters = FilterSynthesisService.StandardPcbMinimum,
        MinSpacingMeters = FilterSynthesisService.StandardPcbMinimum,
    };

    /// <summary>On 20 mil RO4350B a coupled-feed hairpin of 4 % at 2.4 GHz needs a feed gap of 0.13 mm, under the board's
    /// 6 mil (0.152 mm) spacing: refused, saying so, rather than offered.</summary>
    [Fact]
    public void ADesignUnderTheBoardsMinimumSpacing_IsRefused()
    {
        var spec = new FilterSpec(FilterResponse.Chebyshev, FilterBand.Bandpass, 3, 2.35e9, 2.45e9, 0.1);
        var ex = Assert.Throws<ParameterRefusalException>(() => FilterSynthesisService.Realise(new HairpinRealiser(), spec, Ro4350));
        Assert.Contains("minimum spacing of 0.152 mm", ex.Message);
    }

    /// <summary>The shorted-stub bandpass declares a via at every stub's end, so the bench and Place ground them.</summary>
    [Fact]
    public void AShortedStubBandpass_GroundsEachStubThroughAVia()
    {
        var spec = new FilterSpec(FilterResponse.Chebyshev, FilterBand.Bandpass, 3, 1.8e9, 3.0e9, 0.1);
        var r = new LadderShortedStubBandpassRealiser().Realise(spec, Ro4350);
        Assert.Equal(6, r.Sites.Count(s => s.Role == "Via"));
    }

    /// <summary>A 4 % lumped bandpass at 2.4 GHz asks for a 79 nH series inductor, which a chip part self-resonates under:
    /// refused, saying so.</summary>
    [Fact]
    public void ALumpedLadderWithValuesNoPartHolds_IsRefused()
    {
        var spec = new FilterSpec(FilterResponse.Chebyshev, FilterBand.Bandpass, 3, 2.35e9, 2.45e9, 0.1);
        Assert.False(new LumpedLadderRealiser().Supports(spec, out string? why));
        Assert.Contains("resonates by itself", why);
    }
}
