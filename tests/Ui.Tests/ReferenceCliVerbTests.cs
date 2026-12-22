// ================================================================
//  ReferenceCliVerbTests.cs — the gate for `circuitrf reference` and for the component catalogue
//  (docs/sonnet-briefs/brief-automation-6-reference-and-components.md §6).
//
//  ── What these tests exist to catch ───────────────────────────────────────────────────────────
//
//  §6.1 The embedded set IS the authored set. This is the gate for R-aut6-5's named trap — a class
//       shipped without its <EmbeddedResource> items compiles, enumerates nothing, and reports
//       nothing — which ShippedTechnologies' own header records as already paid for once. Adding a
//       topic to ReferenceLibrary.TopicNames and not to the .csproj fails HERE, by name.
//
//  §6.3 The catalogue is GENERATED, proven by a negative. Every assertion below is made against the
//       live registry rather than against a committed list, because a committed golden of all 68
//       primitives would pass forever after somebody froze it. Where a value is asserted it is
//       asserted to EQUAL what the registry says at that moment, so a registry change moves both
//       sides together and a transcription would move only one.
//
//  §6.4 DocTables and the catalogue agree — for every SymbolKind the docs render, the rendered
//       table's rows are the catalogue's rows, in order.
//
//  §6.5 R-aut6-9 is exercised: a variadic primitive reports its port count as parameter-determined
//       and names the parameter. NOTHING here constructs a parameterized model — that is asserted
//       structurally by the sweep over every kind rather than left as a rule to remember.
//
//  §6.6 R-aut6-10 is exercised: both §2.3 lists appear in the output, asserted by token.
//
//  The CLI is launched as the already-built CircuitRF.Cli.dll rather than `dotnet run --project`,
//  which is a hang inside `dotnet test` and not merely a cost (EmCliVerbTests.RunCli records why).
// ================================================================

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CircuitRF.Design.Reference;
using CircuitRF.Design.Schematic;
using CircuitRF.Core.Devices;
using CircuitRF.Ui.Diagnostics;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests;

public sealed class ReferenceCliVerbTests(ITestOutputHelper output)
{
    // ══ §6.1 — the embedded set is the authored set ══════════════════════════════════════════════

    /// <summary>
    /// Every topic resolves to a non-empty embedded stream whose bytes ARE the authored file's.
    ///
    /// <para>This is the one that catches a class shipped without its resources. It fails two ways:
    /// a topic with no <c>&lt;EmbeddedResource&gt;</c> item throws on the missing stream, and a topic
    /// whose item points somewhere else compares unequal against the file in
    /// <c>docs/user/src/reference/</c>.</para>
    /// </summary>
    [Fact]
    public void EveryTopic_IsEmbedded_AndItsBytesAreTheAuthoredFile()
    {
        Assert.Equal(ReferenceLibrary.TopicNames.Count, ReferenceLibrary.Topics.Count);
        Assert.NotEmpty(ReferenceLibrary.Topics);

        int total = 0;
        foreach (var topic in ReferenceLibrary.Topics)
        {
            string raw = ReferenceLibrary.Raw(topic);
            Assert.False(raw.Length == 0, $"'{topic.Topic}' resolved to an empty stream.");

            string stem = ReferenceLibrary.FileStem(topic.Topic);
            string authored = Path.Combine(RepoRoot(), "docs", "user", "src", "reference", stem + ".md");
            Assert.True(File.Exists(authored), $"'{topic.Topic}' names no authored page at {authored}");

            // Byte for byte. The front matter and the {{…}} placeholders are stripped at READ, not
            // at build, precisely so this comparison can be made (R-aut6-6).
            Assert.Equal(File.ReadAllText(authored), raw);

            total += Encoding.UTF8.GetByteCount(raw);
        }

        // Reported rather than asserted: it ships in every binary on every platform, and nobody will
        // notice it growing unless somebody writes it down (§7).
        output.WriteLine($"embedded reference text: {total:N0} bytes across {ReferenceLibrary.Topics.Count} topics");
    }

    /// <summary>Front matter and placeholders are gone from what a caller receives — and the title
    /// and lede survive as fields rather than being thrown away with the block they came from.</summary>
    [Fact]
    public void WhatIsServed_CarriesNoFrontMatterAndNoPlaceholders()
    {
        foreach (var topic in ReferenceLibrary.Topics)
        {
            string served = ReferenceLibrary.Read(topic);

            Assert.False(served.StartsWith("---", StringComparison.Ordinal),
                         $"'{topic.Topic}' still opens with its front matter.");
            Assert.DoesNotContain("{{", served, StringComparison.Ordinal);
            Assert.False(topic.Title.Length   == 0, $"'{topic.Topic}' has no title.");
            Assert.False(topic.Summary.Length == 0, $"'{topic.Topic}' has no lede.");
            Assert.False(served.Trim().Length == 0, $"'{topic.Topic}' served nothing at all.");
        }
    }

    /// <summary><c>cli.md</c> is excluded on purpose — the largest page of them all, and the one a
    /// protocol client needs least because it already has every verb's schema from
    /// <c>tools/list</c> (R-aut6-2). A later "just add every page" would silently undo that.</summary>
    [Fact]
    public void TheTopicSetIsCurated_AndDoesNotCarryTheCliPage()
    {
        Assert.DoesNotContain("cli", ReferenceLibrary.TopicNames);
        // 14 since simulations and cosimulation joined, so an agent can find the cubes of an envelope or far-field run to plot.
        // 15 since chain-budget joined: the parts and parameters a .cchain may name, which no verb's schema carries.
        // 16 since process-kits joined (brief-pk-1): the method of building a process kit from a foundry's documents,
        // which an agent has to be able to find through the server.
        // 17 since pdk-authoring joined: the generator API a kit's cells are drawn with, which that method points to.
        // 18 since remote-host joined (brief-em3d-145): an agent sets a Linux host up from it, through the server alone.
        Assert.True(ReferenceLibrary.TopicNames.Count < 19,
                    "the topic set has grown past a curated one; R-aut6-2 says reading is the expensive direction.");
    }

    // ══ §6.3 — the catalogue is generated ════════════════════════════════════════════════════════

    /// <summary>
    /// Every parameter row of every entry equals what the registry says RIGHT NOW.
    ///
    /// <para>Asserted against the registry rather than against a committed list, which is what makes
    /// this a generation test rather than a transcription test: change a default in
    /// <see cref="ComponentTypeRegistry"/> and both sides move together; transcribe one and only one
    /// side moves.</para>
    /// </summary>
    [Fact]
    public void EveryCatalogueRow_IsWhatTheRegistrySaysNow()
    {
        int rows = 0;
        foreach (var entry in ComponentCatalog.All())
            foreach (var symbol in entry.Symbols)
            {
                var kind = Enum.Parse<SymbolKind>(symbol.Kind);
                var live = ComponentCatalog.Parameters(kind, PortCountUsedFor(kind));

                Assert.Equal(live.Count, symbol.Parameters.Count);
                for (int i = 0; i < live.Count; i++)
                {
                    Assert.Equal(live[i].Name,       symbol.Parameters[i].Name);
                    Assert.Equal(live[i].Expression, symbol.Parameters[i].Expression);
                    Assert.Equal(live[i].Unit,       symbol.Parameters[i].Unit);
                    Assert.Equal(live[i].ShowOnSchematic, symbol.Parameters[i].ShowOnSchematic);
                    Assert.Equal(ComponentTypeRegistry.ParameterDescription(kind, live[i].Name),
                                 symbol.Parameters[i].Meaning);
                    rows++;
                }

                Assert.Equal(ComponentTypeRegistry.DisplayName(kind), symbol.DisplayName);
                Assert.Equal(ComponentTypeRegistry.Get(kind).Category.ToString(), symbol.Category);
            }

        // Not vacuous: an empty catalogue would satisfy every loop above.
        Assert.True(rows > 300, $"only {rows} parameter rows were compared");
    }

    /// <summary>
    /// The tokens are <see cref="ComponentModelFactory"/>'s own keys, all of them, plus the
    /// <c>EngineReference</c> targets it does not answer to. Nothing is invented and nothing is
    /// dropped.
    /// </summary>
    [Fact]
    public void EveryFactoryToken_IsInTheCatalogue()
    {
        var catalogue = ComponentCatalog.All().Select(e => e.Type).ToHashSet(StringComparer.Ordinal);

        foreach (string token in ComponentModelFactory.PrimitiveTypeNames)
            Assert.Contains(token, catalogue);

        // …and nothing that is neither a factory token nor an EngineReference target.
        var drawn = Enum.GetValues<SymbolKind>()
                        .Where(k => !LibraryCatalog.InternalOnlyKinds.Contains(k))
                        .Select(k => ComponentTypeRegistry.EngineReference(k))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in ComponentCatalog.All())
            Assert.True(ComponentModelFactory.IsPrimitive(entry.Type) || drawn.Contains(entry.Type),
                        $"'{entry.Type}' is in the catalogue and is neither a primitive nor drawn by anything.");

        output.WriteLine($"catalogue: {catalogue.Count} entries over " +
                         $"{ComponentModelFactory.PrimitiveTypeNames.Count} factory tokens");
    }

    /// <summary>The opaque base64 payload stays out of both the page and the machine answer, because
    /// it is one filter in one place now (R-aut6-11).</summary>
    [Theory]
    [InlineData(SymbolKind.Match)]
    [InlineData(SymbolKind.WBond)]
    public void TheBase64DesignPayload_IsNotOfferedAsARow(SymbolKind kind)
    {
        Assert.Contains(ComponentTypeRegistry.DefaultParameters(kind, 0), p => p.Name == "Design");
        Assert.DoesNotContain(ComponentCatalog.Parameters(kind, 0), p => p.Name == "Design");
        Assert.DoesNotContain("Design", DocTables.ComponentParameters(kind, 2), StringComparison.Ordinal);
    }

    // ══ §6.4 — DocTables and the catalogue agree ═════════════════════════════════════════════════

    /// <summary>
    /// For every <see cref="SymbolKind"/> the docs render, the rendered table's rows are the
    /// catalogue's rows, in order. One computation, two renderings (R-aut6-11) — so the page and the
    /// machine answer cannot disagree the first time one is changed.
    /// </summary>
    [Fact]
    public void TheRenderedDocTable_HasTheCatalogueRows_InOrder()
    {
        int checkedKinds = 0;

        foreach (var (kind, _, ports) in SymbolArtworkGenerator.Catalog)
        {
            string html = DocTables.ComponentParameters(kind, ports);
            var    rows = ComponentCatalog.Parameters(kind, ports);

            if (rows.Count == 0)
            {
                // Two different sentences, because an empty list has two meanings: an SDD's rows are
                // the user's to author, an IProbe simply has none. The registry's own indexed-
                // parameter template is what separates them.
                Assert.Contains(
                    ComponentTypeRegistry.UserParamTemplate(kind) is not null
                        ? "No fixed parameters"
                        : "No parameters.",
                    html, StringComparison.Ordinal);
                checkedKinds++;
                continue;
            }

            int at = 0;
            foreach (var p in rows)
            {
                int found = html.IndexOf($"<td>{System.Net.WebUtility.HtmlEncode(p.Name)}</td>", at,
                                         StringComparison.Ordinal);
                Assert.True(found >= 0,
                    $"{kind}: the docs table does not carry '{p.Name}' at or after the previous row.");
                at = found + 1;
            }
            checkedKinds++;
        }

        Assert.True(checkedKinds > 50, $"only {checkedKinds} kinds were compared");
    }

    /// <summary>The generated PIN table says what the figure cannot: which net is which, and in what
    /// order. It reads the same <see cref="ComponentCatalog"/> the catalogue does, so the page and
    /// the machine answer name the same terminals.</summary>
    [Fact]
    public void TheRenderedPinTable_NamesTheCataloguesTerminals_InOrder()
    {
        int withPins = 0;
        foreach (var (kind, _, ports) in SymbolArtworkGenerator.Catalog)
        {
            string html = DocTables.ComponentPins(kind, ports);
            var    p    = ComponentCatalog.PortsOf(kind);

            if (p.Names.Count == 0) continue;

            if (p.Names.Count == 1)
            {
                // A single terminal is a sentence, not a two-column table with one row in it — see
                // AOneTerminalComponentGetsASentence_NotATable. The name still has to appear.
                Assert.Contains(System.Net.WebUtility.HtmlEncode(p.Names[0]), html, StringComparison.Ordinal);
                withPins++;
                continue;
            }

            int at = 0;
            foreach (string name in p.Names)
            {
                int found = html.IndexOf($"<td>{System.Net.WebUtility.HtmlEncode(name)}</td>", at,
                                         StringComparison.Ordinal);
                Assert.True(found >= 0, $"{kind}: the pin table does not carry terminal '{name}' in order.");
                at = found + 1;
            }
            withPins++;
        }
        Assert.True(withPins > 50, $"only {withPins} kinds had a pin table");
    }

    // ══ §6.5 — R-aut6-9 ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A kind whose pin geometry is generated from N is REPORTED as parameter-determined, and names
    /// the parameter.
    ///
    /// <para>The variadic set is MEASURED, not listed: a kind that answers with a different number of
    /// pins at 2 and at 3 is variadic, whatever anyone remembered to declare. So a future variadic
    /// component added without a <see cref="ComponentTypeRegistry.PortCountParameter"/> arm fails
    /// here rather than quietly publishing a plausible, specific, wrong port count.</para>
    /// </summary>
    [Fact]
    public void AKindWhosePinsDependOnN_ReportsThatAndNamesTheParameter()
    {
        int variadic = 0;

        foreach (var kind in Enum.GetValues<SymbolKind>())
        {
            if (LibraryCatalog.InternalOnlyKinds.Contains(kind)) continue;
            if (SymbolPortDefs.For(kind, 2).Length == SymbolPortDefs.For(kind, 3).Length) continue;

            var ports = ComponentCatalog.PortsOf(kind);
            Assert.True(ports.DeterminedBy is { Length: > 0 },
                $"{kind}'s pin count depends on N and the catalogue reports it as fixed — the exact " +
                "number-that-is-plausible-and-wrong R-aut6-9 exists to prevent. Add a " +
                "ComponentTypeRegistry.PortCountParameter arm for it.");
            Assert.Null(ports.Count);
            Assert.Equal(ComponentCatalog.ListedPortCount, ports.ListedAt);
            variadic++;
        }

        Assert.True(variadic >= 4, $"only {variadic} variadic kinds were found; expected SnP, ZPort, SDD, VerilogA");
    }

    /// <summary>The four named in R-aut6-9, reported by TOKEN with the parameter that sets each.
    /// <c>Switch</c> is the interesting one: two tiles with fixed pin sets over one engine component
    /// whose port count is <c>1 + Throws</c>, so the tile is fixed and the token is not.</summary>
    [Theory]
    [InlineData("SDD",      "NumPorts")]
    [InlineData("Z_Port",   "NumPorts")]
    [InlineData("SnP",      "NumPorts")]
    [InlineData("VerilogA", "Pins")]
    [InlineData("Switch",   "Throws")]
    [InlineData("wBond",    "Arrays")]
    public void AVariadicToken_ReportsNoCount_AndNamesWhatSetsIt(string token, string parameter)
    {
        var entry = ComponentCatalog.All().Single(e => e.Type == token);

        Assert.Null(entry.Ports.Count);
        Assert.Equal(parameter, entry.Ports.DeterminedBy);
    }

    /// <summary>
    /// Nothing in the catalogue instantiates a parameterized model.
    ///
    /// <para>Asserted by running the whole catalogue with the factory's parameterized path made to
    /// throw is not possible here, so it is asserted the way it can be: the catalogue is built and
    /// every parameterized token comes back with either a symbol-derived answer or none at all —
    /// never a count only a constructed model could have produced.</para>
    /// </summary>
    [Fact]
    public void NoParameterizedTokenReportsACountThatOnlyAModelCouldKnow()
    {
        foreach (var entry in ComponentCatalog.All())
        {
            if (!ComponentModelFactory.TakesParameters(entry.Type)) continue;
            if (entry.Ports.Count is not { } n) continue;

            // A count is only legitimate here when a SYMBOL produced it — that is
            // SymbolPortDefs' own answer, which NetExtractor emits nets by.
            Assert.NotEmpty(entry.Symbols);
            Assert.All(entry.Symbols, s => Assert.Equal(n, s.Ports.Count));
        }
    }

    // ══ §6.6 — R-aut6-10, the two §2.3 lists ═════════════════════════════════════════════════════

    /// <summary>
    /// The <c>EngineReference</c> targets no factory entry answers to. They are IN the
    /// catalogue, marked not simulatable, with a note — not quietly filtered into an intersection.
    ///
    /// <para>Measured on 2026-09-05 and unchanged when this was built, except for VProbe, which was
    /// added afterwards and belongs here for a reason of its own: unlike the other sentinels a
    /// VProbe line really does reach a <c>.cnl</c> and the elaborator, which turns it into a
    /// net-name alias and builds nothing. A difference is a change in what circuitRF can draw versus
    /// what it can place, which is worth knowing on its own — so this asserts both the membership
    /// AND that the measured list is still exactly these.</para>
    /// </summary>
    [Fact]
    public void EveryDrawnTypeTheEngineCannotBuild_IsReportedAsSuch()
    {
        string[] expected = ["GND", "InitC", "MEAS", "Pin", "SpiceModel", "VAR", "VProbe"];

        var measured = Enum.GetValues<SymbolKind>()
            .Where(k => !LibraryCatalog.InternalOnlyKinds.Contains(k))
            .Select(k => ComponentTypeRegistry.EngineReference(k))
            .Where(t => !ComponentModelFactory.IsPrimitive(t))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, measured);

        foreach (string token in measured)
        {
            var entry = ComponentCatalog.All().Single(e => e.Type == token);
            Assert.False(entry.Simulatable);
            Assert.True(entry.Placeable);
            Assert.False(entry.Note.Length == 0, $"'{token}' is not simulatable and says nothing about why.");
        }
    }

    /// <summary>
    /// The nine factory types no <c>EngineReference</c> maps to (the WSProbe's symbol is WSP-4's).
    /// Placeable in a <c>.cnl</c>, drawn by nothing — and reported with their token and an explicit
    /// note, for the same reason.
    /// </summary>
    [Fact]
    public void EveryPlaceableTypeNothingDraws_IsReportedAsSuch()
    {
        // "WSProbe" left this list on 2026-09-08: WSP-4 gave the probe a palette tile, so the engine
        // primitive is now drawn by a SymbolKind like every other placeable one.
        string[] expected = ["Chain", "ComposedCore", "ExtDevice", "I_nTone", "RSPIRAL", "SemiC", "Short", "Term", "V_nTone"];

        var drawn = Enum.GetValues<SymbolKind>()
            .Where(k => !LibraryCatalog.InternalOnlyKinds.Contains(k))
            .Select(k => ComponentTypeRegistry.EngineReference(k))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var measured = ComponentModelFactory.PrimitiveTypeNames
            .Where(t => !drawn.Contains(t))
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, measured);

        foreach (string token in measured)
        {
            var entry = ComponentCatalog.All().Single(e => e.Type == token);
            Assert.True(entry.Simulatable);
            Assert.False(entry.Placeable);
            Assert.False(entry.Note.Length == 0, $"'{token}' has no palette entry and says nothing about it.");
            Assert.Empty(entry.Symbols);
        }
    }

    /// <summary>
    /// R-aut6-12: the four <see cref="SymbolKind"/>s with no explicit <c>DefaultParameters</c> arm,
    /// measured rather than assumed.
    ///
    /// <para>Reported, not closed. An empty result carries two meanings — "no parameters" and
    /// "nobody wrote an arm" — and adding an arm to make a catalogue look complete is exactly the
    /// silent-wrong-value failure this whole surface exists to prevent.</para>
    /// </summary>
    [Fact]
    public void TheUnarmedKinds_AreTheFourMeasuredOnes()
    {
        var unarmed = Enum.GetValues<SymbolKind>()
            .Where(k => ComponentTypeRegistry.DefaultParameters(k, 0).Count == 0)
            .OrderBy(k => k.ToString(), StringComparer.Ordinal)
            .ToArray();

        // Every kind that returns nothing — the four with no arm, PLUS the ones whose arm returns []
        // on purpose (Var and Meas author their own rows; Mutual references instances by name).
        output.WriteLine("kinds with no parameters at all: " + string.Join(", ", unarmed));

        Assert.Contains(SymbolKind.Ground,  unarmed);   // genuinely parameterless
        Assert.Contains(SymbolKind.IProbe,  unarmed);   // genuinely parameterless
        Assert.Contains(SymbolKind.Generic, unarmed);   // not user-placeable; the question does not arise
        Assert.Contains(SymbolKind.Unknown, unarmed);   // ditto
    }

    // ══ the verb ═════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void WithNoArguments_ItListsTheTopicsAndTheirSizes()
    {
        var run = RunCli("reference", "--json");
        Assert.Equal(0, run.ExitCode);

        var topics = Payload(run.StdOut).GetProperty("reference").GetProperty("topics");
        var names  = topics.EnumerateArray().Select(t => t.GetProperty("topic").GetString()).ToArray();

        // The authored pages first, then the GENERATED topics: the document formats (AUT-10
        // R-aut10-3/4, plus .clay/.cem/.wBond), the analysis directives (R-aut10-1), the component
        // index before the catalogue it indexes, and what ships.
        Assert.Equal(
            ReferenceLibrary.TopicNames.Concat(["data-display", "technology", "layout", "em-setup", "em-result", "wbond",
                                               "3d-view", "materials", "schematic", "cmc", "analyses", "tuning", "goals",
                                               "optimizers", "statistics", "component-index",
                                               "components", "technologies", "examples", "packages", "shipped-materials", "plugins"]),
            names);

        foreach (var t in topics.EnumerateArray())
        {
            Assert.True(t.GetProperty("bytes").GetInt32() > 0, "a topic reported no size at all.");
            // A LISTING costs a line per topic, never the library — that is the whole point of
            // carrying the size (R-aut6-3).
            Assert.False(t.TryGetProperty("text", out _), $"{t.GetProperty("topic")} carried its text in the LIST.");
        }
    }

    [Fact]
    public void OneTopic_ComesBackAsItsOwnText_OnStdoutAndInTheDocument()
    {
        var run = RunCli("reference", "netlist");
        Assert.Equal(0, run.ExitCode);

        var topic = ReferenceLibrary.Find("netlist")!;
        Assert.Equal(ReferenceLibrary.Read(topic), run.StdOut);

        var json = RunCli("reference", "netlist", "--json");
        Assert.Equal(ReferenceLibrary.Read(topic),
                     Payload(json.StdOut).GetProperty("reference").GetProperty("topic")
                                         .GetProperty("text").GetString());
    }

    [Fact]
    public void OnePrimitive_ComesBackWithItsTerminalsAndItsParameters()
    {
        var run = RunCli("reference", "components", "MLIN", "--json");
        Assert.Equal(0, run.ExitCode);

        var one = Payload(run.StdOut).GetProperty("reference").GetProperty("components")
                                     .EnumerateArray().Single();

        Assert.Equal("MLIN", one.GetProperty("type").GetString());
        Assert.True(one.GetProperty("simulatable").GetBoolean());

        var names = one.GetProperty("symbols")[0].GetProperty("parameters")
                       .EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToArray();

        Assert.Equal(ComponentCatalog.Parameters(SymbolKind.Mlin, 0).Select(p => p.Name), names);
    }

    // ══ what ships, and the cheap index ═════════════════════════════════════════════════════════

    /// <summary>
    /// The index has one row per catalogue type, in the catalogue's order, and costs a small fraction
    /// of it — the whole reason it exists is that the catalogue did not fit in one tool result.
    /// </summary>
    [Fact]
    public void TheComponentIndex_HasEveryCatalogueType_AtAFractionOfItsSize()
    {
        var run = RunCli("reference", "component-index", "--json");
        Assert.Equal(0, run.ExitCode);

        var rows = Payload(run.StdOut).GetProperty("reference").GetProperty("componentIndex").EnumerateArray().ToArray();
        Assert.Equal(ComponentCatalog.All().Select(e => e.Type), rows.Select(r => r.GetProperty("type").GetString()));

        var mlin = rows.Single(r => r.GetProperty("type").GetString() == "MLIN");
        Assert.Equal(2, mlin.GetProperty("nets").GetInt32());

        int index = Encoding.UTF8.GetByteCount(RunCli("reference", "component-index").StdOut);
        int whole = Encoding.UTF8.GetByteCount(RunCli("reference", "components").StdOut);
        Assert.True(index * 5 < whole, $"the index is {index} B against the catalogue's {whole} B.");
    }

    /// <summary>
    /// <c>technologies</c> lists what <c>new workspace --tech</c> accepts: on a machine with nothing added, exactly the
    /// technologies that ship, with the default flagged; with a process kit added under Settings ▸ Technologies, that
    /// kit too, marked as one. It narrows to one by id and refuses an id that does not exist by listing the ones that do.
    /// The child gets a state folder of its own (<c>CRF_STATE_DIR</c>), so what this machine's user has added cannot
    /// change the answer.
    /// </summary>
    [Fact]
    public void Technologies_AreTheOnesNewWorkspaceAccepts_ShippedAndAdded_AndOneNarrowsByItsId()
    {
        string state = Path.Combine(Path.GetTempPath(), "crf-ref-tech-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            Technologies_InState(state);
        }
        finally { try { Directory.Delete(state, true); } catch { /* best effort */ } }
    }

    private static void Technologies_InState(string state)
    {
        var env = new Dictionary<string, string> { [CircuitRF.Design.UserStateDirectory.EnvironmentVariable] = state };
        var shipped = CircuitRF.Design.Layout.ShippedTechnologies.All.Select(e => e.Id).ToArray();

        var all = Payload(RunCliIn(RepoRoot(), env, "reference", "technologies", "--json").StdOut)
            .GetProperty("reference").GetProperty("technologies").EnumerateArray().ToArray();
        Assert.Equal(shipped, all.Select(t => t.GetProperty("id").GetString()));
        Assert.All(all, t => Assert.Equal("shipped", t.GetProperty("origin").GetString()));
        Assert.Equal(CircuitRF.Design.Layout.ShippedTechnologies.DefaultId,
                     all.Single(t => t.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetString());

        // A process kit added under Settings ▸ Technologies is a technology new workspace takes, so it is listed.
        string kit = Path.Combine(state, "kits", "RefKit");
        Assert.Equal(0, RunCliIn(RepoRoot(), env, "new", "process-kit", kit, "--from", shipped[0]).ExitCode);
        // The link Settings ▸ Add Process Kit writes, written into the CHILD's state folder: InstallKit here would write
        // into this test process's own, which is the real user's.
        string links = Directory.CreateDirectory(Path.Combine(state, "technologies")).FullName;
        File.WriteAllText(Path.Combine(links, "RefKit" + CircuitRF.Design.Layout.TechnologyCatalog.KitLinkExtension),
                          new System.Text.Json.Nodes.JsonObject { ["ProcessKit"] = kit }.ToJsonString());
        var withKit = Payload(RunCliIn(RepoRoot(), env, "reference", "technologies", "--json").StdOut)
            .GetProperty("reference").GetProperty("technologies").EnumerateArray().ToArray();
        Assert.Equal("process-kit", withKit.Single(t => t.GetProperty("id").GetString() == "RefKit").GetProperty("origin").GetString());

        string mmic = shipped.First(id => id.StartsWith("mmic-", StringComparison.Ordinal));
        var one = Payload(RunCli("reference", "technologies", mmic, "--json").StdOut)
            .GetProperty("reference").GetProperty("technologies").EnumerateArray().Single();
        var tech = CircuitRF.Design.Layout.ShippedTechnologies.Load(mmic);
        Assert.Equal(tech.Stackup.Layers.Select(l => l.Name),
                     one.GetProperty("stackup").EnumerateArray().Select(l => l.GetProperty("name").GetString()));

        var refused = RunCli("reference", "technologies", "no-such-process", "--json");
        Assert.Equal(1, refused.ExitCode);
        var d = Diagnostics(refused.StdOut).Single();
        Assert.Equal("reference.technology.unknown", d.GetProperty("id").GetString());
        Assert.Contains(mmic, d.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>shipped-materials</c> lists every record of every library that ships, and nothing else —
    /// both directions, against the embedded libraries read through the library reader — with each
    /// record's role as the <c>.cmat</c> format defines it.
    /// </summary>
    [Fact]
    public void ShippedMaterials_AreEveryRecordOfEveryShippedLibrary()
    {
        var expected = CircuitRF.Design.Layout.MaterialLibraries.ShippedLibraryNames()
            .SelectMany(lib => CircuitRF.Design.Layout.MaterialLibraries.LoadShipped(lib).Select(m => lib + "|" + m.Name))
            .ToArray();
        Assert.NotEmpty(expected);

        var rows = Payload(RunCli("reference", "shipped-materials", "--json").StdOut)
            .GetProperty("reference").GetProperty("materials").EnumerateArray().ToArray();
        Assert.Equal(expected, rows.Select(r => r.GetProperty("library").GetString() + "|" + r.GetProperty("name").GetString()));

        string Role(string name) => rows.First(r => r.GetProperty("name").GetString() == name).GetProperty("role").GetString()!;
        Assert.Equal("conductor", Role("Gold"));
        Assert.Equal("dielectric", Role("GaAs"));
    }

    /// <summary>Where each pin sits is the extractor's own table — what a wire in a hand-written
    /// <c>.csch</c> must end on, and what one client had to measure from rendered pixels.</summary>
    [Fact]
    public void ASymbolsPins_AreTheTableExtractionConnectsBy()
    {
        var run = RunCli("reference", "components", "MLIN", "--json");
        var pins = Payload(run.StdOut).GetProperty("reference").GetProperty("components")[0]
                                      .GetProperty("symbols")[0].GetProperty("pins").EnumerateArray()
                                      .Select(p => (p.GetProperty("name").GetString(),
                                                    p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble()))
                                      .ToArray();

        Assert.Equal(SymbolPortDefs.For(SymbolKind.Mlin, ComponentCatalog.ListedPortCount)
                                   .Select(p => ((string?)p.Name, (double)p.LocalX, (double)p.LocalY)), pins);
        Assert.Contains("pins at R0: 1 (-200, 0)  2 (200, 0)", RunCli("reference", "components", "MLIN").StdOut);
    }

    /// <summary>A <c>.csch</c> names a component by SYMBOL KIND; asking by that name finds the .cnl
    /// token it places.</summary>
    [Fact]
    public void AComponentNamedByItsSymbolKind_FindsTheTokenItPlaces()
    {
        var run = RunCli("reference", "components", "TermG", "--json");
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("Port", Payload(run.StdOut).GetProperty("reference").GetProperty("components")[0]
                                                .GetProperty("type").GetString());
    }

    /// <summary>
    /// The schematic topic's worked example is a real file: lifted out of the served text, it checks
    /// with nothing to say and extracts to the lines the topic says it does. A preamble whose example
    /// had drifted from the reader would teach exactly the misspellings the topic exists to prevent.
    /// </summary>
    [Fact]
    public void TheSchematicTopicsExample_ChecksCleanAndExtractsAsItSays()
    {
        string text = RunCli("reference", "schematic").StdOut.Replace("\r\n", "\n");
        string Block(string after, string before)
        {
            int start = text.IndexOf(after, StringComparison.Ordinal) + after.Length;
            int end   = text.IndexOf(before, start, StringComparison.Ordinal);
            return string.Join("\n", text[start..end].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        }
        string json      = Block("This is a whole file:", "It extracts to:");
        string[] netlist = Block("It extracts to:", "Nine things").Split('\n');

        string dir = Path.Combine(Path.GetTempPath(), "crf-ref-csch-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            string csch = Path.Combine(dir, "pad.csch");
            File.WriteAllText(csch, json);

            var check = RunCli("check", csch);
            Assert.True(check.ExitCode == 0, check.StdErr);
            Assert.Contains("0 error(s), 0 warning(s)", check.StdErr + check.StdOut);

            var extracted = RunCli("netlist", csch).StdOut.Split('\n').Select(l => l.Trim()).ToHashSet();
            foreach (string line in netlist)
                Assert.True(extracted.Contains(line), $"the topic says the example extracts to '{line}'; it does not.");
        }
        finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }
    }

    /// <summary>An unknown topic LISTS the real ones — <c>--tech</c>'s precedent, never a
    /// fallback.</summary>
    [Fact]
    public void AnUnknownTopic_IsRefused_ListingTheRealOnes()
    {
        var run = RunCli("reference", "nosuchthing", "--json");
        Assert.Equal(1, run.ExitCode);

        var d = Diagnostics(run.StdOut).Single();
        Assert.Equal("reference.topic.unknown", d.GetProperty("id").GetString());
        foreach (string topic in ReferenceLibrary.TopicNames)
            Assert.Contains(topic, d.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownPrimitive_IsRefused_ListingTheRealOnes()
    {
        var run = RunCli("reference", "components", "MLINE", "--json");
        Assert.Equal(1, run.ExitCode);

        var d = Diagnostics(run.StdOut).Single();
        Assert.Equal("reference.component.unknown", d.GetProperty("id").GetString());
        Assert.Contains("MLIN", d.GetProperty("message").GetString()!, StringComparison.Ordinal);
    }

    /// <summary>A name on a topic that has no names inside it. Refused rather than ignored — a
    /// dropped argument is a query answered differently with nothing said about it.</summary>
    [Fact]
    public void ANameOnAProseTopic_IsRefused()
    {
        var run = RunCli("reference", "netlist", "MLIN", "--json");
        Assert.Equal(1, run.ExitCode);
        Assert.Equal("reference.args.item-not-for-topic", Diagnostics(run.StdOut).Single().GetProperty("id").GetString());
    }

    /// <summary>It reads no file and writes none. Run from an empty directory with no arguments at
    /// all beyond the verb — the answer is complete anyway, which is what makes this capability
    /// usable before a design exists.</summary>
    [Fact]
    public void ItNeedsNoWorkspaceAndWritesNothing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "crf-ref-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            var run = RunCliIn(dir, "reference", "components", "R", "--json");
            Assert.Equal(0, run.ExitCode);
            Assert.Empty(Directory.GetFileSystemEntries(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    /// <summary>The port count the catalogue lists a kind's rows at — 0 for a fixed kind, which is
    /// what the registry functions take to mean "the type's own".</summary>
    private static int PortCountUsedFor(SymbolKind kind)
        => ComponentTypeRegistry.PortCountParameter(kind) is null ? 0 : ComponentCatalog.ListedPortCount;

    private static JsonElement Payload(string stdout)
        => JsonDocument.Parse(stdout).RootElement.GetProperty("result");

    private static JsonElement[] Diagnostics(string stdout)
        => [.. JsonDocument.Parse(stdout).RootElement.GetProperty("diagnostics").EnumerateArray()];

    private readonly record struct CliRun(int ExitCode, string StdOut, string StdErr);


    // ══ The page's own tables sit in the page's own sections ═════════════════════════════════════

    /// <summary>
    /// Every <c>{{table: components/X}}</c> in <c>components.md</c> is in the section whose
    /// <c>{{symbol: y}}</c> names the same component.
    ///
    /// <para><b>Why this is a test and not a review note.</b> It is a bug that already shipped. The
    /// VCCS section's table was authored beneath the VCCS's own prose, and the VCVS section was
    /// later inserted ABOVE it — which left the VCCS with no table at all and printed the VCCS's
    /// <c>G</c> under the VCVS's heading, where the parameter is <c>E</c>. Nothing failed: both
    /// halves render, the numbers are real, and the only way to see it is to know what a VCVS's
    /// parameter is called. An inserted section pushing the previous one's placeholder down is the
    /// generic shape of that mistake, so the generic shape is what is gated (owner, 2026-09-05).</para>
    ///
    /// <para><b>It does not require a table.</b> Ground is one terminal on net <c>0</c> with no
    /// parameters and wants no table; several sections cover a family and legitimately carry
    /// several. What is asserted is that a table which IS present belongs to the section it is in —
    /// the only part a reader cannot check for themselves.</para>
    /// </summary>
    [Fact]
    public void EveryComponentTableIsInTheSectionForItsOwnComponent()
    {
        string page = File.ReadAllText(
            Path.Combine(RepoRoot(), "docs", "user", "src", "reference", "components.md"));

        // file stem (what {{symbol: …}} names) → SymbolKind, from the figure catalogue the page's
        // own figures come from. Nothing here transcribes that mapping.
        var kindOfStem = SymbolArtworkGenerator.Catalog.ToDictionary(r => r.File, r => r.Kind,
                                                                    StringComparer.Ordinal);

        var symbolRef = new Regex(@"\{\{symbol:\s*([a-z0-9-]+)\s*\}\}", RegexOptions.Compiled);
        var tableRef  = new Regex(@"\{\{table:\s*components/(\w+)\s*\}\}", RegexOptions.Compiled);

        // Split on ### headings — the level a component section is written at.
        // Every heading level from ### down: the FET and MOS families are one ### section with a
        // #### (and #####) sub-section per law, and each of those carries its own table. Splitting
        // only on ### would lump eight tables under six figures and report a false mismatch.
        var sections = Regex.Split(page, @"^(?=#{3,6}\s)", RegexOptions.Multiline);

        var problems = new List<string>();
        int checkedTables = 0;

        foreach (string section in sections)
        {
            string heading = section.StartsWith('#')
                ? section[..section.IndexOf('\n')].Trim()
                : "(preamble)";

            var drawn = symbolRef.Matches(section)
                                 .Select(m => m.Groups[1].Value)
                                 .Where(kindOfStem.ContainsKey)
                                 .Select(stem => kindOfStem[stem])
                                 .ToHashSet();

            foreach (System.Text.RegularExpressions.Match m in tableRef.Matches(section))
            {
                checkedTables++;
                Assert.True(Enum.TryParse<SymbolKind>(m.Groups[1].Value, ignoreCase: true, out var tabled),
                            $"{heading}: '{m.Groups[1].Value}' is not a SymbolKind.");

                if (drawn.Count == 0 || drawn.Contains(tabled)) continue;

                problems.Add(
                    $"{heading}\n" +
                    $"      shows the figure(s) for : {string.Join(", ", drawn.OrderBy(k => k.ToString(), StringComparer.Ordinal))}\n" +
                    $"      but tabulates           : {tabled}");
            }
        }

        Assert.True(checkedTables > 50, $"only {checkedTables} component tables found — the scan is not reading the page");
        Assert.True(problems.Count == 0,
            "A component table is in a section that draws a different component. That reads as the\n" +
            "section's own table and is wrong in the quietest possible way — the numbers are real,\n" +
            "they are just another part's. Usually a section was inserted above an existing table.\n\n" +
            string.Join("\n", problems));
    }

    /// <summary>
    /// A component whose terminal ORDER carries meaning says so, in one place, and both renderings
    /// read it from there.
    ///
    /// <para>The catalogue's terminal table can only ever print what <see cref="SymbolPortDefs"/>
    /// names. For the two-terminal library it names nothing — the pins are "1" and "2" — so the
    /// table said "net 1 is terminal 1" and carried no information at all (owner, 2026-09-05). What
    /// it needed was the fact a pin name cannot hold: whether the ends may be swapped. This asserts
    /// the note reaches BOTH renderings from
    /// <see cref="ComponentTypeRegistry.TerminalNote"/> rather than being written twice.</para>
    /// </summary>
    [Theory]
    [InlineData(SymbolKind.Resistor)]     // symmetric, and saying so is the whole answer
    [InlineData(SymbolKind.Inductor)]     // symmetric alone, not once a Mutual couples it
    [InlineData(SymbolKind.Srlc)]
    [InlineData(SymbolKind.Prlc)]
    [InlineData(SymbolKind.Mtaper)]       // asymmetric, told apart by a parameter
    [InlineData(SymbolKind.Match)]
    [InlineData(SymbolKind.NonlinearC)]
    [InlineData(SymbolKind.IProbe)]
    public void ATerminalOrderNoteIsStatedOnce_AndReachesBothRenderings(SymbolKind kind)
    {
        string declared = ComponentTypeRegistry.TerminalNote(kind);
        Assert.NotEqual("", declared);

        // The catalogue carries it …
        Assert.Equal(declared, ComponentCatalog.PortsOf(kind).OrderNote);

        // … the documentation table renders it …
        string html = DocTables.ComponentPins(kind, 2);
        Assert.Contains(WebUtility.HtmlEncode(declared), html, StringComparison.Ordinal);

        // … and so does the machine answer, which is the same computation reaching a caller that
        // never opens the page.
        var run = RunCli("reference", "components", ComponentTypeRegistry.EngineReference(kind));
        Assert.Equal(0, run.ExitCode);
        Assert.Contains(declared, run.StdOut, StringComparison.Ordinal);
    }

    /// <summary>
    /// The five two-terminal SOURCES name their terminals, because polarity is what tells them
    /// apart and the netlist order is the only place a caller can read it.
    ///
    /// <para>Pin ORDER is unchanged by that naming and is still the engine contract, so this asserts
    /// the position of each pin as well as its name: a rename that moved a pin would be a different
    /// circuit.</para>
    /// </summary>
    [Theory]
    [InlineData(SymbolKind.Vdc)]
    [InlineData(SymbolKind.ToneSource)]
    [InlineData(SymbolKind.CurrentToneSource)]
    [InlineData(SymbolKind.P1Tone)]
    [InlineData(SymbolKind.PnTone)]
    public void ATwoTerminalSourceNamesItsPolarity_AndKeepsItsGeometry(SymbolKind kind)
    {
        var pins = SymbolPortDefs.For(kind);

        Assert.Equal(["+", "−"], pins.Select(p => p.Name).ToArray());

        // The default two-terminal geometry, unchanged: + on top, − at the bottom.
        Assert.Equal((0f, -200f), (pins[0].LocalX, pins[0].LocalY));
        Assert.Equal((0f, +200f), (pins[1].LocalX, pins[1].LocalY));

        // And the symbol the renderer draws agrees, since those are two code paths.
        Assert.Equal(["+", "−"], BuiltInSymbols.Primitives(kind).Pins.Select(p => p.Name!).ToArray());
    }

    /// <summary>
    /// A one-terminal component is described in a sentence rather than in a two-column table with a
    /// single row in it — which is the "net 1 is terminal 1" shape this whole surface exists to
    /// avoid (owner, 2026-09-05).
    /// </summary>
    [Theory]
    [InlineData(SymbolKind.TermG)]
    [InlineData(SymbolKind.Pin)]
    [InlineData(SymbolKind.Tuner)]
    public void AOneTerminalComponentGetsASentence_NotATable(SymbolKind kind)
    {
        Assert.Single(ComponentCatalog.PortsOf(kind).Names);

        string html = DocTables.ComponentPins(kind, 1);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
        Assert.Contains("One terminal", html, StringComparison.Ordinal);
    }

    private static CliRun RunCli(params string[] args) => RunCliIn(RepoRoot(), args);

    private static CliRun RunCliIn(string workingDirectory, params string[] args)
        => RunCliIn(workingDirectory, null, args);

    private static CliRun RunCliIn(string workingDirectory, IReadOnlyDictionary<string, string>? environment, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory       = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            UseShellExecute        = false,
        };
        foreach (var (k, v) in environment ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        psi.ArgumentList.Add(CliDll());
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)!;
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return new CliRun(proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string CliDll()
    {
        string cliDir = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(
                typeof(ReferenceCliVerbTests).Assembly)
            .First(a => a.Key == "CliDir").Value!;
        return Path.GetFullPath(Path.Combine(cliDir, "CircuitRF.Cli.dll"));
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        return dir;
    }
}
