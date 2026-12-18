using System.Text.Json.Nodes;
using CircuitRF.Doherty.Plugin;

namespace CircuitRF.Doherty.Tests;

/// <summary>DOH-13 (§8.6): a driver that is itself a Doherty is another .cdoherty, read through the document parameter.
/// circuitRF sends the referred document's content in the parameters and an <c>event {kind: "reference"}</c> once when it
/// changes; the outer design must read the new content then, say so once, and keep nothing of it in its own state.</summary>
public class DriverReferenceTests
{
    private static JsonObject Update(string type, double driverPower)
    {
        var driver = new JsonObject { ["power"] = driverPower, ["bands"] = new JsonArray(new JsonObject { ["band"] = "B1" }) };
        var msg = new JsonObject
        {
            ["type"] = type, ["id"] = 1, ["state"] = null,
            ["params"] = new JsonObject
            {
                // one band each keeps the two designs' first answers short
                ["bands"] = new JsonArray(new JsonObject { ["band"] = "B1" }), ["stages"] = "with driver",
                ["driverDoc"] = new JsonObject { ["path"] = "/d/drv.cdoherty", ["name"] = "drv", ["params"] = driver, ["state"] = null },
            },
        };
        if (type == "event") { msg["kind"] = "reference"; msg["path"] = "/d/drv.cdoherty"; }
        return msg;
    }

    private static string DriverRow(JsonObject reply) => reply["readouts"]!["lineup"]!["rows"]![0]!.ToJsonString();

    [Fact]
    public void ReferredDriverChange_ReachesTheLineup_OnceAndUncopied()
    {
        var (before, _) = Designer.Answer(Update("update", 10));
        var (after, _) = Designer.Answer(Update("event", 20));
        Assert.StartsWith("[\"Driver (drv)\"", DriverRow(before));
        Assert.NotEqual(DriverRow(before), DriverRow(after));
        Assert.Single((JsonArray)after["messages"]!, m => ((string?)m!["text"])!.StartsWith("drv changed", StringComparison.Ordinal));
        Assert.DoesNotContain("drv", after["state"]?.ToJsonString() ?? "");
    }
}
