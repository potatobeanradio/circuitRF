// PluginDocsTests.cs — a plugin's own documentation: drawn in circuitRF's page, safe to read before the plugin is allowed, and checked.

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Plugins;
using CircuitRF.Ui.Theming;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

[Collection(UserStateDirectoryCollection.Name)]
public sealed class PluginDocsTests : IDisposable
{
    private const string Json = """{"apiVersion":3,"id":"t.docs","name":"T <Docs>","version":"1.2.0","author":"A. Author","run":{"python":{"entry":"m.py"}},"kind":"panel","ui":{"layout":{"column":[]},"toolbar":[{"button":"Help","icon":"help"}]}}""";
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-pdocs").FullName;

    public PluginDocsTests()
    {
        AppDataRoot.RedirectTo(Path.Combine(_dir, "state"));
        Write("plugin.json", Json);
    }

    public void Dispose()
    {
        AppDataRoot.RedirectTo(null);
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private void Write(string rel, string text)
    {
        string to = Path.Combine(_dir, "p", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.WriteAllText(to, text);
    }

    private PluginManifest Manifest()
    {
        var (m, d) = PluginManifestReader.ReadFile(Path.Combine(_dir, "p", "plugin.json"));
        Assert.True(m is not null, string.Join("; ", d));
        return m!;
    }

    private static string Text(PluginDocAnswer a) => Encoding.UTF8.GetString(a.Content);

    [Fact]
    public void AMarkdownPage_IsCircuitRfsPage_NamingThePlugin()
    {
        Write("docs/index.md", "# Start\n\n[More](sub/more.md#the-end)\n\n> [!WARNING]\n> Hot.\n");
        Write("docs/sub/more.md", "## The end\n\nCosts $5 and $6.\n");
        var m = Manifest();
        string html = Text(PluginDocs.Answer(m, "", allowed: false));
        Assert.Contains("href=\"/assets/css/circuitrf-docs.css\"", html);
        Assert.Contains("T &lt;Docs&gt; 1.2.0", html);
        Assert.Contains("A. Author", html);
        Assert.Contains("href=\"sub/more.md#the-end\"", html);
        Assert.Contains("class=\"callout warn\"", html);
        string more = Text(PluginDocs.Answer(m, "sub/more.md", allowed: false));
        Assert.Contains("id=\"the-end\"", more);
        Assert.Contains("$5 and $6", more);
        Assert.Contains("href=\"/plugin/t.docs/\"", more);
    }

    [Fact]
    public void APictureWithADarkOneBesideIt_IsBoth()
    {
        Write("docs/index.md", "# Hi");
        Write("docs/sub/a.md", "![one](../img/one%20a.svg){width=200} ![two](../img/two.svg)");
        foreach (string f in new[] { "one a.svg", "one a-dark.svg", "two.svg" }) Write("docs/img/" + f, "<svg/>");
        string html = Text(PluginDocs.Answer(Manifest(), "sub/a.md", allowed: false));
        Assert.Contains("<picture><source media=\"(prefers-color-scheme: dark)\" srcset=\"../img/one%20a-dark.svg\"><img src=\"../img/one%20a.svg\" width=\"200\"", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<picture>"));
    }

    [Fact]
    public void ReadingMarkdown_RunsNothing()
    {
        Write("docs/index.md", """
            # Hi
            <script>alert(1)</script>

            text <img src=x onerror=alert(2)> [a](javascript:alert(3)) [b](java&#10;script:alert(4)) <javascript:alert(5)>

            [c](#x){onclick="alert(6)" .callout} <!-- a note --> ![v](https://youtu.be/abc)

            [d]: vbscript:alert(7)
            [d]
            """);
        var a = PluginDocs.Answer(Manifest(), "", allowed: false);
        string html = Text(a);
        Assert.True(a.Strict);
        Assert.DoesNotContain("<script>alert", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("<iframe", html);
        Assert.DoesNotContain("a note", html);
        Assert.DoesNotMatch("href=\"\\s*(java|vb)", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void TheAuthorsOwnHtml_IsSentAsItIs_OnceThePluginIsAllowed()
    {
        const string own = "<html><script>go()</script></html>";
        Write("docs/index.html", own);
        var m = Manifest();
        var refused = PluginDocs.Answer(m, "", allowed: false);
        Assert.Equal(403, refused.Status);
        Assert.DoesNotContain("go()", Text(refused));
        var sent = PluginDocs.Answer(m, "", allowed: true);
        Assert.Equal(own, Text(sent));
        Assert.False(sent.Strict);
        Write("docs/index.md", "# Read me first");
        Assert.Contains("Read me first", Text(PluginDocs.Answer(m, "", allowed: false)));
        Assert.Equal(own, Text(PluginDocs.Answer(m, "", allowed: true)));
    }

    [Fact]
    public void NothingOutsideTheFolder_IsSent()
    {
        Write("docs/index.md", "# Hi");
        var m = Manifest();
        Assert.Equal(404, PluginDocs.Answer(m, "../plugin.json", allowed: true).Status);
        Assert.Equal(404, PluginDocs.Answer(m, Path.Combine(_dir, "p", "plugin.json"), allowed: true).Status);
        if (OperatingSystem.IsWindows()) return;     // a link needs a privilege there
        File.CreateSymbolicLink(Path.Combine(_dir, "p", "docs", "out.md"), Path.Combine(_dir, "p", "plugin.json"));
        Assert.Equal(404, PluginDocs.Answer(m, "out.md", allowed: true).Status);
    }

    [Fact]
    public void Check_NamesWhatAReaderWouldNotFind()
    {
        Write("docs/index.md", "# A\n\n[x](gone.md) [y](more.md#nope) [z](More.md) ![p](https://a.b/c.png) [o](../plugin.json) <b>b</b>\n\n[ok](more.md#there) [ok](#a) [ok](https://a.b)\n");
        Write("docs/more.md", "## There\n");
        string[] said = [.. PluginDocs.Check(Manifest().DocsFolder!).Select(f => f.Message)];
        Assert.Equal(6, said.Length);
        foreach (string part in new[] { "gone.md is not there", "no heading #nope", "the file is more.md", "on the web", "outside docs/", "<b> is shown as text" })
            Assert.Contains(said, s => s.Contains(part));
        Assert.Empty(PluginDocs.Check(PluginTestKit.Example("calculator").Manifest!.DocsFolder!));
    }

    /// <summary>A help button needs no action when there is documentation. An archive's manifest is read before its folder exists, so it is not refused.</summary>
    [Fact]
    public void AHelpButton_NeedsNoAction_WhenThePluginHasDocumentation()
    {
        Assert.NotNull(PluginManifestReader.Read(Json).Manifest);
        Assert.Null(PluginManifestReader.ReadFile(Path.Combine(_dir, "p", "plugin.json")).Manifest);
        Write("docs/index.md", "# Hi");
        Write("plugin.json", Json.Replace("\"icon\":\"help\"", "\"page\":\"gone.md\""));
        var (m, d) = PluginManifestReader.ReadFile(Path.Combine(_dir, "p", "plugin.json"));
        Assert.NotNull(m);
        Assert.Contains(d, x => !x.IsError && x.Message.Contains("gone.md"));
    }

    /// <summary>Over the Help server: the page with its policy, its picture, the style sheet it names, and a permission taken away while it is open.</summary>
    [Fact]
    public async Task TheHelpServer_SendsAPage_AndFollowsThePermission()
    {
        Write("docs/index.md", "# Served\n\n![p](p.svg)\n");
        Write("docs/p.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        Write("docs/own.html", "<b>own</b>");
        var m = Manifest();
        var url = new Uri(DocLauncher.PluginUrl(m, null)!);
        using var http = new HttpClient();
        var page = await http.GetAsync(url);
        Assert.Contains("Served", await page.Content.ReadAsStringAsync());
        Assert.Equal(PluginDocs.StrictPolicy, page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("image/svg+xml", (await http.GetAsync(new Uri(url, "p.svg"))).Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri(url, "/assets/css/circuitrf-docs.css"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(new Uri(url, "own.html"))).StatusCode);
        AppPreferencesIo.Update(p => p.PluginsEnabled = true);
        PluginHost.RecordPermission(Path.Combine(_dir, "p"), true);
        Assert.Equal("<b>own</b>", await http.GetStringAsync(new Uri(url, "own.html")));
        PluginHost.RecordPermission(Path.Combine(_dir, "p"), false);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(new Uri(url, "own.html"))).StatusCode);
    }

    [Fact]
    public void TheHelpCall_OpensFromAButtonOrAPluginsOwnWindow_NeverFromAnUpdate()
    {
        string? page = "unset";
        var host = new PluginHostServices(_dir, null, null) { ShowHelp = p => { page = p; return Task.FromResult<string?>(null); } };
        JsonObject Ask(bool button, bool own) => host.Answer(new JsonObject { ["call"] = "help", ["page"] = "a.md#b" }, null, CancellationToken.None, button, own);
        Assert.NotNull(Ask(false, false)["error"]);
        Assert.Equal("unset", page);
        Assert.True((bool)Ask(true, false)["opened"]!);
        Assert.Equal("a.md#b", page);
        Assert.True((bool)Ask(false, true)["opened"]!);
        Assert.NotNull(new PluginHostServices(_dir, null, null).Answer(new JsonObject { ["call"] = "help" }, null, CancellationToken.None, true)["error"]);
    }
}
