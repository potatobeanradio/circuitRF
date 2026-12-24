using CircuitRF.Diagnostics;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Ui.LineCalc;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

/// <summary>The Line Calculator's Place in 3D: its lines as solids with ports.</summary>
public class C3dLinesTests
{
    [Fact]
    public void EveryLineWithACrossSection_StandsUpWithItsPortsBetweenItsConductors()
    {
        string root = Path.Combine(Path.GetTempPath(), "crf-lines-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var part in Enum.GetValues<LineCalcPart>())
                foreach (string cutout in new[] { "0", "2", "shield" })   // a coax's pin off centre instead
                {
                    var vm = new LineCalcViewModel { Element = LineCalcElements.Of(part) };
                    if (!vm.CanPlace3D) continue;
                    if (cutout == "shield")
                    {
                        if (!vm.CanShield) continue;
                        vm.Shield = true;
                        vm.Details.First(d => d.Key == "Shield").Text = "1";
                        Assert.Contains("\"top_plane\"", vm.SolidLine(null).Copy.Content);
                    }
                    var box = vm.Details.First(d => d.Key == "Cutout");
                    if (cutout == "2" && !box.IsUsed && part != LineCalcPart.Coaxial) continue;
                    if (cutout == "2" && part == LineCalcPart.Coaxial) vm["Offset"].Text = "0.3";
                    if (box.IsUsed && cutout != "shield") box.Text = cutout;

                    var (copy, note) = vm.SolidLine(null);
                    var doc = new C3dDocument();
                    var choices = new C3dPasteChoices();
                    var plan = C3dFragment.Plan(doc, null, new(Path.Combine(root, "a.c3d"), null, new(null, null, []), null), copy);
                    foreach (var m in plan.Materials) choices.CreateMaterials.Add(m.Name);
                    var pasted = C3dFragment.Apply(doc, null, new(Path.Combine(root, "a.c3d"), null, new(null, null, []), null), copy, choices);
                    Assert.Null(pasted.Refusal);

                    string folder = Path.Combine(root, part + cutout);
                    Directory.CreateDirectory(folder);
                    TechPersistence.SaveToFile(Path.Combine(folder, "t.ctech"), new Technology { Name = "t", Materials = pasted.MaterialsToCreate });
                    doc.TechRef = "t.ctech";
                    C3dPersistence.SaveToFile(Path.Combine(folder, "a.c3d"), doc);

                    var stood = C3dElaborator.ElaborateOnce(doc, Path.Combine(folder, "a.c3d"), null);
                    Assert.True(stood.Ok, $"{part}, cutout {cutout}: {string.Join("; ", stood.Refusals)}");
                    // The checks say nothing of a port a run would refuse
                    foreach (var port in C3dPorts.Resolve(doc, C3dProblemAssembly.PortContext(null, doc, stood, null)))
                        Assert.True(port.Refusal is null, $"{part}, cutout {cutout}: {port.Refusal}");
                    var wrong = C3dPortChecks.For(doc, stood).Where(d => d.Severity > DiagnosticSeverity.Info).Select(C3dPortChecks.Text);
                    Assert.True(!wrong.Any(), $"{part}, cutout {cutout}: {string.Join("; ", wrong)}");
                    Assert.Equal(note is null ? vm.PortCount : 0, doc.Ports.Count);
                }
        }
        finally { Directory.Delete(root, true); }
    }
}
