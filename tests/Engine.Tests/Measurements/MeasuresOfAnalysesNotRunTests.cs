using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Engine.Tests.Measurements;

/// <summary>
/// A run of some of a bench's analyses (a run verb runs only its own) leaves the measures that read the others, and the
/// measures built on those, unevaluated with one note rather than an error each; a measure naming an analysis the bench
/// does not declare is still an error.
/// </summary>
public class MeasuresOfAnalysesNotRunTests
{
    [Fact]
    public void AMeasureOfAnAnalysisNotRun_IsANote_AndOfAnUndeclaredOne_AnError()
    {
        var (lib, tb) = new CnlReader().Read("x = 1");
        tb.Analyses.Add(new DcAnalysis("DC1"));
        tb.Analyses.Add(new DcAnalysis("SP1"));
        tb.Measurements.Add(new Measurement("S21", "SP1.Converged"));
        tb.Measurements.Add(new Measurement("Twice", "2*S21"));
        tb.Measurements.Add(new Measurement("Typo", "SP2.Converged"));
        var netlist = new Elaborator(lib).Elaborate(tb);
        var dc = new DataSet();
        dc.Add("Converged", new DataCube([], [1.0]));

        var errors = new MeasurementEvaluator(tb, netlist, new Dictionary<string, DataSet> { ["DC1"] = dc }).EvaluateInto(new DataSet());

        Assert.Contains("SP2", Assert.Single(errors));
        Assert.Contains(netlist.Notes, n => n.Contains("S21, Twice (SP1)", StringComparison.Ordinal));
    }
}
