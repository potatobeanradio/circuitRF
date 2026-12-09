using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Devices.External;
using Xunit;

namespace CircuitRF.Core.Tests.Devices.External;

/// <summary>
/// A worker whose instances are stateless keeps a released instance for the next create with the same parameters, and
/// runs as several processes when instances are live at once (brief WSP R-wsp-1). A worker that does not say so is left
/// as it was: every create sent, every release destroyed.
/// </summary>
public sealed class WorkerInstanceReuseTests
{
    private static readonly Dictionary<string, string> P1 = new() { ["Scale"] = "1" }, P2 = new() { ["Scale"] = "2" };

    [Fact]
    public void AStatelessWorker_KeepsAReleasedInstance_ForTheSameParameters()
    {
        var worker = new FakeDeviceWorker { Stateless = true };
        var provider = new DeviceWorkerProvider("reuse", worker);
        var first = provider.Create(FakeDeviceWorker.NonlinearType, P1);
        ((System.IDisposable)first).Dispose();
        var again = provider.Create(FakeDeviceWorker.NonlinearType, P1);
        Assert.Same(first, again);
        provider.Create(FakeDeviceWorker.NonlinearType, P2);
        Assert.Equal(2, worker.Commands.Count(c => c == "create"));
        Assert.DoesNotContain("destroy", worker.Commands);
    }

    [Fact]
    public void AWorkerThatDoesNotSaySo_CreatesAndDestroysEveryTime()
    {
        var worker = new FakeDeviceWorker();
        var provider = new DeviceWorkerProvider("plain", worker);
        ((System.IDisposable)provider.Create(FakeDeviceWorker.NonlinearType, P1)).Dispose();
        provider.Create(FakeDeviceWorker.NonlinearType, P1);
        Assert.Equal(2, worker.Commands.Count(c => c == "create"));
        Assert.Single(worker.Commands, c => c == "destroy");
    }

    [Fact]
    public void APool_StartsAProcessForASecondLiveInstance_AndReusesWhatWasReleased()
    {
        var started = new List<FakeDeviceWorker>();
        DeviceWorkerProvider Start()
        {
            var w = new FakeDeviceWorker { Stateless = true };
            started.Add(w);
            return new DeviceWorkerProvider("pool", w);
        }
        var pool = new DeviceWorkerPool(Start(), Start);
        var a = pool.Create(FakeDeviceWorker.NonlinearType, P1);
        var b = pool.Create(FakeDeviceWorker.NonlinearType, P1);
        Assert.Equal(2, pool.Processes);
        Assert.All(started, w => Assert.Single(w.Commands, c => c == "create"));

        ((System.IDisposable)a).Dispose();
        ((System.IDisposable)b).Dispose();
        pool.Create(FakeDeviceWorker.NonlinearType, P1);
        Assert.Equal(2, pool.Processes);
        Assert.Equal(2, started.Sum(w => w.Commands.Count(c => c == "create")));
    }
}
