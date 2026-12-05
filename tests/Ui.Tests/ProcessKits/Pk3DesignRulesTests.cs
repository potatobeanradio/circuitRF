// brief-pk-3-design-rules-from-a-manual.md — a manual's rules as DRC rules or as rules reported not checked, the four
// rule kinds the count justified (MaxWidth, MinLength, MaxLength, MaxEnclosure), and LVS recognition of a fingered FET.
// One test per claim, on the invented process (InventedProcess).

using System.Diagnostics;
using System.Reflection;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Ui.Layout.Drc;
using CircuitRF.Ui.Messages;
using Xunit;
using static CircuitRF.Ui.Tests.ProcessKits.InventedProcess;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class Pk3DesignRulesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crf-pk3-" + Guid.NewGuid().ToString("N"));

    public Pk3DesignRulesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    // ── R-pk3-5 — every row of the manual is checked or listed as not checked ──────────────────

    [Fact]
    public void EveryManualRow_IsACheckedRuleOrAnUncheckedOne_AndTheDeckValidates()
    {
        var tech = WithManual();
        var checkedNames = tech.DrcRules.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in Manual)
        {
            bool isChecked = checkedNames.Contains(row.Name);
            var notChecked = tech.UncheckedRules!.Where(u => u.Name == row.Name).ToList();
            Assert.True(isChecked != (notChecked.Count == 1), row.Name);
            Assert.Equal(row.Class is "Today" or "NewKind", isChecked);
            if (!isChecked) Assert.Equal(row.Class, notChecked[0].Reason);
        }
        Assert.DoesNotContain(TechValidation.Analyze(tech), p => p.Area == TechProblemArea.Drc);
    }

    [Fact]
    public void TheHandDrawnFet_MeetsEveryCheckedRule()
    {
        var result = DrcEngine.Run(Fet(fingers: 4), WithManual());
        Assert.True(result.Violations.Count == 0,
            string.Join("\n", result.Violations.Select(v => $"{v.RuleName} {v.Kind} {v.Marker}")));
        Assert.True(result.RulesEvaluated > 0);
    }

    /// <summary>Each checked rule, and a layout (µm) that breaks it exactly once.</summary>
    public static TheoryData<string> CheckedRules => new(Manual.Where(r => r.Class is "Today" or "NewKind").Select(r => r.Name));

    [Theory]
    [MemberData(nameof(CheckedRules))]
    public void EachCheckedRule_CatchesItsOwnViolatingLayout(string rule)
    {
        var s = new List<LayoutShape>();
        void Rect(LayerKey k, double x1, double y1, double x2, double y2)
            => s.Add(new RectShape { Layer = k, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) });

        switch (rule)
        {
            case "ME.1": Rect(Mesa, 0, 0, 3, 20); break;                                            // 3 wide
            case "OH.1": Rect(Mesa, 0, 0, 60, 20); Rect(Ohmic, 2, 2, 12, 18); Rect(Ohmic, 14, 2, 24, 18); break;   // 2 apart
            case "OH.2": Rect(Mesa, 0, 0, 20, 20); Rect(Ohmic, 1, 2, 10, 18); break;                 // 1 inside, one side
            case "GA.1": Rect(Mesa, 0, 0, 10, 120); Rect(Gate, 4, -2, 5, 122); break;                // 120 across
            case "GA.2": Rect(Mesa, 0, 0, 20, 30); Rect(Gate, 9, -2, 11, 32); break;                 // 2 long
            case "GA.3": Rect(Gate, 0, 0, 1, 20); break;                                             // on no mesa
            case "GA.4": Rect(Mesa, 0, 0, 30, 20); Rect(Ohmic, 2, 2, 12, 18); Rect(Gate, 11, -2, 12, 22); break;
            case "M1.3": Rect(Mesa, 0, 0, 20, 20); Rect(Metal1, 5, 5, 15, 15); break;                // no ohmic under it
            case "M1.4": Rect(Metal1, 0, 0, 60, 60); Rect(Metal1, 66, 0, 76, 60); break;             // 6 from a wide one
            case "TF.2": Rect(Res, 0, 0, 30, 5); Rect(Metal1, -10, -5, 10, 10); Rect(Metal1, 18, -5, 40, 10); break;      // 8 between
            case "TF.3": Rect(Res, 0, 0, 500, 5); Rect(Metal1, -10, -5, 10, 10); Rect(Metal1, 490, -5, 510, 10); break;   // 480
            case "BV.1": Rect(BackVia, 0, 0, 20, 50); Rect(Metal1, -8, -8, 28, 58); break;           // 50 long
            case "BV.2": Rect(BackVia, 0, 0, 20, 40); Rect(Metal1, -5, -8, 28, 48); break;           // 5 on one side
            case "CA.2": Rect(MimMet, 0, 0, 40, 40); Rect(Nitride, -3, -2, 42, 42); break;           // 3 on one side
            case "DI.1": Rect(Mesa, 0, 0, 10, 30); Rect(DiodeMk, -1, -1, 11, 31); Rect(Gate, 4, -2, 5, 32); break;      // 30 across
            default: throw new InvalidOperationException($"No layout for {rule}.");
        }

        var result = DrcEngine.Run(s, WithManual());
        Assert.True(result.Violations.Count(v => v.RuleName == rule) == 1,
            string.Join("\n", result.Violations.Select(v => $"{v.RuleName} {v.Kind} {v.Marker}")));
    }

    // ── R-pk3-6 — a run ends by naming what it did not check ─────────────────────────────────

    [Fact]
    public void ACleanRun_EndsTheMessagesPanelReport_WithEveryUncheckedRule()
    {
        var tech = WithManual();
        var sink = new Sink();
        DrcRunReport.Post(sink, DrcEngine.Run(Fet(), tech));

        var last = sink.Lines[^1];
        Assert.Equal(MessageLevel.Warning, last.Level);
        Assert.Contains($"{tech.UncheckedRules!.Count} rule(s)", last.Text, StringComparison.Ordinal);
        foreach (var u in tech.UncheckedRules!)
            Assert.Contains($"{u.Name} ({u.Reason})", last.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ReportsTheUncheckedRules_OnALayoutOfTheProcess()
    {
        TechPersistence.SaveToFile(Path.Combine(_dir, "process.ctech"), WithManual());
        string cellDir = CellFolder.CreateCellFolder(_dir, "Die");
        string layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        Directory.CreateDirectory(layoutDir);
        var view = new LayoutView { DbuPerMicron = Dbu, TechRef = "../../process.ctech" };
        view.Shapes.AddRange(Fet());
        string clay = Path.Combine(layoutDir, "Die.clay");
        LayoutPersistence.SaveToFile(clay, view);

        var run = RunCli("check", clay, "--json");
        Assert.Equal(0, run.ExitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(run.StdOut);
        var found = doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                       .SelectMany(p => p.Value.EnumerateArray())
                       .Where(d => d.ValueKind == System.Text.Json.JsonValueKind.Object
                                   && d.TryGetProperty("id", out var id) && id.GetString() == "check.drc.unchecked")
                       .Select(d => d.GetRawText()).ToList();
        string line = Assert.Single(found);
        Assert.Contains("OH.5 (NoRuleKind)", line, StringComparison.Ordinal);
        Assert.Contains("GN.2 (NotGeometric)", line, StringComparison.Ordinal);
    }

    // ── R-pk3-7 — LVS reads a hand-drawn FET's fingers and unit width ────────────────────────

    [Fact]
    public void Lvs_RecognisesTheHandDrawnFet_AndTheDiode_WithFingersAndUnitWidth()
    {
        var tech = WithManual();
        string cellDir = CellFolder.CreateCellFolder(_dir, "Fet");
        string layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        Directory.CreateDirectory(layoutDir);
        var view = new LayoutView { DbuPerMicron = Dbu };
        view.Shapes.AddRange(Fet(fingers: 4, unitWidth: 75));
        view.Shapes.AddRange(Diode(atX: 300));
        string clay = Path.Combine(layoutDir, "Fet.clay");
        LayoutPersistence.SaveToFile(clay, view);

        var netlist = LayoutRead.Read(view, clay, cellDir, tech, null, null, new LvsHierarchyContext { Recognize = true });

        var fet = Assert.Single(netlist.Devices, d => d.Type.Kind == DeviceKind.Transistor);
        Assert.Equal(4.0, Assert.IsType<double>(fet.Parameters["NOF"]));
        Assert.Equal(75.0, Assert.IsType<double>(fet.Parameters["UGW"]), 9);
        Assert.Equal(["G", "D", "S"], fet.Terminals.Select(t => t.Name));
        Assert.Equal(3, fet.Terminals.Select(t => t.NetIndex).Distinct().Count());

        var diode = Assert.Single(netlist.Devices, d => d.Type.Kind == DeviceKind.Diode);
        Assert.Equal(2.0, Assert.IsType<double>(diode.Parameters["N"]));
        Assert.Equal(50.0, Assert.IsType<double>(diode.Parameters["W"]), 9);
        Assert.Equal(2, diode.Terminals.Select(t => t.NetIndex).Distinct().Count());

        Assert.DoesNotContain(netlist.Notes, n => n.Id is "lvs.recognize.contacts-split" or "lvs.recognize.terminal-count"
                                                  or "lvs.pin.no-copper");
    }

    /// <summary>A two-finger Schottky diode: the FET's artwork under the diode marker, with its drain strapped to the
    /// sources so every contact is the cathode.</summary>
    private static IEnumerable<LayoutShape> Diode(double atX)
    {
        var shapes = Fet(fingers: 2);
        shapes.Add(new RectShape { Layer = DiodeMk, X1 = Um(-1), Y1 = Um(-1), X2 = Um(57), Y2 = Um(51) });
        shapes.Add(new RectShape { Layer = Metal2, X1 = Um(24), Y1 = Um(21), X2 = Um(32), Y2 = Um(45) });
        foreach (var r in shapes.Cast<RectShape>())
        {
            r.X1 += Um(atX);
            r.X2 += Um(atX);
        }
        return shapes;
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed class Sink : IMessageSink
    {
        public List<(MessageLevel Level, string Text)> Lines { get; } = [];
        public void Post(MessageLevel level, string text, string? filePath = null) => Lines.Add((level, text));
        public void Clear() => Lines.Clear();
    }

    private sealed record CliRun(int ExitCode, string StdOut, string StdErr);

    private static CliRun RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string cliDir = typeof(Pk3DesignRulesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                                                     .First(a => a.Key == "CliDir").Value!;
        psi.ArgumentList.Add(Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll")));
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return new CliRun(proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }
}
