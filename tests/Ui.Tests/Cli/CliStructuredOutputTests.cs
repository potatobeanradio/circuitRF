// ================================================================
//  CliStructuredOutputTests.cs — brief-automation-1-structured-output.md §6.
//
//  §6.1 IS THE TEST THAT MATTERS, and it is first in the file for that reason: the human output of
//  every verb, byte for byte, against bytes committed beside this file. R-aut1-1 made the console
//  table and the --json document share one selection step (LoadpullResultSummary); this is the test
//  that proves the sharing did not move a number. Everything below it checks the new flag; this one
//  checks that the OLD behaviour is exactly where it was.
//
//  THE GOLDENS CARRY PLACEHOLDERS, not paths. A netlist's resolved SnP reference and an explicit -o
//  are printed as absolute paths, and a repository must not carry anybody's home directory. So the
//  repo root and the test's temp directory are replaced with <ROOT> and <TMP> before comparing —
//  two substitutions, applied to both sides, and nothing else is normalised. A change to any other
//  character fails the test.
//
//  NOT tagged Benchmark, measured rather than assumed: the whole file's verbs run in about two
//  seconds together (lpp is the slowest at ~0.8 s). It belongs in the gate everybody runs.
// ================================================================

using System.Diagnostics;
using System.Text.Json;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Cli;

public sealed class CliStructuredOutputTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _tmp = Path.Combine(
        Path.GetTempPath(), "crf-clijson-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { /* best effort */ } }

    // ── §6.1 the one that matters ────────────────────────────────────────────

    [Theory]
    [InlineData("sparam", "sparam|testdata/Hero1/hero1.cnl|-o|<TMP>/hero1.s4p")]
    [InlineData("dc",     "dc|testdata/Hero2/hero2.cnl")]
    [InlineData("hb",     "hb|testdata/Hero2/hero2.cnl")]
    [InlineData("lp",     "lp|testdata/Hero3/hero3.cnl")]
    [InlineData("lpp",    "lpp|testdata/Hero3B/hero3B_at_compression.cnl|--out-grid|<TMP>/found.gam")]
    [InlineData("elab",   "elab|testdata/Hero1/hero1.cnl")]
    public void HumanOutput_IsByteIdenticalToTheCommittedGolden(string name, string argLine)
    {
        Directory.CreateDirectory(_tmp);
        var (_, stdout, stderr) = RunCli(Args(argLine));
        output.WriteLine(stderr);

        string golden = File.ReadAllText(GoldenPath(name));
        Assert.Equal(golden, Normalize(stdout));
    }

    /// <summary>
    /// <c>--all</c> does not change the loadpull SUMMARY, it adds cubes after it. Asserted as a
    /// property rather than as a second 620 kB golden file: dumping every cube of a 20-point grid at
    /// 32 drive steps is 3,600 lines, and committing that to gate a prefix would be paying a great
    /// deal for very little.
    /// </summary>
    [Fact]
    public void All_AddsCubesAfterTheLoadpullSummaryAndChangesNoneOfIt()
    {
        var (_, plain, _) = RunCli("lp", "testdata/Hero3/hero3.cnl");
        var (_, all,   _) = RunCli("lp", "testdata/Hero3/hero3.cnl", "--all");

        Assert.StartsWith(plain, all, StringComparison.Ordinal);
        Assert.True(all.Length > plain.Length, "--all printed no cubes");
    }

    // ── §6.2.1 every verb, every outcome, always a document ──────────────────

    [Theory]
    [InlineData("sparam|testdata/Hero1/hero1.cnl|-o|<TMP>/hero1.s4p", 0, "ok")]
    [InlineData("dc|testdata/Hero2/hero2.cnl",                        0, "ok")]
    [InlineData("hb|testdata/Hero2/hero2.cnl",                        0, "ok")]
    [InlineData("lp|testdata/Hero3/hero3.cnl",                        0, "ok")]
    [InlineData("lpp|testdata/Hero3B/hero3B_at_compression.cnl|--out-grid|<TMP>/found.gam", 0, "ok")]
    [InlineData("elab|testdata/Hero1/hero1.cnl",                      0, "ok")]
    [InlineData("hb|no/such/file.cnl",                                1, "failed")]
    [InlineData("hb|testdata/Hero1/hero1.cnl",                        1, "failed")]   // no HB chain
    [InlineData("convert|nope.dxf|-o|<TMP>/x.gds",                    1, "failed")]
    // The five verbs that produce no DataSet. `convert` above is only its REFUSAL, and a verb whose
    // document is only ever tested on the failing path is a verb whose successful document is not
    // tested at all — which is the half of "equal treatment" easiest to leave out.
    [InlineData("convert|testdata/pcb-samples/nets.kicad_pcb|-o|<TMP>/nets.gds", 0, "ok")]
    [InlineData("check|testdata/Hero1/hero1.cnl",                     0, "ok")]
    [InlineData("explain|testdata/Hero1/hero1.cnl",                   0, "ok")]
    [InlineData("read|testdata/Hero1/potentially_unstable_amp.s2p",   0, "ok")]
    [InlineData("read|testdata/Hero1/hero1.cnl",                      0, "ok")]
    public void Json_AlwaysParses_AndStatusAgreesWithTheExitCode(string argLine, int expectedExit, string status)
    {
        Directory.CreateDirectory(_tmp);
        var (exit, stdout, stderr) = RunCli([.. Args(argLine), "--json"]);
        output.WriteLine(stderr);

        var doc = JsonDocument.Parse(stdout).RootElement;

        Assert.Equal(expectedExit, exit);
        Assert.Equal(exit, doc.GetProperty("exitCode").GetInt32());
        Assert.Equal(status, doc.GetProperty("status").GetString());
        Assert.Equal(argLine.Split('|')[0], doc.GetProperty("circuitrf").GetProperty("verb").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.GetProperty("circuitrf").GetProperty("version").GetString()));
    }

    /// <summary>
    /// A run that RAN and did not converge is the third state, and it is not the same as a failure —
    /// <c>cli.md</c> §7's exit code 2, whose test is deliberately per-verb (R-aut-8). Driven with an
    /// iteration cap low enough that the solve cannot finish.
    /// </summary>
    [Fact]
    public void Json_ReportsNotConverged_Separately()
    {
        var (exit, stdout, stderr) = RunCli("hb", "testdata/Hero2/hero2.cnl", "--max-iter", "1", "--json");
        output.WriteLine(stderr);

        var doc = JsonDocument.Parse(stdout).RootElement;
        Assert.Equal(2, exit);
        Assert.Equal(2, doc.GetProperty("exitCode").GetInt32());
        Assert.Equal("not-converged", doc.GetProperty("status").GetString());
    }

    // ── §6.2.2 stdout holds nothing but the document ─────────────────────────

    /// <summary>
    /// Asserted by parsing the WHOLE of stdout and checking nothing follows the document, not by
    /// looking for a <c>{</c>. A stray <c>[circuitRF]</c> note or a "Wrote …" line before or after
    /// the JSON is exactly the failure this test exists to catch, and either would still leave a
    /// brace in the stream.
    /// </summary>
    [Theory]
    [InlineData("sparam|testdata/Hero1/hero1.cnl|-o|<TMP>/hero1.s4p")]
    [InlineData("hb|testdata/Hero2/hero2.cnl")]
    [InlineData("lp|testdata/Hero3/hero3.cnl")]
    [InlineData("elab|testdata/Hero1/hero1.cnl")]
    [InlineData("hb|no/such/file.cnl")]
    public void Json_StdoutHoldsTheDocumentAndNothingElse(string argLine)
    {
        Directory.CreateDirectory(_tmp);
        var (_, stdout, _) = RunCli([.. Args(argLine), "--json"]);

        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(stdout), new JsonReaderOptions());
        using (JsonDocument.ParseValue(ref reader)) { }
        Assert.False(reader.Read(), "something followed the document on stdout");

        // And nothing precedes it either: the very first non-whitespace character is the brace.
        Assert.Equal('{', stdout.TrimStart()[0]);
    }

    /// <summary>stderr is untouched by the flag — R-aut0-3, the whole change must be invisible to a
    /// script that watches stderr.</summary>
    [Fact]
    public void Json_LeavesStderrExactlyAsItWas()
    {
        var (_, _, without) = RunCli("lp", "testdata/Hero3/hero3.cnl");
        var (_, _, with)    = RunCli("lp", "testdata/Hero3/hero3.cnl", "--json");
        Assert.Equal(without, with);
    }

    // ── §6.2.3 --only / --group narrow `result` and nothing else ─────────────

    [Fact]
    public void OnlyAndGroup_NarrowResultAndNothingElse()
    {
        Directory.CreateDirectory(_tmp);
        string[] baseArgs = ["sparam", "testdata/Hero1/hero1.cnl", "-o", Path.Combine(_tmp, "hero1.s4p"), "--json"];

        var full     = JsonDocument.Parse(RunCli(baseArgs).StdOut).RootElement;
        var narrowed = JsonDocument.Parse(RunCli([.. baseArgs, "--only", "S"]).StdOut).RootElement;

        Assert.Equal(Raw(full, "status"),      Raw(narrowed, "status"));
        Assert.Equal(Raw(full, "exitCode"),    Raw(narrowed, "exitCode"));
        Assert.Equal(Raw(full, "outputs"),     Raw(narrowed, "outputs"));
        Assert.Equal(Raw(full, "diagnostics"), Raw(narrowed, "diagnostics"));

        var cubes = narrowed.GetProperty("result").GetProperty("groups").GetProperty("")
                            .EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(["S"], cubes);
        Assert.True(
            full.GetProperty("result").GetProperty("groups").GetProperty("").EnumerateObject().Count() > 1,
            "the unnarrowed document should carry more than the one cube");
    }

    /// <summary>An unknown name is skipped silently on both sides, matching
    /// <c>DataSetSubset.SelectGroups</c>' existing behaviour rather than inventing a second rule.</summary>
    [Fact]
    public void UnknownNames_AreSkippedSilently()
    {
        Directory.CreateDirectory(_tmp);
        var (exit, stdout, _) = RunCli(
            "sparam", "testdata/Hero1/hero1.cnl", "-o", Path.Combine(_tmp, "hero1.s4p"),
            "--json", "--only", "NoSuchCube", "--group", "NoSuchGroup");

        Assert.Equal(0, exit);
        var doc = JsonDocument.Parse(stdout).RootElement;
        Assert.Equal("ok", doc.GetProperty("status").GetString());
        Assert.Empty(doc.GetProperty("result").GetProperty("groups").EnumerateObject());
    }

    /// <summary>R-aut1-5 — a loadpull's default document is the summary; <c>--all</c> adds the cubes.</summary>
    [Fact]
    public void Loadpull_DefaultsToTheSummary_AndAllAddsTheCubes()
    {
        var summaryOnly = JsonDocument.Parse(RunCli("lp", "testdata/Hero3/hero3.cnl", "--json").StdOut).RootElement;
        var withCubes   = JsonDocument.Parse(RunCli("lp", "testdata/Hero3/hero3.cnl", "--json", "--all").StdOut).RootElement;

        Assert.False(summaryOnly.GetProperty("result").TryGetProperty("groups", out _));
        Assert.True(withCubes.GetProperty("result").TryGetProperty("groups", out _));

        Assert.Equal(
            Raw(summaryOnly.GetProperty("result"), "summary"),
            Raw(withCubes.GetProperty("result"),   "summary"));
    }

    /// <summary>
    /// The summary the document carries and the table the terminal prints are the SAME selection
    /// (R-aut1-1) — so every row's printed figures must be the document's raw value times the scale
    /// the document states. This is the assertion that would fail if the two paths ever drifted.
    /// </summary>
    [Fact]
    public void LoadpullSummary_ReproducesThePrintedTableExactly()
    {
        string table = RunCli("lp", "testdata/Hero3/hero3.cnl").StdOut;
        var doc = JsonDocument.Parse(RunCli("lp", "testdata/Hero3/hero3.cnl", "--json").StdOut).RootElement;
        var grid = doc.GetProperty("result").GetProperty("summary").GetProperty("grid");

        var scale = grid.GetProperty("columns").EnumerateArray()
            .ToDictionary(c => c.GetProperty("column").GetString()!, c => c.GetProperty("consoleScale").GetDouble());

        foreach (var row in grid.GetProperty("rows").EnumerateArray())
        {
            int index = row.GetProperty("index").GetInt32();
            var fom   = row.GetProperty("fom");

            // The console's own row for this point — the columns after the "stop" word.
            string line = table.Split('\n').Single(l => l.TrimStart().StartsWith($"{index}  ", StringComparison.Ordinal));

            foreach (string column in (string[])["Pavl", "Pout", "Gt", "Efficiency", "PAE"])
            {
                double raw = fom.GetProperty(column).GetDouble();
                string printed = (raw * scale[column]).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                Assert.Contains(printed, line);
            }
        }
    }

    // ── §6.2.4 a complex cube survives, both parts ───────────────────────────

    [Fact]
    public void ComplexCube_RoundTripsWithBothParts_AgainstTheVerbsOwnExport()
    {
        Directory.CreateDirectory(_tmp);
        string npy = Path.Combine(_tmp, "hero2.npy");

        var (exit, stdout, stderr) = RunCli("hb", "testdata/Hero2/hero2.cnl", "-o", npy, "--json");
        output.WriteLine(stderr);
        Assert.Equal(0, exit);

        var groups = JsonDocument.Parse(stdout).RootElement.GetProperty("result").GetProperty("groups");
        var v = groups.GetProperty("").GetProperty("V");
        Assert.Equal("complex", v.GetProperty("kind").GetString());

        var fromJson = v.GetProperty("values").EnumerateArray()
            .Select(z => new System.Numerics.Complex(z[0].GetDouble(), z[1].GetDouble())).ToArray();

        var back = RfCore.Export.DataSetImporter.Import(npy).DataSet;
        var cube = back.Cubes["V"];

        Assert.Equal(cube.ComplexValues.Length, fromJson.Length);
        for (int i = 0; i < fromJson.Length; i++)
        {
            Assert.Equal(cube.ComplexValues[i].Real,      fromJson[i].Real);
            Assert.Equal(cube.ComplexValues[i].Imaginary, fromJson[i].Imaginary);
        }
        // Not a cube of real numbers dressed up as pairs — the imaginary part has to actually be there.
        Assert.Contains(fromJson, z => z.Imaginary != 0.0);
    }

    // ── §6.2.5 culture invariance ────────────────────────────────────────────

    /// <summary>
    /// A comma-decimal culture must not reach the document. <c>cli.md</c> §7A's rule is that every
    /// machine-readable surface is invariant, and a JSON number written as <c>2,5</c> is not merely
    /// mis-formatted — it is a syntax error a caller cannot parse.
    /// </summary>
    [Fact]
    public void Json_IsByteIdenticalUnderACommaDecimalCulture()
    {
        var invariant = Launch(culture: null,    "lp", "testdata/Hero3/hero3.cnl", "--json").StdOut;
        var german    = Launch(culture: "de_DE", "lp", "testdata/Hero3/hero3.cnl", "--json").StdOut;
        Assert.Equal(invariant, german);
    }

    // ── §6.2.6 diagnostic ids are stable and unique ──────────────────────────

    /// <summary>
    /// Every id this brief introduces, read out of <c>CliDiagnostics.cs</c> itself, asserted against
    /// the committed list. R-aut1-8: an id is a permanent contract, so this test exists to make an
    /// accidental change show up here rather than as a silently broken caller. Add an id and this
    /// test tells you to record it; RENAME one and it tells you that you have made a new diagnostic.
    ///
    /// <para><b>Read from SOURCE rather than by reflection</b>, and it stays that way now that
    /// <c>CircuitRF.Cli</c> is linked as well as launched (RND-2 needed that for two in-process
    /// gates): reflection would report the ids a build happens to contain, where the point of this
    /// test is to compare what a HUMAN wrote against what was committed. The source scan also catches
    /// an id declared but never returned, which reflection over a static class would not.</para>
    /// </summary>
    [Fact]
    public void DiagnosticIds_AreTheCommittedSet_UniqueAndCaseDistinct()
    {
        string[] declared = DeclaredCliDiagnosticIds();
        // One id is declared twice ON PURPOSE (brief-plg-6 §5): an install that leaves a plugin not allowed says it with the
        // id a refused run says it with, at warning severity, so an agent relays both the same way. Any other repeat is two
        // diagnostics a caller cannot tell apart.
        string[] sharedOnPurpose = ["plugin.permission.needs-user"];
        var repeated = declared.GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Equal(sharedOnPurpose, repeated);
        string[] ids = [.. declared.Distinct(StringComparer.Ordinal)];

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (string id in ids)
            Assert.Matches(@"^[a-z][a-z0-9]*(\.[a-z0-9]+(-[a-z0-9]+)*)+$", id);

        Assert.Equal<IEnumerable<string>>(ExpectedIds, [.. ids.OrderBy(x => x, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// The ids a caller can actually provoke from a command line, asserted end to end through the
    /// real document rather than through the source — the source list above says what exists, this
    /// says what arrives.
    /// </summary>
    [Theory]
    [InlineData("cli.input.not-found",                  "hb|no/such/file.cnl")]
    [InlineData("cli.args.input-required",              "hb")]
    [InlineData("cli.args.set-malformed",               "hb|testdata/Hero2/hero2.cnl|--set|nonsense")]
    [InlineData("cli.args.pin-malformed",               "lp|testdata/Hero3/hero3.cnl|--pin|nonsense")]
    [InlineData("cli.args.grid-not-for-pursuit",        "lpp|testdata/Hero3B/hero3B_at_compression.cnl|--grid|g.gam")]
    [InlineData("cli.args.out-grid-not-for-loadpull",   "lp|testdata/Hero3/hero3.cnl|--out-grid|g.gam")]
    // The five run verbs refuse an unrecognised option rather than dropping it — and, for the four
    // that find their input by "the first token that does not start with a dash", rather than taking
    // its VALUE as the input path (docs/design/cli.md §3.3). Both spellings are covered: the loop
    // form, and dc's own scan.
    [InlineData("cli.args.unknown-option",              "lp|testdata/Hero3/hero3.cnl|--maxmix|3")]
    [InlineData("cli.args.unknown-option",              "sparam|testdata/Hero1/hero1.cnl|--maxmix|3")]
    [InlineData("cli.analysis.not-selected",            "sparam|testdata/Hero1/hero1.cnl|-a|AC1")]
    [InlineData("cli.args.unknown-option",              "dc|testdata/Hero1/hero1.cnl|--tol|1e-9")]
    [InlineData("cli.args.multiple-inputs",             "dc|testdata/Hero1/hero1.cnl|second.cnl")]
    [InlineData("cli.analysis.not-selected",            "hb|testdata/Hero1/hero1.cnl")]
    [InlineData("convert.input.not-found",              "convert|nope.dxf|-o|out.gds")]
    [InlineData("convert.args.unknown-format",          "convert|x.dxf|--from|wat")]
    [InlineData("convert.args.dxf-version",             "convert|x.dxf|--dxf-version|AC9999")]
    [InlineData("convert.args.drill-units",             "convert|x.dxf|--drill-units|furlong")]
    [InlineData("convert.args.drill-zeros",             "convert|x.dxf|--drill-zeros|sideways")]
    [InlineData("convert.args.drill-format",            "convert|x.dxf|--drill-format|2")]
    public void RefusalsArriveWithTheirId(string id, string argLine)
    {
        var (_, stdout, _) = RunCli([.. Args(argLine), "--json"]);
        var ids = JsonDocument.Parse(stdout).RootElement.GetProperty("diagnostics")
            .EnumerateArray().Select(d => d.GetProperty("id").GetString()).ToArray();
        Assert.Contains(id, ids);
    }

    /// <summary>Every diagnostic carries its English sentence — <c>cli.md</c> §7A holds inside the
    /// JSON exactly as it holds on stderr — and the sentence is the one stderr got.</summary>
    [Fact]
    public void EveryDiagnostic_CarriesTheSentenceStderrPrinted()
    {
        var (_, stdout, stderr) = RunCli("hb", "no/such/file.cnl", "--json");
        var d = JsonDocument.Parse(stdout).RootElement.GetProperty("diagnostics")[0];

        Assert.Equal("File not found: no/such/file.cnl", d.GetProperty("message").GetString());
        Assert.Equal("error", d.GetProperty("severity").GetString());
        Assert.Equal("no/such/file.cnl", d.GetProperty("arguments").GetProperty("path").GetString());
        Assert.Contains("File not found: no/such/file.cnl", stderr);
    }

    // ── outputs ──────────────────────────────────────────────────────────────

    [Fact]
    public void Outputs_NameEveryFileTheRunWrote()
    {
        Directory.CreateDirectory(_tmp);
        string snp = Path.Combine(_tmp, "hero1.s4p");
        var (_, stdout, _) = RunCli("sparam", "testdata/Hero1/hero1.cnl", "-o", snp, "--json");

        var outputs = JsonDocument.Parse(stdout).RootElement.GetProperty("outputs").EnumerateArray()
            .Select(o => (o.GetProperty("kind").GetString(), o.GetProperty("path").GetString())).ToArray();

        Assert.Equal([("touchstone", snp)], outputs);
        Assert.True(File.Exists(snp));
    }

    /// <summary>The chain that ACTUALLY ran, so a caller that asked for an inner analysis and got its
    /// wrapper can see it (cli.md §4).</summary>
    [Fact]
    public void Input_RecordsTheChainThatRan()
    {
        var doc = JsonDocument.Parse(RunCli("lp", "testdata/Hero3/hero3.cnl", "--json").StdOut).RootElement;
        Assert.Equal("testdata/Hero3/hero3.cnl", doc.GetProperty("input").GetProperty("path").GetString());
        Assert.Equal("LP1", doc.GetProperty("input").GetProperty("analysis").GetString());
    }

    // ── plumbing ─────────────────────────────────────────────────────────────

    /// <summary>The ids declared in <c>CliDiagnostics.cs</c>: the first string literal of each
    /// factory, which the file's own layout puts alone on a line ending in a comma.</summary>
    private static string[] DeclaredCliDiagnosticIds()
    {
        string src = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Cli", "CliDiagnostics.cs"));
        // Anchored on what ALWAYS follows an id — the severity — rather than on line layout, which
        // the single-line factories do not share with the multi-line ones.
        return [.. System.Text.RegularExpressions.Regex
            .Matches(src, "\"([a-z][a-z0-9.\\-]*)\",\\s*DiagnosticSeverity\\.")
            .Select(m => m.Groups[1].Value)];
    }

    private static readonly string[] ExpectedIds =
    [
        // RC-5's batch, on `serve` (revision-control.md §5.3a, §5.3b). These are the only ids in this
        // set that belong to a tool rather than to a verb: a batch holds session state and there is
        // no command line that could carry it.
        "batch.closed",
        "batch.improvise-nothing",
        "batch.rule",
        "batch.state",
        "batch.was-not-open",
        "chain.bench.left-out",
        "chain.document.refused",
        "chain.document.unreadable",
        "chain.note",
        "chain.option.unknown",
        "chain.path.not-a-chain",
        "chain.transfer.refused",
        "check.ac.refused",
        "check.analysis.none",
        "check.args.multiple-paths",
        "check.args.path-required",
        "check.args.unknown-option",
        "check.args.unknown-severity",
        // The `.cdd` arm (2026-09). Declared when `check` grew an arm for a data display and
        // never recorded here, so this list was stale before railRF added to it.
        // brief-emb-1 R-emb1-7: a component port whose part has no model on the board schematic.
        "check.c3d.component-port",
        "check.c3d.elaboration",
        "check.c3d.face-boundary",
        "check.c3d.note",
        "check.c3d.port",
        "check.c3d.port-refused",
        "check.c3d.setup",
        "check.c3d.wall-grounds",
        "check.cdd.empty",
        "check.cdd.source-not-run",
        "check.cdd.summary",
        "check.cdd.trace-unbound",
        "check.cell.no-primary",
        "check.cell.primary-missing",
        // brief-lcp-2 R-lcp2-3: a .cem's component ports, at a .c3d's severities.
        "check.cem.component-port",
        "check.cem.component-port-refused",
        "check.cem.component-port-warning",
        "check.chain.summary",
        // brief-pch-6: a Propagation Channel's model at the carrier, a cycle of channels, a receive pin two channels drive.
        "check.channel.cycle",
        "check.channel.model",
        "check.channel.shared-receive-pin",
        "check.cmc.refused",
        "check.cmc.summary",
        "check.cmc.warning",
        "check.cmodel.refused",
        "check.cmodel.summary",
        "check.drc.info",
        "check.drc.note",
        "check.drc.unchecked",   // brief-pk-3 R-pk3-3
        "check.elaboration.failed",
        "check.elaboration.note",
        "check.elaboration.warning",
        "check.em-result.disagrees",
        "check.em-result.summary",
        "check.em.count",   // brief-sdl-6
        "check.em.kind",    // brief-sdl-10
        "check.em.mesh-auto-kept",
        "check.em.mesh-auto-override",
        "check.em.model-refused",   // brief-sdl-6
        "check.em.note",
        "check.em.refused",
        "check.em.unreached",   // brief-sdl-6
        "check.em.unresolved",
        "check.em.warning",
        "check.em.would-run",
        "check.file.unreadable",
        "check.footprint.pad-count",
        "check.footprint.unresolved",
        // What LayoutPersistence ignored or could not make a shape of (LayoutLoadAudit, 2026-09-24).
        "check.generated-cell.kit-not-allowed",
        "check.generated-cell.note",
        "check.generated-cell.unbuildable",
        "check.generated-cell.warning",
        "check.hb.sparams",   // S under drive: SParams=yes with no port, or a port with Re Z <= 0
        "check.layout.degenerate-shape",
        "check.layout.side-refused",
        "check.layout.side-role-omitted",
        "check.layout.unknown-field",
        "check.measure.time-function",
        "check.model.library-summary",
        "check.model.library-unreadable",
        "check.mount",
        "check.name.invalid",
        "check.ngspice.untranslatable",
        "check.noise.evm-split-nothing",
        "check.noise.inert-switch",
        "check.noise.keys",
        "check.noise.phase-mask",
        "check.noise.phase-steady-state",
        "check.noise.source-ideal",
        "check.noise.source-steady-state",
        // brief-oasis-gdstk.md §10b — an OASIS file's header, read through the gdstk worker.
        "check.oasis.no-worker",
        "check.oasis.summary",
        "check.osc.keys",
        "check.osc.phase-noise",
        "check.osc.probe",
        "check.path.foreign",
        "check.path.interchange",
        "check.path.not-found",
        "check.path.unknown-kind",
        "check.phased-array.swept-structure",   // PAA-3's, never recorded here
        // brief-img-2 R-im2-6 — a picture named by the kind of drawing it reads as.
        "check.picture.kind",
        "check.picture.no-drawing",
        "check.plugin.cannot-run-here",
        "check.plugin.docs",
        "check.plugin.summary",
        "check.process-device.range",   // brief-pk-2: a placed process device outside its validated range
        "check.rail.no-reference-layer",
        "check.rail.order",
        "check.rail.summary",
        "check.ref.kit-not-loaded",
        "check.ref.not-found",
        "check.ref.primary-missing",
        "check.ref.redirected",
        "check.resolver.note",
        "check.schematic.analysis-skipped",
        "check.schematic.conflict",
        "check.schematic.host-cell.ambiguous",
        "check.schematic.host-cell.used",
        "check.schematic.measurements-not-evaluated",
        "check.schematic.missing-symbol",
        "check.schematic.pin-types-differ",
        "check.schematic.technology-unresolved",
        "check.schematic.unknown-field",
        "check.schematic.unknown-symbol",
        "check.schematic.wrong-shape",
        // `check <path.csmith>` — what the design holds. Info rather than a finding: SmithDesignIo
        // is what REFUSES a malformed one, so reaching this line means the document is well formed.
        // Recorded here late: the id shipped with brief 1 of the Smith series and this list was not
        // updated with it, which is exactly the omission this test exists to report.
        "check.smith.summary",
        "check.solver.invalid",   // brief VCK-3
        "check.spice.ngspice-only",
        "check.symbol.pin-off-grid",
        "check.symbol.unknown-field",
        "check.tech.problem",
        "check.technology.none",
        // Touchstone file health (2026-09-06). Data rather than a design, which is why passivity,
        // reciprocity and causality are warnings carrying a measured number rather than errors:
        // nothing in an `.sNp` says whether the part is meant to be passive or reciprocal.
        "check.technology.none-3d",
        "check.touchstone",
        "check.touchstone.bad-z0",
        "check.touchstone.causality-skipped",
        "check.touchstone.frequency-order",
        "check.touchstone.misread",
        "check.touchstone.not-causal",
        "check.touchstone.not-passive",
        "check.touchstone.not-reciprocal",
        "check.touchstone.port-mismatch",
        "check.touchstone.summary",
        "check.touchstone.z0-not-50",
        "check.tran.dc-differs",
        "check.tran.keys",   // the TRN review: the transient's own key resolution
        "check.tran.line-fit",
        "check.tran.untranslatable",
        "check.vacask.found",
        "check.vacask.not-found",
        "check.vacask.untranslatable",   // brief VCK-2
        "check.view.defect",
        "check.wasm.rule-invalid",
        "check.wbond.landing",
        "check.workspace.ref-unresolved",
        // brief vendorlib-3 R-vl3-4c: a referenced vendor library, through VendorLibraryRefs.Validate.
        "check.workspace.vendor-library.missing",
        "check.workspace.vendor-library.note",
        "check.workspace.vendor-library.part-missing",
        "check.workspace.vendor-library.unreadable",
        "cli.analysis.not-selected",
        "cli.args.em-malformed",          // brief-sdl-6
        "cli.args.grid-not-for-pursuit",
        "cli.args.input-required",
        "cli.args.multiple-inputs",
        "cli.args.out-grid-not-for-loadpull",
        "cli.args.pin-malformed",
        "cli.args.set-malformed",
        "cli.args.unknown-option",
        "cli.em.adopt-refused",
        "cli.em.component-refused",
        "cli.em.cores",
        "cli.em.device-without-palace",
        "cli.em.dry-run-needs-setup",   // EMB-5 R-emb5-1/R-emb5-2
        "cli.em.freq-without-component",
        "cli.em.memory-limit",
        "cli.em.mesh-malformed",
        "cli.em.mesh-only-needs-3d",
        "cli.em.mesh-only-takes",
        "cli.em.mesh-overridden",
        "cli.em.mesh-override",
        "cli.em.model-refused",           // brief-sdl-6 R-sdl6-1/2
        "cli.em.setup-unreadable",
        "cli.em.solver-on-planar",
        "cli.em.too-many-solves",         // brief-sdl-6 D5
        "cli.em.unknown-device",
        "cli.em.unknown-solver",
        "cli.explain.memory-limit",
        "cli.generated-cell.kit-not-allowed",
        "cli.generated-cell.note",
        "cli.generated-cell.unbuildable",
        "cli.generated-cell.warning",
        "cli.input.not-found",
        // AUT-11 R-aut11-1. The one id that changed an EXISTING verb: a run of a document that is
        // neither a netlist nor a schematic is refused by KIND, where it used to be handed to
        // CnlReader and come back as a missing cell name.
        "cli.input.wrong-kind",
        "cli.measurement.failed",
        "cli.model.args.unknown-option",
        "cli.model.cancelled",
        "cli.model.check-failed",
        "cli.model.extra-path",
        "cli.model.flag-not-for-noun",
        "cli.model.flag-value",
        "cli.model.missing",
        "cli.model.not-found",
        "cli.model.noun",
        "cli.model.path-required",
        "cli.model.refused",
        // AUT-9 R-aut9-9's axis narrowing, the half that is refused BEFORE the run: a malformed
        // --at can be caught from the command line alone. The refusals that need a result to look
        // at — narrow.axis.unknown and its three siblings — are RfCore.Export.NarrowingDiagnostics'
        // own, so they are not in this file's set.
        "cli.narrow.malformed",
        "cli.opt.apply-needs-schematic",
        "cli.opt.apply-not-em",
        "cli.opt.cancelled",
        "cli.opt.flag-value",
        "cli.opt.goals-unknown",
        "cli.opt.output-not-npy",
        "cli.opt.preset-name",
        "cli.opt.preset-needs-schematic",
        "cli.opt.vars-not-optimized",
        "cli.opt.vars-whole-complex",
        "cli.plugin.cancelled",
        "cli.plugin.cell-exists",
        "cli.plugin.disabled",
        "cli.plugin.failed",
        "cli.plugin.host-refused",
        "cli.plugin.install-cancelled",
        "cli.plugin.install-refused",
        "cli.plugin.not-found",
        "cli.plugin.permission-not-recorded",
        "cli.plugin.placed-nothing",
        "cli.plugin.placement-refused",
        "cli.plugin.placement-stopped",
        "cli.plugin.refused",
        "cli.plugin.stderr",
        "cli.plugin.unavailable",
        "cli.plugin.usage",
        "cli.plugin.view-not-written",
        // brief-gdf-6 R-gdf6-4: a per-module --python no kit in the run used.
        "cli.python.module-unused",
        "cli.report.deck-unreadable",
        "cli.report.needs-pdf",
        "cli.report.picture-failed",
        "cli.run.failed",
        "cli.verb.none",
        "cli.verb.unknown",
        "cli.worker.output",
        "cli.workspace.not-a-workspace",
        "cli.workspace.not-found",
        "cli.yield.cancelled",
        "cli.yield.corner-flag",
        "cli.yield.flag-value",
        "cli.yield.generate-names-taken",
        "cli.yield.generate-write-needs-schematic",
        "cli.yield.goals-unknown",
        "cli.yield.mc-no-target",
        "cli.yield.noun",
        "cli.yield.output-not-npy",
        "cli.yield.save-corner-uncarried",
        "cli.yield.save-name",
        "cli.yield.save-needs-schematic",
        "cli.yield.save-needs-trial",
        "cli.yield.trial-no-values",
        "cli.yield.trial-required",
        "cli.yield.vars-not-statistical",
        "convert.abl.bad-map",
        "convert.abl.flags",
        "convert.abl.map",
        "convert.abl.no-cell",
        "convert.abl.not-matched",
        "convert.abl.refused",
        "convert.abl.target",
        "convert.args.arc-tolerance",
        "convert.args.drill-format",
        "convert.args.drill-units",
        "convert.args.drill-zeros",
        "convert.args.dxf-version",
        // brief-oasis-gdstk.md §7d — --engine native|gdstk on a gdsii source or target.
        "convert.args.engine",
        "convert.args.join-tolerance",
        "convert.args.list-cells-not-applicable",
        "convert.args.multiple-inputs",
        // brief-oasis-gdstk.md §10a — the OASIS writer's options.
        "convert.args.oas-compression",
        "convert.args.oas-validation",
        "convert.args.output-required",
        "convert.args.unknown-format",
        "convert.args.unknown-option",
        "convert.args.usage",
        "convert.board.refused",
        "convert.cell.ambiguous",
        "convert.cell.listed",
        "convert.cell.no-layout",
        "convert.cell.not-found",
        "convert.clay-to-clay",
        "convert.crop.malformed",
        "convert.crop.needs-import",
        "convert.crop.needs-unit",
        "convert.drawing.cell-target",
        "convert.drawing.choose",
        "convert.drawing.flag",
        "convert.drawing.refused",
        "convert.drawing.warning",
        "convert.drill.format-unstated",
        "convert.engine.not-gdsii",
        "convert.engine.unavailable",
        "convert.failed",
        "convert.gdsii.coordinate-overflow",
        "convert.gerber.archive-not-opened",
        "convert.gerber.cross-technology-mapping",
        "convert.gerber.hierarchy-ceiling",
        "convert.gerber.refused",
        // brief-em3d-111 — glTF export: written from a .c3d, never read.
        "convert.gltf.binary-only",
        "convert.gltf.elaboration",
        "convert.gltf.field-clip-plane",
        "convert.gltf.flags",
        "convert.gltf.import",
        "convert.gltf.nothing",
        "convert.gltf.source",
        "convert.import.cancelled",
        "convert.import.no-cell",
        "convert.input.not-found",
        // brief-gerber-import-target-technology R-gt-7 — a gerber set imported into an existing technology.
        "convert.into-tech.not-clay",
        "convert.into-tech.not-gerber",
        "convert.into-tech.with-tech",
        "convert.ipc2581.step-flags",
        "convert.ipc2581.step-listed",
        "convert.ipc2581.target",
        "convert.layer-map.needs-tech",
        "convert.layer-map.refused",
        "convert.layout.unreadable",
        "convert.note",
        "convert.oasis.flags-not-oasis",
        "convert.oasis.unavailable",
        "convert.source.unrecognised",
        "convert.step.export-flags",
        "convert.step.flags",
        "convert.step.list-cells",
        "convert.step.material",
        "convert.step.schema",
        "convert.step.target",
        "convert.step.view",
        "convert.target.clay-is-a-file",
        "convert.target.clay-needs-directory",
        "convert.target.unrecognised",
        "convert.target.unsupported",
        "convert.technology.unreadable",
        "dc.export.unsupported-format",
        "elab.note",
        "elab.warning",
        "em.3d-note",             // brief-sdl-8 D2/D7
        "em.c3d.setup",
        // brief-emb-1 R-emb1-8: `em --component-ports` that cannot be applied.
        "em.component-ports.refused",
        "em.dry-run.estimate",   // EMB-5 R-emb5-1/R-emb5-2
        "em.mesh-only.meshed",
        "em.mesh-only.warning",
        "em.run.error",
        "em.run.note",
        "em.run.warning",
        "em.setup.on-cem",
        "em.setup.warning",
        "em.solve-count",         // brief-sdl-6 D5
        "em.solves-running",     // dryRun: EM solves already running on this machine (ActiveSolves)
        "em.variable-unreached",  // brief-sdl-6 D4
        "examples.not-installed",
        "explain.analysis.none",
        "explain.analysis.not-found",
        // RND-3's three questions are OPTIONS on this verb, not verbs of their own (R-rnd3-1), so
        // their refusals join this list rather than opening a fourth `explain.`-shaped scope.
        "explain.args.all-needs-cells",
        "explain.args.multiple-paths",
        "explain.args.one-question",
        "explain.args.path-required",
        "explain.args.unknown-device",
        "explain.args.unknown-option",
        "explain.args.view-unknown",
        "explain.cell.no-such-view",
        "explain.cell.no-view",
        "explain.cell.view-required",
        "explain.expr.failed",
        "explain.file.unreadable",
        "explain.layers.count-truncated",
        "explain.object.not-found",
        "explain.option.not-applicable",
        "explain.option.wrong-kind",
        "explain.path.not-found",
        "explain.path.unknown-kind",
        "explain.pdk.interpreter",
        "explain.pdk.no-interpreter",
        "explain.pdk.note",
        "explain.ref.file-not-found",
        "explain.ref.not-found",
        "explain.ref.primary-missing",
        "explain.ref.vendor-unresolved",
        // RC-3's one headless spelling. R-rc0-19 fixes it as a VERB with nouns, so RC-5's `list` and
        // `restore` and RC-7's `commit` add ids here rather than a second verb.
        // AUT-11 R-aut11-3: `find`. What is here — the workspaces, their cells, each cell's views
        // and its analyses. The walk is bounded and says when it stopped short.
        "export.args.bad-value",
        "export.args.cell-required",
        "export.args.library-required",
        "export.args.noun-required",
        "export.args.unknown-noun",
        "export.args.unknown-option",
        "export.cancelled",
        "export.cell.not-found",
        "export.refused",
        "export.warning",
        "fields.part-between-gap-ports",
        "filter.args.bad-value",
        "filter.args.unknown-option",
        "filter.em.refused",
        "filter.extract.metric",
        "filter.extract.unreadable",
        "filter.note",
        "filter.output.required",
        "filter.realiser.listed",
        "filter.realiser.refused",
        "filter.realiser.unknown",
        "filter.spec.refused",
        "filter.tech.no-substrate",
        "filter.tech.not-found",
        "find.args.multiple-roots",
        "find.args.root-required",
        "find.args.unknown-option",
        "find.cell.unreadable",
        "find.depth.malformed",
        "find.nothing",
        // brief vendorlib-1 R-vl1-5b: `find --parts` — a workspace's vendor-library parts.
        "find.parts.library-unavailable",
        "find.parts.limit-malformed",
        "find.parts.limited",
        "find.parts.no-library",
        "find.parts.not-a-workspace",
        "find.root.is-a-cell",
        "find.root.not-found",
        "find.walk.truncated",
        "history.args.noun-required",
        "history.args.unknown-noun",
        // RC-9's three refusals of its own. `clone` takes two positions and derives neither: git would
        // work a folder name out of the address, and a folder appearing somewhere the caller did not
        // name is a surprise nobody is there to notice on a build machine. `pin` names an ALIAS
        // because the pin is per referenced workspace and never per cell (R-rc9-9).
        "history.clone.args",
        "history.git.unavailable",
        "history.input.not-a-workspace",
        "history.large-files.unanswered",
        "history.list.empty",
        "history.list.thinned-also-match",
        "history.list.unknown-kind",
        "history.pin.alias-required",
        "history.pins.none",
        "history.repository.absent",
        "history.restore.no-such-point",
        "history.restore.point-required",
        // RC-7's own two. `versions` is a DIFFERENT list from `list` (R-rc7-9) — the narrative rather
        // than the safety net — so its empty state and its not-found are separate ids.
        "history.versions.empty",
        "history.versions.no-such-version",
        // Trace Impedance Analysis. Every one is a REFUSAL of the verb's own; what the analysis
        // finds is the report, not a diagnostic.
        "impedance.args.bad-number",
        "impedance.args.bad-pick",
        "impedance.args.bad-region",
        "impedance.args.coordinate-needs-unit",
        "impedance.args.multiple-paths",
        "impedance.args.output-not-pdf",
        "impedance.args.path-required",
        "impedance.args.unknown-option",
        "impedance.args.unknown-report-style",
        "impedance.args.unknown-severity",
        "impedance.cancelled",
        "impedance.cancelled-partial",
        "impedance.layers.unknown",
        "impedance.layout.no-technology",
        // AA-3's line calculator (`impedance --tech`): its own refusals, and the one warning for a row
        // a column could not answer.
        "impedance.line.layer-required",
        "impedance.line.nothing-asked",
        "impedance.line.one-layer",
        "impedance.line.option-not-used",
        "impedance.line.path-not-used",
        "impedance.line.refused",
        "impedance.line.tech-required",
        "impedance.line.unanswered",
        "impedance.output.write-failed",
        "impedance.path.not-a-layout",
        "impedance.path.not-found",
        "impedance.path.unreadable",
        "impedance.refused",
        "impedance.report.long",
        "impedance.tech.none",
        "impedance.tech.not-found",
        "impedance.tech.unreadable",
        "import.abl.flags",
        // brief-sar-11 — `import voxels` / `import surfaces`: an argument missing or unparsable, the sentence whole.
        "import.anatomy.args",
        "import.args.into-required",
        "import.args.multiple-sources",
        "import.args.noun-required",
        "import.args.source-required",
        "import.args.unknown-noun",
        "import.args.unknown-option",
        "import.layers.no-technology",
        "import.layers.not-installed",
        // brief vendorlib-1 R-vl1-5a: `import library` — a vendor part library, referenced in place.
        "import.library.into-required",
        "import.library.not-a-workspace",
        "import.library.refused",
        "import.netlist.ambiguous",
        "import.netlist.into-required",
        "import.netlist.name-for-several",
        "import.netlist.no-definition",
        "import.netlist.not-definitions",
        "import.netlist.nothing",
        "import.netlist.section",
        "import.netlist.warning",
        "import.no-technology",
        "import.note",
        "import.nothing-created",
        "import.part.ambiguous",
        "import.part.not-found",
        // brief-gdf-1 R-gdf1-4b — `import pdk`.
        "import.pdk.blocker",
        "import.pdk.generators-not-started",
        "import.pdk.into-required",
        "import.pdk.not-a-workspace",
        "import.pdk.note",
        "import.pdk.refused",
        "import.pdk.warning",
        "import.refused",
        // brief-schimp-5 R-si5-5 — `import schematic`: an argument missing or malformed, and the connectivity check
        // not matched (the cell written, exit 1).
        "import.schematic.args",
        "import.schematic.not-matched",
        "import.source.not-found",
        "import.variant.not-found",
        "limits.summary",
        "line.args.refused",
        "line.cancelled",
        "line.refused",
        "line.warning",
        "line.write.failed",
        // AUT-9 R-aut9-4/5/6 — what the shape of a loadpull result says about the run. All three are
        // warnings: a grid with dead points in it is an ordinary result, and these exist because
        // `status` alone was not a diagnosis.
        "lp.device-inert",
        "lp.export.no-surface",
        "lp.nothing-converged",
        "lp.tickle-gap",
        // brief-lvs-11-cli-verb.md. Every one is a REFUSAL of the verb's own — the findings are the
        // `lvs.` catalogue in `LvsFindingIds`, which `FindingsTests` gates in both directions.
        "lvs.args.multiple-paths",
        "lvs.args.path-required",
        "lvs.args.unknown-option",
        "lvs.args.unknown-severity",
        "lvs.cancelled",
        "lvs.output.write-failed",
        "lvs.path.no-cell-folder",
        "lvs.path.not-comparable",
        "lvs.path.not-found",
        // AUT-11 R-aut11-1: `netlist`, the extraction the GUI's own Simulate performs, as a
        // document. Without it nothing headless could simulate a design anyone had drawn.
        "netlist.args.dialect",   // brief VCK-2
        "netlist.args.dialect-output",
        "netlist.args.multiple-paths",
        "netlist.args.path-required",
        "netlist.args.unknown-option",
        // brief-authored-board-3 R-ab3-2: the same verb over a BOARD — the three companion tables
        // a layout projects, which is the extraction Simulate performs said about artwork.
        "netlist.board.not-a-board",
        "netlist.board.note",
        "netlist.board.refused",
        "netlist.board.thin",
        "netlist.board.unreadable",
        "netlist.board.which-table",
        "netlist.cell.no-layout",
        "netlist.cell.no-primary",
        "netlist.cell.no-schematic",
        "netlist.deck.failed",
        "netlist.deck.no-analysis",
        "netlist.deck.untranslatable",
        "netlist.deck.vacask-failed",
        "netlist.deck.vacask-no-analysis",
        "netlist.deck.vacask-untranslatable",
        "netlist.extract.failed",
        "netlist.flatten.nested",
        "netlist.flatten.no-match",
        "netlist.output.not-cnl",
        "netlist.output.write-failed",
        "netlist.path.already-a-netlist",
        "netlist.path.not-a-schematic",
        "netlist.path.not-found",
        // brief-agent-authoring-overview.md AA-6: the verb run the other way — a drawn .csch from
        // a .cnl that extracts back to the same instances, nets and values.
        "netlist.to-schematic.conflicting-flag",
        "netlist.to-schematic.not-a-netlist",
        "netlist.to-schematic.note",
        "netlist.to-schematic.output-not-csch",
        "netlist.to-schematic.refused",
        "netlist.to-schematic.unreadable",
        "netlist.workspace.ambiguous-cell",
        "netlist.workspace.cell-required",
        "netlist.workspace.no-such-cell",
        "new.args.cell-args-required",
        "new.args.cell-extra-argument",
        "new.args.directory-required",
        "new.args.example-args-required",
        // `new layout <cell> --from-schematic`: Update Layout from Schematic, headless.
        "new.args.layout",
        "new.args.multiple-directories",
        "new.args.noun-required",
        "new.args.process-kit-required",
        "new.args.schematic",
        "new.args.unknown-noun",
        "new.args.unknown-option",
        // brief-emb-1 R-emb1-1: `new view3d <cell> --from-layout`.
        "new.args.view3d",
        "new.cell.exists",
        // brief-dfr22-1: `new workspace --length-unit` — an unknown unit, and a unit with no technology to carry it.
        "new.example.not-copied",
        "new.example.unknown",
        "new.layout.note",
        "new.layout.warning",
        "new.length-unit.no-technology",
        "new.length-unit.unknown",
        "new.name.invalid",
        // AUT-11 R-aut11-4: `create` makes a missing parent rather than refusing, and says so.
        "new.parent.created",
        "new.parent.not-created",
        "new.parent.not-found",
        "new.process-kit.from-kit",
        "new.process-kit.note",
        "new.process-kit.with-tech",
        "new.refused",
        "new.schematic.note",
        "new.schematic.warning",
        "new.tech.unknown",
        // brief vendorlib-1 R-vl1-4c: `new workspace --vendor-library <name>=<folder>`.
        "new.vendor-library.malformed",
        "new.view3d.note",
        "new.view3d.ports-left-out",
        "new.views.unknown",
        // brief-img-11: a picture read by convert or recognize — one family for both verbs.
        "picture.args.px-required",
        "picture.args.value",
        "picture.args.wrong-kind",
        "picture.kind.none",
        "picture.layer-map.layer-unknown",
        "picture.overlay.write-failed",
        "picture.preset.not-found",
        "picture.refused",
        "picture.scale.auto-refused",
        "picture.scale.inferred-unaccepted",
        "picture.scale.unstated",
        "picture.target.artwork",
        "picture.tech.unknown",
        "picture.tech.unreadable",
        "picture.unreadable",
        // AUT-11 R-aut11-2: `plot`. One picture from one result, building the same document
        // `render --data` consumes — so there is one plotting path rather than two.
        "plot.angle-labels.needs-polar",
        "plot.args.multiple-results",
        "plot.args.output-required",
        "plot.args.result-required",
        "plot.args.trace-required",
        "plot.args.unknown-option",
        "plot.axis.malformed",
        "plot.axis.needs-rect",
        "plot.axis.unused",
        "plot.background.unknown",
        // ANT-10 — the 3D pattern surface's camera and its ramp.
        "plot.colormap.unknown",
        "plot.frequnit.unknown",
        "plot.legend.malformed",
        "plot.output.unknown-format",
        "plot.output.unknown-format-name",
        "plot.output.write-failed",
        // ANT-7 — the dB radial mode and the pattern cut spellings.
        "plot.radial.db-option-without-radial",
        "plot.radial.floor-malformed",
        "plot.radial.needs-polar",
        "plot.radial.ref-malformed",
        "plot.radial.ring-malformed",
        "plot.radial.unknown",
        "plot.range.malformed",
        "plot.result.not-found",
        "plot.result.unreadable",
        "plot.rotate.malformed",
        "plot.scale.and-dpi",
        "plot.scale.malformed",
        "plot.scale.on-vector",
        "plot.size.malformed",
        // brief-yield-8 R-ya8-6 — the statistical pictures.
        "plot.spec-lines.no-goals",
        "plot.text-scale.malformed",
        "plot.title-size.malformed",
        "plot.trace.axis-unknown",
        "plot.trace.axis-value-malformed",
        "plot.trace.cube-is-scalar",
        "plot.trace.cube-required",
        "plot.trace.cut-malformed",
        "plot.trace.cut-needs-pattern-axes",
        "plot.trace.db-ambiguous",
        "plot.trace.field-malformed",
        "plot.trace.freq-malformed",
        "plot.trace.line-unknown",
        "plot.trace.no-port-axis",
        "plot.trace.no-such-cube",
        "plot.trace.port-malformed",
        "plot.trace.ports-with-slice",
        "plot.trace.ref-malformed",
        "plot.trace.stat-option-malformed",
        "plot.trace.stat-option-without-stat",
        "plot.trace.stat-refused",
        "plot.trace.stat-unknown",
        "plot.trace.style-unknown",
        "plot.trace.trial-option-malformed",
        "plot.trace.unknown-key",
        "plot.trace.unresolved",
        "plot.trace.wsp-metric-required",
        "plot.trace.wsp-metric-unknown",
        "plot.trace.wsp-not-a-wsp-cube",
        "plot.trace.wsp-side-unknown",
        "plot.trace.wsp-unresolved",
        "plot.trace.xaxis-unknown",
        "plot.type.unknown",
        "plot.variant.unknown",
        "plot.view.needs-surface",
        "plot.view.unknown",
        "plot.whole-plane.needs-pattern",
        "plot.window.on-complex",
        "plot.zoom.malformed",
        "plugin.args.unknown-option",
        "plugin.permission.needs-user",
        "plugin.permission.window-only",
        // `rail` (brief-railrf-10-cli-verb.md). Every one of these NAMES A FLAG, because each is a
        // refusal the window answers by turning a control red (R-rail7-4) and a terminal has no
        // control to turn.
        "rail.aggressor.malformed",
        "rail.anchor.malformed",
        "rail.args.path-required",
        "rail.args.rows-malformed",
        "rail.artwork.not-found",
        "rail.artwork.unreadable",
        "rail.artwork.unstated",
        "rail.document.none-beside",
        "rail.document.refused",
        "rail.document.unreadable",
        "rail.extent.unknown",
        // Review round 2. The frequency flags a `.crail` legitimately states and the DC verb
        // cannot answer with — accepted, validated, and said out loud rather than dropped in
        // silence. It was declared and not recorded here, which is the second time this list
        // has gone stale (brief 1 §5 is the first), so adding an id now carries recording it.
        "rail.frequency-flags.not-in-this-phase",
        "rail.mask.no-port",
        "rail.mask.not-found",
        "rail.mask.too-short",
        "rail.mask.unreadable",
        "rail.netlist.unreadable",
        "rail.order.refused",
        "rail.output.touchstone-not-yet",
        "rail.output.unknown-format",
        "rail.output.write-failed",
        "rail.parts.unreadable",
        "rail.path.not-a-rail",
        "rail.path.not-found",
        "rail.rail.none",
        "rail.rail.unknown",
        "rail.reference.unknown-layer",
        "rail.reference.unstated",
        "rail.run.cancelled",
        "rail.run.finding",
        "rail.run.note",
        "rail.run.refused",
        "rail.set.not-applicable",
        "rail.source.field-malformed",
        "rail.source.field-unknown",
        "rail.source.field-untagged",
        "rail.source.malformed",
        // Round 11: --target-transient — a malformed spec, and the derived target said with its arithmetic.
        "rail.target-transient.malformed",
        "rail.target.derived",
        "rail.technology.unresolved",
        "rail.technology.warning",
        "rail.value.malformed",
        "read.args.multiple-paths",
        "read.args.path-required",
        "read.args.unknown-option",
        // AUT-10 R-aut10-5: a .wasm assembly-rule module is compiled, not text. It used to come
        // back as whatever its bytes decoded to, with nothing saying so.
        "read.file.binary",
        "read.file.interchange",
        // R-bds-4: what a binary simulation dataset's load did not do as plainly as a .npy's.
        "read.file.note",
        "read.file.picture",
        "read.file.unreadable",
        "read.file.unsupported",
        "read.path.is-a-folder",
        "read.path.not-found",
        "recognize.args.multiple-paths",
        "recognize.args.path-required",
        "recognize.args.several-pictures",
        "recognize.args.unit-required",
        "recognize.args.unknown-option",
        "recognize.args.value",
        "recognize.cancelled",
        "recognize.cell.ambiguous",
        "recognize.cell.layout-ambiguous",
        "recognize.cell.not-found",
        "recognize.cell.required",
        "recognize.file.not-found",
        "recognize.output.not-cnl",
        "recognize.output.not-touchstone",
        "recognize.output.ports",
        "recognize.output.write-failed",
        "recognize.path.no-layout",
        "recognize.path.not-found",
        "recognize.plot.follow-failed",
        "recognize.plot.followed",
        "recognize.plot.manual-conflict",
        "recognize.plot.manual-needs",
        "recognize.plot.manual-refused",
        "recognize.plot.refused",
        "recognize.refused",
        "recognize.target.artwork-has-schematic",
        "recognize.target.replace-required",
        // brief-automation-6-reference-and-components.md — the reference surface.
        // AUT-10 R-aut10-1 added the first: an unknown analysis type on the generated topic.
        "reference.analysis.unknown",
        "reference.args.item-not-for-topic",
        "reference.args.item-without-topic",
        "reference.args.tables",
        "reference.args.too-many",
        "reference.args.unknown-option",
        "reference.component.unknown",
        "reference.example.unknown",
        "reference.package.unknown",
        "reference.resource.unknown",
        "reference.technology.unknown",
        "reference.topic.unknown",
        "remote.args",
        "remote.estimate",
        "remote.failed",
        "remote.host",
        // RND-4's `.cdd` half (brief-render-4-data-display.md), recorded here late: they were added
        // with the verb and this list was not, so the first change after them is what found it.
        "render.all-tabs.single-page",
        // brief-render-2-render-verb.md — `circuitrf render`. Every one of these is a question
        // the GUI would have asked in a dialog (R-rnd0-6), refused rather than defaulted past.
        "render.args.multiple-paths",
        "render.args.output-required",
        "render.args.path-required",
        "render.args.unknown-background",
        "render.args.unknown-format",
        "render.args.unknown-option",
        "render.args.unknown-variant",
        "render.cancelled",
        "render.cdd.empty",
        "render.cdd.not-applicable",
        "render.cdd.selected-unbound",
        // R-aut9-7: a source the DOCUMENT names could not be read. Distinct from
        // render.cdd.unreadable, which is the display itself, and from render.data.unreadable,
        // which is the caller's own --data argument — three problems, three sentences.
        "render.cdd.source-unreadable",
        "render.cdd.source-unresolved",
        "render.cdd.theme-not-applicable",
        "render.cdd.unreadable",
        "render.cell.no-primary",
        "render.cell.no-view",
        "render.cell.view-required",
        "render.component-ports",
        "render.control.malformed",
        "render.control.not-set",
        "render.data.binds-nothing",
        "render.data.not-found",
        "render.data.unreadable",
        "render.detail.malformed",
        "render.detail.not-applicable",
        "render.document.empty",
        "render.document.unreadable",
        "render.drawing",
        // brief-em3d-5 — `render` on a 3D EM setup.
        "render.em3d.multiple-views",
        "render.em3d.not-3d",
        "render.em3d.not-applicable",
        // brief-em3d-135 follow-up — a view refused as a whole is drawn from what resolved, each gap said.
        "render.em3d.partial",
        "render.em3d.planar",
        "render.em3d.problems",
        "render.em3d.scale-bar-iso",
        "render.em3d.section-malformed",
        "render.em3d.unbuildable",
        "render.em3d.unit-required",
        "render.em3d.view-required",
        // brief-em3d-84 — `render --field` / `--list-fields`, a .c3d's field plot.
        "render.field.boundary-quantity",
        "render.field.direction-required",
        "render.field.faces-missing",
        "render.field.list-alone",
        "render.field.mip-malformed",
        "render.field.mip-not-sar",
        "render.field.missing-data",
        "render.field.needs-field",
        "render.field.not-3d-view",
        "render.field.not-a-section",
        "render.field.on-cem",
        "render.field.option-not-applicable",
        "render.field.phase-malformed",
        "render.field.phase-not-animated",
        "render.field.region-required",
        "render.field.region-unknown",
        "render.field.scale-bar-oblique",
        "render.field.stale",
        "render.field.surface-png-only",
        "render.field.unknown",
        "render.field.unreadable",
        "render.field.view-dir-malformed",
        "render.field.view-disagrees",
        "render.fit-layers.empty",
        "render.fit-layers.not-fitting",
        "render.heat.unreadable",
        "render.hide.needs-filled",
        "render.hide.unknown",
        "render.layer-colors.bad-color",
        "render.layer-colors.malformed",
        "render.layers.conflict",
        "render.layers.no-technology",
        "render.layers.not-applicable",
        "render.layers.unknown",
        // brief-em3d-110 — `render --look realistic`.
        "render.look-set.invalid",
        "render.look-set.malformed",
        "render.look-set.unknown-key",
        "render.look-set.unreadable",
        "render.look.clip-plane-plot",
        "render.look.direction-required",
        "render.look.environment-fallback",
        "render.look.images-not-drawn",
        "render.look.needs-realistic",
        "render.look.not-a-3d-view",
        "render.look.not-applicable",
        "render.look.not-png",
        "render.look.supersample-malformed",
        "render.look.unknown",
        "render.margin.malformed",
        "render.marker.malformed",
        "render.marker.not-found",
        "render.marker.not-placed",
        "render.metadata.too-large",
        "render.output.unknown-format",
        "render.output.write-failed",
        "render.path.not-drawable",
        "render.path.not-found",
        "render.plot.malformed",
        "render.plot.not-found",
        "render.scale.conflict",
        "render.scale.malformed",
        "render.scale.vector",
        "render.size.malformed",
        "render.tab.conflict",
        "render.tab.not-found",
        "render.tech.note",
        "render.tech.unresolved",
        "render.theme.unreadable",
        "render.theme.unresolved",
        "render.trace.no-data",
        "render.trace.not-applicable",
        "render.trace.not-loaded",
        "render.trace.unresolved",
        // brief-em3d-92 — `render --transparency`, a .c3d's objects for one picture.
        "render.transparency.malformed",
        "render.transparency.not-3d-view",
        "render.transparency.range",
        "render.transparency.unknown",
        "render.viewport.center-malformed",
        "render.viewport.coordinate-malformed",
        "render.viewport.empty",
        "render.viewport.malformed",
        "render.viewport.multiple-modes",
        "render.viewport.span-required",
        "render.viewport.unit-required",
        "render.workspace.ambiguous-cell",
        "render.workspace.cell-required",
        "render.workspace.no-such-cell",
        // The Layout Review (brief-review-2). Every one is a REFUSAL of the verb's own; what the review
        // finds is the report, and a finding is advice.
        "review.args.bad-number",
        "review.args.bad-set",
        "review.args.check-not-for-target",
        "review.args.multiple-paths",
        "review.args.output-not-pdf",
        "review.args.path-required",
        "review.args.set-needs-unit",
        "review.args.settings-elsewhere",
        "review.args.unknown-check",
        "review.args.unknown-option",
        "review.args.unknown-severity",
        "review.args.unknown-target",
        "review.args.unknown-threshold",
        "review.cancelled",
        "review.cell.ambiguous",
        "review.cell.not-found",
        "review.cell.required",
        "review.output.write-failed",
        "review.path.not-a-layout",
        "review.path.not-found",
        "review.path.unreadable",
        "review.refused",
        // brief-gdf-1: what an extraction could not build, and a referenced kit a run could not load.
        "run.extraction.conflict",
        "run.kit.not-loaded",
        // brief vendorlib-3 R-vl3-3b: a placed vendor part outside its characterised range.
        "run.vendor-part.out-of-range",
        "run.vendor-part.unreadable",
        "schematic.host-cell.ambiguous",
        "schematic.host-cell.used",
        "schematic.pin-types-differ",
        "serve.args.json-not-applicable",
        "serve.args.not-for-mode",
        "serve.args.print-config-json",
        "serve.args.required",
        "serve.args.root-required",
        "serve.args.unknown-option",
        "serve.args.unknown-value",
        "serve.args.wrong-type",
        // RND-5. The adapter's OWN two, and the only ids here that are about the ENVELOPE rather
        // than about a run: a picture too large to hand back inside a tool result, and one the
        // adapter could not read back to attach. Neither ever enters a `--json` document — both
        // travel as their own content block, which is what keeps the parity gate meaning what it
        // means (src/Cli/RESOLVED.md, RND-5).
        "serve.image.too-large",
        "serve.image.unreadable",
        "serve.job.cannot-hold",
        "serve.job.not-finished",   // EMB-5 R-emb5-1/R-emb5-2
        "serve.job.unknown",   // EMB-5 R-emb5-1/R-emb5-2
        "serve.path.outside-root",
        "serve.print-config.no-process-path",
        "serve.root.not-found",
        "serve.tool.cancelled",
        "serve.tool.failed",
        "serve.tool.unknown",
        // SMITH-10. The short list is the point: every refusal ABOUT THE DOCUMENT is
        // SmithDesign.Refusal's or SmithCascade's and travels verbatim under two of these ids, so
        // what the verb mints is argument handling and nothing else (R-smith10-1, R-smith10-4).
        "smith.args.path-required",
        "smith.at.malformed",
        "smith.band.clamped",
        "smith.cancelled",
        "smith.cascade.refused",
        "smith.document.refused",
        "smith.document.unreadable",
        "smith.output.not-one-port",
        "smith.output.unknown-format",
        "smith.output.write-failed",
        "smith.overlay.unresolved",
        "smith.path.not-a-smith",
        "smith.path.not-found",
        "smith.set.not-applicable",
        // `snp` — the S-Parameter Viewer, headless: its own argument refusals only. What a file says about
        // itself is RfCore's `touchstone.*`, the sentences the viewer window shows.
        "snp.args.path-required",
        "snp.cancelled",
        "snp.output.unknown-format",
        "snp.output.write-failed",
        "snp.path.not-found",
        "snp.path.not-touchstone",
        // R-aut9-1: `sparam -o` honours the extension now, and one that names no format it writes is
        // a refusal listing the ones it does — rather than a Touchstone written under that name.
        "solver.args.noun-required",
        "solver.args.unknown-capability",
        "solver.args.unknown-noun",
        "solver.args.unknown-option",
        "solver.install.cancelled",
        "solver.install.consent-required",
        "solver.install.failed",
        "solver.install.no-recipe",
        "solver.install.refused",
        "solver.install.tool-required",
        "solver.install.unknown-tool",
        "solver.remove.all-with-tool",
        "solver.remove.consent-required",
        "solver.remove.incomplete",
        "solver.remove.refused",
        "solver.remove.target-required",
        "sparam.export.gapped-ports",
        "sparam.export.no-s-parameters",
        "sparam.export.unsupported-format",
        "sparam.sweep.needs-data-format",
        "wsprobe.shorted",
    ];

    private string[] Args(string argLine)
        => [.. argLine.Split('|').Select(a => a.Replace("<TMP>", _tmp))];

    private string Normalize(string s)
        => s.Replace(RepoRoot(), "<ROOT>", StringComparison.Ordinal)
            .Replace(_tmp, "<TMP>", StringComparison.Ordinal);

    private static string GoldenPath(string name)
        => Path.Combine(RepoRoot(), "tests", "Ui.Tests", "Cli", "golden", $"{name}.stdout.txt");

    private (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
        => Launch(culture: null, args);

    /// <summary>
    /// Runs the BUILT <c>CircuitRF.Cli.dll</c> from the repository root, never
    /// <c>dotnet run --project src/Cli</c> — a nested <c>dotnet run</c> starts an MSBuild inside a
    /// <c>dotnet test</c> that already holds this repository's build locks and does not finish. This
    /// is <c>EmCliVerbTests</c>' pattern verbatim, down to the <c>CliDir</c> assembly metadata; see
    /// its own remarks for the full account.
    ///
    /// <para><b>Both pipes are drained concurrently</b>, for the reason recorded there: reading
    /// stdout to the end and only then reading stderr deadlocks the moment the child fills stderr's
    /// buffer, and <c>lp</c> is chatty enough on stderr to reach it.</para>
    /// </summary>
    private (int ExitCode, string StdOut, string StdErr) Launch(string? culture, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory       = RepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
        };
        psi.ArgumentList.Add(CliDll());
        foreach (string a in args) psi.ArgumentList.Add(a);

        // A culture is set on the CHILD, because a CultureInfo assignment in this process would not
        // reach a separate one — and a separate one is the only place the invariance rule can be
        // tested, since it is the CLI's own formatting that is under test.
        if (culture is not null)
        {
            psi.Environment["DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY"] = "false";
            psi.Environment["LANG"]   = culture + ".UTF-8";
            psi.Environment["LC_ALL"] = culture + ".UTF-8";
        }

        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string CliDll()
    {
        string cliDir = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(
                typeof(CliStructuredOutputTests).Assembly)
            .First(a => a.Key == "CliDir").Value!;
        string path = Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll"));
        Assert.True(File.Exists(path),
            $"the CLI was not built beside these tests: {path} — the ReferenceOutputAssembly=\"false\" " +
            "project reference in CircuitRF.Ui.Tests.csproj is what guarantees it, so check that first");
        return path;
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }

    private static string Raw(JsonElement e, string property) => e.GetProperty(property).GetRawText();
}
