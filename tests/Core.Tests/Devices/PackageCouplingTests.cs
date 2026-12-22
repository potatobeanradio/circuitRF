using System.Text.Json;
using CircuitRF.Core.Packages;

namespace CircuitRF.Core.Tests.Devices;

/// <summary>DOH-8: a package's lead values and the coupling between neighbouring leads, against a 3D EM solve of the package alone
/// stored in testdata/packages/lead-coupling-3d.json (no solve here).</summary>
public class PackageCouplingTests
{
    [Fact]
    public void TheLeadsOfCer780S4MatchTheStored3DSolve()
    {
        string path = Path.Combine(Root(), "testdata", "packages", "lead-coupling-3d.json");
        var at1GHz = JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("types").GetProperty("CER-780S-4")[0];
        double L = at1GHz.GetProperty("L_nH").GetDouble() * 1e-9, C = at1GHz.GetProperty("C_pF").GetDouble() * 1e-12;
        double M = at1GHz.GetProperty("M_pH").GetDouble() * 1e-12, Cm = at1GHz.GetProperty("Cm_fF").GetDouble() * 1e-15;

        // The component's values, corrected by the stored factors, are the 3D ones.
        var type = PackageTypes.Find("CER-780S-4")!;
        var drains = type.Couplings.Single(c => type.Leads[c.A].Name.StartsWith('D') && type.Leads[c.B].Name.StartsWith('D'));
        Assert.Equal(L, type.Leads[0].Inductance, L * 0.01);
        Assert.Equal(C, type.Leads[0].Capacitance, C * 0.01);
        Assert.Equal(M, drains.Mutual, M * 0.01);
        Assert.Equal(Cm, drains.Capacitance, Cm * 0.01);

        // The estimate the factors multiply stays where it was found: low, and within a factor of 2.5 of the solve.
        var raw = PackageTypes.Uncorrected("CER-780S-4")!;
        var rawDrains = raw.Couplings.Single(c => c.A == drains.A && c.B == drains.B);
        foreach (var (estimate, solved) in new[] { (raw.Leads[0].Inductance, L), (raw.Leads[0].Capacitance, C),
                                                    (rawDrains.Mutual, M), (rawDrains.Capacitance, Cm) })
            Assert.InRange(estimate / solved, 0.4, 1.0);
    }

    private static string Root()
    {
        for (var dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
            if (Directory.Exists(Path.Combine(dir, "testdata", "packages"))) return dir;
        throw new DirectoryNotFoundException("testdata/packages");
    }
}
