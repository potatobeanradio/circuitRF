using CircuitRF.Core.Devices.Composed.Traps;
using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Model Composer review 4: data moving under a trap fit stales the Traps step only while a trap model is chosen. With None
/// the old result is read by nothing and the step has nothing to run, so a stale mark there could never be cleared.
/// </summary>
public sealed class TrapsStaleTests
{
    [Fact]
    public void DataMovingUnderTheTrapFit_StalesTraps_OnlyWhileATrapModelIsChosen()
    {
        ComposerFixture.Folder(out string cmc);
        ModelCommands.New(cmc, CmcKind.Active, "gan-two-shell");
        var doc = CmcFile.Read(cmc);
        var modelled = CmcStamps.Stamp(
            TrapFit.WithSettings(doc, TrapFit.Settings(doc) with { Model = CaptureEmissionTraps.ModelName }),
            TrapFit.StepName, "an older digest");
        Assert.Contains(TrapFit.StepName, CmcStamps.StaleSteps(cmc, modelled));

        var none = TrapFit.WithSettings(modelled, TrapFit.Settings(modelled) with { Model = ModelTraps.None });
        Assert.DoesNotContain(TrapFit.StepName, CmcStamps.StaleSteps(cmc, none));
    }
}

/// <summary>
/// Review 7: a network whose every value is locked reads nothing from the data, so data added after its fit (a family's
/// other temperatures) does not stale it — the fit would refuse to run with nothing to fit, and the stale mark would
/// block every export.
/// </summary>
public sealed class LockedNetworkStaleTests
{
    [Fact]
    public void DataMovingUnderAFittedNetwork_StalesIt_UnlessEveryValueIsLocked()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        var net0 = CmcExtrinsic.Network(doc);
        var schematic = SixPinNetwork.Load(DataImport.ResolveSource(Path.GetDirectoryName(cmc)!, net0.Schematic!));
        // A fitted network, every value free, whose fit read data other than the document's now.
        var unlocked = schematic.Variables.ToDictionary(v => v.Name,
            v => (net0.Variables.TryGetValue(v.Name, out var s) ? s : new NetworkVariableSettings()) with { Lock = false }, StringComparer.Ordinal);
        var moved = CmcExtrinsic.With(doc, net0 with
        {
            Variables = unlocked,
            Result = new NetworkFitRecord { Method = "MultiBias", Digest = NetworkFit.Digest(net0), Data = "an older digest" },
        });
        Assert.Contains("Network", CmcStamps.StaleSteps(cmc, moved));

        var net = CmcExtrinsic.Network(moved);
        var locked = schematic.Variables.ToDictionary(v => v.Name,
            v => (net.Variables.TryGetValue(v.Name, out var s) ? s : new NetworkVariableSettings()) with { Lock = true }, StringComparer.Ordinal);
        Assert.DoesNotContain("Network", CmcStamps.StaleSteps(cmc, CmcExtrinsic.With(moved, net with { Variables = locked })));

        // One value left free is a fit that reads the data again.
        string free = schematic.Variables[0].Name;
        var oneFree = new Dictionary<string, NetworkVariableSettings>(locked, StringComparer.Ordinal) { [free] = locked[free] with { Lock = false } };
        Assert.Contains("Network", CmcStamps.StaleSteps(cmc, CmcExtrinsic.With(moved, net with { Variables = oneFree })));
    }
}
