using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using RfCore;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// Framework-free orchestration layer for the 2D PCB Line Field Solver: full frequency sweeps,
/// impedance Goal Seek, manufacturing tolerance sensitivity analysis, `.ctech` stackup import,
/// via-stub resonance checks, Touchstone export, and RLGC CSV export.
/// </summary>
public static class LineSolverService
{
    private const double StackPerDbu = 1.0 / (LayoutUnits.DefaultDbuPerMicron * 1e6);

    // ── Primary solve ─────────────────────────────────────────────────────────────────────────

    public static LineSolverResult Solve(LineSolverRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prepared = EtchCompensation.Apply(request.Parameters) with { LineLengthM = 0.0 };
        var key = FieldKeyOf(request, prepared);
        var freqs = BuildFrequencies(request);

        // The fields do not depend on the line length, so a length change reuses the last solve and
        // only re-evaluates the S-parameters.
        CrossSectionFields? fields = null;
        bool cached = false;
        lock (CacheLock)
            if (FieldCache.TryGetValue(key, out var hit) && hit.Covers(freqs)) { fields = hit; cached = true; }

        var problem = LineStructureCatalog.BuildProblem(request.Kind, prepared);
        if (fields is null)
        {
            fields = CrossSectionBemSolver.Prepare(problem, freqs, prepared.Mesh, ct);
            lock (CacheLock) FieldCache[key] = fields;
        }

        var solve = CrossSectionBemSolver.Evaluate(fields, freqs, request.Parameters.LineLengthM,
                                                   request.Parameters.Z0RefOhms, ct);
        var (cfZ0, cfName) = LineStructureCatalog.ClosedFormBaseline(request.Kind, prepared);
        // The cache key carries a zero length. The result the window reads keeps the length that
        // was asked for, which is what the S-parameter title and a saved setup report.
        var reported = prepared with { LineLengthM = request.Parameters.LineLengthM };
        return new LineSolverResult(request.Kind, reported, problem, solve, cfZ0, cfName, WarningsFor(reported), cached);
    }

    /// <summary>The lossless impedance at one frequency, from two factorisations and no conductor-loss extraction.</summary>
    public static CrossSectionStaticResult QuickImpedance(
        LineSolverRequest request, double freqHz, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = EtchCompensation.Apply(request.Parameters);
        var problem = LineStructureCatalog.BuildProblem(request.Kind, p);
        return CrossSectionBemSolver.QuickImpedance(problem, freqHz, p.Mesh, ct);
    }

    private static readonly object CacheLock = new();
    private static readonly Dictionary<FieldKey, CrossSectionFields> FieldCache = new();

    /// <summary>
    /// The frequency list is compared by its values. A record would compare the list by reference,
    /// so two identical sweeps built separately would never reuse a solution.
    /// </summary>
    private sealed record FieldKey(
        LineStructureKind Kind, LineStructureParameters Parameters,
        double FreqMinHz, double FreqMaxHz, int PointCount, bool LogSpacing, string Explicit);

    private static FieldKey FieldKeyOf(LineSolverRequest request, LineStructureParameters prepared)
    {
        string explicitFreqs = request.ExplicitFrequenciesHz is { } list
            ? string.Join(",", list.Select(f => f.ToString("R", CultureInfo.InvariantCulture)))
            : "";
        return new FieldKey(request.Kind, prepared, request.FreqMinHz, request.FreqMaxHz,
                            request.PointCount, request.LogSpacing, explicitFreqs);
    }

    private static List<string> WarningsFor(LineStructureParameters p)
    {
        var warnings = new List<string>();
        if (p.W2 > p.W1 * 1.05)
            warnings.Add("Upper trace width W2 exceeds lower width W1 (inverted etch profile).");
        if (p.W2 < 0.5 * p.W1)
            warnings.Add("Upper trace width W2 is less than half the lower width W1 (severe etch undercut).");
        if (p.T > p.H1)
            warnings.Add("Copper thickness T exceeds dielectric height H1.");
        return warnings;
    }

    // ── Goal Seek (Illinois-modified false position on ln(param)) ─────────────────────────────

    public static GoalSeekResult GoalSeek(
        LineSolverRequest request,
        GoalSeekParameter parameter,
        double            targetOhms,
        double            freqHz,
        double            toleranceOhms = 0.05,
        int               maxIterations = 25,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (targetOhms <= 1.0 || targetOhms > 500.0)
            return new GoalSeekResult(false, targetOhms, 0, 0, 0, request.Parameters, null,
                "Target impedance must lie between 1 and 500 ohms.");

        var info = LineStructureCatalog.Info(request.Kind);
        if (parameter == GoalSeekParameter.TraceSpacing && (!info.IsDifferential || request.Kind == LineStructureKind.BroadsideCoupledStripline))
            return new GoalSeekResult(false, targetOhms, 0, 0, 0, request.Parameters, null,
                "Selected structure has no edge-to-edge trace spacing S.");
        if (parameter == GoalSeekParameter.CoplanarGap && !info.HasCoplanarGround)
            return new GoalSeekResult(false, targetOhms, 0, 0, 0, request.Parameters, null,
                "Selected structure has no coplanar ground gap D1.");

        request = request with { Parameters = EtchCompensation.Apply(request.Parameters) };
        double x0 = GetParam(request.Parameters, parameter);
        double etchDelta = request.Parameters.W1 - request.Parameters.W2;

        // Every iteration uses the lossless fast path (two factorisations, no conductor-loss
        // extraction). The internal inductance shifts |Zc| by a nearly constant offset, which one
        // full evaluation measures and the search removes.
        double FastZ(double val, out LineStructureParameters updated)
        {
            ct.ThrowIfCancellationRequested();
            updated = SetParam(request.Parameters, parameter, val, etchDelta);
            var prob = LineStructureCatalog.BuildProblem(request.Kind, updated);
            return CrossSectionBemSolver.QuickImpedance(prob, freqHz, updated.Mesh, ct).Z0;
        }

        double EvalZ(double val, out LineStructureParameters updated, out LineFieldSweepResult solve)
        {
            double z = FastZ(val, out updated);
            solve = null!;
            return z;
        }

        // Bracket target monotonically in log space.
        double lo = Math.Max(x0 * 0.15, 10e-6);
        double hi = Math.Min(x0 * 6.0, 20e-3);

        double fLo = EvalZ(lo, out var pLo, out var sLo) - targetOhms;
        double fHi = EvalZ(hi, out var pHi, out var sHi) - targetOhms;
        int iters = 2;

        // Expand bracket once if needed.
        if (fLo * fHi > 0)
        {
            lo = Math.Max(lo * 0.25, 5e-6);
            hi = Math.Min(hi * 4.0, 50e-3);
            fLo = EvalZ(lo, out pLo, out sLo) - targetOhms;
            fHi = EvalZ(hi, out pHi, out sHi) - targetOhms;
            iters += 2;
        }

        if (fLo * fHi > 0)
        {
            bool closerLo = Math.Abs(fLo) < Math.Abs(fHi);
            return new GoalSeekResult(false, targetOhms,
                (closerLo ? fLo : fHi) + targetOhms,
                closerLo ? lo : hi,
                iters,
                closerLo ? pLo : pHi,
                null,
                "Target impedance lies outside achievable physical bounds for this parameter.");
        }

        // The search runs on the lossless fast path, which omits the internal inductance. That shifts
        // |Zc| by an offset which is smooth in the parameter, so the secant step predicts it from the
        // two most recent full solves and every new point re-measures it.
        double FullZ(LineStructureParameters cand) => CrossSectionBemSolver.Solve(
            LineStructureCatalog.BuildProblem(request.Kind, cand), [freqHz], cand.Mesh, ct).Points[0].ZMag;

        double uLo = Math.Log(lo), uHi = Math.Log(hi);
        double cLo = FullZ(pLo) - (fLo + targetOhms);
        double cHi = FullZ(pHi) - (fHi + targetOhms);
        fLo += cLo;
        fHi += cHi;

        double bestU = uLo, bestF = fLo;
        LineStructureParameters bestP = pLo;

        for (int iter = 0; iter < maxIterations; iter++)
        {
            double denom = fHi - fLo;
            double uMid = Math.Abs(denom) > 1e-12
                ? uLo - fLo * (uHi - uLo) / denom
                : 0.5 * (uLo + uHi);
            uMid = Math.Clamp(uMid, uLo + 0.02 * (uHi - uLo), uHi - 0.02 * (uHi - uLo));

            double xMid = Math.Exp(uMid);
            double zFastMid = FastZ(xMid, out var pMid);
            double t = (uMid - uLo) / (uHi - uLo);
            // Re-measure the offset at the new point before trusting the prediction: the offset is
            // smooth but not linear, and a prediction that lands on the target can hide an ohm.
            double cMid = FullZ(pMid) - zFastMid;
            double fMid = zFastMid + cMid - targetOhms;
            iters += 2;
            if (Math.Abs(fMid) < Math.Abs(bestF)) { bestU = uMid; bestF = fMid; bestP = pMid; }
            if (Math.Abs(fMid) <= toleranceOhms) break;

            if (fLo * fMid < 0) { uHi = uMid; fHi = fMid; cHi = cMid; }
            else                { uLo = uMid; fLo = fMid; cLo = cMid; }
        }

        // The offset is not always monotone (a broadside pair's internal inductance peaks mid-band),
        // which stalls the secant. Bisect the remaining bracket on the measured offset.
        for (int iter = 0; iter < 6 && Math.Abs(bestF) > toleranceOhms && uHi - uLo > 1e-4; iter++)
        {
            double uMid = 0.5 * (uLo + uHi);
            double zFastMid = FastZ(Math.Exp(uMid), out var pMid);
            double cMid = FullZ(pMid) - zFastMid;
            double fMid = zFastMid + cMid - targetOhms;
            iters += 2;
            if (Math.Abs(fMid) < Math.Abs(bestF)) { bestU = uMid; bestF = fMid; bestP = pMid; }
            if (fLo * fMid < 0) { uHi = uMid; fHi = fMid; } else { uLo = uMid; fLo = fMid; }
        }

        var finalSolve = CrossSectionBemSolver.Solve(
            LineStructureCatalog.BuildProblem(request.Kind, bestP), [freqHz], bestP.Mesh, ct);
        double finalZ = finalSolve.Points[0].ZMag;
        bool ok = Math.Abs(finalZ - targetOhms) <= Math.Max(0.5, 2.0 * toleranceOhms);
        return new GoalSeekResult(ok, targetOhms, finalZ,
            Math.Exp(bestU), iters, bestP, finalSolve,
            ok ? null : "Reached iteration limit before tolerance.");
    }

    // ── Parameter sweep (lossless fast path) ──────────────────────────────────────────────────

    /// <summary>
    /// Z and ε_eff at <paramref name="freqHz"/> against <paramref name="parameter"/>, sampled at
    /// <paramref name="pointCount"/> points from <paramref name="fromM"/> to <paramref name="toM"/>.
    /// Every point is the lossless fast path.
    /// </summary>
    public static ParameterSweepResult SweepParameter(
        LineSolverRequest request,
        GoalSeekParameter parameter,
        double fromM,
        double toM,
        int pointCount,
        double freqHz,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Parameters = EtchCompensation.Apply(request.Parameters) };
        pointCount = Math.Clamp(pointCount, 2, 201);
        double etchDelta = request.Parameters.W1 - request.Parameters.W2;
        var points = new ParameterSweepPoint[pointCount];
        Parallel.For(0, pointCount, new ParallelOptions { CancellationToken = ct }, i =>
        {
            double x = fromM + (toM - fromM) * i / (pointCount - 1);
            var cand = SetParam(request.Parameters, parameter, x, etchDelta);
            var q = CrossSectionBemSolver.QuickImpedance(
                LineStructureCatalog.BuildProblem(request.Kind, cand), freqHz, cand.Mesh, ct);
            points[i] = new ParameterSweepPoint(x, q.Z0, q.Eeff);
        });
        return new ParameterSweepResult(parameter, freqHz, points);
    }

    // ── Manufacturing Tolerance Sensitivity Analysis ──────────────────────────────────────────

    public static SensitivityReport AnalyzeSensitivity(
        LineSolverRequest request,
        double            freqHz,
        double            hTolFrac = 0.10,
        double            erTolFrac = 0.05,
        double            wTolMeters = 10e-6,
        double            tTolFrac = 0.10,
        double            cTolFrac = 0.25,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Parameters = EtchCompensation.Apply(request.Parameters) };
        var info = LineStructureCatalog.Info(request.Kind);
        var p = request.Parameters;

        double EvalAt(LineStructureParameters cand)
        {
            ct.ThrowIfCancellationRequested();
            var prob = LineStructureCatalog.BuildProblem(request.Kind, cand);
            return CrossSectionBemSolver.QuickImpedance(prob, freqHz, cand.Mesh, ct).Z0;
        }

        double zNom = EvalAt(p);

        // Each corner is an independent solve, so the whole budget runs at once.
        var probes = new List<(string Name, string Nom, string Tol, LineStructureParameters Minus, LineStructureParameters Plus)>();
        void Probe(string name, string nomLbl, string tolLbl, LineStructureParameters pMinus, LineStructureParameters pPlus)
            => probes.Add((name, nomLbl, tolLbl, pMinus, pPlus));

        // Dielectric height H1
        Probe("Height H1", $"{p.H1 * 1e6:F1} µm", $"±{hTolFrac * 100:F0}%",
            p with { H1 = p.H1 * (1.0 - hTolFrac) },
            p with { H1 = p.H1 * (1.0 + hTolFrac) });

        // Substrate Er1
        Probe("Substrate Er1", $"{p.Er1:F2}", $"±{erTolFrac * 100:F0}%",
            p with { Er1 = Math.Max(1.01, p.Er1 * (1.0 - erTolFrac)) },
            p with { Er1 = p.Er1 * (1.0 + erTolFrac) });

        // Trace width W1/W2 (shifts both edges symmetrically, conserving pitch when differential)
        double dw = Math.Min(wTolMeters, 0.3 * Math.Min(p.W1, p.W2));
        Probe("Trace Width W", $"{p.W1 * 1e6:F1} µm", $"±{dw * 1e6:F1} µm",
            p with { W1 = p.W1 - dw, W2 = p.W2 - dw, S = info.IsDifferential ? p.S + dw : p.S },
            p with { W1 = p.W1 + dw, W2 = p.W2 + dw, S = info.IsDifferential ? Math.Max(5e-6, p.S - dw) : p.S });

        // Copper thickness T
        Probe("Copper T", $"{p.T * 1e6:F1} µm", $"±{tTolFrac * 100:F0}%",
            p with { T = p.T * (1.0 - tTolFrac) },
            p with { T = p.T * (1.0 + tTolFrac) });

        if (info.HasH2)
        {
            Probe("Height H2", $"{p.H2 * 1e6:F1} µm", $"±{hTolFrac * 100:F0}%",
                p with { H2 = p.H2 * (1.0 - hTolFrac) },
                p with { H2 = p.H2 * (1.0 + hTolFrac) });
        }

        if (info.HasSolderMask && (p.C1 > 1e-9 || p.C2 > 1e-9))
        {
            Probe("Solder Mask C", $"{p.C1 * 1e6:F1}/{p.C2 * 1e6:F1} µm", $"±{cTolFrac * 100:F0}%",
                p with { C1 = p.C1 * (1.0 - cTolFrac), C2 = p.C2 * (1.0 - cTolFrac), C3 = p.C3 * (1.0 - cTolFrac) },
                p with { C1 = p.C1 * (1.0 + cTolFrac), C2 = p.C2 * (1.0 + cTolFrac), C3 = p.C3 * (1.0 + cTolFrac) });
        }

        var items = new SensitivityItem[probes.Count];
        Parallel.For(0, probes.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var pr = probes[i];
            double zM = EvalAt(pr.Minus);
            double zP = EvalAt(pr.Plus);
            double spread = 0.5 * Math.Abs(zP - zM);
            items[i] = new SensitivityItem(pr.Name, pr.Nom, pr.Tol, Math.Min(zM, zP), Math.Max(zM, zP), spread);
        });

        double rssSq = 0.0;
        double worstDelta = 0.0;
        foreach (var it in items)
        {
            rssSq += it.HalfSpreadOhms * it.HalfSpreadOhms;
            worstDelta += it.HalfSpreadOhms;
        }
        double rss = Math.Sqrt(rssSq);

        return new SensitivityReport(
            NominalZOhms: zNom,
            FreqHz: freqHz,
            RssMinusOhms: zNom - rss,
            RssPlusOhms: zNom + rss,
            WorstMinOhms: zNom - worstDelta,
            WorstMaxOhms: zNom + worstDelta,
            Items: items);
    }

    // ── .ctech Stackup Import ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Inspects a <see cref="Technology"/> stackup (layers ordered TOP to BOTTOM) and extracts
    /// ready-to-solve transmission-line presets for every non-ground signal conductor layer.
    /// </summary>
    public static IReadOnlyList<TechnologyStackupPreset> ExtractPresetsFromTechnology(Technology? technology)
    {
        var result = new List<TechnologyStackupPreset>();
        if (technology?.Stackup?.Layers is not { Count: > 0 } layers) return result;

        for (int i = 0; i < layers.Count; i++)
        {
            var sig = layers[i];
            if (sig.Kind != StackupKind.Conductor || sig.IsGroundReference) continue;

            // Find nearest ground-designated conductor below and above this signal layer.
            int gndBelow = FindGround(layers, i + 1, +1);
            int gndAbove = FindGround(layers, i - 1, -1);

            bool hasBottomGround = gndBelow >= 0 || technology.Stackup.Bottom == BoundaryCondition.Ground;
            bool hasTopGround = gndAbove >= 0 || technology.Stackup.Top == BoundaryCondition.Ground;
            if (!hasBottomGround && !hasTopGround) continue;

            int belowStop = gndBelow >= 0 ? gndBelow : layers.Count;
            var (h1, er1, td1) = SumDielectric(layers, i + 1, belowStop);
            if (h1 <= 0) continue;

            double t = Math.Max(sig.ThicknessDbu * StackPerDbu, 1e-6);
            double sigma = sig.SigmaSm > 0 ? sig.SigmaSm : 5.8e7;
            double rq = sig.RoughnessRmsM ?? 0.0;
            var rough = rq > 0
                ? new RoughnessSpec(RoughnessModelKind.HammerstadBekkadal, rq)
                : RoughnessSpec.Smooth;

            if (hasTopGround)
            {
                int aboveStart = gndAbove >= 0 ? gndAbove + 1 : 0;
                var (h2, er2, td2) = SumDielectric(layers, aboveStart, i);
                if (h2 <= 0) h2 = h1;
                var kind = Math.Abs(er1 - er2) > 0.05
                    ? LineStructureKind.DualDielectricStripline
                    : Math.Abs(h1 - h2) < 1e-6
                        ? LineStructureKind.CentredStripline
                        : LineStructureKind.OffsetStripline;
                var baseP = LineStructureCatalog.DefaultParameters(kind) with
                {
                    H1 = h1, H2 = h2, Er1 = er1, TanD1 = td1, Er2 = er2, TanD2 = td2,
                    T = t, ConductivitySm = sigma,
                    BottomRoughness = rough, TopRoughness = rough, SidewallRoughness = rough, PlaneRoughness = rough,
                };
                result.Add(new TechnologyStackupPreset(sig.Name, kind, baseP,
                    $"{sig.Name}: Stripline (H1={h1 * 1e6:F0} µm Er={er1:F2}, H2={h2 * 1e6:F0} µm Er={er2:F2}, T={t * 1e6:F1} µm)"));
            }
            else
            {
                // Check if there is a dielectric cover / solder mask above this signal layer.
                var (hCover, erCover, tdCover) = SumDielectric(layers, 0, i);
                LineStructureKind kind;
                LineStructureParameters baseP;
                if (hCover > 0 && hCover <= 60e-6)
                {
                    kind = LineStructureKind.CoatedMicrostrip;
                    baseP = LineStructureCatalog.DefaultParameters(kind) with
                    {
                        H1 = h1, Er1 = er1, TanD1 = td1, T = t, ConductivitySm = sigma,
                        C1 = hCover, C2 = Math.Max(hCover * 0.7, 10e-6), C3 = Math.Max(hCover * 0.8, 12e-6),
                        CEr = erCover, CTanD = tdCover,
                        BottomRoughness = rough, TopRoughness = rough, SidewallRoughness = rough, PlaneRoughness = rough,
                    };
                }
                else if (hCover > 60e-6)
                {
                    kind = LineStructureKind.EmbeddedMicrostrip;
                    baseP = LineStructureCatalog.DefaultParameters(kind) with
                    {
                        H1 = h1, H2 = hCover, Er1 = er1, TanD1 = td1, Er2 = erCover, TanD2 = tdCover,
                        T = t, ConductivitySm = sigma,
                        BottomRoughness = rough, TopRoughness = rough, SidewallRoughness = rough, PlaneRoughness = rough,
                    };
                }
                else
                {
                    kind = LineStructureKind.SurfaceMicrostrip;
                    baseP = LineStructureCatalog.DefaultParameters(kind) with
                    {
                        H1 = h1, Er1 = er1, TanD1 = td1, T = t, ConductivitySm = sigma,
                        BottomRoughness = rough, TopRoughness = rough, SidewallRoughness = rough, PlaneRoughness = rough,
                    };
                }

                result.Add(new TechnologyStackupPreset(sig.Name, kind, baseP,
                    $"{sig.Name}: {LineStructureCatalog.Info(kind).ShortName} (H1={h1 * 1e6:F0} µm Er={er1:F2}, T={t * 1e6:F1} µm)"));
            }
        }

        return result;
    }

    // ── Via Stub Quarter-Wave Resonance Check ─────────────────────────────────────────────────

    public static ViaStubResult CheckViaStub(
        double stubLengthM,
        double er,
        double bitRateGbps,
        double bitsPerSymbol = 1.0)
    {
        double lStub = Math.Max(stubLengthM, 1e-6);
        double erEff = Math.Max(er, 1.0);
        double rate = Math.Max(bitRateGbps, 0.1);
        double nyquistHz = (rate * 1e9) / (2.0 * Math.Max(bitsPerSymbol, 1.0));
        double fResHz = EmConstants.C0 / (4.0 * lStub * Math.Sqrt(erEff));
        double ratio = fResHz / nyquistHz;

        ViaStubStatus status;
        string summary;
        if (ratio >= 1.5)
        {
            status = ViaStubStatus.Go;
            summary = $"GO — stub resonance ({fResHz * 1e-9:F1} GHz) is {ratio:F2}× Nyquist ({nyquistHz * 1e-9:F1} GHz).";
        }
        else if (ratio >= 1.15)
        {
            status = ViaStubStatus.Marginal;
            summary = $"MARGINAL — stub resonance ({fResHz * 1e-9:F1} GHz) is close to Nyquist ({nyquistHz * 1e-9:F1} GHz); consider shorter stub.";
        }
        else
        {
            status = ViaStubStatus.BackdrillRequired;
            double maxSafeMm = (EmConstants.C0 / (4.0 * 1.5 * nyquistHz * Math.Sqrt(erEff))) * 1e3;
            summary = $"BACKDRILL REQUIRED — resonance ({fResHz * 1e-9:F1} GHz) encroaches on Nyquist ({nyquistHz * 1e-9:F1} GHz); target stub ≤ {maxSafeMm:F2} mm.";
        }

        return new ViaStubResult(lStub, erEff, rate, fResHz, nyquistHz, ratio, status, summary);
    }

    // ── Setup file ────────────────────────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions SetupJson = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Writes the structure and its parameters as JSON, so a setup can be reopened later.</summary>
    public static void SaveSetup(LineSolverRequest request, string filePath)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        File.WriteAllText(filePath, JsonSerializer.Serialize(request, SetupJson));
    }

    /// <summary>Reads a setup <see cref="SaveSetup"/> wrote. A file that is not one is a refusal.</summary>
    public static LineSolverRequest LoadSetup(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var request = JsonSerializer.Deserialize<LineSolverRequest>(File.ReadAllText(filePath), SetupJson)
            ?? throw new InvalidDataException("The file does not hold a line field solver setup.");
        if (!Enum.IsDefined(request.Kind))
            throw new InvalidDataException($"Unknown line structure '{request.Kind}'.");
        return request;
    }

    // ── Touchstone & CSV export ───────────────────────────────────────────────────────────────

    public static void ExportTouchstone(LineSolverResult result, string filePath, bool mixedMode = false)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var snp = mixedMode && result.Solve.MixedModeSnp is not null
            ? result.Solve.MixedModeSnp
            : result.Solve.SingleEndedSnp;
        using var writer = new StreamWriter(filePath, false, Encoding.UTF8);
        TouchstoneIO.Write(snp, writer);
    }

    public static string FormatRlgcCsv(LineSolverResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        bool diff = LineStructureCatalog.Info(result.Kind).IsDifferential;

        sb.AppendLine(diff
            ? "Freq_Hz,Zdiff_Ohm,Zodd_Ohm,Zeven_Ohm,Zcomm_Ohm,Eeff_Odd,Eeff_Even,R_Ohm_m,L_nH_m,G_S_m,C_pF_m,AlphaC_dB_m,AlphaD_dB_m,AlphaTot_dB_m,Delay_ps_mm,Sdd21_dB,Sdd11_dB"
            : "Freq_Hz,Z0_Ohm,Eeff,R_Ohm_m,L_nH_m,G_S_m,C_pF_m,AlphaC_dB_m,AlphaD_dB_m,AlphaTot_dB_m,Delay_ps_mm,S21_dB,S11_dB");

        foreach (var pt in result.Solve.Points)
        {
            double s21Db = 20.0 * Math.Log10(Math.Max((diff ? pt.Sdd21 : pt.S21).Magnitude, 1e-15));
            double s11Db = 20.0 * Math.Log10(Math.Max((diff ? pt.Sdd11 : pt.S11).Magnitude, 1e-15));
            if (diff)
            {
                sb.AppendLine(string.Format(inv,
                    "{0:G8},{1:F4},{2:F4},{3:F4},{4:F4},{5:F5},{6:F5},{7:G6},{8:F4},{9:G6},{10:F4},{11:F4},{12:F4},{13:F4},{14:F4},{15:F4},{16:F4}",
                    pt.FreqHz, pt.ZMag, pt.ZOdd, pt.ZEven, pt.ZComm, pt.Eeff, pt.EeffEven,
                    pt.RPerM, pt.LPerM * 1e9, pt.GPerM, pt.CPerM * 1e12,
                    pt.AlphaConductorDbPerM, pt.AlphaDielectricDbPerM, pt.AlphaTotalDbPerM,
                    pt.DelaySPerM * 1e9, s21Db, s11Db));
            }
            else
            {
                sb.AppendLine(string.Format(inv,
                    "{0:G8},{1:F4},{2:F5},{3:G6},{4:F4},{5:G6},{6:F4},{7:F4},{8:F4},{9:F4},{10:F4},{11:F4},{12:F4}",
                    pt.FreqHz, pt.ZMag, pt.Eeff,
                    pt.RPerM, pt.LPerM * 1e9, pt.GPerM, pt.CPerM * 1e12,
                    pt.AlphaConductorDbPerM, pt.AlphaDielectricDbPerM, pt.AlphaTotalDbPerM,
                    pt.DelaySPerM * 1e9, s21Db, s11Db));
            }
        }
        return sb.ToString();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────

    private static double[] BuildFrequencies(LineSolverRequest req)
    {
        if (req.ExplicitFrequenciesHz is { Count: > 0 } exp)
            return [.. exp];

        int n = Math.Clamp(req.PointCount, 2, 2001);
        double fMin = Math.Max(req.FreqMinHz, 1.0);
        double fMax = Math.Max(req.FreqMaxHz, fMin * 1.01);
        var f = new double[n];
        if (req.LogSpacing)
        {
            double l0 = Math.Log(fMin), l1 = Math.Log(fMax);
            for (int i = 0; i < n; i++)
                f[i] = Math.Exp(l0 + (l1 - l0) * i / (n - 1));
        }
        else
        {
            for (int i = 0; i < n; i++)
                f[i] = fMin + (fMax - fMin) * i / (n - 1);
        }
        return f;
    }

    private static double GetParam(LineStructureParameters p, GoalSeekParameter param) => param switch
    {
        GoalSeekParameter.TraceWidth       => p.W1,
        GoalSeekParameter.TraceSpacing     => p.S,
        GoalSeekParameter.SubstrateHeight1 => p.H1,
        GoalSeekParameter.CoplanarGap      => p.D1,
        _ => p.W1,
    };

    private static LineStructureParameters SetParam(
        LineStructureParameters p, GoalSeekParameter param, double value, double etchDelta) => param switch
    {
        GoalSeekParameter.TraceWidth       => p with { W1 = value, W2 = Math.Max(1e-6, value - etchDelta) },
        GoalSeekParameter.TraceSpacing     => p with { S = value },
        GoalSeekParameter.SubstrateHeight1 => p with { H1 = value },
        GoalSeekParameter.CoplanarGap      => p with { D1 = value },
        _ => p,
    };

    private static int FindGround(IReadOnlyList<StackupLayer> layers, int start, int step)
    {
        for (int i = start; i >= 0 && i < layers.Count; i += step)
            if (layers[i].Kind == StackupKind.Conductor && layers[i].IsGroundReference)
                return i;
        return -1;
    }

    private static (double HeightM, double Er, double TanD) SumDielectric(
        IReadOnlyList<StackupLayer> layers, int fromInclusive, int toExclusive)
    {
        double hSum = 0.0;
        double erWeight = 0.0;
        double tdWeight = 0.0;
        for (int i = Math.Max(0, fromInclusive); i < Math.Min(layers.Count, toExclusive); i++)
        {
            var l = layers[i];
            if (l.Kind != StackupKind.Dielectric) continue;
            double h = l.ThicknessDbu * StackPerDbu;
            if (h <= 0) continue;
            hSum += h;
            erWeight += h * Math.Max(l.Epsr, 1.0);
            tdWeight += h * Math.Max(l.TanD, 0.0);
        }
        if (hSum <= 0) return (0.0, 1.0, 0.0);
        return (hSum, erWeight / hSum, tdWeight / hSum);
    }
}
