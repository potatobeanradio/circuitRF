namespace CircuitRF.Core.Devices.Composed;

/// <summary>
/// The periphery scaling rules of D9, by NAME. A rule is stored in a <c>.cmodel</c> as one of these
/// spellings, and a name not here is refused by name (<see cref="CmodelFile"/>) — which is the room
/// left for later rules: each adds a name and its factor, nothing else.
///
/// <para>A device is <c>N</c> fingers of unit width <c>W</c>; the model was measured at <c>N0 × W0</c>. The rules are
/// the parts of an affine periphery law (PK-6 R-pk6-1): a part fixed, proportional to <c>N</c> or to <c>1/N</c>, to the
/// total periphery <c>N·W</c> or its inverse, and to <c>W/N</c> — a finger's own resistance grows with its length, and
/// the fingers are in parallel. Every rule is 1 at the base periphery, and the three that read no <c>W</c> are the
/// finger-count rules they always were.</para>
///
/// <para>Three more read the unit width alone or the core's own effective periphery. <c>perWidth</c> is <c>W/W0</c>: a
/// finger feed or manifold whose length is the finger's, the same however many fingers share it. The effective periphery
/// <c>N·(W+ΔW)</c> is the one the core scales by when the model states a width offset ΔW, and <c>perEffectivePeriphery</c>
/// and its inverse scale a network value with it — the access resistances, which spread with the channel's own current,
/// not with the drawn width. With no offset they are <c>perPeriphery</c> and <c>perPeripheryInverse</c>.</para>
/// </summary>
public static class PeripheryScaling
{
    public const string Fixed                    = "fixed";
    public const string PerFinger                = "perFinger";
    public const string PerFingerInverse         = "perFingerInverse";
    public const string PerPeriphery             = "perPeriphery";
    public const string PerPeripheryInverse      = "perPeripheryInverse";
    public const string PerWidthPerFingerInverse = "perWidthPerFingerInverse";
    public const string PerWidth                 = "perWidth";
    public const string PerEffectivePeriphery    = "perEffectivePeriphery";
    public const string PerEffectivePeripheryInverse = "perEffectivePeripheryInverse";

    /// <summary>Every rule this build knows, in the order a refusal lists them — the order a family fit breaks a tie in,
    /// the simpler first.</summary>
    public static readonly IReadOnlyList<string> Known =
        [Fixed, PerFinger, PerFingerInverse, PerPeriphery, PerPeripheryInverse, PerWidthPerFingerInverse,
         PerWidth, PerEffectivePeriphery, PerEffectivePeripheryInverse];

    public static bool IsKnown(string rule) => Known.Contains(rule, StringComparer.Ordinal);

    /// <summary>True for a rule that reads the unit width.</summary>
    public static bool ReadsWidth(string rule) =>
        rule is PerPeriphery or PerPeripheryInverse or PerWidthPerFingerInverse or PerWidth or PerEffectivePeriphery or PerEffectivePeripheryInverse;

    /// <summary>True for a rule that reads the model's width offset ΔW.</summary>
    public static bool ReadsOffset(string rule) => rule is PerEffectivePeriphery or PerEffectivePeripheryInverse;

    /// <summary>What a network value is multiplied by at <paramref name="n"/> fingers of a model
    /// measured at <paramref name="n0"/>, at the base unit width.</summary>
    public static double Factor(string rule, int n, int n0) => Factor(rule, n, n0, 1.0);

    /// <summary>What a network value is multiplied by at <paramref name="n"/> fingers of unit width
    /// <paramref name="widthRatio"/> × W0, for a model measured at <paramref name="n0"/> × W0 with a width offset of
    /// <paramref name="offsetRatio"/> × W0 (read by the effective-periphery rules alone).</summary>
    public static double Factor(string rule, int n, int n0, double widthRatio, double offsetRatio = 0.0) => rule switch
    {
        Fixed                    => 1.0,
        PerFinger                => (double)n / n0,
        PerFingerInverse         => (double)n0 / n,
        PerPeriphery             => (double)n / n0 * widthRatio,
        PerPeripheryInverse      => (double)n0 / n / widthRatio,
        PerWidthPerFingerInverse => (double)n0 / n * widthRatio,
        PerWidth                 => widthRatio,
        PerEffectivePeriphery    => CoreFactor(n, n0, widthRatio, offsetRatio),
        PerEffectivePeripheryInverse => 1.0 / CoreFactor(n, n0, widthRatio, offsetRatio),
        _ => throw new ArgumentException($"'{rule}' is not a known scaling rule.", nameof(rule)),
    };

    /// <summary>
    /// The core's factor at <paramref name="n"/> fingers of <paramref name="widthRatio"/> × W0, for a model measured at
    /// <paramref name="n0"/> × W0 with a width offset of <paramref name="offsetRatio"/> × W0 (ΔW / W0, 0 for none):
    /// <c>N·(W + ΔW) / (N0·(W0 + ΔW))</c>, the drawn periphery ratio when ΔW is 0.
    /// </summary>
    public static double CoreFactor(int n, int n0, double widthRatio, double offsetRatio) =>
        (double)n / n0 * (offsetRatio == 0 ? widthRatio : (widthRatio + offsetRatio) / (1.0 + offsetRatio));

    /// <summary>The rule's factor as text in <c>N</c>, <c>N0</c>, <c>W</c>, <c>W0</c>, for a report.</summary>
    public static string Formula(string rule) => rule switch
    {
        Fixed                    => "1",
        PerFinger                => "N/N0",
        PerFingerInverse         => "N0/N",
        PerPeriphery             => "N·W/(N0·W0)",
        PerPeripheryInverse      => "N0·W0/(N·W)",
        PerWidthPerFingerInverse => "W·N0/(W0·N)",
        PerWidth                 => "W/W0",
        PerEffectivePeriphery    => "N·(W+ΔW)/(N0·(W0+ΔW))",
        PerEffectivePeripheryInverse => "N0·(W0+ΔW)/(N·(W+ΔW))",
        _ => rule,
    };
}
