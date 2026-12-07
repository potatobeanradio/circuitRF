using Xunit;
using Xunit.Sdk;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary><see cref="JsonClose"/> forgives round-off and nothing else: a number, in a value or inside a string, a key or
/// a word that differs beyond it is a failure.</summary>
public sealed class JsonCloseTests
{
    [Fact]
    public void RoundOffPasses_ARealDifferenceFails()
    {
        JsonClose.Equal("""{"DeltaS":4.375842453631082E-05,"V":"R=12.5 Ohm"}""", """{"DeltaS":4.37584245362968E-05,"V":"R=12.500000000001 Ohm"}""");
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"DeltaS":4.3758E-05}""", """{"DeltaS":4.3759E-05}"""));
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"V":"R=12.5 Ohm"}""", """{"V":"R=12.6 Ohm"}"""));
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"V":"R=12.5 Ohm"}""", """{"V":"L=12.5 Ohm"}"""));
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"A":1}""", """{"B":1}"""));
        // An error measure near zero: round-off in its own digits passes, a real change does not.
        JsonClose.Equal("""{"LeaveOneOut":1.2796739756264255E-12}""", """{"LeaveOneOut":1.2798455681659165E-12}""", errors: ["LeaveOneOut"]);
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"LeaveOneOut":1e-12}""", """{"LeaveOneOut":1e-6}""", errors: ["LeaveOneOut"]));
        // A coefficient vector against its largest term: a near-zero term's round-off passes, a real change does not.
        JsonClose.Equal("""{"C":[374.99929096041024,-0.0005462492135279717,0.624991172664012]}""",
                        """{"C":[374.99929096041024,-0.0005462548436980796,0.624991172664012]}""");
        Assert.Throws<TrueException>(() => JsonClose.Equal("""{"C":[375,-0.0005,0.625]}""", """{"C":[375,-0.0005,0.626]}"""));
    }
}
