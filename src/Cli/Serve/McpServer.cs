using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Diagnostics;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;

namespace CircuitRF.Cli.Serve;

/// <summary>
/// The protocol adapter: it advertises circuitRF's capabilities to an external client and invokes
/// them on request. It owns no logic (R-aut-1) — it translates a request into an argument vector,
/// hands that to <see cref="CliEntry.Run"/>, and hands the document back.
///
/// <para><b>It calls the verb; it does not re-implement it.</b> That is what makes R-aut-13 —
/// nothing reachable here that is not reachable from the command line, and vice versa — a property
/// of the code rather than a rule to remember. The parity gate compares two documents that came out
/// of one function.</para>
///
/// <para><b>Two lanes, and the reader never blocks</b> (EMB-5 R-emb5-1). A tool that writes nothing
/// (<see cref="ServeJobs.ReadOnlyTools"/>) runs on a small pool; everything else is queued onto one
/// serial worker, as every call was before. What made the old single worker necessary — the verbs'
/// process-wide state (<see cref="JsonRun"/>, <see cref="RunHost"/>, the per-invocation flags) — is
/// per call now (<see cref="JsonRun.Isolate"/>), and <see cref="Console.Out"/> is never touched once
/// the server has silenced it. The reader loop keeps reading regardless:
/// <c>notifications/cancelled</c> and <c>ping</c> have to be answerable while a full-wave run is
/// going, and a run that cannot be cancelled is one a client times out on and retries, doubling the
/// cost of the run it gave up on. A long call may also be started as a JOB (<see cref="ServeJobs"/>)
/// and asked about later.</para>
///
/// <para><b>Destructive operations are refusals, not confirmations</b> (R-aut5-8) — and they are
/// refusals by omission rather than by a filter: there is no tool that deletes, and no capability
/// below writes outside the paths it chooses itself. A client that wants a file gone deletes it
/// itself.</para>
/// </summary>
internal sealed class McpServer
{
    /// <summary>The protocol revisions this server knows how to speak. A client asking for one of
    /// them is answered in it; anything else is answered in the newest, which is what the protocol
    /// says to do rather than failing the handshake.</summary>
    private static readonly string[] KnownProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    private readonly JsonRpc  _rpc;
    private readonly PathRoot _root;

    private readonly BlockingCollection<Action> _work = new(new ConcurrentQueue<Action>());
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight = new();

    /// <summary>EMB-5 R-emb5-1 — the read-only lane, served by <see cref="PoolSize"/> threads.</summary>
    private readonly BlockingCollection<Action> _pool = new(new ConcurrentQueue<Action>());

    /// <summary>How many read-only calls run at once. Small on purpose: a <c>check</c> of a board's <c>.cem</c> meshes
    /// it, and three meshers side by side are already most of a small machine's memory.</summary>
    internal const int PoolSize = 3;

    private readonly ServeJobs _jobs = new();

    /// <summary>The function a call's argument vector is handed to — <see cref="CliEntry.Run"/>, always, outside the
    /// scheduling tests, which put a deliberately slow verb here to pin what waits for what.</summary>
    internal Func<string[], int> Runner { get; init; } = CliEntry.Run;

    /// <summary>
    /// RC-5's batch, which is the one tool that is not a command line. It holds SESSION state — a
    /// batch is opened, stays open while an agent works, and is closed — and a process that exits
    /// after one command cannot hold that, which is why <c>revision-control.md</c> §5.3d puts it
    /// here and leaves the other three history nouns as CLI verbs.
    /// </summary>
    private readonly HistoryBatch _batch;

    /// <summary>
    /// Whether the installation this server runs out of has changed under it (R-aut13-4). Checked
    /// before every call; see <see cref="InstallationGuard"/> for what was measured.
    /// </summary>
    private readonly InstallationGuard _installation;

    /// <summary>Set when the installation changed: the read loop stops after the current message.</summary>
    private bool _leaving;

    public McpServer(JsonRpc rpc, PathRoot root, InstallationGuard? installation = null)
    {
        _rpc          = rpc;
        _root         = root;
        _batch        = new HistoryBatch(root);
        _installation = installation ?? InstallationGuard.ForThisProcess();
    }

    /// <summary>Reads until the client disconnects. Returns the process exit code.</summary>
    public int Serve()
    {
        var worker = new Thread(() => WorkerLoop(_work)) { IsBackground = true, Name = "circuitrf-serve" };
        worker.Start();
        var pool = new Thread[PoolSize];
        for (int i = 0; i < pool.Length; i++)
        {
            pool[i] = new Thread(() => WorkerLoop(_pool)) { IsBackground = true, Name = $"circuitrf-serve-read-{i + 1}" };
            pool[i].Start();
        }

        try
        {
            while (true)
            {
                var message = _rpc.Read(out string? malformed);
                if (message is null)
                {
                    // A line that is not JSON is the client's error and is reported as one; end of
                    // stream is the client disconnecting, which is not an error at all.
                    if (malformed is not null) _rpc.Error(null, JsonRpc.ParseError, "Not a JSON-RPC message.");
                    break;
                }
                Handle(message);
                if (_leaving) break;
            }
        }
        finally
        {
            // A client that disconnects mid-run: stop the run rather than leaving the process
            // holding a solve nobody is waiting for.
            foreach (var cts in _inFlight.Values) { try { cts.Cancel(); } catch { /* already done */ } }
            _jobs.CancelAll();
            _rpc.AbandonPending();
            GeneratedCells.Asker = null;
            GeneratedCells.Serving = false;
            GeneratedCells.ForgetSessionAnswers();
            _work.CompleteAdding();
            _pool.CompleteAdding();
            worker.Join(TimeSpan.FromSeconds(30));
            foreach (var t in pool) t.Join(TimeSpan.FromSeconds(30));
        }

        return _leaving ? 1 : 0;
    }

    // ── dispatch ─────────────────────────────────────────────────────────────

    private void Handle(JsonObject message)
    {
        string? method = message["method"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.String
            ? message["method"]!.GetValue<string>()
            : null;
        JsonNode? id = message["id"];

        if (method is null)
        {
            // A response, not a request. The one request this server sends is the kit-trust question
            // (AskKitTrust); its answer goes to the run waiting for it, and anything else is ignored,
            // which is what the protocol asks for.
            _rpc.Deliver(message);
            return;
        }

        // R-aut13-4: an installation replaced under this process can no longer load code it has not
        // already loaded, so a call is answered with the reason and the server leaves — never a
        // server that answers some calls and fails others with a missing-file message.
        if (method is "tools/call" or "resources/read" && _installation.Changed(out string? why))
        {
            string sentence = InstallationGuard.Sentence(why);
            _rpc.Error(id, JsonRpc.InstallationChanged, sentence);
            Console.Error.WriteLine($"[circuitRF] serve: {sentence}");
            _leaving = true;
            return;
        }

        switch (method)
        {
            case "initialize":
                _rpc.Result(id, Initialize(message["params"] as JsonObject));
                return;

            case "notifications/initialized" or "notifications/roots/list_changed":
                return;

            case "ping":
                _rpc.Result(id, new JsonObject());
                return;

            case "tools/list":
            {
                var tools = ToolCatalog.Advertise();
                tools.Add(HistoryBatch.Advertise());
                tools.Add(ServeJobs.Advertise());
                _rpc.Result(id, new JsonObject { ["tools"] = tools });
            }
                return;

            case "tools/call":
                Enqueue(id, message["params"] as JsonObject);
                return;

            case "resources/list":
                _rpc.Result(id, new JsonObject { ["resources"] = ReferenceResources.Advertise() });
                return;

            case "resources/templates/list":
                // None. Every reference resource is a fixed URI and there is nothing to template
                // over; answering with an empty list is what stops a client asking again.
                _rpc.Result(id, new JsonObject { ["resourceTemplates"] = new JsonArray() });
                return;

            case "resources/read":
                EnqueueResource(id, message["params"] as JsonObject);
                return;

            case "notifications/cancelled":
                Cancel(message["params"] as JsonObject);
                return;

            default:
                if (id is not null) _rpc.Error(id, JsonRpc.MethodNotFound, $"No method '{method}'.");
                return;
        }
    }

    private JsonObject Initialize(JsonObject? parameters)
    {
        // Elicitation is how a kit's scripts get permission to run from a SERVER: the question goes to
        // the client, which shows it to its user, and only the user's answer comes back — the agent
        // driving the tools never answers it (cli.md §23.3). Installed only when the client says it
        // can ask; any other client gets the refusal it always got.
        GeneratedCells.Serving = true;
        GeneratedCells.Asker = parameters?["capabilities"]?["elicitation"] is JsonObject ? AskKitTrust : null;

        string? asked = parameters?["protocolVersion"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.String
            ? parameters["protocolVersion"]!.GetValue<string>()
            : null;

        return new JsonObject
        {
            ["protocolVersion"] = asked is not null && KnownProtocolVersions.Contains(asked)
                ? asked
                : KnownProtocolVersions[0],
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                // The reference surface, on its cheaper channel: a resource costs a URI and a title
                // until it is read, where a tool description is a standing per-session cost
                // (R-aut-9, R-aut6-4). The `reference` TOOL offers the same bytes for the clients
                // that do not surface resources to the model at all.
                ["resources"] = new JsonObject { ["listChanged"] = false, ["subscribe"] = false },
                // What another circuitRF asks of this one before it sends a run, where the version alone would not say.
                ["experimental"] = new JsonObject { ["circuitrf"] = new JsonObject { [CircuitRF.Design.Remote.HostApp.ThermalMesh] = true } },
            },
            ["serverInfo"]   = new JsonObject { ["name"] = "circuitrf", ["version"] = Version() },
            // Terse, English, invariant (R-aut5-7). It says the three things a client cannot learn
            // from a tool schema — and then, since AUT-10 R-aut10-5, SHOWS them once. Most of what
            // the exercise behind this series learned by trial and error is in that sequence, and a
            // worked example is the one form of documentation a client does not have to go and ask
            // for. It costs ~1 kB per session against tools/list's 20 kB.
            ["instructions"] =
                "circuitRF is driven by writing its documents and then running, checking or " +
                "explaining them; the file formats are the interface and there are no per-primitive " +
                "edit tools. What may be written is in the reference resources, and in the " +
                "'reference' tool for the same bytes. NO TOOL HERE WRITES A FILE OF YOUR TEXT — you " +
                "supply your own file writing; what these tools write is what they produce " +
                "(a created document, a result, a netlist, a picture). Every path resolves under " +
                "this server's root, and a path outside it is refused. Nothing here deletes or " +
                "overwrites an existing workspace; 'create' does make missing parent directories.\n" +
                "\n" +
                "'find' says what is already here. 'netlist' extracts the .cnl a schematic runs as, " +
                "which is also the reference to check your own authoring against; with toSchematic it " +
                "runs the other way and draws a .cnl, SPICE or VACASK netlist as a readable .csch.\n" +
                // The shipped examples are worked answers; an agent cannot find them by browsing, because
                // they live beside the executable, outside the root.
                "Worked designs ship with circuitRF: 'reference examples' lists each with what it shows; " +
                "'reference examples <name>' gives one's README, files, " +
                "cells and analyses; 'create what=example path=<dir> name=<name>' copies it under the root " +
                "to read, run and change. Start from the nearest one.\n" +
                "Transmission lines: 'line' sizes one from an impedance or analyzes its dimensions with a field solver, and draws its cross-section, " +
                "E and H fields and curves as pictures for a report (attachImage returns them).\n" +
                // The Package component's types are values of one parameter, which no catalogue entry lists.
                "Device packages (QFN, DFN, SOIC, power flanges, ceramic): 'reference packages' lists every Package= type with its " +
                "body, leads and pad and how to place one; 'reference packages <name>' gives its pins and lead estimates.\n" +
                "\n" +
                // The 3D EM half: nothing above it so much as names a .cem, so an agent learned that
                // circuitRF solves cavity resonances only by noticing one enum value in a 54 kB topic.
                "3D EM: 'run analysis=em' takes a .cem or a .c3d (name an embedded setup with setup). " +
                "The setup's Problem3D picks the problem: Driven (S-parameters), Electrostatic or " +
                "Magnetostatic (a C or L matrix), Eigenmode (cavity and package resonances: f, Q, " +
                "unloaded Q and where each mode's energy sits; set Eigenmode.Count and TargetGHz) or " +
                "Thermal. A .c3d's PlaneWaves records [{Name, Enabled, Direction, EField}] are incident plane waves; the one Enabled wave makes every Driven setup of the view a scattering run instead " +
                "(EMerge or openEMS; Palace has no plane-wave source; no ports, every air box face absorbing): its result is the radar cross-section, the rcs " +
                "group's Bistatic and Monostatic in m² and dBsm. " +
                "The formats are 'reference em-setup' and '3d-view'. Eigenmode runs on Palace or " +
                "EMerge (EMerge searches either side of TargetGHz: put it at the band's centre), static " +
                "problems on Palace only; 'solver' says what is installed here and what each build can do. device=gpu runs Palace on the GPUs of a GPU build " +
                "('solver capability=gpu' says whether this one can), and EMerge on its GPU sparse solver ('solver' says whether " +
                "GPU solving is enabled); device=auto, the default, solves EMerge on the CPU, its fastest.\n" +
                // EMB-5 R-emb5-1/2: the cost before committing, and a long run that does not hold the session.
                // brief-sdl-6/7/8: a schematic simulated by EM of its own layout, at its variables' values.
                "EM cells: an analysis line with model=em runs a schematic by EM of the layout Update Layout from Schematic made " +
                "from it, re-planned at the variables' values in memory and cached by geometry (run em=on|off emMaxSolves=N; " +
                "explain analysis=\"\" lists every evaluation, cached or to solve). Its EM view is a .cem or a driven setup of the " +
                "cell's 3D view, named emSetup=<cem> or emSetup=<view>#<setup>; 'create what=view3d fromLayout' makes that view " +
                "with the layout live, its ports and one VAR linked to each schematic VAR, and explain tunables=true lists the " +
                "view's VARs the schematic does not drive. 'reference analyses' holds the model and emSetup keys, " +
                "'reference optimizers' the optimize line's em=correct|direct.\n" +
                "Before an EM run, run analysis=em dryRun=true: its unknowns, memory and time, and every refusal, " +
                "with nothing solved. Run ONE EM solve at a time on a machine: each uses every core and most of the memory, and this " +
                "server queues only its own runs, not another session's, the application's or a second server's. dryRun and every EM " +
                "run warn when solves are already running here, and a solve started beside them is stopped before together they " +
                "pass the machine's memory; do not start a build or a test suite beside one either. " +
                "A planar .cem solves metal as flat sheets unless it has AutoThickMetal or names levels in ThickMetalLayers: write " +
                "\"AutoThickMetal\": true for a spiral, a capacitor, close coupled lines or stacked metal before reading loss, Q or coupling " +
                "(2 to 3 times the unknowns; 'reference em-setup' says when, and check and dryRun suggest it).\n" +
                "A run can go to another computer instead: run analysis=em (or a circuit run, optimize, yield) host=<host>; remote action=status|runs|collect follows " +
                "it there. To set one up, read 'reference remote-host', call remote action=check, fix what it lists and call it " +
                "again; ask the person before anything that needs administrator rights or touches the SSH server, keys or accounts.\n" +
                "A long run or check takes async=true and returns a job id at once; " +
                "job action=status|cancel|result id=<id> follows it. Reading tools (find, check, explain, read, " +
                "reference, render, plot, solver) are answered while a run is going.\n" +
                "\n" +
                "End to end. Nothing here writes a document — use your own file tools for step 3.\n" +
                "  1. create   what=workspace path=<root> name=demo      -> <root>/demo/.cws\n" +
                "  2. reference topic=analyses type=sparam               -> every legal key, with defaults\n" +
                "  3. write <root>/demo/pad.cnl:\n" +
                "       Port:P1 in  0 Num=1 Z=50 Ohm\n" +
                "       Port:P2 out 0 Num=2 Z=50 Ohm\n" +
                "       R:R1 in  mid R=96 Ohm\n" +
                "       R:R2 mid 0   R=71.2 Ohm\n" +
                "       R:R3 mid out R=96 Ohm\n" +
                "       analysis SP1 type=sparam start=1 stop=6 npts=51 Unit=GHz\n" +
                "  4. check    path=<root>/demo/pad.cnl                  -> 0 errors, 0 warnings\n" +
                "  5. run      analysis=sparam path=<root>/demo/pad.cnl output=<root>/demo/pad.s2p\n" +
                "  6. read     path=<root>/demo/pad.s2p                  -> the cubes; narrow with only/at/range\n" +
                // brief-tuneopt-11 R-to11-6: the optimizer, beside the run it extends. Five steps, one
                // complex example, and the topics that hold the rest.
                "Optimize: 1. explain path=<f> tunables=true -> the keys a design offers. 2. write tune lines " +
                "(tune R1.R min=10 Ohm max=200 Ohm opt=1; a complex value by its parts: tune mag(ZL) min=20 Ohm " +
                "max=80 Ohm opt=1), goal lines (goal Match = dB(SP1.S(1,1)) analysis=SP1 le -20) and one optimize " +
                "line (optimize algorithm=auto seed=1); 'reference goals', 'tuning' and 'optimizers' hold the grammar. " +
                "3. check. 4. run analysis=optimize path=<f> -> result.optimize: the best values as text to write " +
                "back, each goal's margin; exit 3 = a goal unmet. 5. read the output= .npy for the best point's " +
                "results and the opt history.\n" +
                // brief-yield-5 R-ya5-7: Monte Carlo and yield, beside the optimizer it follows.
                "Yield: 1. explain path=<f> tunables=true -> the keys. 2. write tolerances on tune lines (tune R1.R " +
                "dist=gauss sd=2%) and a yield spec (goal Vout = DC1.V(\"out\") analysis=DC1 in 0.49 0.51 use=yield), " +
                "optionally a statistics line (statistics trials=500 target=95%); 'reference statistics' holds the " +
                "grammar. 3. check. 4. explain path=<f> analysis=\"\" -> the interval width the trial count buys and " +
                "the trial cost. 5. run analysis=yield path=<f> trials=500 -> result.yield: the yield, its interval, " +
                "each goal's worst trial; exit 3 = below target. 6. read the written <design>.yield.npy (yield group " +
                "first). 7. run analysis=yield path=<f> trial=<worst> -> what that trial drew. analysis=montecarlo " +
                "is the spread alone. 8. to centre it: opt=1 with a range on the toleranced lines, then run " +
                "analysis=center and read the verified yield. 9. which factors matter: a doe line (doe design=pb, then " +
                "doe design=ccf on the active few) and run analysis=doe -> result.doe, the effects with their alias sets; " +
                "optimum=true confirms the fitted model's best point by simulation. Before any of it, run " +
                "analysis=sensitivity path=<f> -> result.sensitivity: per goal, the values that move it most at the " +
                "nominal (2k+1 simulations), each at its tolerance or 1 %, nonlinear ones flagged.\n" +
                // The circuit envelope: a modulated signal through the circuit, beside the analyses it extends.
                "Modulated signals (ACLR/ACPR, AM-AM/AM-PM, two-carrier IMD): drive the circuit with a MOD_Source " +
                "(MOD_Source:S1 in 0 Fc=2 GHz Pavg=10 dBm Carrier[1]=\"NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=0;P=0;Seed=1\"; " +
                "'reference components' lists its keys), add analysis ENV1 type=env Stop=200e-6 ('reference analyses " +
                "type=env'), and run analysis=env. A minute or more, not seconds. An IProbe in series with a load records the power " +
                "delivered through it; run with output=<f.npy>, then plot path=<f.npy> freqUnit=MHz trace=cube=PSD[\"Iout\",:],y=real " +
                "for its power spectrum in dBm/Hz. 'reference simulations' lists every cube an envelope run records.\n" +
                // The far field: without a pointer an agent never learns the analysis exists, or that a pattern needs radial=db.
                "Far field: a 3D em setup with RadiationPattern true writes farfield.U and the antenna metrics. To put a matching network " +
                "around it with no new EM run, set ComponentPorts, place its .cemr as an EM Field Data block, add analysis F1 type=fields " +
                "block=EM1 freq=868 freqUnit=MHz drive=1 and run analysis=fields output=<f.npy>. Plot a pattern with plot type=polar " +
                "radial=db dbUnit=dBi trace=cube=F1.farfield.U,cut=0,y=db10. 'reference cosimulation' has the workflow.\n" +
                // brief-artsch-7 R-as7-7: a board's artwork as a circuit, in the order an agent uses it.
                "Artwork to circuit: 1. recognize path=<.clay> -> the report and the parts table; writes nothing. " +
                "2. recognize partsOut=<p.csv>, edit Kind/Value there, pass it back as parts=<p.csv>. 3. recognize " +
                "into=new:<name> (or output=<x.cnl>) -> the schematic. 4. run analysis=sparam on it.\n" +
                "Picture to circuit: 1. recognize path=<.png> (a layout picture also scale=<len>/px, dpi or " +
                "scalePoints; scale=auto accepts its parts evidence) -> the report, the parts table, result.recognize " +
                "(image, scale, layers; for a schematic picture symbols, words, crossings) and the overlay as an image: " +
                "look at it. 2. correct: partsOut/parts as above, layerMap to pin a layout picture's colours, " +
                "connect/disconnect=x,y to flip a schematic crossing, imageKind if the kind is wrong — or write the .cnl " +
                "yourself. 3. recognize into=new:<name> (or output=<x.cnl>). 4. run analysis=sparam. convert path=<.png> " +
                "output=<dir|x.gds> traces a layout picture without recognising it.\n" +
                // brief-modelcomposer-13 R-mc13-6: a FET model from measured data, in the order the window's step rail runs.
                "Model Composer: 1. model noun=new path=<f.cmc> kind=active network=gan-two-shell fingers=<N0> " +
                "unitWidth=\"125 um\". 2. model noun=import path=<f.cmc> source=<folder> as=SParams pattern=Vgs{vgs}_Vds{vds} " +
                "condition=[ReferencePlane=device, AmbientC=25] (a CSV: as=DcIv map=[Vg=vgs:V, Id=id:mA]). 3. model " +
                "noun=deembed -> one line of intrinsic data per set. 4. model noun=fit step=all seed=1 (edit the .cmc's " +
                "Steps.<Step>.Settings first to change a step; 'reference cmc'). 5. model noun=check-charge -> exit 3 above " +
                "threshold. 6. model noun=export output=<f.cmodel>. 7. model noun=validate -> exit 3 when a tolerance is " +
                "missed. Place it as ComposedFET:X1 g d s File=<f.cmodel> in a .cnl and run analysis=hb.\n" +
                // brief-mc-cg-common-gate-data: a switch transistor's data is measured common gate.
                "A composed FET measured COMMON GATE (a switch transistor: port 1 the source, port 2 the drain, the gate " +
                "common): the steps above, with three differences. 1. network=switch-gate-bias, the classic shell plus Rgb, " +
                "the switch's gate-bias resistor in the gate lead (set it to the cell's value, bounds 1 kOhm-1 MOhm); without " +
                "it the fit puts the resistor into the intrinsic capacitances. 2. Import each set measured that way with " +
                "condition=[Configuration=common-gate, ReferencePlane=device, AmbientC=25]; the condition is per set, so " +
                "common-source DC and common-gate S mix in one .cmc. Biases are read against the gate: an MDIF's VAR VSG/VDG/" +
                "VDS (any two; a third disagreeing by over 1 mV is refused) and DC columns vsg vdg isg idg; a Touchstone " +
                "pattern names two of {vsg} {vdg} {vds} (Vsg{vsg}_Vdg{vdg}). They map to the model's Vgs = -Vsg, Vds = Vdg - " +
                "Vsg, Id the drain current, Ig = -(Is + Id), every current INTO its terminal; an Is + Id under 1 % of the " +
                "currents it is formed from is the two instruments' calibration, not a gate current, so it is left unstated " +
                "and re-referenced as 0 A (the gate resistor would turn it into volts of gate drop). Keep S as measured, ports " +
                "(source, drain): never convert the file yourself. A VSG in a set without the condition is refused, naming " +
                "it. 3. deembed takes the pads off as measured, then converts the set to common source exactly (indefinite " +
                "admittance matrix) for the network fit and the extraction; it notes how far the gate admittance cancels. " +
                "Below 1e-2 the extracted gate-side capacitances are the measurement's noise (Cgs about -Cgd, or values " +
                "falling as 1/f): an ANN or Table charge fits that noise. With Qg and Qd both Method Equation, the charge " +
                "step instead fits them to each common-gate set's S AS MEASURED, the model embedded in the network and " +
                "converted into common gate, and reports the RMS |dS|; it reads the fitted currents, so fit them first. " +
                "validate compares each set in its own configuration (the bench's gate is ground), and its S line says " +
                "(common-gate). A switch runs at Vds near 0 in both polarities: give the data on and off states there. " +
                "Common drain is refused. The model places as any other: ComposedFET:X1 g d s File=<f.cmodel>.\n" +
                // Traps a switch's data sets, every S point at Vds 0, found fitting real switches.
                "A switch's S data is all at Vds 0, which changes three defaults. Network: method=ColdFet (MultiBias needs " +
                "S at an active bias point), keeping Fit.PinchOffCds at its default true: a switch's off state is mostly drain-source " +
                "capacitance, and with it false the pinch-off core has none, so the fit puts it all in Cpd outside Ld + Ls, " +
                "where on the larger sizes it resonates in band; lock Lg and Rg, which nothing sees behind the bias resistor; for a symmetric " +
                "cell tie Rd to Rs and Ld to Ls (\"Tie\": {\"To\": \"Rs\", \"Factor\": 1}); Rgb may be left free within " +
                "its tolerance. Charge: Qg and Qd Method Equation, Template Depletion: a trained charge on one Vds line " +
                "knows nothing in Vds, and check-charge then finds no grid site. Current: IdFloor about 0.03, so the off " +
                "state's small currents carry weight; at the default 0.1 the fitted Id can take a negative gds at Vds 0 just " +
                "below pinch-off, an active model that validate shows as |S11| above 1. Judge the off state by |dS| and " +
                "S21 in dB: with |S11| near 1 a small |dS| reads as a VSWR in the hundreds. " +
                // Found on the larger switch sizes, where the fit ran to its bounds.
                "With the gate floating at RF, S sees Cgs and Cgd only in series and cannot split them: for a symmetric " +
                "cell write Qg and Qd as Expressions whose two junctions share one capacitance name (a name both charges " +
                "use is one value), with Min/Max per mm of gate, else one of them runs to its bound. One size alone leaves " +
                "Cpd, Ld = Ls and Rd = Rs free to trade: fit every size in one .cmc (the family recipe below). Repeating the " +
                "network fit from its own result can come out worse: keep the best pass. A DC sweep in 0.5 V steps can step " +
                "past a switch's whole linear region, so the fitted slope at Vds 0 is a guess (a wrong one shows as a constant " +
                "resistance offset in every on-state S point): set Steps.Current.Settings.SConductance true and Id is fitted " +
                "to each on-state S point's conductance at Vds 0, at its lowest frequency, as its slope there.\n" +
                // brief MC-FAM: one scalable FET fitted to every size at once.
                "A transistor FAMILY (several measured sizes) is one .cmc: 1. model noun=new ... fingers=<N0> unitWidth=\"50 um\" " +
                "-> the base size, the one the model is written at. 2. import each size's set with condition=[Fingers=<N>, " +
                "UnitWidth=<W>um, ...] (none at the base), or one set whose pattern reads {n} and {w:um} per file. 3. deembed " +
                "and fit as for one size: every step sees each point at its own size, the network scaled by each value's rule " +
                "and the intrinsic data divided by N*W/(N0*W0), so one base core and one network fit every size. The network " +
                "fit chooses each value's rule (Fit.Rules Stated, or Fit.StatedRules [names], keeps them as written), starts " +
                "from the base size's fit, the sizes' geometric mean and the best single-size network carried by its rules, " +
                "and never ends worse than that carried network; its report gives each rule, the next rule's cost and whether " +
                "the sizes can tell them apart. 4. With three sizes or more the middle one by periphery is held out and trains " +
                "nothing (\"Family\": {\"HeldOut\": \"4x75um\"} names another, \"none\" trains on all). 5. validate -> one block " +
                "per size and a summary row each, the held-out size marked; report adds the Sizes table. 6. export -> one " +
                ".cmodel at the base with every rule; ComposedFET N= and W= place any size.\n" +
                // A model sampled from another simulator's design kit: the data is produced there, then checked here before
                // anything is written.
                "Model from another simulator's data: 1. reference topic=model-data -> the runs to make there (DC I-V, " +
                "small-signal Y at each bias, self-heating off), the plane, and the array file to write (.mat or .npz, " +
                "with shapes). 2. model noun=import path=<f.cmc> source=<file> as=SimulatedTables dryRun=true -> what " +
                "the file holds, the map taken from its array names, how each array is read, every warning; nothing " +
                "written, and the .cmc need not exist. Fix the export until it is clean. 3. model noun=new, then the same " +
                "import without dryRun and with condition=[ReferencePlane=intrinsic]; continue at step 3 above.\n" +
                // The same file written with no .cmc: equations, a table or a network trained elsewhere.
                "A FET model of your own (equations, a table, an ANN): reference topic=cmodel gives the format and complete " +
                "Python and MATLAB scripts; write and run your script with your own tools, then check path=<f.cmodel>, " +
                "then place it as above.\n" +
                // A process kit's devices drawn with the process's own cells rather than the generic FET generator.
                "A process kit's device drawn with the kit's own cells: write a Python generator in the kit folder, declare it " +
                "with the kit's pcell-generators.json, and name it in the device's Layout in the kit's .ctech; a workspace " +
                "referencing the kit finds it, and its scripts run once the user allows them (this server asks). The kit's " +
                "own drawing routines come first: where the kit carries a routine that draws a cell (its parameterised-cell " +
                "code, or a stored layout per size) and its licence allows it, the generator runs that routine or reads that " +
                "layout rather than drawing a new cell. Code in another language than Python is ported (translated " +
                "routine by routine, keeping its structure, arithmetic and grid snapping, or interpreted by the generator) " +
                "and compared with the kit's stored layouts at the smallest, a middle and the largest size; rebuild only a helper that cannot run (encrypted, or calling its own " +
                "tool's library) from the readable code that calls it, checked against the kit's stored layouts, never " +
                "decrypted; write a new routine only for a cell the kit does not draw, and use the FET generator only when " +
                "the kit has no transistor cell. Pins 1..n " +
                "in the part's terminal order. Check each size with check on a layout holding it and with lvs after Update " +
                "Layout. A built-in passive (MIMCAP, TFR, VIAGND, ...) is named instead in the .ctech's PartLayouts, part id " +
                "to generator; the generator takes the part's own parameters and returns its pins (1, 2; A for a ground via). " +
                "'reference process-kits' (#kit-cells) has the steps. A ported routine keeps its drawing operations: circles, " +
                "donuts and arcs become polygons at the side count the routine asks for (the facets set the spacing the rules " +
                "measure), layer booleans and sizing go to the generator API's clip and offset (computed by circuitRF), a shape " +
                "with a hole is one Polygon with holes, and the routine's parameter limits are each Parameter's minimum/maximum, " +
                "with the generator refusing a value outside them. Take each range from the foundry's own definition of the cell " +
                "(the layout cell's parameter checks, else the range checks of the kit's simulator-side definition of the same " +
                "component), never from what passes DRC. 'reference pdk-authoring' is the generator API.\n" +
                // A process kit's own passives as kit parts with the kit's parameters, not only its transistors and diodes.
                "A process kit's own passives (spirals, mesa and thin-film resistors, MIM and other capacitors, pads, back " +
                "vias): make a kit part for EVERY passive cell the kit has, each taking that cell's own parameters and drawn by " +
                "a generator that runs the kit's own drawing routine for it — a model part in the kit's library (part.cpart " +
                "Kind Passive, a .ccell whose parameters have the cell's names, and a .cnl define block whose components are " +
                "the lumped estimate with the process's values written out) and a .ctech Devices entry Kind=Passive naming the " +
                "generator in Layout. Write those files: export part turns a SPIRAL, MIMCAP or TFR into fixed S-parameters, " +
                "and the part's parameters would then change nothing. A ground via's part is drawn by the generator " +
                "PartLayouts maps VIAGND to, so lvs reads it as a ground via. Give each part ESTIMATES whenever its value has " +
                "a closed form: part.cpart Estimates [{Name: R|L|C, Expression over the part's own parameters in base SI " +
                "(W, L in metres), Unit: Ohm|H|F, Description}] — sheet resistance x L/W, capacitance density x W x L, a " +
                "spiral's closed-form inductance — the same values its .cnl block uses. Component Parameters shows each as " +
                "'~ value' at the instance's values, so a designer sizes the part without a simulation; an ordinary library " +
                "cell states them in its .ccell, and export part carries them into the part. 'reference process-kits' " +
                "(#kit-passives).\n" +
                // A process kit's own compiled nonlinear model, run by a device worker, beside the fitted device.
                "A kit's own compiled transistor model (native, beside the fitted part): a model part in a second category " +
                "folder of the kit (e.g. Native/, its own Library submenu) — part.cpart and .ccell with the fitted part's " +
                "pins and periphery parameters (N, W), a .cnl define block placing the compiled core as ExtDevice " +
                "Provider=<short name> Type=<model> inside the linear network around it (NOF=N UGW=W passed through, every " +
                "network value an expression in N and W so Component Parameters scales it), device-provider.json (command " +
                "centry_worker, arguments [models/<library>, models/<map>.json]) and models/ holding both. The map file names " +
                "the entry point, each model's parameter defaults, which arguments take the device temperature, and in " +
                "'arguments' every parameter-function argument whose name differs from the parameter feeding it; a missing " +
                "one refuses the part, naming it. Grade with model noun=validate path=<fet.cmc> model=<the part folder>; if " +
                "the measurement had a resistor the part does not (a gate-bias resistor), grade a copy whose .cnl adds it. " +
                "Only a library the user is licensed to run, and only while Settings allows external device workers. " +
                "The library is usually only the nonlinear core; the network around it (pads, feeds, parasitics, often the " +
                "N and W scaling) and which core node is the intrinsic gate, drain and source come from, in order: the kit's " +
                "readable netlist that places the device and the formulas behind its symbol, the handbook's equivalent " +
                "circuit, else the device's fitted network (say so in the part's Description). Never decrypt, never answer " +
                "a licence check the library makes (stop and ask the user), and read compiled wiring code only with the " +
                "licensee's explicit agreement. Before grading, check: the current scales with N*W; the temperature unit " +
                "(DC at the measured temperature; move the argument between temperature and celsius); NaN or a division " +
                "by zero means a process-corner argument fell back to 0 (its nominal value goes in the map's defaults). " +
                "A device whose element uses a model built into the foundry's simulator cannot be native: keep the fitted " +
                "part. 'reference process-kits' (#native-network, #native-check), " +
                "'reference model-library-format' (#worker, #worker-map).\n" +
                "On an instance line the NETS come first and every 'Key=value' after them; how many " +
                "nets each type takes is the 'nets' field of reference components, which is not the " +
                "same number as its symbol's pin count; 'reference component-index' lists every type " +
                "in a line each, and 'components <TYPE>' is one. 'reference technologies' and " +
                "'shipped-materials' are what create's tech= and a .ctech's material libraries can " +
                "name. render draws a .csch, .csym, .clay or .cdd " +
                "— never a .cnl; 'plot' draws a result file. An unknown analysis key or type= token " +
                "is refused, not ignored.",
        };
    }

    // ── the kit-trust question ───────────────────────────────────────────────

    /// <summary>
    /// Asks the client's USER whether the kit whose generator manifest is in <paramref name="kitDir"/>
    /// may run its scripts for this session. True only for an explicit yes; false for an explicit no or
    /// a decline; null for a dismissal, a cancelled call or a client that has gone.
    ///
    /// <para><b>The answer must be ticked, not merely submitted.</b> The form's one field defaults to
    /// false and is required, so a client that accepts forms without showing them — or a user who
    /// presses the first button — has not granted anything.</para>
    /// </summary>
    private bool? AskKitTrust(string kitDir, CancellationToken ct)
    {
        var response = _rpc.Request("elicitation/create", new JsonObject
        {
            ["message"] =
                $"A layout this request reads needs artwork drawn by the kit at '{kitDir}', and that " +
                "artwork is not on disk. Drawing it runs the kit's own Python scripts on this computer. " +
                "circuitRF has no record of that kit being allowed to run here. Allow it for this session? " +
                "Nothing is saved: circuitRF asks again in a later session, and its own Settings are unchanged.",
            ["requestedSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["allow"] = new JsonObject
                    {
                        ["type"]        = "boolean",
                        ["title"]       = "Run this kit's scripts",
                        ["description"] = $"Allow the kit at '{kitDir}' to run its generator scripts for this session.",
                        ["default"]     = false,
                    },
                },
                ["required"] = new JsonArray("allow"),
            },
        }, ct);

        if (response?["result"] is not JsonObject result) return null;
        string? action = result["action"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.String
            ? result["action"]!.GetValue<string>()
            : null;

        bool allowed = action == "accept"
            && result["content"]?["allow"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.True;
        Console.Error.WriteLine($"[circuitRF] serve: kit '{kitDir}' {(allowed ? "allowed" : action == "cancel" ? "not answered" : "not allowed")} by the user");

        return action switch
        {
            "accept"  => allowed,
            "decline" => false,
            _         => null,
        };
    }

    // ── tool calls ───────────────────────────────────────────────────────────

    private void Enqueue(JsonNode? id, JsonObject? parameters)
    {
        string? tool = parameters?["name"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.String
            ? parameters["name"]!.GetValue<string>()
            : null;

        if (tool is null)
        {
            _rpc.Error(id, JsonRpc.InvalidParams, "tools/call needs a tool name.");
            return;
        }

        var    arguments     = parameters?["arguments"] as JsonObject;
        var    progressToken = parameters?["_meta"]?["progressToken"];

        // EMB-5 R-emb5-1 — a job is asked about on the reader thread: it runs no verb, and an agent polling a
        // twenty-minute run must not wait behind it to learn how far it has got.
        if (tool == ServeJobs.ToolName)
        {
            _rpc.Result(id, _jobs.Invoke(arguments, out var jobRefusal)
                            ?? ToolResult(RefusalDocument(ServeJobs.ToolName, jobRefusal!), 1, false, arguments));
            return;
        }

        var lane = ServeJobs.ReadOnlyTools.Contains(tool) ? _pool : _work;

        if (ServeJobs.JobTools.Contains(tool) && ToolCatalog.AsyncAsked(arguments))
        {
            var job = _jobs.Create(tool, arguments?["analysis"] is JsonValue a && a.GetValueKind() == JsonValueKind.String
                                             ? a.GetValue<string>() : null);
            lane.Add(() =>
            {
                _jobs.Started(job);
                int exit = 1;
                JsonObject result;
                try { result = BuildResult(tool, arguments, job.Observe, job.Cts.Token, out exit, e => { lock (job) job.Estimate = e; }, h => job.Hold = h); }
                catch (Exception ex) { result = ToolResult(RefusalDocument(tool, CliDiagnostics.ServeToolFailed(tool, ex.Message)), 1, false, arguments); }
                _jobs.Finished(job, result, exit);
            });
            _rpc.Result(id, ServeJobs.Accepted(job));
            return;
        }

        string key           = KeyOf(id);
        var    cts           = new CancellationTokenSource();
        _inFlight[key] = cts;

        lane.Add(() =>
        {
            try     { Invoke(id, tool, arguments, progressToken, cts.Token); }
            finally { _inFlight.TryRemove(key, out _); _jobs.Waited(id, null); cts.Dispose(); }
        });
    }

    /// <summary>
    /// <c>resources/read</c>. Queued onto the read-only pool, as the <c>reference</c> tool is: it reaches the same
    /// verb, and writes nothing.
    ///
    /// <para><b>It returns the bytes the tool returns</b> (R-aut-13, gate 2): both translate to
    /// <c>reference &lt;topic&gt; --json</c> and hand back what came out, so a resource and a tool
    /// call for one topic cannot disagree — they are one code path with two envelopes.</para>
    /// </summary>
    private void EnqueueResource(JsonNode? id, JsonObject? parameters)
    {
        string? uri = parameters?["uri"]?.GetValue<JsonElement>().ValueKind == JsonValueKind.String
            ? parameters["uri"]!.GetValue<string>()
            : null;

        if (uri is null)
        {
            _rpc.Error(id, JsonRpc.InvalidParams, "resources/read needs a uri.");
            return;
        }

        if (ReferenceResources.TopicOf(uri) is not { } topic)
        {
            // Not an error frame: an unknown resource is answered the way an unknown topic is
            // answered on the command line — a document naming the ones that exist (R-aut-7).
            _pool.Add(() => _rpc.Result(id, ResourceEnvelope(
                uri, RefusalDocument("reference", CliDiagnostics.ReferenceUnknownResource(
                    uri, string.Join(", ", ReferenceResources.Uris()))))));
            return;
        }

        string key = KeyOf(id);
        var    cts = new CancellationTokenSource();
        _inFlight[key] = cts;

        _pool.Add(() =>
        {
            try
            {
                // `--json` here for the reason ToArgv appends it there: a document is what a read
                // returns, always (R-aut5-5), and it is what makes these bytes the tool's bytes.
                _rpc.Result(id, ResourceEnvelope(uri, RunVerb(["reference", topic, "--json"], null,
                                                             cts.Token, out _, "reference")));
            }
            finally { _inFlight.TryRemove(key, out _); cts.Dispose(); }
        });
    }

    /// <summary>The protocol's own envelope for a resource, around the document unchanged.</summary>
    private static JsonObject ResourceEnvelope(string uri, string document) => new()
    {
        ["contents"] = new JsonArray(new JsonObject
        {
            ["uri"]      = uri,
            ["mimeType"] = "application/json",
            ["text"]     = document,
        }),
    };

    private void Invoke(JsonNode? id, string tool, JsonObject? arguments, JsonNode? progressToken,
                        CancellationToken ct)
    {
        Action<RunProgress>? observer = progressToken is null ? null : p => Report(progressToken, p);
        Action<string>? estimate = progressToken is null ? null
            : line => Report(progressToken, new RunProgress("estimate: " + line, 0, 0));
        _rpc.Result(id, BuildResult(tool, arguments, observer, ct, out _, estimate, h => _jobs.Waited(id, h)));
    }

    /// <summary>
    /// One tool call, run to its result — what <see cref="Invoke"/> sends and what a job stores (EMB-5 R-emb5-1), so the
    /// two cannot differ: a job's <c>result</c> IS the synchronous call's.
    /// </summary>
    /// <param name="estimate">Where an <c>em</c> run's estimate goes before it starts (R-emb5-2), stated once as the first
    /// progress observation. Null when nobody is listening, and the dry run is then not made.</param>
    private JsonObject BuildResult(string tool, JsonObject? arguments, Action<RunProgress>? observer, CancellationToken ct,
                                   out int refusedCode, Action<string>? estimate, Action<RunHold>? hold = null)
    {
        string document;
        bool   overlay = false;
        string? scratchOverlay = null;

        if (tool == HistoryBatch.ToolName)
        {
            // Not a command line, and deliberately not pretended to be one (R-aut-1: the adapter
            // makes no decisions). The batch is session state this process holds; there is no argv
            // that could carry it.
            document = _batch.Invoke(arguments, out refusedCode);
        }
        else
        {
            var argv = ToolCatalog.ToArgv(tool, arguments, _root, out var refusal);

            // brief-img-11 R-im11-5. A picture's reading comes back as a picture an agent can SEE: the verb writes
            // its overlay (to overlayPath, or here to a scratch file the result carries and nothing keeps) and the
            // file is attached below, exactly as a render's is. The picture is the verb's; the adapter only asks.
            if (argv is not null && ToolCatalog.OverlayAsked(tool, arguments, argv))
            {
                overlay = true;
                if (!argv.Contains("--overlay"))
                {
                    scratchOverlay = Path.Combine(Path.GetTempPath(), "circuitrf-overlay-" + Guid.NewGuid().ToString("N")[..12] + ".png");
                    argv = [.. argv[..^1], "--overlay", scratchOverlay, argv[^1]];   // before the trailing --json
                }
            }

            // EMB-5 R-emb5-2 — an EM run states what it will cost before it starts, so a client that did not ask for a
            // dry run still sees the estimate. It IS the dry run (em --dry-run on the same argument vector): the same
            // numbers, from the same functions check and explain use, never a second estimate. A form the dry run
            // refuses (an extracted part, a band sweep, a solver override) states none.
            if (argv is not null && estimate is not null && argv[0] == "em" && !argv.Contains("--dry-run")
             && !argv.Contains("--component") && !argv.Contains("--bands") && !argv.Contains("--solver"))
            {
                string dry = RunVerb([.. argv[..^1], "--dry-run", argv[^1]], null, ct, out _, tool);
                if (EstimateOf(dry) is { } line) estimate(line);
            }

            document = argv is null
                ? RefusalDocument(tool, refusal!, out refusedCode)
                : RunVerb(argv, observer, ct, out refusedCode, tool, hold);
        }

        var result = ToolResult(document, refusedCode, overlay, arguments);
        if (scratchOverlay is not null)
            // A plot session of several pictures writes one overlay a picture: <stem>.png, <stem>-2.png … (brief-img-14).
            foreach (string f in Directory.GetFiles(Path.GetDirectoryName(scratchOverlay)!, Path.GetFileNameWithoutExtension(scratchOverlay) + "*.png"))
                try { File.Delete(f); } catch (IOException) { /* best effort */ }
        return result;
    }

    /// <summary>The <c>em.dry-run.estimate</c> line a dry-run document carries, or null.</summary>
    private static string? EstimateOf(string document)
    {
        try
        {
            if (JsonNode.Parse(document)?["diagnostics"] is not JsonArray ds) return null;
            foreach (var d in ds)
                if (d?["id"]?.GetValue<string>() == "em.dry-run.estimate" && d["arguments"]?["estimate"] is JsonValue v)
                    return v.GetValue<string>();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { /* no estimate, then */ }
        return null;
    }

    /// <summary>The protocol's envelope around one document: the text block, any attachment, the error flag and the
    /// structured twin.</summary>
    private static JsonObject ToolResult(string document, int refusedCode, bool overlay, JsonObject? arguments)
    {
        // The document, unchanged (R-aut5-5). The text block is the protocol's own envelope, not a
        // reshaping of the payload: these bytes are the CLI's `--json` bytes.
        var content = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = document,
        });

        if (ToolCatalog.AttachmentAsked(arguments) || overlay) Attach(content, document);

        var result = new JsonObject
        {
            ["content"] = content,
            // The CLI's own 0-or-not split (cli.md §7), forwarded. The document carries the truth —
            // including the deliberate difference between "did not converge" and "could not run".
            ["isError"] = refusedCode != 0,
        };

        // AUT-9 R-aut9-12. The document is a JSON document, and putting it inside a JSON string made
        // every client parse twice and every quote and em-dash arrive escaped. Where the protocol
        // has a place for structured content it goes there as well — the text block STAYS, both
        // because the protocol asks for it as the fallback and because the parity gate's whole
        // premise is that `content[0].text` is the CLI's own bytes, unchanged.
        //
        // Parsed rather than re-serialized, for the same reason: nothing here reshapes the payload,
        // and a document this cannot parse simply does not get a structured twin.
        try
        {
            if (JsonNode.Parse(document) is JsonObject structured)
                result["structuredContent"] = structured;
        }
        catch (JsonException) { /* a document that is not an object; the text block still carries it */ }

        return result;
    }

    // ── the picture, back through the protocol ───────────────────────────────

    /// <summary>
    /// Appends the files the run wrote to the result, as protocol content (R-rnd5-4).
    ///
    /// <para><b>This is the point of the whole render series for an agent.</b> A client that receives
    /// only a path has to be able to READ that path, and many cannot — an agent that cannot SEE the
    /// picture it asked for has gained nothing over <c>--json</c>.</para>
    ///
    /// <para><b>The same bytes the verb wrote, read back. Never a second render.</b> R-aut-1: the
    /// adapter calls the verb and does not re-implement it, and that applies to drawing most of all.
    /// What is attached is the file <c>outputs</c> names, opened and base64'd; nothing here decides a
    /// viewport, a page size or a format, and a PDF is never transcoded to a PNG to make it
    /// attachable — that would be the adapter making a rendering decision, which is the one thing
    /// §11.1 says it never does.</para>
    ///
    /// <para><b>The document itself is untouched, always.</b> Everything this method produces is an
    /// ADDITIONAL content block, so the first block stays byte-identical to what
    /// <c>circuitrf render --json</c> writes and the parity gate keeps meaning what it means. A file
    /// too large to attach is reported here, in a block of its own, rather than as a diagnostic
    /// inside a document the CLI would not have written it into.</para>
    /// </summary>
    private static void Attach(JsonArray content, string document)
    {
        JsonNode? parsed;
        try   { parsed = JsonNode.Parse(document); }
        catch { return; }        // a refusal document with no outputs; nothing to attach

        if (parsed?["outputs"] is not JsonArray outputs) return;

        foreach (var entry in outputs)
        {
            if (entry?["path"]?.GetValue<JsonElement>().ValueKind != JsonValueKind.String) continue;
            string path = entry["path"]!.GetValue<string>();
            if (MimeOf(path) is not { } mime) continue;

            long size;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                size = info.Length;
            }
            catch (Exception ex) { Note(content, CliDiagnostics.ServeImageUnreadable(path, ex.Message)); continue; }

            // Opt-in was not enough on its own: an image is expensive in a way a JSON document is
            // not, and base64 adds a third on top. Over the cap the PATH is the answer, with a
            // sentence saying how large it came to and what would narrow it — never truncated, and
            // never dropped in silence, because a client that asked for a picture and got nothing
            // with no explanation simply asks again.
            if (size > ToolCatalog.AttachmentCapBytes)
            {
                Note(content, CliDiagnostics.ServeImageTooLarge(path, size, ToolCatalog.AttachmentCapBytes));
                continue;
            }

            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex) { Note(content, CliDiagnostics.ServeImageUnreadable(path, ex.Message)); continue; }

            string data = Convert.ToBase64String(bytes);

            // An `image` block for an image MIME type, an embedded `resource` for anything else. A
            // PDF is not an image and saying it is would be a lie a client acts on; the alternative —
            // rasterizing it — is the rendering decision this adapter does not make.
            content.Add(mime.StartsWith("image/", StringComparison.Ordinal)
                ? new JsonObject { ["type"] = "image", ["data"] = data, ["mimeType"] = mime }
                : new JsonObject
                {
                    ["type"] = "resource",
                    ["resource"] = new JsonObject
                    {
                        ["uri"]      = new Uri(path).AbsoluteUri,
                        ["mimeType"] = mime,
                        ["blob"]     = data,
                    },
                });
        }
    }

    /// <summary>
    /// The MIME type of a file this adapter will attach, or null for one it will not.
    ///
    /// <para>Deliberately a SHORT list rather than a general extension map: the three formats
    /// <c>render</c> writes and nothing else. A Touchstone or an <c>.npy</c> from an <c>em</c> run
    /// stays a path — those are read by a program, not looked at, and a client that wants one calls
    /// <c>read</c>.</para>
    /// </summary>
    private static string? MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        _      => null,
    };

    /// <summary>A sentence about the attachment, as its own text block. Its <c>id</c> travels in it,
    /// because the id is the contract and the message is not (cli.md §3.2).</summary>
    private static void Note(JsonArray content, Diagnostic d) => content.Add(new JsonObject
    {
        ["type"] = "text",
        ["text"] = d.Id + ": " + d.Render(),
    });

    /// <summary>
    /// Runs one argument vector and returns the document it wrote.
    ///
    /// <para><b>One runner for both channels.</b> A tool call and a <c>resources/read</c> reach the
    /// same verb through the same process-wide state, so they share this rather than each setting
    /// that state up for itself — which is also what makes the parity gate a property of the code:
    /// the bytes a resource returns came out of the same function a tool call's did (R-aut-13).</para>
    /// </summary>
    private string RunVerb(string[] argv, Action<RunProgress>? observer, CancellationToken ct,
                           out int exitCode, string tool, Action<RunHold>? hold = null)
    {
        // EMB-5 R-emb5-1 — this call's own collectors, empty, for as long as it runs: calls on the pool are in flight
        // together, and one call's diagnostics, outputs or result section must never reach another's document.
        using var isolated = JsonRun.Isolate();

        var document = new StringWriter();
        JsonRun.Sink = document;

        try
        {
            using var _ = RunHost.Install(ct, observer, hold);
            exitCode = Runner(argv);
        }
        catch (OperationCanceledException)
        {
            // 130, which is the code `em` already returns for a run stopped at a work boundary
            // (cli.md §7). The adapter picks no new number.
            exitCode = Refuse(tool, CliDiagnostics.ServeCancelled(tool), 130);
        }
        catch (Exception ex)
        {
            // A server survives a verb that throws and reports it. The alternative is a connection
            // that simply ends, which tells the client nothing at all.
            exitCode = Refuse(tool, CliDiagnostics.ServeToolFailed(tool, ex.Message));
        }
        finally
        {
            JsonRun.Sink = null;
            JsonRun.Reset();
        }

        return document.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// The adapter's own refusal, as a document. Same shape as everyone else's (R-aut-7): the
    /// sentence on stderr, the diagnostic in the document.
    /// </summary>
    private static string RefusalDocument(string tool, Diagnostic d, out int exitCode)
    {
        // Its own state (EMB-5 R-emb5-1): a refusal is written on the reader thread or a pool thread, beside other calls.
        using var isolated = JsonRun.Isolate();
        var document = new StringWriter();
        JsonRun.Sink = document;
        try     { exitCode = Refuse(tool, d); }
        finally { JsonRun.Sink = null; JsonRun.Reset(); }
        return document.ToString().TrimEnd('\n');
    }

    private static string RefusalDocument(string tool, Diagnostic d)
        => RefusalDocument(tool, d, out _);

    /// <summary>Emits a refusal the way a verb would, into whatever sink is installed.</summary>
    private static int Refuse(string tool, Diagnostic d, int exitCode = 1)
    {
        JsonRun.Verb = tool;
        JsonRun.TakeFlags(["--json"]);
        JsonRun.Report(d);
        return JsonRun.Finish(exitCode);
    }

    private void Report(JsonNode progressToken, RunProgress p)
    {
        var parameters = new JsonObject
        {
            ["progressToken"] = progressToken.DeepClone(),
            ["progress"]      = p.Completed,
            ["message"]       = ProgressMessage(p),
        };
        // Total 0 means INDETERMINATE, which RunProgress states explicitly. Sending a zero would
        // read as a finished run rather than an unknown one, so the field is left out instead.
        if (p.Total > 0) parameters["total"] = p.Total;
        // brief-em3d-146: the same as data, for a circuitRF that draws its own progress row from it.
        parameters["circuitrf"] = new JsonObject
        {
            ["stage"] = p.Stage, ["completed"] = p.StageCompleted, ["total"] = p.StageTotal, ["unit"] = p.StageUnit, ["detail"] = p.StageDetail,
        };
        if (p.Data is { } data) parameters["circuitrf"]!["data"] = data;

        _rpc.Notify("notifications/progress", parameters);
    }

    /// <summary>
    /// EMB-5 R-emb5-4 — what a progress notification says: the stage, then the stage's OWN size where it has one
    /// ("testing 1,240 row(s) against the metal — 310 of 1,240"), then its live figure (a solver's memory, Gmsh's node
    /// count, the near-field factor's columns). The run's outer counter travels as <c>progress</c>/<c>total</c>; this is
    /// what tells an agent WHICH part is slow, so it can cancel and change approach rather than wait.
    /// </summary>
    internal static string ProgressMessage(RunProgress p)
    {
        string s = p.Stage;
        if (p.StageTotal > 0)
            s += string.Create(System.Globalization.CultureInfo.InvariantCulture, $" — {p.StageCompleted:N0} of {p.StageTotal:N0}")
               + (p.StageUnit.Length > 0 ? " " + p.StageUnit : "");
        if (p.StageDetail.Length > 0) s += (s.Length > 0 ? "; " : "") + p.StageDetail;
        return s;
    }

    private void Cancel(JsonObject? parameters)
    {
        if (parameters?["requestId"] is not { } requestId) return;
        if (_inFlight.TryGetValue(KeyOf(requestId), out var cts))
            try { cts.Cancel(); } catch { /* already finished */ }
    }

    /// <summary>A JSON-RPC id is a string OR a number, and the two spellings must not collide — the
    /// id <c>1</c> and the id <c>"1"</c> are different requests.</summary>
    private static string KeyOf(JsonNode? id) =>
        id is null ? "" : id.GetValue<JsonElement>().ValueKind + ":" + id.ToJsonString();

    private static void WorkerLoop(BlockingCollection<Action> lane)
    {
        foreach (var item in lane.GetConsumingEnumerable())
        {
            try { item(); }
            catch (Exception ex)
            {
                // Nothing here should throw — Invoke catches — so this is the last resort, and it
                // reports rather than taking the server down with it.
                Console.Error.WriteLine($"serve: {ex.Message}");
            }
        }
    }

    private static string Version()
    {
        var asm = typeof(McpServer).Assembly;
        string? v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? asm.GetName().Version?.ToString();
        if (string.IsNullOrWhiteSpace(v)) return "unknown";
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }
}
