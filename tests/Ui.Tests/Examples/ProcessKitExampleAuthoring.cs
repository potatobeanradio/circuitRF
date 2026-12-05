// ================================================================
//  ProcessKitExampleAuthoring.cs — the Process Kit example (brief-pk-8 R-pk8-1), BUILT with the functions File ▸ New ▸
//  Process Kit, Model Composer, Export to Library, New Workspace and Update Layout call rather than written as JSON.
//  Skipped unless CRF_AUTHOR_PROCESS_KIT=1, because it WRITES examples/Process Kit (the folder is replaced; the README and
//  the invented design manual are kept). It is kept so the example can be rebuilt after a format change, and so the steps
//  its README describes are the ones that produced the files.
//
//  The steps, in the order the method takes them (`reference process-kits`):
//    the delivery (the invented manual, and the transistor's measurements simulated from a known device) ▸ New Workspace ▸
//    New Process Kit in it, from the shipped GaAs technology ▸ the process fields: layers, rules, Sources, Stated,
//    UncheckedRules, Devices ▸ the transistor: New, three imports, the settings, Fit all, Export, Validate ▸ Export to
//    Library ▸ the workspace on the kit ▸ the stage and its benches, drawn from their netlists ▸ Update Layout.
// ================================================================

using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Modeling;
using Kits = CircuitRF.Design.ProcessKits.ProcessKits;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Tests.Em3d;
using CircuitRF.Ui.Tests.ProcessKits;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class ProcessKitExampleAuthoring(ITestOutputHelper output)
{
    public const string Folder = "Process Kit";
    public const string Kit = "ExampleGaAs";
    public const string Device = "FET-A";
    public const string Fit = "fits/fet-a_4x50.cmc";
    public const string Model = "models/fet-a.cmodel";
    public const string Measurements = "delivery/measurements";
    /// <summary>The export's provenance timestamp, fixed so a rebuild writes the same bytes.</summary>
    public const string Created = "2026-12-05T00:00:00Z";

    public sealed class AuthorFactAttribute : FactAttribute
    {
        public AuthorFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CRF_AUTHOR_PROCESS_KIT") != "1")
                Skip = "re-builds examples/Process Kit only with CRF_AUTHOR_PROCESS_KIT=1";
        }
    }

    public const string Amp = "Amp";
    public const string Bench = "Amp Bench";
    public const string Loadpull = "FET Loadpull";

    /// <summary>The files kept across a rebuild, with everything in <c>pictures/</c>: written by hand, not by the steps.</summary>
    private static readonly string[] HandWritten = ["README.md", "delivery/design-manual.md"];

    [AuthorFact]
    public void BuildTheWorkspace()
    {
        string examples = Path.Combine(PalaceBackendTests.RepoRoot(), "examples");
        string ws = Path.Combine(examples, Folder);
        var kept = HandWritten.Select(f => Path.Combine(ws, f)).Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        if (Directory.Exists(Path.Combine(ws, "pictures")))
            foreach (string f in Directory.GetFiles(Path.Combine(ws, "pictures"))) kept[f] = File.ReadAllBytes(f);
        if (Directory.Exists(ws)) Directory.Delete(ws, true);

        WorkspaceCreate.Create(examples, Folder, null);
        foreach (var (file, text) in kept)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, text);
        }
        // The workspace ignores *.npy, which is right for results; a Model Composer document's cache holds its fit.
        File.AppendAllText(Path.Combine(ws, ".gitignore"),
            "\n# The Process Kit example ships its Model Composer document's cache, which holds the fit.\n!**/*.cmc-cache/**\n");

        // The delivery: the transistor's measurements, as a foundry ships them.
        var files = SyntheticPhemt.WriteMeasurements(Path.Combine(ws, Measurements));

        // File ▸ New ▸ Process Kit, from the shipped GaAs technology; then the process fields.
        var made = Kits.Create(Path.Combine(ws, Kit), Kit, "mmic-GaAs_2LM_100um");
        var tech = ProcessTechnology();
        TechPersistence.SaveToFile(made.CtechPath, tech);

        // The transistor: fitted, exported, validated, and recorded in the device.
        var result = FitDevice(made.KitDir, files);
        Assert.True(result.Passed, string.Join("\n", result.Lines));
        var fet = tech.Devices!.Single(d => d.Name == Device);
        fet.Model = Model;
        fet.FitData = [$"../{Measurements}/{files.Dc}", $"../{Measurements}/{files.S}"];
        fet.ValidationData = [$"../{Measurements}/{files.Sweep}"];
        fet.Description = Describe(result);
        TechPersistence.SaveToFile(made.CtechPath, tech);

        // Export to Library: the device a schematic places.
        var source = ModelCellFromModel.Open(Path.Combine(made.KitDir, Model), out string? why) ?? throw new InvalidOperationException(why);
        using (var staged = ModelCellFromModel.Stage(source))
            Assert.True(ModelLibraryExport.Export(staged.CellDir, new ExportOptions
            {
                LibraryDir = made.KitDir, Category = Kits.DevicesCategory, PartNumber = Device,
            }).Succeeded);

        // The workspace on the kit: its technology the kit's, the kit's devices a part library.
        string cwsPath = Path.Combine(ws, ".cws");
        var cws = WorkspacePersistence.LoadFromFile(cwsPath);
        Kits.ApplyTo(cws, ws, made.KitDir, out var notes);
        Assert.Empty(notes);
        WorkspacePersistence.SaveToFileAtomic(cwsPath, cws);

        BuildAmp(ws, tech, made.CtechPath);
        Draw(ws, Bench, BenchNetlist);
        Draw(ws, Loadpull, LoadpullNetlist);
        File.WriteAllText(Path.Combine(ws, Loadpull, "schematic", "load_grid.gam"), LoadGrid());
    }

    // ── The process ───────────────────────────────────────────────────────────

    /// <summary>
    /// The invented process (<see cref="InventedProcess.WithManual"/>) as the example ships it: the shipped technology's own
    /// rules renamed to the manual's rule numbers, every value sourced to the invented design manual in <c>delivery/</c>, the
    /// derived values the manual states — each one agreeing — and the one transistor family, FET-A, at the size it was
    /// measured.
    /// </summary>
    internal static Technology ProcessTechnology()
    {
        var tech = InventedProcess.WithManual();
        tech.Name = Kit;
        foreach (var (from, to) in new[] { ("Metal1 Min Width", "M1.1"), ("Metal1 Min Spacing", "M1.2"), ("Metal2 Min Width", "M2.1"),
                                           ("Metal2 Min Spacing", "M2.2"), ("Resistor Min Width", "TF.1"), ("Resistor Min Spacing", "TF.4") })
            foreach (var r in tech.DrcRules.Where(r => r.Name == from)) r.Name = to;
        // The example's backside via is round, as Update Layout draws a ground via: BV.1 fixes its diameter, the kit states it
        // as the technology's default via, and the pad is the via with BV.2's Metal1 margin. (A rectangular via cannot be
        // drawn by Update Layout — a via shape is a disc — so the shared invented process's 20 × 40 via is not this one's.)
        var backVia = tech.DrcRules.First(r => r.Name == "BV.1").Layer;
        tech.DrcRules.RemoveAll(r => r.Name == "BV.1");
        long um = InventedProcess.Um(1);
        // A round via is a polygon once drawn, narrower across its flats than its diameter: the rule bounds both.
        tech.DrcRules.Add(new() { Name = "BV.1", Kind = DrcRuleKind.MinWidth, Layer = backVia, ValueDbu = 36 * um });
        tech.DrcRules.Add(new() { Name = "BV.1", Kind = DrcRuleKind.MaxWidth, Layer = backVia, ValueDbu = 40 * um });
        tech.UncheckedRules!.RemoveAll(r => r.Name == "BV.4");
        tech.DefaultViaDrillDbu = 40 * um;
        tech.DefaultViaPadDbu = 56 * um;
        // The copied technology's generic metals that no layer of this process is made of.
        tech.Materials.RemoveAll(m => m.Name is "Aluminium" or "Copper" or "Silver");
        tech.Stated =
        [
            new() { Name = "MIM density",    Quantity = "CapacitanceDensity", Of = "MIM Dielectric", Value = 301,     Unit = "pF/mm2" },
            new() { Name = "Resistor sheet", Quantity = "SheetResistance",    Of = "Resistor",       Value = 50,      Unit = "Ohm/sq" },
            new() { Name = "Metal1 sheet",   Quantity = "SheetResistance",    Of = "Metal1",         Value = 0.0081,  Unit = "Ohm/sq" },
            new() { Name = "Metal2 sheet",   Quantity = "SheetResistance",    Of = "Metal2",         Value = 0.0081,  Unit = "Ohm/sq" },
        ];
        const string M = "Design manual (delivery/design-manual.md)";
        tech.Sources = new()
        {
            ["Layers"]                              = $"{M} §1, layer table",
            ["Stackup.Layers[GaAs]"]                = $"{M} §2, substrate",
            ["Stackup.Layers[Backside Metal]"]      = $"{M} §2, substrate",
            ["Stackup.Layers[Backside Via]"]        = $"{M} §2, substrate",
            ["DefaultViaDrillDbu"]                  = $"{M} §5, rule BV.1",
            ["DefaultViaPadDbu"]                    = $"{M} §5, rules BV.1 and BV.2",
            ["Stackup.Layers[Metal1]"]              = $"{M} §3, metal table",
            ["Stackup.Layers[Metal2]"]              = $"{M} §3, metal table",
            ["Stackup.Layers[Air]"]                 = $"{M} §3, metal table (air bridge height)",
            ["Stackup.Layers[Metal1-Metal2 Post]"]  = $"{M} §3, metal table",
            ["Stackup.Layers[MIM Metal]"]           = $"{M} §4, capacitor table",
            ["Stackup.Layers[MIM Dielectric]"]      = $"{M} §4, capacitor table",
            ["Stackup.Layers[MIM Via]"]             = $"{M} §4, capacitor table",
            ["Materials[Gold]"]                     = $"{M} §3, metal table",
            ["Materials[GaAs]"]                     = $"{M} §2, substrate",
            ["Materials[MIM Dielectric]"]           = $"{M} §4, capacitor table",
            ["Materials[Air]"]                      = $"{M} §3, metal table (air bridge)",
            ["Stated[Metal1 sheet]"]                = $"{M} §3, metal table",
            ["Stated[Metal2 sheet]"]                = $"{M} §3, metal table",
            ["Stated[Resistor sheet]"]              = $"{M} §3, resistor film",
            ["Stated[MIM density]"]                 = $"{M} §4, capacitor table",
            ["DrcRules"]                            = $"{M} §5, rule tables",
            ["UncheckedRules"]                      = $"{M} §5, rule tables",
            ["Devices[FET-A]"]                      = $"{M} §6, device table",
            ["Devices[FET-A].Artwork.ContactGap"]   = $"{M} §5, rule OH.5",
        };
        var fet = tech.Devices!.Single(d => d.Name == Device);
        fet.ValidatedSizes = [new() { ["NOF"] = 4, ["UGW"] = 50 }];
        // Fitted without self-heating, the model has no thermal terminal.
        fet.Terminals = ["G", "D", "S"];
        return tech;
    }

    /// <summary>What the fitted model is, and how far it is from its held-out power sweep.</summary>
    private static string Describe(ValidationResult result)
    {
        static string S(double v) => v.ToString("+0.00;-0.00", CultureInfo.InvariantCulture);
        var sweep = result.Items.Single(i => i.Kind == ValidationKind.PowerSweep);
        var s = result.Items.Single(i => i.Kind == ValidationKind.SParams);
        double M(ValidationItem i, string name) => i.Metrics.Single(m => m.Name == name).Value;
        string p = sweep.Metrics.Single(m => m.Name.StartsWith("P", StringComparison.Ordinal) && m.Name.EndsWith("dB error", StringComparison.Ordinal)
                                             && !m.Name.StartsWith("PAE", StringComparison.Ordinal)).Name.Split(' ')[0];
        return "A depletion-mode pHEMT. Model fitted at 4 x 50 um to the DC-IV and multi-bias S-parameters (25 C, device plane); " +
               $"validated against the held-out 10 GHz power sweep: small-signal gain {S(M(sweep, "Small-signal gain error"))} dB, " +
               $"{p} {S(M(sweep, $"{p} error"))} dB, PAE at {p} {S(M(sweep, $"PAE at {p} error"))} points; S11 and S22 within VSWR " +
               $"{Math.Max(M(s, "S11 VSWR max"), M(s, "S22 VSWR max")).ToString("0.00", CultureInfo.InvariantCulture)} at the sweep's bias. " +
               "Other sizes are scaled from the one measured.";
    }

    // ── The stage ─────────────────────────────────────────────────────────────

    /// <summary>
    /// A 10 GHz stage on one FET-A, 4 × 50 µm at Vgs −0.45 V, Vds 5 V. In: a narrow 700 µm feed line (the match's series
    /// inductance), a series MIM, and a tee to a shunt spiral that feeds the gate through a 50 Ω thin-film resistor from
    /// its supply's bypass capacitor; then a 25 Ω resistor in series with the gate, which keeps the stage unconditionally
    /// stable. Out: a 200 µm drain line, a tee to a shunt spiral that feeds the drain from its bypass capacitor, a series MIM
    /// and a feed line. Every junction is a tee, so Update Layout joins every part; the short lines from each tee to its
    /// spiral, and the drain line, give the spirals room. The lines and tees are on Metal1, the capacitors' own metal. FETA
    /// stands for the kit's device; it is drawn as the part the kit publishes.
    /// </summary>
    public const string AmpNetlist = """
        define FETA (G D S)
          parameters N=4 W=50e-6
          R:RX G D R=1
        end
        MLIN:TL1  RFIN  a  W=22 um  L=700 um  SignalLayer=Metal1
        MIMCAP:C1  a  b  W=110 um  L=110 um
        MTEE:T1  b  gr  s1  W1=20 um  W2=20 um  W3=10 um  SignalLayer=Metal1
        MLIN:TS1  s1  sh  W=10 um  L=100 um  SignalLayer=Metal1
        SPIRAL:L1  sh  r  N=2.5  W=10 um  S=10 um  Din=110 um
        TFR:R2  r  VG  W=10 um  L=10 um
        MIMCAP:C3  VG  0  W=80 um  L=80 um
        TFR:R1  gr  g  W=20 um  L=10 um
        FETA:X1  g  dx  0  N=4  W=50 um
        MLIN:TD  dx  d  W=20 um  L=200 um  SignalLayer=Metal1
        MTEE:T2  d  o  s2  W1=20 um  W2=20 um  W3=10 um  SignalLayer=Metal1
        MLIN:TS2  s2  sh2  W=10 um  L=100 um  SignalLayer=Metal1
        SPIRAL:L2  sh2  VD  N=2.5  W=10 um  S=10 um  Din=60 um
        MIMCAP:C4  VD  0  W=80 um  L=80 um
        MIMCAP:C5  o  e  W=28 um  L=28 um
        MLIN:TL2  e  RFOUT  W=70 um  L=150 um  SignalLayer=Metal1
        labelednets RFIN RFOUT VG VD
        """;

    /// <summary>Where each part of <see cref="Amp"/> is drawn, as a designer would draw the stage: the signal path left to
    /// right, the output row level with the drain, each tee's spiral and its supply hanging below it. Update Layout lays the die out the same way round.</summary>
    private static readonly Dictionary<string, ExactInstance> AmpPlacement = new()
    {
        ["TL1"] = new(0, 0, SymbolRotation.R0, false),
        ["C1"]  = new(600, 0, SymbolRotation.R0, false),
        ["T1"]  = new(1200, 0, SymbolRotation.R0, false),
        ["TS1"] = new(1200, 700, SymbolRotation.R90, false),
        ["L1"]  = new(1200, 1600, SymbolRotation.R90, false),
        ["R2"]  = new(1200, 2300, SymbolRotation.R90, false),
        ["C3"]  = new(1200, 3500, SymbolRotation.R90, false),
        ["R1"]  = new(1800, 0, SymbolRotation.R0, false),
        ["X1"]  = new(2500, 0, SymbolRotation.R0, false),
        ["TD"]  = new(3300, -200, SymbolRotation.R0, false),
        ["T2"]  = new(3900, -200, SymbolRotation.R0, false),
        ["TS2"] = new(3900, 500, SymbolRotation.R90, false),
        ["L2"]  = new(3900, 1400, SymbolRotation.R90, false),
        ["C4"]  = new(3900, 2700, SymbolRotation.R90, false),
        ["C5"]  = new(4500, -200, SymbolRotation.R0, false),
        ["TL2"] = new(5100, -200, SymbolRotation.R0, false),
    };

    /// <summary>The pins of <see cref="Amp"/>, in order.</summary>
    private static readonly string[] AmpPins = ["RFIN", "RFOUT", "VG", "VD"];

    private void BuildAmp(string ws, Technology tech, string ctechPath)
    {
        var m = Draw(ws, Amp, AmpNetlist, layout: true, at: AmpPlacement);
        string sch = Path.Combine(ws, Amp, "schematic", Amp + ".csch");
        m.SchematicDirectory = Path.GetDirectoryName(sch);
        // The touch-up a designer makes: each tee's text moved off the column its stub hangs in and clear of the stub's,
        // and the stub wired where
        // the router, walled off by that text, joined it by name.
        foreach (string tee in new[] { "T1", "T2" })
        {
            var c = m.Components.Single(x => x.InstanceName == tee);
            c.LabelOffsets.Clear();
            for (int i = 0; i < 5; i++) c.LabelOffsets.Add((180, -50));
        }

        foreach (string net in new[] { "s1", "s2" })
        {
            var ends = m.NetLabels.Where(l => l.Name == net).ToList();
            if (ends.Count != 2) continue;
            var wire = new EditableWire();
            wire.Points.Add((ends[0].X, ends[0].Y));
            wire.Points.Add((ends[1].X, ends[1].Y));
            m.Wires.Add(wire);
            foreach (var l in ends) m.NetLabels.Remove(l);
        }
        // Each pin net becomes a Pin where the drawing labelled it: left of the components on the left, right of them on
        // the right.
        double mid = m.Components.Average(c => c.X);
        for (int k = 0; k < AmpPins.Length; k++)
        {
            var label = m.NetLabels.First(l => l.Name == AmpPins[k]);
            bool left = label.X < mid;
            var pin = new EditableComponent
            {
                InstanceName = $"P{k + 1}", Symbol = SymbolKind.Pin, X = left ? label.X - 100 : label.X + 100, Y = label.Y,
                Rotation = left ? SymbolRotation.R0 : SymbolRotation.R180,
            };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = (k + 1).ToString(CultureInfo.InvariantCulture) });
            pin.Parameters.Add(new EditableParameter { Name = "Name", Expression = AmpPins[k], ShowOnSchematic = false });
            m.Components.Add(pin);
        }
        File.WriteAllText(sch, SchematicPersistence.Serialize(m, Amp));

        // The symbol placing the cell generates — a box with its pins — each pin named as the schematic names it.
        var symbol = AutoSymbolGenerator.Generate(Amp, AmpPins.Length);
        foreach (var p in symbol.Pins) p.Name = AmpPins[p.PortIndex];
        string symDir = CellFolder.SubFolderPath(Path.Combine(ws, Amp), ViewType.Symbol);
        Directory.CreateDirectory(symDir);
        CircuitRF.Design.Symbol.SymbolPersistence.SaveToFile(Path.Combine(symDir, Amp + CellFolder.ViewExtension(ViewType.Symbol)), symbol);

        // Design ▸ Update Layout from Schematic.
        string layoutDir = Path.Combine(ws, Amp, "layout");
        string clay = Path.Combine(layoutDir, Amp + ".clay");
        var target = LayoutPersistence.LoadFromFile(clay);
        var (model, _, _) = SchematicPersistence.LoadFromFile(sch);
        var plan = SchematicLayoutPlanner.Plan(model, target, m.SchematicDirectory!, ws, layoutDir, tech, ctechPath,
                                               DiskCellResolver.Instance, targetLayoutPath: clay);
        foreach (var w in plan.NoLayoutWarnings) output.WriteLine(w);
        foreach (var l in plan.Lines) output.WriteLine(l.ToString());
        plan.ApplyTo(target);
        // The cell's pins, drawn in the layout as a user draws them: on the feed lines' outer ends and on the supply
        // capacitors' upper plates, where the bias pads go.
        foreach (var (name, id, terminal, outward) in new[] { ("RFIN", "TL1", 0, 180.0), ("RFOUT", "TL2", 1, 0.0), ("VG", "C3", 0, 90.0), ("VD", "C4", 0, 90.0) })
        {
            var inst = target.Instances.Single(i => i.SchematicId == id);
            var cell = CellLayoutResolver.Resolve(inst.CellRef, layoutDir);
            var local = CellPins.Resolve(cell.View!, tech)[terminal];
            var (x, y) = LayoutInstanceTransform.TransformPoint(local.X, local.Y, inst, 0, 0);
            target.Pins.Add(new LayoutPin { Name = name, X = x, Y = y, WidthDbu = local.WidthDbu, OutwardDeg = outward, Layer = local.Layer });
        }
        LayoutPersistence.SaveToFile(clay, target);
    }

    // ── The benches ───────────────────────────────────────────────────────────

    /// <summary>The stage between 50 Ω ports, on its supplies: the bias point, S-parameters over 1–40 GHz, and a drive sweep
    /// at 10 GHz.</summary>
    public const string BenchNetlist = """
        define Amp (RFIN RFOUT VG VD)
          R:RX RFIN RFOUT R=1
        end
        Pin = 0
        temp = 25
        RFfreq = 10 GHz
        VGS = -0.45
        VDD = 5
        P1Tone:P1  a1  0  Num=1  Pavl=Pin dBm  Z=50 Ohm  Freq=RFfreq  Phase=0 deg
        IProbe:IIN  a1  i1
        Amp:X1  i1  o1  vg  vd
        IProbe:IG  bg  vg
        Vdc:V1  bg  0  Vdc=VGS V
        IProbe:ID  bd  vd
        Vdc:V2  bd  0  Vdc=VDD V
        Port:P2  o1  0  Num=2  Z=50 Ohm
        analysis DC1 type=dc
        analysis SP1 type=sparam Start=1 Stop=40 Npts=79 Unit=GHz
        analysis HB1 type=hb Tone="RFfreq" ToneUnit=GHz MaxHarm=5
        analysis HB1_sweep_Pin type=parametric_sweep Var=Pin Start=-10 Stop=16 Step=1 Inner=HB1
        measure Id = DC1.I("ID")
        measure S21 = dB(SP1.S(2,1))
        measure S11 = dB(SP1.S(1,1))
        measure S22 = dB(SP1.S(2,2))
        measure Pout_W = real(0.5*HB1.V("o1",1)*conj(HB1.V("o1",1)))/50
        measure Pout = 10*log10(Pout_W*1000)
        measure Gain = Pout - Pin
        measure PAE = (Pout_W - real(0.5*HB1.V("a1",1)*conj(HB1.I("IIN",1))))/real(VDD*HB1.I("ID",0))*100
        labelednets a1 i1 o1 vg vd bg bd
        """;

    /// <summary>The FET alone at the stage's bias, over loads about the power sweep's, each driven to 3 dB compression, the
    /// second harmonic on the sweep's stated termination.</summary>
    public const string LoadpullNetlist = """
        define FETA (G D S)
          parameters N=4 W=50e-6
          R:RX G D R=1
        end
        RFfreq = 10 GHz
        temp = 25
        VGS = -0.45
        VDS = 5
        Tuner:SourceTuner1  Vin  0  Zdefault=1e-6  Z0=50  BiasTee=on  Vbias=VGS  Z[1]=50  Z[2]=50  Z[3]=1e-6
        FETA:X1  Vin  Vout  0  N=4  W=50 um
        Tuner:LoadTuner1  Vout  0  Zdefault=1e-6  Z0=50  BiasTee=on  Vbias=VDS  Z[1]=50  Z[2]=4.34-j*13.3  Z[3]=1e-6
        analysis LP1 type=loadpull Tone="RFfreq" ToneUnit=GHz MaxHarm=5 LoadTuner=LoadTuner1 SourceTuner=SourceTuner1 Grid="FET Loadpull/schematic/load_grid.gam" Sweep=Load TuneHarm=1 Compression=3 GainType=Gt PinStart=-4 PinStep=1 PinMax=20
        labelednets Vin Vout
        """;

    /// <summary>Rings about the power sweep's load, Γ = 0.26∠87°: 37 loads, |Γ − Γc| = 0.1, 0.2 and 0.3 at 12 angles.</summary>
    private static string LoadGrid()
    {
        var z = SyntheticPhemt.LoadZ;
        var c = (z - 50) / (z + 50);
        var lines = new List<string>
        {
            "# gamma Z0=50 mag_ang",
            "# 37 loads for FET Loadpull: rings of |Gamma - Gc| = 0.1, 0.2, 0.3 at 12 angles about Gc, the power sweep's load",
            "# (45 + j25 Ohm). Points are |Gamma| and angle in degrees.",
        };
        var points = new List<System.Numerics.Complex> { c };
        foreach (double r in new[] { 0.1, 0.2, 0.3 })
            for (int a = 0; a < 360; a += 30)
                points.Add(c + System.Numerics.Complex.FromPolarCoordinates(r, a * Math.PI / 180));
        foreach (var p in points)
            lines.Add(FormattableString.Invariant($"{p.Magnitude:F4}  {p.Phase * 180 / Math.PI:F2}"));
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// A cell whose schematic is <paramref name="netlist"/> drawn — <c>netlist --to-schematic</c>'s own function. A cell the
    /// netlist defines is drawn as an instance of what it stands for: <c>FETA</c> the kit's published FET-A, any other the
    /// workspace's cell of that name. <paramref name="unwired"/> names a net on one pin that the drawing leaves unwired.
    /// </summary>
    private static SchematicEditModel Draw(string ws, string cell, string netlist, string? unwired = null, bool layout = false,
                                           IReadOnlyDictionary<string, ExactInstance>? at = null)
    {
        var created = CellCreate.Create(ws, cell, layout ? CellViews.Schematic | CellViews.Layout : CellViews.Schematic);
        string schDir = Path.GetDirectoryName(created.SchematicPath!)!;
        var (lib, tb) = new CnlReader().Read(netlist, cell, ws);
        var existing = new Dictionary<string, ExactCell>(StringComparer.Ordinal);
        foreach (var c in lib.Cells)
        {
            string cellRef = c.Name == "FETA"
                ? VendorModelRefs.RefFor(Kit, Kits.DevicesCategory + "/" + Device)
                : CircuitRF.Core.RefPath.ToStored(Path.GetRelativePath(schDir, Path.Combine(ws, c.Name)))!;
            var symbol = c.Name == "FETA"
                ? CellSymbolResolver.Resolve(cellRef, schDir).Symbol
                : CellSymbolResolver.ResolveCellDirOrRef(Path.Combine(ws, c.Name), ws).Symbol;
            Assert.True(symbol is not null, $"no symbol for {c.Name}");
            existing[c.Name] = new ExactCell(cellRef, [.. symbol!.Pins.OrderBy(p => p.PortIndex).Select(p => ((float)p.LocalX, (float)p.LocalY))]);
        }
        var drawn = NetlistSchematic.Build(lib, tb, schDir, existingCells: existing,
                                          exact: at is null ? null : new ExactPlacement
                                          {
                                              Instances = at, AutoRoute = true,
                                              // The stage's inner nets are carried by their wires; only the pins are named.
                                              QuietNets = new HashSet<string>(["a", "b", "gr", "g", "s1", "sh", "r", "dx", "d", "s2", "sh2", "o", "e"]),
                                          });
        Assert.True(drawn.Schematic is not null, string.Join("; ", drawn.Refusals));
        if (unwired is not null) Assert.Equal(1, drawn.Schematic!.NetLabels.RemoveAll(l => l.Name == unwired));
        string json = SchematicPersistence.Serialize(drawn.Schematic!, cell);
        // The reader resolves a loadpull grid to an absolute path and the drawing keeps it; a schematic stores it relative to
        // its workspace root.
        foreach (var lp in drawn.Schematic!.Analyses.OfType<CircuitRF.Core.Design.LoadpullAnalysis>())
            if (Path.IsPathRooted(lp.GridPath))
                json = json.Replace($"\"{lp.GridPath}\"", $"\"{Path.GetRelativePath(ws, lp.GridPath).Replace('\\', '/')}\"", StringComparison.Ordinal);
        File.WriteAllText(created.SchematicPath!, json);
        return SchematicPersistence.LoadFromFile(created.SchematicPath!).Item1;
    }

    /// <summary>The transistor alone, into a scratch folder (<c>CRF_PK8_SCRATCH</c>): measurements, fit, validation.</summary>
    [AuthorFact]
    public void FitTheTransistor_InScratch()
    {
        string root = Environment.GetEnvironmentVariable("CRF_PK8_SCRATCH") ?? Directory.CreateTempSubdirectory("crf-pk8-").FullName;
        if (Directory.Exists(root)) Directory.Delete(root, true);
        string kit = Path.Combine(root, Kit);
        Directory.CreateDirectory(Path.Combine(kit, "fits"));
        Directory.CreateDirectory(Path.Combine(kit, "models"));
        string meas = Path.Combine(root, Measurements);
        var files = SyntheticPhemt.WriteMeasurements(meas);
        FitDevice(kit, files);
    }

    /// <summary>
    /// The transistor of <paramref name="kit"/>: a document at the measured size on the classic single-shell network, the
    /// three measurement files imported as delivered (the power sweep for validation only), the settings, Fit all, the
    /// export, and validation against the kit's tolerances.
    /// </summary>
    internal ValidationResult FitDevice(string kit, (string Dc, string S, string Sweep) files)
    {
        string cmc = Path.Combine(kit, Fit);
        string rel = "../../" + Measurements + "/";
        foreach (var l in ModelCommands.New(cmc, CmcKind.Active, "classic-shell", new BasePeriphery(SyntheticPhemt.N0, SyntheticPhemt.UnitWidth)))
            output.WriteLine(l.Text);
        var device = new DataConditions { ReferencePlane = ReferencePlane.Device, AmbientC = 25, Note = SyntheticPhemt.Note };
        foreach (var l in ModelCommands.Import(cmc, new CmcDataSet
                 {
                     Name = "dciv", Kind = DataSetKind.DcIv, Sources = [rel + files.Dc],
                     Import = new ImportSettings { Format = ImportSettings.Mdif }, Conditions = device,
                 })) output.WriteLine(l.Text);
        foreach (var l in ModelCommands.Import(cmc, new CmcDataSet
                 {
                     Name = "s", Kind = DataSetKind.SParams, Sources = [rel + files.S],
                     Import = new ImportSettings { Format = ImportSettings.Mdif }, Conditions = device,
                 })) output.WriteLine(l.Text);
        foreach (var l in ModelCommands.Import(cmc, new CmcDataSet
                 {
                     Name = "sweep_10GHz", Kind = DataSetKind.LargeSignal, Sources = [rel + files.Sweep],
                     Import = new ImportSettings { Format = ImportSettings.Loadpull },
                     Conditions = device with { LargeSignal = new LargeSignalConditions { Measurement = LargeSignalMeasurement.PowerSweep } },
                 })) output.WriteLine(l.Text);

        Configure(cmc);
        foreach (var l in ModelCommands.Deembed(cmc)) output.WriteLine(l.Text);
        foreach (var l in ModelCommands.Fit(cmc, "all")) output.WriteLine(l.Text);
        CmodelExport.Export(cmc, Path.Combine(kit, Model), created: Created);
        var result = ModelValidation.RunFile(cmc, Path.Combine(kit, Model));
        foreach (var item in result.Items)
        {
            output.WriteLine(item.Line);
            foreach (var m in item.Metrics) output.WriteLine($"   {m}");
        }
        foreach (var n in result.Notes) output.WriteLine(n);
        return result;
    }

    /// <summary>
    /// The settings chosen before Fit all: the three inductances free, every other network value typed — the invented
    /// handbook states the access resistances and pad capacitances — and validation at the kit's tolerances, its S judged
    /// at the power sweep's bias.
    /// </summary>
    private static void Configure(string cmc)
    {
        var doc = CmcFile.Read(cmc);
        var n = CmcExtrinsic.Network(doc);
        string[] free = ["Lg", "Ld", "Ls"];
        var truth = SyntheticPhemt.Network.ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        doc = CmcExtrinsic.With(doc, n with
        {
            Variables = n.Variables.ToDictionary(kv => kv.Key,
                kv => kv.Value with { Lock = !free.Contains(kv.Key), Value = free.Contains(kv.Key) ? kv.Value.Value : truth[kv.Key] },
                StringComparer.Ordinal),
            Fit = NetworkFitSettings.Default with { Method = NetworkFitMethod.MultiBias },
        });
        var cs = CurrentFit.Settings(doc);
        doc = CurrentFit.WithSettings(doc, cs with { IgFloor = 1e-7 });
        doc = ModelValidation.WithSettings(doc, ValidationSettings.Default with
        {
            Tolerances = ValidationTolerances.Default with { CompressionDb = 0.25, PowerDb = 0.5, EfficiencyPoints = 3, SVswr = 1.2 },
            SBiases = [(SyntheticPhemt.SweepVgs, SyntheticPhemt.SweepVds)],
        });
        CmcFile.Write(cmc, doc);
    }
}
