using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>Why a part or a value of a VACASK deck has no circuitRF form, as coded diagnostics. Each is a clause: the statement it was
/// found in names the part and finishes the sentence.</summary>
internal static class VacaskImportDiagnostics
{
    private static Diagnostic Of(string id, string template, params (string Name, object? Value)[] args) =>
        Diagnostic.Create("vacask.import." + id, DiagnosticSeverity.Warning, template, args);

    public static Diagnostic TextNotNumber(string text) => Of("text-not-number", "\"{text}\" is text where a number is needed", ("text", text));
    public static Diagnostic NoPart(string device) => Of("no-part", "circuitRF has no part for the VACASK device '{device}'", ("device", device));
    public static Diagnostic Undefined(string name) => Of("undefined", "nothing in the file defines '{name}'", ("name", name));
    public static Diagnostic CallNets(int nets, string cell, int ports) => Of("call-nets", "it connects {nets} nets to '{cell}', which has {ports} terminals", ("nets", nets), ("cell", cell), ("ports", ports));
    public static Diagnostic DeviceNets(int nets, string device, string allowed) => Of("device-nets", "it connects {nets} net(s) where a '{device}' has {allowed}", ("nets", nets), ("device", device), ("allowed", allowed));
    public static Diagnostic SourceNets(int nets) => Of("source-nets", "it connects {nets} net(s) where a source has 2", ("nets", nets));
    public static Diagnostic NoValue() => Of("no-value", "it states no value");
    public static Diagnostic InternalControl(string node) => Of("internal-control", "it is controlled by the internal quantity '{node}'", ("node", node));
    public static Diagnostic CouplesOther(string name) => Of("couples-other", "it couples '{name}', which is not an inductor beside it", ("name", name));
    public static Diagnostic CurrentNotBeside(string name) => Of("current-not-beside", "it reads the current of '{name}', which is not beside it", ("name", name));
    public static Diagnostic CurrentNotSource(string name) => Of("current-not-source", "it reads the current of '{name}', which is not a voltage source", ("name", name));
    public static Diagnostic NoModel(string device) => Of("no-model", "it names the device '{device}' and no model of it", ("device", device));
    public static Diagnostic Polarity(string type) => Of("polarity", "its model's type, {type}, is neither 1 nor -1", ("type", type));
    public static Diagnostic WaveformType(string type) => Of("waveform-type", "its waveform type \"{type}\" is not one VACASK's documentation lists", ("type", type));
    public static Diagnostic NoPoints() => Of("no-points", "its \"pwl\" waveform has no points");
    public static Diagnostic PointsComputed() => Of("points-computed", "its points are worked out by an expression");
    public static Diagnostic PointValue(string text) => Of("point-value", "its waveform reads '{text}', which has no value here", ("text", text));
    public static Diagnostic PointsUnread() => Of("points-unread", "its points were not read");
    public static Diagnostic PointPairs() => Of("point-pairs", "its points are not at least two pairs");
    public static Diagnostic RepeatShifted() => Of("repeat-shifted", "its waveform repeats and starts late or part-way through, which circuitRF's repeating PWL does not");
    public static Diagnostic VerilogA() => Of("verilog-a", "it is written in Verilog-A inside the deck");
    public static Diagnostic NotElectrical() => Of("not-electrical", "it is not an electrical source");
    public static Diagnostic VoltageDerivative() => Of("voltage-derivative", "it holds a voltage at a time derivative");
    public static Diagnostic DdtInside() => Of("ddt-inside", "it uses ddt() inside a larger expression");
    public static Diagnostic Equation() => Of("equation", "its expression could not be read");
    public static Diagnostic Missing(string token) => Of("missing", "'{token}' is missing", ("token", token));
    public static Diagnostic MissingBefore(string token, string next) => Of("missing-before", "'{token}' is missing before '{next}'", ("token", token), ("next", next));
    public static Diagnostic ChoosesText() => Of("chooses-text", "a condition chooses between texts");
    public static Diagnostic Bitwise(string op) => Of("bitwise", "the bitwise operator '{op}' has no circuitRF form", ("op", op));
    public static Diagnostic VectorElement() => Of("vector-element", "it takes one element out of a vector");
    public static Diagnostic EndsEarly() => Of("ends-early", "it ends where a value is needed");
    public static Diagnostic Vector() => Of("vector", "it is a vector");
    public static Diagnostic NotAValue(string text) => Of("not-a-value", "'{text}' is where a value is needed", ("text", text));
    public static Diagnostic ReadsCircuit(string function) => Of("reads-circuit", "'{function}()' reads the circuit outside a behavioural source", ("function", function));
    public static Diagnostic NamesNothing(string function) => Of("names-nothing", "'{function}()' does not name a node or a source", ("function", function));
    public static Diagnostic NoFunction(string function) => Of("no-function", "'{function}()' has no circuitRF form", ("function", function));
    public static Diagnostic NamesTooMany(string function, int count) => Of("names-too-many", "'{function}()' names {count} of them", ("function", function), ("count", count));
}
