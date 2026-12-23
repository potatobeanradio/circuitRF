using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Tests.Layout.PCells;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// brief S2L-1 gates: the manifest's instance context (gate 1), the instance menu's four states (gate 2, the pure rows; the pictures are
/// UiSnapshot's), and what a plugin is told and what circuitRF refuses before it starts (gate 3, with a Python plugin that echoes
/// <c>hello.context</c>).
/// </summary>
public sealed class PluginInstanceContextTests
{
    // ── gate 1: the manifest ────────────────────────────────────────────────────

    private static string Manifest(int api, string contexts) => $$"""
        {
          "apiVersion": {{api}}, "id": "example.snp-tool", "name": "SnP Tool", "version": "1.0.0",
          "run": { "python": { "entry": "tool.py" } },
          "kind": "action", "contexts": {{contexts}}
        }
        """;

    [Fact]
    public void Gate1_TheObjectFormReads_AndTheStringsOnlyFormReadsAsBefore()
    {
        var (m, d) = PluginManifestReader.Read(Manifest(PluginApi.Instance, """["cell", {"instance": "SnP", "label": "Convert to Lumped Element…"}]"""));
        Assert.True(m is not null, string.Join("; ", d.Select(x => x.Message)));
        Assert.Equal(["cell"], m!.Contexts);
        var one = Assert.Single(m.InstanceContexts);
        Assert.Equal(("SnP", "Convert to Lumped Element…"), (one.Type, one.Label));
        Assert.True(one.Claims("snp"));

        var (old, _) = PluginManifestReader.Read(Manifest(2, """["cell", "layout", "result", "technology"]"""));
        Assert.Equal(["cell", "layout", "result", "technology"], old!.Contexts);
        Assert.Empty(old.InstanceContexts);
        Assert.Equal(5, PluginApi.Max);
    }

    [Fact]
    public void AnInstanceContext_NeedsApiVersion3_AndItsTwoFields()
    {
        var (m, d) = PluginManifestReader.Read(Manifest(2, """[{"instance": "SnP", "label": "x"}]"""));
        Assert.Null(m);
        Assert.Contains(d, x => x.Field.StartsWith("contexts") && x.Message.Contains("apiVersion 3"));

        var (m2, d2) = PluginManifestReader.Read(Manifest(3, """[{"instance": "SnP"}]"""));
        Assert.Null(m2);
        Assert.Contains(d2, x => x.Field == "contexts[0].label");
    }

    [Fact]
    public void AVettedEntry_CanDeclareTheSameContexts()
    {
        const string list = """
            { "schema": 1, "plugins": [ { "id": "example.snp-tool", "name": "SnP Tool", "repo": "https://github.com/example/snp-tool",
              "contexts": [ {"instance": "SnP", "label": "Convert to Lumped Elements…"} ],
              "versions": [ { "version": "1.0.0", "apiVersion": 3, "assets": { "any": { "url": "https://github.com/example/snp-tool/a.zip",
                "sha256": "0000000000000000000000000000000000000000000000000000000000000000" } } } ] } ] }
            """;
        var (index, errors) = PluginIndex.Read(System.Text.Encoding.UTF8.GetBytes(list));
        Assert.True(index is not null, string.Join("; ", errors));
        Assert.Equal("Convert to Lumped Elements…", Assert.Single(Assert.Single(index!.Plugins).Contexts).Label);
    }

    // ── gate 2: the rows ────────────────────────────────────────────────────────

    private static PluginEntry Installed(string id, string name, string label)
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "plugin.json"), Manifest(PluginApi.Instance, $$"""[{"instance": "SnP", "label": "{{label}}"}]""")
            .Replace("example.snp-tool", id).Replace("\"SnP Tool\"", $"\"{name}\""));
        return PluginCatalog.Read(dir, PluginSource.Linked);
    }

    private static PluginIndex Listed(string label = "Convert to Lumped Elements…")
        => new([new PluginIndexEntry("example.vetted", "snp2le", null, null, []) { Contexts = [new PluginInstanceContext("SnP", label)] }]);

    [Fact]
    public void Gate2_NoPluginAndNoVettedEntry_IsNoRowAtAll()
        => Assert.Empty(PluginInstanceMenu.Items("SnP", [], new PluginIndex([]), null));

    [Fact]
    public void Gate2_AVettedEntryNotInstalled_IsDisabledWithTheInstallTip_AndALastRowOpensSettings()
    {
        var rows = PluginInstanceMenu.Items("SnP", [], Listed(), null);
        Assert.Equal(2, rows.Count);
        Assert.Equal(PluginInstanceItemKind.NeedsInstall, rows[0].Kind);
        Assert.False(rows[0].Enabled);
        Assert.Equal("Install the snp2le plugin to convert to lumped elements", rows[0].Tooltip);
        Assert.Equal(PluginInstanceItemKind.Manage, rows[1].Kind);
        Assert.True(rows[1].Enabled);
        Assert.Equal("example.vetted", rows[1].IndexId);
        Assert.Empty(PluginInstanceMenu.Items("Resistor", [], Listed(), null));
    }

    [Fact]
    public void Gate2_AnInstalledClaimant_IsEnabledByItsLabelAlone_AndSeveralNameThePlugin()
    {
        var one = Installed("example.one", "One", "Convert to Lumped Element…");
        var rows = PluginInstanceMenu.Items("SnP", [one], Listed(), null);
        var row = Assert.Single(rows);   // the installed claimant stands in for the vetted offer
        Assert.Equal((PluginInstanceItemKind.Run, "Convert to Lumped Element…", true), (row.Kind, row.Header, row.Enabled));

        var two = Installed("example.two", "Two", "Fit a model…");
        var both = PluginInstanceMenu.Items("SnP", [one, two], new PluginIndex([]), null);
        Assert.Equal(["Convert to Lumped Element… — One", "Fit a model… — Two"], both.Select(r => r.Header));
    }

    [Fact]
    public void Gate2_ACircuitRFRefusal_DisablesTheRowAndIsItsTooltip()
    {
        var row = Assert.Single(PluginInstanceMenu.Items("SnP", [Installed("example.one", "One", "Go…")], new PluginIndex([]), "S1 is a de-embedding block."));
        Assert.False(row.Enabled);
        Assert.Equal("S1 is a de-embedding block.", row.Tooltip);
    }

    // ── gate 3: the context, and the refusals ──────────────────────────────────

    private const string Passive = "# GHz S RI R 50\n1 0.1 0 0.5 0 0.5 0 0.1 0\n2 0.1 0 0.5 0 0.5 0 0.1 0\n";
    private const string Active = "# GHz S RI R 50\n1 0.1 0 2.5 0 0.01 0 0.1 0\n2 0.1 0 2.5 0 0.01 0 0.1 0\n";

    private static string Schematic(string dir, string type, string file, params (string Name, string Value)[] extra)
    {
        var model = new SchematicEditModel();
        var comp = new EditableComponent { InstanceName = "S1", Symbol = type == "Deembed" ? SymbolKind.Deembed : SymbolKind.Snp, X = 0, Y = 0 };
        comp.Parameters.Add(new EditableParameter { Name = "NumPorts", Expression = "2" });
        comp.Parameters.Add(new EditableParameter { Name = "File", Expression = file });
        foreach (var (n, v) in extra) comp.Parameters.Add(new EditableParameter { Name = n, Expression = v });
        model.Components.Add(comp);
        string path = Path.Combine(dir, "bench.csch");
        SchematicPersistence.SaveToFile(path, model, "bench");
        return path;
    }

    [Fact]
    public void Gate3_AnSnpInstance_IsToldItsFilePortsReferenceImpedancesAndReferenceNet()
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "part.s2p"), Passive);
        var r = PluginInstanceTarget.FromFile(Schematic(dir, "SnP", "part.s2p"), "S1", dir);
        Assert.True(r.Ok, r.Refusal);
        var inst = (JsonObject)r.Context!["instance"]!;
        Assert.Equal(("S1", "S1", "SnP"), ((string)inst["name"]!, (string)inst["path"]!, (string)inst["type"]!));
        Assert.Equal(Path.Combine(dir, "bench.csch"), (string)inst["schematic"]!);
        Assert.Equal("part.s2p", (string)inst["parameters"]!["File"]!);
        Assert.Equal(2.0, (double)inst["resolved"]!["NumPorts"]!);
        var snp = (JsonObject)inst["snp"]!;
        Assert.Equal(Path.Combine(dir, "part.s2p"), Path.GetFullPath((string)snp["file"]!));
        Assert.Equal(2, (int)snp["ports"]!);
        Assert.Equal([50.0, 50.0], ((JsonArray)snp["z0"]!).Select(z => (double)z!["re"]!));
        Assert.Null(snp["referenceNet"]);   // a two-port with no reference pin: global ground
    }

    /// <summary>A File is stored against the workspace, and a cell's schematic is folders below it: the file a run reads is the one the plugin gets.</summary>
    [Fact]
    public void ARelativeFile_IsReadAgainstTheWorkspace_NotTheSchematicsFolder()
    {
        string outer = PluginTestKit.NewScratch(), ws = Path.Combine(outer, "ws"), views = Path.Combine(ws, "amp", "schematic");
        Directory.CreateDirectory(views);
        File.WriteAllText(Path.Combine(ws, ".cws"), """{ "FormatVersion": 2, "LibraryRefs": [], "KnownFiles": [] }""");
        File.WriteAllText(Path.Combine(outer, "part.s2p"), Passive);
        var r = PluginInstanceTarget.FromFile(Schematic(views, "SnP", "../part.s2p"), "S1", ws);
        Assert.True(r.Ok, r.Refusal);
        Assert.Equal(Path.Combine(outer, "part.s2p"), Path.GetFullPath((string)r.Context!["instance"]!["snp"]!["file"]!));
    }

    [Theory]
    [InlineData("Deembed", "de-embedding block")]
    [InlineData("offset", "offsets")]
    [InlineData("missing", "cannot be read")]
    [InlineData("active", "active: σ_max = 2.5")]
    public void Gate3_CircuitRFRefusesBeforeAnyPluginStarts(string what, string expected)
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "part.s2p"), what == "active" ? Active : Passive);
        string csch = what switch
        {
            "Deembed" => Schematic(dir, "Deembed", "part.s2p"),
            "offset"  => Schematic(dir, "SnP", "part.s2p", ("SdB_1_1", "0.5")),
            "missing" => Schematic(dir, "SnP", "nothing-here.s2p"),
            _         => Schematic(dir, "SnP", "part.s2p"),
        };
        var r = PluginInstanceTarget.FromFile(csch, "S1", dir);
        Assert.False(r.Ok);
        Assert.Contains(expected, r.Refusal);
    }

    private static PluginEntry EchoPlugin(string claims)
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "plugin.json"), $$"""
            { "apiVersion": 3, "id": "example.echo", "name": "Echo", "version": "1.0.0",
              "run": { "python": { "entry": "echo.py", "requiresPython": ">=3.8" } },
              "kind": "action", "contexts": [ {"instance": "{{claims}}", "label": "Echo…"} ],
              "params": [ { "name": "echo", "label": "Context", "kind": "readout" } ] }
            """);
        File.WriteAllText(Path.Combine(dir, "echo.py"), """
            import json, struct, sys
            def read(n):
                b = b""
                while len(b) < n:
                    c = sys.stdin.buffer.read(n - len(b))
                    if not c: return None
                    b += c
                return b
            def msg():
                h = read(8)
                if h is None: return None
                j, b = struct.unpack("<II", h)
                body = read(j)
                if b: read(b)
                return json.loads(body.decode("utf-8"))
            def send(m):
                d = json.dumps(m).encode("utf-8")
                sys.stdout.buffer.write(struct.pack("<II", len(d), 0) + d); sys.stdout.buffer.flush()
            ctx = None
            while True:
                m = msg()
                if m is None or m.get("type") == "bye": break
                if m["type"] == "hello":
                    ctx = m.get("context"); send({"type": "hello", "apiVersion": 3})
                elif m["type"] == "update":
                    send({"type": "reply", "id": m["id"], "readouts": {"echo": json.dumps(ctx)}, "messages": []})
            """);
        return PluginCatalog.Read(dir, PluginSource.Linked);
    }

    [PythonFact]
    public async Task Gate3_ATestPluginEchoingHelloContext_ReturnsTheFilePortsAndReferenceNet()
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "part.s2p"), Passive);
        string csch = Schematic(dir, "SnP", "part.s2p");
        var entry = EchoPlugin("SnP");
        var request = new PluginHeadlessRequest(new Dictionary<string, string>(), dir) { Instance = csch + "#S1" };
        await using var run = await PluginHeadless.RunAsync(entry, request, PluginTestKit.Allowed(entry, dir));
        Assert.False(run.Failed, string.Join("; ", run.Refusals) + run.Failure?.Sentence);

        var echoed = JsonNode.Parse(run.Reply!.Readouts["echo"]!.GetValue<string>())!;
        var snp = echoed["instance"]!["snp"]!;
        Assert.Equal(Path.Combine(dir, "part.s2p"), Path.GetFullPath((string)snp["file"]!));
        Assert.Equal(2, (int)snp["ports"]!);
        Assert.Null(snp["referenceNet"]);
        Assert.Equal(dir, (string)echoed["workspace"]!);
    }

    [PythonFact]
    public async Task APluginThatDoesNotClaimTheType_AndAnInstanceCircuitRFRefuses_NeverStart()
    {
        string dir = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(dir, "part.s2p"), Passive);
        var entry = EchoPlugin("Deembed");
        var notClaimed = await PluginHeadless.RunAsync(entry, new PluginHeadlessRequest(new Dictionary<string, string>(), dir)
            { Instance = Schematic(dir, "SnP", "part.s2p") + "#S1" }, PluginTestKit.Allowed(entry, dir));
        Assert.Contains("not offered from a SnP instance", Assert.Single(notClaimed.Refusals));
        Assert.Null(notClaimed.StagingDirectory);

        File.WriteAllText(Path.Combine(dir, "part.s2p"), Active);
        var claims = EchoPlugin("SnP");
        var refused = await PluginHeadless.RunAsync(claims, new PluginHeadlessRequest(new Dictionary<string, string>(), dir)
            { Instance = Schematic(dir, "SnP", "part.s2p") + "#S1" }, PluginTestKit.Allowed(claims, dir));
        Assert.Contains("active", Assert.Single(refused.Refusals));
        Assert.Null(refused.StagingDirectory);
    }
}
