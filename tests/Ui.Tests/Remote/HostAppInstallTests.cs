using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Tests.Updates;
using CircuitRF.Ui.Updates;
using Xunit;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-146 M4 — a release put on a host from this computer, and what is refused.</summary>
[Collection("RemoteHost")]
public sealed class HostAppInstallTests
{
    /// <summary>A release's archive as build-linux.sh packs it, around a program that only knows its version.</summary>
    private static byte[] Archive(string version, string says)
    {
        using var to = new MemoryStream();
        using (var zip = new GZipStream(to, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(zip))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"circuitRF-{version}/app-{version}/circuitRF")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes($"#!/bin/sh\n{says}\n")),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            });
        return to.ToArray();
    }

    private sealed class Served(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes), RequestMessage = request });
    }

    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public async Task ASignedRelease_IsPutThere_AndNothingElseIs()
    {
        using var fake = new FakeHost();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var trust = new ReleaseTrust(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        var status = fake.Session.Status(out _)!;
        string processor = HostAppInstall.Processor(status)!, apps = Path.Combine(fake.Home, ".circuitrf", "app");

        Task<string?> Install(string version, string? says = null, bool damaged = false, bool signed = true, string? asked = null)
        {
            byte[] archive = Archive(version, says ?? $"echo {version}");
            string name = $"circuitRF-{version}-linux-{processor}.tar.gz", url = "https://github.com/potatobeanradio/circuitRF/releases/download/v" + version + "/" + name;
            byte[] manifest = Encoding.UTF8.GetBytes($$"""{"assets":[{"name":"{{name}}","url":"{{url}}","size":{{archive.Length}},"sha256":"{{Convert.ToHexStringLower(SHA256.HashData(archive))}}"}]}""");
            byte[] signature = Encoding.UTF8.GetBytes(Convert.ToBase64String(key.SignData(signed ? manifest : [1], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
            Assert.True(SemanticVersion.TryParse(version, out var v));
            ReleaseAsset Asset(string n) => new(n, "https://github.com/x/" + n, 0);
            var feed = FakeUpdateFeed.WithBytes([new("v" + version, v!, false, false, [Asset(UpdateManifest.AssetName), Asset(UpdateManifest.SignatureAssetName)])],
                                                new() { [UpdateManifest.AssetName] = manifest, [UpdateManifest.SignatureAssetName] = signature });
            return HostAppRelease.InstallAsync(fake.Session, status, _ => { }, default, feed, new HttpClient(new Served(damaged ? [.. archive[..^1], (byte)(archive[^1] ^ 1)] : archive)), trust, asked ?? version);
        }

        foreach (string version in new[] { "7.0.0", "7.1.0", "7.2.0" })
        {
            Assert.Null(await Install(version));
            Thread.Sleep(1100);                                                // a folder's time is in whole seconds on some systems
        }
        Assert.Equal(["7.1.0", "7.2.0"], Directory.GetDirectories(apps).Select(Path.GetFileName).Order());
        Assert.Equal(Path.Combine(apps, "7.2.0", "circuitRF"), HostApp.Find(fake.Session, out _)!.Path);

        Assert.Contains("not a published release", await Install("7.3.0", asked: "7.3.1"));
        Assert.Contains("no signed archive", await Install("7.3.0", signed: false));
        Assert.Contains("not the file that was published", await Install("7.3.0", damaged: true));
        Assert.Contains("needs glibc", await Install("7.3.0", says: "echo needs glibc >&2; exit 1"));   // it does not start there
        Assert.Equal(["7.1.0", "7.2.0"], Directory.GetDirectories(apps).Select(Path.GetFileName).Order());
        Assert.Equal(2, Directory.GetFileSystemEntries(apps).Length);
    }
}
