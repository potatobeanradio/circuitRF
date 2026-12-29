using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Stability;
using CircuitRF.Core.Expressions;
using CircuitRF.Engine.HarmonicBalance;
using CircuitRF.Engine.Loadpull;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>
/// Executes a <see cref="ParametricSweepAnalysis"/> by re-elaborating and running the inner
/// analysis for each sweep point, then stacking the resulting DataSets along a new axis.
///
/// Composable: the inner analysis may itself be a ParametricSweepAnalysis, producing
/// N nested axes. Each nesting level prepends one named axis to every cube.
///
/// Implementation note: the swept global variable is overridden by temporarily mutating
/// TestBench.GlobalVariables (restored in a finally block) so that Elaborator.Elaborate()
/// sees the overridden value without an API change to Elaborator.
/// </summary>
public static class ParametricSweepEngine
{
    /// <summary>
    /// Runs the parametric sweep, re-elaborating from <paramref name="lib"/> at each point.
    /// Returns a DataSet whose every cube has <paramref name="sweep"/>.SweepVarName prepended
    /// as a new axis.
    /// </summary>
    /// <summary>
    /// Coordinates OutputGrid <c>.gam</c> writes across a (possibly nested) sweep: the FIRST pursuit
    /// write across the whole run truncates the file; every subsequent write appends a freq-tagged block.
    /// One instance is created at the outermost <see cref="Run"/> and threaded through nesting so a nested
    /// sweep does not re-truncate per outer point.
    /// </summary>
    private sealed class OutputWriteState { public bool FirstGamWriteDone; }

    /// <param name="control">
    /// Optional cancellation + progress. Cancellation is checked once per SWEEP POINT — the natural
    /// boundary here, because a point is exactly one re-elaboration plus one inner run, and there is
    /// nothing coherent to hand back from a half-finished one (the per-point DataSets are stacked
    /// along an axis of known length). Progress is ticked only by the INNERMOST sweep of a chain, so
    /// a nested sweep counts leaf points once rather than once per level.
    /// </param>
    /// <param name="diagnosticsInto">
    /// The caller's own netlist, to receive the warnings and notes each POINT raises.
    ///
    /// <para><b>Without it every engine diagnostic inside a sweep is discarded.</b> A point is one
    /// re-elaboration plus one inner run, and the re-elaboration is the whole mechanism by which a
    /// swept variable reaches the circuit — so the netlist that gets stamped, and that every engine
    /// writes its warnings to, is a fresh one that is disposed at the end of the iteration. The
    /// caller is left holding the netlist it elaborated to pick the analysis with, which nothing
    /// ever stamped. Both CLI run verbs and the GUI read THAT one to fill the Messages panel, so a
    /// swept run reported no engine diagnostics at all: not a non-convergence note, not a microstrip
    /// out of its validity range, not a block that is not passive.</para>
    ///
    /// <para>Merged through <c>MergeDiagnosticsFrom</c>, which dedups on the same keys
    /// <c>AddWarningOnce</c> uses — so a condition every point raises is reported once, not once per
    /// point. Null keeps the old behaviour, which is what every test caller wants.</para>
    /// </param>
    /// <param name="runOtherInner">
    /// brief-cosim-pattern-5 R-cp5-1 — runs an inner analysis this engine does not dispatch itself, given that point's netlist.
    /// A layer above supplies it, because what it runs lives above this one (a far field is read in <c>src/Design</c>). A point
    /// it fails is NaN with a warning naming its value, and the others are kept. Null: such an inner is refused, as ever.
    /// </param>
    public static DataSet Run(
        ParametricSweepAnalysis sweep,
        Library lib,
        TestBench tb,
        AnalysisSettings? settings = null,
        string? baseDirectory = null,
        RunControl? control = null,
        HarmonicBalance.HbSmallSignalCache? wspCache = null,
        ElaboratedNetlist? diagnosticsInto = null,
        Func<Analysis, ElaboratedNetlist, RunControl?, DataSet>? runOtherInner = null)
        => Run(sweep, lib, tb, settings, baseDirectory, new OutputWriteState(), control, wspCache,
               diagnosticsInto, runOtherInner);

    /// <summary>
    /// The values a sweep injects at each of its points, in base SI, with the unit the injection marks them with — the
    /// one computation <see cref="Run"/> uses, public so a caller can walk a sweep's points WITHOUT running them
    /// (brief-sdl-6 D5's solve count). <paramref name="effUnit"/> is the sweep's own unit else the swept variable's;
    /// <paramref name="baseUnit"/> is its scale-1 base, empty when neither states one.
    /// </summary>
    public static double[] PointValues(ParametricSweepAnalysis sweep, TestBench tb, out string effUnit, out string baseUnit)
    {
        var origVar = tb.GlobalVariables.FirstOrDefault(v => v.Name == sweep.SweepVarName);

        // Effective unit = the sweep's own Spec.Unit, else the swept VAR's declared unit.
        // BaseUnit reduces it to scale-1 (e.g. "GHz"→"Hz") so injecting it leaves the value
        // unchanged while marking the variable as unit-bearing (var-unit-wins, Part A).
        bool   specHasUnit = !string.IsNullOrEmpty(sweep.Spec?.Unit);
        effUnit            = specHasUnit ? sweep.Spec!.Unit : (origVar?.Unit ?? "");
        baseUnit           = Units.BaseUnit(effUnit);

        // A SPEC that carries no unit of its own INHERITS the swept VAR's declared unit, and the
        // inherited unit has to reach the VALUES — not only the re-attach below. This is the same
        // EffectiveUnit rule the sweep editor applies at build time (brief-sweep-range-units, owner
        // decision 3: "the unit defaults to the swept VAR's declared unit"), so a UI-authored sweep
        // arrives here with Spec.Unit already filled in and its SweepValues already scaled — the
        // multiplier below is 1 and nothing changes. A sweep authored in .cnl without `Unit=`, or by
        // any editor build that predates that brief, does NOT: its SweepValues are still raw
        // coefficients.
        //
        // Scaling them here is not optional tidying. The re-attach MARKS the override as
        // unit-bearing, which makes var-unit-wins suppress the use site's own unit — so an unscaled
        // coefficient is then read as if it were already base SI. `RFfreq = 2 GHz` swept 2 … 3 ran
        // the analysis at 2 … 3 Hz, with the result axis itself labelled "Hz" (the reported bug).
        // Scale and mark must come from the same unit or they contradict each other.
        //
        // An explicit-list sweep (`Values=`, Spec is null) is EXCLUDED on purpose: those values are
        // base-unit numbers by definition (brief-sweep-range-units Part B/C), so they are already
        // what the base-unit re-attach says they are.
        double inherited = sweep.Spec is not null && !specHasUnit && !string.IsNullOrEmpty(effUnit)
            ? Units.Scale(effUnit) ?? 1.0
            : 1.0;
        // Scaling the materialized points is exactly equivalent to Part A's scaling of Start/Stop
        // (and Step) before expansion, for Linear and Log alike: both are affine/geometric in the
        // endpoints, so multiplying every point by m gives the same array with the same length.
        return inherited == 1.0
            ? sweep.SweepValues
            : [.. sweep.SweepValues.Select(v => v * inherited)];
    }

    /// <summary>
    /// The netlist a run elaborates before it dispatches: at the bench's own values, as ever — unless a parameter is refused there
    /// and the run's top (<paramref name="top"/>, asked only then) is a sweep. A swept variable's own value is never run, so a
    /// nominal outside a model's range (a VAR <c>dist = 1</c> under a 5–30 m sweep of a P.1238 channel valid from 4 m) must not
    /// refuse the run: it is set up at the first of the sweep's own points that elaborates instead, and says so. Each swept
    /// variable is tried alone first, the others at their own values, then the points in sweep order, at most 256 in all. When
    /// none elaborates, the bench's own refusal stands.
    /// </summary>
    public static ElaboratedNetlist ElaborateForRun(Library lib, TestBench tb, string? baseDirectory, Func<Analysis?> top)
        => ElaborateForRun(lib, tb, baseDirectory, () => top() is { } t ? [t] : []);

    /// <summary>
    /// <see cref="ElaborateForRun(Library, TestBench, string?, Func{Analysis?})"/> for a run that dispatches several tops from one
    /// netlist: the stand-in is taken only when EVERY top is a sweep, since any other runs at the bench's own values.
    /// </summary>
    public static ElaboratedNetlist ElaborateForRun(Library lib, TestBench tb, string? baseDirectory, Func<IReadOnlyList<Analysis>> tops)
    {
        ElaboratedNetlist Elab() => new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb);
        try { return Elab(); }
        catch (CircuitRF.Core.Devices.ParameterRefusalException nominal)
        {
            var dispatched = tops();
            if (dispatched.Count == 0 || dispatched.Any(t => t is not ParametricSweepAnalysis)) throw;
            var sweep = (ParametricSweepAnalysis)dispatched[0];
            var levels = new List<(ParametricSweepAnalysis Sweep, double[] Values, string EffUnit, string BaseUnit)>();
            for (Analysis? a = sweep; a is ParametricSweepAnalysis ps && levels.Count < 16; a = AnalysisChain.ResolveEffectiveInner(ps.InnerAnalysisName, tb))
                levels.Add((ps, PointValues(ps, tb, out var eu, out var bu), eu, bu));

            IEnumerable<(int Level, double Value)[]> Candidates()
            {
                for (int l = 0; l < levels.Count; l++)
                    foreach (double v in levels[l].Values) yield return [(l, v)];
                var idx = new int[levels.Count];
                while (levels.All(x => x.Values.Length > 0))
                {
                    yield return [.. idx.Select((i, l) => (l, levels[l].Values[i]))];
                    int k = levels.Count - 1;
                    while (k >= 0 && ++idx[k] == levels[k].Values.Length) idx[k--] = 0;
                    if (k < 0) yield break;
                }
            }

            int attempts = 0;
            foreach (var point in Candidates())
            {
                if (++attempts > 256) break;
                var saved = new List<(int Index, Variable? Was)>();
                try
                {
                    foreach (var (l, v) in point)
                    {
                        var lv = levels[l];
                        int i = tb.GlobalVariables.FindIndex(x => x.Name == lv.Sweep.SweepVarName);
                        var injected = PointVariable(lv.Sweep, v, lv.BaseUnit);
                        if (i >= 0) { saved.Add((i, tb.GlobalVariables[i])); tb.GlobalVariables[i] = injected; }
                        else { tb.GlobalVariables.Add(injected); saved.Add((tb.GlobalVariables.Count - 1, null)); }
                    }
                    var nl = Elab();
                    string at = string.Join(", ", point.Select(pv => DriveText(levels[pv.Level].Sweep.SweepVarName, pv.Value,
                                                                                levels[pv.Level].EffUnit, levels[pv.Level].BaseUnit, null)));
                    nl.AddWarning($"At the bench's own values, {nominal.Message} Sweep '{sweep.Name}' never runs them, so the run was set up at " +
                                  $"{at}; every point the sweep refuses is NaN, and the others are kept.");
                    return nl;
                }
                catch (CircuitRF.Core.Devices.ParameterRefusalException) { }
                finally
                {
                    for (int j = saved.Count - 1; j >= 0; j--)
                        if (saved[j].Was is { } was) tb.GlobalVariables[saved[j].Index] = was;
                        else tb.GlobalVariables.RemoveAt(saved[j].Index);
                }
            }
            throw;
        }
    }

    /// <summary>The variable a sweep point injects: <paramref name="value"/> in base SI, marked with the base unit so the
    /// use site's own unit is not applied a second time (var-unit-wins).</summary>
    public static Variable PointVariable(ParametricSweepAnalysis sweep, double value, string baseUnit) =>
        new(sweep.SweepVarName, value.ToString("G17", CultureInfo.InvariantCulture),
            string.IsNullOrEmpty(baseUnit) ? null : baseUnit);

    private static DataSet Run(
        ParametricSweepAnalysis sweep,
        Library lib,
        TestBench tb,
        AnalysisSettings? settings,
        string? baseDirectory,
        OutputWriteState writeState,
        RunControl? control = null,
        HarmonicBalance.HbSmallSignalCache? wspCache = null,
        ElaboratedNetlist? diagnosticsInto = null,
        Func<Analysis, ElaboratedNetlist, RunControl?, DataSet>? runOtherInner = null)
    {
        // Locate the inner analysis, skipping disabled sweeps (collapse): a disabled inner sweep is
        // transparent — its dimension is dropped and ITS inner runs here instead.
        var inner = AnalysisChain.ResolveEffectiveInner(sweep.InnerAnalysisName, tb)
            ?? throw new InvalidOperationException(
                $"Parametric sweep '{sweep.Name}': inner analysis " +
                $"'{sweep.InnerAnalysisName}' not found (or its chain is disabled).");

        // brief-paa-3 R-paa3-3 — a sweep that would change an Elements-mode Phased Antenna Array's pin count is refused before any point runs.
        if (CircuitRF.Core.Devices.PhasedArrayChecks.SweptStructure(tb, lib, sweep.SweepVarName) is { } structural)
            throw new InvalidOperationException($"Parametric sweep '{sweep.Name}': {structural}");

        // Find the variable in GlobalVariables so we can restore it.
        int varIdx   = tb.GlobalVariables.FindIndex(v => v.Name == sweep.SweepVarName);
        var origVar  = varIdx >= 0 ? tb.GlobalVariables[varIdx] : null;
        double[] sweepValues = PointValues(sweep, tb, out string effUnit, out string baseUnit);

        var datasets = new List<DataSet>(sweepValues.Length);

        // Continuation (§11): warm-start each HB point from the previous point's converged spectrum.
        // The seed chains only along THIS (innermost) axis; for a nested-sweep inner the per-point
        // RunInner returns a null seed, so each outer step's inner sweep restarts cold. Reset to null
        // whenever a point does not converge (or the inner is non-HB) so a bad seed never propagates.
        bool warmStart = settings?.HbSweepWarmStart ?? true;
        Complex[,]? seed = null;
        // The point before the seed's, and both points' values, for the predictor (Predict).
        Complex[,]? seedBefore = null;
        double seedAt = double.NaN, seedBeforeAt = double.NaN;

        // A nested sweep is handed the FULL control so the innermost level is the one that counts leaf
        // points; anything else — an inner HB/DC/S-param/loadpull — gets a cancellation-only child, or
        // its own loop would count work units this level is already counting and overrun the total.
        var innerControl = inner is ParametricSweepAnalysis ? control : control?.Child();
        bool countsLeaves = inner is not ParametricSweepAnalysis;

        // The WSProbe small-signal sweep's operating-point-independent cache (brief-wsprobe-8
        // R-wsp8-4). It lives HERE, for the length of the drive sweep, because that is the lifetime
        // it pays for itself over: the linear partition is the same at every drive level, and this
        // loop re-elaborates the netlist and builds a fresh HbEngine at every point, so a cache
        // owned by either of those would be thrown away exactly when it was about to be reused.
        // Nothing in it holds a netlist or a component — the entries are small dense arrays plus
        // the matrix each was computed from, and every use re-stamps and compares that matrix bit
        // for bit before trusting the entry.
        // A caller may supply one (a test asserting the shape of the work, or an outer driver that
        // wants the reuse to span more than this loop); otherwise this loop owns it.
        wspCache ??= inner is HarmonicBalanceAnalysis
            ? new HarmonicBalance.HbSmallSignalCache(settings)
            : null;

        // brief-wbond-wire-temperature R-wbt-3e/4e — the wBond wire temperatures' memory along THIS sweep's axis: each array's
        // last converged state warm-starts the next point, and a runaway warning names the point it happened at and the last
        // one that converged. A nested sweep's points carry the outer point's drive too, since that is what a reader needs to
        // find it. Unused by a netlist with no wBond.
        var thermal = new CircuitRF.WBond.Thermal.WireThermalSession();
        string? outerDrive = diagnosticsInto?.WireThermal?.Drive;

        var failedPoints = new List<string>();
        int refusedPoints = 0;
        if (inner is EnvelopeAnalysis env)
            RunEnvelopePoints(env, sweep, lib, tb, settings, baseDirectory, sweepValues, effUnit, baseUnit, outerDrive,
                              control, countsLeaves, diagnosticsInto, datasets, failedPoints);
        else if (SideBySide(inner, sweepValues.Length, lib, tb, baseDirectory) is > 1 and int width)
            RunNestedPoints((ParametricSweepAnalysis)inner, sweep, lib, tb, settings, baseDirectory, writeState, sweepValues, effUnit, baseUnit, outerDrive,
                            control, diagnosticsInto, runOtherInner, width, datasets, failedPoints, ref refusedPoints);
        else for (int si = 0; si < sweepValues.Length; si++)
        {
            control?.ThrowIfCancellationRequested();

            double val = sweepValues[si];
            // sweepValues are in base SI (scaled by ParametricSweepAnalysis's spec ctor from
            // Spec.Unit, or above from the VAR's inherited unit — never neither, never both).
            // Attach the base unit (scale-1) so the Elaborator calls MarkGlobalHasUnit, which
            // puts the variable into GlobalsWithExplicitUnit → FreqUnit.ResolveHz fires
            // var-unit-wins → ToneUnit/site-unit is not re-applied (fixes swept-freq double-unit).
            // When effUnit is empty (no sweep unit, no VAR unit), baseUnit="" → override stays
            // unit-less (unmarked), values were never scaled, use sites apply their unit once.
            var overrideVar = new Variable(
                sweep.SweepVarName,
                val.ToString("G17", CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(baseUnit) ? null : baseUnit);

            // Inject override into GlobalVariables (add if absent).
            if (varIdx >= 0)
                tb.GlobalVariables[varIdx] = overrideVar;
            else
            {
                tb.GlobalVariables.Add(overrideVar);
                varIdx = tb.GlobalVariables.Count - 1;
            }

            try
            {
                // A worker that EXITS mid-point (MC-30 R-mc30-6): this attempt is reported failed with the worker's exit code
                // and last line, the next elaboration restarts it (the registry replaces a dead provider), and the point runs
                // once more. A second exit at the same point stops the run with that message.
                for (int attempt = 0; ; attempt++)
                try
                {
                    // DISPOSED PER POINT, and that is a correctness requirement rather than hygiene.
                    // A device an external provider supplies lives in a WORKER process; re-elaborating
                    // per point — which is how a swept variable reaches the circuit at all — asks for a
                    // fresh one every time, and nothing else would ever give them back. Measured: a
                    // 201 × 101 DC sweep over a compiled compact model asks for 20,502 instances of a
                    // worker that holds 4,096, and the run dies part-way through.
                    //
                    // Safe because what RunInner returns is a DataSet of numbers: nothing downstream
                    // holds a model, and the warm-start seed is a plain complex array.
                    using var netlist = ElaboratePoint(lib, tb, baseDirectory);
                    thermal.Drive = DriveText(sweep.SweepVarName, val, effUnit, baseUnit, outerDrive);
                    netlist.WireThermal = thermal;
                    datasets.Add(RunInner(inner, lib, tb, netlist, settings, baseDirectory, writeState,
                        warmStart ? seed : null, out var nextSeed, innerControl, wspCache, runOtherInner,
                        warmStart ? Predict(seed, seedAt, seedBefore, seedBeforeAt, val) : null));
                    seedBefore   = warmStart && nextSeed is not null ? seed : null;
                    seedBeforeAt = seedAt;
                    seed   = warmStart ? nextSeed : null;
                    seedAt = val;

                    // Before this netlist goes away with everything the run wrote on it.
                    diagnosticsInto?.MergeDiagnosticsFrom(netlist);
                    break;
                }
                catch (CircuitRF.Core.Devices.External.DeviceWorkerExitedException ex)
                {
                    string at = DriveText(sweep.SweepVarName, val, effUnit, baseUnit, outerDrive);
                    if (attempt > 0)
                        throw new CircuitRF.Core.Devices.External.ExternalDeviceException(
                            $"Sweep '{sweep.Name}' stopped at {at}: {ex.Summary} It exited at this point twice.", ex);
                    diagnosticsInto?.AddWarning(
                        $"Sweep '{sweep.Name}' at {at}: {ex.Summary} The point failed; the worker was restarted and the point run again.");
                    seed = null;
                }
                catch (Exception ex) when ((runOtherInner is not null || inner is OscillatorAnalysis or DpdAnalysis
                                            // a point whose own values the design refuses (a model outside its range there) is
                                            // the sweep's invalid portion: NaN, and the valid points are kept
                                            || ex is CircuitRF.Core.Devices.ParameterRefusalException) && !IsCancellation(ex))
                {
                    if (ex is CircuitRF.Core.Devices.ParameterRefusalException) refusedPoints++;
                    // R-cp5-3 — the envelope's rule for a failed point: NaN, a warning naming its value, the others kept.
                    // An oscillator's too: a tuning curve with one point that does not start (or leaves its search span)
                    // is the rest of the curve and a gap, not no curve at all.
                    string why = $"{DriveText(sweep.SweepVarName, val, effUnit, baseUnit, outerDrive)}: {ex.Message}";
                    failedPoints.Add(why);
                    diagnosticsInto?.AddWarningOnce($"sweep-point-failed:{why}",
                        $"'{inner.Name}' at {why} — that point is NaN; the other points are kept.");
                    datasets.Add(null!);
                    break;
                }
            }
            finally
            {
                // Restore original variable (or remove if it was added).
                if (origVar is not null)
                    tb.GlobalVariables[varIdx] = origVar;
                else
                {
                    tb.GlobalVariables.RemoveAt(varIdx);
                    varIdx = -1;  // re-search on next iteration if needed
                }
            }

            // Counted AFTER the point, so the numerator is work finished rather than work started.
            if (countsLeaves) control?.Tick();
        }

        // docs/design/dpd.md §7 - each dpd point sets its own drive, rate and number of iterations: one set of axes for all of them
        if (inner is DpdAnalysis) datasets = Dpd.DpdStack.Align(datasets);

        if (failedPoints.Count > 0)
        {
            if (failedPoints.Count == datasets.Count)
            {
                // Every point refused by the design is itself a refusal, so a sweep around this one takes this whole slice as NaN.
                if (refusedPoints == failedPoints.Count)
                    throw new CircuitRF.Core.Devices.ParameterRefusalException(
                        $"{(inner is EnvelopeAnalysis ? "envelope " : "")}'{inner.Name}': no point of sweep '{sweep.Name}' completed — {string.Join("; ", failedPoints)}");
                throw new InvalidOperationException(
                    $"{(inner is EnvelopeAnalysis ? "envelope " : "")}'{inner.Name}': no point of sweep '{sweep.Name}' completed — {string.Join("; ", failedPoints)}");
            }
            var template = datasets.First(d => d is not null);
            for (int i = 0; i < datasets.Count; i++) datasets[i] ??= NaNLike(template);
        }

        // A transient the step floor stopped is shorter than one that reached Stop: NaN past the time it stopped, the others kept.
        if (inner is TransientAnalysis && Transient.TransientSweep.Stopped(datasets) is { Count: > 0 } stopped)
        {
            const int Named = 8;
            string points = string.Join("; ", stopped.Take(Named).Select(i => DriveText(sweep.SweepVarName, sweepValues[i], effUnit, baseUnit, outerDrive)))
                          + (stopped.Count > Named ? $"; and {stopped.Count - Named} more" : "");
            diagnosticsInto?.AddWarningOnce($"tran-sweep-stopped:{sweep.Name}:{outerDrive}",
                $"'{inner.Name}' stopped before Stop at {stopped.Count} of {datasets.Count} point(s) of sweep '{sweep.Name}': {points}. " +
                $"Past the time in {Transient.TransientRunner.StoppedCube} those points are NaN.");
        }
        datasets = Transient.TransientSweep.Align(datasets);

        // Loadpull frequency sweep: when every per-point DataSet carries a __Freq tone carrier and the
        // tone varies across points, the swept variable IS the tone frequency. Stack with a "freq" axis
        // (Hz) built from the resolved per-point tones — LoadpullSurface keys the frequency dimension on
        // an axis literally named "freq". Reading the resolved __Freq (not the raw swept values) keeps
        // both a unit-bearing VAR (`RFfreq = 2 GHz`) and a unit-less one (`RFfreq = 2`, freq via ToneUnit)
        // correct and Hz-valued. Otherwise: the generic variable-named axis.
        if (TryBuildToneFreqAxis(datasets, out var freqAxis))
        {
            // A freq-tagged .gam from a swept pursuit can carry a DIFFERENT number of recommended
            // terminations per frequency (more points go unscorable at some freqs — e.g. a reactive
            // output cap), and per-grid-point Pin compression can produce a different pinStep count per
            // freq. The resulting per-freq loadpull cubes are ragged and won't stack into [freq, …]. Pad
            // every grid/pinStep axis up to the across-freq maximum with NaN; LoadpullSurface drops NaN
            // scatter points, so each freq's fit sees only its real terminations.
            datasets = PadRaggedGridsToCommon(datasets);
            return DataSet.StackSweepAxis(freqAxis, datasets);
        }
        // Tag with base SI unit so marker readouts show "freq=2 GHz". SweepValues are already base SI.
        return DataSet.StackSweepAxis(new Axis(sweep.SweepVarName, sweepValues, baseUnit), datasets);
    }

    /// <summary>The cores a nested harmonic-balance sweep may still take, so that a sweep of sweeps of sweeps does not multiply them; null at the top.</summary>
    private static readonly AsyncLocal<int?> _cores = new();
    /// <summary>One elaboration at a time across points: it reads the library, whose cells keep what they have worked out.</summary>
    internal static readonly object ElaborateGate = new();
    /// <summary>One point's netlist, under <see cref="ElaborateGate"/>. A method of its own, never inlined: written as a lock inside the sweep's own
    /// long method, the lock was not given back when the elaboration threw (a point the design refuses), and every sweep on another thread waited for ever.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static ElaboratedNetlist ElaboratePoint(Library lib, TestBench tb, string? baseDirectory)
    {
        lock (ElaborateGate) return new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb);
    }
    /// <summary>How many outer points the last nested sweep on this thread ran at once; 1 when it took them in turn.</summary>
    [ThreadStatic] internal static int LastNestedConcurrency;

    /// <summary>How many points of a sweep around <paramref name="inner"/> run at once. More than one only where the inner is itself a sweep of a harmonic
    /// balance solved here: each such point starts cold (§11), so none needs another's answer. In turn where a point has something the
    /// points share: a device in a worker process, an EM cell, a Monte Carlo trial's draws.</summary>
    private static int SideBySide(Analysis inner, int points, Library lib, TestBench tb, string? baseDirectory)
    {
        LastNestedConcurrency = 1;
        int width = Math.Min(points, _cores.Value ?? Math.Max(1, Environment.ProcessorCount));
        if (width < 2 || inner is not ParametricSweepAnalysis || Environment.GetEnvironmentVariable("CRF_SWEEP_SERIAL") is not null) return 1;
        Analysis? last = inner;
        for (int i = 0; i < 16 && last is ParametricSweepAnalysis s; i++) last = AnalysisChain.ResolveEffectiveInner(s.InnerAnalysisName, tb);
        if (last is not HarmonicBalanceAnalysis hb || Analysis.SolverOf(hb) == Analysis.SolverVacask) return 1;
        if (tb.StatisticalDraws is not null || tb.Analyses.Any(a => a.Model == AnalysisModel.Em)) return 1;
        try
        {
            using var nl = new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb);
            if (nl.Components.Any(i => i.Model is CircuitRF.Core.Devices.External.ExternalDeviceModel)) return 1;
        }
        catch (Exception ex) when (!IsCancellation(ex)) { return 1; }      // the point itself says what is wrong
        return LastNestedConcurrency = width;
    }

    /// <summary>The points of a sweep whose inner is a harmonic-balance sweep, side by side: each on a bench of its own that holds its value, its warnings
    /// merged afterwards in sweep order. What each gives is what it gives run in turn.</summary>
    private static void RunNestedPoints(ParametricSweepAnalysis inner, ParametricSweepAnalysis sweep, Library lib, TestBench tb, AnalysisSettings? settings,
        string? baseDirectory, OutputWriteState writeState, double[] sweepValues, string effUnit, string baseUnit, string? outerDrive, RunControl? control,
        ElaboratedNetlist? diagnosticsInto, Func<Analysis, ElaboratedNetlist, RunControl?, DataSet>? runOtherInner, int width,
        List<DataSet> datasets, List<string> failedPoints, ref int refusedPoints)
    {
        int n = sweepValues.Length, cores = _cores.Value ?? Math.Max(1, Environment.ProcessorCount);
        var points = new DataSet?[n];
        var failures = new Exception?[n];
        var nets = new ElaboratedNetlist?[n];
        try
        {
            try
            {
                Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = width, CancellationToken = control?.Token ?? default }, (si, loop) =>
                {
                    int? before = _cores.Value;
                    _cores.Value = Math.Max(1, cores / width);
                    try
                    {
                        var own = tb.WithOwnVariables();
                        var point = PointVariable(sweep, sweepValues[si], baseUnit);
                        int at = own.GlobalVariables.FindIndex(v => v.Name == sweep.SweepVarName);
                        if (at >= 0) own.GlobalVariables[at] = point; else own.GlobalVariables.Add(point);
                        ElaboratedNetlist netlist;
                        netlist = ElaboratePoint(lib, own, baseDirectory);
                        nets[si] = netlist;
                        netlist.WireThermal = new CircuitRF.WBond.Thermal.WireThermalSession { Drive = DriveText(sweep.SweepVarName, sweepValues[si], effUnit, baseUnit, outerDrive) };
                        points[si] = RunInner(inner, lib, own, netlist, settings, baseDirectory, writeState, null, out _, control, null, runOtherInner);
                    }
                    catch (Exception ex) when (!IsCancellation(ex))
                    {
                        failures[si] = ex;
                        if (ex is not CircuitRF.Core.Devices.ParameterRefusalException && runOtherInner is null) loop.Stop();
                    }
                    finally { _cores.Value = before; }
                });
            }
            catch (AggregateException ex) when (ex.InnerExceptions.FirstOrDefault(IsCancellation) is { } stopped) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(stopped); }

            for (int si = 0; si < n; si++)
            {
                if (failures[si] is { } ex)
                {
                    // the rule the points taken in turn have: a value the design refuses is NaN there, anything else stops the run
                    bool refused = ex is CircuitRF.Core.Devices.ParameterRefusalException;
                    if (!refused && runOtherInner is null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex);
                    if (refused) refusedPoints++;
                    string why = $"{DriveText(sweep.SweepVarName, sweepValues[si], effUnit, baseUnit, outerDrive)}: {ex.Message}";
                    failedPoints.Add(why);
                    diagnosticsInto?.AddWarningOnce($"sweep-point-failed:{why}", $"'{inner.Name}' at {why} — that point is NaN; the other points are kept.");
                    datasets.Add(null!);
                    continue;
                }
                datasets.Add(points[si]!);
                if (nets[si] is { } nl) diagnosticsInto?.MergeDiagnosticsFrom(nl);
            }
        }
        finally { foreach (var nl in nets) nl?.Dispose(); }
    }

    /// <summary>
    /// The envelope points of a sweep, run SIDE BY SIDE. A point is seconds to minutes of work, independent of every
    /// other (nothing warm-starts across envelope points), and a short record is one time segment — so taken one at a
    /// time a 10 µs sweep ran on one core. Up to one point per core runs at once, and the cores are shared: each point
    /// takes at most <c>cores / concurrent</c> segments when its <c>Segments</c> is auto. Fewer, longer segments also
    /// waste less: each one simulates a warm-up first and throws it away.
    ///
    /// <para>Elaboration reads the testbench, which holds ONE point's value at a time, so a point is elaborated —
    /// every segment's netlist, by <see cref="Envelope.EnvelopeRunner.Prepare"/> — here on the calling thread with
    /// its value set, and only the simulation runs alongside the others. At most <c>concurrent</c> points are
    /// elaborated and not yet finished, and each point's models are released the moment it ends; its warnings are
    /// merged afterwards in sweep order, so the Messages pane does not depend on which point finished first.</para>
    ///
    /// <para>A point that fails is NaN with a warning naming its value, and the others are kept.</para>
    /// </summary>
    private static void RunEnvelopePoints(EnvelopeAnalysis env, ParametricSweepAnalysis sweep, Library lib, TestBench tb,
        AnalysisSettings? settings, string? baseDirectory, double[] sweepValues, string effUnit, string baseUnit,
        string? outerDrive, RunControl? control, bool countsLeaves, ElaboratedNetlist? diagnosticsInto,
        List<DataSet> datasets, List<string> failedPoints)
    {
        int n = sweepValues.Length;
        int cores = Math.Max(1, Environment.ProcessorCount);
        int concurrent = Environment.GetEnvironmentVariable("CRF_ENV_SERIAL") is null ? Math.Min(n, cores) : 1;
        int segmentBudget = Math.Max(1, cores / concurrent);
        LastEnvelopeConcurrency = concurrent;

        var points = new DataSet?[n];
        var errors = new string?[n];
        var nets = new ElaboratedNetlist?[n];
        var running = new List<Task>();
        var pointControl = control?.Child();
        Exception? pending = null;
        using var slots = new SemaphoreSlim(concurrent);
        // brief-pch-10 R-pch10-4 — a transmit side solved once per distinct key, its recording replayed into every other drop's receive side
        bool reuse = settings?.ChannelDropReuse ?? true;
        var cache = new Dictionary<string, ReuseEntry>(StringComparer.Ordinal);
        int reused = 0;
        string? noReuse = null;
        try
        {
            for (int si = 0; si < n; si++)
            {
                slots.Wait(control?.Token ?? default);
                control?.ThrowIfCancellationRequested();
                string drive = DriveText(sweep.SweepVarName, sweepValues[si], effUnit, baseUnit, outerDrive);
                string at = $"{drive}: ";

                int varIdx = tb.GlobalVariables.FindIndex(v => v.Name == sweep.SweepVarName);
                var origVar = varIdx >= 0 ? tb.GlobalVariables[varIdx] : null;
                var overrideVar = new Variable(sweep.SweepVarName,
                    sweepValues[si].ToString("G17", CultureInfo.InvariantCulture),
                    string.IsNullOrEmpty(baseUnit) ? null : baseUnit);
                if (varIdx >= 0) tb.GlobalVariables[varIdx] = overrideVar;
                else tb.GlobalVariables.Add(overrideVar);

                Envelope.EnvelopeRunner.Prepared? prepared = null;
                ElaboratedNetlist netlist;
                Envelope.EnvelopeDropReuse.Partition? part = null;
                ReuseEntry? from = null, entry = null;
                try
                {
                    netlist = nets[si] = new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb);
                    try
                    {
                        var plan = Envelope.EnvelopeRunner.Resolve(env, netlist.ResolvedGlobals).ForPoint(drive);
                        string? key = null;
                        if (reuse && !plan.EvmSplit)
                        {
                            part = Envelope.EnvelopeDropReuse.Plan(netlist, out string why);
                            if (part is null) noReuse ??= why;
                            else
                            {
                                PreselectBeams(netlist);
                                key = Envelope.EnvelopeDropReuse.Key(netlist, part, plan.Params);
                                cache.TryGetValue(key, out from);
                                // a recording drop that failed (its own receive side refused or did not converge) records
                                // nothing: this drop solves jointly and records afresh, rather than every later drop failing
                                if (from is { Done.Task.IsFaulted: true }) { cache.Remove(key); from = null; }
                                // a drop whose channel delay outlasts the recording's warm-up cannot take its segmentation
                                if (from is not null && !Envelope.EnvelopeRunner.WarmCovers(from.Prepared, netlist)) from = null;
                            }
                        }
                        bool first = true;
                        var partNow = part;
                        ElaboratedNetlist Next()
                        {
                            var nl = first ? netlist : new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb);
                            first = false;
                            return nl;
                        }
                        if (from is not null)
                            prepared = Envelope.EnvelopeRunner.PrepareLike(from.Prepared, plan, () =>
                            {
                                var nl = Next();
                                Envelope.EnvelopeDropReuse.Prune(nl, partNow!);
                                return nl;
                            });
                        else
                        {
                            prepared = Envelope.EnvelopeRunner.Prepare(plan, Next, segmentBudget, m => netlist.AddWarningOnce("env-note:" + at + m, at + m), settings);
                            if (key is not null && !(prepared.Fundamentals == 2 && Envelope.EnvelopeDropReuse.Weights(netlist, part!).Length > 0))
                                cache[key] = entry = new ReuseEntry(prepared, Envelope.EnvelopeDropReuse.Weights(netlist, part!));
                        }
                    }
                    catch (Exception ex) when (!IsCancellation(ex))
                    {
                        errors[si] = at + PointFailure(ex);
                    }
                }
                finally
                {
                    if (origVar is not null) tb.GlobalVariables[varIdx] = origVar;
                    else tb.GlobalVariables.RemoveAt(tb.GlobalVariables.Count - 1);
                }

                if (prepared is null)
                {
                    netlist.Dispose();
                    slots.Release();
                    if (countsLeaves) control?.Tick();
                    continue;
                }
                int i = si;
                if (from is not null) reused++;
                var partRun = part;
                running.Add(Task.Run(() =>
                {
                    try
                    {
                        Envelope.EnvelopeDropReuse.DropRun? drop = null;
                        if (from is not null)
                        {
                            // the drop whose key this is ran (or runs) the transmit side: wait for its recording
                            var (joint, recordings) = from.Done.Task.GetAwaiter().GetResult();
                            // only the channels the transmit side drives replay: a relay's second hop is receive side, solved live
                            drop = new() { Drives = Envelope.EnvelopeDropReuse.Driven(recordings, partRun!), Merge = r => Envelope.EnvelopeDropReuse.Merge(joint, r, partRun!) };
                        }
                        else if (entry is not null) drop = new() { Record = true };
                        try
                        {
                            points[i] = Envelope.EnvelopeRunner.Execute(prepared, settings, pointControl,
                                m => netlist.AddWarningOnce("env-note:" + at + m, at + m), drop);
                            if (entry is not null) entry.Done.TrySetResult((drop!.Merged!, drop.Recorded!));
                        }
                        catch (Exception ex) { entry?.Done.TrySetException(ex); throw; }
                    }
                    catch (Exception ex) when (!IsCancellation(ex))
                    {
                        errors[i] = at + PointFailure(ex);
                    }
                    finally
                    {
                        prepared.Dispose();
                        netlist.Dispose();
                        slots.Release();
                    }
                    if (countsLeaves) control?.Tick();
                }));
            }
        }
        catch (Exception ex)
        {
            pending = ex;
        }

        // Nothing is left running behind a throw: a point still simulating holds models and threads.
        try { Task.WaitAll([.. running]); }
        catch (AggregateException ae)
        {
            var all = ae.Flatten().InnerExceptions;
            pending ??= all.FirstOrDefault(e => e is OperationCanceledException) ?? all[0];
        }
        if (pending is not null)
        {
            foreach (var nl in nets) nl?.Dispose();
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(pending).Throw();
        }

        // brief-pch-10 R-pch10-4 — the counters, in a note and for a test to read
        if (cache.Count > 0)
        {
            int beams = cache.Values.Select(e => e.Weights).Where(w => w.Length > 0).Distinct().Count();
            Envelope.EnvelopeDropReuse.LastCounters = (cache.Count, reused, beams);
            diagnosticsInto?.AddNoteOnce("envelope-drop-reuse:" + env.Name,
                $"envelope '{env.Name}' over {n} drop(s): the transmit side was solved {cache.Count} time(s)" +
                (beams > 0 ? $" ({beams} distinct beam(s))" : "") + $"; {reused} drop(s) replayed its recorded waves into the receive side alone (exact: the channel is one way).");
        }
        else
        {
            Envelope.EnvelopeDropReuse.LastCounters = (0, 0, 0);
            if (reuse && noReuse is not null && noReuse != "no Propagation Channel")
                diagnosticsInto?.AddNoteOnce("envelope-drop-noreuse:" + env.Name, $"envelope '{env.Name}': every point solved both sides of its channels: {noReuse}.");
        }

        for (int i = 0; i < n; i++)
        {
            if (nets[i] is { } nl) diagnosticsInto?.MergeDiagnosticsFrom(nl);
            if (errors[i] is { } why)
            {
                failedPoints.Add(why);
                diagnosticsInto?.AddWarningOnce($"envelope-point-failed:{why}",
                    $"envelope '{env.Name}' at {why} — that point is NaN; the other points are kept.");
            }
            datasets.Add(points[i]!);
        }
    }

    /// <summary>brief-pch-10 — one transmit side solved: its run's segmentation and, once it has run, its record and recordings.</summary>
    private sealed class ReuseEntry(Envelope.EnvelopeRunner.Prepared prepared, string weights)
    {
        public Envelope.EnvelopeRunner.Prepared Prepared { get; } = prepared;
        public string Weights { get; } = weights;
        public TaskCompletionSource<(Envelope.EnvelopeRunResult Joint, IReadOnlyDictionary<string, Envelope.ChannelRecording>?[] Recordings)> Done { get; }
            = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>brief-pch-10 — the drop's beams taken into its arrays before the reuse key reads their weights, as the envelope engine
    /// takes them (BeamSelection is cached, so the run's own selection finds the same choice).</summary>
    private static void PreselectBeams(ElaboratedNetlist nl)
    {
        if (!nl.Components.Any(c => c.Model is Core.Devices.PropagationChannelModel { HasInstanceEnd: true })) return;
        var src = nl.Components.Select(c => c.Model).OfType<Core.Devices.ModSourceModel>().FirstOrDefault();
        if (src is null) return;
        double bw = nl.Components.Select(c => c.Model).OfType<Core.Devices.ModSourceModel>().SelectMany(m => m.Signal.Carriers)
                      .Select(c => c.Spec.BandwidthHz).DefaultIfEmpty(0).Max();
        AntennaArray.BeamSelection.Apply(nl, src.FcHz, bw, setCarrier: true);
    }

    /// <summary>How many envelope sweep points the last sweep on this thread ran at once. Test-facing: the claim is
    /// that points run side by side, which a timing cannot hold steadily and a count can.</summary>
    [ThreadStatic] internal static int LastEnvelopeConcurrency;

    private static string PointFailure(Exception ex)
        => ex.Message.StartsWith("envelope: ", StringComparison.Ordinal) ? ex.Message[10..] : ex.Message;

    /// <summary>A cancelled run, however it arrives — directly, or from inside the envelope's parallel segments.</summary>
    private static bool IsCancellation(Exception ex)
        => ex is OperationCanceledException
           || ex is AggregateException a && a.Flatten().InnerExceptions.Any(e => e is OperationCanceledException);

    /// <summary>brief-hb-control-loop-cold-start R-hbcl-3 — the note a sweep with an unconverged HB point carries, once.</summary>
    public const string UnconvergedHbPointKey = "sweep-hb-unconverged-nan";

    /// <summary>
    /// brief-hb-control-loop-cold-start R-hbcl-3 — an HB point that did not converge, as a sweep stacks it: <c>Converged</c> (0),
    /// <c>Residual</c>, the tone frequencies, the mixing order, the transient seed's own cubes and metadata as the run wrote them;
    /// every other cube NaN at its shape. The loadpull engine leaves a failed step's spectra out and its readers pick converged steps
    /// by its <c>Converged</c> cube; an HB sweep's measurements read the spectra directly, so here the spectra themselves say it.
    /// </summary>
    internal static DataSet UnconvergedHbPoint(DataSet point)
    {
        var ds = new DataSet();
        foreach (string group in point.Groups)
            foreach (var (name, c) in point.CubesIn(group))
            {
                bool keep = name.StartsWith("__", StringComparison.Ordinal) || name is "Converged" or "Residual" or "ToneFreqs" or "MetaMixOrder"
                            || name.StartsWith("Seed.", StringComparison.Ordinal);
                int n = c.BufferLength;
                ds.AddToGroup(group, name, keep ? c : c.DataKind == DataKind.Complex
                    ? new DataCube([.. c.Axes], Enumerable.Repeat(new Complex(double.NaN, double.NaN), n).ToArray()) { Unit = c.Unit }
                    : new DataCube([.. c.Axes], Enumerable.Repeat(double.NaN, n).ToArray()) { Unit = c.Unit });
            }
        return ds;
    }

    /// <summary>A failed point's stand-in: every cube of a finished point at the same shape, all NaN; metadata kept.</summary>
    private static DataSet NaNLike(DataSet template)
    {
        var ds = new DataSet();
        foreach (var (name, c) in template.Cubes)
        {
            if (name.StartsWith("__", StringComparison.Ordinal)) { ds.Add(name, c); continue; }
            int n = c.BufferLength;
            // A failed point did not converge: 0, as a solve that ran and did not converge says, not NaN.
            if (name == "Converged" && c.DataKind == DataKind.Real)
            {
                ds.Add(name, new DataCube([.. c.Axes], new double[n]) { Unit = c.Unit });
                continue;
            }
            ds.Add(name, c.DataKind == DataKind.Complex
                ? new DataCube([.. c.Axes], Enumerable.Repeat(new Complex(double.NaN, double.NaN), n).ToArray()) { Unit = c.Unit }
                : new DataCube([.. c.Axes], Enumerable.Repeat(double.NaN, n).ToArray()) { Unit = c.Unit });
        }
        return ds;
    }

    /// <summary>A sweep point as a warning names it: <c>Pin = 27.5 dBm</c>, in the unit the sweep was stated in, after the
    /// outer point's own when this sweep is nested.</summary>
    private static string DriveText(string name, double baseValue, string unit, string baseUnit, string? outer)
    {
        double scale = string.IsNullOrEmpty(unit) ? 1.0 : Units.Scale(unit) ?? 1.0;
        string shown = string.IsNullOrEmpty(unit) ? baseUnit : unit;
        string here = string.Create(CultureInfo.InvariantCulture, $"{name} = {baseValue / scale:G6}") + (shown.Length > 0 ? $" {shown}" : "");
        return outer is null ? here : $"{outer}, {here}";
    }

    /// <summary>
    /// Pads ragged per-frequency loadpull cubes to a uniform shape so they stack. For each (non-metadata)
    /// cube present in every dataset with a consistent rank, computes the per-axis maximum length across
    /// datasets and rebuilds any shorter cube at that shape, filling the new cells (and extended index
    /// axes) with NaN. Cubes already uniform — and the common non-loadpull case — pass through unchanged.
    /// </summary>
    private static List<DataSet> PadRaggedGridsToCommon(List<DataSet> datasets)
    {
        if (datasets.Count < 2) return datasets;

        var targets = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var key in datasets[0].Cubes.Keys)
        {
            if (key.StartsWith("__", StringComparison.Ordinal)) continue;   // metadata: never padded
            var c0 = datasets[0][key];
            var max = new int[c0.Rank];
            for (int d = 0; d < c0.Rank; d++) max[d] = c0.Axes[d].Length;

            bool ragged = false, ok = true;
            for (int n = 1; n < datasets.Count && ok; n++)
            {
                if (!datasets[n].Contains(key)) { ok = false; break; }      // missing cube — let stack report it
                var cn = datasets[n][key];
                if (cn.Rank != c0.Rank) { ok = false; break; }
                for (int d = 0; d < c0.Rank; d++)
                {
                    if (cn.Axes[d].Length != max[d]) ragged = true;
                    if (cn.Axes[d].Length > max[d]) max[d] = cn.Axes[d].Length;
                }
            }
            if (ok && ragged) targets[key] = max;
        }
        if (targets.Count == 0) return datasets;   // nothing ragged

        var result = new List<DataSet>(datasets.Count);
        foreach (var ds in datasets)
        {
            var nds = new DataSet();
            foreach (var (name, cube) in ds.Cubes)
                nds.Add(name, targets.TryGetValue(name, out var tgt) ? PadCubeTo(cube, tgt) : cube);
            result.Add(nds);
        }
        return result;
    }

    /// <summary>Rebuilds <paramref name="src"/> at <paramref name="target"/> per-axis lengths, copying
    /// existing elements into their row-major positions and filling the remainder with NaN. Index-like
    /// padded axis slots take their position as value.</summary>
    private static DataCube PadCubeTo(DataCube src, int[] target)
    {
        int rank = src.Rank;
        bool needs = false;
        for (int d = 0; d < rank; d++) if (src.Axes[d].Length != target[d]) { needs = true; break; }
        if (!needs) return src;

        var axes = new Axis[rank];
        for (int d = 0; d < rank; d++)
        {
            var a = src.Axes[d];
            if (a.Length == target[d]) { axes[d] = a; continue; }
            var vals = new double[target[d]];
            for (int i = 0; i < target[d]; i++) vals[i] = i < a.Length ? a.Values[i] : i;
            axes[d] = new Axis(a.Name, vals, a.Unit);
        }

        var srcLen = new int[rank];
        for (int d = 0; d < rank; d++) srcLen[d] = src.Axes[d].Length;
        var tStride = new int[rank];
        tStride[rank - 1] = 1;
        for (int d = rank - 2; d >= 0; d--) tStride[d] = tStride[d + 1] * target[d + 1];
        int total = 1; for (int d = 0; d < rank; d++) total *= target[d];
        int srcTotal = 1; for (int d = 0; d < rank; d++) srcTotal *= srcLen[d];

        // Map source flat index → target flat index (same axis order, larger lengths).
        int TargetIndex(int s)
        {
            int t = 0, rem = s;
            for (int d = 0; d < rank; d++)
            {
                int stride = 1; for (int e = d + 1; e < rank; e++) stride *= srcLen[e];
                int idx = rem / stride; rem %= stride;
                t += idx * tStride[d];
            }
            return t;
        }

        if (src.DataKind == DataKind.Complex)
        {
            var sd = src.ComplexValues;
            var td = new Complex[total];
            var nan = new Complex(double.NaN, double.NaN);
            for (int i = 0; i < total; i++) td[i] = nan;
            for (int s = 0; s < srcTotal; s++) td[TargetIndex(s)] = sd[s];
            return new DataCube(axes, td) { Unit = src.Unit };
        }
        else
        {
            var sd = src.RealValues;
            var td = new double[total];
            for (int i = 0; i < total; i++) td[i] = double.NaN;
            for (int s = 0; s < srcTotal; s++) td[TargetIndex(s)] = sd[s];
            return new DataCube(axes, td) { Unit = src.Unit };
        }
    }

    /// <summary>
    /// Builds a "freq" (Hz) sweep axis from the per-point <c>__Freq</c> tone carriers when this is a
    /// loadpull frequency sweep — i.e. EVERY per-point DataSet carries <c>__Freq</c> and the tone value
    /// actually varies across points. Returns false otherwise (caller uses the variable-named axis: a
    /// non-tone sweep of a loadpull, e.g. a bias sweep, correctly stays single-frequency).
    /// </summary>
    private static bool TryBuildToneFreqAxis(List<DataSet> datasets, out Axis axis)
    {
        axis = null!;
        if (datasets.Count == 0) return false;
        var freqs = new double[datasets.Count];
        for (int i = 0; i < datasets.Count; i++)
        {
            if (!datasets[i].Contains("__Freq")) return false;
            var vals = datasets[i]["__Freq"].RealValues;
            if (vals.Length == 0) return false;
            freqs[i] = vals[0];
        }
        bool varies = false;
        for (int i = 1; i < freqs.Length; i++)
            if (System.Math.Abs(freqs[i] - freqs[0]) > 1e-3) { varies = true; break; }
        if (!varies) return false;
        axis = new Axis("freq", freqs, "Hz");
        return true;
    }

    // ── Inner dispatch ────────────────────────────────────────────────────────

    /// <summary>
    /// The start for the next HB point of a sweep: the last converged spectrum moved along the line through the last two
    /// (a secant predictor), or the last one alone when there is only one, or when the next step goes the other way or is
    /// more than twice as long. The answer moves smoothly along a sweep, so the extrapolated spectrum is much nearer it than
    /// its neighbour is, most of all where the answer moves fastest, such as the onset of gate conduction in a power sweep.
    /// Where it is the worse start the solve's own line search and drive stepping still apply.
    /// </summary>
    internal static Complex[,]? Predict(Complex[,]? seed, double seedAt, Complex[,]? before, double beforeAt, double at)
    {
        if (seed is null || before is null || before.GetLength(0) != seed.GetLength(0) || before.GetLength(1) != seed.GetLength(1))
            return seed;
        double r = (at - seedAt) / (seedAt - beforeAt);
        if (!double.IsFinite(r) || r <= 0 || r > 2) return seed;
        var v = new Complex[seed.GetLength(0), seed.GetLength(1)];
        for (int n = 0; n < v.GetLength(0); n++)
            for (int k = 0; k < v.GetLength(1); k++)
                v[n, k] = seed[n, k] + r * (seed[n, k] - before[n, k]);
        return v;
    }

    private static DataSet RunInner(
        Analysis inner,
        Library lib,
        TestBench tb,
        ElaboratedNetlist netlist,
        AnalysisSettings? settings,
        string? baseDirectory,
        OutputWriteState writeState,
        Complex[,]? hbWarmStart,
        out Complex[,]? hbConvergedSeed,
        RunControl? control = null,
        HarmonicBalance.HbSmallSignalCache? wspCache = null,
        Func<Analysis, ElaboratedNetlist, RunControl?, DataSet>? runOtherInner = null,
        Complex[,]? hbPredicted = null)
    {
        // brief VCK-3 R-vck3-1 — a Solver the analysis type cannot use is refused by name, never run native
        if (Analysis.SolverRefusal(inner) is { } badSolver) throw new InvalidOperationException(badSolver);
        // Only an HB inner produces a chainable seed — at ANY tone count since HB-P3 M3; every other
        // inner leaves it null so the sweep does not warm-start across it (continuation is
        // innermost-axis only — §11). The seed is whatever shape that run's interface has
        // (<c>[N, K+1]</c> single-tone, <c>[N, M]</c> on a mixing lattice) and the engine that
        // receives it checks its own shape, so nothing here has to know which.
        hbConvergedSeed = null;

        switch (inner)
        {
            // brief VCK-5 — a point solved by VACASK is one VACASK process on this point's netlist; it chains no seed
            case HarmonicBalanceAnalysis vhb when Analysis.SolverOf(vhb) == Analysis.SolverVacask:
                return Vacask.VacaskRunner.RunHb(vhb, netlist, settings, control);

            case OscillatorAnalysis vosc when Analysis.SolverOf(vosc) == Analysis.SolverVacask:
                return Vacask.VacaskRunner.RunOsc(vosc, netlist, settings, control);

            case HarmonicBalanceAnalysis hba:
            {
                var p  = HbEngine.Resolve(hba, netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit);
                var rr = new HbEngine(netlist, tb, settings, wspCache, lib, baseDirectory, control)
                         { WarmStartCandidate = ReferenceEquals(hbPredicted, hbWarmStart) ? null : hbPredicted }
                         .Run(p, hbWarmStart);
                // Chain this point's converged spectrum into the next point's seed. A non-converged
                // point resets the chain — design §11.1's rule, kept for every tone count: with the
                // line search in, non-convergence is rare, and the reset is the belt to its braces.
                hbConvergedSeed = rr.Converged ? rr.InterfaceV : null;
                if (!rr.Converged)
                {
                    netlist.AddNoteOnce(UnconvergedHbPointKey,
                        "HB: a sweep point that did not converge is reported with Converged 0 and its residual, and its voltages, " +
                        "currents and every measurement read from them are NaN there: the last iterate is not a solution.");
                    return UnconvergedHbPoint(rr.DataSet);
                }
                return rr.DataSet;
            }

            // Brief NZ-9: the oscillator at this point. Swept over a tuning variable, its Fosc is the tuning curve.
            case OscillatorAnalysis osa:
            {
                var op = OscEngine.Resolve(osa, netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit);
                return OscEngine.Run(netlist, tb, op, settings, lib, baseDirectory, control).Data;
            }

            // brief-trn-1: the transient run at this point. The output grid is the directive's, so every point stacks; a swept
            // Stop or Step changes the grid's length and is refused by the stacking as any shape change is.
            //
            // SaveSteps=yes: the accepted steps are the adaptive stepper's own, a different count at every point, so they cannot
            // stack — kept, they failed the whole sweep after its last point. Dropped here, with a note.
            case TransientAnalysis tra:
            {
                var ds = Transient.TransientRunner.Run(Transient.TransientRunner.Resolve(tra, netlist.ResolvedGlobals), netlist, settings, control);
                if (ds.RemoveFromGroup(DataSet.DefaultGroup, "Steps.time") | ds.RemoveFromGroup(DataSet.DefaultGroup, "Steps.V"))
                    netlist.AddNoteOnce("tran-sweep-steps:" + tra.Name,
                        $"transient '{tra.Name}': SaveSteps keeps no accepted steps under a parametric sweep — each point takes a different number of them; the output grid is swept as usual.");
                return ds;
            }

            // docs/design/dpd.md §7 - the predistorter learned again at this point: every elaboration reads the testbench while it holds this
            // point's value. Its notes go to the point's netlist, which is merged into the caller's.
            case DpdAnalysis dpa:
            {
                object gate = new();
                ElaboratedNetlist Fresh() { lock (gate) return new Elaborator(lib) { BaseDirectory = baseDirectory }.Elaborate(tb); }
                string at = netlist.WireThermal?.Drive is { Length: > 0 } drive ? drive + ": " : "";
                return Dpd.DpdRunner.Run(dpa, Dpd.DpdRunner.EnvelopeFor(dpa, tb), Fresh, control,
                                         m => netlist.AddNoteOnce("dpd-note:" + at + m, at + m));
            }

            // brief VCK-3 R-vck3-5 — a point solved by VACASK is one VACASK process, this point's netlist (and so this point's
            // override of the sweep variable) written as its own deck
            case AcAnalysis nac when Analysis.SolverOf(nac) == Analysis.SolverNgspice:
                return Transient.NgspiceRunner.RunAc(nac, netlist, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "");

            case SParameterAnalysis nsp when Analysis.SolverOf(nsp) == Analysis.SolverNgspice:
                return Transient.NgspiceRunner.RunSParam(nsp, netlist, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "");

            case DcAnalysis ndc when Analysis.SolverOf(ndc) == Analysis.SolverNgspice:
                return Transient.NgspiceRunner.RunDc(ndc, netlist, settings?.OutputDirectory, control, settings?.BenchName ?? "", settings?.ProgramVersion ?? "");

            case AcAnalysis aca when Analysis.SolverOf(aca) == Analysis.SolverVacask:
                return Vacask.VacaskRunner.RunAc(aca, netlist, settings, control);

            case SParameterAnalysis spa when Analysis.SolverOf(spa) == Analysis.SolverVacask:
                return Vacask.VacaskRunner.RunSParam(spa, netlist, settings, control);

            case DcAnalysis dca when Analysis.SolverOf(dca) == Analysis.SolverVacask:
                return Vacask.VacaskRunner.RunDc(dca, netlist, settings, control);

            // brief VCK-4 — the AC analysis at this point's netlist
            case AcAnalysis aca:
                return SParameterEngine.RunAc(netlist, aca.Expand(netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit), aca.Name, settings, control);

            case SParameterAnalysis spa:
                return RunSParam(spa, lib, tb, netlist, settings, baseDirectory, control);

            case DcAnalysis dca:
                return RunDc(dca, netlist, settings);

            case ParametricSweepAnalysis psa:
                // Recursive: outer override already injected in tb.GlobalVariables.
                // This call re-elaborates for each of its own sweep values on top of that.
                // Same writeState threads down so a nested sweep truncates the OutputGrid only once.
                // This point's own netlist collects the nested sweep's diagnostics, and is itself
                // merged into the caller's the moment RunInner returns — so a message raised three
                // levels down arrives once at the top, deduped by the same key the whole way up.
                return Run(psa, lib, tb, settings, baseDirectory, writeState, control, wspCache,
                           diagnosticsInto: netlist, runOtherInner);

            case LoadpullAnalysis lpa:
            {
                // Loadpull owns its own Γ-grid × Pin sweep; here it runs once at this point's resolved
                // tone (LoadpullEngine.Resolve reads the swept tone via var-unit-wins). Enrich per point
                // so every freq slice carries the canonical display metrics before stacking.
                var lp = LoadpullEngine.Resolve(lpa, netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit);
                return RfCore.Loadpull.LoadpullPostProcessor.Enrich(new LoadpullEngine(netlist, tb, settings, lib, baseDirectory).Run(lp, control));
            }

            case LoadpullPursuitAnalysis lppa:
            {
                // Pursuit runs the full MXP/MXE search + (optional) follow-on at this point's resolved
                // tone (Resolve reads the swept tone via var-unit-wins). The result DataSet carries __Freq,
                // so a freq sweep stacks the MXP/MXE optima into per-frequency trends; the LP_-prefixed
                // follow-on cubes stack when their per-freq grid shapes match.
                var pp = LoadpullPursuitEngine.Resolve(lppa, netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit);
                // OutputGrid .gam: the FIRST pursuit write across the whole (possibly nested) sweep truncates
                // the file; every later write appends a freq-tagged block. This produces one multi-frequency
                // file (ragged per-freq grids are independent blocks) and survives nested sweeps without
                // re-truncating per outer point. The non-swept path (SchematicRunService) writes a single
                // block (append=false, its own truncate).
                bool hasOutput = !string.IsNullOrEmpty(pp.OutputGridPath);
                bool append    = hasOutput && writeState.FirstGamWriteDone;
                if (hasOutput) writeState.FirstGamWriteDone = true;
                return new LoadpullPursuitEngine(new LoadpullEngine(netlist, tb, settings, lib, baseDirectory))
                    .Run(pp, appendOutputBlock: append, control: control);
            }

            default:
                if (runOtherInner is not null) return runOtherInner(inner, netlist, control);
                throw new NotSupportedException(
                    $"ParametricSweepEngine: inner analysis type " +
                    $"'{inner.GetType().Name}' is not supported. " +
                    $"Supported: HarmonicBalanceAnalysis, OscillatorAnalysis, SParameterAnalysis, AcAnalysis, DcAnalysis, " +
                    $"ParametricSweepAnalysis, LoadpullAnalysis, LoadpullPursuitAnalysis, DpdAnalysis.");
        }
    }

    // ── Per-inner-type helpers ────────────────────────────────────────────────

    private static DataSet RunSParam(
        SParameterAnalysis spa,
        Library            lib,
        TestBench          tb,
        ElaboratedNetlist  netlist,
        AnalysisSettings?  settings,
        string?            baseDirectory,
        RunControl?        control = null)
    {
        var freqs = spa.Expand(netlist.ResolvedGlobals, netlist.GlobalsWithExplicitUnit);
        // The frequency-parallel overload (SP-P3). It elaborates its extra copies from THIS point's
        // TestBench, which still carries the sweep-variable override — the sweep restores that only
        // after RunInner has returned — so every chunk runs the same circuit this point is about.
        // A short inner grid falls back to serial on its own, which is what an outer sweep over a
        // handful of frequencies gets.
        // The margin threshold is the INNER analysis' own key, so it is applied per point rather
        // than left on whatever settings the sweep was started with (WSP-9 R-wsp9-3).
        var withMargin = (settings ?? AnalysisSettings.Default)
            .WithMarginThreshold(Analysis.ParseMarginThresholdDb(spa.MarginThresholdExpr))
            .WithNoiseOf(spa);
        // NDF= is the inner analysis' own key too, and for the same reason: the passive netlist is
        // built from THIS point's TestBench, so a swept variable that also scales the passivation
        // is honoured per point rather than frozen at the sweep's first (brief-wsprobe-6 R-wsp6-4).
        NdfRequest? ndf = null;
        if (Analysis.ParseNdf(spa.NdfExpr))
        {
            var vars = NdfPassivation.ParseList(spa.PassiveVarsExpr);
            var pars = NdfPassivation.ParseList(spa.PassiveParamsExpr);
            ndf = new NdfRequest
            {
                PassiveVars    = vars,
                PassiveParams  = pars,
                PassiveNetlist = () => NdfPassivation.BuildPassiveNetlist(lib, tb, baseDirectory, vars, pars),
            };
        }
        return SParameterEngine.Run(netlist, lib, tb, baseDirectory, freqs, withMargin, control, ndf: ndf);
    }

    private static DataSet RunDc(
        DcAnalysis        _,
        ElaboratedNetlist netlist,
        AnalysisSettings? settings)
    {
        var result = NonlinearDcEngine.Run(netlist, settings);
        return DcResultPacker.Pack(result, netlist);
    }
}
