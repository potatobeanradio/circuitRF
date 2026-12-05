using System.Globalization;
using System.Text;
using CircuitRF.Design.Modeling;
using CircuitRF.Render.DataDisplay;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>Brief PK-4 — a multi-bias MDIF file into Model Composer's normalised data. Every file is invented.</summary>
public sealed class MdifImportTests
{
    private static readonly (double Vgs, double Vds, double IdMa, double IgMa)[] Biases =
        [(-0.6, 3, 4.1, -0.002), (-0.4, 3, 12.3, -0.001), (-0.4, 5, 13.7, -0.0015)];

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Point k's 2-port at frequency f (1…4 GHz) in Touchstone order, magnitude and angle as written text.</summary>
    private static string[] Row(int k, int f) =>
    [
        F(f), F(0.98 - 0.01 * f - 0.003 * k), F(-12.5 * f + k), F(4.1 - 0.15 * f + 0.2 * k), F(168.2 - 11.3 * f),
        F(0.012 * f + 0.001 * k), F(81.0 - 8.6 * f), F(0.612 - 0.014 * f), F(-6.4 * f - 0.5 * k),
    ];

    [Fact]
    public void AnMdifFile_ImportsToTheSameNormalisedData_AsTheTouchstoneSetItWasWrittenFrom()
    {
        string root = Directory.CreateTempSubdirectory("crf-pk4-mdif-").FullName;
        try
        {
            var mdif = new StringBuilder("! invented multi-bias S-parameters\n");
            var touchstone = new List<string>();
            for (int k = 0; k < Biases.Length; k++)
            {
                var (vgs, vds, id, ig) = Biases[k];
                mdif.Append($"!S2P data\nVAR VGS = {F(vgs)}\nVAR VDS(real) = {F(vds)}\n!IDS= {F(id)} mA; IGS= {F(ig)} mA\n");
                mdif.Append("BEGIN ACDATA\n# GHZ S MA R 50\n% F n11x n11y n21x n21y n12x n12y n22x n22y\n");
                var ts = new StringBuilder("# GHZ S MA R 50\n");
                for (int f = 1; f <= 4; f++)
                {
                    mdif.Append(string.Join("\t", Row(k, f))).Append('\n');
                    ts.Append(string.Join(" ", Row(k, f))).Append('\n');
                }
                mdif.Append("END\n");
                string name = $"fet_Vgs{F(vgs)}_Vds{F(vds)}_Id{F(id)}mA_Ig{F(ig)}mA.s2p";
                File.WriteAllText(Path.Combine(root, name), ts.ToString());
                touchstone.Add(name);
            }
            File.WriteAllText(Path.Combine(root, "fet.mdf"), mdif.ToString());
            Assert.Equal(ImportSettings.Mdif, ModelCommands.FormatOf("fet.mdf"));

            var a = DataImport.Import(new CmcDataSet
            {
                Name = "ts", Kind = DataSetKind.SParams, Sources = touchstone,
                Import = new ImportSettings { Format = ImportSettings.Touchstone, Pattern = "fet_Vgs{vgs}_Vds{vds}_Id{id:mA}mA_Ig{ig:mA}mA", PatternSource = "name" },
            }, root).Data;
            var b = DataImport.Import(new CmcDataSet
            {
                Name = "mdif", Kind = DataSetKind.SParams, Sources = ["fet.mdf"],
                Import = new ImportSettings { Format = ImportSettings.Mdif },
            }, root).Data;

            Assert.Equal(a.Points.Select(p => (p.Vgs, p.Vds, p.Id, p.Ig)), b.Points.Select(p => (p.Vgs, p.Vds, p.Id, p.Ig)));
            Assert.Equal(a.FrequenciesHz, b.FrequenciesHz);
            Assert.Equal(a.S, b.S);
            Assert.Equal(a.Z0, b.Z0);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ADcMdifFile_ImportsAsDcIv_WithItsSteppedVariableAsTheBias()
    {
        string root = Directory.CreateTempSubdirectory("crf-pk4-dc-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "iv.mdif"),
                "! invented DC-IV\nVAR vd(real)=3\nBegin dciv\n%vg(real) id(real) ig(real)\n-1.0\t1.2E-06\t-3.4E-08\n-0.5\t2.1E-02\t-1.0E-08\nEnd\n" +
                "VAR vd(real)=5\nbegin DCIV\n%vg(real) id(real) ig(real)\n-1.0\t1.5E-06\t-5.1E-08\n-0.5\t2.4E-02\t-1.6E-08\nend\n");
            var r = DataImport.Import(new CmcDataSet
            {
                Name = "iv", Kind = DataSetKind.DcIv, Sources = ["iv.mdif"],
                Import = new ImportSettings { Format = ImportSettings.Mdif },
            }, root);

            Assert.Equal([(-1.0, 3.0, 1.2e-6, -3.4e-8), (-0.5, 3.0, 2.1e-2, -1.0e-8), (-1.0, 5.0, 1.5e-6, -5.1e-8), (-0.5, 5.0, 2.4e-2, -1.6e-8)],
                         r.Data.Points.Select(p => (p.Vgs, p.Vds, p.Id, p.Ig)));
            Assert.Contains(r.Notes, n => n.Contains("vds from VAR vd", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AnUnknownBlock_IsSkippedAndReported_ByTheImportAndByTheDataDisplay()
    {
        string root = Directory.CreateTempSubdirectory("crf-pk4-skip-").FullName;
        try
        {
            string path = Path.Combine(root, "mixed.mdf");
            File.WriteAllText(path,
                "VAR vd=3\nBEGIN dciv\n% vg id ig\n-1 1e-6 -1e-8\n0 2e-2 -1e-9\nEND\n" +
                "BEGIN NDATA\n% F nfmin\n1 0.5\nEND\n");
            var r = DataImport.Import(new CmcDataSet
            {
                Name = "iv", Kind = DataSetKind.DcIv, Sources = ["mixed.mdf"],
                Import = new ImportSettings { Format = ImportSettings.Mdif },
            }, root);
            Assert.Equal(2, r.Data.Count);
            Assert.Contains(r.Notes, n => n.Contains("'NDATA' block was not read", StringComparison.Ordinal));

            var (data, _, error, notes) = PlotSourceFile.LoadWithNotes(path);
            Assert.Null(error);
            Assert.Equal([1e-6, 2e-2], data!["DC.id"].RealValues);
            Assert.Contains(notes, n => n.Contains("'NDATA' block was not read", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A block named after the device, whose columns are a frequency and complex S[i,j], is network data, in Hz and
    /// real/imaginary when it has no option line — and the import says how it was read.</summary>
    [Fact]
    public void ABlockNamedAfterTheDevice_WithComplexSColumns_IsReadAsNetworkData()
    {
        string root = Directory.CreateTempSubdirectory("crf-pk6-sblock-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "d.mdf"),
                "VAR vd(real) = 0\nVAR vg(real) = -1\n!IDS= 0.001 mA; IGS= -0.001 mA\nBEGIN device\n" +
                "% freq(real) S[1,1](complex) S[1,2](complex) S[2,1](complex) S[2,2](complex)\n" +
                "2E+09 0.5 -0.25 0.1 0.2 0.1 0.2 0.5 -0.25\n4E+09 0.4 -0.3 0.2 0.3 0.2 0.3 0.4 -0.3\nEND\n");
            var r = DataImport.Import(new CmcDataSet
            {
                Name = "sp", Kind = DataSetKind.SParams, Sources = ["d.mdf"],
                Import = new ImportSettings { Format = ImportSettings.Mdif },
            }, root);
            Assert.Equal([2e9, 4e9], r.Data.FrequenciesHz);
            Assert.Equal(new System.Numerics.Complex(0.4, -0.3), r.Data.S![4]);
            Assert.Contains(r.Notes, n => n.Contains("'device' block was read as network data", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }
}
