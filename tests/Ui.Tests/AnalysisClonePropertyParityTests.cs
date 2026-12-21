using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using CircuitRF.Core.Design;
using CircuitRF.Ui.Commands.Analysis;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// The crash this guards: pasting a Loadpull Pursuit card threw
/// <c>NotSupportedException: Cannot clone analysis type LoadpullPursuitAnalysis</c> from
/// <see cref="DuplicateAnalysisCommand.CloneAnalysis"/> — reached from Paste, not just Duplicate.
///
/// Two distinct failures are covered, because fixing only the first leaves the second live:
///   1. A subtype with no arm at all — the crash. Enumerated by REFLECTION over the Core assembly,
///      so a subtype added later fails here rather than at a user's paste.
///   2. An arm that exists and drops a property — silent, and worse: the pasted card looks right
///      and simulates something else. Compared property-by-property, again by reflection, so a
///      property added later is caught without anyone remembering to extend a list.
/// </summary>
public sealed class AnalysisClonePropertyParityTests
{
    // ── Sample instances, one per concrete Analysis subtype ────────────────────
    // Every value is deliberately NON-default, so a clone arm that forgets a property fails
    // rather than coincidentally matching the constructor default.

    private static Dictionary<Type, Analysis> Samples() => new()
    {
        [typeof(DcAnalysis)] = new DcAnalysis("DC1") { Enabled = false },

        [typeof(FieldsAnalysis)] = new FieldsAnalysis("FLD1")
        {
            Enabled     = false,
            Block       = "X1.EM1",
            FreqExpr    = "128",
            FreqUnit    = "MHz",
            DriveExpr   = "1,2",
            WeightsExpr = "1,polar(1,-90)",
            Norm        = FieldsAnalysis.NormAvailable,
            AverageExpr = "no",
        },

        [typeof(TrlAnalysis)] = new TrlAnalysis("CAL1")
        {
            Enabled = false, Thru = "X1.THRU", Reflect = "REFL", Line = "LINE2", ReflectType = TrlAnalysis.ReflectOpen,
            FixtureA = "fix/a.s2p", FixtureB = "fix/b.s2p",
        },

        [typeof(TransientAnalysis)] = new TransientAnalysis("TR1")
        {
            Enabled = false, StopExpr = "tstop", StepExpr = "1n", StartExpr = "2n", MaxStepExpr = "5n", Method = TransientAnalysis.MethodGear2,
            RelTolExpr = "1e-4", VTolExpr = "1e-7", ITolExpr = "1e-13", InitialState = TransientAnalysis.InitialZero, IcExpr = "out=0, b=1.2",
            Solver = TransientAnalysis.SolverNgspice, SaveSteps = "yes", MaxStepsExpr = "1000", SpiceOptions = "gmin=1e-15",
            SpiceLines = "rlgc", SpiceLineFreq = "2e9", SpiceFit = "yes", NoiseExpr = "yes", NoiseFMaxExpr = "5e6", NoiseSeedExpr = "7",
            Store = TransientAnalysis.StoreRf, StoreHarmExpr = "5", MeasureFromExpr = "200n",
        },

        [typeof(OscillatorAnalysis)] = new OscillatorAnalysis("OSC1")
        {
            Enabled = false, Probe = "X1.OP", FguessExpr = "fv*1.1", FstartExpr = "0.8", FstopExpr = "1.4", Unit = "MHz",
            MaxHarmonicExpr = "11", FFTOverSampleExpr = "2", TolExpr = "1e-9", AguessExpr = "0.3",
            PhaseNoise = true, PnStartExpr = "1 kHz", PnStopExpr = "fs/4", PnNptsExpr = "31", PnLog = false, PnPortExpr = "2",
        },

        [typeof(DpdAnalysis)] = new DpdAnalysis("DPD1")
        {
            Enabled = false,
            Values  = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                      { ["Envelope"] = "ENV2", ["Model"] = "GMP", ["K"] = "7", ["Cfr"] = "7.5", ["CorrectionBW"] = "100MHz" },
        },

        [typeof(EnvelopeAnalysis)] = new EnvelopeAnalysis("ENV1")
        {
            Enabled = false, StopExpr = "250e-6", StepExpr = "1e-9", Accuracy = "fine", MaxHarmExpr = "6",
            MaxMixOrderExpr = "9", Probes = "n_out,n_bias", ZmeasExpr = "25", SegmentsExpr = "3",
            WarmupExpr = "4e-6", StartExpr = "1e-6", TolExpr = "1e-7", SaveWaveforms = "no", Envelope = "single",
            NoiseExpr = "yes", SeedExpr = "42", SeedPerPointExpr = "yes", EvmSplitExpr = "yes",
        },

        [typeof(SParameterAnalysis)] = new SParameterAnalysis(
            "SP1", new[] { new FrequencySpec("1", "2", 11, SweepKind.Log, "GHz", "GHz") })
        {
            Enabled = false, MarginThresholdExpr = "-20", NdfExpr = "yes", PassiveVarsExpr = "gm",
            PassiveParamsExpr = "X1.gmscale", NoiseExpr = "yes", NoiseContribExpr = "yes",
        },

        [typeof(AcAnalysis)] = new AcAnalysis("AC1", new FrequencySpec("1", "2", 11, SweepKind.Log, "GHz", "GHz"))
        {
            Enabled = false, Solver = Analysis.SolverNgspice,
        },

        [typeof(HarmonicBalanceAnalysis)] = new HarmonicBalanceAnalysis("HB1")
        {
            Enabled           = false,
            ToneExpr          = "3.7",
            ToneUnit          = "GHz",
            NumFreqsExpr      = "2",
            ToneExprs         = ["3.7", "3.71"],
            ToneUnits         = ["GHz", "GHz"],
            MaxMixOrderExpr   = "9",
            MaxHarmonicExpr   = "11",
            FFTOverSampleExpr = "4",
            TolExpr           = "1e-9",
            DriveSteppingExpr = "Always",
            GuardHarmonicExpr = "2",
            LambdaExpr        = "0.5",
            MaxIterExpr       = "250",
            MarginThresholdExpr = "-25",
            SsStartExpr       = "1",
            SsStopExpr        = "2",
            SsStepExpr        = "0.1",
            SsNptsExpr        = "11",
            SsUnit            = "GHz",
            SsLogExpr         = "true",
            SsMaxHarmExpr     = "3",
            NoiseExpr         = "yes",
            NoiseInExpr       = "3",
            NoiseOutExpr      = "4",
            NoiseSidebandExpr = "-1",
            NoiseContribExpr  = "yes",
        },

        [typeof(LoadpullAnalysis)] = new LoadpullAnalysis("LP1")
        {
            Enabled           = false,
            ToneExpr          = "3.7",
            ToneUnit          = "GHz",
            LoadTunerName     = "TL1",
            SourceTunerName   = "TS1",
            GridPath          = "/grids/load.gam",
            PinStartExpr      = "-5",
            PinMaxExpr        = "25",
            MaxHarmonicExpr   = "7",
            SweepExpr         = "Source",
            TuneHarmExpr      = "2",
            CompressionExpr   = "1",
            GainTypeExpr      = "Gp",
            PinStepExpr       = "0.25",
            TickleExpr        = "off",
            MaxIterExpr       = "250",
            FFTOverSampleExpr = "4",
            TolExpr           = "1e-9",
            DriveSteppingExpr = "Always",
            GuardHarmonicExpr = "2",
            ContinuityMarginExpr = "1.5",
            WorkersExpr       = "3",
            NoiseExpr         = "yes",
            NoiseFreqExpr     = "2.4",
            NoiseFreqUnit     = "GHz",
            NoiseInExpr       = "TS2",
            NoiseOutExpr      = "3",
            NoiseSidebandExpr = "-1",
            ToneSpacingExpr   = "10",
            ToneSpacingUnit   = "MHz",
            MaxMixOrderExpr   = "7",
            SourceDirectory   = "/designs/amp",
        },

        [typeof(LoadpullPursuitAnalysis)] = new LoadpullPursuitAnalysis("LPP1")
        {
            Enabled                   = false,
            ToneExpr                  = "3.7",
            ToneUnit                  = "GHz",
            LoadTunerName             = "TL1",
            SourceTunerName           = "TS1",
            PinStartExpr              = "-5",
            PinMaxExpr                = "25",
            MaxHarmonicExpr           = "7",
            SweepExpr                 = "Source",
            TuneHarmExpr              = "2",
            CompressionExpr           = "1",
            GainTypeExpr              = "Gp",
            PinStepExpr               = "0.25",
            TickleExpr                = "off",
            MaxIterExpr               = "250",
            FFTOverSampleExpr         = "4",
            TolExpr                   = "1e-9",
            DriveSteppingExpr         = "Always",
            GuardHarmonicExpr         = "2",
            ContinuityMarginExpr      = "1.5",
            WorkersExpr               = "3",
            NoiseExpr         = "yes",
            NoiseFreqExpr     = "2.4",
            NoiseFreqUnit     = "GHz",
            NoiseInExpr       = "TS2",
            NoiseOutExpr      = "3",
            NoiseSidebandExpr = "-1",
            EffTypeExpr               = "PAE",
            ZsourceOBOExpr            = "8",
            SearchMethodExpr          = "Simplex",
            OutputGridPath            = "/grids/out.gam",
            Vswr1Expr                 = "2.5",
            Vswr1ResolutionExpr       = "8",
            Vswr2Expr                 = "4",
            Vswr2ResolutionExpr       = "12",
            KeepNonconvergingExpr     = "true",
            NonconvergentVswrExpr     = "1.25",
            CreateLoadpullResultExpr  = "false",
            LoadpullResultZsourceExpr = "MXP",
            SourceDirectory           = "/designs/amp",
        },

        [typeof(ParametricSweepAnalysis)] = new ParametricSweepAnalysis(
            "SWP1", "Vgs", new SweepSpec(-3, -1, 21, SweepAxisMode.PointCount, SweepKind.Linear, ""), "HB1")
        { Enabled = false },
    };

    // ── 1. Every concrete Analysis subtype has a clone arm ────────────────────

    [Fact]
    public void EveryAnalysisSubtype_HasACloneArm_AndTheSampleSetCoversThemAll()
    {
        var subtypes = typeof(Analysis).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Analysis)) && !t.IsAbstract)
            .OrderBy(t => t.Name)
            .ToList();

        // Guard against the whole test passing vacuously if the reflection query ever goes blank.
        Assert.True(subtypes.Count >= 6, $"Expected at least 6 Analysis subtypes, found {subtypes.Count}.");

        var samples = Samples();
        var missing = subtypes.Where(t => !samples.ContainsKey(t)).Select(t => t.Name).ToList();
        Assert.True(missing.Count == 0,
            "This test has no sample for: " + string.Join(", ", missing) +
            ". Add one, and a CloneAnalysis arm to match.");

        foreach (var t in subtypes)
        {
            var clone = DuplicateAnalysisCommand.CloneAnalysis(samples[t], "renamed");
            Assert.IsType(t, clone);
            Assert.Equal("renamed", clone.Name);
        }
    }

    // ── 2. A clone arm carries every property across ───────────────────────────

    [Fact]
    public void CloningAnAnalysis_CarriesEveryPropertyExceptTheName()
    {
        foreach (var (type, source) in Samples())
        {
            // ParametricSweepAnalysis is the one type whose inner link is deliberately retargeted
            // by the caller, so it is compared with its own inner name passed back in.
            string? inner = source is ParametricSweepAnalysis psa ? psa.InnerAnalysisName : null;
            var clone = DuplicateAnalysisCommand.CloneAnalysis(source, "renamed", inner);

            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (p.Name == nameof(Analysis.Name)) continue;

                object? a = p.GetValue(source), b = p.GetValue(clone);
                Assert.True(ValuesMatch(a, b),
                    $"{type.Name}.{p.Name} was not carried across: " +
                    $"expected {Describe(a)}, clone has {Describe(b)}.");
            }
        }
    }

    // ── 3. The CLI's override rebuild carries every property it does not override ──

    /// <summary>The run verbs rebuild an HB or loadpull directive field by field to apply --maxharm and the like; a field
    /// missing there drops that key from the run in silence (the noise keys were, once).</summary>
    [Fact]
    public void CliOverrideRebuild_CarriesEveryPropertyItDoesNotOverride()
    {
        var samples = Samples();
        foreach (var type in new[] { typeof(HarmonicBalanceAnalysis), typeof(LoadpullAnalysis), typeof(LoadpullPursuitAnalysis) })
        {
            var source = samples[type];
            var tb = new TestBench("TB");
            tb.Analyses.Add(source);
            var rebuilt = source is HarmonicBalanceAnalysis
                ? CircuitRF.Cli.CliEntry.ApplyHbOverrides(tb, source, 13, null, null, null)
                : CircuitRF.Cli.CliEntry.ApplyLoadpullOverrides(tb, source, null, null, 13, null, null, null, null, null, null);
            Assert.NotSame(source, rebuilt);

            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (p.Name == "MaxHarmonicExpr") { Assert.Equal("13", p.GetValue(rebuilt)); continue; }
                object? a = p.GetValue(source), b = p.GetValue(rebuilt);
                Assert.True(ValuesMatch(a, b),
                    $"{type.Name}.{p.Name} was dropped by the CLI's override rebuild: expected {Describe(a)}, got {Describe(b)}.");
            }
        }
    }

    // ── Comparison helpers ────────────────────────────────────────────────────

    private static bool ValuesMatch(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is string) return Equals(a, b);

        // SweepSpec has no value equality; compare its own readable properties one level down.
        if (a is SweepSpec || a is FrequencySpec)
            return a.GetType() == b.GetType() &&
                   a.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                    .All(p => ValuesMatch(p.GetValue(a), p.GetValue(b)));

        if (a is IEnumerable ea && b is IEnumerable eb)
        {
            var la = ea.Cast<object?>().ToList();
            var lb = eb.Cast<object?>().ToList();
            return la.Count == lb.Count && la.Zip(lb).All(pair => ValuesMatch(pair.First, pair.Second));
        }

        return Equals(a, b);
    }

    private static string Describe(object? v) => v switch
    {
        null            => "<null>",
        string s        => $"\"{s}\"",
        IEnumerable e   => "[" + string.Join(", ", e.Cast<object?>().Select(Describe)) + "]",
        IFormattable f  => f.ToString(null, CultureInfo.InvariantCulture),
        _               => v.ToString() ?? "<?>",
    };
}
