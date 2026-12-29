using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Ui.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Schematic;
using CircuitRF.Diagnostics;
using CircuitRF.Ui.WBond;
using CircuitRF.WBond;
using Point3 = CircuitRF.WBond.Point3;
using RfCore.Data;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Packages;

/// <summary>Bond wires that land on a package's leads, on its pad, and on a die standing on that pad.</summary>
public sealed class PackageWireTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-pkgwire-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const int Dbu = 400;   // not the default, where a nanometre and a database unit are one number

    /// <summary>One wire from lead to lead, one from lead to pad, one from lead to a die on the pad, with the die's pads on the board's own
    /// top copper layer. Then the same wires with one thing moved at a time.</summary>
    [Theory]
    [InlineData("DFN-4x4-8")]
    [InlineData("SOIC-8-EP")]
    [InlineData("TO-248-4")]
    [InlineData("CER-780S-4")]
    public void AFootIsOnThePinItLandsOn(string code)
    {
        var clean = Run(code);
        Assert.DoesNotContain(clean, d => d.Severity >= DiagnosticSeverity.Warning);

        // Lead to lead, landed one lead along: both pins are named.
        var moved = Run(code, firstEndsOn: 2);
        string inside(int k) => PackageTypes.Find(code)!.Leads[k].Name + "i";
        Assert.Contains(moved, d => d.Severity == DiagnosticSeverity.Error);
        string said = string.Join("\n", moved);
        Assert.Contains(inside(1), said);
        Assert.Contains(inside(2), said);

        // The foot is on the lead and not on the land under it: wired to the outside pin, the two disagree.
        Assert.Contains(Run(code, firstStartsOutside: true), d => d.Severity == DiagnosticSeverity.Error);

        // A package moved from under its wires leaves them on nothing.
        Assert.Contains(Run(code, shiftMm: 40), d => d.Id == "lvs.wbond.foot-on-nothing");
    }

    /// <summary>A die of another technology inside the package is read in its own: its pads are on its wires' nets, and it is not an
    /// unconfirmed layer mapping that leaves it open.</summary>
    [Fact]
    public void ADieOfAnotherTechnologyIsReadInItsOwn()
        => Assert.DoesNotContain(Run("DFN-4x4-8", chip: true), d => d.Severity >= DiagnosticSeverity.Warning);

    /// <summary>A die with metal on its back under its pads: each foot is on the pad it is drawn on, the top metal there, and not on the
    /// back metal under it. Read on the back, every foot on the die was on one net and A was shorted to B. In the layout editor a foot on the
    /// die beside its pads stands on the die's top, not on the back metal inside it.</summary>
    [Fact]
    public void AFootOnADieIsOnItsTopMetalNotOnItsBack()
    {
        // Read flat, where the die's back metal is in the partition. It carries no pin of the die's, which is said as a warning.
        Assert.DoesNotContain(Run("DFN-4x4-8", chip: true, back: true), d => d.Severity >= DiagnosticSeverity.Error);

        var (view, clay, tech, placed, cellDir, _, _) = Board("DFN-4x4-8", chip: true, back: true);
        var chip = TechPersistence.LoadFromFile(Path.Combine(Path.GetDirectoryName(cellDir)!, "chip.ctech"));
        var vm = new CircuitRF.Ui.Layout.LayoutEditorViewModel(view, clay)
            { Technology = tech, ResolveTechAt = (techRef, _) => new(techRef!.EndsWith("chip.ctech") ? chip : tech, null, TechResolutionSource.None, []) };
        var (onPad, beside) = (vm.Bonds.SeatAt(placed.X - 300 * Dbu, placed.Y)!.Value, vm.Bonds.SeatAt(placed.X, placed.Y + 130 * Dbu)!.Value);
        output.WriteLine($"on the pad {onPad}, beside it {beside}");
        Assert.Equal(("U1", "U1"), (onPad.Name, beside.Name));
        Assert.InRange(Math.Abs(onPad.TopNm - beside.TopNm), 0, 10_000);
    }

    /// <summary>In the layout editor a foot put near a lead lands on it at its height, an array inside one package is computed over that
    /// package's pad, and a foot taken away to the board is an ordinary one again.</summary>
    [Fact]
    public void AFootDrawnNearALeadLandsOnIt()
    {
        var (view, clay, tech, placed, _, _, _) = Board("CER-780S-4");
        var vm = new CircuitRF.Ui.Layout.LayoutEditorViewModel(view, clay) { Technology = tech };
        vm.AttachWireDesign(new WBondDesign(), Path.ChangeExtension(clay, ".wBond"));
        var overlay = vm.WireOverlay!;
        (overlay.SnapToleranceNm, overlay.GridPitchNm, overlay.FootZNm) = (100_000, 0, 12_700);
        var spots = vm.Bonds.Spots.ToList();
        var (g1, g2, pad) = (Clipper2Lib.Clipper.GetBounds(spots[0].Region), Clipper2Lib.Clipper.GetBounds(spots[1].Region), spots[^1]);
        const long tol = 20 * Dbu;
        void Click(long x, long y) => overlay.OnPointerPressed(x, y, tol, default, 1);

        overlay.WireDrawArmed = true;
        long away = 60 * Dbu;   // off the lead by less than the tolerance
        Click((g1.left + g1.right) / 2, g1.bottom + away);
        Click((g2.left + g2.right) / 2, g2.bottom + away);
        overlay.WireDrawArmed = false;
        var array = Assert.Single(vm.WireEditor!.Design.Arrays);
        var wire = Assert.Single(array.Wires);
        Assert.Equal((spots[0].TopNm, spots[1].TopNm), (wire.Points[0].Z, wire.Points[^1].Z));
        Assert.Equal("PKG1 G1i", vm.WireEditor.LandingAt!(wire.Points[0]));
        Assert.Equal((pad.TopNm, "PKG1 flange"), (array.PlaneZNm, array.PlaneName));
        vm.SetCursorWorld((g1.left + g1.right) / 2.0, (g1.top + g1.bottom) / 2.0);
        Assert.Equal("PKG1 G1i", vm.ViaNetHoverText);
        double inside = vm.WireEditor.Readout.Rows[0].PartialPicoHenries;

        // The wire over the flange alone is the wire over a plane at that height.
        var same = new WBondDesign { Arrays = { new WireArray { Name = "G1", Wires = { new Wire { DiameterNm = wire.DiameterNm, Material = wire.Material,
            Points = [.. wire.Points.Select(p => p with { Z = p.Z - pad.TopNm })] } } } } };
        Assert.Equal(new WBondViewModel(same).Readout.Rows[0].PartialPicoHenries, inside, 6);

        // The far foot, dragged clear of the package.
        (long fx, long fy) = (LayoutUnits.NmToDbu(wire.Points[^1].X, Dbu), LayoutUnits.NmToDbu(wire.Points[^1].Y, Dbu));
        Click(fx, fy);
        overlay.OnPointerMoved(fx + 4000 * Dbu, fy + 9000 * Dbu, tol, true, default);
        overlay.OnPointerReleased(fx + 4000 * Dbu, fy + 9000 * Dbu);
        wire = vm.WireEditor.Design.Arrays[0].Wires[0];
        Assert.Equal((spots[0].TopNm, 12_700L), (wire.Points[0].Z, wire.Points[^1].Z));
        Assert.Null(vm.WireEditor.Design.Arrays[0].PlaneZNm);
        vm.WireEditor.Undo();
        Assert.Equal(pad.TopNm, vm.WireEditor.Design.Arrays[0].PlaneZNm);

        // A copy dragged off the package by its body stands on the board; the original stays.
        wire = vm.WireEditor.Design.Arrays[0].Wires[0];
        var middle = wire.Points[wire.Points.Count / 2];
        (long bx, long by) = (LayoutUnits.NmToDbu(middle.X, Dbu), LayoutUnits.NmToDbu(middle.Y, Dbu));
        vm.WireEditor.SelectAllWires();
        overlay.OnPointerPressed(bx, by, tol, Avalonia.Input.KeyModifiers.Alt, 1);
        overlay.OnPointerMoved(bx + 40_000 * Dbu, by, tol, true, Avalonia.Input.KeyModifiers.Alt);
        overlay.OnPointerReleased(bx + 40_000 * Dbu, by);
        var both = vm.WireEditor.Design.AllWires().ToList();
        Assert.Equal(2, both.Count);
        Assert.Equal([spots[0].TopNm, spots[1].TopNm, 12_700L, 12_700L], both.SelectMany(w => new[] { w.Points[0].Z, w.Points[^1].Z }));
        vm.WireEditor.Undo();

        // The package taken away: the same feet are on nothing, and over the board's plane.
        placed.X += 40_000 * Dbu;
        view.NotifyChanged();
        Assert.Null(vm.WireEditor.LandingAt!(wire.Points[0]));
        Assert.Null(vm.WireEditor.Design.Arrays[0].PlaneZNm);
    }

    /// <summary>In 3D the same wires stand on the tops of the package's own leads and pad, as does one drawn in the view from a lead to a die
    /// placed on the pad. In solve takes them; a body that is only drawn, or hidden, is refused by name, and so is a run with no bodies.</summary>
    [Theory]
    [InlineData("DFN-4x4-8")]
    [InlineData("SOIC-8-EP")]
    [InlineData("TO-248-4")]
    [InlineData("CER-780S-4")]
    public void In3DAFootStandsOnTheLeadItself(string code)
    {
        var (view, clay, tech, placed, cellDir, _, die) = Board(code);
        view.Instances.RemoveAt(1);   // the die is placed in 3D
        LayoutPersistence.SaveToFile(clay, view);
        var type = PackageTypes.Find(code)!;
        var spots = PackageBonds.Of(view, clay, tech).Spots.ToList();
        Point3 On(int k)
        {
            var b = Clipper2Lib.Clipper.GetBounds(spots[k].Region);
            return new(LayoutUnits.DbuToNm((b.left + b.right) / 2, Dbu), LayoutUnits.DbuToNm((b.top + b.bottom) / 2, Dbu), spots[k].TopNm);
        }
        var bare = On(spots.Count - 1);
        bare = bare with { X = bare.X + 900_000 };
        var design = new WBondDesign { Arrays = { Wire("G1", On(0), On(1)), Wire("G2", On(3), bare) } };
        WBondIo.WriteFile(Path.ChangeExtension(clay, ".wBond"), design);

        string root = Path.GetDirectoryName(cellDir)!, c3d = Path.Combine(root, "View", "3d", "View.c3d"), cws = Path.Combine(root, ".cws");
        C3dDocument Doc(C3dPackageBodies bodies) => new()
            { Instances = [new C3dInstance { Name = "U1", CellRef = "../../Amp", View = C3dInstanceView.Layout, PackageBodies = bodies }] };
        C3dElaboration Elaborate(C3dDocument d) => C3dElaborator.ElaborateOnce(d, c3d, cws);
        static (double Min, double Max) Z(C3dElaboration e, string name)
        {
            var b = Em3dProblem.Bounds(e.Solids.Single(s => s.Name == name).Primitive);
            return (b.Item3, b.Item6);
        }

        var doc = Doc(C3dPackageBodies.InSolve);
        var e = Elaborate(doc);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        string lead0 = $"U1/PKG1/{type.Leads[0].Name}", lead3 = $"U1/PKG1/{type.Leads[3].Name}", padName = $"U1/PKG1/{spots[^1].Pin[..^1]}";
        double leadTop = Z(e, lead0).Max, padTop = Z(e, padName).Max;
        output.WriteLine($"{code}: lead top {leadTop * 1e3:F4} mm, pad top {padTop * 1e3:F4} mm");
        var (g1, g2) = (e.Wires.Single(w => w.Name.EndsWith("G1/1")), e.Wires.Single(w => w.Name.EndsWith("G2/1")));
        Assert.Equal((lead0, lead3, padName), (g1.Start.Pad, g2.Start.Pad, g2.End.Pad));
        Assert.Equal(leadTop, Z(e, g1.Name).Min, 1e-9);                         // on it: no gap, no overlap
        Assert.Equal(Math.Min(leadTop, padTop), Z(e, g2.Name).Min, 1e-9);
        Assert.Equal(padTop, g2.End.PadTopM, 1e-9);

        // A die standing on the pad, and a wire drawn in the view from a lead to it.
        var padBox = Em3dProblem.Bounds(e.Solids.Single(s => s.Name == padName).Primitive);
        var leadBox = Em3dProblem.Bounds(e.Solids.Single(s => s.Name == lead0).Primitive);
        static long Nm(double m) => (long)Math.Round(m * 1e9);
        var (px, py) = (Nm((padBox.Item1 + padBox.Item4) / 2), Nm((padBox.Item2 + padBox.Item5) / 2));
        doc.Instances.Add(new C3dInstance { Name = "D1", CellRef = "../../Die", View = C3dInstanceView.Layout, Placement = new C3dPlacement { Origin = new C3dPoint3(px, py, Nm(padTop)) } });
        var withDie = Elaborate(doc);
        Assert.True(withDie.Ok, string.Join(" ", withDie.Refusals));
        var metal = withDie.Solids.Where(s => s.Name.StartsWith("D1/") && s.Role == Em3dRole.Conductor).MaxBy(s => Em3dProblem.Bounds(s.Primitive).Item6)!;
        long dieTop = Nm(Em3dProblem.Bounds(metal.Primitive).Item6);
        // On the same lead as G1, off to the side of G1's wire that the pad is on.
        var (spot0, next) = (On(0), On(1));
        spot0 = Math.Abs(next.X - spot0.X) > Math.Abs(next.Y - spot0.Y) ? spot0 with { Y = spot0.Y + Math.Sign(py - spot0.Y) * 100_000 }
                                                                        : spot0 with { X = spot0.X + Math.Sign(px - spot0.X) * 100_000 };
        doc.Objects.Add(new C3dWire { Name = "w1", Material = "Gold", DiameterUm = 25.4, Points =
            [new(spot0.X, spot0.Y, Nm(leadTop)), new((spot0.X + px) / 2, (spot0.Y + py) / 2, Math.Max(dieTop, Nm(leadTop)) + 300_000), new(px, py, dieTop)] });
        var all = Elaborate(doc);
        Assert.True(all.Ok, string.Join(" ", all.Refusals));
        var w1 = all.Wires.Single(w => w.Name == "w1");
        Assert.Equal(lead0, w1.Start.Pad);
        Assert.StartsWith("D1/", w1.End.Pad);
        Assert.Equal(Math.Min(leadTop, dieTop * 1e-9), Z(all, "w1").Min, 1e-9);

        Em3dGenerationResult Problem(C3dDocument d) => C3dProblemAssembly.Assemble(
            new EmSetup { Solver3D = Em3dSolverId.Palace, Problem3D = Em3dProblemType.Eigenmode }, d, c3d, cws);
        var solved = Problem(doc);
        Assert.True(solved.Problem is not null, solved.Refusal);
        var by = Em3dPrecedence.Of(solved.Problem!);
        int Order(string name) => by.Of(solved.Problem!.Solids.Single(s => s.Name == name));
        var fills = solved.Problem!.Solids.Where(s => s.Name.StartsWith("U1/PKG1/") && s.Role != Em3dRole.Conductor).ToList();
        Assert.NotEmpty(fills);
        Assert.All(fills, f => Assert.True(Order("w1") > by.Of(f) && Order(lead0) > by.Of(f), f.Name));

        foreach (var bodies in new[] { C3dPackageBodies.Shown, C3dPackageBodies.Hidden })
        {
            string? why = Problem(Doc(bodies)).Refusal;
            Assert.Contains(lead0, why);
            Assert.Contains("In solve", why);
        }
        string? plain = Em3dGenerator.Generate(new EmSetup { Solver3D = Em3dSolverId.Palace, Problem3D = Em3dProblemType.Eigenmode },
                                               new EmLayoutSource(clay, view, tech, Dbu), tech).Refusal;
        output.WriteLine(plain);
        Assert.Contains("PKG1 " + spots[0].Pin, plain);
        Assert.Contains("In solve", plain);
    }

    /// <summary>Two dies placed in the layout, one over the other's end: the first stands on the pad and the second on the first, in 3D and for a
    /// foot put on either in the layout editor. Bring to Front turns them over, and undo turns them back.</summary>
    [Theory]
    [InlineData("DFN-4x4-8")]
    [InlineData("SOIC-8-EP")]
    [InlineData("TO-248-4")]
    [InlineData("CER-780S-4")]
    public void ADieStandsOnWhatIsUnderIt(string code)
    {
        var (view, clay, tech, placed, cellDir, _, die) = Board(code);
        view.Instances.Add(new LayoutInstance { CellRef = view.Instances[1].CellRef, X = placed.X + 500 * Dbu, Y = placed.Y, RefDes = "U2", SchematicId = "U2" });
        // Dies of a chip technology, drawn on its lower metal: no backside metal under the semiconductor, and the air gap above is no solid.
        var chip = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        TechPersistence.SaveToFile(Path.Combine(Path.GetDirectoryName(die)!, "chip.ctech"), chip);
        string dieClay = Path.Combine(CellFolder.SubFolderPath(die, ViewType.Layout), "Die.clay");
        var drawn = LayoutPersistence.LoadFromFile(dieClay);
        drawn.TechRef = Path.Combine("..", "..", "chip.ctech");
        var metal1 = chip.Stackup.Layers.Single(l => l.Name == "Metal1").DrawingLayers[0];
        foreach (var shape in drawn.Shapes) shape.Layer = metal1;
        foreach (var pin in drawn.Pins) pin.Layer = metal1;
        LayoutPersistence.SaveToFile(dieClay, drawn);

        var vm = new CircuitRF.Ui.Layout.LayoutEditorViewModel(view, clay)
            { Technology = tech, ResolveTechAt = (techRef, _) => new(techRef!.EndsWith("chip.ctech") ? chip : tech, null, TechResolutionSource.None, []) };
        string root = Path.GetDirectoryName(cellDir)!, c3d = Path.Combine(root, "View", "3d", "View.c3d"), cws = Path.Combine(root, ".cws");
        var doc = new C3dDocument { Instances = [new C3dInstance { Name = "M", CellRef = "../../Amp", View = C3dInstanceView.Layout, PackageBodies = C3dPackageBodies.InSolve }] };

        void Check(string lower, string upper)
        {
            LayoutPersistence.SaveToFile(clay, view);
            // A pad of each that the other does not cover.
            Point3 OnDie(string name, int xUm)
            {
                var inst = view.Instances.Single(i => i.RefDes == name);
                long x = inst.X + xUm * Dbu, y = inst.Y;
                var seat = vm.Bonds.SeatAt(x, y)!.Value;
                Assert.Equal(name, seat.Name);
                return new(LayoutUnits.DbuToNm(x, Dbu), LayoutUnits.DbuToNm(y, Dbu), seat.TopNm);
            }
            Point3 OnLead(int k)
            {
                var b = Clipper2Lib.Clipper.GetBounds(vm.Bonds.Spots.ElementAt(k).Region);
                return new(LayoutUnits.DbuToNm((b.left + b.right) / 2, Dbu), LayoutUnits.DbuToNm((b.top + b.bottom) / 2, Dbu), vm.Bonds.Spots.ElementAt(k).TopNm);
            }
            var (on1, on2) = (OnDie("U1", -300), OnDie("U2", 300));
            WBondIo.WriteFile(Path.ChangeExtension(clay, ".wBond"), new WBondDesign { Arrays = { Wire("G1", OnLead(0), on1), Wire("G2", OnLead(1), on2) } });

            var e = C3dElaborator.ElaborateOnce(doc, c3d, cws);
            Assert.True(e.Ok, string.Join(" ", e.Refusals));
            (double Min, double Max) Z(string prefix)
            {
                var all = e.Solids.Where(s => s.Name.StartsWith(prefix) && !s.Name.EndsWith("/Air")).Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
                return (all.Min(b => b.Item3), all.Max(b => b.Item6));
            }
            double pad = Z($"M/PKG1/{vm.Bonds.Spots.Last().Pin[..^1]}").Max;
            output.WriteLine($"{code}: pad {pad * 1e3:F4}, {lower} {Z($"M/{lower}/")}, {upper} {Z($"M/{upper}/")}");
            Assert.Equal(pad, Z($"M/{lower}/").Min, 1e-12);
            Assert.Equal(Z($"M/{lower}/").Max, Z($"M/{upper}/").Min, 1e-12);

            // The wires land on the dies, and the layout editor put their feet at the same heights, but for a thin film the chip's stackup has and
            // its artwork does not use: the layout editor reads the stackup, 3D the solids.
            var (w1, w2) = (e.Wires.Single(w => w.Name.EndsWith("G1/1")), e.Wires.Single(w => w.Name.EndsWith("G2/1")));
            Assert.StartsWith("M/U1/", w1.End.Pad);
            Assert.StartsWith("M/U2/", w2.End.Pad);
            Assert.Equal((on2.Z - on1.Z) * 1e-9, w2.End.PadTopM - w1.End.PadTopM, 0.5e-6);
            Assert.Equal((on1.Z - OnLead(0).Z) * 1e-9, w1.End.PadTopM - w1.Start.PadTopM, 0.5e-6);

            var solved = C3dProblemAssembly.Assemble(new EmSetup { Solver3D = Em3dSolverId.Palace, Problem3D = Em3dProblemType.Eigenmode }, doc, c3d, cws);
            Assert.True(solved.Problem is not null, solved.Refusal);
        }

        Check("U1", "U2");
        vm.SelectInstance(1);
        vm.BringSelectionToFront();
        Assert.Equal(["PKG1", "U2", "U1"], view.Instances.Select(i => i.RefDes));
        Assert.Equal("U1", vm.SingleSelectedInstance?.RefDes);
        Check("U2", "U1");
        vm.UndoRedo.Undo();
        Assert.Equal(["PKG1", "U1", "U2"], view.Instances.Select(i => i.RefDes));
        Assert.Equal("U1", vm.SingleSelectedInstance?.RefDes);
    }

    /// <summary>With no package: a chip of another technology stands on the board's copper, on its laminate, on the chip drawn before it, or hangs under
    /// the board, and the layout editor puts a wire's foot where 3D draws the metal. A cell of the board's own technology stays artwork.</summary>
    [Fact]
    public void AChipOfAnotherTechnologyStandsOnTheBoard()
    {
        string root = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N")[..8])).FullName;
        var (board, chip) = (ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz"), ShippedTechnologies.Load("mmic-GaAs_2LM_100um"));
        TechPersistence.SaveToFile(Path.Combine(root, "board.ctech"), board);
        TechPersistence.SaveToFile(Path.Combine(root, "chip.ctech"), chip);
        string cws = Path.Combine(root, ".cws");
        WorkspacePersistence.SaveToFile(cws, new CwsFile { DefaultTechRef = "chip.ctech" });
        var copper = board.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0];
        var metal1 = chip.Stackup.Layers.Single(l => l.Name == "Metal1").DrawingLayers[0];

        string Cell(string name, LayerKey layer, string? techRef, params LayoutInstance[] placed)
        {
            string dir = CellFolder.CreateCellFolder(root, name);
            var v = new LayoutView { DbuPerMicron = Dbu, TechRef = techRef };
            if (placed.Length == 0) v.Shapes.Add(new RectShape { Layer = layer, X1 = -500 * Dbu, Y1 = -500 * Dbu, X2 = 500 * Dbu, Y2 = 500 * Dbu });
            v.Instances.AddRange(placed);
            CellCreate.WriteLayoutView(dir, name, v);
            return dir;
        }
        LayoutInstance At(string cell, string name, int xUm, PlacementSide side = PlacementSide.Top)
            => new() { CellRef = "../../" + cell, X = xUm * Dbu, Y = 0, RefDes = name, SchematicId = name, Side = side };
        Cell("Chip", metal1, null);                       // follows the workspace's default, the chip's
        Cell("Pad", copper, "../../board.ctech");
        Cell("Module", copper, "../../board.ctech", At("Chip", "U5", 0));

        string cellDir = CellFolder.CreateCellFolder(root, "Board");
        var view = new LayoutView { DbuPerMicron = Dbu, TechRef = "../../board.ctech" };
        view.Instances.AddRange([At("Pad", "X1", 0), At("Chip", "U1", 200), At("Chip", "U2", 600), At("Chip", "U3", 5000), At("Chip", "U4", 9000, PlacementSide.Bottom), At("Module", "X2", 13000)]);
        string clay = CellCreate.WriteLayoutView(cellDir, "Board", view);
        string c3d = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.ThreeD), "Board.c3d");
        var doc = new C3dDocument { TechRef = "../../board.ctech", Instances = [new C3dInstance { Name = "M", CellRef = "..", View = C3dInstanceView.Layout }] };

        var e = C3dElaborator.ElaborateOnce(doc, c3d, cws);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        (double Min, double Max) Z(string prefix)
        {
            var all = e.Solids.Where(s => s.Name.StartsWith(prefix) && !s.Name.EndsWith("/Air")).Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
            return (all.Min(b => b.Item3), all.Max(b => b.Item6));
        }
        var pad = Z("M/Top Copper");
        Assert.Equal(pad.Max, Z("M/U1/").Min, 1e-12);
        Assert.Equal(Z("M/U1/").Max, Z("M/U2/").Min, 1e-12);
        Assert.Equal(pad.Min, Z("M/U3/").Min, 1e-12);          // bare laminate
        Assert.Equal(pad.Min, Z("M/X2/U5/").Min, 1e-12);
        Assert.Equal(e.Solids.Where(s => !s.Name.Contains("/U")).Min(s => Em3dProblem.Bounds(s.Primitive).Item3), Z("M/U4/").Max, 1e-12);
        Assert.Single(e.Solids, s => s.Name.StartsWith("M/Top Copper"));
        Assert.DoesNotContain(e.Warnings, w => w.Contains("Change Technology"));

        var vm = new CircuitRF.Ui.Layout.LayoutEditorViewModel(view, clay)
            { Technology = board, ResolveTechAt = (techRef, _) => new(techRef is null ? chip : board, null, TechResolutionSource.None, []) };
        FootSeat Seat(int xUm, long? z = null) => vm.Bonds.SeatAt(xUm * Dbu, 0, z)!.Value;
        Assert.Equal(("U1", "U2", "X2/U5", "U4"), (Seat(-200).Name, Seat(600).Name, Seat(13000).Name, Seat(9000, -5_000_000).Name));
        Assert.Null(vm.Bonds.SeatAt(-400 * Dbu, 0));            // the board's own pad
        Assert.Equal(Z("M/U2/").Max - Z("M/U3/").Max, (Seat(600).TopNm - Seat(5000).TopNm) * 1e-9, 0.5e-6);

        // The same board with no technology named follows the default, so 3D says which technology it was drawn in.
        view.TechRef = null;
        LayoutPersistence.SaveToFile(clay, view);
        Assert.Contains(C3dElaborator.ElaborateOnce(doc, c3d, cws).Warnings, w => w.Contains("'chip'") && w.Contains("Change Technology"));
    }

    /// <summary>In by lead 1, a bond wire to a capacitor, a bond wire back out by lead 7: the same S-parameters as the circuit with the package
    /// replaced by its leads' inductances and capacitances.</summary>
    [Fact]
    public void ThePackageIsItsLeadsToTheSimulation()
    {
        var m = new SchematicEditModel { SchematicDirectory = _root };
        var pkg = Place(m, SymbolKind.Package, "PKG1", 0);
        pkg.Parameters.Single(p => p.Name == "Package").Expression = "DFN-4x4-8";
        var wires = new WBondDesign { Arrays = { Wire("G1", new(0, 0, 25_400), new(800_000, 0, 125_400)), Wire("G2", new(1_000_000, 0, 125_400), new(1_900_000, 0, 25_400)) } };
        var wb = WBondPlacement.BuildCarrying(wires, "W1");
        (wb.X, wb.Y) = (6000, 0);
        wb.Parameters.Single(p => p.Name == "RefPin").Expression = "false";
        m.Components.Add(wb);
        foreach (var (pin, net) in new[] { (0, "in"), (6, "out"), (8, "0"), (9, "g1"), (15, "g2") }) Name(m, pkg, pin, net);
        foreach (var (pin, net) in new[] { (0, "g1"), (1, "mid"), (2, "mid"), (3, "g2") }) Name(m, wb, pin, net);
        string cnl = CnlWriter.Write(NetExtractor.Extract(m, "t").TestBench)
                   + "\nC:C1 mid 0 C=2 pF\nTerm:T1 in 0 Num=1 Z=50 Ohm\nTerm:T2 out 0 Num=2 Z=50 Ohm\n";

        var type = PackageTypes.Find("DFN-4x4-8")!;
        var lines = cnl.Split('\n').ToList();
        int at = lines.FindIndex(l => l.StartsWith("Package:PKG1"));
        string[] nets = lines[at].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..(type.PinCount + 1)];
        lines.RemoveAt(at);
        static string N(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        (string outer, string inner) = (nets[8], nets[17]);
        lines.Add($"R:RP {outer} {inner} R=0.0001 Ohm");
        for (int k = 0; k < type.Leads.Count; k++)
        {
            var (a, b, lead) = (nets[k], nets[type.OuterPinCount + k], type.Leads[k]);
            lines.Add($"R:R{k} {a} x{k} R=0.001 Ohm");
            lines.Add($"L:L{k} x{k} {b} L={N(lead.Inductance)}");
            lines.Add($"C:CA{k} {a} {outer} C={N(lead.Capacitance / 2)}");
            lines.Add($"C:CB{k} {b} {inner} C={N(lead.Capacitance / 2)}");
        }
        // Neighbouring leads couple: a mutual inductance between their L, and their Cm split between the ends (DOH-8).
        foreach (var c in type.Couplings)
        {
            lines.Add($"Mutual:K{c.A}_{c.B} Inductor1=\"L{c.A}\" Inductor2=\"L{c.B}\" M={N(c.Mutual)}");
            lines.Add($"C:CMA{c.A}_{c.B} {nets[c.A]} {nets[c.B]} C={N(c.Capacitance / 2)}");
            lines.Add($"C:CMB{c.A}_{c.B} {nets[type.OuterPinCount + c.A]} {nets[type.OuterPinCount + c.B]} C={N(c.Capacitance / 2)}");
        }
        Assert.NotEmpty(type.Couplings);
        double[] f = [0.5e9, 2e9, 6e9, 12e9];
        DataCube S(string text)
        {
            var (lib, bench) = new CircuitRF.Core.Netlist.CnlReader().Read(text);
            return SParameterEngine.Run(new Elaborator(lib).Elaborate(bench), f).Cubes["S"];
        }
        var (with, without) = (S(cnl), S(string.Join('\n', lines)));
        Assert.Equal(without.ComplexValues.Length, with.ComplexValues.Length);
        for (int i = 0; i < with.ComplexValues.Length; i++)
            Assert.True((with.ComplexValues[i] - without.ComplexValues[i]).Magnitude < 1e-9, $"{i}: {with.ComplexValues[i]} {without.ComplexValues[i]}");
        Assert.InRange(with.ComplexValues[2].Magnitude, 0.05, 0.9999);
    }

    /// <summary>Two inductors, a capacitor and a die inside a DFN: Update Layout leaves them out in one line and LVS is clean without them. The
    /// capacitor wired to the board as well is named with its net, and wired to the outside pins alone it is a board part.</summary>
    [Fact]
    public void WhatIsDrawnInsideIsNotOnTheBoard()
    {
        var (view, clay, tech, _, cellDir, schematicDir, die) = Board("DFN-4x4-8");
        view.Instances.Clear();
        string root = Path.GetDirectoryName(cellDir)!;
        SchematicEditModel Draw(string c1From, string c1To)
        {
            var m = new SchematicEditModel { SchematicDirectory = schematicDir };
            var pkg = Place(m, SymbolKind.Package, "PKG1", 0);
            pkg.Parameters.Single(p => p.Name == "Package").Expression = "DFN-4x4-8";
            foreach (var (pin, net) in new[] { (0, "in"), (6, "out"), (9, "gate"), (15, "drain"), (17, "pad") }) Name(m, pkg, pin, net);
            var (gx, gy) = m.PortWorldOf(pkg, m.PortDefsOf(pkg)[8]);
            m.Components.Add(new EditableComponent { InstanceName = "GND1", Symbol = SymbolKind.Ground, X = gx, Y = gy });
            var u1 = new EditableComponent { InstanceName = "U1", Symbol = SymbolKind.Generic, X = 8000, CellRef = Path.GetRelativePath(schematicDir, die) };
            m.Components.Add(u1);
            foreach (var (part, a, b) in new[] { (Place(m, SymbolKind.Inductor, "L1", 12000), "gate", "mid"), (Place(m, SymbolKind.Inductor, "L2", 16000), "d", "drain"),
                                                 (Place(m, SymbolKind.Capacitor, "C1", 20000), c1From, c1To), (u1, "mid", "d") })
            {
                if (part != u1) part.Parameters.Add(new EditableParameter { Name = "Footprint", Expression = "smt:0402@N" });
                Name(m, part, 0, a);
                Name(m, part, 1, b);
            }
            return m;
        }
        (LayoutView Layout, IReadOnlyList<SchematicLayoutPlanner.ReportLine> Lines, IReadOnlyList<string> None) Update(SchematicEditModel m)
        {
            var target = new LayoutView { DbuPerMicron = Dbu, TechRef = view.TechRef };
            var r = SchematicToLayoutGenerator.Run(m, target, schematicDir, root, Path.GetDirectoryName(clay)!, tech, "t.ctech", DiskCellResolver.Instance);
            r.Command!.Execute();
            foreach (var l in r.Lines) output.WriteLine($"{l.Severity} {l.Text}");
            return (target, r.Lines, r.NoLayoutWarnings);
        }
        IReadOnlyList<Diagnostic> Compare(SchematicEditModel m, LayoutView layout)
        {
            LayoutPersistence.SaveToFile(clay, layout);
            var found = LvsRun.Run(layout, clay, cellDir, tech, m, Path.Combine(schematicDir, "Amp.csch")).Diagnostics;
            foreach (var d in found) output.WriteLine($"{d.Severity} {d.Id} {d}");
            return found;
        }

        var model = Draw("mid", "pad");
        var (made, lines, none) = Update(model);
        Assert.Empty(none);
        Assert.DoesNotContain(lines, l => l.Severity == SchematicLayoutPlanner.ReportSeverity.Warning);
        Assert.Single(lines, l => l.Text == "4 parts inside PKG1 are not on the board");
        Assert.Equal(["PKG1"], made.Instances.Select(i => i.SchematicId).OfType<string>());
        var lvs = Compare(model, made);
        Assert.DoesNotContain(lvs, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.Contains("4 parts inside PKG1 are not on the board: C1, L1, L2, U1", Assert.Single(lvs, d => d.Id == "lvs.package.inside").ToString());

        // To the board as well: an error in the drawing.
        model = Draw("mid", "out");
        (made, lines, _) = Update(model);
        Assert.Single(lines, l => l.Severity == SchematicLayoutPlanner.ReportSeverity.Warning && l.Text.StartsWith("C1 ") && l.Text.Contains("'mid'") && l.Text.Contains("'out'"));
        var crossed = Assert.Single(Compare(model, made), d => d.Id == "lvs.package.crossed");
        Assert.Equal((DiagnosticSeverity.Error, true), (crossed.Severity, crossed.ToString().Contains("C1") && crossed.ToString().Contains("'out'")));

        // On the outside pins it is a board part.
        (made, lines, _) = Update(Draw("in", "out"));
        Assert.Single(lines, l => l.Text == "3 parts inside PKG1 are not on the board");
        Assert.Contains("C1", made.Instances.Select(i => i.SchematicId));
    }

    /// <summary>Two dies in a package: the upper one's pads meet the bumps on top of the lower one.</summary>
    [Fact]
    public void BumpsOnTheLowerDieInAPackageMeetTheUpperOne()
    {
        var (view, clay, tech, _, cellDir, _, die) = Board("DFN-4x4-8", chip: true);
        string root = Path.GetDirectoryName(cellDir)!, chipFile = Path.Combine(root, "chip.ctech");
        var chip = TechPersistence.LoadFromFile(chipFile);
        var metal = LayoutPersistence.LoadFromFile(Path.Combine(CellFolder.SubFolderPath(die, ViewType.Layout), "Die.clay")).Shapes[0].Layer;
        var type = BumpTypes.Install(chip, "Cu pillar 75", PlacementSide.Top, chip.Stackup.Layers.Single(l => l.DrawingLayers.Contains(metal)))!;
        TechPersistence.SaveToFile(chipFile, chip);
        string upper = CellFolder.CreateCellFolder(root, "Upper"), dieClay = Path.Combine(CellFolder.SubFolderPath(die, ViewType.Layout), "Die.clay");
        var drawn = LayoutPersistence.LoadFromFile(dieClay);
        CellCreate.WriteLayoutView(upper, "Upper", drawn);
        foreach (int x in new[] { -300, 300 }) drawn.Shapes.Add(new CircleShape { Layer = type.Layer, Cx = x * Dbu, R = 37 * Dbu });
        LayoutPersistence.SaveToFile(dieClay, drawn);
        var lower = view.Instances[1];
        view.Instances.Add(new LayoutInstance { CellRef = lower.CellRef.Replace("Die", "Upper"), X = lower.X, Y = lower.Y, MirrorX = true, FaceDown = true, RefDes = "U2", SchematicId = "U2" });
        LayoutPersistence.SaveToFile(clay, view);

        var parts = PackageBonds.Of(view, clay, tech).Parts.Parts;
        Assert.Equal(["U1", "U2"], parts.Select(p => p.Path));
        Assert.Empty(parts[0].Joints);
        Assert.Equal([(BumpEnd.Joined, "U1"), (BumpEnd.Joined, "U1")], parts[1].Joints.Select(j => (j.End, j.Under)));
    }

    /// <summary>A die face down on two leads and no bond wire anywhere: its bumps join it to the inside pins, and a pin on the wrong net is found.</summary>
    [Theory]
    [InlineData("a", "b", true)]
    [InlineData("b", "a", false)]
    public void ADieOnBumpsNeedsNoWire(string first, string second, bool clean)
    {
        var (view, clay, tech, _, cellDir, schematicDir, die) = Board("DFN-4x4-8", chip: true);
        string root = Path.GetDirectoryName(cellDir)!, chipFile = Path.Combine(root, "chip.ctech");
        var chip = TechPersistence.LoadFromFile(chipFile);
        var type = BumpTypes.Install(chip, "Cu pillar 75", PlacementSide.Top)!;
        TechPersistence.SaveToFile(chipFile, chip);
        var metal = BumpTypes.OuterConductor(chip, PlacementSide.Top)!.DrawingLayers[0];
        string dieClay = Path.Combine(CellFolder.SubFolderPath(die, ViewType.Layout), "Die.clay");
        var drawn = LayoutPersistence.LoadFromFile(dieClay);
        drawn.Shapes.Clear();
        drawn.Pins.Clear();
        var spots = PackageBonds.Of(view, clay, tech).Spots.ToList();
        foreach (var (name, lead) in new[] { ("A", 0), ("B", 3) })
        {
            var b = Clipper2Lib.Clipper.GetBounds(spots[lead].Region);
            long x = -(b.left + b.right) / 2, y = (b.top + b.bottom) / 2, half = 50 * Dbu;   // turned over, x is the other way
            drawn.Shapes.Add(new RectShape { Layer = metal, X1 = x - half, Y1 = y - half, X2 = x + half, Y2 = y + half });
            drawn.Shapes.Add(new CircleShape { Layer = type.Layer, Cx = x, Cy = y, R = 37 * Dbu });
            drawn.Pins.Add(new LayoutPin { Name = name, X = x, Y = y, WidthDbu = 50 * Dbu, Layer = metal });
        }
        LayoutPersistence.SaveToFile(dieClay, drawn);
        var u1 = view.Instances[1];
        (u1.X, u1.Y, u1.MirrorX, u1.FaceDown) = (0, 0, true, true);
        LayoutPersistence.SaveToFile(clay, view);

        var m = new SchematicEditModel { SchematicDirectory = schematicDir };
        var pkg = Place(m, SymbolKind.Package, "PKG1", 0);
        pkg.Parameters.Single(p => p.Name == "Package").Expression = "DFN-4x4-8";
        var part = new EditableComponent { InstanceName = "U1", Symbol = SymbolKind.Generic, X = 12000, CellRef = Path.GetRelativePath(schematicDir, die) };
        m.Components.Add(part);
        int outer = PackageTypes.Find("DFN-4x4-8")!.OuterPinCount;
        Name(m, pkg, outer, "a"); Name(m, pkg, outer + 3, "b");
        Name(m, part, 0, first); Name(m, part, 1, second);
        var (gx, gy) = m.PortWorldOf(pkg, m.PortDefsOf(pkg)[outer - 1]);
        m.Components.Add(new EditableComponent { InstanceName = "GND1", Symbol = SymbolKind.Ground, X = gx, Y = gy });

        var found = LvsRun.Run(view, clay, cellDir, tech, m, Path.Combine(schematicDir, "Amp.csch")).Diagnostics;
        foreach (var d in found) output.WriteLine($"{d.Severity} {d.Id} {d}");
        Assert.Equal(clean, !found.Any(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    private IReadOnlyList<Diagnostic> Run(string code, int firstEndsOn = 1, bool firstStartsOutside = false, double shiftMm = 0, bool chip = false,
                                          bool back = false)
    {
        var (view, clay, tech, placed, cellDir, schematicDir, die) = Board(code, chip, back);
        var type = PackageTypes.Find(code)!;
        var bonds = PackageBonds.Of(view, clay, tech);
        Assert.Equal(type.OuterPinCount, bonds.Spots.Count());
        Point3 On(int lead)
        {
            var spot = bonds.Spots.ElementAt(lead);
            Assert.Equal(type.PinNames[type.OuterPinCount + lead], spot.Pin);
            var b = Clipper2Lib.Clipper.GetBounds(spot.Region);
            return At((b.left + b.right) / 2, (b.top + b.bottom) / 2, spot.TopNm);
        }
        static Point3 At(long x, long y, long zNm) => new(LayoutUnits.DbuToNm(x, Dbu), LayoutUnits.DbuToNm(y, Dbu), zNm);
        var pad = On(type.Leads.Count);
        // The pad's own foot stands clear of the die.
        var bare = pad with { X = pad.X + 900_000 };
        var dieTop = At(placed.X - 300 * Dbu, placed.Y, pad.Z + 100_000);

        var design = new WBondDesign();
        design.Arrays.Add(Wire("G1", On(0), On(firstEndsOn)));
        design.Arrays.Add(Wire("G2", On(3), bare));
        design.Arrays.Add(Wire("G3", On(3), dieTop));
        placed.X += (long)(shiftMm * 1000 * Dbu);

        var m = new SchematicEditModel { SchematicDirectory = schematicDir };
        var pkg = Place(m, SymbolKind.Package, "PKG1", 0);
        pkg.Parameters.Single(p => p.Name == "Package").Expression = code;
        var wb = WBondPlacement.BuildCarrying(design, "W1");
        (wb.X, wb.Y) = (6000, 0);
        wb.Parameters.Single(p => p.Name == "RefPin").Expression = "false";
        m.Components.Add(wb);
        m.Components.Add(new EditableComponent { InstanceName = "U1", Symbol = SymbolKind.Generic, X = 12000, CellRef = Path.GetRelativePath(schematicDir, die) });

        int outer = type.OuterPinCount;
        Name(m, pkg, firstStartsOutside ? 0 : outer, "n1"); Name(m, wb, 0, "n1");
        Name(m, pkg, outer + 1, "n2"); Name(m, wb, 1, "n2");
        Name(m, pkg, outer + 3, "n3"); Name(m, wb, 2, "n3"); Name(m, wb, 4, "n3");
        Name(m, pkg, 2 * outer - 1, "n4"); Name(m, wb, 3, "n4");
        Name(m, wb, 5, "n5"); Name(m, m.Components[^1], 0, "n5");
        if (type.Surface is null) m.Components.Add(new EditableComponent { InstanceName = "GND1", Symbol = SymbolKind.Ground,
            X = m.PortWorldOf(pkg, m.PortDefsOf(pkg)[outer - 1]).X, Y = m.PortWorldOf(pkg, m.PortDefsOf(pkg)[outer - 1]).Y });

        var lvs = LvsRun.Run(view, clay, cellDir, tech, m, Path.Combine(schematicDir, "Amp.csch"), options: new LvsRunOptions { Flat = back });
        output.WriteLine($"── {code} {firstEndsOn} {firstStartsOutside} {shiftMm}");
        foreach (var d in lvs.Diagnostics) output.WriteLine($"{d.Severity} {d.Id} {d}");
        return lvs.Diagnostics;
    }

    private (LayoutView View, string Clay, Technology Tech, LayoutInstance Package, string CellDir, string SchematicDir, string Die) Board(string code,
                                                                                                                                        bool chip = false, bool back = false)
    {
        string root = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N")[..8])).FullName;
        var tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        TechPersistence.SaveToFile(Path.Combine(root, "t.ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(root, ".cws"), new CwsFile { DefaultTechRef = "t.ctech" });
        var top = tech.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0];
        string die = chip ? Die(root, Metal1(root, back), "chip.ctech", back) : Die(root, top);

        string cellDir = CellFolder.CreateCellFolder(root, "Amp");
        string schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic), layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        Directory.CreateDirectory(schematicDir);
        string land = GeneratedCellStore.GetOrCreate(root, $"smt:{code}@N", new Dictionary<string, PCellValue>(), tech, null, PCellLayerSelection.Default, out _);

        // Turned and mirrored, so a spot that ignored its placement would be somewhere else.
        var view = new LayoutView { DbuPerMicron = Dbu, TechRef = Path.Combine("..", "..", "t.ctech") };
        var placed = new LayoutInstance
        {
            CellRef = ExternalCellRef.MakeCellRef(layoutDir, land), X = 3000 * Dbu, Y = -2000 * Dbu, RotationDegrees = 90, MirrorX = true,
            RefDes = "PKG1", SchematicId = "PKG1",
        };
        view.Instances.Add(placed);
        view.Instances.Add(new LayoutInstance
            { CellRef = ExternalCellRef.MakeCellRef(layoutDir, die), X = placed.X, Y = placed.Y, RefDes = "U1", SchematicId = "U1" });
        string clay = CellCreate.WriteLayoutView(cellDir, "Amp", view);
        return (view, clay, tech, placed, cellDir, schematicDir, die);
    }

    private static WireArray Wire(string name, Point3 from, Point3 to)
    {
        var apex = new Point3((from.X + to.X) / 2, (from.Y + to.Y) / 2, Math.Max(from.Z, to.Z) + 300_000);
        return new WireArray { Name = name, Wires = { new Wire { DiameterNm = 25_400, Points = [from, apex, to] } } };
    }

    private static void Name(SchematicEditModel m, EditableComponent c, int port, string net)
    {
        var (x, y) = m.PortWorldOf(c, m.PortDefsOf(c)[port]);
        var wire = new EditableWire();
        wire.Points.Add((x, y));
        wire.Points.Add((x + (x < c.X ? -10 : 10), y));
        m.Wires.Add(wire);
        m.NetLabels.Add(new EditableNetLabel { X = wire.Points[1].X, Y = y, Name = net });
    }

    private static EditableComponent Place(SchematicEditModel m, SymbolKind kind, string name, double x)
    {
        var c = new EditableComponent { InstanceName = name, Symbol = kind, X = x };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 0))
            c.Parameters.Add(new EditableParameter { Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit, Dimension = dp.Dimension });
        m.Components.Add(c);
        return c;
    }

    /// <summary>Two bond pads joined by a strip, in a cell with a drawing of its own.</summary>
    private static readonly LayerKey Back = new(59, 0);

    private static LayerKey Metal1(string root, bool back = false)
    {
        var gaas = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        if (back)
        {
            gaas.Stackup.Layers.Single(l => l.Name == "Backside Metal").DrawingLayers = [Back];
            gaas.Layers.Add(new LayerDef { Key = Back, Name = "Back" });
        }
        TechPersistence.SaveToFile(Path.Combine(root, "chip.ctech"), gaas);
        return gaas.Stackup.Layers.Single(l => l.Name == "Metal1").DrawingLayers[0];
    }

    private static string Die(string root, LayerKey metal, string tech = "t.ctech", bool back = false)
    {
        string cellDir = CellFolder.CreateCellFolder(root, "Die"), schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic);
        var view = new LayoutView { DbuPerMicron = Dbu, TechRef = Path.Combine("..", "..", tech) };
        RectShape Box(double x1, double y1, double x2, double y2)
            => new() { Layer = metal, X1 = (long)(x1 * Dbu), Y1 = (long)(y1 * Dbu), X2 = (long)(x2 * Dbu), Y2 = (long)(y2 * Dbu) };
        // Read flat, a strip over both pads would join them: with a back the strip stops short of them.
        view.Shapes.AddRange([Box(-400, -100, -200, 100), Box(200, -100, 400, 100), back ? Box(-150, -20, 150, 20) : Box(-250, -20, 250, 20)]);
        if (back) { var under = Box(-450, -150, 450, 150); under.Layer = Back; view.Shapes.Insert(0, under); }   // drawn first, as a die is
        view.Pins.Add(new LayoutPin { Name = "A", X = -300 * Dbu, WidthDbu = 150 * Dbu, Layer = metal });
        view.Pins.Add(new LayoutPin { Name = "B", X = 300 * Dbu, WidthDbu = 150 * Dbu, Layer = metal });
        CellCreate.WriteLayoutView(cellDir, "Die", view);

        var m = new SchematicEditModel();
        foreach (var (name, n, x) in new[] { ("A", 1, -400.0), ("B", 2, 400.0) })
            m.Components.Add(new EditableComponent { InstanceName = name, Symbol = SymbolKind.Pin, X = x,
                                                     Parameters = { new EditableParameter { Name = "Num", Expression = n.ToString() } } });
        var wire = new EditableWire();
        foreach (var c in m.Components) wire.Points.Add(m.PortWorldOf(c, m.PortDefsOf(c)[0]));
        m.Wires.Add(wire);
        Directory.CreateDirectory(schematicDir);
        File.WriteAllText(Path.Combine(schematicDir, "Die.csch"), SchematicPersistence.Serialize(m));
        CircuitRF.Design.Symbol.SymbolPersistence.SaveToFile(Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Symbol), "Die.csym"),
            new CircuitRF.Design.Symbol.Symbol([], [new(-200, 0, 1, "A"), new(200, 0, 2, "B")], 2));
        string ccell = Path.Combine(cellDir, CellFolder.CcellFileName);
        var file = CellPersistence.LoadFromFile(ccell);
        file.NumPorts = 2;
        CellPersistence.SaveToFile(ccell, file);
        return cellDir;
    }
    /// <summary>DOH-7: a foot on a top pad's far edge was outside the pad (containment is half-open), so it fell to the die's back
    /// metal and was lowered inside the die. On the edge is on the pad.</summary>
    [Fact]
    public void AFootOnAPadsEdgeIsOnThePad()
    {
        var pad = new CircuitRF.Engine.Mom.PlanarPolygon([new(0, 0), new(100e-6, 0), new(100e-6, 80e-6), new(0, 80e-6)]);
        Assert.True(Em3dWires.OnOrInside(pad, 50e-6, 80e-6));
        Assert.True(Em3dWires.OnOrInside(pad, 100e-6, 40e-6));
        Assert.False(Em3dWires.OnOrInside(pad, 50e-6, 80.01e-6));
    }
}
