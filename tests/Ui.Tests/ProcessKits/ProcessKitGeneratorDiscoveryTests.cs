// A process kit lives outside the workspace that uses it, and the PCell generators its devices are drawn by live in the kit:
// generator discovery looks in each kit the workspace's .cws references, and still nowhere it does not. An invented kit with a
// manifest and no script; nothing is started, the scan alone answers.

using CircuitRF.Design.Layout.PCells.Wire;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class ProcessKitGeneratorDiscoveryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-kitgen-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* a temp folder */ }
    }

    private string Kit(string name)
    {
        string kit = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.Combine(kit, "models"));
        Directory.CreateDirectory(Path.Combine(kit, "fits"));
        File.WriteAllText(Path.Combine(kit, name + ".ctech"), "{}");
        File.WriteAllText(Path.Combine(kit, PCellGeneratorManifest.FileName), """{ "Entry": "draw.py" }""");
        return kit;
    }

    private string Workspace(params string[] referencedKits)
    {
        string ws = Path.Combine(_dir, "ws");
        Directory.CreateDirectory(ws);
        WorkspacePersistence.SaveToFile(Path.Combine(ws, WorkspacePersistence.FileName), new CwsFile
        {
            VendorLibraries = [.. referencedKits.Select(k => new CwsVendorLibraryRef { Name = Path.GetFileName(k), Path = k })],
        });
        return ws;
    }

    /// <summary>The kit a workspace references is scanned for generators, once.</summary>
    [Fact]
    public void AReferencedKitOutsideTheWorkspace_IsScanned()
    {
        string kit = Kit("Inventa");
        using var resolver = new PCellWorkerResolver(Workspace(kit), trust: _ => PCellTrustDecision.Unknown);
        Assert.Equal([Path.GetFullPath(kit)], resolver.Kits.Select(k => Path.GetFullPath(k.Directory)));
    }

    /// <summary>A kit beside the workspace that the workspace does not reference is not.</summary>
    [Fact]
    public void AKitTheWorkspaceDoesNotReference_IsNotScanned()
    {
        Kit("Inventa");
        using var resolver = new PCellWorkerResolver(Workspace(), trust: _ => PCellTrustDecision.Unknown);
        Assert.Empty(resolver.Kits);
    }
}
