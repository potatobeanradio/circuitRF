// ================================================================
//  DataSet.cs  —  Named collection of DataCubes
//
//  The container a run returns.  Holds many DataCubes of mixed kind
//  (Complex and Real) keyed by name.  Also provides the convenience
//  network-parameter accessors S(), Y(), Z() that speak the user's
//  language (port numbers, the way RF engineers think).
//
//  Contract: src/Core/Data/CLAUDE.md (circuitRF repo)
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NumFlat;
using RfCore.Data;

namespace RfCore.Data
{
    /// <summary>
    /// Named collection of <see cref="DataCube"/>s returned by a single analysis run.
    /// Mixed kinds (Complex / Real) coexist — one DataSet holds both S-param cubes
    /// and derived real measurements (PAE, Gain, …).
    /// <para>
    /// A DataSet is an ordered map of group-name → (cube-name → cube).  The default
    /// group <c>""</c> is used by <see cref="Add"/> and all legacy bare-name lookups.
    /// Named groups (e.g. <c>"HB1"</c>, <c>"SP1"</c>, <c>"measurements"</c>) are used
    /// when aggregating multiple analyses into one run-result DataSet.
    /// </para>
    /// </summary>
    public sealed class DataSet
    {
        private readonly List<string> _groupOrder = new();
        private readonly Dictionary<string, Dictionary<string, DataCube>> _groups =
            new(StringComparer.Ordinal);

        /// <summary>The name of the unnamed default group used by <see cref="Add"/>.</summary>
        public const string DefaultGroup = "";

        /// <summary>The group name holding post-run measurement cubes; bare-resolvable like the default group.</summary>
        public const string MeasurementsGroup = "measurements";

        // ── Group management ──────────────────────────────────────────────────

        private Dictionary<string, DataCube> GetOrCreateGroup(string group)
        {
            if (!_groups.TryGetValue(group, out var d))
            {
                d = new Dictionary<string, DataCube>(StringComparer.Ordinal);
                _groups[group] = d;
                _groupOrder.Add(group);
            }
            return d;
        }

        /// <summary>
        /// Pre-registers a group so its order is preserved even before any cubes are added.
        /// Called by <see cref="RfCore.Export.NpyReader"/> to restore serialized group order.
        /// </summary>
        internal void RegisterGroup(string group)
        {
            if (!_groups.ContainsKey(group))
            {
                _groups[group] = new Dictionary<string, DataCube>(StringComparer.Ordinal);
                _groupOrder.Add(group);
            }
        }

        // ── Cube registration ─────────────────────────────────────────────────

        /// <summary>Add a cube to the default group.</summary>
        public void Add(string name, DataCube cube)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Cube name must be non-empty.");
            GetOrCreateGroup(DefaultGroup)[name] = cube;
        }

        /// <summary>Add a cube to a named group, creating the group on first use.</summary>
        public void AddToGroup(string group, string name, DataCube cube)
        {
            if (group is null) throw new ArgumentNullException(nameof(group));
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Cube name must be non-empty.");
            GetOrCreateGroup(group)[name] = cube;
        }

        /// <summary>Copy <paramref name="group"/> from <paramref name="source"/> as it stands — every cube under its own
        /// name, the cubes shared, not cloned — creating the group here if needed. For carrying a group another run
        /// already assembled (a run's evaluated measurements into an export), never for assembling one.</summary>
        public void CopyGroupFrom(DataSet source, string group)
        {
            ArgumentNullException.ThrowIfNull(source);
            var target = GetOrCreateGroup(group);
            foreach (var (name, cube) in source.CubesIn(group)) target[name] = cube;
        }

        /// <summary>Remove a cube from a group (default group when omitted). Returns true if removed.
        /// Used by post-processing/normalization passes that rename cubes (add-new then drop-old).</summary>
        public bool RemoveFromGroup(string group, string name)
            => _groups.TryGetValue(group ?? DefaultGroup, out var g) && g.Remove(name);

        // ── Lookup ────────────────────────────────────────────────────────────

        /// <summary>
        /// Look up a cube by name or qualified <c>Group.Cube</c> spec.
        /// <list type="bullet">
        ///   <item>Bare name — resolves in the default group or the measurements group
        ///   (<c>"measurements"</c>); analysis cubes require qualification as
        ///   <c>Analysis.Cube</c> (e.g. <c>HB1.V</c>).</item>
        ///   <item>Qualified <c>Group.Cube</c> — splits at the first dot; if the group exists,
        ///   returns its cube (throws if the cube is absent in that group); otherwise falls back
        ///   to bare-resolving the whole spec (handles default-group cubes whose names contain dots).</item>
        /// </list>
        /// </summary>
        public DataCube this[string spec] => Resolve(spec);

        /// <summary>
        /// Set by a display when it loads a source (issue 66). When this DataSet holds no analysis group of its own — a
        /// CLI run verb's <c>-o</c> writes one analysis's cubes ungrouped, where Simulate groups them under the analysis's
        /// name — a qualified <c>Analysis.Cube</c> whose group is absent resolves as the bare <c>Cube</c>, so a display
        /// made from a Simulate result reads a CLI result of the same bench. Such a file holds one analysis, so the
        /// binding is unambiguous; a DataSet with any analysis group of its own never takes it.
        /// </summary>
        public bool BindsAnalysisNamesToFlatCubes { get; set; }

        /// <summary>Returns <c>true</c> when <see cref="this[string]"/> would succeed.</summary>
        public bool Contains(string spec)
        {
            try { Resolve(spec); return true; }
            catch (KeyNotFoundException) { return false; }
        }

        private DataCube Resolve(string spec)
        {
            int dot = spec.IndexOf('.');
            if (dot < 0)
                return BareResolve(spec);

            string group = spec[..dot];
            string cube  = spec[(dot + 1)..];
            if (_groups.TryGetValue(group, out var groupCubes))
            {
                if (groupCubes.TryGetValue(cube, out var c)) return c;
                throw new KeyNotFoundException(
                    $"Group '{group}' has no cube named '{cube}' in this DataSet.");
            }
            // Group not found — fall back to bare-resolving the whole spec so that
            // default-group cubes literally named "a.b" still resolve.
            if (BindsToFlatCubes
                && _groups.TryGetValue(DefaultGroup, out var flat) && !flat.ContainsKey(spec) && flat.TryGetValue(cube, out var bare))
                return bare;
            return BareResolve(spec);
        }

        /// <summary>
        /// The group a cube named <paramref name="spec"/> is read from: its own prefix, or <see cref="DefaultGroup"/>
        /// when it has none or binds to this source's flat cubes (<see cref="BindsAnalysisNamesToFlatCubes"/>).
        /// </summary>
        public string GroupOf(string spec)
        {
            int dot = spec.IndexOf('.');
            if (dot < 0) return DefaultGroup;
            string group = spec[..dot];
            return !_groups.ContainsKey(group) && BindsToFlatCubes ? DefaultGroup : group;
        }

        private bool BindsToFlatCubes => BindsAnalysisNamesToFlatCubes && !HasAnalysisGroup();

        private bool HasAnalysisGroup()
            => _groupOrder.Any(g => g != DefaultGroup && g != MeasurementsGroup && _groups[g].Count > 0);

        private DataCube BareResolve(string name)
        {
            // 1. Default group (flat / Touchstone sources).
            if (_groups.TryGetValue(DefaultGroup, out var dg) && dg.TryGetValue(name, out var c1))
                return c1;

            // 2. Measurements group — bare measurement access (names cannot contain '.').
            if (_groups.TryGetValue(MeasurementsGroup, out var mg) && mg.TryGetValue(name, out var c2))
                return c2;

            // Analysis cubes are reachable only by qualification (Analysis.Cube).
            var populated = _groupOrder.Where(g => _groups[g].Count > 0).ToList();
            if (populated.Count > 0)
                throw new KeyNotFoundException(
                    $"No cube named '{name}' in the default or measurements group. " +
                    $"Groups present: [{string.Join(", ", populated)}]. " +
                    $"Qualify analysis cubes as 'Analysis.Cube' (e.g. 'HB1.V').");

            throw new KeyNotFoundException($"No cube named '{name}' — DataSet is empty.");
        }

        // ── Group API ─────────────────────────────────────────────────────────

        /// <summary>Ordered list of group names that contain at least one cube.</summary>
        public IReadOnlyList<string> Groups =>
            _groupOrder.Where(g => _groups[g].Count > 0).ToList();

        /// <summary>Returns <c>true</c> when the named group exists (regardless of cube count).</summary>
        public bool ContainsGroup(string group) => _groups.ContainsKey(group);

        /// <summary>Returns the cube map for a named group.</summary>
        /// <exception cref="KeyNotFoundException">If the group does not exist.</exception>
        public IReadOnlyDictionary<string, DataCube> CubesIn(string group)
        {
            if (_groups.TryGetValue(group, out var d)) return d;
            throw new KeyNotFoundException($"No group named '{group}' in this DataSet.");
        }

        /// <summary>
        /// The default group's cube map.  Returns an empty dictionary for a purely-grouped
        /// DataSet (one that was built exclusively via <see cref="AddToGroup"/>).
        /// Legacy bare consumers in the engine and UI read this property.
        /// </summary>
        public IReadOnlyDictionary<string, DataCube> Cubes =>
            _groups.TryGetValue(DefaultGroup, out var dg)
                ? (IReadOnlyDictionary<string, DataCube>)dg
                : new Dictionary<string, DataCube>();

        // ── Sweep stacking ────────────────────────────────────────────────────

        /// <summary>
        /// Stack multiple DataSets along a new prepended axis.
        /// Every cube present in all DataSets is stacked; any cube missing from a DataSet
        /// causes an exception.  Call with a sweep axis whose length equals datasets.Count.
        /// Operates on the default group only — engine sweep DataSets are always flat.
        /// </summary>
        public static DataSet StackSweepAxis(Axis sweepAxis, IReadOnlyList<DataSet> datasets)
        {
            if (datasets.Count == 0)
                throw new ArgumentException("At least one DataSet is required.", nameof(datasets));

            var result = new DataSet();
            foreach (var key in datasets[0].Cubes.Keys)
            {
                // Metadata cubes (e.g. __LabeledNodes) are sweep-invariant — pass through, do NOT stack.
                if (key.StartsWith("__", StringComparison.Ordinal))
                {
                    result.Add(key, datasets[0][key]);
                    continue;
                }
                var cubes = new DataCube[datasets.Count];
                for (int n = 0; n < datasets.Count; n++)
                    cubes[n] = datasets[n][key];
                // A swept switch can change which device ports exist (brief-modelcomposer-21): the branch axis is then
                // aligned by label rather than refused.
                result.Add(key, DataCube.PrependAxis(sweepAxis, DataCube.AlignLabelledAxes(cubes)));
            }
            return result;
        }

        // ── Network-parameter convenience accessors ───────────────────────────
        //
        //  S(i,j), Y(i,j), Z(i,j) address the cube by user port numbers.
        //  Port numbers are 1-based (S(2,1) = S21), matching Touchstone /
        //  splotRF convention.  The cube must have axes named "freq", "i", "j"
        //  and index axes store 1-based port numbers in their Values arrays.

        /// <summary>S(i,j) trace over frequency. i = response port, j = drive port (1-based).</summary>
        public DataCube S(int i, int j) => ParameterTrace("S", i, j);

        /// <summary>Y(i,j) trace over frequency.</summary>
        public DataCube Y(int i, int j) => ParameterTrace("Y", i, j);

        /// <summary>Z(i,j) trace over frequency.</summary>
        public DataCube Z(int i, int j) => ParameterTrace("Z", i, j);

        /// <summary>The (i, j) trace of any cube with port axes <c>i</c> and <c>j</c> (a TRL fixture's <c>SA</c>), by 1-based
        /// port number, every other axis kept — as <see cref="S"/> reads <c>S</c>.</summary>
        public DataCube PortTrace(string cubeName, int i, int j) => ParameterTrace(cubeName, i, j);

        /// <summary>Whether <paramref name="cubeName"/> is a cube with both port axes, <c>i</c> and <c>j</c>.</summary>
        public bool HasPortAxes(string cubeName)
            => Contains(cubeName) && this[cubeName].Axes.Any(a => a.Name == "i") && this[cubeName].Axes.Any(a => a.Name == "j");

        private DataCube ParameterTrace(string cubeName, int i, int j)
        {
            var cube     = this[cubeName];
            int iAxisDim = FindAxisDim(cube, "i");
            int jAxisDim = FindAxisDim(cube, "j");

            int iIdx = PortIndex(cube.Axes[iAxisDim], i, cubeName, "i");
            int jIdx = PortIndex(cube.Axes[jAxisDim], j, cubeName, "j");

            // Build slice args: pin i and j, keep all other axes (freq, sweep, …)
            var args = new object[cube.Rank];
            for (int d = 0; d < cube.Rank; d++)
            {
                if      (d == iAxisDim) args[d] = iIdx;
                else if (d == jAxisDim) args[d] = jIdx;
                else                    args[d] = (..);
            }
            return (DataCube)cube.Slice(args);
        }

        private static int FindAxisDim(DataCube cube, string name)
        {
            for (int d = 0; d < cube.Rank; d++)
                if (cube.Axes[d].Name == name) return d;
            throw new InvalidOperationException(
                $"Parameter cube does not have an axis named '{name}'.");
        }

        private static int PortIndex(Axis axis, int portNumber, string cubeName, string axisName)
        {
            for (int k = 0; k < axis.Values.Length; k++)
                if ((int)Math.Round(axis.Values[k]) == portNumber) return k;
            throw new ArgumentException(
                $"Port {portNumber} not found on axis '{axisName}' of cube '{cubeName}' " +
                $"(the result's ports are {string.Join(", ", axis.Values.Select(v => (int)Math.Round(v)))}).");
        }

        // ── Node-voltage / branch-current accessors ───────────────────────────

        /// <summary>
        /// V(nodeName, …)  — node voltage trace.
        /// Pins the node axis by name; remaining args address (harmonic, sweep, …) positionally.
        /// </summary>
        public DataCube V(string nodeName, params object[] remainingArgs) =>
            NodeTrace("V", "node", nodeName, remainingArgs);

        /// <summary>
        /// I(branchName, …)  — branch current trace (unified I cube, branch axis).
        /// </summary>
        public DataCube I(string branchName, params object[] remainingArgs) =>
            NodeTrace("I", "branch", branchName, remainingArgs);

        private DataCube NodeTrace(string cubeName, string nodeAxisName,
                                   string nodeLabel, object[] remainingArgs)
        {
            var cube    = this[cubeName];
            int nodeDim = FindAxisDim(cube, nodeAxisName);
            int nodeIdx = LabelIndex(cube.Axes[nodeDim], nodeLabel, cubeName, nodeAxisName);

            if (remainingArgs.Length != cube.Rank - 1)
                throw new ArgumentException(
                    $"Expected {cube.Rank - 1} positional args after node name, got {remainingArgs.Length}.");

            var args   = new object[cube.Rank];
            int argPos = 0;
            for (int d = 0; d < cube.Rank; d++)
            {
                if (d == nodeDim) args[d] = nodeIdx;
                else               args[d] = remainingArgs[argPos++];
            }
            return (DataCube)cube.Slice(args);
        }

        private static int LabelIndex(Axis axis, string label, string cubeName, string axisName)
        {
            if (axis.Labels is null)
                throw new InvalidOperationException(
                    $"Axis '{axisName}' of cube '{cubeName}' has no string labels — " +
                    $"cannot resolve name '{label}'. " +
                    "Only node/branch axes built with Axis.Labels support name lookup.");

            for (int k = 0; k < axis.Labels.Length; k++)
                if (axis.Labels[k] == label) return k;

            throw new ArgumentException(
                $"Node/branch name '{label}' not found on axis '{axisName}' of cube '{cubeName}'. " +
                $"Available: [{string.Join(", ", axis.Labels)}]");
        }
    }

    // ================================================================
    //  Z0Kind  —  classification of a Z0 cube's uniformity and kind
    // ================================================================

    /// <summary>
    /// Classification of the per-port reference impedances stored in a <c>Z0</c> cube.
    /// Used by the Data Display indicator to decide which badge (if any) to show.
    /// </summary>
    public enum Z0Kind
    {
        /// <summary>All ports share the same real-valued reference impedance (e.g. 50 Ω).</summary>
        UniformReal,
        /// <summary>All ports share the same complex reference impedance (e.g. 75−j10 Ω).</summary>
        UniformComplex,
        /// <summary>Ports have different reference impedances.</summary>
        NonUniform,
    }

    // ================================================================
    //  DataSetBuilder  —  helpers for S-parameter DataSet ↔ SNP
    // ================================================================

    public static class DataSetBuilder
    {
        private const double Z0UniformTol = 1e-9;   // 1 nΩ — negligible for any RF work

        /// <summary>
        /// Build a 1-axis Complex DataCube representing per-port reference impedances.
        /// Axis name "port", unit "port", 1-based port numbers; values are complex ohms.
        /// </summary>
        public static DataCube BuildZ0Cube(Complex[] z0PerPort)
        {
            int n        = z0PerPort.Length;
            var portVals = new double[n];
            for (int p = 0; p < n; p++) portVals[p] = p + 1;
            return new DataCube(new[] { new Axis("port", portVals, "port") }, z0PerPort);
        }

        /// <summary>
        /// The same cube with every port axis (<c>i</c>, <c>j</c>, <c>port</c>) carrying
        /// <paramref name="portNumbers"/> as its coordinates instead of 1…N (DFR27-2 R-dfr27-2-1).
        /// A circuit's Terms numbered 1, 2, 9, 10 give a 4×4 matrix whose ports ARE 1, 2, 9, 10 —
        /// writing 1…4 renumbered them, so <c>S(4,3)</c> silently meant Terms 10 and 9. Values and
        /// every other axis are untouched; the numbers must be in the matrix's own row order.
        /// </summary>
        public static DataCube WithPortNumbers(DataCube cube, IReadOnlyList<int> portNumbers)
        {
            var vals = portNumbers.Select(n => (double)n).ToArray();
            var axes = cube.Axes.Select(a => a.Name is "i" or "j" or "port" && a.Length == vals.Length
                ? new Axis(a.Name, vals, a.Unit) : a).ToArray();
            var renumbered = cube.DataKind == DataKind.Complex
                ? new DataCube(axes, cube.ComplexValues) : new DataCube(axes, cube.RealValues);
            renumbered.Unit = cube.Unit;
            return renumbered;
        }

        /// <summary>
        /// The ports a network-parameter cube's row axis is missing from 1…max, ascending — empty
        /// when they are contiguous from 1, which is the only shape Touchstone can say. Touchstone
        /// numbers its ports by POSITION, so writing a result whose Terms are 1, 2, 9, 10 as a
        /// <c>.s4p</c> would renumber 9 and 10 to 3 and 4 in silence (DFR27-2 R-dfr27-2-3).
        /// </summary>
        public static int[] MissingPortNumbers(DataCube cube)
        {
            var axis = cube.Axes.FirstOrDefault(a => a.Name == "i")
                    ?? cube.Axes.FirstOrDefault(a => a.Name == "port");
            if (axis is null || axis.Length == 0) return [];
            var present = axis.Values.Select(v => (int)Math.Round(v)).ToHashSet();
            int max = present.Max();
            return Enumerable.Range(1, Math.Max(0, max)).Where(n => !present.Contains(n)).ToArray();
        }

        /// <summary>The refusal every Touchstone writer gives for a gapped result, worded once so the
        /// CLI, the Data Display's export and the file writer cannot disagree.</summary>
        public static string GappedPortsRefusal(DataCube cube)
        {
            var axis = cube.Axes.FirstOrDefault(a => a.Name == "i") ?? cube.Axes.First(a => a.Name == "port");
            var present = axis.Values.Select(v => (int)Math.Round(v)).ToArray();
            var missing = MissingPortNumbers(cube);
            return $"Cannot write Touchstone: the result's ports are {string.Join(", ", present)} and " +
                   $"{FormatPortRuns(missing)} {(missing.Length == 1 ? "is" : "are")} missing. " +
                   "Touchstone numbers ports 1…N by position, so writing it would renumber them. " +
                   "Renumber the Terms 1…" + present.Length + " and run again, or export .npy/.mat, which keep the numbers.";
        }

        /// <summary>"3–8", "3, 5", "3–5, 7" — consecutive runs collapsed, for a refusal a person reads.</summary>
        public static string FormatPortRuns(IReadOnlyList<int> sorted)
        {
            var parts = new List<string>();
            for (int k = 0; k < sorted.Count;)
            {
                int start = sorted[k], end = start;
                while (k + 1 < sorted.Count && sorted[k + 1] == end + 1) { end++; k++; }
                k++;
                parts.Add(end == start ? $"{start}" : end == start + 1 ? $"{start}, {end}" : $"{start}–{end}");
            }
            return string.Join(", ", parts);
        }

        /// <summary>
        /// Classify the reference impedances in a Z0 cube: all uniform-real, uniform-complex,
        /// or non-uniform (different values per port).
        /// </summary>
        public static Z0Kind ClassifyZ0(DataCube z0Cube)
        {
            var vals = z0Cube.ComplexValues;
            if (vals.Length == 0) return Z0Kind.UniformReal;

            var first   = vals[0];
            bool uniform = true;
            for (int i = 1; i < vals.Length; i++)
            {
                if (Math.Abs(vals[i].Real      - first.Real)      > Z0UniformTol ||
                    Math.Abs(vals[i].Imaginary - first.Imaginary) > Z0UniformTol)
                {
                    uniform = false;
                    break;
                }
            }
            if (!uniform) return Z0Kind.NonUniform;

            bool allReal = true;
            for (int i = 0; i < vals.Length; i++)
            {
                if (Math.Abs(vals[i].Imaginary) > Z0UniformTol) { allReal = false; break; }
            }
            return allReal ? Z0Kind.UniformReal : Z0Kind.UniformComplex;
        }

        /// <summary>
        /// Wrap an SNP (must be S-type) as a DataSet containing an "S" cube [freq, i, j]
        /// and a "Z0" cube [port] with per-port complex reference impedances.
        /// Port axis values are 1-based port numbers.
        /// </summary>
        public static DataSet FromSnp(SNP snp)
        {
            if (snp.IsEmpty)
                throw new ArgumentException("Cannot build a DataSet from an empty SNP.");

            if (snp.Type != MatrixType.S)
                snp = RFNetwork.ZToS(snp.Type == MatrixType.Z ? snp : RFNetwork.YToS(snp));

            int nFreq  = snp.FrequencyCount;
            int nPorts = snp.Ports;

            var freqAxis = new Axis("freq", snp.Frequencies, "Hz");
            var portVals = new double[nPorts];
            for (int p = 0; p < nPorts; p++) portVals[p] = p + 1;
            var iAxis = new Axis("i", portVals, "port");
            var jAxis = new Axis("j", portVals, "port");

            // Lay out as [freq, i, j] row-major
            var data = new Complex[nFreq * nPorts * nPorts];
            for (int fi = 0; fi < nFreq; fi++)
            {
                var mat = snp.Matrices[fi];
                for (int i = 0; i < nPorts; i++)
                for (int j = 0; j < nPorts; j++)
                    data[fi * nPorts * nPorts + i * nPorts + j] = mat[i, j];
            }

            var sCube = new DataCube(new[] { freqAxis, iAxis, jAxis }, data);
            var ds    = new DataSet();
            ds.Add("S", sCube);

            // Every Touchstone-derived S DataSet carries a Z0 cube so consumers can rely on "Z0"
            // being present. The per-port references when the SNP knows them (AUT-9 R-aut9-2 — a
            // file whose header note carries them, or a run that never went through a file), and
            // the uniform value repeated otherwise, which is then the honest answer rather than a
            // claim about ports nobody looked at.
            var z0Vals = new Complex[nPorts];
            for (int p = 0; p < nPorts; p++)
                z0Vals[p] = snp.Z0PerPort is { } perPort && perPort.Length == nPorts ? perPort[p] : snp.Z0;
            ds.Add("Z0", BuildZ0Cube(z0Vals));

            return ds;
        }

        /// <summary>
        /// Locates a cube by BARE name anywhere it can actually be reached, returning the spec that
        /// resolves it: <c>"S"</c> for a flat/Touchstone-shaped DataSet, or <c>"SP1.S"</c> for one
        /// written by a named analysis — or null when no group holds it.
        ///
        /// <para><b>Why this exists.</b> <see cref="DataSet.Contains"/> bare-resolves, and bare
        /// resolution deliberately refuses analysis cubes (see <c>BareResolve</c>: "Analysis cubes are
        /// reachable only by qualification"). A simulation run writes its S-parameters into a named
        /// group, so a bare <c>Contains("S")</c> is FALSE for every simulated source — which silently
        /// made an entire class of consumer (anything that needs an <see cref="SNP"/>, e.g. stability
        /// and passivity) work for Touchstone files and not for simulation results.</para>
        ///
        /// <para>Group order is <see cref="DataSet.Groups"/> order, so the choice is deterministic;
        /// a DataSet carrying several S-bearing analyses resolves to the first.</para>
        /// </summary>
        public static string? FindCubeSpec(DataSet ds, string bareName)
        {
            if (ds.Contains(bareName)) return bareName;
            foreach (var g in ds.Groups)
                if (ds.CubesIn(g).ContainsKey(bareName))
                    return $"{g}.{bareName}";
            return null;
        }

        /// <summary>
        /// Extract the "S" cube from a DataSet and reconstruct an SNP for Touchstone I/O.
        /// Reads the "Z0" cube for the reference impedance when present; falls back to 50 Ω.
        /// Non-uniform Z0 is flattened to port-1's value (SNP is uniform-only by design).
        /// </summary>
        public static SNP ToSnp(DataSet ds) => ToSnp(ds, "S");

        /// <summary>
        /// As <see cref="ToSnp(DataSet)"/>, but for an S cube reached by an explicit spec — which is
        /// how a simulated source's <c>"SP1.S"</c> is reached (see <see cref="FindCubeSpec"/>).
        /// The reference impedance is read from the Z0 cube <b>in the same group</b>, never a bare
        /// lookup: pairing <c>SP1.S</c> with some other analysis's Z0 would be worse than the 50 Ω
        /// fallback, because it would look right. A two-port's <c>NFmin</c>/<c>Sopt</c>/<c>Rn</c>
        /// cubes in that same group fill <see cref="SNP.NoiseParameters"/>.
        /// </summary>
        public static SNP ToSnp(DataSet ds, string sSpec)
        {
            var cube   = ds[sSpec];
            int nFreq  = cube.Axes[0].Length;
            int nPorts = cube.Axes[1].Length;
            var freqs  = cube.Axes[0].Values;
            var raw    = cube.ComplexValues;  // row-major [freq, i, j]

            var mats = new NumFlat.Mat<Complex>[nFreq];
            for (int fi = 0; fi < nFreq; fi++)
            {
                mats[fi] = new NumFlat.Mat<Complex>(nPorts, nPorts);
                for (int i = 0; i < nPorts; i++)
                for (int j = 0; j < nPorts; j++)
                    mats[fi][i, j] = raw[fi * nPorts * nPorts + i * nPorts + j];
            }

            int dot = sSpec.LastIndexOf('.');
            string z0Spec = dot < 0 ? "Z0" : sSpec[..dot] + ".Z0";

            Complex   refZ0;
            Complex[]? perPortZ0 = null;
            if (ds.Contains(z0Spec))
            {
                var z0Cube = ds[z0Spec];
                var z0Kind = ClassifyZ0(z0Cube);
                var z0Vals = z0Cube.ComplexValues;
                // A "Z0" cube with no entries is what ClassifyZ0 (thirty lines up) already treats as a
                // legitimate shape, so reading port 1 out of it unguarded was the one place that
                // disagreed — and it disagreed with a bare IndexOutOfRangeException rather than a
                // message. An empty reference is no reference: fall back the same way a DataSet with
                // no Z0 cube at all does.
                refZ0 = z0Vals.Length > 0 ? z0Vals[0] : new Complex(50, 0);

                if (z0Kind == Z0Kind.NonUniform)
                {
                    // AUT-9 R-aut9-2. SNP/Touchstone's option line carries ONE reference impedance,
                    // so port-1's is used for it as before — but the per-port truth is now CARRIED
                    // rather than discarded. Nothing is renormalized and no number changes: these
                    // matrices are generalized w.r.t. these ports, and the point of this line is
                    // that the SNP can finally SAY so, instead of being written and read back as
                    // though every port were port 1's.
                    //
                    // Renormalizing to the uniform reference was tried and is the wrong fix here: on
                    // a 50-to-10 transformer it turns a matched |S21| of ~0 dB into the -2.5 dB a
                    // 50-ohm-referenced measurement of the same part reads. That is a different
                    // question, and not the one the ports were declared to ask — this brief's whole
                    // premise is that the reporting is wrong and the computation is not.
                    perPortZ0 = z0Vals.Length == nPorts ? z0Vals : null;

                    RFNetwork.Warn(
                        "ToSnp: DataSet has non-uniform per-port Z0 — SNP/Touchstone's option line " +
                        "carries only a single reference impedance; using port-1 value " +
                        $"({refZ0} \u03A9) for it. The per-port references travel with the SNP, and are " +
                        "written to and read back from the file's own header note.");
                }
            }
            else
            {
                refZ0 = new Complex(50, 0);   // legacy .npy without Z0 cube
            }

            var snp = new SNP(freqs, mats, MatrixType.S, MatrixFormat.RI, refZ0)
            {
                Z0PerPort = perPortZ0,
                // Carried here rather than stamped by each consumer: an SNP built from a DataSet is
                // the ONE place the two facts are in the same hand, and every path that reads the
                // network — the Data Display's own matrix-bound traces included — reads this object.
                SolvedMask = SampleProvenance.SolvedMaskFor(ds, cube.Axes[0]),
            };

            // A two-port's noise parameters, when the run produced them: NFmin (dB), Sopt (Γopt) and Rn
            // (Ω), each [freq] in the S cube's own group. Sopt is referenced to Re Z0 of port 1 —
            // the option line's R — and the Touchstone row carries Rn over that R.
            string group = dot < 0 ? "" : sSpec[..(dot + 1)];
            DataCube? Noise(string name, DataKind kind) =>
                ds.Contains(group + name) && ds[group + name] is { } c && c.DataKind == kind &&
                c.Rank == 1 && c.Axes[0].Length == nFreq ? c : null;
            if (nPorts == 2 &&
                Noise("NFmin", DataKind.Real) is { } nf &&
                Noise("Sopt", DataKind.Complex) is { } go &&
                Noise("Rn", DataKind.Real) is { } rn)
            {
                var (nfDb, gamma, rnOhm) = (nf.RealValues, go.ComplexValues, rn.RealValues);
                for (int fi = 0; fi < nFreq; fi++)
                    snp.NoiseParameters.Add(new NoiseParameterPoint(freqs[fi], nfDb[fi], gamma[fi], rnOhm[fi] / refZ0.Real));
            }
            return snp;
        }
    }
}
