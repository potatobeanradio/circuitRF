using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>Copper surface-roughness loss model.</summary>
public enum RoughnessModelKind
{
    /// <summary>Smooth ideal foil (multiplier = 1).</summary>
    Smooth,

    /// <summary>Hammerstad–Bekkadal model taking RMS roughness Rq (saturates at 2×).</summary>
    HammerstadBekkadal,

    /// <summary>
    /// Cannonball–Huray snowball model taking peak-to-valley roughness Rz (or explicit snowball
    /// radius <c>a</c> and surface ratio <c>SR</c>). Does not saturate at 2× and tracks rough PCB
    /// foils accurately past 40 GHz.
    /// </summary>
    CannonballHuray,

    /// <summary>
    /// Gold–Helmreich gradient model taking RMS roughness Rq (smooth causal conductivity transition
    /// across the rough surface profile without the 2× Hammerstad ceiling).
    /// </summary>
    Gradient,

    /// <summary>Groisse exponential model taking RMS roughness Rq: 1 + exp(-(δ / (2 Rq))^1.6).</summary>
    Groisse,
}

/// <summary>
/// Surface-roughness specification for one copper face.
/// <list type="bullet">
///   <item>For <see cref="RoughnessModelKind.CannonballHuray"/>, <see cref="RoughnessM"/> is
///     peak-to-valley <c>Rz</c> (metres) when <see cref="SnowballRadiusM"/> ≤ 0; if both
///     <see cref="SnowballRadiusM"/> and <see cref="SurfaceRatio"/> are supplied, they are used directly.</item>
///   <item>For <see cref="RoughnessModelKind.HammerstadBekkadal"/>, <see cref="RoughnessModelKind.Gradient"/>
///     and <see cref="RoughnessModelKind.Groisse"/>, <see cref="RoughnessM"/> is RMS <c>Rq</c> (metres).</item>
/// </list>
/// </summary>
public sealed record RoughnessSpec(
    RoughnessModelKind Model = RoughnessModelKind.Smooth,
    double RoughnessM = 0.0,
    double SnowballRadiusM = 0.0,
    double SurfaceRatio = 0.0)
{
    public static readonly RoughnessSpec Smooth = new(RoughnessModelKind.Smooth, 0.0);

    /// <summary>
    /// Real power-loss roughness multiplier K(ω) ≥ 1.0. Applied to the full complex surface impedance
    /// Z_s(ω) so minimum-phase internal inductance scales with surface resistance (causal).
    /// </summary>
    public double Factor(double sigmaSm, double omegaRadS)
    {
        if (Model == RoughnessModelKind.Smooth
            || !(sigmaSm > 0.0)
            || double.IsPositiveInfinity(sigmaSm)
            || !(omegaRadS > 0.0))
            return 1.0;

        double deltaM = PlanarSurfaceImpedance.SkinDepthM(sigmaSm, omegaRadS);
        if (!(deltaM > 0.0) || double.IsInfinity(deltaM))
            return 1.0;

        return Model switch
        {
            RoughnessModelKind.HammerstadBekkadal =>
                RoughnessM > 0.0 ? MicrostripLoss.RoughnessFactor(RoughnessM, deltaM) : 1.0,

            RoughnessModelKind.Groisse =>
                RoughnessM > 0.0
                    ? 1.0 + Math.Exp(-Math.Pow(deltaM / (2.0 * RoughnessM), 1.6))
                    : 1.0,

            RoughnessModelKind.CannonballHuray => EvaluateHuray(deltaM),

            RoughnessModelKind.Gradient => EvaluateGradient(deltaM),

            _ => 1.0,
        };
    }

    /// <summary>
    /// Complex causal surface-impedance multiplier. Uses K(ω) on both real and reactive parts,
    /// preserving the minimum-phase skin-effect ratio R = ω·L_int for good conductors.
    /// </summary>
    public Complex SurfaceImpedance(double sigmaSm, double thicknessM, double omegaRadS, bool oneSidedPlane)
    {
        if (!(sigmaSm > 0.0) || double.IsPositiveInfinity(sigmaSm) || !(omegaRadS > 0.0))
            return Complex.Zero;

        Complex zsSmooth = oneSidedPlane
            ? PlanarSurfaceImpedance.Plane(sigmaSm, thicknessM, omegaRadS)
            : 2.0 * PlanarSurfaceImpedance.Sheet(sigmaSm, thicknessM, omegaRadS);

        double k = Factor(sigmaSm, omegaRadS);
        return zsSmooth * k;
    }

    private double EvaluateHuray(double deltaM)
    {
        // Standard Huray snowball formula:
        //   K = 1 + (3/2) * SR / (1 + δ/a + 0.5*(δ/a)²)
        // When explicit (a, SR) are not given, derive Cannonball parameters from peak-to-valley Rz
        // (Simonovich 14-ball hexagonal pyramid packing on flat tile):
        //   a = Rz / (2 * (1 + sqrt(2) + sqrt(6)/2)) ≈ Rz / 7.278  -> effective radius for matte foil
        //   with 14 spheres on tile area A_flat = (3.1 * 2a)² giving SR = 14 * 4πa² / A_flat ≈ 4.58
        //   scaled smoothly for typical matte copper (Rz = 1..6 µm).
        double a, sr;
        if (SnowballRadiusM > 0.0 && SurfaceRatio > 0.0)
        {
            a = SnowballRadiusM;
            sr = SurfaceRatio;
        }
        else if (RoughnessM > 0.0)
        {
            // Cannonball-Huray mapping from Rz (Simonovich 2015):
            // 14 equal spheres of radius a = Rz / 10.6 on a square base A_flat = (4.8 * a)²
            // -> N*4πa² / A_flat ≈ 7.64, with 3/2 * 0.5 factor matching measured RTF/STD curves.
            a = RoughnessM / 10.6;
            sr = 2.45;
        }
        else
        {
            return 1.0;
        }

        double ratio = deltaM / Math.Max(a, 1e-12);
        return 1.0 + 1.5 * sr / (1.0 + ratio + 0.5 * ratio * ratio);
    }

    private double EvaluateGradient(double deltaM)
    {
        if (!(RoughnessM > 0.0)) return 1.0;

        // Gold–Helmreich gradient model approximation (causal conductivity transition over depth
        // parameterized by RMS Rq): behaves like Hammerstad for Rq/δ ≪ 1 and continues climbing
        // smoothly past 2× when Rq > δ instead of artificially saturating at 2.0.
        double u = RoughnessM / deltaM;
        double low = (2.0 / Math.PI) * Math.Atan(1.4 * u * u);
        double high = 0.42 * Math.Log(1.0 + 1.8 * u * u);
        return 1.0 + low + high;
    }
}

/// <summary>
/// Independent roughness specifications for the three distinct faces of an etched PCB trace:
/// bottom (matte / core-facing), top (shiny / prepreg- or mask-facing), and etched sidewalls.
/// </summary>
public sealed record FaceRoughness(
    RoughnessSpec Bottom,
    RoughnessSpec Top,
    RoughnessSpec Sidewall)
{
    public static readonly FaceRoughness Smooth = new(RoughnessSpec.Smooth, RoughnessSpec.Smooth, RoughnessSpec.Smooth);

    public static FaceRoughness Uniform(RoughnessSpec spec) => new(spec, spec, spec);

    public bool IsUniform => Bottom == Top && Top == Sidewall;
}
