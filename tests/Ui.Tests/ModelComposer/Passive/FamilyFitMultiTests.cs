using System.Text.Json.Nodes;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Modeling.Passive;
using CircuitRF.Ui.Tests.Examples;
using CircuitRF.Ui.Tests.ModelComposer;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer.Passive;

/// <summary>
/// Passive families over several geometry parameters: laws in the normalised parameters recovered from exact synthetic
/// data, a non-polynomial truth predicted at the held-out centre, a face-centred design in three parameters, the
/// one-parameter family read through a named field, the cache of named values, and each refusal by field and sentence.
/// </summary>
public sealed class FamilyFitMultiTests(ITestOutputHelper output)
{
    private static readonly double[] F = SyntheticPassiveData.Log(0.2e9, 20e9, 41);
    private static readonly string[] TW = ["turns", "w"];

    private static readonly Dictionary<string, NetworkVariableSettings> Tied = new()
    {
        ["Cox2"] = new() { Tie = new VariableTie("Cox1") },
        ["Rsub2"] = new() { Tie = new VariableTie("Rsub1") },
        ["Csub2"] = new() { Tie = new VariableTie("Csub1") },
    };

    private static Dictionary<string, double> P(params (string, double)[] p) => p.ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>A spiral at (t, w) whose element values are exact members of a form in the box's normalised parameters.</summary>
    private static Dictionary<string, double> ClosedForm(double xt, double xw)
    {
        double cox = 100e-15 * (1 + 0.5 * xt + 0.3 * xw), csub = 20e-15 * (1 + 0.2 * xt + 0.4 * xw);
        double rsub = (400 + 80 * xt - 40 * xw) / (1 + 0.4 * xt + 0.2 * xw);
        return new()
        {
            ["Rs"] = 2.0, ["Ls"] = 1e-9 * (1 + 0.4 * xt + 0.2 * xw + 0.1 * xt * xw), ["Cs"] = 30e-15 * (1 + 0.3 * xt + 0.25 * xw),
            ["Cox1"] = cox, ["Rsub1"] = rsub, ["Csub1"] = csub, ["Cox2"] = cox, ["Rsub2"] = rsub, ["Csub2"] = csub,
        };
    }

    [Fact]
    public void TwoParameters_ExactForms_PickedAndRecovered()
    {
        double[] turns = [1, 2, 3, 4, 5], ws = [1e-6, 2e-6, 3e-6, 4e-6];
        var blocks = (from t in turns from w in ws
                      select SyntheticPassiveData.FromTopology("spiral", ClosedForm((t - 3) / 2, (w - 2.5e-6) / 1.5e-6), F,
                                                               $"s_{t}_{w}", parameters: P(("turns", t), ("w", w)))).ToList();

        var family = FamilyFit.Run(blocks, PassiveTopologies.Find("spiral"), new FamilySettings { Parameters = TW }, variables: Tied);

        foreach (var line in family.Lines) output.WriteLine(line);
        // The nearest point to the box's centre (3, 2.5 µm) is a tie; the first in order is held out.
        Assert.Equal([3, 2e-6], family.HeldOutPoint);
        Assert.Equal([1, 1e-6], family.Lower);
        Assert.Equal([5, 4e-6], family.Upper);
        var expected = new Dictionary<string, (FamilyForm, double[])>
        {
            // Graded order: 1, x_t, x_w, x_t², x_t·x_w, x_w²; a rational's a0, a_t, a_w, b_t, b_w.
            ["Ls"] = (FamilyForm.Quadratic, [1e-9, 0.4e-9, 0.2e-9, 0, 0.1e-9, 0]),
            ["Cs"] = (FamilyForm.Linear, [30e-15, 9e-15, 7.5e-15]),
            ["Rsub1"] = (FamilyForm.Rational, [400, 80, -40, 0.4, 0.2]),
            ["Rs"] = (FamilyForm.Constant, [2.0]),
            ["Cox1"] = (FamilyForm.Linear, [100e-15, 50e-15, 30e-15]),
            ["Csub1"] = (FamilyForm.Linear, [20e-15, 4e-15, 8e-15]),
        };
        foreach (var (name, (form, c)) in expected)
        {
            var law = family.Laws.Single(l => l.Variable == name);
            Assert.True(form == law.Form, $"{name}: {law.Form}, expected {form}");
            double scale = c.Max(Math.Abs);
            for (int k = 0; k < c.Length; k++)
                Assert.True(Math.Abs(law.Coefficients[k] - c[k]) <= 1e-6 * scale, $"{name}.c{k} = {law.Coefficients[k]:R}, expected {c[k]:R}");
        }
        Assert.True(family.HeldOutMax < 1e-4, $"held-out max |ΔS| {family.HeldOutMax:E2}");
    }

    /// <summary>
    /// L ∝ t^1.8·w^−0.25 and the rest smooth but not polynomial, on a 5 × 5 grid (a 5 × 3 grid allows no cubic in w, and
    /// its quadratic laws miss the centre by 1.2E-2): the centre is predicted within max |ΔS| 0.01. Measured: max |ΔS|
    /// 1.2E-3 (rms 7.1E-4) at the centre, turns 3.5 and w 2 µm, with L cubic at a leave-one-out error of 0.3 %.
    /// </summary>
    [Fact]
    public void TwoParameters_PowerLawTruth_HeldOutCentreWithinStatedDeltaS()
    {
        double[] turns = [1.5, 2.5, 3.5, 4.5, 5.5], ws = [1e-6, 1.5e-6, 2e-6, 2.5e-6, 3e-6];
        Dictionary<string, double> Truth(double t, double w)
        {
            var v = ModelComposerExampleAuthoring.SpiralTruth(t);
            double r = w / 2e-6;
            v["Ls"] = 0.55e-9 * Math.Pow(t, 1.8) * Math.Pow(r, -0.25);
            v["Rs"] = (0.9 * t + 0.3) / r;
            v["Cs"] *= r;
            v["Cox1"] = v["Cox2"] = v["Cox1"] * r;
            return v;
        }
        var blocks = (from t in turns from w in ws
                      select SyntheticPassiveData.FromTopology("spiral", Truth(t, w), F, $"s_{t}_{w}", parameters: P(("turns", t), ("w", w)))).ToList();

        var family = FamilyFit.Run(blocks, PassiveTopologies.Find("spiral"), new FamilySettings { Parameters = TW }, variables: Tied);

        foreach (var line in family.Lines) output.WriteLine(line);
        Assert.Equal([3.5, 2e-6], family.HeldOutPoint);
        Assert.True(family.HeldOutMax < 0.01, $"held-out max |ΔS| {family.HeldOutMax:E2}");
    }

    /// <summary>
    /// Three parameters on a face-centred design (8 corners, 6 face centres and the centre, 15 points): linear and
    /// quadratic truths are recovered and the centre is held out. Measured: held-out max |ΔS| below 1E-6.
    /// </summary>
    [Fact]
    public void ThreeParameters_FaceCentred_LinearAndQuadraticRecovered_CentreHeldOut()
    {
        string[] names = ["a", "b", "h"];
        var pts = new List<double[]> { new double[3] };
        foreach (int i in new[] { -1, 1 }) foreach (int j in new[] { -1, 1 }) foreach (int k in new[] { -1, 1 }) pts.Add([i, j, k]);
        for (int k = 0; k < 3; k++) foreach (int s in new[] { -1, 1 }) { var p = new double[3]; p[k] = s; pts.Add(p); }
        Dictionary<string, double> Truth(double[] x) => new()
        {
            ["Rs"] = 1 + 0.2 * x[0] - 0.1 * x[1] + 0.05 * x[2],
            ["Ls"] = 1e-9 * (1 + 0.3 * x[0] + 0.2 * x[1] + 0.1 * x[2] + 0.05 * x[0] * x[0] + 0.04 * x[0] * x[1]),
            ["Cp1"] = 0.1e-12 * (1 + 0.3 * x[2]), ["Cp2"] = 0.2e-12 * (1 + 0.1 * x[0] + 0.2 * x[1]),
        };
        // a = 10 + 5x, b = 2 + x, h = 0.5 + 0.25x: the normalised parameters are the design's own.
        var blocks = pts.Select(x => SyntheticPassiveData.FromTopology("pi", Truth(x), F, string.Join("_", x),
                                       parameters: P(("a", 10 + 5 * x[0]), ("b", 2 + x[1]), ("h", 0.5 + 0.25 * x[2])))).ToList();

        var family = FamilyFit.Run(blocks, PassiveTopologies.Find("pi"), new FamilySettings { Parameters = names });

        foreach (var line in family.Lines) output.WriteLine(line);
        Assert.Equal([10, 2, 0.5], family.HeldOutPoint);
        Assert.Equal(14, family.PerGeometry.Count);
        Assert.Equal(FamilyForm.Linear, family.Laws.Single(l => l.Variable == "Rs").Form);
        Assert.Equal(FamilyForm.Quadratic, family.Laws.Single(l => l.Variable == "Ls").Form);
        // Graded order in three parameters: 1, a, b, h, a², a·b, a·h, b², b·h, h².
        double[] ls = [1e-9, 0.3e-9, 0.2e-9, 0.1e-9, 0.05e-9, 0.04e-9, 0, 0, 0, 0];
        var got = family.Laws.Single(l => l.Variable == "Ls").Coefficients;
        for (int k = 0; k < ls.Length; k++) Assert.True(Math.Abs(got[k] - ls[k]) <= 1e-6 * 1e-9, $"Ls.c{k} = {got[k]:R}");
        Assert.True(family.HeldOutMax < 1e-4, $"held-out max |ΔS| {family.HeldOutMax:E2}");
    }

    /// <summary>The law chooser alone, on exact values over a 4 × 4 grid: each truth's form and coefficients within 1e-10.</summary>
    [Fact]
    public void ChooseLaw_OnExactData_RecoversForms()
    {
        var x = (from a in new[] { -1.0, -1 / 3.0, 1 / 3.0, 1 } from b in new[] { -1.0, -1 / 3.0, 1 / 3.0, 1 } select new[] { a, b }).ToArray();
        var coord = new FitCoordinate(0, "v", NetworkElementKind.Other, -1e6, 1e6, false);
        (FamilyForm, Func<double[], double>, double[])[] truths =
        [
            (FamilyForm.Constant, _ => 3, [3]),
            (FamilyForm.Linear, p => 1 + 2 * p[0] - 0.5 * p[1], [1, 2, -0.5]),
            (FamilyForm.Quadratic, p => 1 + 0.5 * p[0] + 0.25 * p[1] - 0.3 * p[0] * p[0] + 0.2 * p[0] * p[1] + 0.1 * p[1] * p[1], [1, 0.5, 0.25, -0.3, 0.2, 0.1]),
            (FamilyForm.Rational, p => (5 + p[0] - 2 * p[1]) / (1 + 0.3 * p[0] - 0.3 * p[1]), [5, 1, -2, 0.3, -0.3]),
        ];
        foreach (var (form, f, c) in truths)
        {
            var law = FamilyFit.ChooseLaw(coord, x, [.. x.Select(f)], [0, 0], [1, 1], new FamilySettings { Parameters = ["p", "q"] });
            Assert.Equal(form, law.Form);
            for (int k = 0; k < c.Length; k++) Assert.True(Math.Abs(law.Coefficients[k] - c[k]) <= 1e-10, $"{form} c{k} = {law.Coefficients[k]:R}");
        }
    }

    /// <summary>The shipped spiral read with <c>{turns}</c> in place of <c>{geometry}</c> fits to the same result, to
    /// round-off; the blocks carry the named value, and the cache keeps it.</summary>
    [Fact]
    public void TheSpiral_ReadWithANamedField_FitsTheSameResult()
    {
        string repo = Path.Combine(ModelCliFixture.RepoRoot(), "examples", ModelComposerExampleAuthoring.Folder, "passive-spiral");
        string dir = Directory.CreateTempSubdirectory("crf-mc-spiral-named-").FullName;
        try
        {
            foreach (string f in Directory.GetFiles(repo, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(dir, Path.GetRelativePath(repo, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest);
            }
            string cmc = Path.Combine(dir, "spiral.cmc");
            var shipped = CmcFile.Read(cmc);
            // The shipped cache was written before named values existed: it reads, with none.
            var old = new CmcCache(cmc).Open(shipped).Data["spirals"];
            Assert.All(old.Points, p => Assert.Empty(p.Geometries));

            var set = shipped.DataSets[0];
            var doc = shipped with { DataSets = [set with { Import = set.Import with { Pattern = "spiral_{turns}t" } }] };
            CmcFile.Write(cmc, doc);

            PassiveStep.FitFile(cmc);

            string Result(CmcDocument d) => d.Steps!["Passive"]!["Result"]!.ToJsonString();
            JsonClose.Equal(Result(shipped), Result(CmcFile.Read(cmc)), errors: JsonClose.PassiveErrors);
            var cached = new CmcCache(cmc).Open(CmcFile.Read(cmc)).Data["spirals"];
            Assert.Equal([1.5, 2.5, 3.5, 4.5, 5.5, 6.5], cached.Points.Select(p => p.Geometries["turns"]));
            Assert.All(cached.Points, p => Assert.True(double.IsNaN(p.Geometry)));
            Assert.Equal(1, CmcFile.Read(cmc).FormatVersion);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ── Refusals ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("L_{geometry}_{w}", "{geometry} is a family's one parameter; with several, name each: {turns}, {w:um}.")]
    [InlineData("L_{T}_{w}", "{T} is a transistor's field; a passive set's fields name its geometry, e.g. {turns} or {w:um}.")]
    [InlineData("{a}_{b}_{c}_{d}_{e}", "it names 5 parameters; a family has at most 4.")]
    public void APassivePattern_IsRefused(string pattern, string sentence)
    {
        var ex = Assert.Throws<CmcFormatException>(() => BiasPattern.Parse(pattern, "Import.Pattern", passive: true));
        Assert.Equal("Import.Pattern", ex.Field);
        Assert.Equal($"Import.Pattern: {sentence}", ex.Message);
    }

    [Theory]
    [InlineData("""{ "Geometry": ["a", "b", "c", "d", "e"] }""", "Family.Geometry", "a family has 1 to 4 parameters, not 5.")]
    [InlineData("""{ "Geometry": ["turns", "w"], "HeldOut": [3] }""", "Family.HeldOut", "it has 1 values and Geometry 2 names; give one value per name, in its order.")]
    public void FamilySettings_AreRefused(string json, string field, string sentence)
    {
        var ex = Assert.Throws<CmcFormatException>(() => FamilySettings.Parse(JsonNode.Parse(json)!, "Family"));
        Assert.Equal(field, ex.Field);
        Assert.Equal($"{field}: {sentence}", ex.Message);
    }

    [Fact]
    public void AFamilyName_ThePatternDoesNotRead_IsRefused()
    {
        var doc = new CmcDocument
        {
            Kind = CmcKind.Passive,
            DataSets =
            [
                new CmcDataSet
                {
                    Name = "spirals", Kind = DataSetKind.PassiveSParams, Sources = ["a.s2p"],
                    Import = new ImportSettings { Format = ImportSettings.Touchstone, Pattern = "n{turns}", PatternSource = "name" },
                },
            ],
        };
        doc = PassiveStep.WithSettings(doc, new PassiveStepSettings { Topology = "spiral", Family = new FamilySettings { Parameters = TW } });
        Assert.Equal(2, doc.FormatVersion);
        var ex = Assert.Throws<CmcFormatException>(() => PassiveStep.Validate(doc));
        Assert.Equal("Steps.Passive.Settings.Family.Geometry", ex.Field);
        Assert.EndsWith("the pattern of spirals does not read 'w'; it reads {turns}.", ex.Message);
    }

    [Fact]
    public void TheFit_RefusesWhatItCannotFit()
    {
        var pi = new Dictionary<string, double> { ["Rs"] = 1, ["Ls"] = 1e-9, ["Cp1"] = 0.1e-12, ["Cp2"] = 0.1e-12 };
        PassiveBlock B(string name, params (string, double)[] p) => SyntheticPassiveData.FromTopology("pi", pi, F, name, parameters: P(p));
        var family = new FamilySettings { Parameters = TW };
        ModelingException Refused(IReadOnlyList<PassiveBlock> blocks, FamilySettings? f = null) =>
            Assert.Throws<ModelingException>(() => FamilyFit.Run(blocks, PassiveTopologies.Find("pi"), f ?? family));

        var grid = (from t in new[] { 1.0, 2, 3 } from w in new[] { 1.0, 2 } select B($"b{t}{w}", ("turns", t), ("w", w))).ToList();

        var missing = Refused([.. grid, B("lone", ("turns", 9))]);
        Assert.Equal(("lone", "lone: it has no w value; every block of a family carries one."), (missing.Input, missing.Message));

        var twice = Refused([.. grid, B("again", ("turns", 2), ("w", 1))]);
        Assert.Equal("again: its turns = 2, w = 1 is also b21's.", twice.Message);

        var few = Refused(grid.Take(4).ToList());
        Assert.Equal("Family: it has 4 geometries; a family needs 4 to train and one held out.", few.Message);

        var none = Refused(grid, family with { HeldOutPoint = [2, 7] });
        Assert.Equal("HeldOut: no block has turns = 2, w = 7.", none.Message);
    }
}
