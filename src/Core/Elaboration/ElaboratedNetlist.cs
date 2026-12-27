using CircuitRF.Core.Devices;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Elaboration;

/// <summary>One <c>InitC</c>: the voltage (over ground) a transient run starts <paramref name="Node"/> at.</summary>
public sealed record InitialVoltage(string Path, int Node, double Volts);

/// <summary>
/// The flattened, resolved result of elaborating a TestBench.
/// This is what the engine consumes. Nothing here is symbolic.
/// </summary>
public sealed class ElaboratedNetlist : IDisposable
{
    public List<ElaboratedComponent> Components { get; } = [];
    public NodeMap                   Nodes      { get; private set; } = new();

    /// <summary>
    /// brief-paa-8b R-paa8b-2 — a new netlist holding the same components (the same objects, <paramref name="replace"/> swapping some),
    /// the same nodes, resolved globals and everything the elaboration said, and none of what a run has said since. What a re-weigh
    /// starts from: the components are shared, so the two netlists must not be run at once, and neither may hold a part that releases
    /// something when disposed (the caller's rule).
    /// </summary>
    public ElaboratedNetlist Copy(Func<ElaboratedComponent, ElaboratedComponent?>? replace = null, Func<string, bool>? skipKey = null)
    {
        var copy = new ElaboratedNetlist { Nodes = Nodes.Copy(), AmbientC = AmbientC, BaseDirectory = BaseDirectory, StatisticalCalls = StatisticalCalls,
                                           StatisticalProblems = StatisticalProblems };
        foreach (var c in Components) copy.AddComponent(replace?.Invoke(c) ?? c);
        copy.Limited.AddRange(Limited);
        copy.InitialVoltages.AddRange(InitialVoltages);
        copy.SpiceCalls.AddRange(SpiceCalls);
        copy.HeldPorts.AddRange(HeldPorts);
        foreach (var (k, v) in _resolvedGlobals) copy._resolvedGlobals[k] = v;
        copy._globalsWithExplicitUnit.UnionWith(_globalsWithExplicitUnit);
        var skipped = _keyedWarnings.Where(w => skipKey?.Invoke(w.Key) == true).ToList();
        var dropped = skipped.Select(w => w.Message).ToHashSet(StringComparer.Ordinal);
        copy._warnings.AddRange(_warnings.Where(w => !dropped.Contains(w)));
        copy._notes.AddRange(_notes);
        copy._seenWarningKeys.UnionWith(_seenWarningKeys.Where(k => skipKey?.Invoke(k) != true));
        copy._keyedWarnings.AddRange(_keyedWarnings.Where(w => skipKey?.Invoke(w.Key) != true));
        copy._keyedNotes.AddRange(_keyedNotes);
        return copy;
    }

    /// <summary>Says on <paramref name="to"/> what was said once on this copy of it.</summary>
    internal void Repeat(ElaboratedNetlist to)
    {
        foreach (var (key, message) in _keyedWarnings) to.AddWarningOnce(key, message);
        foreach (var (key, message) in _keyedNotes) to.AddNoteOnce(key, message);
    }

    /// <summary>brief-paa-8b — the resolved globals replaced: what a re-weigh resolved from the tuned values.</summary>
    internal void ReplaceResolvedGlobals(IEnumerable<(string Name, Value Value)> values)
    {
        _resolvedGlobals.Clear();
        foreach (var (name, value) in values) _resolvedGlobals[name] = value;
    }

    /// <summary>
    /// The ambient temperature this netlist was elaborated at, in °C — the design's own
    /// <c>temp</c> global, or <see cref="Devices.Temperature.NominalC"/> when it states none.
    ///
    /// <para>Device models already receive it at construction, so nothing in the numeric layer
    /// needed it until electrothermal devices arrived. Those bring a node whose voltage IS a
    /// temperature, and the ambient is the reference that node is supposed to sit above — which
    /// makes it a property of the circuit rather than of any one device, and therefore something
    /// the engine has to be able to see.</para>
    /// </summary>
    public double AmbientC { get; internal set; } = Devices.Temperature.NominalC;

    /// <summary>What the bench's relative file references were resolved against (<see cref="Elaborator.BaseDirectory"/>): the workspace, when it
    /// has one. Null when none was given.</summary>
    public string? BaseDirectory { get; internal set; }

    /// <summary>
    /// Every distribution call (<c>agauss</c>, <c>gauss</c>, …) the elaboration evaluated, once per stream, with
    /// whether it is a process or a mismatch draw — the "this design has statistics" signal the run report and
    /// <c>explain</c> read (docs/design/yield.md §7). Recorded whether or not the elaboration was a trial.
    /// </summary>
    public IReadOnlyList<Expressions.StatisticalCall> StatisticalCalls { get; internal set; } = [];

    /// <summary>Every draw a trial elaboration could not make, by stream. Non-empty means the trial did not evaluate.</summary>
    public IReadOnlyList<string> StatisticalProblems { get; internal set; } = [];

    /// <summary>
    /// brief-wbond-wire-temperature R-wbt-3e/4e — the memory a SWEEP carries from one point's wBond wire
    /// temperatures to the next: each array's last converged state (a warm start) and the drive it was found at,
    /// which a runaway warning names. Set by the sweep on each point's netlist; null for a run with no sweep,
    /// which then needs none.
    /// </summary>
    public CircuitRF.WBond.Thermal.WireThermalSession? WireThermal { get; set; }

    /// <summary>The cell instances that carry device limits (<see cref="DeviceLimits"/>), in netlist order; empty for a
    /// netlist that states none, which is what keeps its runs' DataSets unchanged.</summary>
    public List<LimitedInstance> Limited { get; } = [];

    /// <summary>The net voltages the design's <c>InitC</c> parts start a transient run at. Read by nothing else.</summary>
    public List<InitialVoltage> InitialVoltages { get; } = [];

    /// <summary>The device ports <see cref="HeldVoltages.AsCurrents"/> restated, by which a result names the current of each.</summary>
    public List<HeldPort> HeldPorts { get; } = [];

    /// <summary>The placed SPICE parts, which ngspice solves from their own files.</summary>
    public List<SpiceCall> SpiceCalls { get; } = [];

    /// <summary>
    /// The starting voltage of every node an <c>InitC</c> states, less the nodes in <paramref name="stated"/>, which the
    /// analysis's own <c>IC</c> gives. Two InitC on one node with different values are an <see cref="InvalidOperationException"/>;
    /// asked here and not at elaboration, so a design only other analyses run is not refused for it.
    /// </summary>
    public IReadOnlyDictionary<int, double> StartingVoltages(IReadOnlySet<int> stated)
    {
        var first = new Dictionary<int, InitialVoltage>();
        foreach (var iv in InitialVoltages)
        {
            if (stated.Contains(iv.Node) || first.TryAdd(iv.Node, iv) || first[iv.Node].Volts == iv.Volts) continue;
            throw new InvalidOperationException(InitialConditionDiagnostics.Disagree(first[iv.Node], iv, Nodes.NameOf(iv.Node)).Render());
        }
        return first.ToDictionary(kv => kv.Key, kv => kv.Value.Volts);
    }

    /// <summary>Indices into Components whose Model is nonlinear (HB partition seed).</summary>
    public IReadOnlyList<int> NonlinearComponents => _nonlinearComponents;
    private readonly List<int> _nonlinearComponents = [];

    /// <summary>Node indices touched by any nonlinear component.</summary>
    public IReadOnlySet<int> NonlinearNodes => _nonlinearNodes;
    private readonly HashSet<int> _nonlinearNodes = [];

    /// <summary>
    /// Fully resolved global variable values (Real or Complex), populated by the Elaborator.
    /// The HB engine uses these to resolve analysis directive expressions
    /// (e.g. Tone=RFfreq → ResolvedGlobals["RFfreq"]) and to re-evaluate sweep-dependent
    /// expressions at each sweep step.
    /// </summary>
    public IReadOnlyDictionary<string, Value> ResolvedGlobals => _resolvedGlobals;
    private readonly Dictionary<string, Value> _resolvedGlobals = new(StringComparer.Ordinal);

    /// <summary>
    /// Names of global variables declared with an explicit unit in the design layer.
    /// Used by <c>FreqUnit.ResolveHz</c> for the var-unit-wins rule: a referenced variable in
    /// this set already carries its unit in its resolved Hz value, so the field unit is ignored.
    /// </summary>
    public IReadOnlyCollection<string> GlobalsWithExplicitUnit => _globalsWithExplicitUnit;
    private readonly HashSet<string> _globalsWithExplicitUnit = new(StringComparer.Ordinal);
    internal void MarkGlobalHasUnit(string name) => _globalsWithExplicitUnit.Add(name);

    /// <summary>
    /// The WSProbes of this netlist in FLATTENED NETLIST ORDER, each with the document's <c>idx</c>
    /// (T. A. Winslow, <i>General Circuit Analysis Using The WSProbe</i> (2023), Eq. 50–52) —
    /// 1-based, assigned here and nowhere else, because it depends on the OTHER probes and is
    /// therefore a property of the elaborated netlist rather than of any model
    /// (brief-wsprobe-1 R-wsp1-2). <c>Label</c> is the component's instance path, so a probe inside a
    /// sub-cell is <c>X1.GATE</c> (§4.3, "at any depth of schematic hierarchy"). Empty for a
    /// netlist with no probe, which is what keeps every unprobed run untouched.
    /// </summary>
    public IReadOnlyList<WspProbeEntry> WspProbes => _wspProbes;
    private readonly List<WspProbeEntry> _wspProbes = [];

    public void AddComponent(ElaboratedComponent c)
    {
        int idx = Components.Count;
        Components.Add(c);
        if (c.IsNonlinear)
        {
            _nonlinearComponents.Add(idx);
            foreach (var n in c.Nodes) _nonlinearNodes.Add(n);
        }
        if (c.Model is WSProbeModel)
            _wspProbes.Add(new WspProbeEntry(idx, c.InstancePath, _wspProbes.Count + 1));
    }

    /// <summary>
    /// brief-pch-8 — moves <paramref name="last"/> to the end of the component list, in their order, and rebuilds the index lists that
    /// name positions (the nonlinear partition, the WSProbes'). A Propagation Channel with an instance end reads the array's branches
    /// from the array's own stamp, so it is stamped after every array. Called once, during elaboration, before anything reads indices.
    /// </summary>
    internal void MoveToEnd(IReadOnlyCollection<ElaboratedComponent> last)
    {
        if (last.Count == 0) return;
        var set = new HashSet<ElaboratedComponent>(last, ReferenceEqualityComparer.Instance);
        var kept = Components.Where(c => !set.Contains(c)).Concat(Components.Where(set.Contains)).ToList();
        Components.Clear();
        Components.AddRange(kept);
        _nonlinearComponents.Clear();
        for (int i = 0; i < Components.Count; i++) if (Components[i].IsNonlinear) _nonlinearComponents.Add(i);
        var probes = _wspProbes.ToList();
        _wspProbes.Clear();
        foreach (var w in probes)
            _wspProbes.Add(w with { ComponentIndex = Components.FindIndex(c => c.InstancePath == w.Label && c.Model is WSProbeModel) });
    }

    /// <summary>
    /// brief-pch-10 R-pch10-4 — removes the components <paramref name="remove"/> picks (disposing any that holds something, as
    /// <see cref="Dispose"/> would) and appends <paramref name="add"/>, rebuilding the index lists that name positions. The nodes are kept:
    /// a removed component's nets stay unknowns, which the caller must hold (a drop that reuses its transmit side holds them with a
    /// resistor each). Called before anything reads indices. brief-pch-10b — <paramref name="dispose"/> false for parts taken out for one run
    /// and put back after it.
    /// </summary>
    public void Prune(Func<ElaboratedComponent, bool> remove, IEnumerable<ElaboratedComponent> add, bool dispose = true)
    {
        var kept = Components.Where(c => !remove(c)).ToList();
        foreach (var c in Components)
            if (dispose && remove(c) && c.Model is IDisposable d)
                try { d.Dispose(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
        Components.Clear();
        _nonlinearComponents.Clear();
        _nonlinearNodes.Clear();
        _wspProbes.Clear();
        foreach (var c in kept.Concat(add)) AddComponent(c);
    }

    /// <summary>Puts <paramref name="part"/> in the place of component <paramref name="index"/>, and the nonlinear partition with it.</summary>
    internal void Replace(int index, ElaboratedComponent part)
    {
        Components[index] = part;
        _nonlinearComponents.Clear();
        _nonlinearNodes.Clear();
        for (int i = 0; i < Components.Count; i++)
        {
            if (!Components[i].IsNonlinear) continue;
            _nonlinearComponents.Add(i);
            _nonlinearNodes.UnionWith(Components[i].Nodes);
        }
    }

    internal void SetResolvedGlobal(string name, Value val) => _resolvedGlobals[name] = val;

    /// <summary>
    /// Elaboration and engine run-time warnings (buried Terms, duplicate Num, regularization, HB
    /// convergence issues, etc.). Routed into the UI Messages pane by
    /// <c>SchematicRunService</c>/<c>WorkspaceViewModel.RunAnalysis</c> — never written to
    /// Console.Error (brief-housekeeping-tearoff-palette-repo.md R-hk-9/R-hk-10: this was the
    /// single shared choke point still echoing every warning to the terminal after the prior
    /// per-model console-writing bugs were fixed).
    /// </summary>
    public IReadOnlyList<string> Warnings => _warnings;
    private readonly List<string> _warnings = [];
    private readonly HashSet<string> _seenWarningKeys = new(StringComparer.Ordinal);

    public void AddWarning(string message)
    {
        _warnings.Add(message);
    }

    /// <summary>
    /// Adds a warning only if <paramref name="key"/> has not been seen in this run.
    /// Prevents repeated identical warnings (e.g. per-frequency regularization messages)
    /// from flooding the list — only the first occurrence is recorded.
    /// </summary>
    public void AddWarningOnce(string key, string message)
    {
        if (_seenWarningKeys.Add(key))
        {
            AddWarning(message);
            _keyedWarnings.Add((key, message));
        }
    }

    /// <summary>
    /// Things the run WORKED OUT and is reporting, rather than things it is unhappy about.
    ///
    /// <para><b>Why a separate list and not a warning.</b> A warning says something may be wrong. A
    /// note says circuitRF established something the design did not state and is telling you what it
    /// established — a resolution, not a complaint. Mixed into the warnings, a run that resolved
    /// everything correctly still reads as a run with problems, and the warnings that DO need
    /// attention are harder to pick out for it.</para>
    ///
    /// <para>Carried to the Messages pane at <c>Info</c> by the same route the warnings take.</para>
    /// </summary>
    public IReadOnlyList<string> Notes => _notes;
    private readonly List<string> _notes = [];

    /// <summary>Adds a note only if <paramref name="key"/> has not been seen in this run.</summary>
    public void AddNoteOnce(string key, string message)
    {
        if (_seenWarningKeys.Add(key))
        {
            _notes.Add(message);
            _keyedNotes.Add((key, message));
        }
    }

    // The keyed half of the two lists above, kept in arrival order so one netlist's run-time
    // diagnostics can be replayed into another's (see MergeDiagnosticsFrom). Only keyed entries are
    // recorded: an unkeyed AddWarning has no identity to dedupe on, and every diagnostic a run
    // produces goes through the keyed doors.
    private readonly List<(string Key, string Message)> _keyedWarnings = [];
    private readonly List<(string Key, string Message)> _keyedNotes    = [];

    /// <summary>
    /// Folds another netlist's KEYED warnings and notes into this one, first occurrence winning.
    ///
    /// <para><b>Why this exists.</b> An S-parameter sweep may run its frequency chunks on separately
    /// elaborated copies of one testbench (SP-P3), because a model writes state while it stamps and
    /// sharing one netlist across threads would be a race. Each copy therefore keeps its own
    /// diagnostics, and the caller only ever sees the netlist it handed in — so the copies' findings
    /// are merged back into it, in chunk order, which makes the reported list identical to the one
    /// the serial path produces however the work was divided.</para>
    ///
    /// <para>Unkeyed warnings are deliberately not merged: they come from ELABORATION, so every copy
    /// already produced the same ones this netlist has, and replaying them would duplicate them.</para>
    /// </summary>
    public void MergeDiagnosticsFrom(ElaboratedNetlist other)
    {
        if (ReferenceEquals(other, this)) return;
        foreach (var (key, message) in other._keyedWarnings) AddWarningOnce(key, message);
        foreach (var (key, message) in other._keyedNotes)    AddNoteOnce(key, message);
    }

    /// <summary>
    /// The keyed warnings and notes recorded since the last call, in arrival order, with their keys forgotten so the next
    /// piece of work can raise them again.
    ///
    /// <para><b>Why this exists.</b> A parallel loadpull runs many loads on one elaborated copy, and the serial run reports
    /// each key as the FIRST LOAD IN GRID ORDER raised it ("first seen at Γ = …"). Taken per load and replayed into the
    /// caller's netlist in grid order, the copies report exactly that, however the loads were shared between them; left to
    /// the copy's own once-per-key rule, a load solved early on one copy would hide the same key from an earlier load
    /// solved later on it.</para>
    /// </summary>
    public (IReadOnlyList<(string Key, string Message)> Warnings, IReadOnlyList<(string Key, string Message)> Notes) TakeRunDiagnostics()
    {
        var taken = (Warnings: _keyedWarnings.ToArray(), Notes: _keyedNotes.ToArray());
        _keyedWarnings.Clear();
        _keyedNotes.Clear();
        foreach (var (key, _) in taken.Warnings) _seenWarningKeys.Remove(key);
        foreach (var (key, _) in taken.Notes)    _seenWarningKeys.Remove(key);
        return taken;
    }

    /// <summary>
    /// R-mk-7/R-mk-8 (brief-mklopf-performance-and-messages.md): after stamping a component, drains
    /// and records any warnings it accumulated during <c>Stamp</c> (e.g. a microstrip validity-range
    /// violation) — the ONLY route from deep inside a per-frequency <c>Stamp()</c> call, which has no
    /// netlist reference of its own, into <see cref="Warnings"/> and therefore into the Messages UI.
    /// A no-op for any model that does not implement <see cref="IReportsWarnings"/>.
    /// </summary>
    public void DrainModelWarnings(ComponentModel model)
    {
        if (model is IReportsWarnings rw)
            foreach (var (key, message) in rw.DrainWarnings())
                AddWarningOnce(key, message);
    }

    /// <summary>
    /// Releases anything a model of this netlist is holding OUTSIDE this process.
    ///
    /// <para><b>Almost every model needs nothing here</b> — a resistor is a few doubles the garbage
    /// collector reclaims on its own, and a netlist that is never disposed is no worse off than it was
    /// before this existed. The one that does need it is a device an external provider supplies: its
    /// instance lives in a WORKER process, which the collector cannot see and which outlives the run.
    /// A sweep re-elaborates once per point by design, so an undisposed netlist there leaks one such
    /// instance per point until the worker refuses to make another.</para>
    ///
    /// <para><b>Disposing does not invalidate a result.</b> What an analysis returns is a
    /// <c>DataSet</c> of numbers; nothing downstream holds a model. So a caller that runs a netlist
    /// and keeps the answer may dispose it the moment the run returns, which is what the sweep
    /// does.</para>
    ///
    /// <para>Idempotent, and one model failing to release does not stop the others — this runs while
    /// something is being thrown away, and a half-completed clean-up is worse than a slow one.</para>
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var component in Components)
            if (component.Model is IDisposable d)
            {
                try { d.Dispose(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* see remarks */ }
            }
    }

    private bool _disposed;
}

/// <summary>
/// One WSProbe of an elaborated netlist: which component it is, the document's "Label" (the
/// instance path) and its 1-based <c>idx</c> in flattened netlist order (Eq. 50–52).
/// </summary>
public readonly record struct WspProbeEntry(int ComponentIndex, string Label, int Idx);
