using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using Xunit;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary>A source an envelope run accepts and does not play is named in a warning; one it plays, or that never moves, is not.</summary>
public sealed class EnvelopeIgnoredSourcesTests
{
    [Theory]
    [InlineData("V_Expr:VX x 0 Expr=\"21.2*sin(2*pi*50*time)\"", "envelope.source.waveform-held")]
    [InlineData("V_Expr:VX x 0 Expr=\"sin(2*pi*512e3*time)\"", "envelope.source.waveform-held")]     // in step with an even sampling
    [InlineData("I_Pulse:VX x 0 I1=0 I2=1 Delay=3m Width=1n", "envelope.source.waveform-held")]      // between two samples
    [InlineData("V_1Tone:VX x 0 Freq=50 V=21.2", "envelope.tone.slow-ignored")]
    [InlineData("V_1Tone:VX x 0 Freq=500e6 V=1", "envelope.tone.ignored")]
    [InlineData("V_1Tone:VX x 0 Freq=868e6 V=1", null)]                                             // the carrier's own frequency
    [InlineData("V_1Tone:VX x 0 Freq=1736e6 V=1", null)]                                            // its second harmonic
    [InlineData("V_Expr:VX x 0 Expr=\"5\"", null)]
    [InlineData("Vdc:VX x 0 Vdc=5", null)]
    public void ASourceTheRunDoesNotPlay_IsNamed(string source, string? code)
    {
        var (lib, tb) = new CnlReader().Read($"""
            MOD_Source:S1 in 0 Fc=868e6 Pavg=10 Z=50 Record=0.1 Carrier[1]="ANALOG;Kind=AM;Tones=50Hz;Depth=0.5;Off=0;P=0"
            IProbe:IP1 in out
            R:RL out 0 R=50
            {source}
            R:RX x 0 R=50
            analysis ENV1 type=env Accuracy=draft MaxHarm=2 Segments=1 Warmup=0 Stop=0.02
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var plan = EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), nl.ResolvedGlobals);

        var found = EnvelopeIgnoredSources.Find(plan, nl);
        Assert.Equal(code, found.SingleOrDefault().Warning?.Id);

        EnvelopeRunner.Run(plan, () => nl);
        Assert.Equal(code is not null, nl.Warnings.Any(w => w.Contains("'VX'")));
    }
}
