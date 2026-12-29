using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Tests.Expressions;

public sealed class NarrowDualTests
{
    /// <summary>An equation of few variables is evaluated in a narrower dual number. It says what the wide one says, to the bit, for every operation.</summary>
    [Fact]
    public void TheNarrowDual_SaysWhatTheWideOneSays_ToTheBit()
    {
        const string eq = "a*tanh(x+b*y)*ln(1+exp(x/a))/(1+z^2)^1.5 - sqrt(abs(y)+a)*sin(x)*cos(z) + min(x,y)*max(y,z) - (-x)*(y+2)^b";
        var e = CompiledSddExpr.CompileNamed(Parser.Parse(eq), ["x", "y", "z"], new Dictionary<string, double> { ["a"] = 0.37, ["b"] = 1.9 }, "m");
        var grad = new double[3];
        foreach (double[] at in new[] { new[] { 0.3, 1.7, -0.2 }, [-2.5, 28, 0.4], [4.1, 0.01, 3], [0, 5, 0] })
        {
            var (value, wide) = e.EvalDual(at, [], "m");
            Assert.Equal(value, e.EvalDualInto(at, grad, "m"));
            Assert.Equal(wide, grad);
        }
    }
}
