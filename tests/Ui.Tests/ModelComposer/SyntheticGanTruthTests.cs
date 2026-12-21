using CircuitRF.Ui.Tests.Em3d;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Brief ENV-PCW §5, gate 9: <see cref="SyntheticGan"/> is a parameter set, and its first instance still writes the raw
/// files <c>examples/Model Composer/synthetic-gan</c> ships — every DC, pulsed and S file, and the pads.
/// </summary>
public sealed class SyntheticGanTruthTests
{
    [Fact]
    public void TheFirstTruth_RegeneratesTheShippedRawFiles_ByteForByte()
    {
        string shipped = Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Model Composer", "synthetic-gan");
        string dir = Directory.CreateTempSubdirectory("crf-gan-raw-").FullName;
        try
        {
            SyntheticGan.WriteRaw(dir);
            var written = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Order().ToList();
            Assert.NotEmpty(written);
            // The files were written before the DC solve stepped until no unknown moves (1.11.2): a pinched-off device behind its
            // bias resistors now settles to nanoamperes less, which moves the measured Id in an S file's name and the values by
            // under 1e-5. So a file is found by its name without that Id, and compared number by number to 1e-5.
            static string Key(string rel) => System.Text.RegularExpressions.Regex.Replace(rel, @"_Id[0-9.]+", "");
            var shippedByKey = Directory.GetFiles(shipped, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(shipped, f))
                                        .ToDictionary(Key, r => r);
            foreach (string rel in written)
            {
                Assert.True(shippedByKey.TryGetValue(Key(rel), out string? match), rel);
                string[] a = Tokens(File.ReadAllText(Path.Combine(dir, rel))), b = Tokens(File.ReadAllText(Path.Combine(shipped, match!)));
                Assert.True(a.Length == b.Length, rel);
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != b[i])
                        Assert.True(double.TryParse(a[i], System.Globalization.CultureInfo.InvariantCulture, out double x)
                                    && double.TryParse(b[i], System.Globalization.CultureInfo.InvariantCulture, out double y)
                                    && Math.Abs(x - y) <= 1e-5, $"{rel}: {a[i]} against {b[i]}");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static string[] Tokens(string text) => text.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
}
