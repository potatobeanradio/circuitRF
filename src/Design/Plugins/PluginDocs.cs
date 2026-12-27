using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Design.Docs;
using CircuitRF.Design.Layout.PCells.Wire;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.Diagrams;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.MediaLinks;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace CircuitRF.Design.Plugins;

/// <summary>What the Help server sends for one address in a plugin's documentation.</summary>
/// <param name="Extension">The extension the content type comes from.</param>
/// <param name="Strict">Sent with <see cref="PluginDocs.StrictPolicy"/>: nothing in it runs, and nothing is fetched from the web.</param>
public sealed record PluginDocAnswer(int Status, string Extension, byte[] Content, bool Strict = true);

/// <summary>Something wrong in a plugin's documentation: the file, relative to <c>docs/</c>, and what.</summary>
public sealed record PluginDocFinding(string File, string Message);

/// <summary>
/// A plugin's own documentation (<c>plugins.md</c> §3.3): the <c>docs/</c> folder beside its <c>plugin.json</c>, opened by Help.
///
/// <para><b>Markdown is drawn when it is asked for</b>, in <see cref="DocShell"/> and this circuitRF's own style sheet, so a plugin's pages look like
/// circuitRF's and follow them when they change. A page is its <c>.md</c> file at its own address; links between pages need no
/// rewriting and work on a repository's web page too. An <c>index.html</c> is the author's own format, sent as it is.</para>
///
/// <para><b>Reading Markdown runs nothing the author wrote</b>, so it may be read before the plugin is allowed: HTML in it is shown as text, only web and
/// mail links are followed, attributes other than a name and a class are dropped, and the page is sent with <see cref="StrictPolicy"/>. An HTML page can hold a script,
/// so it is sent only once the plugin is allowed to run.</para>
/// </summary>
public static partial class PluginDocs
{
    public const string FolderName = "docs";
    public const string StrictPolicy = "default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; base-uri 'none'; form-action 'none'";

    private static readonly MarkdownPipeline Pipeline = Build();

    private static MarkdownPipeline Build()
    {
        // GitHub's heading names, so a link to a heading works in both places. First, so the set below keeps it.
        var b = new MarkdownPipelineBuilder().UseAutoIdentifiers(AutoIdentifierOptions.GitHub).UseYamlFrontMatter().UseAdvancedExtensions();
        // Each needs a script or a web site to show, and "$5 and $6" is not a formula.
        foreach (var e in b.Extensions.Where(e => e is MathExtension or DiagramExtension or MediaLinkExtension).ToList()) b.Extensions.Remove(e);
        return b.Build();
    }

    // ── the folder ───────────────────────────────────────────────────────────────

    /// <summary>The documentation folder of the plugin in <paramref name="pluginDirectory"/>, or null when it has none: a <c>docs/</c> with no index is the
    /// author's own business.</summary>
    public static string? FolderOf(string pluginDirectory)
    {
        string docs = Path.Combine(pluginDirectory, FolderName);
        return File.Exists(Path.Combine(docs, "index.md")) || File.Exists(Path.Combine(docs, "index.html")) ? docs : null;
    }

    /// <summary>The file a page address names, or null for none: inside <paramref name="docs"/>, links in the file system followed first. A folder is its index.</summary>
    /// <param name="html">Whether an <c>index.html</c> may be the index; otherwise the <c>index.md</c> beside it is, when there is one.</param>
    public static string? Find(string docs, string page, bool html = true)
    {
        string full;
        try { full = Path.GetFullPath(Path.Combine(docs, page.Replace('/', Path.DirectorySeparatorChar))); }
        catch (ArgumentException) { return null; }
        if (page.Length == 0 || page.EndsWith('/'))
        {
            string own = Path.Combine(full, "index.html"), md = Path.Combine(full, "index.md");
            full = File.Exists(own) && (html || !File.Exists(md)) ? own : md;
        }
        if (!File.Exists(full)) return null;
        string root = Path.GetFullPath(docs) + Path.DirectorySeparatorChar, realRoot = PCellTrustStore.ResolvedDirectory(docs) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.Ordinal) && PCellTrustStore.ResolvedDirectory(full).StartsWith(realRoot, StringComparison.Ordinal) ? full : null;
    }

    // ── Help ─────────────────────────────────────────────────────────────────────

    /// <summary>The address under the Help server's root of a plugin's page: <c>plugin/&lt;id&gt;/&lt;page&gt;</c>.</summary>
    public static string AddressOf(string pluginId, string? page)
    {
        string path = page ?? "", anchor = "";
        if (path.IndexOf('#') is >= 0 and var at) (path, anchor) = (path[..at], "#" + Uri.EscapeDataString(path[(at + 1)..]));
        return $"plugin/{pluginId}/{string.Join('/', path.TrimStart('/').Split('/').Select(Uri.EscapeDataString))}{anchor}";
    }

    /// <summary>What Help sends for <paramref name="page"/>, an address relative to the documentation.</summary>
    /// <param name="allowed">Whether the user has allowed the plugin to run: its own HTML is sent only then.</param>
    public static PluginDocAnswer Answer(PluginManifest plugin, string page, bool allowed)
    {
        if (plugin.DocsFolder is not { } docs || Find(docs, page, allowed) is not { } file)
            return Said(plugin, 404, "Page not found", $"{plugin.Name}'s documentation has no page {page}.");
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".md":
                return new PluginDocAnswer(200, ".html", Encoding.UTF8.GetBytes(Page(plugin, File.ReadAllText(file), Path.GetRelativePath(docs, file).Replace(Path.DirectorySeparatorChar, '/'))));
            case ".html" or ".htm" when !allowed:
                return Said(plugin, 403, "Not shown yet", $"This page is {plugin.Name}'s own HTML, which can run scripts. It is shown once you allow the plugin to run, in Settings ▸ Plugins.");
            case ".html" or ".htm":
                return new PluginDocAnswer(200, ".html", File.ReadAllBytes(file), Strict: false);
            case var ext:
                return new PluginDocAnswer(200, ext, File.ReadAllBytes(file));
        }
    }

    private static PluginDocAnswer Said(PluginManifest plugin, int status, string heading, string text)
        => new(status, ".html", Encoding.UTF8.GetBytes(Shell(plugin, $"circuitRF — {heading}", $"<p>{DocShell.E(text)}</p>", heading, index: false).Render()));

    /// <summary>A Markdown page of <paramref name="plugin"/>'s as a complete HTML page.</summary>
    /// <param name="path">The page's file, relative to the documentation. The first page, <c>index.md</c>, has no link to itself above its heading.</param>
    public static string Page(PluginManifest plugin, string markdown, string path)
    {
        var doc = Parse(markdown);
        string? title = doc.Descendants<HeadingBlock>().FirstOrDefault(h => h.Level == 1) is { } h1 ? TextOf(h1.Inline) : null;
        return Shell(plugin, title is null || title == plugin.Name ? plugin.Name : $"{plugin.Name} — {title}", Html(doc, url => DarkOf(plugin.DocsFolder, path, url)), title is null ? plugin.Name : null, path == "index.md").Render();
    }

    private static DocShell Shell(PluginManifest plugin, string title, string body, string? heading, bool index)
    {
        string E(string s) => DocShell.E(s);
        string name = $"{E(plugin.Name)} {E(plugin.Version)}", by = plugin.Author is { Length: > 0 } a ? $" by {E(a)}" : "";
        string top = $"    <p class=\"breadcrumb\">{(index ? name : $"<a href=\"/{AddressOf(plugin.Id, null)}\">{name}</a>")}{by}"
                   + (plugin.WebPage is { } web ? $" · <a href=\"{E(web.AbsoluteUri)}\">Web page</a>" : "") + "</p>\n";
        return new DocShell(title, "/", body)
        {
            Header = "  <span class=\"doc-kind\">Plugin</span>\n", Top = top, Heading = heading,
            Footer = $"Documentation supplied with the plugin {plugin.Name}{(plugin.Author is { Length: > 0 } author ? $" by {author}" : "")}",
        };
    }

    // ── the Markdown ─────────────────────────────────────────────────────────────

    /// <summary>The page read, with everything taken out of it that could run or that its author may not set.</summary>
    private static MarkdownDocument Parse(string markdown)
    {
        var doc = Markdown.Parse(markdown, Pipeline);
        foreach (var o in doc.Descendants().ToList())
        {
            if (o.TryGetAttributes() is { Properties: { } } set) set.Properties.RemoveAll(p => p.Key is not ("width" or "height" or "title"));
            switch (o)
            {
                case LinkInline link:
                    string to = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
                    if (SchemeOf(to) is { } s && !Followed(s)) { link.GetDynamicUrl = null; link.Url = ""; }
                    break;
                case AutolinkInline auto when !auto.IsEmail && !Followed(SchemeOf(auto.Url)):
                    auto.ReplaceBy(new LiteralInline(auto.Url));
                    break;
            }
        }
        return doc;
    }

    private static bool Followed(string? scheme) => scheme is "http" or "https" or "mailto";

    /// <summary>The scheme of an address as a browser reads it, which skips spaces and control characters; null for a relative one.</summary>
    private static string? SchemeOf(string address)
        => SchemePattern().Match(string.Concat(address.Where(c => c > ' '))) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    [GeneratedRegex("^([A-Za-z][A-Za-z0-9+.-]*):")]
    private static partial Regex SchemePattern();

    /// <summary>The picture beside <paramref name="url"/>'s for a dark page, <c>name-dark.svg</c> for <c>name.svg</c>, as the page would name it; null for none.</summary>
    private static string? DarkOf(string? docs, string page, string url)
    {
        if (docs is null || SchemeOf(url) is not null || url.StartsWith('/') || Path.GetExtension(url.Split('?', '#')[0]) is not { Length: > 0 } ext) return null;
        string dark = url.Split('?', '#')[0][..^ext.Length] + "-dark" + ext;
        return Find(docs, Path.Combine(Path.GetDirectoryName(page) ?? "", Uri.UnescapeDataString(dark)).Replace('\\', '/')) is null ? null : dark;
    }

    private static string Html(MarkdownDocument doc, Func<string, string?> darkOf)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.ObjectRenderers.Insert(0, new PictureRenderer(darkOf));
        renderer.ObjectRenderers.Insert(0, new CalloutRenderer());
        renderer.ObjectRenderers.Insert(0, new HtmlBlockAsText());
        renderer.ObjectRenderers.Insert(0, new HtmlInlineAsText());
        renderer.Render(doc);
        writer.Flush();
        return writer.ToString();
    }

    private static string TextOf(ContainerInline? inline)
    {
        if (inline is null) return "";
        var sb = new StringBuilder();
        foreach (var i in inline.Descendants())
            sb.Append(i switch { LiteralInline l => l.Content.ToString(), CodeInline c => c.Content, LineBreakInline => " ", _ => "" });
        return sb.ToString().Trim();
    }

    /// <summary><c>&gt; [!NOTE]</c> and its kin as circuitRF's own callouts.</summary>
    private sealed class CalloutRenderer : HtmlObjectRenderer<AlertBlock>
    {
        protected override void Write(HtmlRenderer r, AlertBlock b)
        {
            string kind = b.Kind.ToString().ToUpperInvariant();
            string css = kind switch { "TIP" => "tip", "WARNING" or "CAUTION" => "warn", _ => "note" };
            r.EnsureLine();
            r.Write($"<div class=\"callout {css}\"><span class=\"label\">").WriteEscape(kind.Length == 0 ? "" : kind[..1] + kind[1..].ToLowerInvariant()).WriteLine("</span>");
            r.WriteChildren(b);
            r.WriteLine("</div>");
        }
    }

    /// <summary>A picture with one beside it for a dark page is both, and the browser shows the one the page is in.</summary>
    private sealed class PictureRenderer(Func<string, string?> darkOf) : Markdig.Renderers.Html.Inlines.LinkInlineRenderer
    {
        protected override void Write(HtmlRenderer r, LinkInline link)
        {
            string? dark = link.IsImage && r.EnableHtmlForInline ? darkOf(link.GetDynamicUrl?.Invoke() ?? link.Url ?? "") : null;
            if (dark is not null) r.Write("<picture><source media=\"(prefers-color-scheme: dark)\" srcset=\"").WriteEscapeUrl(dark).Write("\">");
            base.Write(r, link);
            if (dark is not null) r.Write("</picture>");
        }
    }

    private static bool IsComment(string html) => html.TrimStart().StartsWith("<!--", StringComparison.Ordinal);

    private sealed class HtmlBlockAsText : HtmlObjectRenderer<HtmlBlock>
    {
        protected override void Write(HtmlRenderer r, HtmlBlock b)
        {
            // Front matter is no HTML block, and a comment is a note to the author's own readers.
            if (b.Type == HtmlBlockType.Comment) return;
            r.EnsureLine();
            r.Write("<p>");
            r.WriteLeafRawLines(b, writeEndOfLines: true, escape: true);
            r.WriteLine("</p>");
        }
    }

    private sealed class HtmlInlineAsText : HtmlObjectRenderer<HtmlInline>
    {
        protected override void Write(HtmlRenderer r, HtmlInline i) { if (!IsComment(i.Tag)) r.WriteEscape(i.Tag); }
    }

    // ── check ────────────────────────────────────────────────────────────────────

    /// <summary>What a reader would trip over: a link to a page, a heading or a picture that is not there, a picture on the web (which is not
    /// fetched), and HTML in Markdown (which is shown as text). HTML pages are not read.</summary>
    public static IReadOnlyList<PluginDocFinding> Check(string docs)
    {
        var found = new List<PluginDocFinding>();
        var pages = Directory.EnumerateFiles(docs, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Select(f => Path.GetRelativePath(docs, f).Replace(Path.DirectorySeparatorChar, '/')).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var read = pages.Where(p => p.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)
            .ToDictionary(p => p, p => Parse(File.ReadAllText(Path.Combine(docs, p))), StringComparer.Ordinal);
        foreach (var (p, doc) in read)
            names[p] = doc.Descendants().Select(o => o.TryGetAttributes()?.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);

        foreach (var (p, doc) in read)
        {
            void Say(string text) => found.Add(new PluginDocFinding(p, text));
            foreach (var o in doc.Descendants())
                switch (o)
                {
                    case HtmlBlock { Type: not HtmlBlockType.Comment } b: Say($"line {b.Line + 1}: HTML is shown as text. Write it in Markdown, or supply an index.html."); break;
                    case HtmlInline i when !IsComment(i.Tag) && !i.Tag.StartsWith("</", StringComparison.Ordinal): Say($"line {i.Line + 1}: {i.Tag} is shown as text."); break;
                    case LinkInline link: Link(link.GetDynamicUrl?.Invoke() ?? link.Url ?? "", link.IsImage, $"line {link.Line + 1}: "); break;
                }

            void Link(string to, bool picture, string at)
            {
                if (SchemeOf(to) is not null || to.StartsWith("//", StringComparison.Ordinal))
                {
                    if (picture && !to.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) Say($"{at}the picture {to} is on the web, so it is not shown. Put it in docs/.");
                    return;
                }
                if (to.Length == 0) { Say($"{at}a link leads nowhere, or to an address that is not followed."); return; }
                if (to[0] == '/') { Say($"{at}{to} starts at circuitRF's own documentation. Name a page from this one."); return; }
                string path = to, anchor = "";
                if (path.IndexOf('#') is >= 0 and var hash) (path, anchor) = (path[..hash], Uri.UnescapeDataString(path[(hash + 1)..]));
                string target = p;
                if (path.Length > 0)
                {
                    string full = Path.GetFullPath(Path.Combine(docs, Path.GetDirectoryName(p)!, Uri.UnescapeDataString(path.Split('?')[0])));
                    target = Path.GetRelativePath(docs, full).Replace(Path.DirectorySeparatorChar, '/');
                    if (target.StartsWith("../", StringComparison.Ordinal) || target == "..") { Say($"{at}{to} is outside docs/."); return; }
                    if (path.EndsWith('/')) target = (target is "." or "./" ? "" : target.TrimEnd('/') + "/") + "index.md";
                    if (!pages.Contains(target) && !(path.EndsWith('/') && pages.Contains(Path.ChangeExtension(target, ".html"))))
                    {
                        Say($"{at}{to} is not there" + (pages.FirstOrDefault(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase)) is { } close ? $"; the file is {close}." : "."));
                        return;
                    }
                }
                if (anchor.Length > 0 && names.TryGetValue(target, out var ids) && !ids.Contains(anchor)) Say($"{at}{target} has no heading #{anchor}.");
            }
        }
        return found;
    }
}
