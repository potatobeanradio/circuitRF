// Will a planar (MoM) run fit in this machine's memory — asked once the run's mesh is final and before anything is
// filled, through PlanarSolveSettings.Admit.
//
// The answer goes out on the 3D solvers' own verdict type so it reaches the same question at Simulate (the panel's
// dialog) and the same --force on `circuitrf em`. The thresholds are NOT the 3D solvers': their estimate errs high by
// construction, so they confirm only past 150 %. The dense estimate here is the measured accounting of one frequency
// point (PlanarSystem.ResidentBytes, P1/P7) — the structure's plus, on a de-embedded run, its calibration standards',
// which are solved beside it (PlanarRunMemory, CAP-1 follow-up) — so past this machine's memory the run is asked about
// rather than allowed to swap. That question is also the only thing a machine-derived ceiling ever does: past it the
// run is asked, never refused.

using System.Globalization;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The planar solver's memory check: a warning past <see cref="WarnFraction"/> of physical memory, and a
/// question past <see cref="ConfirmFraction"/>.</summary>
public static class PlanarMemoryCheck
{
    /// <summary>What the memory limit is typed in: DECIMAL gigabytes, as every memory figure the EM
    /// panels show (<see cref="MachineMemory.Format"/>).</summary>
    public const double BytesPerGb = 1e9;

    /// <summary>
    /// <b>CAP-1 — the memory a planar run is sized on, in one place.</b> The machine-wide limit
    /// (Settings ▸ Solvers; <c>em --memory-limit</c> / MCP <c>memoryLimitGB</c> headless) when one is set,
    /// otherwise <paramref name="physicalBytes"/>. <b>Settings ▸ Solvers is THE memory limit</b>: an EM
    /// setup carries none, so whatever <paramref name="mesh"/> holds is replaced. The answer is handed down
    /// in <see cref="PlanarMeshSettings.MemoryLimitBytes"/> with <see cref="PlanarMeshSettings.MemoryLimitSource"/>
    /// saying whose it is, so the engine never reads the machine and the preflight, the panel and the run
    /// all judge against the same number — advisorily: past it the run asks. Physical memory of 0
    /// (unreadable) leaves the shipped ceiling.
    /// </summary>
    public static PlanarMeshSettings WithMachineCeiling(PlanarMeshSettings mesh, long? machineLimitBytes,
                                                        long physicalBytes)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (machineLimitBytes is > 0 and { } machine)
            return mesh with { MemoryLimitBytes = machine, MemoryLimitSource = PlanarMemoryLimitSource.MachineLimit };
        if (physicalBytes > 0)
            return mesh with { MemoryLimitBytes = physicalBytes, MemoryLimitSource = Em3dMemoryScope.Hosted is null ? PlanarMemoryLimitSource.PhysicalMemory : PlanarMemoryLimitSource.HostLimit };
        return mesh with { MemoryLimitBytes = null };
    }

    /// <summary>
    /// <b>CAP-1 follow-up — the mesh report priced as the run will price it</b>: the ports resolved on its mesh,
    /// the calibration standards of a de-embedded dense run added (<see cref="PlanarRunMemory.StandardBytes"/>,
    /// under the product's own default solve settings — the run's de-embedding is always on), and the result judged
    /// against <paramref name="mesh"/>'s limit (<see cref="PlanarRunMemory.WithStandards"/>). The pre-solve check
    /// and the EM panel call this so they agree with the run. Ports that do not resolve leave the report as it was
    /// — the run refuses them on their own account.
    /// </summary>
    /// <param name="control">PMS-1 — the run's or the panel's control: the pricing opens its own stage and stops on its
    /// cancellation.</param>
    /// <param name="reuseViaWeights">The setup's <c>ReuseViaWeights</c>: a dense run that keeps its grid vias' weights is
    /// charged for them (<see cref="PlanarMeshReport.ViaWeightBytes"/>), as the run charges itself.</param>
    public static PlanarMeshReport PriceStandards(PlanarMeshReport report, PlanarProblem meshed,
                                                  IReadOnlyList<PlanarPort> ports, IReadOnlyList<double> freqsHz,
                                                  PlanarMeshSettings mesh, bool accelerated, RunControl? control = null,
                                                  bool reuseViaWeights = false)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!accelerated && reuseViaWeights)
            report = report with
            {
                ViaWeightBytes = PlanarFill.ViaWeightBytes(report.Mesh,
                    (PlanarSolveSettings.Default.Fill ?? PlanarFillSettings.Default) with { ReuseViaWeights = true }),
            };
        if (accelerated || ports.Count == 0) return report;
        // PMS-1 R-pms1-2 — the verdict is already decided; pricing could only refine a figure past the limit.
        if (report.MatrixAlonePastLimit) return PlanarRunMemory.NotPriced(report);
        long std;
        try
        {
            var resolved = PlanarPorts.ResolveAll(report.Mesh, ports);
            std = PlanarRunMemory.StandardBytes(meshed, resolved, freqsHz, PlanarSolveSettings.Default, report.Mesh,
                                                control);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return report; }
        return PlanarRunMemory.WithStandards(report, std, mesh, accelerated);
    }

    /// <summary>
    /// brief-icp-10 — <see cref="PriceStandards"/>, as the run decides it (<c>EmRunService.StandardsFallback</c>): a run past its
    /// limit only because of the calibration standards of drawn edge ports is solved with those ports Uncalibrated, so the report
    /// is the structure's own, with a warning naming the ports. The pre-solve check and the EM panel ask this, so they describe
    /// the run that will happen rather than a refusal it no longer meets.
    /// </summary>
    public static PlanarMeshReport PriceStandardsAsRun(PlanarMeshReport report, PlanarProblem meshed, IReadOnlyList<PlanarPort> ports,
                                                       IReadOnlyList<double> freqsHz, PlanarMeshSettings mesh, bool accelerated,
                                                       RunControl? control = null, bool reuseViaWeights = false)
    {
        var priced = PriceStandards(report, meshed, ports, freqsHz, mesh, accelerated, control, reuseViaWeights);
        if (accelerated || priced.StandardResidentBytes <= 0 || mesh.MemoryLimitBytes is not { } limit) return priced;
        var switchable = ports.Where(p => p.Kind == PlanarPortKind.Edge && !p.Uncalibrated && !p.IsConductorReferenced).Select(p => p.Number).ToList();
        if (switchable.Count == 0) return priced;
        bool machine = mesh.MemoryLimitSource != PlanarMemoryLimitSource.PhysicalMemory;
        long total = priced.RunResidentBytes, std = priced.StandardResidentBytes;
        if (Evaluate(new PlanarRunSize(priced.UnknownCount, priced.CellCount, false, total) { StandardBytes = std }, limit, machine).Level != Em3dMemoryLevel.Severe
            || Evaluate(new PlanarRunSize(priced.UnknownCount, priced.CellCount, false, total - std), limit, machine).Level == Em3dMemoryLevel.Severe)
            return priced;
        var findings = new List<EmFinding>(report.AllFindings)
        {
            EmFinding.Warn($"Port(s) {string.Join(", ", switchable)} {WillBeUncalibrated}: their calibration standards need " +
                           $"{MachineMemory.Format(std)} at each frequency point, past {MachineMemory.Format(limit)}, and the structure alone fits. " +
                           "Each launch is then in the result."),
        };
        return report with { Findings = findings, Notes = EmFindings.Texts(findings) };
    }

    /// <summary>What the pre-solve warning above says of the drawn ports it switches; the run's clearance fallback
    /// (<c>EmRunService.ClearanceFallback</c>) finds the prediction by it.</summary>
    internal const string WillBeUncalibrated = "will be solved as Uncalibrated Ports";

    /// <summary>Above this share of physical memory a run is warned about.</summary>
    public const double WarnFraction = 0.75;

    /// <summary>Above this share a run must be confirmed (the panel asks; the CLI needs --force).</summary>
    public const double ConfirmFraction = 1.0;

    /// <summary>The verdict for <paramref name="size"/> on a machine with <paramref name="physicalBytes"/> — or, when
    /// the machine's own memory limit is set (Settings ▸ Solvers), that limit, which every solver is held to. An
    /// accelerated run has no closed-form estimate and always fits.</summary>
    public static Em3dMemoryVerdict Evaluate(PlanarRunSize size, long physicalBytes, bool machineLimit = false)
    {
        string owner = machineLimit ? "this machine's memory limit of" : Em3dMemoryScope.Hosted?.Owner ?? "this machine's";

        // CAP-1 follow-up — an accelerated run has no dense figure; the one thing it is asked about is a mesh past
        // the unknown count the machine's memory sizes.
        if (size.DenseResidentBytes is not { } e || physicalBytes <= 0)
            return size.PastMachineCeiling && physicalBytes > 0
                ? new(Em3dMemoryLevel.Severe, null, physicalBytes, AcceleratedPastCeiling(size, owner, physicalBytes))
                : new(Em3dMemoryLevel.Fits, size.DenseResidentBytes, physicalBytes, null);
        double share = (double)e / physicalBytes;
        if (share <= WarnFraction && !size.PastMachineCeiling) return new(Em3dMemoryLevel.Fits, e, physicalBytes, null);

        bool severe = share > ConfirmFraction || size.PastMachineCeiling;
        string pct = (share * 100).ToString("0", CultureInfo.InvariantCulture);
        string text =
            $"This run's {size.Unknowns:N0} unknowns need about {MachineMemory.Format(e)} at each frequency point" +
            (size.StandardBytes > 0
                ? $" — {MachineMemory.Format(size.StandardBytes)} of it for the calibration standards solved beside " +
                  "the structure — "
                : ", ") +
            $"{pct} % of {owner} {MachineMemory.Format(physicalBytes)}. " +
            (severe ? "At that size it will very likely swap heavily or be stopped by the operating system. "
                    : "A run this size may slow the machine or swap. ") +
            "The accelerated solve (Solver options) needs far less.";
        return new(severe ? Em3dMemoryLevel.Severe : Em3dMemoryLevel.Warning, e, physicalBytes, text);
    }

    /// <summary>
    /// The sentence for an accelerated run past the count the machine's memory sizes. EMB-4: a multi-level or via mesh is
    /// judged on the DENSE ceiling (<see cref="PlanarRunSize.DenseCeiling"/>), so the sentence says that rather than
    /// calling it the accelerated solve's, and says what the accelerator holds (R-emb4-2); a ceiling of 0 — the mesh's
    /// cores alone past the limit — is said in words (R-emb4-3), never as "past the 0".
    /// </summary>
    internal static string AcceleratedPastCeiling(PlanarRunSize size, string owner, long physicalBytes)
    {
        string machine = $"{owner} {MachineMemory.Format(physicalBytes)}";
        // BST-8 — a multi-level mesh on the accelerated ceiling whose estimate is only a lower bound: asked about whatever
        // the figure, because the figure cannot say it fits.
        if (!size.DenseCeiling && size.AcceleratedLowerBound && size.AcceleratedResidentBytes is { } floor)
            return $"This run's {size.Unknowns:N0} unknowns need at least {MachineMemory.Format(floor)} at each frequency " +
                   "point with the accelerated solve, and its near field is too large to estimate more closely: a run like " +
                   $"this can need several times that, judged against {machine}. It may run out of memory or take far " +
                   "longer than a run that fits.";
        // BST-8 — a multi-level mesh on the accelerated ceiling is past the machine by its operator's own estimate.
        if (!size.DenseCeiling && size.AcceleratedResidentBytes is { } peak && peak > physicalBytes)
            return $"This run's {size.Unknowns:N0} unknowns need about {MachineMemory.Format(peak)} at each frequency point " +
                   $"with the accelerated solve, estimated, past {machine}. It may run out of memory or take far longer " +
                   "than a run that fits.";
        string past = size.CeilingUnknowns > 0
            ? $"past the {size.CeilingUnknowns:N0} {(size.DenseCeiling ? "the dense ceiling allows" : "the accelerated solve is judged against")} in {machine}"
            : $"judged against {machine}: {SurfaceMesher.CoresAlone(size.CoreBytes, physicalBytes)}";
        string dense = size.DenseCeiling
            ? " A mesh with more than one metal level or a via is judged on the dense ceiling even when the accelerated " +
              "solve is on" +
              (size.AcceleratedResidentBytes is { } a
                  ? $"; the accelerated solve this run uses peaks at about {MachineMemory.Format(a)} a frequency point, estimated."
                  : ".")
            : "";
        return $"This run's {size.Unknowns:N0} unknowns are {past}.{dense} It may run out of memory or take far longer " +
               "than a mesh inside it.";
    }

    /// <summary>
    /// The <see cref="PlanarSolveSettings.Admit"/> a run is given: a warning is added to <paramref name="warnings"/>,
    /// and a run past <see cref="ConfirmFraction"/> is asked about through <paramref name="confirm"/> — declined, or
    /// with no one to ask, it is not started.
    /// <para>On a host (<paramref name="firm"/>) nobody can be asked: a run whose figure is past the limit is refused, and one that only might be
    /// is started with the warning, since the host stops a run that takes its memory.</para>
    /// </summary>
    public static Func<PlanarRunSize, string?> Admitter(Func<Em3dMemoryVerdict, bool>? confirm, List<string> warnings,
                                                        long physicalBytes, bool machineLimit = false, bool firm = false)
        => size =>
        {
            var verdict = Evaluate(size, physicalBytes, machineLimit);
            if (verdict.Text is not { } text) return null;
            if (firm && verdict.Level == Em3dMemoryLevel.Severe)
            {
                if ((size.AcceleratedResidentBytes ?? size.DenseResidentBytes) > physicalBytes) return text + " It cannot run there.";
                warnings.Add(text);
                return null;
            }
            if (verdict.Level != Em3dMemoryLevel.Severe) { warnings.Add(text); return null; }
            if (confirm?.Invoke(verdict) != true)
                return text + " It was not started. To start it anyway, confirm it when Simulate asks, or pass " +
                       "--force to `circuitrf em`.";
            warnings.Add(text + " It was started anyway, as confirmed.");
            return null;
        };
}
