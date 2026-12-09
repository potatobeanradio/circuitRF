using System.Numerics;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>Frequency-dependence model for a dielectric layer's complex permittivity.</summary>
public enum DielectricDispersionKind
{
    /// <summary>Constant εᵣ and tanδ across all frequencies (matches baseline <see cref="EmMaterial"/>).</summary>
    Constant,

    /// <summary>
    /// Causal wideband Debye (Djordjevic–Sarkar) dispersion anchored at (<c>ErRef</c>, <c>TanDRef</c>)
    /// at <c>FreqRefHz</c> over the relaxation pole band [<c>F1Hz</c>, <c>F2Hz</c>]. Satisfies
    /// Kramers–Kronig causality across 1 kHz – 100+ GHz.
    /// </summary>
    WidebandDebye,

    /// <summary>Piecewise log-frequency tabulated (<c>FreqHz</c>, <c>Er</c>, <c>TanD</c>) data.</summary>
    Tabular,
}

/// <summary>One measured or datasheet entry in an extended substrate frequency table.</summary>
public readonly record struct DielectricTablePoint(double FreqHz, double EpsR, double TanD);

/// <summary>
/// Evaluates a dielectric layer's complex permittivity ε*(f) = ε'(f) − j·ε''(f) at any frequency.
/// </summary>
public sealed record DispersiveDielectric(
    double EpsRRef,
    double TanDRef = 0.0,
    DielectricDispersionKind Kind = DielectricDispersionKind.Constant,
    double FreqRefHz = 1.0e9,
    double F1Hz = 1.0e4,
    double F2Hz = 1.0e12,
    IReadOnlyList<DielectricTablePoint>? Table = null)
{
    public static readonly DispersiveDielectric Air = new(1.0, 0.0, DielectricDispersionKind.Constant);

    public bool IsFrequencyDependent =>
        Kind switch
        {
            DielectricDispersionKind.Constant => false,
            DielectricDispersionKind.WidebandDebye => TanDRef > 0.0 && EpsRRef > 1.0,
            DielectricDispersionKind.Tabular => Table is { Count: >= 2 },
            _ => false,
        };

    /// <summary>Evaluates the material at <paramref name="freqHz"/> (returns static/ref values at f ≤ 0).</summary>
    public EmMaterial Evaluate(double freqHz)
    {
        if (Kind == DielectricDispersionKind.Constant || !(freqHz > 0.0))
            return new EmMaterial(EpsRRef, TanDRef);

        if (Kind == DielectricDispersionKind.WidebandDebye)
            return EvaluateWidebandDebye(freqHz);

        if (Kind == DielectricDispersionKind.Tabular && Table is { Count: > 0 } pts)
            return EvaluateTabular(freqHz, pts);

        return new EmMaterial(EpsRRef, TanDRef);
    }

    private EmMaterial EvaluateWidebandDebye(double freqHz)
    {
        if (!(TanDRef > 0.0) || !(EpsRRef > 1.0))
            return new EmMaterial(EpsRRef, Math.Max(0.0, TanDRef));

        double f1 = Math.Max(1.0, F1Hz);
        double f2 = Math.Max(f1 * 10.0, F2Hz);
        double fRef = FreqRefHz > 0.0 ? FreqRefHz : 1.0e9;

        // Wideband Debye:
        //   ε*(f) = ε_∞ + (Δε / ln(f2/f1)) · ln((f2 + j·f) / (f1 + j·f))
        // Splitting into real and imaginary parts:
        //   Re(f) = 0.5 · ln((f2² + f²) / (f1² + f²)) / ln(f2/f1)
        //   Im(f) = -(atan(f/f1) - atan(f/f2)) / ln(f2/f1)
        // Anchored so Re[ε*(fRef)] = EpsRRef and -Im[ε*(fRef)] / Re[ε*(fRef)] = TanDRef exactly.
        double lnSpan = Math.Log(f2 / f1);
        double reRef = 0.5 * Math.Log((f2 * f2 + fRef * fRef) / (f1 * f1 + fRef * fRef)) / lnSpan;
        double imMagRef = (Math.Atan(fRef / f1) - Math.Atan(fRef / f2)) / lnSpan;

        if (!(imMagRef > 1e-15))
            return new EmMaterial(EpsRRef, TanDRef);

        double deltaEps = (EpsRRef * TanDRef) / imMagRef;
        double epsInf = EpsRRef - deltaEps * reRef;

        double reAt = 0.5 * Math.Log((f2 * f2 + freqHz * freqHz) / (f1 * f1 + freqHz * freqHz)) / lnSpan;
        double imMagAt = (Math.Atan(freqHz / f1) - Math.Atan(freqHz / f2)) / lnSpan;

        double er = Math.Max(1.0001, epsInf + deltaEps * reAt);
        double epsImag = Math.Max(0.0, deltaEps * imMagAt);
        return new EmMaterial(er, epsImag / er);
    }

    private static EmMaterial EvaluateTabular(double freqHz, IReadOnlyList<DielectricTablePoint> table)
    {
        if (table.Count == 1)
            return new EmMaterial(table[0].EpsR, table[0].TanD);

        var sorted = table.OrderBy(p => p.FreqHz).ToArray();
        if (freqHz <= sorted[0].FreqHz)
            return new EmMaterial(sorted[0].EpsR, sorted[0].TanD);
        if (freqHz >= sorted[^1].FreqHz)
            return new EmMaterial(sorted[^1].EpsR, sorted[^1].TanD);

        double logF = Math.Log(freqHz);
        for (int i = 0; i + 1 < sorted.Length; i++)
        {
            var a = sorted[i];
            var b = sorted[i + 1];
            if (freqHz >= a.FreqHz && freqHz <= b.FreqHz)
            {
                double denom = Math.Log(Math.Max(b.FreqHz, 1e-30)) - Math.Log(Math.Max(a.FreqHz, 1e-30));
                double t = denom > 0 ? (logF - Math.Log(Math.Max(a.FreqHz, 1e-30))) / denom : 0.0;
                double er = a.EpsR + t * (b.EpsR - a.EpsR);
                double td = a.TanD + t * (b.TanD - a.TanD);
                return new EmMaterial(Math.Max(1.0, er), Math.Max(0.0, td));
            }
        }

        return new EmMaterial(sorted[^1].EpsR, sorted[^1].TanD);
    }
}
