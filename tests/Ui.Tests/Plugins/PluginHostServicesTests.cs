using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Cli;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Revision;
using CircuitRF.Ui.Tests.Layout.PCells;
using CircuitRF.Ui.Tests.Revision;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>
/// brief-plg-4 gates 1–6: a plugin's host calls are circuitRF's own verbs and models — <c>simulate</c> writes what
/// <c>circuitRF sparam</c> writes, <c>lineModel</c> is the elaborated part — every refusal leaves the session alive, a
/// cancelled request stops its run, and a <c>window</c> plugin places a cell and runs once at a time.
/// </summary>
[Collection(AppDataRootCollection.Name)]
public class PluginHostServicesTests
{
    private static string RepoRoot()
    {
        for (string? d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "VERSION")) && Directory.Exists(Path.Combine(d, "src"))) return d;
        throw new DirectoryNotFoundException("the repository root");
    }

    private static string CopyOfPatchAntenna(string scratch) => CopyOf("Patch Antenna", scratch);

    private static string CopyOf(string example, string scratch)
    {
        string from = Path.Combine(RepoRoot(), "examples", example), ws = Path.Combine(scratch, "ws");
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(ws, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
        return ws;
    }

    /// <summary>The host example, started with circuitRF's verbs: each update sends the host call its <c>call</c> holds.</summary>
    private static async Task<PluginSession> HostExample(string scratch, string? workspace = null)
    {
        var entry = PluginTestKit.Example("host");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, scratch) with { WorkspaceDir = workspace, Verbs = PluginVerbs.Instance });
        Assert.True(started.Ok, started.Failure?.Sentence);
        Assert.True((await started.Value!.HelloAsync()).Ok);
        return started.Value;
    }

    /// <summary>Sends <paramref name="call"/> inside an update and returns the hostReply the plugin received.</summary>
    private static async Task<JsonObject> Call(PluginSession session, JsonObject call)
    {
        var reply = await session.UpdateAsync(new JsonObject { ["call"] = call.ToJsonString() });
        Assert.True(reply.Ok, reply.Failure?.Sentence);
        return JsonNode.Parse((string)reply.Value!.Readouts["answer"]!)!.AsObject();
    }

    // ── gate 1: simulate is `circuitRF sparam` ─────────────────────────────────

    [PythonFact]
    public async Task Gate1_TheStubsSimulatedTouchstone_IsByteIdenticalToTheCliRunOnTheSameFile()
    {
        string scratch = PluginTestKit.NewScratch();
        string ws = CopyOfPatchAntenna(scratch);
        var entry = PluginTestKit.Example("stub");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, scratch) with { WorkspaceDir = ws, Verbs = PluginVerbs.Instance });
        Assert.True(started.Ok, started.Failure?.Sentence);
        await using var session = started.Value!;
        Assert.True((await session.HelloAsync()).Ok);
        var texts = entry.Manifest!.Params.Where(p => p.Kind != PluginParamKind.Readout)
            .ToDictionary(p => p.Name, p => PluginParams.StartingText(p, null, ws));
        var (values, errors) = PluginParams.Resolve(entry.Manifest.Params, texts, new PluginParamContext(ws));
        Assert.Empty(errors);

        var reply = await session.ActionAsync("simulate", values!);
        Assert.True(reply.Ok, reply.Failure?.Sentence);
        Assert.DoesNotContain(reply.Value!.Messages, m => m.IsError);
        Assert.Contains(reply.Value.Messages, m => m.Text.StartsWith("circuitRF simulated the circuit"));
        // Drawn beside the closed form's trace, from circuitRF's own result.
        Assert.Contains("S11_circuitRF", reply.Value.Views["response"]!["data"]!["cubes"]!.AsObject().Select(c => c.Key));

        string staged = Path.Combine(session.StagingDirectory, "circuit.s1p");
        string cli = Path.Combine(scratch, "cli.s1p");
        var (exit, stderr) = RunCli("sparam", Path.Combine(session.StagingDirectory, "circuit.cnl"), "-o", cli, "--workspace", ws);
        Assert.True(exit == 0, stderr);
        Assert.Equal(File.ReadAllBytes(cli), File.ReadAllBytes(staged));
        Assert.True(File.Exists(Path.Combine(session.StagingDirectory, "circuit.SP1.npy")));
    }

    // ── gate 2: lineModel is the part ──────────────────────────────────────────

    [PythonFact]
    public async Task Gate2_LineModel_IsTheElaboratedMicrostripTheLineCalculatorReports()
    {
        string scratch = PluginTestKit.NewScratch();
        string ws = CopyOfPatchAntenna(scratch);
        await using var session = await HostExample(scratch, ws);
        string substrate = PluginParams.SubstrateChoices(ws)[0];
        int sep = substrate.IndexOf(" : ", StringComparison.Ordinal);
        var tech = TechnologyResolver.LoadForPath(Path.Combine(ws, substrate[(sep + 3)..]))!;
        double width = 1.5e-3;
        double[] freqs = [1e9, 10e9];

        var answer = await Call(session, new JsonObject
        {
            ["call"] = "lineModel", ["line"] = "microstrip", ["substrate"] = substrate, ["width"] = width,
            ["freq"] = new JsonArray(freqs[0], freqs[1]),
        });
        Assert.Null(answer["error"]);

        for (int i = 0; i < freqs.Length; i++)
        {
            var calc = LineCalculator.Calculate(tech, new LineCalcRequest(substrate[..sep], [width], [], null, freqs[i]));
            Assert.Equal("MLIN", calc.ModelComponent);
            var line = calc.Rows.Single().Model!.Line;
            Assert.Equal(line.Z0,   (double)answer["z0"]![i]!,   1e-9 * line.Z0);
            Assert.Equal(line.Eeff, (double)answer["eeff"]![i]!, 1e-9 * line.Eeff);
        }
    }

    // ── gate 3: the adapter holds no logic ─────────────────────────────────────

    [Fact]
    public void Gate3_PluginHostServices_HoldsNoModelEquationNoResolverWalkAndNoEngineSetup()
    {
        string code = Regex.Replace(Regex.Replace(
            File.ReadAllText(Path.Combine(RepoRoot(), "src", "Design", "Plugins", "PluginHostServices.cs")),
            @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
        foreach (string forbidden in new[]
                 {
                     "Elaborat", "Engine", "Stamp(", "Math.", "Hammerstad", "Kirschning", "SubstrateResolver",
                     "Injection", "Directory.GetParent", ".Parent", "while", "for (", "CnlReader",
                 })
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"PluginHostServices.cs contains '{forbidden}'.");
    }

    // ── gate 4: refusals, and the session lives on ─────────────────────────────

    [PythonFact]
    public async Task Gate4_EachRefusalIsAHostReplyErrorWithASentence_AndTheSessionAnswersAfterwards()
    {
        string scratch = PluginTestKit.NewScratch();
        await using var session = await HostExample(scratch);
        string staging = session.StagingDirectory;
        File.WriteAllText(Path.Combine(staging, "em.cnl"),
            "Port:P1 in 0 Num=1 Z=50 Ohm\nR:R1 in 0 R=50 Ohm\nanalysis SP1 type=sparam start=1 stop=2 npts=3 Unit=GHz model=em\n");
        File.WriteAllText(Path.Combine(staging, "lp.cnl"),
            "Port:P1 in 0 Num=1 Z=50 Ohm\nR:R1 in 0 R=50 Ohm\nanalysis LP1 type=loadpull Tone=1 ToneUnit=GHz LoadTuner=TL SourceTuner=TS Grid=g.gam\n");
        File.WriteAllText(Path.Combine(staging, "board.cem"), "{}");
        string outside = Path.Combine(scratch, "outside.cnl");
        File.WriteAllText(outside, "Port:P1 in 0 Num=1 Z=50 Ohm\nR:R1 in 0 R=50 Ohm\nanalysis SP1 type=sparam start=1 stop=2 npts=3 Unit=GHz\n");

        var cases = new (JsonObject Call, string Expected)[]
        {
            (new() { ["call"] = "simulate", ["cnl"] = "em.cnl" },    PluginHostServices.EmRefused),
            (new() { ["call"] = "simulate", ["cnl"] = "board.cem" }, PluginHostServices.EmRefused),
            (new() { ["call"] = "simulate", ["cnl"] = "lp.cnl" },    PluginHostServices.LoadpullRefused),
            (new() { ["call"] = "simulate", ["cnl"] = outside },     "outside its staging folder"),
            (new() { ["call"] = "teleport" },                        "'teleport' is not a host call"),
        };
        foreach (var (call, expected) in cases)
        {
            var answer = await Call(session, call);
            Assert.Contains(expected, (string?)answer["error"] ?? "(no error)");
            Assert.Null(session.Fatal);
        }

        var after = await Call(session, new JsonObject { ["call"] = "evaluate", ["expr"] = "2 * 2.4 GHz", ["unit"] = "Hz" });
        Assert.Equal(4.8e9, (double)after["value"]!, 1e-3);
    }

    // ── gate 5: cancel stops the run ───────────────────────────────────────────

    [PythonFact]
    public async Task Gate5_CancellingDuringASimulate_StopsTheEngineRun_AndTheNextUpdateIsAnswered()
    {
        string scratch = PluginTestKit.NewScratch();
        await using var session = await HostExample(scratch);
        // 200 000 sweep points: seconds of engine work, cancelled the moment the busy bar says it started.
        File.WriteAllText(Path.Combine(session.StagingDirectory, "long.cnl"),
            "RX = 50\nPort:P1 in 0 Num=1 Z=50 Ohm\nR:R1 in 0 R=RX\n" +
            "analysis SP1 type=sparam start=1 stop=2 npts=3 Unit=GHz\n" +
            "analysis SW1 type=parametric_sweep Var=RX Inner=SP1 Start=1 Stop=1000 Npts=200000\n");

        using var cts = new CancellationTokenSource();
        string? busy = null;
        session.Progress += p => { if (p.Text is { } t) { busy = t; cts.Cancel(); } };
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = "long.cnl" };
        var cancelled = await session.UpdateAsync(new JsonObject { ["call"] = call.ToJsonString() }, cts.Token);
        Assert.Equal(PluginFailureKind.Cancelled, cancelled.Failure?.Kind);
        Assert.Equal(PluginHostServices.SimulatingText, busy);

        // The next update is answered, and the plugin reports the reply its cancelled call got: the run was stopped.
        var next = await session.UpdateAsync(new JsonObject { ["call"] = "" });
        Assert.True(next.Ok, next.Failure?.Sentence);
        var last = JsonNode.Parse((string)next.Value!.Readouts["last"]!)!.AsObject();
        Assert.Equal("The simulation was stopped.", (string?)last["error"]);
        Assert.False(File.Exists(Path.Combine(session.StagingDirectory, "long.SW1.npy")));
    }

    [PythonFact]
    public async Task ASimulatePastItsUpdatesDeadline_IsCutOffAndReported_AndTheSessionLives()
    {
        string scratch = PluginTestKit.NewScratch();
        var entry = PluginTestKit.Example("host");
        var started = PluginSession.Start(entry, PluginTestKit.Allowed(entry, scratch) with
        {
            Verbs = PluginVerbs.Instance, Deadlines = new PluginDeadlines { Simulate = TimeSpan.FromMilliseconds(200) },
        });
        await using var session = started.Value!;
        Assert.True((await session.HelloAsync()).Ok);
        File.WriteAllText(Path.Combine(session.StagingDirectory, "long.cnl"),
            "RX = 50\nPort:P1 in 0 Num=1 Z=50 Ohm\nR:R1 in 0 R=RX\n" +
            "analysis SP1 type=sparam start=1 stop=2 npts=3 Unit=GHz\n" +
            "analysis SW1 type=parametric_sweep Var=RX Inner=SP1 Start=1 Stop=1000 Npts=200000\n");

        var answer = await Call(session, new JsonObject { ["call"] = "simulate", ["cnl"] = "long.cnl" });
        Assert.Contains("did not finish within 0.2 s", (string?)answer["error"] ?? "(no error)");
        Assert.Null(session.Fatal);
    }

    // ── gate 6: a window plugin ────────────────────────────────────────────────

    [PythonAndGitFact]
    public async Task Gate6_AWindowPluginPlacesItsCell_AndASecondStartIsRefusedWhileItRuns()
    {
        using var ws = new GitWorkspace();
        File.WriteAllText(ws.GlobalConfig, "[user]\n\tname = A Designer\n\temail = designer@example.invalid\n");
        Assert.True(WorkspaceArming.Arm(ws.Root, CheckpointOrigin.SavePoint, true, null, true).Armed);

        var entry = PluginTestKit.Example("window");
        Assert.False(entry.Manifest!.HasHeadlessForm);
        var placedCell = new TaskCompletionSource<PluginPlacementResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = PluginTestKit.Allowed(entry, PluginTestKit.NewScratch(), "stay") with
        {
            WorkspaceDir = ws.Root,
            WindowPlaced = placed => Task.Run(() =>
            {
                var result = PluginPlacement.Place(new PluginPlacementRequest(ws.Root, entry.Manifest, placed.Cells.Single(), placed.Messages));
                placedCell.TrySetResult(result);
                return new PluginWindowAnswer([result.CellName], result.Outcome == PluginPlacementOutcome.Placed ? null : string.Join(" ", result.Refusals));
            }),
        };
        try
        {
            var started = PluginWindows.Start(entry, options);
            Assert.True(started.Ok, started.Failure?.Sentence);
            Assert.True((await started.Value!.HelloAsync()).Ok);

            var result = await placedCell.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(PluginPlacementOutcome.Placed, result.Outcome);
            Assert.True(File.Exists(Path.Combine(ws.Root, "attenuator", "schematic", "attenuator.cnl")));

            var again = PluginWindows.Start(entry, options);
            Assert.Equal(PluginFailureKind.AlreadyRunning, again.Failure?.Kind);
            Assert.Contains("already running", again.Failure!.Sentence);
        }
        finally
        {
            PluginWindows.CloseAll();
        }
        Assert.False(PluginWindows.IsRunning(entry.Manifest.Id));
    }

    [Fact]
    public void Gate6_AWindowPluginIsListedRunnable_WithTheOwnWindowNoteInItsTooltip()
    {
        var entry = PluginTestKit.Example("window");
        Assert.Null(CircuitRF.Ui.Plugins.PluginHost.UnavailableReason(entry));
        Assert.EndsWith(CircuitRF.Ui.Plugins.PluginsMenu.OwnWindowNote, CircuitRF.Ui.Plugins.PluginsMenu.Tip(entry));
        Assert.DoesNotContain(CircuitRF.Ui.Plugins.PluginsMenu.OwnWindowNote, CircuitRF.Ui.Plugins.PluginsMenu.Tip(PluginTestKit.Example("stub")));
    }

    /// <summary>DOH-16: a staged netlist lies in no workspace, so its microstrip took the standalone default substrate.
    /// Simulated for a session in a workspace, it reads the same line as the same netlist inside that workspace.</summary>
    [Fact]
    public void AStagedLine_IsSimulatedOnTheWorkspacesTechnology()
    {
        string scratch = PluginTestKit.NewScratch();
        string ws = CircuitRF.Design.Workspace.WorkspaceCreate.Create(scratch, "ws", "mmic-GaAs_2LM_100um").WorkspaceDir;
        string Run(string staging)
        {
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, "line.cnl"),
                "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\nMLIN:T1 a b W=30um L=500um\n" +
                "analysis SP1 type=sparam start=10 stop=20 npts=3 Unit=GHz\n");
            var answer = new PluginHostServices(staging, ws, PluginVerbs.Instance)
                .Answer(new JsonObject { ["call"] = "simulate", ["cnl"] = "line.cnl" }, null, CancellationToken.None, fromButton: true);
            Assert.True(answer["error"] is null, answer["error"]?.ToString());
            return string.Join("\n", File.ReadLines((string)answer["touchstone"]!).Where(l => !l.StartsWith('!')));
        }
        Assert.Equal(Run(Path.Combine(ws, "inside")), Run(Path.Combine(scratch, "staged")));
    }

    /// <summary>A long call moves the busy bar over the part it was given, forward only, with the plugin's own words: a swept run by its points, a report by its pictures.</summary>
    [Fact]
    public void ACallGivenPartOfTheBusyBar_MovesItOverThatPart()
    {
        string staging = PluginTestKit.NewScratch();
        var host = new PluginHostServices(staging, null, PluginVerbs.Instance);
        List<(double At, string? Text)> Heard(JsonObject call)
        {
            var heard = new List<(double, string?)>();
            call["progress"] = new JsonArray(0.2, 0.6);
            call["progressText"] = "Loadlines";
            var answer = host.Answer(call, null, CancellationToken.None, fromButton: true, bar: (at, text) => { lock (heard) heard.Add((at, text)); });
            Assert.True(answer["error"] is null, answer["error"]?.ToString());
            Assert.NotEmpty(heard);
            Assert.Equal(heard.Select(h => h.Item1).Order(), heard.Select(h => h.Item1));
            Assert.InRange(heard[0].Item1, 0.2, 0.6);
            Assert.Equal(0.6, heard[^1].Item1, 9);
            return heard;
        }
        File.WriteAllText(Path.Combine(staging, "sweep.cnl"), "global A = 1\nV_1Tone:V1 a 0 Vdc=0 V=A Freq=1e9 Phase=0\nR:R1 a 0 R=50\n"
            + "analysis HB1 type=hb Tone=1e9 MaxHarm=3\nanalysis SW type=parametric_sweep Var=A Start=1 Stop=400 Step=1 Inner=HB1\n");
        // reports are 40 ms apart at the least, so a short sweep may say only its end
        Assert.Contains(Heard(new JsonObject { ["call"] = "simulate", ["cnl"] = "sweep.cnl", ["analysis"] = "SW" }), h => h.Text?.EndsWith(" of 400", StringComparison.Ordinal) == true);

        File.WriteAllText(Path.Combine(staging, "line.s1p"), "# GHZ S MA R 50\n1 0.5 0\n2 0.4 10\n");
        var picture = new JsonObject { ["column"] = 0, ["picture"] = new JsonArray("plot", "line.s1p", "--trace", "cube=S,i=1,j=1,y=db20") };
        var said = Heard(new JsonObject { ["call"] = "report", ["name"] = "two", ["deck"] = new JsonObject
        {
            ["title"] = "Two", ["slides"] = new JsonArray(new JsonObject { ["title"] = "One", ["columns"] = new JsonArray(1, 1), ["items"] = new JsonArray(picture, picture.DeepClone()) }),
        } });
        Assert.Equal((0.4, "Loadlines, 1 of 2"), (Math.Round(said[0].At, 9), said[0].Text));
    }

    // ── transient, and what is not saved ────────────────────────────────────────

    private const string Rc = "V_Pulse:V1 in 0 V1=0 V2=1 Delay=1n Rise=0.1n\nR:R1 in out R=1 kOhm\nC:C1 out 0 C=1 pF\n" +
                              "analysis TR1 type=tran Stop=10n Step=0.1n RelTol=1e-6\n";

    /// <summary>An update may run a transient, and what it stages is the RC step; one that stops early is an error with the reason.</summary>
    [PythonFact]
    public async Task ATransient_IsRunFromAnUpdate_AndOneThatStopsEarlySaysWhy()
    {
        await using var session = await HostExample(PluginTestKit.NewScratch());
        File.WriteAllText(Path.Combine(session.StagingDirectory, "rc.cnl"), Rc);
        var answer = await Call(session, new JsonObject { ["call"] = "simulate", ["cnl"] = "rc.cnl" });
        Assert.True(answer["error"] is null, answer["error"]?.ToString());
        Assert.Contains("TR1/V", answer["cubes"]!.AsArray().Select(c => (string?)c));
        var v = RfCore.Export.DataSetImporter.Import((string)answer["result"]!).DataSet.CubesIn("TR1").First(c => c.Key == "V").Value;
        int nodes = v.Axes[1].Length, node = Array.IndexOf(v.Axes[1].Labels!, "out");
        double at = v.RealValues[60 * nodes + node];   // 6 ns: 5 ns after the step starts, whose 0.1 ns ramp is a delay of its half
        Assert.Equal(1 - Math.Exp(-(5.0 - 0.05)), at, 1e-3);

        // A run of ten million steps ends at its deadline, not at its Stop.
        File.WriteAllText(Path.Combine(session.StagingDirectory, "long.cnl"), Rc.Replace("Stop=10n Step=0.1n", "Stop=1m Step=0.1n MaxStep=0.1n"));
        var late = new PluginHostServices(session.StagingDirectory, null, PluginVerbs.Instance)
            .Answer(new JsonObject { ["call"] = "simulate", ["cnl"] = "long.cnl" }, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.Contains("did not finish within 0.3 s", (string?)late["error"] ?? "(no error)");

        File.WriteAllText(Path.Combine(session.StagingDirectory, "stop.cnl"),
            "Vdc:V1 in 0 Vdc=1\nR:R1 in out R=1 kOhm\nC:C1 out 0 C=1 nF\nSDD:X1 out 0 I[1,0]=-1e-3*_v1^3\n" +
            "analysis TR1 type=tran Stop=4e-6 Step=20e-9 InitialState=zero\n");
        Assert.Contains("the run stopped there", (string?)(await Call(session, new JsonObject { ["call"] = "simulate", ["cnl"] = "stop.cnl" }))["error"] ?? "(no error)");
        // asked for what there is, it gives the part before that
        var part = await Call(session, new JsonObject { ["call"] = "simulate", ["cnl"] = "stop.cnl", ["partial"] = true });
        Assert.True((bool?)part["partial"], part["error"]?.ToString());
        Assert.True(File.Exists((string?)part["result"]));
    }

    /// <summary><c>unsaved</c> is the window's list at the moment it is asked, and says when there is no window to ask.</summary>
    [PythonFact]
    public async Task Unsaved_IsAskedAfreshEachTime_AndIsUnknownWithNoWindow()
    {
        string scratch = PluginTestKit.NewScratch();
        var entry = PluginTestKit.Example("host");
        IReadOnlyList<string> open = ["/ws/a.csch"];
        await using var session = PluginSession.Start(entry, PluginTestKit.Allowed(entry, scratch) with { UnsavedFiles = _ => Task.FromResult(open) }).Value!;
        Assert.True((await session.HelloAsync()).Ok);
        var ask = new JsonObject { ["call"] = "unsaved" };
        var first = await Call(session, ask);
        Assert.True((bool)first["known"]!);
        Assert.Equal(["/ws/a.csch"], first["files"]!.AsArray().Select(f => (string?)f));
        open = [];
        Assert.Empty((await Call(session, ask))["files"]!.AsArray());

        Assert.False((bool)new PluginHostServices(scratch, null, null).Answer(ask, null, CancellationToken.None)["known"]!);
    }

    /// <summary>With no window, a schematic is its file: the netlist is <c>circuitRF netlist</c>'s, and every net on a pin is in it.</summary>
    [PythonFact]
    public async Task Schematic_WithNoWindow_IsTheNetlistVerbsOwn()
    {
        string scratch = PluginTestKit.NewScratch(), ws = CopyOf("Hierarchy", scratch);
        await using var session = await HostExample(scratch, ws);
        var answer = await Call(session, new JsonObject { ["call"] = "schematic", ["path"] = "Bench" });
        Assert.True(answer["error"] is null, answer["error"]?.ToString());
        Assert.False((bool)answer["live"]!);
        string csch = (string)answer["path"]!, cli = Path.Combine(scratch, "cli.cnl"), text = File.ReadAllText((string)answer["cnl"]!);
        Assert.Equal(0, RunCli("netlist", csch, "-o", cli).ExitCode);
        Assert.Equal(File.ReadAllText(cli), text);
        Assert.NotEmpty(answer["pins"]!.AsArray());
        Assert.Equal(Path.GetFullPath(ws), Path.GetFullPath((string)answer["base"]!));

        Assert.Contains("names its schematic as path", (string?)(await Call(session, new JsonObject { ["call"] = "schematic" }))["error"] ?? "(no error)");
        Assert.Contains("is not a schematic", (string?)(await Call(session, new JsonObject { ["call"] = "schematic", ["path"] = "README.md" }))["error"] ?? "(no error)");
    }

    private static (int ExitCode, string StdErr) RunCli(params string[] args)
    {
        string cliDir = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(PluginHostServicesTests).Assembly)
            .First(a => a.Key == "CliDir").Value!;
        string dll = Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll"));
        Assert.True(File.Exists(dll), $"{dll} is not built.");
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(dll);
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
    }

    /// <summary>A plugin's EM run past the computer's memory asks what Simulate asks, with the plugin's own way beside running it anyway; with nobody to ask it is not
    /// started, and the plugin hears why. The user's limit for a solver goes with the run.</summary>
    [Fact]
    public void AnEmRunPastTheMemory_IsAskedAbout_WithThePluginsOwnWay()
    {
        string staging = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(staging, "v.c3d"), "{}");
        var verbs = new TooLarge();
        JsonObject Ask(Func<Em3dMemoryVerdict, bool>? ask) => new PluginHostServices(staging, null, verbs) { AskMemory = ask, MemoryLimitBytes = () => 8_000_000_000 }
            .Answer(new JsonObject { ["call"] = "simulate", ["cnl"] = "v.c3d", ["otherwise"] = "Use Split" }, null, CancellationToken.None, fromButton: true);

        var nobody = Ask(null);
        Assert.Equal("memory", (string?)nobody["reason"]);
        Assert.Null(nobody["otherwise"]);
        Assert.Equal(["em", "v.c3d", "--memory-limit", "8"], verbs.Argv.Select(v => v.EndsWith(".c3d", StringComparison.Ordinal) ? Path.GetFileName(v) : v));
        var split = Ask(v => { Assert.Equal("Use Split", v.Otherwise); v.Choice.Otherwise = true; return false; });
        Assert.True((bool)split["otherwise"]!);
        Assert.Null(Ask(_ => true)["error"]);
    }

    private sealed class TooLarge : IPluginVerbs
    {
        public IReadOnlyList<string> Argv = [];
        public PluginVerbRun Run(IReadOnlyList<string> argv, string? exportDataTo, CancellationToken ct, Action<long, long>? progress = null) => throw new InvalidOperationException();
        public PluginVerbRun Run(IReadOnlyList<string> argv, CancellationToken ct, Func<Em3dMemoryVerdict, bool> memory)
        {
            Argv = argv;
            return memory(Em3dMemoryVerdict.Evaluate(12_000_000_000, 8_000_000_000, [])) ? new(0, new JsonObject())
                : new(1, new JsonObject { ["diagnostics"] = new JsonArray(new JsonObject { ["id"] = "em.refused." + Em3dRunService.EmergeMemoryRefusalSource, ["severity"] = "error", ["message"] = "too large" }) });
        }
    }

    /// <summary>What a DPD run asks reaches the person; a yes comes back as <c>forced</c>, and <c>force</c> is that yes for the runs after it.</summary>
    [Fact]
    public void ARunsQuestion_IsAsked_AndForceAnswersIt()
    {
        string staging = PluginTestKit.NewScratch();
        File.WriteAllText(Path.Combine(staging, "d.cnl"), "analysis ENV1 type=envelope\nanalysis DPD1 type=dpd Envelope=ENV1\n");
        JsonObject Run(Func<PluginQuestion, bool>? ask, bool force = false) => new PluginHostServices(staging, null, new Asks()) { AskRun = ask }
            .Answer(new JsonObject { ["call"] = "simulate", ["cnl"] = "d.cnl", ["analysis"] = "DPD1", ["force"] = force }, null, CancellationToken.None, fromButton: true);

        Assert.Equal("refused", (string?)Run(null)["error"]);
        Assert.Equal("refused", (string?)Run(_ => false)["error"]);
        Assert.True((bool)Run(_ => true)["forced"]!);
        Assert.True((bool)Run(_ => throw new InvalidOperationException("asked twice"), force: true)["forced"]!);
    }

    private sealed class Asks : IPluginVerbs
    {
        public PluginVerbRun Run(IReadOnlyList<string> argv, string? exportDataTo, CancellationToken ct, Action<long, long>? progress = null) => throw new InvalidOperationException();
        public PluginVerbRun Run(IReadOnlyList<string> argv, string? exportDataTo, CancellationToken ct, Action<long, long>? progress, Func<PluginQuestion, bool> ask)
            => ask(new("Peak power is 0.3 dB short at 3600 MHz", "", "Run Anyway")) ? new(0, new JsonObject())
                : new(1, new JsonObject { ["diagnostics"] = new JsonArray(new JsonObject { ["severity"] = "error", ["message"] = "refused" }) });
    }

    /// <summary>What a run is about to read, open with changes not yet saved, is asked about first; other files are not, and with nobody to ask the answer is no.</summary>
    [Fact]
    public void UnsavedFilesARunReads_AreAskedAbout()
    {
        string ws = PluginTestKit.NewScratch(), clay = Path.Combine(ws, "Amp", "layout", "Amp.clay"), other = Path.Combine(ws, "Else", "layout", "Else.clay");
        IReadOnlyList<string> open = [clay, other];
        IReadOnlyList<string>? asked = null;
        JsonObject Call(bool ask, bool save) => new PluginHostServices(ws, ws, null)
        {
            UnsavedFiles = _ => Task.FromResult(open),
            AskUnsaved = !ask ? null : (files, _) => { asked = files; if (save) open = [other]; return Task.FromResult(save); },
        }.Answer(new JsonObject { ["call"] = "unsaved", ["ask"] = new JsonArray("Amp") }, null, CancellationToken.None, fromButton: true);

        Assert.False((bool)Call(false, true)["go"]!);
        Assert.False((bool)Call(true, false)["go"]!);
        Assert.Equal([clay], asked);
        var saved = Call(true, true);
        Assert.True((bool)saved["go"]!);
        Assert.Equal(other, (string?)Assert.Single(saved["files"]!.AsArray()));
        asked = null;
        Assert.True((bool)Call(true, false)["go"]!);      // nothing of it is open now
        Assert.Null(asked);
    }
}
