// The invented process the PK series tests on (brief-pk-1 R-pk1-5, extended by brief-pk-3 R-pk3-1). A two-metal GaAs
// process derived from the shipped technology. Every name, number and rule in it is invented, and none may be made to
// resemble a real foundry's (brief-pk-0 S1).

using CircuitRF.Design.Layout;

namespace CircuitRF.Ui.Tests.ProcessKits;

internal static class InventedProcess
{
    public const int Dbu = LayoutUnits.DefaultDbuPerMicron;
    public static long Um(double v) => (long)Math.Round(v * Dbu);

    // The shipped technology's layers, and the four the invented manual adds.
    public static readonly LayerKey Metal1  = new(1, 0);
    public static readonly LayerKey Metal2  = new(2, 0);
    public static readonly LayerKey Post    = new(3, 0);
    public static readonly LayerKey Res     = new(4, 0);
    public static readonly LayerKey Nitride = new(6, 0);
    public static readonly LayerKey BackVia = new(8, 0);
    public static readonly LayerKey MimMet  = new(9, 0);
    public static readonly LayerKey Mesa    = new(30, 0);
    public static readonly LayerKey Ohmic   = new(31, 0);
    public static readonly LayerKey Gate    = new(32, 0);
    public static readonly LayerKey DiodeMk = new(33, 0);

    /// <summary>
    /// PK-1's fixture: the four process fields populated. Derived values from the shipped stackup: the MIM dielectric
    /// (εr 6.8, 0.2 µm) gives 301 pF/mm²; Metal1 (4.1e7 S/m, 3 µm) gives 8.13 mΩ/sq; the resistor film states 50 Ω/sq.
    /// "Metal1 sheet" is planted at 9.5 mΩ/sq — 14 % from the derived value, beyond the 10 % tolerated — and is the one
    /// disagreement.
    /// </summary>
    public static Technology Base()
    {
        var tech = ShippedTechnologies.Load("mmic-GaAs_2LM_100um");
        tech.Name = "Example process";
        tech.Sources = new()
        {
            ["Layers[Metal1].Key"]                  = "Example design manual §1, layer table",
            ["Stackup.Layers[GaAs]"]                = "Example design manual §7, substrate table",
            ["Materials[Gold].Sigma20"]             = "Example model handbook §12, metal table",
            ["DrcRules[Metal1 Min Width].ValueDbu"] = "Example design manual §5, table Metal 1, row M1.1",
            ["Stated[MIM density]"]                 = "Example design manual §6, capacitor table",
        };
        tech.Stated =
        [
            new() { Name = "MIM density",    Quantity = "CapacitanceDensity", Of = "MIM Dielectric", Value = 301,    Unit = "pF/mm2" },
            new() { Name = "Resistor sheet", Quantity = "SheetResistance",    Of = "Resistor",       Value = 50,     Unit = "Ohm/sq" },
            new() { Name = "Metal1 sheet",   Quantity = "SheetResistance",    Of = "Metal1",         Value = 0.0095, Unit = "Ohm/sq" },
        ];
        tech.UncheckedRules =
        [
            new() { Name = "TF.9", Text = "Resistor squares (length over width) 0.5 min.",   Layers = ["Resistor"], Reason = "NoRuleKind" },
            new() { Name = "M2.4", Text = "Where the second resistor film is used, Metal2 spacing to it 6 min.", Layers = ["Metal2"], Reason = "Conditional" },
            new() { Name = "GA.5", Text = "Each gate finger is fed from the gate bus on one side only.", Reason = "Prose" },
        ];
        tech.Devices =
        [
            new()
            {
                Name = "FET-A", Kind = "Fet", Terminals = ["G", "D", "S", "T"],
                Parameters =
                [
                    new() { Name = "NOF", Instance = "N", Default = 4,  Min = 2,  Max = 8,   Step = 2, Description = "Number of fingers" },
                    new() { Name = "UGW", Instance = "W", Default = 50, Min = 25, Max = 100, Unit = "um", Description = "Unit gate width" },
                ],
                ValidatedSizes = [new() { ["NOF"] = 2, ["UGW"] = 50 }, new() { ["NOF"] = 4, ["UGW"] = 100 }],
                Model = "models/fet-a.cmodel",
            },
        ];
        return tech;
    }

    /// <summary>One row of the invented design manual, and how it was classified (brief-pk-3 R-pk3-1).</summary>
    public sealed record ManualRow(string Name, string Text, string Class);

    /// <summary>
    /// The invented design manual's rule table — every row, in the classes R-pk3-1 counts. "Today" rows use a kind that
    /// existed before PK-3, "NewKind" rows one PK-3 added; the rest are <see cref="Technology.UncheckedRules"/> under that
    /// reason.
    /// </summary>
    public static readonly IReadOnlyList<ManualRow> Manual =
    [
        new("ME.1", "Minimum mesa width: 4.",                                                  "Today"),
        new("OH.1", "Minimum space between ohmic contacts: 3.",                                "Today"),
        new("OH.2", "Minimum margin of mesa around an ohmic contact: 2.",                      "Today"),
        new("GA.1", "Maximum gate finger width across the mesa: 100.",                         "NewKind"),
        new("GA.2", "Gate length: exactly 1.",                                                 "NewKind"),
        new("GA.3", "Every gate crosses a mesa.",                                              "Today"),
        new("GA.4", "Gate and ohmic do not overlap.",                                          "Today"),
        new("M1.3", "Metal1 on a mesa only where ohmic lies beneath it.",                      "Today"),
        new("M1.4", "Minimum space from Metal1 wider than 40 to other Metal1: 8.",             "Today"),
        new("TF.2", "Minimum resistor length between its contacts: 10.",                       "NewKind"),
        new("TF.3", "Maximum resistor length between its contacts: 300.",                      "NewKind"),
        new("BV.1", "Backside via: exactly 20 by 40.",                                         "NewKind"),
        new("BV.2", "Minimum Metal1 margin around a backside via: 8.",                         "Today"),
        new("CA.2", "Nitride margin beyond the capacitor top plate: exactly 2.",               "NewKind"),
        new("DI.1", "Maximum diode anode finger width: 20.",                                   "NewKind"),
        new("OH.5", "Space between source and drain contacts: exactly 8.",                     "NoRuleKind"),
        new("BV.4", "Backside via corner radius: 5.",                                          "NoRuleKind"),
        new("DI.3", "Diode contact margin inside the mesa: 1 across the fingers, 0.5 along them.", "NoRuleKind"),
        new("M2.4", "Where the second resistor film is used, minimum Metal2 space to it: 6.",  "Conditional"),
        new("CA.3", "A capacitor on a backside via: Metal2 covers at least half the via.",     "Conditional"),
        new("GA.5", "Each gate finger is fed from the gate bus on one side only.",             "Prose"),
        new("GN.1", "The gate layer draws gates and nothing else.",                            "Prose"),
        new("GN.2", "Every cell name is unique across the submitted library.",                 "NotGeometric"),
    ];

    /// <summary>
    /// The process with its whole manual: <see cref="Base"/>, plus mesa, ohmic and gate layers, every checkable row
    /// of <see cref="Manual"/> as <see cref="DrcRule"/>s, the rest as <see cref="Technology.UncheckedRules"/>, and
    /// device rules for the FET and the Schottky diode. Ohmic and gate metal are drawing layers of the Metal1
    /// conductor, so they join it where it covers them.
    /// </summary>
    public static Technology WithManual()
    {
        var tech = Base();
        tech.Layers.Add(new LayerDef { Name = "Mesa",          Key = Mesa });
        tech.Layers.Add(new LayerDef { Name = "Ohmic",         Key = Ohmic });
        tech.Layers.Add(new LayerDef { Name = "Gate",          Key = Gate });
        tech.Layers.Add(new LayerDef { Name = "Diode Marker",  Key = DiodeMk });
        var metal1 = tech.Stackup.Layers.Single(l => l.Name == "Metal1");
        metal1.DrawingLayers.Add(Ohmic);
        metal1.DrawingLayers.Add(Gate);

        const string Fingers = "and(32/0, 30/0)";
        const string Body = "not(30/0, 33/0)";                   // every mesa outside the diode marker
        DrcRule R(string name, DrcRuleKind kind, LayerKey layer, double um, string? a = null, string? b = null)
            => new() { Name = name, Kind = kind, Layer = layer, ValueDbu = Um(um), RegionA = a, RegionB = b };

        tech.DrcRules.AddRange(
        [
            R("ME.1", DrcRuleKind.MinWidth,     Mesa,  4),
            R("OH.1", DrcRuleKind.MinSpacing,   Ohmic, 3),
            R("OH.2", DrcRuleKind.MinEnclosure, Ohmic, 2, "30/0", "31/0"),
            R("GA.1", DrcRuleKind.MaxLength,    Gate,  100, Fingers),
            R("GA.2", DrcRuleKind.MinWidth,     Gate,  1,   Fingers),
            R("GA.2", DrcRuleKind.MaxWidth,     Gate,  1,   Fingers),
            new() { Name = "GA.3", Kind = DrcRuleKind.MustBeEmpty, Layer = Gate, RegionA = "not_interacting(32/0, 30/0)" },
            new() { Name = "GA.4", Kind = DrcRuleKind.MustBeEmpty, Layer = Gate, RegionA = "and(32/0, 31/0)" },
            new() { Name = "M1.3", Kind = DrcRuleKind.MustBeEmpty, Layer = Metal1, RegionA = "not(and(1/0, 30/0), 31/0)" },
            // "Wider than 40": an opening — shrink by half of 40, grow back — keeps exactly the parts wider than 40.
            R("M1.4", DrcRuleKind.MinSeparation, Metal1, 8, "interacting(1/0, sized(sized(1/0, -20000), 20000))", "1/0"),
            R("TF.2", DrcRuleKind.MinLength,    Res,   10,  "not(4/0, 1/0)"),
            R("TF.3", DrcRuleKind.MaxLength,    Res,   300, "not(4/0, 1/0)"),
            R("BV.1", DrcRuleKind.MinWidth,     BackVia, 20),
            R("BV.1", DrcRuleKind.MaxWidth,     BackVia, 20),
            R("BV.1", DrcRuleKind.MinLength,    BackVia, 40),
            R("BV.1", DrcRuleKind.MaxLength,    BackVia, 40),
            R("BV.2", DrcRuleKind.MinEnclosure, Metal1, 8, "1/0", "8/0"),
            R("CA.2", DrcRuleKind.MinEnclosure, Nitride, 2, "6/0", "9/0"),
            R("CA.2", DrcRuleKind.MaxEnclosure, Nitride, 2, "6/0", "9/0"),
            R("DI.1", DrcRuleKind.MaxLength,    Gate,  20,  "and(and(32/0, 30/0), 33/0)"),
        ]);

        var checkedNames = tech.DrcRules.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        tech.UncheckedRules = [.. Manual.Where(r => !checkedNames.Contains(r.Name)).Select(r => new UncheckedRule
        {
            Name = r.Name, Text = r.Text, Reason = r.Class,
            Note = r.Name switch
            {
                "OH.5" or "GA.5" => "Drawn by the FET's layout generator.",
                "DI.3"           => "A direction-only enclosure; drawn by the diode's layout generator.",
                _                => null,
            },
        })];

        // The FET's artwork (brief-pk-6 R-pk6-3): its three layers, and the source-to-drain space the manual fixes in prose (OH.5).
        var fet = tech.Devices!.Single(d => d.Name == "FET-A");
        fet.Layout = "FET";
        fet.Artwork = new ProcessDeviceArtwork { Gate = "Gate", Ohmic = "Ohmic", Active = "Mesa", ContactGap = 8 };
        tech.Sources!["Devices[FET-A].Artwork.ContactGap"] = "Example design manual §5, table Ohmic, row OH.5";

        tech.DeviceRules.Add(new DeviceRule
        {
            Name = "FET", Kind = "Transistor", Body = $"interacting({Body}, 32/0)", Terminals = ["32/0", "31/0"],
            Fingers = Fingers, Parameters = { ["NOF"] = "Fingers", ["UGW"] = "FingerWidth * 1e6" },
        });
        tech.DeviceRules.Add(new DeviceRule
        {
            Name = "Schottky diode", Kind = "Diode", Body = "interacting(and(30/0, 33/0), 32/0)", Terminals = ["32/0", "31/0"],
            Fingers = "and(and(32/0, 30/0), 33/0)", Parameters = { ["N"] = "Fingers", ["W"] = "FingerWidth * 1e6" },
        });
        return tech;
    }

    /// <summary>
    /// A hand-drawn FET on the invented process, in µm, at the origin: <paramref name="fingers"/> gate fingers 1 wide
    /// and <paramref name="unitWidth"/> across the mesa, between alternating 12-wide ohmic contacts 8 apart. The gate
    /// fingers join on a bus below the mesa with a Metal1 pad on it; each contact carries a Metal1 pad and a post up to
    /// Metal2, where the sources are strapped together across the device and the drains leave upward onto one bus. It meets every
    /// checked rule of <see cref="WithManual"/>.
    /// </summary>
    public static List<LayoutShape> Fet(int fingers = 2, double unitWidth = 50)
    {
        var s = new List<LayoutShape>();
        void Rect(LayerKey k, double x1, double y1, double x2, double y2)
            => s.Add(new RectShape { Layer = k, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) });

        const double Contact = 12, Gap = 8, Margin = 2;
        double h = unitWidth;
        double pitch = Contact + Gap;
        double width = fingers * pitch + Contact;
        Rect(Mesa, 0, 0, width + 2 * Margin, h);

        double lastGate = 0, firstGate = 0;
        for (int c = 0; c <= fingers; c++)
        {
            double x = Margin + c * pitch;
            Rect(Ohmic, x, Margin, x + Contact, h - Margin);
            Rect(Metal1, x + 2, Margin + 2, x + Contact - 2, h - Margin - 2);
            bool source = c % 2 == 0;
            double postY = source ? h / 2 - 3 : h - Margin - 7;
            Rect(Post, x + 4, postY, x + 8, postY + 4);
            if (!source) Rect(Metal2, x + 2, postY - 1, x + Contact - 2, h + 40);   // the drain, leaving upward
            if (c < fingers)
            {
                double g = x + Contact + Gap / 2 - 0.5;
                Rect(Gate, g, -6, g + 1, h + 2);
                if (c == 0) firstGate = g;
                lastGate = g;
            }
        }
        Rect(Gate, firstGate, -12, lastGate + 1, -5);                         // the gate bus
        Rect(Metal1, (firstGate + lastGate) / 2 - 5, -30, (firstGate + lastGate) / 2 + 6, -8);   // the gate pad
        Rect(Metal2, Margin + 2, h / 2 - 4, width + Margin - 2, h / 2 + 2);  // the source strap
        Rect(Metal2, Margin + pitch + 2, h + 32, Margin + (fingers - 1) * pitch + Contact - 2, h + 40);   // the drain bus
        return s;
    }
}
