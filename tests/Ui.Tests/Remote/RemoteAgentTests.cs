using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Design.Reference;
using CircuitRF.Design.Remote;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 gate 14 — setting a host up through the MCP server alone, from the page it serves.</summary>
[Collection("RemoteHost")]
public sealed class RemoteAgentTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost _host = new();

    public void Dispose() => _host.Dispose();

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void ABareHost_IsSetUpFromWhatCheckLists()
    {
        string cli = typeof(CircuitRF.Cli.CliEntry).Assembly.Location.Replace(".Verbs.dll", ".dll");
        using var server = new ServeProtocolAdapterTests.ServeSession(cli, _host.Root, _host.Root, null, output);
        string host = _host.Host.Destination;
        (int Exit, bool Ready, Dictionary<string, JsonNode> Steps) Check()
        {
            var doc = JsonNode.Parse(server.Call("remote", new JsonObject { ["action"] = "check", ["host"] = host }))!;
            var r = doc["result"]!["remote"]!;
            // A solver is one step with a row each; the first is enough here.
            return (doc["exitCode"]!.GetValue<int>(), r["ready"]!.GetValue<bool>(),
                    r["check"]!.AsArray().GroupBy(i => i!["step"]!.GetValue<string>()).ToDictionary(g => g.Key, g => g.First()!));
        }
        string Text(JsonNode item, string key) => item[key]?.GetValue<string>() ?? "";

        _host.Set("home/.config/circuitrf/host.conf", "accept = no\n");
        string free = Path.Combine(_host.Root, "bin", "free");
        File.Move(free, free + ".gone");
        var bare = Check();
        Assert.Equal((1, false), (bare.Exit, bare.Ready));
        Assert.Equal(["accepting", "circuitrf", "solver", "tools"], bare.Steps.Values.Where(i => Text(i, "state") == "missing").Select(i => Text(i, "step")).Order());

        // Each is put right as its line says. The tools need an administrator, and the check says that too.
        Assert.True(bare.Steps["tools"]["administrator"]!.GetValue<bool>());
        Assert.Contains("procps", Text(bare.Steps["tools"], "fix"));
        File.Move(free + ".gone", free);
        Assert.Contains(CircuitRF.Design.Em3d.SolverDiscovery.ManualInstallPage, Text(bare.Steps["solver"], "fix"));
        _host.Profile("CIRCUITRF_PALACE", _host.WriteProgram("opt/palace", "#!/bin/sh\necho 'Palace version: 0dc74cd'\necho 'Schema version: 1-7-0'\ncase \"$*\" in *dry-run*) echo 'Dry-run: No errors detected in configuration file';; esac\n"));
        Assert.Contains("remote config", Text(bare.Steps["accepting"], "fix"));
        var set = JsonNode.Parse(server.Call("remote", new JsonObject
        { ["action"] = "config", ["host"] = host, ["set"] = new JsonArray("accept=yes") }))!;
        Assert.Equal(0, set["exitCode"]!.GetValue<int>());

        var after = Check();
        Assert.True(after is { Exit: 0, Ready: true }, string.Join('\n', after.Steps.Values));
    }

    /// <summary>The page's numbered steps and the check's are one list, so neither can gain one the other lacks.</summary>
    [Fact]
    public void ThePageAndTheCheck_HaveTheSameSteps_AndTheLimitsAreAllThere()
    {
        string page = ReferenceLibrary.Raw(ReferenceLibrary.Find("remote-host")!);
        string list = page[..page.IndexOf("</ol>", StringComparison.Ordinal)];
        Assert.Equal(RemoteCheck.Steps, Regex.Matches(list, "href=\"#([a-z-]+)\"").Select(m => m.Groups[1].Value));
        Assert.Equal(RemoteCheck.Steps, Regex.Matches(page, @"(?m)^## .*\{#([a-z-]+)\}").Select(m => m.Groups[1].Value).Take(RemoteCheck.Steps.Count));
        Assert.Equal(HostConf.Keys.Select(k => k.Name), Regex.Matches(page, @"(?m)^\| `([a-z_]+)` \|").Select(m => m.Groups[1].Value));
    }
}
