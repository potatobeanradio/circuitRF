// ================================================================
//  ThermalDocumentTests.cs — brief-em3d-73's gates: everything a thermal run READS, written down and checked, and
//  nothing that solves. The resolver (gate 2), the shipped metals against brief 72's tables (gate 6), interfaces, the
//  thermal places reaching no EM lowering (§4e, gate 1), the round trip (gate 3), one finding per check rule (gate 4)
//  and the refusals (gate 5). Every existing .c3d/.ctech/.cmat round trip and every Palace/openEMS golden is the
//  existing suites' gate, unchanged.
// ================================================================

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.WBond;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class ThermalDocumentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-th73-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const long Um = 1000;   // DBU per µm

    // ── gate 2: the resolver ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Gate2_SigmaFromAlphaIsWBonds_ATableInterpolatesHoldsAndWins()
    {
        var gold = new WireMaterial("Gold", 4.1e7, 0.0034, 19300);
        var m = new TechMaterial { Name = "Gold", Sigma20 = 4.1e7, Alpha20 = 0.0034, ThermalK = 318 };
        foreach (double t in new[] { 20.0, 85.0, 200.0 })
            Assert.Equal(gold.SigmaAt(t), ThermalProperties.SigmaAt(m, t)!.Value.Value, 1e-12 * gold.SigmaAt(t));
        Assert.Equal(318, ThermalProperties.ThermalKAt(m, 500)!.Value.Value);

        // The table wins over the constant; linear between rows, with the segment's slope; held beyond, and said.
        m.ThermalKVsTemp = [new() { TempC = 20, Value = 318 }, new() { TempC = 120, Value = 308 }, new() { TempC = 220, Value = 300 }];
        m.ThermalK = 999;
        var mid = ThermalProperties.ThermalKAt(m, 70)!.Value;
        Assert.Equal(313.0, mid.Value, 1e-9);
        Assert.Equal(-0.1, mid.Slope, 1e-12);
        Assert.False(mid.Held);
        var hot = ThermalProperties.ThermalKAt(m, 400)!.Value;
        Assert.Equal((300.0, 0.0), (hot.Value, hot.Slope));
        Assert.Contains("held at its table's highest row (220 °C) at 400 °C", hot.HeldNote);
        m.SigmaVsTemp = [new() { TempC = 20, Value = 4e7 }, new() { TempC = 220, Value = 2e7 }];
        Assert.Equal(3e7, ThermalProperties.SigmaAt(m, 120)!.Value.Value);
        Assert.Null(ThermalProperties.ThermalKAt(new TechMaterial { Name = "Mystery", Epsr = 3 }, 25));
    }

    // ── gate 6: the four wire metals carry brief 72's tables ────────────────────────────────────────

    /// <summary>
    /// Each metal's k(T) table IS brief 72's (every row from 20 °C to below the melting point), and its σ(T) table is
    /// brief 72's ρ(T) shifted by one constant so it equals Sigma20 at 20 °C (Matthiessen's rule — owner decision
    /// 2026-09-28: no existing Sigma20 moves, and a record must not disagree with itself). Gold's k at the owner's two
    /// temperatures is within what brief 72 recorded (−0.3 % and −2.7 %).
    /// </summary>
    [Fact]
    public void Gate6_TheWireMetalsCarryBrief72sTables_EndingBelowTheirMeltingPoints()
    {
        var lib = MaterialLibraries.LoadGeneric();
        var constants = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "testdata/thermal/metals/constants.json"))).RootElement;
        foreach (var (name, key) in new[] { ("Gold", "gold"), ("Copper", "copper"), ("Aluminium", "aluminium"), ("Silver", "silver") })
        {
            var m = lib.Single(x => x.Name == name);
            double mp = constants.GetProperty(key).GetProperty("melting_point_degC").GetDouble();
            var rows = Csv(key);
            var kept = rows.Where(r => r.T >= 20 && r.T < mp).ToList();
            double shift = 1 / m.Sigma20!.Value - RhoAt(rows, 20);

            Assert.Equal(kept.Select(r => (r.T, r.K)), m.ThermalKVsTemp!.Select(p => (p.TempC, p.Value)));
            Assert.Equal(kept.Select(r => r.T), m.SigmaVsTemp!.Select(p => p.TempC));
            foreach (var (r, p) in kept.Zip(m.SigmaVsTemp!))
                Assert.Equal(1 / (r.Rho + shift), p.Value, 1e-7 * p.Value);
            Assert.Equal(m.Sigma20.Value, m.SigmaVsTemp![0].Value);
            Assert.True(m.SigmaVsTemp![^1].TempC < mp && m.ThermalKVsTemp![^1].TempC < mp, name);
            Assert.Equal(m.ThermalKVsTemp![0].Value, m.ThermalK);
        }
        var au = lib.Single(x => x.Name == "Gold");
        Assert.InRange(ThermalProperties.ThermalKAt(au, 125)!.Value.Value / 312 - 1, -0.005, 0);
        Assert.InRange(ThermalProperties.ThermalKAt(au, 927)!.Value.Value / 262 - 1, -0.03, -0.02);

        // Every record states what a thermal run reads, and the library raises nothing — no table disagrees with itself.
        Assert.All(lib, x => Assert.True((x.ThermalK is not null) && x.DensityKgM3 is not null && x.SpecificHeat is not null, x.Name));
        Assert.DoesNotContain(MaterialValidation.Validate(lib), p => p.Id is not null);
    }

    // ── R-em3d73-3: interfaces ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void Interfaces_AreUnorderedPairs_EqualValuesMerge_DifferentValuesRefuseTheLoad()
    {
        var shipped = ShippedTechnologies.Load(ShippedTechnologies.All.First());
        var gan = shipped.FindThermalInterface("silicon carbide (4h, semi-insulating)", "Gallium nitride");
        Assert.NotNull(gan);
        Assert.Contains("replace it with your own", gan!.Source);

        TechThermalInterface Pair(double r) => new() { MaterialA = "A", MaterialB = "B", ResistanceM2KW = r };
        TechThermalInterface Flipped(double r) => new() { MaterialA = "b", MaterialB = "a", ResistanceM2KW = r };
        Assert.Empty(MaterialLibraries.InterfaceConflicts("t", [Pair(1e-8)], [("lib", [Flipped(1e-8)])]));
        var conflict = Assert.Single(MaterialLibraries.InterfaceConflicts("t", [Pair(1e-8)], [("lib", [Flipped(2e-8)])]));
        Assert.Equal(MaterialLibraries.InterfaceConflictId, conflict.Id);

        var tech = new Technology { Name = "t", MaterialLibraries = ["x.cmat"], ThermalInterfaces = [Pair(1e-8)] };
        var loader = new MaterialLibraryLoader(r => r, _ => [], _ => [Flipped(2e-8)]);
        Assert.Throws<MaterialLibraryException>(() => MaterialLibraries.Resolve(tech, loader, "t"));
    }

    // ── §4e / gate 1: no thermal place reaches an EM lowering ─────────────────────────────────────────

    [Fact]
    public void Gate1_ThermalPlaces_ChangeNoPalaceOrOpenEmsByte()
    {
        string ws = Workspace();
        var plain = Microstrip();
        var thermal = Microstrip();
        thermal.HeatSources.Add(new C3dHeatSource { Name = "hot", Power = "1", Sheet = new C3dHeatSheet { Plane = C3dPlane.XY, Offset = 50 * Um, Rect = Rect(400, 400, 100, 100) } });
        thermal.Probes.Add(new C3dProbe { Name = "pr", Face = ["sub/zmax"], Stat = C3dProbeStat.Max });
        thermal.ContactResistances.Add(new C3dContactResistance { Between = ["sub", "trace"], ResistanceM2KW = 1e-6 });

        Assert.Equal(Lower(plain, WriteC3d(ws, "A", plain)), Lower(thermal, WriteC3d(ws, "B", thermal)));

        static (string?, string?, string?) Lower(C3dDocument doc, string path)
        {
            var (setup, why) = C3dSetups.Select(doc, "S1");
            Assert.Null(why);
            var g = C3dProblemAssembly.Assemble(C3dSetups.ForRun(setup!, path), doc, path, null);
            Assert.True(g.Ok, g.Refusal);
            var p = g.Problem!;
            var settings = PalaceSettings.Resolve(new CemPalace());
            var geo = GmshGeoWriter.Write(p, settings);
            var json = PalaceConfigWriter.Write(p, geo.Groups, settings);
            var grid = FdtdGrid.Build(p, OpenEmsGridSettings.Default, long.MaxValue);
            var csx = CsxcadWriter.Write(p, grid, OpenEmsGridSettings.Default, OpenEmsRunSettings.Default);
            return (geo.Geo, json.Json, csx.Model);
        }
    }

    // ── gate 3: the round trip ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Gate3_OneOfEachRecordAndAFullThermalSection_RoundTripByteForByte()
    {
        var doc = Clean();
        doc.Probes.Add(new C3dProbe { Name = "wp", Wire = "w1[3]", Stat = C3dProbeStat.Max, LimitC = 175 });
        doc.Probes.Add(new C3dProbe { Name = "ln", Line = new C3dProbeLine { From = new(0, 0, 0), To = new(0, 0, 300 * Um) } });
        doc.Probes.Add(new C3dProbe { Name = "vol", Solid = "die", Stat = C3dProbeStat.Avg });
        doc.HeatSources.Add(new C3dHeatSource { Name = "bulk", Solid = "die", Power = "2 W", Density = C3dHeatDensity.PerVolume });
        C3dBindings.SetExpr(doc.Probes.Single(p => p.Name == "pt"), C3dBindings.SpecOf(typeof(C3dProbe), nameof(C3dProbe.Point))!, 2,
                            new C3dExpr("h/2", "Um"));
        C3dBindings.SetExpr(doc.MeshRegions[0], C3dBindings.SpecOf(typeof(C3dMeshRegion), nameof(C3dMeshRegion.SizeUm))!, 0,
                            new C3dExpr("fine", "Um"));
        var setup = HotSetup();
        setup.Thermal!.Currents = [new CemThermalCurrent { Port = 1, Dc = "0.5", EnterFace = "die/zmax" }];
        setup.Thermal.Mesh = new CemThermalMesh { Order = 2, SizeFromSources = 8, MinThroughThickness = 2, Grading = 1.4 };
        setup.Thermal.Balance = new CemThermalBalance { SigmaOfT = true, KOfT = false, Tolerance = 1e-6, MaxIterations = 30 };
        setup.Thermal.Boundaries!.Add(new CemThermalBoundary { Face = C3dThermal.ExposedFaces, Kind = ThermalBoundaryKind.Convection, H = "10", AmbientC = "25" });
        doc.Setups = [EmSetupPersistence.ToEmbedded(setup)];

        string once = C3dPersistence.Serialize(doc);
        Assert.Equal(once, C3dPersistence.Serialize(C3dPersistence.Deserialize(once)));
        foreach (string key in new[] { "\"HeatSources\"", "\"Probes\"", "\"MeshRegions\"", "\"ContactResistances\"", "\"Expr\": \"h/2\"", "\"Density\": \"PerVolume\"" })
            Assert.Contains(key, once);

        // The setup survives a read and a re-write through the .cem schema — what the Setups dialog does on save.
        var element = C3dPersistence.Deserialize(once).Setups[0];
        var read = EmSetupPersistence.FromEmbedded(element);
        Assert.True(read.IsThermal);
        Assert.Equal(element.GetRawText().Replace(" ", "").Replace("\n", "").Replace("\t", ""),
                     EmSetupPersistence.ToEmbedded(read).GetRawText().Replace(" ", "").Replace("\n", "").Replace("\t", ""));

        // A document with none of it gains no key (every existing .c3d's bytes are the existing suites' gate).
        Assert.DoesNotContain("HeatSources", C3dPersistence.Serialize(new C3dDocument()));
    }

    // ── gate 4: check, one fixture per finding ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(C3dThermal.D.SourceOutsideId, "outside")]
    [InlineData(C3dThermal.D.ContactApartId, "")]
    [InlineData(C3dThermal.D.ProbeFaceId, "")]
    [InlineData(C3dThermal.D.ProbeWireId, "")]
    [InlineData(C3dThermal.D.NoSinkId, "")]
    [InlineData(C3dThermal.D.BoundaryFaceId, "")]
    [InlineData(C3dThermal.D.SetupSourceId, "")]
    [InlineData(C3dThermal.D.MaterialKId, "")]
    [InlineData(C3dThermal.D.SweepGeometryId, "")]
    [InlineData(C3dThermal.D.MeasureId, "parse")]
    [InlineData(C3dThermal.D.MeasureId, "probe")]
    [InlineData(C3dThermal.D.ContactShapeId, "duplicate")]
    [InlineData(C3dThermal.D.BoundaryFaceId, "air")]
    [InlineData(C3dThermal.D.SetupSourceId, "unit")]
    [InlineData(C3dThermal.D.MeshId, "")]
    [InlineData(C3dThermal.D.BoundaryValueId, "unit kind")]
    [InlineData(C3dThermal.D.SetupSourceId, "undefined")]
    public void Gate4_EachFinding_FromTheOneValidator(string id, string variant)
    {
        var doc = Clean();
        var setup = HotSetup();
        var t = setup.Thermal!;
        switch (id, variant)
        {
            case (C3dThermal.D.SourceOutsideId, "outside"):  doc.HeatSources[0].Sheet!.Offset = 400 * Um; break;
            case (C3dThermal.D.ContactApartId, _):  doc.Objects.Add(Box("lid", "Copper", 3000, 3000, 0, 100, 100, 100));
                                                    doc.ContactResistances.Add(new C3dContactResistance { Between = ["die", "lid"], ResistanceM2KW = 1e-6 }); break;
            case (C3dThermal.D.ProbeFaceId, _):     doc.Probes[0].Face = ["die/top"]; break;
            case (C3dThermal.D.ProbeWireId, _):     doc.Probes.Add(new C3dProbe { Name = "wp", Wire = "w9" }); break;
            case (C3dThermal.D.NoSinkId, _):        t.Boundaries = []; break;
            case (C3dThermal.D.BoundaryFaceId, ""): t.Boundaries![0].Face = "flange/bottom"; break;
            case (C3dThermal.D.SetupSourceId, ""):  t.Sources!.Add(new CemThermalSource { Name = "nosuch", Power = "1" }); break;
            case (C3dThermal.D.MaterialKId, _):     doc.Objects[1].Material = "Plastic"; break;
            case (C3dThermal.D.SweepGeometryId, _): t.Sweep = [new CemThermalSweep { Var = "wf", Start = "900", Stop = "1100", Points = 3 }]; break;
            case (C3dThermal.D.MeasureId, "parse"): t.Measures = ["Rth = (Tmax(die_top) -"]; break;
            case (C3dThermal.D.MeasureId, "probe"): t.Measures = ["Rth = Tmax(nosuch) / Pdiss"]; break;
            // the thermal series review: what the run refuses (or picks between), check refuses first
            case (C3dThermal.D.ContactShapeId, "duplicate"): doc.ContactResistances.Add(new C3dContactResistance { Between = ["flange", "die"], ResistanceM2KW = 2e-6 }); break;
            case (C3dThermal.D.BoundaryFaceId, "air"):       doc.Objects.Add(Box("cavity", "Air", 3000, 3000, 0, 100, 100, 100));
                                                             t.Boundaries!.Add(new CemThermalBoundary { Face = "cavity/zmax", Kind = ThermalBoundaryKind.FixedT, TempC = "Ths" }); break;
            case (C3dThermal.D.SetupSourceId, "unit"):       t.Sources![0].Power = "30 dBm"; break;
            case (C3dThermal.D.MeshId, _):                   t.Mesh = new CemThermalMesh { Order = 3 }; break;
            // review round 2: a unit of the wrong KIND ("m" is milli — 85 m read as 0.085 °C), and a name no variable has (the
            // run refused it at its first point, after meshing)
            case (C3dThermal.D.BoundaryValueId, _):          t.Boundaries![0].TempC = "85 m"; break;
            case (C3dThermal.D.SetupSourceId, "undefined"):  t.Sources![0].Power = "Pdisss"; break;
        }
        doc.Setups = [EmSetupPersistence.ToEmbedded(setup)];

        var found = Findings(doc, WriteC3d(Workspace(), "Cell", doc));
        var hit = Assert.Single(found, d => d.Id == id);
        Assert.Equal(CircuitRF.Diagnostics.DiagnosticSeverity.Error, hit.Severity);
        Assert.Single(found);   // and nothing else: the clean fixture is clean
    }

    /// <summary>A sheet spanning two solids is clean (its power goes into each by the area it covers there); one partly over
    /// air is a warning, not a refusal (the run spreads its power over the part on a solid).</summary>
    [Fact]
    public void Gate4_ASheetOverTwoSolidsIsClean_AndOnePartlyOverAirIsAWarning()
    {
        var doc = Clean(withSetup: true);
        var sheet = doc.HeatSources[0].Sheet!;
        (sheet.Plane, sheet.Offset, sheet.Rect) = (C3dPlane.XZ, 500 * Um, Rect(450, 150, 100, 100));    // vertical, z 150..250: flange and die
        Assert.Empty(Findings(doc, WriteC3d(Workspace(), "Cell", doc)));

        (sheet.Plane, sheet.Offset, sheet.Rect) = (C3dPlane.XY, 300 * Um, Rect(650, 450, 100, 100));   // on the die's top, half past its edge
        var hit = Assert.Single(Findings(doc, WriteC3d(Workspace(), "Cell", doc)));
        Assert.Equal((C3dThermal.D.SourceOutsideId, CircuitRF.Diagnostics.DiagnosticSeverity.Warning), (hit.Id, hit.Severity));
        Assert.Contains("About 50 %", hit.Render());
    }

    /// <summary>The thermal series review: a zero override is perfect contact (brief 76), which an override may state where the
    /// technology gives the pair a value; a probe whose name no measure can read is a warning, and nothing more.</summary>
    [Fact]
    public void Gate4_AZeroOverrideIsClean_AndAProbeNoMeasureCanNameIsAWarning()
    {
        var doc = Clean();
        doc.ContactResistances[0].ResistanceM2KW = 0;
        doc.Probes[0].Name = "die-top";
        var setup = HotSetup();
        setup.Thermal!.Measures = [];
        doc.Setups = [EmSetupPersistence.ToEmbedded(setup)];
        var found = Findings(doc, WriteC3d(Workspace(), "Cell", doc));
        var hit = Assert.Single(found);
        Assert.Equal((C3dThermal.D.ProbeNameId, CircuitRF.Diagnostics.DiagnosticSeverity.Warning), (hit.Id, hit.Severity));
    }

    [Fact]
    public void Gate4_CheckReportsThemByRule_AndExplainListsTheSetup_AsProcesses()
    {
        string ws = Workspace();
        string clean = WriteC3d(ws, "Clean", Clean(withSetup: true));
        var (code, _, err) = RunCli("check", clean);
        Assert.True(code == 0, err);

        var bad = Clean();
        var setup = HotSetup();
        setup.Thermal!.Boundaries = [];
        bad.Objects[1].Material = "Plastic";
        bad.Setups = [EmSetupPersistence.ToEmbedded(setup)];
        var (badCode, stdout, _) = RunCli("check", WriteC3d(ws, "Bad", bad), "--json");
        Assert.Equal(1, badCode);
        var ids = JsonDocument.Parse(stdout).RootElement.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetProperty("id").GetString()).ToList();
        Assert.Contains(C3dThermal.D.NoSinkId, ids);
        Assert.Contains(C3dThermal.D.MaterialKId, ids);

        var (exCode, exOut, exErr) = RunCli("explain", clean, "--analysis", "Hot");
        Assert.True(exCode == 0, exErr);
        Assert.Contains("sweep Pdiss", exOut);
        Assert.Contains("1 to 10 in 10 point(s), base SI; unit", exOut);
        Assert.Contains("Pdiss = 1 W", exOut);                          // Pdiss at the first sweep point
        Assert.Contains("interface 'flange' | 'die'", exOut);
        Assert.Contains("k(25 °C) = 400 W/(m·K)", exOut);
    }

    // ── gate 5: the refusals ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Gate5_ThermalIsRefusedByEveryEmDoor()
    {
        string ws = Workspace();
        var doc = Clean(withSetup: true);
        string path = WriteC3d(ws, "Cell", doc);

        // brief-em3d-74: an EMBEDDED thermal setup now runs (ThermalRunTests); the EM assembly still refuses one by type.
        var (s, why) = C3dSetups.Select(doc, "Hot");
        Assert.Null(why);
        var assembled = C3dProblemAssembly.Assemble(C3dSetups.ForRun(s!, path), doc, path, null);
        Assert.Contains("circuitRF's own thermal solver runs", assembled.Refusal);

        var cem = HotSetup();
        Assert.Contains(C3dThermal.CemRefusal, EmRunService.Run(cem, null, Path.Combine(ws, "results")).Error);

        cem.Solver3D = Em3dSolverId.Palace;
        doc.Setups = [EmSetupPersistence.ToEmbedded(cem)];
        Assert.Contains("states Solver3D: Palace", C3dSetups.Read(doc).Single().Refusal);

        // And the second line: every EM lowering refuses a thermal problem by type.
        const double mm = 1e-3;
        var a = Em3dBoundaryKind.Absorbing;
        var box = new Em3dAirBox(new(-1 * mm, -1 * mm, 0), new(1 * mm, 1 * mm, 1 * mm), new Em3dFaces(a, a, a, a, a, a));
        var p = new Em3dProblem([], [], [], [], box, new Em3dFrequency(1e9, 2e9, 2, Em3dSweepKind.Linear), 20) { Type = Em3dProblemType.Thermal };
        Assert.Equal(Em3dProblem.ThermalIsNotEm, GmshGeoWriter.Write(p, PalaceSettings.Default).Refusal);
        Assert.Equal(Em3dProblem.ThermalIsNotEm, PalaceConfigWriter.Write(p, [], PalaceSettings.Default).Refusal);
    }

    // ── review round 2 ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A value's unit is checked against its quantity: a power takes W and its multiples, a current A, a temperature
    /// none; a bare prefix is refused where it would silently scale. The run reads through the same rule.</summary>
    [Fact]
    public void UnitsAreCheckedAgainstTheQuantity()
    {
        Assert.Null(C3dThermal.Unparsable("250 mW", ThermalQuantity.Power));
        Assert.Null(C3dThermal.Unparsable("Pdiss", ThermalQuantity.Power));
        Assert.Contains("not a power", C3dThermal.Unparsable("2 mA", ThermalQuantity.Power));
        Assert.Contains("bare number of °C", C3dThermal.Unparsable("85 m", ThermalQuantity.Temperature));
        Assert.Null(C3dThermal.Unparsable("85 m"));                                   // Any: a sweep's end, whose variable may be anything
        Assert.Null(C3dThermal.UnparsableTime("1 ms"));
        Assert.Contains("not a time", C3dThermal.UnparsableTime("1 m"));
    }

    /// <summary>A VAR may be declared a power (the Variables panel offers mW and W): either resolves to watts with no error, and
    /// a heat source reading it gets that value. W is accepted on a VAR only — a dimension field in W is still no length.</summary>
    [Fact]
    public void AVarDeclaredInWattsOrMilliwattsResolvesToWatts()
    {
        var doc = new C3dDocument();
        doc.Variables.Add(new C3dVariable { Name = "Pw", Expression = "0.5", Unit = "W" });
        doc.Variables.Add(new C3dVariable { Name = "Pm", Expression = "250", Unit = "mW" });
        var res = C3dResolver.Resolve(doc, C3dCell.None);
        Assert.Empty(res.Errors);
        Assert.Equal(0.5, C3dThermal.Evaluate(res, "Pw", out _, ThermalQuantity.Power)!.Value, 12);
        Assert.Equal(0.25, C3dThermal.Evaluate(res, "Pm", out _, ThermalQuantity.Power)!.Value, 12);
        Assert.Null(C3dUnits.Engine("W", out string? fieldError));
        Assert.NotNull(fieldError);

        // explain --expr spells a value in the unit it carries: a power VAR is W, not metres; a mix claims no unit
        doc.Variables.Add(new C3dVariable { Name = "w", Expression = "10", Unit = "Mil" });
        doc.Variables.Add(new C3dVariable { Name = "a", Expression = "45", Unit = "Deg" });
        res = C3dResolver.Resolve(doc, C3dCell.None);
        Assert.Equal(["W", C3dResolver.BaseUnit, "rad", null], new[] { "Pm * 2", "w", "a", "w + Pm" }.Select(res.CarriedUnit));
    }

    /// <summary>A sweep's variable is picked from the view's names, a VAR offered the moment it is added, and a name that is no
    /// longer defined stays shown (check names it) rather than the picker going blank.</summary>
    [Fact]
    public void TheSweepPicker_OffersTheViewsNames_AndKeepsAnUndefinedOne()
    {
        var doc = new C3dDocument();
        doc.Variables.Add(new C3dVariable { Name = "Pdis", Expression = "1" });
        var res = C3dResolver.Resolve(doc, C3dCell.None);
        var setup = new EmSetup { Name = "T1", Problem3D = Em3dProblemType.Thermal, Thermal = new CemThermal { Sweep = [new CemThermalSweep { Var = "Pdx", Start = "0.5", Stop = "1.5", Points = 3 }] } };
        var vm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel("x.c3d", setup, embedded: true);
        vm.ThermalContext = new CircuitRF.Ui.Layout.Em.EmThermalContext(() => doc, () => res, () => null);
        var row = Assert.Single(vm.ThermalSweeps);
        Assert.Equal(["Pdis", "Pdx"], row.Choices);

        doc.Variables.Add(new C3dVariable { Name = "Pd", Expression = "2" });
        res = C3dResolver.Resolve(doc, C3dCell.None);
        vm.RefreshThermalVariables();
        Assert.Equal(["Pd", "Pdis", "Pdx"], row.Choices);
        Assert.Equal("Pdx", row.Var);
    }

    // ── brief-em3d-143 — a variable sweep is a plan of segments ─────────────────────────────────────────────────

    private static (C3dDocument Doc, C3dResolution Res) PowerVar(string unit = "W")
    {
        var doc = new C3dDocument();
        doc.Variables.Add(new C3dVariable { Name = "P", Expression = "1", Unit = unit });
        return (doc, C3dResolver.Resolve(doc, C3dCell.None));
    }

    private static CemSweepSegment Seg(SweepSegmentMode mode, string start, string? stop = null, int? points = null, string? step = null,
                                       CircuitRF.Core.Design.SweepKind kind = CircuitRF.Core.Design.SweepKind.Linear)
        => new() { Mode = mode, Kind = kind, Start = start, Stop = stop, Points = points, Step = step };

    private static (double[]? Values, List<string> Problems) Axis(params CemSweepSegment[] plan)
    {
        var (doc, res) = PowerVar();
        var problems = new List<C3dThermal.SweepProblem>();
        var v = C3dThermal.SweepAxis(new CemThermalSweep { Var = "P", Plan = [.. plan] }, res, C3dThermal.SweepUnitFamily(doc, res, "P"), problems);
        return (v, [.. problems.Select(p => $"{p.Segment}: {p.Text}")]);
    }

    /// <summary>Gate 2 — the segments are spaced as a frequency segment is, then unioned, rising and without repeats; a
    /// logarithmic point count is spaced by decades.</summary>
    [Fact]
    public void Gate2_TheSegmentsUnion_IntoOneRisingAxis()
    {
        var (lin, _) = Axis(Seg(SweepSegmentMode.Single, "0.5 W"), Seg(SweepSegmentMode.Points, "1 W", "2 W", points: 3),
                            Seg(SweepSegmentMode.Step, "2 W", "3 W", step: "500 mW"));
        Assert.Equal([0.5, 1, 1.5, 2, 2.5, 3], lin!.Select(x => Math.Round(x, 12)));
        var (log, _) = Axis(Seg(SweepSegmentMode.Points, "0.1", "10", points: 3, kind: CircuitRF.Core.Design.SweepKind.Log));
        Assert.Equal([0.1, 1, 10], log!.Select(x => Math.Round(x, 12)));
    }

    /// <summary>Gate 3 — each malformed segment is refused, naming its segment; nothing is expanded.</summary>
    [Fact]
    public void Gate3_AMalformedSegmentIsRefused_NamingIt()
    {
        var log = CircuitRF.Core.Design.SweepKind.Log;
        Assert.Contains("empty Plan", Assert.Single(Axis().Problems));
        Assert.Equal("1: over 0 points; at least 1", Assert.Single(Axis(Seg(SweepSegmentMode.Points, "1", "2", points: 0)).Problems));
        Assert.Equal("1: states no Points", Assert.Single(Axis(Seg(SweepSegmentMode.Points, "1", "2")).Problems));
        Assert.Contains("a step above 0", Assert.Single(Axis(Seg(SweepSegmentMode.Step, "1", "2", step: "0")).Problems));
        Assert.Contains("swap Start and Stop", Assert.Single(Axis(Seg(SweepSegmentMode.Step, "2", "1", step: "0.5")).Problems));
        Assert.Contains("not above 0", Assert.Single(Axis(Seg(SweepSegmentMode.Points, "0", "1", points: 3, kind: log)).Problems));
        Assert.Contains("ratio between values", Assert.Single(Axis(Seg(SweepSegmentMode.Step, "1", "10", step: "1", kind: log)).Problems));
        Assert.Contains("not a power", Assert.Single(Axis(Seg(SweepSegmentMode.Points, "1 mm", "2", points: 3)).Problems));
        Assert.Contains("at most 10,000", Assert.Single(Axis(Seg(SweepSegmentMode.Step, "0", "1", step: "1e-6")).Problems));
        var (values, problems) = Axis(Seg(SweepSegmentMode.Single, "1"), Seg(SweepSegmentMode.Step, "1", "2", step: "0"));
        Assert.Null(values);
        Assert.StartsWith("2: ", Assert.Single(problems));
    }

    /// <summary>Gate 1 — every shipped thermal setup's sweep (the plain range) reads and writes back unchanged, and a plan of one
    /// linear point-count segment is written as that plain range, so a file that never used a plan never changes shape.</summary>
    [Fact]
    public void Gate1_TheShippedSweepsRoundTrip_AndOneLinearSegmentIsThePlainRange()
    {
        int sweeps = 0;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "examples"), "*.c3d", SearchOption.AllDirectories))
            foreach (var setup in JsonDocument.Parse(File.ReadAllText(file)).RootElement.TryGetProperty("Setups", out var all) ? all.EnumerateArray() : default)
            {
                if (!setup.TryGetProperty("Thermal", out var th) || !th.TryGetProperty("Sweep", out var raw)) continue;
                var back = EmSetupPersistence.ToEmbedded(EmSetupPersistence.FromEmbedded(setup)).GetProperty("Thermal").GetProperty("Sweep");
                Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(raw.GetRawText()),
                                                                      System.Text.Json.Nodes.JsonNode.Parse(back.GetRawText())), file);
                sweeps++;
            }
        Assert.True(sweeps > 0);
        var plain = CemThermalSweep.Of("P", [Seg(SweepSegmentMode.Points, "1", "2", points: 5)]);
        Assert.Equal(("1", "2", (int?)5, (List<CemSweepSegment>?)null), (plain.Start, plain.Stop, plain.Points, plain.Plan));
        Assert.Null(CemThermalSweep.Of("P", [Seg(SweepSegmentMode.Single, "1")]).Start);
    }

    /// <summary>A sweep reaches the solve only through a heat source's power as the SETUP gives it — its Sources override, else
    /// the source's own power — or another value of the setup, through any VAR between. With two sources, the one whose power
    /// reads the variable is swept and the other is not; a variable nothing reads is warned about (every point the same solve).</summary>
    [Fact]
    public void ASweepReachesTheSolve_OnlyThroughWhatTheSetupReads()
    {
        var doc = new C3dDocument();
        doc.Variables.Add(new C3dVariable { Name = "Pdis", Expression = "1", Unit = "W" });
        doc.Variables.Add(new C3dVariable { Name = "Q", Expression = "Pdis * 2" });
        doc.HeatSources.Add(new C3dHeatSource { Name = "PA", Power = "1" });
        doc.HeatSources.Add(new C3dHeatSource { Name = "Driver", Power = "0.2" });
        var res = C3dResolver.Resolve(doc, C3dCell.None);
        bool Reads(CemThermal t) => C3dThermal.SolveReads(t, doc, res).Contains("Pdis");

        Assert.False(Reads(new CemThermal()));                                                         // no source reads it
        Assert.True(Reads(new CemThermal { Sources = [new CemThermalSource { Name = "PA", Power = "Q" }] }));   // through Q
        doc.HeatSources[1].Power = "Pdis";
        Assert.True(Reads(new CemThermal()));                                                          // Driver's own power
        Assert.False(Reads(new CemThermal { Sources = [new CemThermalSource { Name = "Driver", Power = "0.2" }] }));  // overridden
        var warned = C3dThermal.D.SweepUnread("T1", "Pdis", "'PA' has the power '1'");
        Assert.Equal(CircuitRF.Diagnostics.DiagnosticSeverity.Warning, warned.Severity);
    }

    /// <summary>R-em3d143-6 — the page shows each segment as a card offering the variable's units, and a mode change writes the
    /// plan back at once (one segment that stops being a linear point-count range is a plan).</summary>
    [Fact]
    public void ThePage_ShowsTheSegments_AndWritesThePlan()
    {
        var (doc, _) = PowerVar("mW");
        var res = C3dResolver.Resolve(doc, C3dCell.None);
        var setup = new EmSetup
        {
            Name = "T1", Problem3D = Em3dProblemType.Thermal,
            Thermal = new CemThermal { Sweep = [new CemThermalSweep { Var = "P", Start = "500 mW", Stop = "1.5 W", Points = 3 }] },
        };
        var vm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel("x.c3d", setup, embedded: true);
        EmSetup? written = null;
        vm.EmbeddedCommit = (_, after, _) => written = EmSetupPersistence.Deserialize(after);
        vm.ThermalContext = new CircuitRF.Ui.Layout.Em.EmThermalContext(() => doc, () => res, () => null);
        var card = Assert.Single(Assert.Single(vm.ThermalSweeps).Segments);
        Assert.Equal(["mW", "W"], card.UnitChoices);
        Assert.Equal(("500", "mW", "1.5", "W", "3"), (card.StartCoeff, card.StartUnit, card.StopCoeff, card.StopUnit, card.NumPointsExpr));

        vm.CommitThermal();
        Assert.Null(written);                                  // the page as built is the record: committing it writes nothing

        // a plan read from a file (no Start/Stop/Points keys) is also written back unchanged
        var planned = EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(new EmSetup
        {
            Name = "T2", Problem3D = Em3dProblemType.Thermal,
            Thermal = new CemThermal { Sweep = [CemThermalSweep.Of("P", [Seg(SweepSegmentMode.Single, "250 mW"), Seg(SweepSegmentMode.Points, "0.5 W", "1.5 W", points: 5)])] },
        }));
        var vm2 = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel("x.c3d", planned, embedded: true);
        EmSetup? written2 = null;
        vm2.EmbeddedCommit = (_, after, _) => written2 = EmSetupPersistence.Deserialize(after);
        vm2.ThermalContext = new CircuitRF.Ui.Layout.Em.EmThermalContext(() => doc, () => res, () => null);
        Assert.Equal(2, vm2.ThermalSweeps.Single().Segments.Count);
        vm2.CommitThermal();
        Assert.Null(written2);

        card.SetKindLogCommand.Execute(null);
        var plan = Assert.Single(written!.Thermal!.Sweep!).Plan!;
        Assert.Equal(CircuitRF.Core.Design.SweepKind.Log, Assert.Single(plan).Kind);
        Assert.Equal(("500 mW", "1.5 W", (int?)3), (plan[0].Start, plan[0].Stop, plan[0].Points));
    }

    /// <summary>A key a thermal section does not read, at any depth, is named by check (a warning: kept and written back).</summary>
    [Fact]
    public void AMisspeltNestedKey_IsNamed()
    {
        var doc = Clean();
        var node = System.Text.Json.Nodes.JsonNode.Parse(EmSetupPersistence.ToEmbedded(HotSetup()).GetRawText())!;
        node["Thermal"]!["Boundaries"]![0]!["Ambient"] = "25";
        node["Thermal"]!["Zth"] = new System.Text.Json.Nodes.JsonObject { ["PerDecde"] = 4 };
        doc.Setups = [JsonDocument.Parse(node.ToJsonString()).RootElement.Clone()];
        var unread = Findings(doc, WriteC3d(Workspace(), "Cell", doc)).Where(d => d.Id == "c3d.key.unread").Select(d => d.Render()).ToList();
        Assert.Equal(2, unread.Count);
        Assert.Contains(unread, m => m.Contains("'Ambient'") && m.Contains("boundary on 'flange/zmin'"));
        Assert.Contains(unread, m => m.Contains("'PerDecde'") && m.Contains("Zth"));
    }

    /// <summary>A probe's Stat is what T(probe) reads, so T is accepted on a face probe that states one and refused on one that
    /// does not.</summary>
    [Fact]
    public void AProbesStat_IsWhatTReads()
    {
        var doc = Clean();
        var res = C3dResolver.Resolve(doc, C3dCell.Of(WriteC3d(Workspace(), "Cell", doc)));
        Assert.Null(C3dThermal.MeasureProblem("x = T(die_top)", doc, res));
        doc.Probes[0].Stat = null;
        Assert.Contains("probe stating a Stat", C3dThermal.MeasureProblem("x = T(die_top)", doc, res));
    }

    /// <summary>An effective block's box and a symmetry plane's coordinate take expressions, as their doc comments say.</summary>
    [Fact]
    public void EffectiveBlocksAndSymmetryPlanes_TakeExpressions()
    {
        var doc = Clean();
        doc.EffectiveBlocks = [new C3dEffectiveBlock { Name = "blk", Min = new(0, 0, 0), Size = new(100 * Um, 100 * Um, 100 * Um) }];
        doc.SymmetryPlanes = [new C3dSymmetryPlane { Axis = C3dAxis.X, At = 0 }];
        C3dBindings.SetExpr(doc.EffectiveBlocks[0], C3dBindings.SpecOf(typeof(C3dEffectiveBlock), nameof(C3dEffectiveBlock.Size))!, 0, new C3dExpr("wf", "Um"));
        C3dBindings.SetExpr(doc.SymmetryPlanes[0], C3dBindings.SpecOf(typeof(C3dSymmetryPlane), nameof(C3dSymmetryPlane.At))!, 0, new C3dExpr("wf", "Um"));
        string path = WriteC3d(Workspace(), "Cell", doc);
        var back = C3dPersistence.LoadFromFile(path);
        Assert.True(C3dResolver.Resolve(back, C3dCell.Of(path)).Ok);
        Assert.Equal(1000 * Um, back.EffectiveBlocks[0].Size.X);
        Assert.Equal(1000 * Um, back.SymmetryPlanes[0].At);
    }

    /// <summary>A VAR rename reaches a heat source's power and a thermal setup's expressions, and its uses list them (so a
    /// delete is refused while one reads it).</summary>
    [Fact]
    public void AVarRename_ReachesTheThermalExpressions()
    {
        var doc = Clean(withSetup: true);
        string path = WriteC3d(Workspace(), "Cell", doc);
        Assert.Contains(C3dVariableEdits.UsesOf(doc, "Ths"), u => u.Path == "Boundaries[flange/zmin].TempC");
        Assert.Contains(C3dVariableEdits.UsesOf(doc, "Pdiss"), u => u.Item == "fingers" && u.Path == "Power");
        Assert.Null(C3dVariableEdits.Rename(doc, C3dCell.Of(path), "Pdiss", "P_die"));
        Assert.Equal("P_die", doc.HeatSources[0].Power);
        var t = C3dSetups.Read(doc).Single().Setup!.Thermal!;
        Assert.Equal(("P_die", "P_die"), (t.Sources![0].Power, t.Sweep![0].Var));
        Assert.Equal("Rth = (Tmax(die_top) - Tavg(flange_bot)) / P_die", t.Measures![0]);
    }

    /// <summary>A probe renamed in a measure is renamed only where a probe function reads it — not a VAR or a measure's own
    /// name spelled the same.</summary>
    [Fact]
    public void AProbeRename_TouchesOnlyProbeCalls()
        => Assert.Equal("Tmax(hot) - p + Tavg(hot)", C3dExpressionText.RenameProbe("Tmax(p) - p + Tavg(p)", "p", "hot"));

    /// <summary>A setup renamed: the field plots pinned to it and the submodels cut from it follow.</summary>
    [Fact]
    public void ASetupRename_TakesItsPlotsAndSubmodels()
    {
        var doc = Clean(withSetup: true);
        var sub = HotSetup();
        sub.Name = "Sub";
        sub.Thermal!.Sweep = null;
        sub.Thermal.Submodel = new CemThermalSubmodel { From = "Hot", Region = "fingers_box" };
        doc.Setups.Add(EmSetupPersistence.ToEmbedded(sub));
        doc.FieldPlots = [new C3dFieldPlot { Name = "F1", Setup = "Hot" }];
        C3dThermal.RenameSetupReferences(doc, "Hot", "Whole");
        Assert.Equal("Whole", doc.FieldPlots[0].Setup);
        Assert.Equal("Whole", C3dSetups.Read(doc).Single(s => s.Name == "Sub").Setup!.Thermal!.Submodel!.From);
    }

    /// <summary>A sheet source with a hole collects, from the coplanar surfaces its bounding box meets, only those on the
    /// sheet: a triangle's centroid in the sheet's own frame decides.</summary>
    [Fact]
    public void ASheetWithAHole_HeatsOnlyTheSheet()
    {
        var square = new List<Point2> { new(0, 0), new(1e-3, 0), new(1e-3, 1e-3), new(0, 1e-3) };
        var hole = new List<Point2> { new(4e-4, 4e-4), new(6e-4, 4e-4), new(6e-4, 6e-4), new(4e-4, 6e-4) };
        var flat = new Em3dSheet("h", "", square, [hole], 2e-4, 0, 0);
        Assert.True(CircuitRF.Design.Thermal.ThermalRunService.OnSheet(flat, 1e-4, 1e-4, 2e-4));
        Assert.False(CircuitRF.Design.Thermal.ThermalRunService.OnSheet(flat, 5e-4, 5e-4, 2e-4));          // in the hole
        Assert.False(CircuitRF.Design.Thermal.ThermalRunService.OnSheet(flat, 1.2e-3, 5e-4, 2e-4));        // in the box, past a notch's edge
        // in a vertical frame: the outline's (x, y) are along world x and z
        var upright = flat with { Frame = new Em3dPlaneFrame(new CircuitRF.Engine.Em3d.Point3(0, 0, 0), new CircuitRF.Engine.Em3d.Point3(1, 0, 0), new CircuitRF.Engine.Em3d.Point3(0, 0, 1)) };
        Assert.True(CircuitRF.Design.Thermal.ThermalRunService.OnSheet(upright, 1e-4, 0, 1e-4));
        Assert.False(CircuitRF.Design.Thermal.ThermalRunService.OnSheet(upright, 5e-4, 0, 5e-4));
    }

    /// <summary>A plated via's barrel, bored by its air cylinder, is sized from its wall, not its box.</summary>
    [Fact]
    public void ABoredBarrel_IsSizedFromItsWall()
    {
        var barrel = new Em3dSolid("via", "Copper", Em3dRole.Conductor, new Em3dBox(new CircuitRF.Engine.Em3d.Point3(0, 0, 0), new CircuitRF.Engine.Em3d.Point3(300e-6, 300e-6, 1e-3)), 1);
        var bore = new Em3dSolid("bore", "Air", Em3dRole.Air, new Em3dBox(new CircuitRF.Engine.Em3d.Point3(25e-6, 25e-6, 0), new CircuitRF.Engine.Em3d.Point3(275e-6, 275e-6, 1e-3)), 2);
        var board = new Em3dSolid("board", "Fill", Em3dRole.Dielectric, new Em3dBox(new CircuitRF.Engine.Em3d.Point3(-5e-3, -5e-3, 0), new CircuitRF.Engine.Em3d.Point3(5e-3, 5e-3, 1e-3)), 0);
        var input = new GmshThermalInput([board, barrel], [], [], false, [], CircuitRF.Design.Thermal.ThermalLowerings.Sizing(null)) { Voids = [bore] };
        Assert.Equal(25e-6 / CircuitRF.Design.Thermal.ThermalLowerings.DefaultMinThroughThickness, GmshGeoWriter.ThermalSolidSizeM(input, barrel), 1e-12);
        // the board the barrel stands in is not bored by it: a small hole in a wide solid refines nothing
        Assert.Equal(1e-3 / CircuitRF.Design.Thermal.ThermalLowerings.DefaultMinThroughThickness, GmshGeoWriter.ThermalSolidSizeM(input, board), 1e-12);
    }

    // ── fixtures ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A die on a flange, a heat sheet on the die's top, probes, a mesh region and a contact override — clean.</summary>
    private static C3dDocument Clean(bool withSetup = false)
    {
        var flange = Box("flange", "Copper", 0, 0, 0, 1000, 1000, 200);
        C3dBindings.SetExpr(flange, C3dBindings.SpecOf(typeof(C3dBox), nameof(C3dBox.Size))!, 0, new C3dExpr("wf", "Um"));
        var doc = new C3dDocument
        {
            Objects = [flange, Box("die", "Die", 300, 300, 200, 400, 400, 100)],
            Variables =
            [
                new C3dVariable { Name = "wf", Expression = "1000", Unit = "Um" },
                new C3dVariable { Name = "h", Expression = "500", Unit = "Um" },
                new C3dVariable { Name = "fine", Expression = "5", Unit = "Um" },
                new C3dVariable { Name = "Pdiss", Expression = "2" },
                new C3dVariable { Name = "Ths", Expression = "25" },
            ],
            HeatSources = [new C3dHeatSource { Name = "fingers", Power = "Pdiss", Sheet = new C3dHeatSheet { Plane = C3dPlane.XY, Offset = 300 * Um, Rect = Rect(450, 450, 100, 100) } }],
            Probes =
            [
                new C3dProbe { Name = "die_top", Face = ["die/zmax"], Stat = C3dProbeStat.Max },
                new C3dProbe { Name = "flange_bot", Face = ["flange/zmin"], Stat = C3dProbeStat.Avg },
                new C3dProbe { Name = "ir", Spot = new C3dProbeSpot { Face = "die/zmax", Center = new(500 * Um, 500 * Um, 300 * Um), Diameter = 50 * Um } },
                new C3dProbe { Name = "pt", Point = new(500 * Um, 500 * Um, 250 * Um) },
            ],
            MeshRegions = [new C3dMeshRegion { Name = "fingers_box", Min = new(400 * Um, 400 * Um, 200 * Um), Size = new(200 * Um, 200 * Um, 100 * Um), SizeUm = 5 }],
            ContactResistances = [new C3dContactResistance { Between = ["die", "flange"], ResistanceM2KW = 1e-6 }],
        };
        if (withSetup) doc.Setups = [EmSetupPersistence.ToEmbedded(HotSetup())];
        return doc;
    }

    private static EmSetup HotSetup() => new()
    {
        Name = "Hot",
        Problem3D = Em3dProblemType.Thermal,
        Thermal = new CemThermal
        {
            Sources = [new CemThermalSource { Name = "fingers", Power = "Pdiss" }],
            Boundaries = [new CemThermalBoundary { Face = "flange/zmin", Kind = ThermalBoundaryKind.FixedT, TempC = "Ths" }],
            Sweep = [new CemThermalSweep { Var = "Pdiss", Start = "1", Stop = "10", Points = 10 }],
            Measures = ["Rth = (Tmax(die_top) - Tavg(flange_bot)) / Pdiss"],
        },
    };

    private static List<CircuitRF.Diagnostics.Diagnostic> Findings(C3dDocument doc, string path)
    {
        var res = C3dResolver.Resolve(doc, C3dCell.Of(path));
        Assert.True(res.Ok, string.Join(" ", res.Errors));
        var e = C3dElaborator.ElaborateOnce(doc, path, null);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        var found = C3dThermal.Places(doc).Concat(C3dThermal.Places(doc, e)).ToList();
        foreach (var s in C3dSetups.Read(doc).Where(s => s.Setup is { IsThermal: true }))
            found.AddRange(C3dThermal.Setup(s.Name, s.Setup!, doc, e, res));
        return found;
    }

    /// <summary>A 1 mm square of 100 µm dielectric, a ground sheet under it, a trace on top, a port, and a Palace setup.</summary>
    private static C3dDocument Microstrip()
    {
        var doc = new C3dDocument
        {
            Objects =
            [
                Box("sub", "Fill", 0, 0, 0, 1000, 1000, 100),
                new C3dSheet { Name = "trace", Material = "Copper", Plane = C3dPlane.XY, Offset = 100 * Um, Rect = Rect(0, 450, 1000, 100) },
                new C3dSheet { Name = "gnd", Material = "Copper", Plane = C3dPlane.XY, Offset = 0, Rect = Rect(0, 0, 1000, 1000) },
            ],
            Ports = [new C3dPort { Number = 1, Name = "P1", Plane = C3dPlane.YZ, Offset = 0, Rect = Rect(450, 0, 100, 100) }],
        };
        doc.Setups = [EmSetupPersistence.ToEmbedded(new EmSetup { Name = "S1", Solver3D = Em3dSolverId.Palace })];
        return doc;
    }

    private static C3dRect Rect(long u, long v, long du, long dv)
        => new() { Min = new C3dPoint2(u * Um, v * Um), Size = new C3dPoint2(du * Um, dv * Um) };

    private static C3dBox Box(string name, string material, long x, long y, long z, long dx, long dy, long dz)
        => new() { Name = name, Material = material, Min = new C3dPoint3(x * Um, y * Um, z * Um), Size = new C3dPoint3(dx * Um, dy * Um, dz * Um) };

    /// <summary>A workspace whose technology holds Copper and Die (with k), Plastic (without), Fill and Air.</summary>
    private string Workspace()
    {
        string ws = Path.Combine(_root, "ws" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ws);
        TechPersistence.SaveToFile(Path.Combine(ws, "tech.ctech"), new Technology
        {
            Name = "tech",
            Materials =
            [
                new TechMaterial { Name = "Copper", Sigma20 = 5.8e7, ThermalK = 400 },
                new TechMaterial { Name = "Die", Epsr = 12.9, ThermalK = 46 },
                new TechMaterial { Name = "Plastic", Epsr = 3 },
                new TechMaterial { Name = "Fill", Epsr = 2 },
                new TechMaterial { Name = "Air", Epsr = 1 },
            ],
        });
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
        return ws;
    }

    private static string WriteC3d(string ws, string cell, C3dDocument doc)
    {
        string dir = Path.Combine(ws, cell, "3d");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, cell + ".c3d");
        C3dPersistence.SaveToFile(path, doc);
        return path;
    }

    private static List<(double T, double Rho, double K)> Csv(string metal)
        => [.. File.ReadLines(Path.Combine(RepoRoot(), "testdata/thermal/metals", metal + ".csv"))
               .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith('T'))
               .Select(l => l.Split(','))
               .Select(c => (double.Parse(c[0], CultureInfo.InvariantCulture), double.Parse(c[1], CultureInfo.InvariantCulture),
                             double.Parse(c[2], CultureInfo.InvariantCulture)))];

    private static double RhoAt(List<(double T, double Rho, double K)> rows, double t)
    {
        for (int i = 0; i + 1 < rows.Count; i++)
            if (rows[i].T <= t && t <= rows[i + 1].T)
                return rows[i].Rho + (rows[i + 1].Rho - rows[i].Rho) * (t - rows[i].T) / (rows[i + 1].T - rows[i].T);
        throw new ArgumentOutOfRangeException(nameof(t));
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string cliDir = typeof(ThermalDocumentTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "CliDir").Value!;
        psi.ArgumentList.Add(Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll")));
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "circuitRF.slnx"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }
}
