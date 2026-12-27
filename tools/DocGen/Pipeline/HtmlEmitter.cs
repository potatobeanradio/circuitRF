using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using CircuitRF.Design.Docs;
using Markdig;

namespace CircuitRF.DocGen.Pipeline;

/// <summary>
/// Wraps a page's body in circuitRF's existing documentation chrome (<see cref="DocShell"/>, which a plugin's
/// Help pages are drawn with too).
///
/// <para><b>This changes HOW pages are produced, not what they look like.</b> The header lock-up,
/// the brand gradient rule, the breadcrumb, the reading column, the footer and the
/// <c>prefers-color-scheme</c> dark handling are all today's, byte for byte from
/// <c>circuitrf-docs.css</c> — an un-ported page copied straight through and a generated page must
/// sit side by side without a reader being able to tell which is which.</para>
/// </summary>
public static class HtmlEmitter
{
    private static readonly MarkdownPipeline Markdown =
        new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()   // tables, footnotes, auto-ids on headings, definition lists
            .UseAutoIdentifiers()
            .Build();

    /// <summary>
    /// The rendered body of a page — placeholders already expanded, Markdown converted — with no
    /// chrome around it.
    ///
    /// <para>Public because the <see cref="SearchIndex"/> indexes this and not the Markdown source:
    /// a parameter table, a per-button table and a figure caption are all produced by a placeholder
    /// and appear nowhere in the page a reader would search from.</para>
    /// </summary>
    public static string BodyHtml(string expandedBody) => Markdig.Markdown.ToHtml(expandedBody, Markdown);

    /// <summary>Render <paramref name="page"/> (placeholders already expanded) to a complete HTML file.</summary>
    public static string Render(DocPage page, string expandedBody,
                                SiteNav? nav = null, IReadOnlyDictionary<string, string>? titles = null)
    {
        string depth = string.Concat(Enumerable.Repeat("../", page.Slug.Count(c => c == '/')));

        string topNav = nav is null ? "" : PageNavTop(page.Slug, depth, nav, titles);
        var top = new StringBuilder();
        if (page.Breadcrumb.Count > 0)
            top.AppendLine($"    <p class=\"breadcrumb\">{Breadcrumb(page, depth)}</p>");
        top.Append(topNav);

        return new DocShell($"circuitRF — {page.Title}", depth, BodyHtml(expandedBody))
        {
            Comment =
            [
                "  GENERATED FILE - do not edit. Edit the Markdown source named below and re-run:",
                "      dotnet run [project tools/DocGen] [flag out] docs/user",
                "  (XML comments cannot contain a double hyphen; the flags are ordinary ones.)",
                $"  Source: {Comment(SourceLabel(page.SourcePath))}",
            ],
            Header = (page.DocKind.Length > 0 ? DocKindBadge(page, depth) + Environment.NewLine : "")
                   + SearchBox(depth, "doc-search", "Search the documentation", "Search docs"),
            Top = top.ToString(),
            Heading = page.Title,
            Lede = page.Lede,
            Bottom = nav is null ? "" : PageNav(page.Slug, depth, nav, titles),
            // docs-search.js hides the search box entirely if the index failed to load.
            Scripts = ["assets/js/search-index.js", "assets/js/docs-search.js"],
        }.Render();
    }

    /// <summary>
    /// One search box: the input, and the empty panel <c>docs-search.js</c> fills with results.
    ///
    /// <para><c>data-root</c> is how a result's link is built. The docs are read from disk as often
    /// as from a server, so a result cannot link to an absolute <c>/reference/…</c> path; every page
    /// already knows its own depth to the site root and hands it to the script here.</para>
    ///
    /// <para>Rendered <c>hidden</c> and unhidden by the script. A search box in a page whose
    /// JavaScript is off or has not arrived is a text field that swallows what you type, which is
    /// worse than no search box at all.</para>
    /// </summary>
    internal static string SearchBox(string depth, string cssClass, string label, string placeholder)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"  <div class=\"{cssClass}\" data-crf-search data-root=\"{depth}\" hidden>");
        sb.AppendLine("    <input type=\"search\" class=\"search-input\" autocomplete=\"off\" spellcheck=\"false\"");
        sb.AppendLine($"           aria-label=\"{E(label)}\" placeholder=\"{E(placeholder)}\"");
        sb.AppendLine("           role=\"combobox\" aria-expanded=\"false\" aria-autocomplete=\"list\">");
        sb.AppendLine("    <div class=\"search-panel\" role=\"listbox\" hidden></div>");
        sb.AppendLine("  </div>");
        return sb.ToString();
    }

    /// <summary>
    /// The guide badge in the header, linked to that guide's contents page — the first directory of
    /// the slug, so "reference/vias.html" leads to "reference/index.html" and a top-level page to the
    /// documentation home. On the contents page itself it stays plain text: a page never links to
    /// itself.
    /// </summary>
    private static string DocKindBadge(DocPage page, string depth)
    {
        int slash = page.Slug.IndexOf('/');
        string target = slash < 0 ? "index.html" : page.Slug[..slash] + "/index.html";
        if (string.Equals(target, page.Slug, StringComparison.Ordinal))
            return $"  <span class=\"doc-kind\" aria-current=\"page\">{E(page.DocKind)}</span>";
        return $"  <a class=\"doc-kind\" href=\"{Normalise(depth + target, page.Slug)}\">{E(page.DocKind)}</a>";
    }

    /// <summary>
    /// The compact Previous/Next pair at the top of the page, beside the breadcrumb — the same two
    /// links as <see cref="PageNav"/>, so a reader moving through the set need not scroll to the
    /// foot of a long page to turn it.
    /// </summary>
    private static string PageNavTop(string slug, string depth, SiteNav nav,
                                     IReadOnlyDictionary<string, string>? titles)
    {
        string? prev = nav.Previous(slug), next = nav.Next(slug);
        if (prev is null && next is null) return "";

        string Label(string s) => titles is not null && titles.TryGetValue(s, out var t)
            ? t : Path.GetFileNameWithoutExtension(s);

        string Href(string s) => Normalise(depth + s, slug);

        var sb = new StringBuilder();
        sb.AppendLine("    <nav class=\"page-nav-top\" aria-label=\"Previous and next page\">");
        if (prev is not null)
            sb.AppendLine($"      <a class=\"prev\" href=\"{Href(prev)}\" title=\"Previous: {E(Label(prev))}\">"
                        + $"<span class=\"arrow\">‹</span><span class=\"name\">{E(Label(prev))}</span></a>");
        if (next is not null)
            sb.AppendLine($"      <a class=\"next\" href=\"{Href(next)}\" title=\"Next: {E(Label(next))}\">"
                        + $"<span class=\"name\">{E(Label(next))}</span><span class=\"arrow\">›</span></a>");
        sb.AppendLine("    </nav>");
        return sb.ToString();
    }

    /// <summary>
    /// The Previous/Next pair at the foot of the page.
    ///
    /// <para>This is what makes the set readable end to end: a reader who starts at the index can
    /// reach the last page without ever going back to it. Both ends of the chain are deliberately
    /// asymmetric rather than absent — the first page still offers Next, the last still offers
    /// Previous — so a missing link always means a broken chain and never "this is an edge".</para>
    /// </summary>
    private static string PageNav(string slug, string depth, SiteNav nav,
                                  IReadOnlyDictionary<string, string>? titles)
    {
        string? prev = nav.Previous(slug), next = nav.Next(slug);
        if (prev is null && next is null) return "";

        string Label(string s) => titles is not null && titles.TryGetValue(s, out var t)
            ? t : Path.GetFileNameWithoutExtension(s);

        string Href(string s) => Normalise(depth + s, slug);

        var sb = new StringBuilder();
        sb.AppendLine("<nav class=\"page-nav\">");
        sb.AppendLine(prev is null
            ? "  <span></span>"
            : $"  <a class=\"prev\" href=\"{Href(prev)}\"><span class=\"dir\">Previous</span>"
              + $"<span class=\"name\">{E(Label(prev))}</span></a>");
        sb.AppendLine(next is null
            ? "  <span></span>"
            : $"  <a class=\"next\" href=\"{Href(next)}\"><span class=\"dir\">Next</span>"
              + $"<span class=\"name\">{E(Label(next))}</span></a>");
        sb.AppendLine("</nav>");
        return sb.ToString();
    }

    /// <summary>
    /// "Docs &gt; Reference &gt; Components", where every segment but the last is a link back up the
    /// tree. Written as "Docs > Reference > Components" in the front-matter; the generator derives
    /// the hrefs, so a moved page cannot leave a stale one behind.
    /// </summary>
    private static string Breadcrumb(DocPage page, string depth)
    {
        var parts = page.Breadcrumb;
        var sb = new StringBuilder();
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append(" › ");
            if (i == parts.Count - 1) { sb.Append(E(parts[i])); continue; }

            // "Docs" is the site root; anything between is a section index.
            string href = i == 0
                ? depth + "index.html"
                : Normalise(depth + string.Join('/', parts.Skip(1).Take(i).Select(Slugify)) + "/index.html",
                            page.Slug);
            sb.Append($"<a href=\"{href}\">{E(parts[i])}</a>");
        }
        return sb.ToString();
    }

    private static string Slugify(string s) => s.ToLowerInvariant().Replace(' ', '-');

    /// <summary>Collapse "../reference/index.html" to "index.html" when the page is already there.</summary>
    private static string Normalise(string href, string slug)
    {
        string pageDir = Path.GetDirectoryName(slug)?.Replace(Path.DirectorySeparatorChar, '/') ?? "";
        string target  = Path.GetFullPath(Path.Combine("/site", pageDir, href));
        string rel = Path.GetRelativePath(Path.Combine("/site", pageDir), target);
        return rel.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>A path that is safe inside an XML comment (no double hyphen).</summary>
    private static string Comment(string s) => s.Replace("--", "-‑");

    /// <summary>
    /// The source path as a reader can act on it: relative to the working directory, with forward
    /// slashes. An absolute build-machine path in a shipped page tells nobody anything.
    /// </summary>
    private static string SourceLabel(string path)
    {
        var rel = Path.GetRelativePath(Directory.GetCurrentDirectory(), path);
        return (rel.StartsWith("..", StringComparison.Ordinal) ? path : rel)
               .Replace(Path.DirectorySeparatorChar, '/');
    }
}
