using CircuitRF.Core.Design;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// File ▸ Import ▸ Netlist…. Each import is judged by what the drawn cell EXTRACTS to, through the extraction Simulate
/// performs, because a drawing is a circuit only by its geometry.
/// </summary>
public sealed class NetlistImportTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-netlist-import-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private NetlistImportResult Import(string file, string text)
    {
        string path = Path.Combine(_dir, file);
        File.WriteAllText(path, text);
        var read = NetlistImport.Read(path);
        Assert.True(read.Ok, read.Refusal);
        var r = NetlistImport.Import(read, _dir, "Imported");
        foreach (string l in r.Notes) output.WriteLine("note: " + l);
        foreach (string l in r.Warnings) output.WriteLine("warning: " + l);
        Assert.True(r.Ok, r.Refusal);
        return r;
    }

    private (Library Lib, TestBench Tb) Extract(NetlistImportResult r)
    {
        var model = SchematicPersistence.LoadFromFile(r.SchematicPath!).model;
        string cnl = SchematicCircuit.CnlTextOf(model, "tb");
        output.WriteLine(cnl);
        return new CnlReader().Read(cnl, "tb", _dir);
    }

    private static string Nets(IEnumerable<Instance> instances, string name) =>
        string.Join(" ", instances.Single(i => i.InstanceName == name).NetBindings);

    [Fact]
    public void AnNgspiceDeck_BecomesACell_WithItsNetsAndItsSubcircuit()
    {
        var r = Import("amp.cir", """
            Common emitter, resistor loaded
            .include bias.inc
            .param Rload=1k unused=7
            VCC vcc GND 5
            V1 in 0 DC 0.7 AC 1
            R1 vcc OUT {Rload}
            Q1 out in 0 qnpn
            X1 out load pad
            RL load gnd 50
            .model qnpn npn(is=1e-16 bf=100)
            .subckt pad a b
            Ra a m 10
            Cb m Gnd 1p
            Rc m b 10
            .ends
            .ac dec 10 1meg 1g
            .control
            run
            plot v(out)
            .endc
            .end
            R99 is not here
            """.Replace(".include bias.inc\n", ""));

        Assert.Empty(r.Warnings);
        var (lib, tb) = Extract(r);
        Assert.Equal(["Q1", "R1", "RL", "V1", "VCC", "X1"], tb.Instances.Select(i => i.InstanceName).Order(StringComparer.Ordinal));
        Assert.Equal("vcc 0", Nets(tb.Instances, "VCC"));
        Assert.Equal(["OUT", "vcc"], tb.Instances.Single(i => i.InstanceName == "R1").NetBindings.Order(StringComparer.Ordinal));
        Assert.StartsWith("OUT in 0", Nets(tb.Instances, "Q1"));
        Assert.Equal("1", tb.Instances.Single(i => i.InstanceName == "V1").Overrides.Single(o => o.Name == "AcMag").Expression);
        Assert.Equal("Rload", Assert.Single(tb.GlobalVariables).Name);
        var pad = Assert.Single(lib.Cells);
        Assert.Equal(3, pad.Instances.Count);
        Assert.Contains("0", pad.Instances.Single(i => i.InstanceName == "Cb").NetBindings);
        Assert.True(Directory.Exists(Path.Combine(_dir, "Imported_parts", "pad")));
    }

    [Fact]
    public void AComponentNotRecognised_IsAPlaceholderOnItsNets_AndAWarning()
    {
        var r = Import("odd.sp", """
            * parts circuitRF has no component for
            V1 in 0 1
            R1 in a 50
            X1 a b 0 MYSTERY gain=3
            M1 b in 0 0 nmystery W=1u L=1u
            U1 a b 0 urc1
            R2 b 0 50
            .model nmystery nmos(level=54)
            .end
            """);

        Assert.Contains(r.Warnings, w => w.StartsWith("X1 ", StringComparison.Ordinal) && w.Contains("MYSTERY"));
        Assert.Contains(r.Warnings, w => w.StartsWith("M1 ", StringComparison.Ordinal));
        Assert.Contains(r.Warnings, w => w.Contains("line 6") && w.Contains("U1"));
        Assert.Equal(3, r.Warnings.Count);
        // Drawn on the line's own nets, in order; a symbol and nothing else, so nothing simulates as though it were whole.
        var model = SchematicPersistence.LoadFromFile(r.SchematicPath!).model;
        Assert.Equal("../../Imported_parts/MYSTERY", model.Components.Single(c => c.InstanceName == "X1").CellRef);
        string cell = Path.Combine(_dir, "Imported_parts", "MYSTERY");
        Assert.NotNull(CellFolder.ResolvePrimary(cell, ViewType.Symbol).ResolvedName);
        Assert.Null(CellFolder.ResolvePrimary(cell, ViewType.Schematic).ResolvedName);
        string? refused = SchematicCircuit.ExtractFile(r.SchematicPath!).Extracted.RunRefusal;
        Assert.Contains("X1", refused);
        Assert.Contains("M1", refused);
    }

    [Fact]
    public void ADecksSParameterPorts_AreTerms()
    {
        var (_, tb) = Extract(Import("sp.cir", """
            * two ports
            V1 in 0 DC 0 AC 1 portnum 1 z0 75
            R1 in out 50
            V2 out 0 DC 0 AC 1 portnum 2
            .sp lin 11 1g 2g
            .end
            """));
        string Of(string name, string key) => tb.Instances.Single(i => i.InstanceName == name).Overrides.Single(o => o.Name == key).Expression;
        Assert.All(["V1", "V2"], n => Assert.Equal("Port", tb.Instances.Single(i => i.InstanceName == n).Reference));
        Assert.DoesNotContain(tb.Analyses, a => a is SParameterAnalysis);
        Assert.Equal(("1", "75", "2", "50"), (Of("V1", "Num"), Of("V1", "Z"), Of("V2", "Num"), Of("V2", "Z")));
    }

    [Fact]
    public void ACnl_BecomesACell_WithACellPerDefinition()
    {
        var r = Import("bench.cnl", """
            define Pad ( a b )
            parameters Rs=10 Ohm
            k = 2
            R:R1 a m R=Rs*k
            R:R2 m b R=Rs
            C:C1 m 0 C=1 pF
            end Pad
            Port:P1 n1 0 Num=1 Z=50 Ohm
            Pad:X1 n1 n2 Rs=5 Ohm
            Nonesuch:Z1 n1 n2
            Port:P2 n2 0 Num=2 Z=50 Ohm
            analysis SP1 type=sparam start=1 GHz stop=2 GHz npts=3
            """);
        Assert.StartsWith("Z1 ", Assert.Single(r.Warnings));

        // the same bench without the part nobody knows: whole, so it extracts to what was written
        Directory.Delete(Path.Combine(_dir, "Imported"), true);
        Directory.Delete(Path.Combine(_dir, "Imported_parts"), true);
        r = Import("whole.cnl", File.ReadAllText(Path.Combine(_dir, "bench.cnl")).Replace("Nonesuch:Z1 n1 n2\n", ""));
        Assert.Empty(r.Warnings);
        var (lib, tb) = Extract(r);
        Assert.Equal("n1 n2", Nets(tb.Instances, "X1"));
        Assert.Equal("SP1", Assert.Single(tb.Analyses).Name);
        var pad = Assert.Single(lib.Cells);
        Assert.Equal(["a", "b"], pad.Ports);
        Assert.Equal("Rs", Assert.Single(pad.Parameters).Name);
        Assert.Equal("k", Assert.Single(pad.Variables).Name);
        Assert.Equal(3, pad.Instances.Count);
    }

    [Fact]
    public void ADefineEndNetlist_IsReadByItsContent()
    {
        var r = Import("export.net", """
            ; top level design
            Options ResourceUsage=yes
            define Tee ( 1 2 )
            L:L1 1 m L=1 nH
            C:C1 m 0 C=2 pF
            L:L2 m 2 L=1 nH
            end Tee
            Port:Term1 in 0 Num=1 Z=50 Ohm
            Tee:X1 in out
            V_Mystery:SRC1 out 0 V=1
            Port:Term2 out 0 Num=2 Z=50 Ohm
            """);
        Assert.StartsWith("SRC1 ", Assert.Single(r.Warnings));
        Assert.True(File.Exists(Path.Combine(_dir, "Imported_parts", "Tee", "schematic", "Tee.csch")));
    }

    [Theory]
    [InlineData("x.scs", "simulator lang=other\nR1 (a b) resistor r=1k\nC1 (b 0) capacitor c=1p\n")]
    [InlineData("x.txt", "Dear all,\n\nthe meeting is on Tuesday.\n")]
    public void AFileThatIsNoNetlistReadHere_IsRefused(string file, string text)
    {
        string path = Path.Combine(_dir, file);
        File.WriteAllText(path, text);
        Assert.NotNull(NetlistImport.Read(path).Refusal);
    }

    [Fact]
    public void AFileOfDefinitionsAlone_IsALibrary_AndItsUnknownPartsAreOffered()
    {
        string path = Path.Combine(_dir, "parts.lib");
        File.WriteAllText(path, """
            .param rx=3
            .subckt good a b
            R1 a b {rx}
            .ends
            .subckt odd a b
            R1 a m 1
            X1 m b NOTHERE
            .ends
            """);
        Assert.Equal(NetlistFileKind.SpiceLibrary, NetlistImport.Read(path).Kind);
        Assert.Equal(["good"], SpiceCellImport.Scan(path).Supported.Select(c => c.Name));
        var scan = SpiceCellImport.Scan(path, placeholders: true);
        Assert.Equal(["good", "odd"], scan.Supported.Select(c => c.Name));

        // a .param the part reads is a VAR of its cell
        var made = SpiceCellImport.Write(_dir, "good", scan.Supported[0], scan, path);
        var model = SchematicPersistence.LoadFromFile(made.SchematicPath).model;
        Assert.Equal("rx", model.Components.Single(c => c.Symbol == SymbolKind.Var).Parameters.Single().Name);
    }
}
