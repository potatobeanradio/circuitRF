using System.Text.Json.Nodes;
using CircuitRF.PaDesign.Plugin;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.PaDesign.Tests;

/// <summary>What Run DPD keeps of its runs.</summary>
[Collection("designer host")]
public sealed class DpdResultTests
{
    /// <summary>Each frequency's run lands in the state with its spectra, and the state can be written: hours of simulation end here.</summary>
    [Fact]
    public void EachFrequencysRun_IsKept_AndTheStateCanBeWritten()
    {
        string dir = Directory.CreateTempSubdirectory("crf-dpd").FullName;
        try
        {
            var states = new Axis("state", [0, 1]);
            var ds = new DataSet();
            foreach (var (name, a, b) in new[] { ("Pavg_dBm", 49.2, 49.3), ("DE_pct", 60.0, 61), ("EVM_pct", 9.0, 2), ("Gt_dB", 14.4, 14.2) }) ds.Add(name, new DataCube([states], [a, b]));
            ds.Add("ACLR", new DataCube([states, new Axis("of", [0, 1, 2, 3, 4])], [49, -29, -30, -40, -41, 49, -50, -51, -52, -53]));
            ds.Add("PSD", new DataCube([states, new Axis("freq", [-1e6, 0, 1e6], "Hz")], [-60, -10, -61, -80, -10, -81]));
            string npy = Path.Combine(dir, "run.npy");
            using (var to = File.Create(npy)) DataSetExporter.ExportNpy(ds, to);
            Designer.Staging = dir;
            Designer.Host = (_, _) => new JsonObject { ["result"] = npy };

            var spec = PackagedPlacementTests.Spec([null, null]).Place with { Dpd = new DpdBench(49.3) };
            var bench = new PlacedCell("A_dpd", "bench", "RFfreq=2e9\nanalysis DPD1 type=dpd\n", new Dictionary<string, string>());
            var placed = new PlacedBench(bench.Name, bench.Cnl, []);
            var kept = CircuitStep.DpdBand(null, Inputs.Read([]), spec, bench, placed, [2.1e9, 2.14e9, 2.18e9], [])!["run15"]!;

            Assert.Equal([2.1e9, 2.14e9, 2.18e9], kept["runs"]!.AsArray().Select(r => (double)r!["f"]!));
            Assert.Equal(2.14e9, (double)kept["f"]!);
            Assert.Equal(-50, (double)kept["runs"]![1]!["states"]![1]!["acpr1"]!);
            Assert.NotEmpty(kept.ToJsonString());

            // a run with another carrier keeps this one beside it, and running that again replaces only its own
            var state = new JsonObject { ["run15"] = kept.DeepClone() };
            for (int k = 0; k < 2; k++)
                state = CircuitStep.DpdBand(null, Inputs.Read([]), spec with { Dpd = spec.Dpd with { Carrier = new NrCarrier(100) } }, bench, placed, [2.14e9], [], state)!;
            Assert.Equal([(20, 3), (100, 1)], CircuitStep.DpdRuns(state["run15"]).Select(r => ((double)r["channel"]!, r["runs"]!.AsArray().Count)));
        }
        finally
        {
            (Designer.Host, Designer.Staging) = (null, null);
            Directory.Delete(dir, true);
        }
    }
}
