using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Cli;
using CircuitRF.Cli.Serve;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;

namespace CircuitRF.Ui.Tests.Cli;

/// <summary><c>line</c>, the Line Calculator with no window, asked through the server an agent calls.</summary>
[Collection(CellStatGlobalsCollection.Name)]
public sealed class LineCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-line-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly InProcessServe _server;

    public LineCliTests() { Directory.CreateDirectory(_root); _server = new InProcessServe(_root); }
    public void Dispose() { _server.Dispose(); try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private JsonNode Ask(JsonObject arguments, int exit = 0)
    {
        string text = _server.Call("line", arguments);
        var document = JsonNode.Parse(text)!;
        Assert.True(document["exitCode"]!.GetValue<int>() == exit, text);
        return document;
    }

    private string At(string name) => Path.Combine(_root, name);

    [Fact]
    public void ItsNumbersAreTheCalculators()
    {
        var line = Ask(new() { ["type"] = "MLIN", ["set"] = new JsonArray("W=0.5mm", "H=0.254mm", "Er=3.66", "F=10GHz", "Shield=1mm", "Finish=enig") })["result"]!["line"]!;
        var e = LineCalcElements.Of(LineCalcPart.Microstrip);
        var values = e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        (values["W"], values["H"], values["Er"], values["F"]) = (0.5e-3, 0.254e-3, 3.66, 10e9);
        var details = LineBoardDetails.Bare with { Shield = 1e-3, Finish = LineFinish.Enig, FinishT = LineFinishes.UsualThickness(LineFinish.Enig) };
        var expected = e.AnalyzeField(new(values), details);
        Assert.Equal(expected.Electrical["Z0"], line["field"]!["electrical"]!["Z0"]!.GetValue<double>(), 6);
        Assert.Equal(e.Analyze(new(values)).Electrical["Z0"], line["formula"]!["electrical"]!["Z0"]!.GetValue<double>(), 6);
        Assert.Contains(line["field"]!["readings"]!.AsArray(), r => r!["label"]!.GetValue<string>() == "Shield height for a 1 % change");
    }

    [Fact]
    public void AnImpedanceGivesTheWidth_AndTheLengthGivenStands()
    {
        var line = Ask(new() { ["type"] = "CoupledMicrostrip", ["target"] = new JsonArray("Zd=100"), ["set"] = new JsonArray("H=0.2mm", "L=5mm") })["result"]!["line"]!;
        Assert.Equal(["W"], line["synthesized"]!.AsObject().Select(p => p.Key));
        Assert.Equal(5e-3, line["line"]!["L"]!.GetValue<double>());
        Assert.InRange(line["field"]!["electrical"]!["Zd"]!.GetValue<double>(), 99.9, 100.1);
    }

    [Fact]
    public void AShieldIsInTheSynthesis_AndTheFormulaSaysItIsNot()
    {
        JsonNode With(string solver) => Ask(new() { ["type"] = "Microstrip", ["target"] = new JsonArray("Z0=50"), ["set"] = new JsonArray("H=0.254mm", "Er=3.66", "Shield=0.3mm"), ["solver"] = solver });
        double Field(JsonNode document) => document["result"]!["line"]!["field"]!["electrical"]!["Z0"]!.GetValue<double>();
        var (field, formula) = (With("field"), With("formula"));
        Assert.InRange(Field(field), 49.95, 50.05);
        Assert.InRange(Field(formula), 35, 45);
        Assert.Empty(field["diagnostics"]!.AsArray());
        Assert.Contains(formula["diagnostics"]!.AsArray(), d => d!["message"]!.GetValue<string>() == LineBoardDetails.FormulaHasNoShield);
    }

    [Fact]
    public void ItsPicturesAndFiles_AreWrittenAndHandedBack()
    {
        var plots = new JsonObject { ["impedance"] = "z.svg", ["next"] = "x.png" };
        var arguments = new JsonObject
        {
            ["type"] = "Microstrip", ["sweep"] = "0:10GHz:5", ["next"] = "auto", ["drawing"] = "d.svg", ["eField"] = "e.png", ["hField"] = "h.pdf", ["arrows"] = true,
            ["plot"] = plots, ["output"] = "line.s2p", ["attachImage"] = true,
        };
        var content = JsonNode.Parse(_server.CallRaw("line", arguments))!["content"]!.AsArray();
        var document = JsonNode.Parse(content[0]!["text"]!.GetValue<string>())!;
        Assert.Equal(4, content.Count(c => c!["type"]!.GetValue<string>() == "image"));      // the pdf comes as a resource
        Assert.Equal(6, document["outputs"]!.AsArray().Count);
        foreach (string name in new[] { "d.svg", "e.png", "h.pdf", "z.svg", "x.png", "line.s2p" }) Assert.True(new FileInfo(At(name)).Length > 500, name);
        Assert.Equal(5, RfCore.TouchstoneIO.ReadFile(At("line.s2p")).FrequencyCount);
        Assert.Equal(4, document["result"]!["line"]!["sweep"]!["rows"]!.AsArray().Count);   // 0 Hz has no impedance
    }

    [Theory]
    [InlineData("Microstrip", "H=1", "unit")]
    [InlineData("Coaxial", "Shield=2mm", "no Shield")]
    [InlineData("Microstrip", "FinishT=3um", "Finish")]
    [InlineData("SLIN", "W=1mm", "OffsetStripline")]
    public void WhatWouldBeIgnored_IsRefused(string type, string set, string says)
    {
        var why = Ask(new() { ["type"] = type, ["set"] = new JsonArray(set) }, exit: 1)["diagnostics"]!.AsArray();
        Assert.Contains(why, d => d!["message"]!.GetValue<string>().Contains(says, StringComparison.Ordinal));
    }

    /// <summary>An agent finds the types and keys by asking, and every flag of the verb is on the tool.</summary>
    [Fact]
    public void ItIsFoundFromTheServer()
    {
        var types = Ask([])["result"]!["line"]!["types"]!.AsArray();
        Assert.Equal(LineCalcElements.All.Count, types.Count);
        var keys = Ask(new() { ["type"] = "Microstrip", ["list"] = true })["result"]!["line"]!;
        Assert.Contains(keys["details"]!.AsArray(), k => k!["key"]!.GetValue<string>() == "Shield");
        Assert.Equal(["field", "formula"], keys["solver"]!.AsArray().Select(k => k!.GetValue<string>()));

        string source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Cli", "LineVerb.cs"));
        var flags = Regex.Matches(source, "case \"(--[a-z-]+)\":").Select(m => m.Groups[1].Value).Where(f => f != "--output").ToList();
        var offered = ToolCatalog.Tools.Single(t => t.Name == "line").Modes.Single().Options.Select(o => o.Cli).ToHashSet();
        Assert.True(flags.Count > 20);
        Assert.DoesNotContain(flags, f => !offered.Contains(f));
        string usage = Regex.Match(source, "UsageText = \"\"\"(.*?)\"\"\";", RegexOptions.Singleline).Groups[1].Value;
        Assert.DoesNotContain(flags, f => !usage.Contains(f));
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "circuitRF.slnx"))) return d.FullName;
        throw new InvalidOperationException("no repo root above the test binaries");
    }
}
