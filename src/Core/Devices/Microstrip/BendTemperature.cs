namespace CircuitRF.Core.Devices.Microstrip;

// How much hotter or cooler a bend runs than the straight line that feeds it: MBEND, MMITER and MCURVE.
//
// Three things set it, and they oppose each other:
//   - The current crowds at the inside corner. At DC the strip's current is even and the corner's square of copper carries it over a
//     shorter way than its centre line (0.56 of a square, not 1), so an unmitred corner makes LESS heat than the line it replaces. At RF the
//     line's current is at its edges already, and the corner moves part of the outer edge's share to the inner one.
//   - The copper at the outside corner carries little current and still takes heat to the board. A chamfer removes it, and narrows
//     the strip where the current is densest.
//   - The foil carries heat along itself before the board takes it, over λ = √(k_foil·T·W/G'), G' being the line's conductance to the
//     baseplate (TraceTemperature). 35 µm copper on 0.5 mm laminate: λ ≈ 2.7 mm, over twice a 50 Ω line's width, so the corner is
//     read at the average of a few millimetres of trace and not at its own loss density, which is hundreds of times higher.
//
// The table is E = (the bend's hottest rise)/(the line's rise at the same current) − 1, for DC (even) and RF (edge-crowded) current,
// over λ/W, W/h, the angle and the chamfer or the radius. It was solved once, on a thin foil in plan:
//   - DC current: the sheet's own flow. RF current: the sheet current whose field has no component through the strip, over the ground
//     plane's image, its loss taken on the two faces separately. The strip's edge is resolved to W/170; an eightfold
//     change of that moves E by 0.03 at λ = 1.2·W and 0.01 at 2.4·W.
//   - Heat: conduction in the foil, and the laminate's exact response to heat on its top face (insulated top, baseplate at h).
// The line's own rise stays the closed form's, so a bend and its line agree where the corner adds nothing. A curve of R/W → ∞
// and a square corner of 0° are the line.
//
// The dielectric's heat is not scaled: it is made where the field is, and the same field shape carries it to the baseplate.
//
// Not covered: two arms close enough to heat each other (a hairpin), a foil too thin or a strip too wide for λ > 0.15·W (E is held
// there, which reads low), and the bend's extra heat in the line beside it, which knows nothing of the bend.

/// <summary>What a bend adds to its line's heat along its mean path.</summary>
/// <param name="HalfLengthM">Half the mean path, pin to pin, m.</param>
/// <param name="PlaneM">Where the corner itself ends, m from the middle: the plane through the inside corner, or a curve's end.</param>
/// <param name="SpreadM">λ, the length over which the foil spreads heat along itself, m.</param>
/// <param name="DcExcess">E for a current even across the strip, at the hottest place.</param>
/// <param name="RfExcess">E for a current at the strip's edges.</param>
/// <param name="Arc">A curve: its heat is spread over the arc instead of at one corner.</param>
public sealed record TraceBend(double HalfLengthM, double PlaneM, double SpreadM, double DcExcess, double RfExcess, bool Arc)
{
    /// <summary>The sharpest turn the table holds, degrees; a sharper one is read here.</summary>
    public const double MaxAngleDeg = 120;

    /// <summary>The share of the excess at <paramref name="zM"/> from pin 1, 1 at the middle.</summary>
    public double Shape(double zM)
    {
        double d = Math.Abs(zM - HalfLengthM);
        if (Arc)
        {
            // even extra heat over the arc, in a foil that spreads it over λ and runs on past both ends
            double fall = Math.Exp(-HalfLengthM / SpreadM);
            return (1 - fall * Math.Cosh(Math.Min(d, HalfLengthM) / SpreadM)) / (1 - fall);
        }
        return Math.Exp(-Math.Max(0, d - PlaneM) / SpreadM);
    }

    /// <summary>The place whose current heats <paramref name="zM"/>: every section between a corner's planes meets at the inside corner,
    /// one place, taken at the middle.</summary>
    public double PlaceOf(double zM) => !Arc && Math.Abs(zM - HalfLengthM) <= PlaneM * (1 + 1e-9) ? HalfLengthM : zM;

    /// <summary>The foil's thermal conductivity from its electrical one at 20 °C (the Wiedemann-Franz ratio; 3 % high for copper, 8 % low
    /// for gold), W/(m·K).</summary>
    public static double FoilK(double sigma20) => 2.44e-8 * 293.15 * sigma20;

    /// <summary>λ for a strip on its board, m.</summary>
    public static double SpreadLength(double wM, double hM, double tM, double sigma20, double kBoard)
        => Math.Sqrt(FoilK(sigma20) * tM * wM / TraceTemperature.ThermalConductancePerM(wM, hM, tM, kBoard));

    /// <summary>A bend with a corner, square (<paramref name="miter"/> 0) or chamfered by the fraction <paramref name="miter"/> of its
    /// diagonal, as a trace along its mean path.</summary>
    public static TraceLine Corner(double wM, double hM, double tM, double epsR, double sigma, double tanD, double roughnessM,
                                   double angleDeg, double miter, TraceThermal thermal)
    {
        double angle = Math.Min(Math.Abs(angleDeg), MaxAngleDeg);
        double half = angle > 0 ? MicrostripMiterBend.PinOffset(wM, angle, miter) : 0;
        double spread = SpreadLength(wM, hM, tM, sigma, thermal.KWPerMK);
        double depth = Math.Clamp(miter / MicrostripMiterBend.MaxMiter(angle), 0, 1);
        double e(int rf) => Excess(CornerTable, CornerAngles, CornerDepths, angle, depth, wM / hM, spread / wM, rf);
        return Line(wM, hM, tM, epsR, sigma, tanD, roughnessM, thermal,
                    new TraceBend(half, MicrostripMiterBend.PlaneOffset(wM, angle), spread, e(0), e(1), false));
    }

    /// <summary>A curved bend of centre-line radius <paramref name="radiusM"/>, as a trace along its arc.</summary>
    public static TraceLine Curve(double wM, double hM, double tM, double epsR, double sigma, double tanD, double roughnessM,
                                  double angleDeg, double radiusM, TraceThermal thermal)
    {
        double angle = Math.Abs(angleDeg), read = Math.Min(angle, MaxAngleDeg), ratio = radiusM / wM;
        double half = MicrostripCurve.CentreLineLength(radiusM, angle) / 2, spread = SpreadLength(wM, hM, tM, sigma, thermal.KWPerMK);
        // past the gentlest radius in the table the crowding falls as W/R; past its sharpest angle a longer arc fills up as a fin does
        double scale = Math.Min(1, CurveRadii[^1] / ratio), r = Math.Clamp(ratio, CurveRadii[0], CurveRadii[^1]);
        if (angle > read) scale *= (1 - Math.Exp(-half / spread)) / (1 - Math.Exp(-half * read / angle / spread));
        double e(int rf) => scale * Excess(CurveTable, CurveAngles, CurveRadii, read, r, wM / hM, spread / wM, rf);
        return Line(wM, hM, tM, epsR, sigma, tanD, roughnessM, thermal, new TraceBend(half, half, spread, e(0), e(1), true));
    }

    private static TraceLine Line(double wM, double hM, double tM, double epsR, double sigma, double tanD, double roughnessM, TraceThermal thermal, TraceBend bend)
        => new(hM, tM, epsR, sigma, tanD, roughnessM, [new TraceSection(wM, 2 * bend.HalfLengthM)], thermal, null, bend);

    /// <summary>E at one geometry, by monotone cubics in the shape, the angle, ln(W/h) and ln(λ/W), outside which W/h is held, a longer λ
    /// takes E down as 1/λ (the corner's whole extra heat over 2λ of trace) and a shorter one holds it. At 0° a curve and a square corner
    /// are the line; a chamfer still narrows the strip, and keeps what it adds at the shallowest angle solved.</summary>
    private static double Excess(short[,,,,] table, double[] angles, double[] shapes, double angle, double shape, double wOverH, double spreadOverW, int rf)
    {
        double lnU = Math.Log(Math.Clamp(wOverH, WidthsOverH[0], WidthsOverH[^1]));
        double x = Math.Max(spreadOverW, Spreads[0]), lnX = Math.Log(Math.Min(x, Spreads[^1]));
        var byX = new double[Spreads.Length];
        var byU = new double[WidthsOverH.Length];
        var byA = new double[angles.Length];
        var byS = new double[shapes.Length];
        for (int ix = 0; ix < byX.Length; ix++)
        {
            for (int iu = 0; iu < byU.Length; iu++)
            {
                for (int ia = 1; ia < byA.Length; ia++)
                {
                    for (int s = 0; s < byS.Length; s++) byS[s] = table[rf, iu, ia - 1, s, ix];
                    byA[ia] = MicrostripMiterBend.Pchip(shapes, byS, shape);
                    if (ia == 1 && table == CornerTable) byA[0] = byA[1] - byS[0];
                }
                byU[iu] = MicrostripMiterBend.Pchip(angles, byA, angle);
            }
            byX[ix] = MicrostripMiterBend.Pchip(LnWidths, byU, lnU);
        }
        return MicrostripMiterBend.Pchip(LnSpreads, byX, lnX) / 1000 / x;
    }

    private static readonly double[] CornerAngles = [0, 30, 45, 90, 120], CurveAngles = [0, 45, 90, 120];
    private static readonly double[] WidthsOverH = [0.5, 2.2, 9];
    private static readonly double[] Spreads = [0.15, 0.3, 0.6, 1.2, 2.4, 4.8];
    private static readonly double[] LnWidths = [.. WidthsOverH.Select(v => Math.Log(v))], LnSpreads = [.. Spreads.Select(v => Math.Log(v))];

    /// <summary>Chamfer depths, as shares of <see cref="MicrostripMiterBend.MaxMiter"/> at the angle.</summary>
    private static readonly double[] CornerDepths = [0, 0.35, 0.55, 0.7, 0.85, 1];

    /// <summary>Curve radii, as R/W; 0.5 turns on its inside edge.</summary>
    private static readonly double[] CurveRadii = [0.5, 0.7, 1, 1.5, 2.5, 5];

    // 1000·E·λ/W, by [DC or RF, W/h, angle past 0°, shape, λ/W].
    private static readonly short[,,,,] CornerTable =
    {
        {
            {   // W/h 0.5
                { { 5, 9, 11, 5, -2, -4 }, { 26, 47, 74, 94, 104, 109 }, { 59, 110, 184, 254, 294, 313 }, { 97, 182, 311, 445, 526, 564 }, { 150, 283, 494, 724, 870, 933 }, { 230, 434, 764, 1141, 1384, 1479 } },
                { { 13, 21, 23, 9, -6, -12 }, { 24, 41, 57, 59, 55, 55 }, { 49, 86, 132, 162, 175, 182 }, { 80, 143, 227, 294, 327, 342 }, { 125, 228, 370, 494, 556, 580 }, { 194, 355, 585, 796, 899, 932 } },
                { { 55, 74, 61, 1, -56, -79 }, { 58, 78, 72, 27, -8, -18 }, { 75, 107, 118, 99, 85, 87 }, { 110, 167, 209, 221, 226, 236 }, { 188, 296, 403, 464, 488, 503 }, { 373, 600, 846, 991, 1021, 1018 } },
                { { 88, 110, 83, -23, -142, -202 }, { 86, 108, 82, -11, -100, -132 }, { 88, 112, 93, 19, -36, -44 }, { 100, 131, 123, 75, 49, 60 }, { 138, 190, 211, 200, 206, 234 }, { 251, 366, 459, 504, 534, 569 } },
            },
            {   // W/h 2.2
                { { 10, 14, 10, 0, -8, -13 }, { 42, 70, 98, 112, 118, 121 }, { 94, 165, 250, 313, 344, 360 }, { 151, 272, 429, 556, 621, 650 }, { 234, 426, 690, 917, 1033, 1074 }, { 361, 660, 1084, 1464, 1652, 1698 } },
                { { 23, 31, 21, -3, -21, -31 }, { 40, 61, 68, 61, 53, 49 }, { 79, 129, 171, 189, 195, 198 }, { 128, 215, 303, 354, 374, 383 }, { 201, 345, 503, 605, 643, 655 }, { 313, 542, 811, 987, 1045, 1052 } },
                { { 84, 91, 41, -49, -120, -160 }, { 88, 98, 57, -13, -63, -90 }, { 115, 141, 121, 78, 48, 34 }, { 172, 230, 244, 228, 213, 207 }, { 300, 427, 508, 523, 513, 506 }, { 610, 900, 1115, 1154, 1109, 1067 } },
                { { 130, 130, 45, -114, -268, -366 }, { 127, 127, 46, -97, -221, -296 }, { 131, 134, 61, -56, -146, -197 }, { 149, 161, 103, 16, -45, -76 }, { 209, 247, 221, 170, 137, 122 }, { 392, 508, 552, 532, 505, 492 } },
            },
            {   // W/h 9
                { { 31, 34, 22, 4, -7, -13 }, { 70, 101, 121, 129, 133, 135 }, { 137, 218, 300, 356, 385, 398 }, { 216, 357, 517, 636, 694, 717 }, { 336, 564, 843, 1060, 1159, 1184 }, { 529, 896, 1353, 1716, 1863, 1873 } },
                { { 57, 58, 32, -1, -22, -33 }, { 80, 95, 86, 70, 60, 55 }, { 131, 179, 205, 214, 218, 220 }, { 199, 289, 362, 401, 416, 422 }, { 302, 458, 605, 688, 715, 721 }, { 471, 731, 990, 1133, 1164, 1153 } },
                { { 142, 121, 39, -62, -134, -174 }, { 148, 130, 57, -23, -75, -103 }, { 186, 181, 130, 79, 48, 34 }, { 266, 292, 273, 246, 231, 224 }, { 453, 547, 584, 577, 560, 550 }, { 943, 1201, 1323, 1288, 1210, 1153 } },
                { { 201, 157, 33, -142, -295, -394 }, { 197, 154, 34, -125, -252, -331 }, { 203, 162, 50, -80, -173, -227 }, { 228, 194, 97, 0, -62, -95 }, { 311, 297, 232, 171, 137, 122 }, { 577, 632, 617, 571, 538, 521 } },
            },
        },
        {
            {   // W/h 0.5
                { { 69, 92, 92, 64, 37, 23 }, { 89, 127, 152, 151, 142, 136 }, { 123, 188, 257, 308, 332, 342 }, { 162, 258, 383, 499, 566, 596 }, { 217, 359, 564, 780, 914, 970 }, { 298, 509, 834, 1199, 1433, 1522 } },
                { { 114, 148, 144, 98, 57, 37 }, { 126, 167, 175, 146, 116, 101 }, { 153, 211, 248, 247, 236, 230 }, { 187, 268, 341, 378, 388, 391 }, { 236, 353, 482, 579, 621, 634 }, { 311, 481, 697, 883, 968, 990 } },
                { { 320, 382, 353, 234, 136, 99 }, { 323, 388, 365, 261, 184, 159 }, { 342, 415, 406, 328, 274, 262 }, { 385, 475, 491, 446, 413, 410 }, { 487, 616, 689, 694, 683, 684 }, { 712, 939, 1145, 1241, 1236, 1218 } },
                { { 574, 657, 599, 403, 233, 173 }, { 568, 654, 599, 418, 281, 248 }, { 573, 662, 612, 453, 351, 342 }, { 590, 682, 643, 511, 441, 451 }, { 633, 737, 721, 631, 597, 624 }, { 775, 916, 960, 932, 925, 957 } },
            },
            {   // W/h 2.2
                { { 88, 106, 88, 50, 21, 6 }, { 117, 158, 173, 164, 153, 147 }, { 167, 249, 327, 372, 391, 398 }, { 224, 356, 511, 629, 685, 707 }, { 307, 511, 783, 1011, 1123, 1159 }, { 430, 746, 1195, 1593, 1783, 1826 } },
                { { 143, 167, 134, 71, 26, 2 }, { 161, 196, 180, 135, 101, 84 }, { 201, 263, 284, 268, 251, 241 }, { 251, 349, 419, 441, 440, 437 }, { 326, 480, 628, 708, 728, 729 }, { 440, 681, 950, 1116, 1158, 1155 } },
                { { 382, 412, 307, 138, 17, -45 }, { 389, 422, 325, 176, 76, 25 }, { 418, 463, 387, 268, 190, 152 }, { 483, 553, 512, 423, 362, 333 }, { 633, 767, 797, 745, 690, 659 }, { 975, 1271, 1459, 1444, 1351, 1280 } },
                { { 666, 691, 513, 226, -1, -127 }, { 661, 690, 515, 246, 50, -52 }, { 670, 701, 534, 292, 131, 53 }, { 696, 733, 580, 370, 240, 180 }, { 763, 819, 699, 532, 433, 389 }, { 974, 1093, 1048, 923, 830, 784 } },
            },
            {   // W/h 9
                { { 87, 90, 61, 27, 5, -6 }, { 126, 155, 159, 152, 146, 143 }, { 193, 270, 339, 382, 402, 411 }, { 272, 407, 559, 668, 718, 736 }, { 387, 612, 891, 1104, 1196, 1217 }, { 569, 942, 1417, 1788, 1931, 1935 } },
                { { 139, 138, 88, 31, -4, -23 }, { 163, 174, 142, 102, 78, 65 }, { 217, 258, 262, 249, 238, 233 }, { 287, 369, 422, 440, 441, 440 }, { 393, 540, 671, 737, 752, 750 }, { 560, 816, 1072, 1203, 1220, 1200 } },
                { { 346, 310, 172, 17, -87, -144 }, { 355, 321, 192, 58, -27, -72 }, { 397, 375, 266, 160, 97, 66 }, { 489, 492, 415, 334, 285, 262 }, { 704, 772, 753, 690, 639, 609 }, { 1235, 1487, 1575, 1484, 1360, 1275 } },
                { { 575, 493, 270, 4, -203, -329 }, { 571, 492, 272, 22, -158, -263 }, { 583, 504, 291, 70, -76, -157 }, { 618, 543, 343, 153, 38, -22 }, { 718, 658, 486, 333, 246, 203 }, { 1034, 1034, 912, 772, 680, 632 } },
            },
        },
    };

    private static readonly short[,,,,] CurveTable =
    {
        {
            {   // W/h 0.5
                { { 15, 23, 27, 15, 3, -2 }, { 14, 23, 27, 17, 5, 1 }, { 12, 20, 25, 17, 7, 4 }, { 9, 16, 21, 15, 8, 7 }, { 5, 10, 13, 11, 7, 10 }, { 1, 3, 5, 5, 5, 13 } },
                { { 60, 83, 80, 42, 13, 7 }, { 43, 69, 76, 47, 23, 20 }, { 30, 50, 62, 43, 26, 26 }, { 18, 32, 43, 35, 25, 29 }, { 8, 15, 22, 21, 17, 25 }, { 2, 4, 7, 8, 8, 24 } },
                { { 97, 126, 116, 66, 39, 49 }, { 61, 97, 105, 71, 52, 65 }, { 39, 66, 82, 63, 51, 65 }, { 22, 39, 53, 46, 40, 53 }, { 9, 17, 26, 25, 23, 37 }, { 2, 4, 8, 9, 10, 29 } },
            },
            {   // W/h 2.2
                { { 25, 34, 27, 6, -10, -18 }, { 24, 33, 28, 8, -7, -15 }, { 20, 30, 26, 9, -4, -11 }, { 15, 23, 22, 9, -2, -7 }, { 8, 13, 14, 7, 0, -3 }, { 2, 4, 6, 3, 0, 0 } },
                { { 92, 105, 69, 7, -37, -60 }, { 69, 92, 68, 17, -21, -41 }, { 45, 67, 57, 19, -11, -27 }, { 25, 40, 40, 17, -3, -13 }, { 10, 16, 19, 9, -1, -6 }, { 2, 4, 6, 4, 0, 0 } },
                { { 144, 153, 94, 5, -57, -88 }, { 95, 124, 90, 20, -30, -56 }, { 56, 83, 71, 23, -14, -33 }, { 28, 45, 45, 18, -6, -18 }, { 10, 17, 20, 9, -2, -8 }, { 2, 4, 7, 4, 0, 0 } },
            },
            {   // W/h 9
                { { 59, 62, 38, 9, -10, -20 }, { 57, 62, 40, 12, -7, -16 }, { 49, 57, 39, 13, -3, -12 }, { 37, 47, 35, 14, 0, -8 }, { 22, 32, 27, 13, 2, -3 }, { 9, 14, 15, 9, 3, -1 } },
                { { 154, 138, 71, -1, -46, -70 }, { 127, 129, 76, 13, -27, -47 }, { 88, 104, 69, 20, -12, -29 }, { 53, 72, 56, 23, 0, -13 }, { 25, 38, 35, 17, 3, -5 }, { 9, 14, 16, 10, 3, -2 } },
                { { 221, 185, 88, -12, -76, -110 }, { 163, 165, 94, 13, -39, -66 }, { 102, 123, 84, 24, -15, -35 }, { 56, 77, 62, 25, -2, -17 }, { 25, 38, 35, 18, 2, -7 }, { 9, 14, 16, 10, 3, -2 } },
            },
        },
        {
            {   // W/h 0.5
                { { 115, 149, 147, 104, 64, 45 }, { 102, 141, 144, 102, 64, 46 }, { 87, 128, 136, 99, 63, 46 }, { 72, 110, 122, 92, 60, 46 }, { 54, 85, 100, 79, 53, 45 }, { 33, 54, 65, 54, 38, 40 } },
                { { 326, 393, 372, 275, 204, 183 }, { 225, 314, 320, 241, 179, 162 }, { 166, 250, 274, 214, 161, 148 }, { 120, 189, 220, 180, 139, 131 }, { 77, 125, 152, 131, 104, 104 }, { 40, 65, 81, 71, 58, 71 } },
                { { 585, 677, 636, 501, 429, 438 }, { 317, 447, 463, 371, 316, 326 }, { 216, 328, 368, 306, 260, 269 }, { 145, 230, 274, 237, 203, 211 }, { 87, 142, 176, 158, 136, 147 }, { 42, 69, 86, 77, 67, 88 } },
            },
            {   // W/h 2.2
                { { 145, 170, 139, 79, 36, 14 }, { 132, 163, 136, 79, 37, 15 }, { 114, 149, 129, 76, 37, 17 }, { 92, 128, 116, 70, 36, 18 }, { 65, 95, 91, 58, 31, 18 }, { 36, 54, 55, 37, 21, 15 } },
                { { 394, 429, 337, 196, 102, 56 }, { 287, 352, 289, 168, 86, 45 }, { 208, 278, 244, 147, 77, 42 }, { 141, 201, 189, 120, 66, 39 }, { 81, 121, 121, 81, 46, 30 }, { 37, 57, 59, 41, 24, 20 } },
                { { 689, 725, 570, 358, 226, 166 }, { 396, 487, 403, 244, 139, 88 }, { 258, 349, 311, 194, 109, 68 }, { 158, 228, 219, 142, 81, 51 }, { 85, 127, 128, 87, 50, 34 }, { 38, 58, 59, 41, 24, 21 } },
            },
            {   // W/h 9
                { { 142, 141, 94, 41, 7, -10 }, { 132, 137, 93, 42, 9, -8 }, { 114, 126, 89, 41, 11, -4 }, { 90, 107, 79, 39, 12, -1 }, { 60, 78, 63, 33, 13, 2 }, { 31, 44, 39, 23, 10, 4 } },
                { { 362, 330, 206, 80, 2, -39 }, { 271, 273, 177, 70, 3, -32 }, { 191, 215, 150, 64, 9, -20 }, { 123, 153, 118, 57, 15, -7 }, { 68, 91, 77, 41, 13, -1 }, { 32, 44, 40, 24, 10, 3 } },
                { { 609, 533, 332, 140, 23, -38 }, { 355, 356, 229, 88, -1, -49 }, { 222, 254, 179, 76, 8, -28 }, { 130, 165, 129, 61, 12, -14 }, { 69, 92, 78, 41, 11, -5 }, { 32, 44, 40, 24, 9, 2 } },
            },
        },
    };
}
