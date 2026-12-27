using System.Net;
using System.Text;

namespace CircuitRF.Design.Docs;

/// <summary>
/// The page every circuitRF documentation page is: head, header, reading column and footer around a body. The User-Docs factory
/// (<c>tools/DocGen</c>) writes the shipped pages with it and Help draws a plugin's pages with it (<see cref="Plugins.PluginDocs"/>), so a
/// change here changes both. The styling itself is <c>docs/user/assets/css/circuitrf-docs.css</c>.
/// </summary>
/// <param name="Title">The browser's title, whole.</param>
/// <param name="Root">What leads from the page to the docs root: <c>../</c> a folder down, or <c>/</c> on the Help server.</param>
/// <param name="Body">The page's HTML.</param>
public sealed record DocShell(string Title, string Root, string Body)
{
    /// <summary>The text of a comment in the head, line by line; empty for none.</summary>
    public IReadOnlyList<string> Comment { get; init; } = [];
    /// <summary>HTML in the header after the brand: the guide's badge, the search box.</summary>
    public string Header { get; init; } = "";
    /// <summary>HTML above the heading, such as the breadcrumb and the previous and next links; empty for none.</summary>
    public string Top { get; init; } = "";
    /// <summary>The page's heading, as text; null when <see cref="Body"/> has its own.</summary>
    public string? Heading { get; init; }
    public string Lede { get; init; } = "";
    /// <summary>HTML after the body, inside the reading column.</summary>
    public string Bottom { get; init; } = "";
    /// <summary>The footer's one line, as text.</summary>
    public string Footer { get; init; } = "circuitRF — RF circuit simulator";
    /// <summary>Scripts, relative to the docs root.</summary>
    public IReadOnlyList<string> Scripts { get; init; } = [];

    public static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>The complete HTML file.</summary>
    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine($"<title>{E(Title)}</title>");
        sb.AppendLine($"<link rel=\"icon\" href=\"{Root}assets/img/favicon.svg\" type=\"image/svg+xml\">");
        sb.AppendLine($"<link rel=\"stylesheet\" href=\"{Root}assets/css/circuitrf-docs.css\">");
        if (Comment.Count > 0)
        {
            sb.AppendLine("<!--");
            foreach (string line in Comment) sb.AppendLine(line);
            sb.AppendLine("-->");
        }
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine();
        sb.AppendLine("<header class=\"doc-header\">");
        sb.AppendLine($"  <a class=\"brand\" href=\"{Root}index.html\">"
                    + $"<img class=\"logo\" src=\"{Root}assets/img/favicon.svg\" alt=\"circuitRF\">"
                    + "<span class=\"wordmark\">circuitRF</span></a>");
        sb.Append(Header);
        sb.AppendLine("</header>");
        sb.AppendLine("<hr class=\"doc-headrule\">");
        sb.AppendLine();
        sb.AppendLine("<main class=\"page\">");
        if (Top.Length > 0)
        {
            sb.AppendLine("  <div class=\"page-top\">");
            sb.Append(Top);
            sb.AppendLine("  </div>");
        }
        sb.AppendLine();
        if (Heading is not null) sb.AppendLine($"  <h1>{E(Heading)}</h1>");
        if (Lede.Length > 0) sb.AppendLine($"  <p class=\"lede\">{E(Lede)}</p>");
        sb.AppendLine();
        sb.AppendLine(Body);
        sb.Append(Bottom);
        sb.AppendLine("</main>");
        sb.AppendLine();
        sb.AppendLine("<footer class=\"doc-footer\">");
        sb.AppendLine($"  <img src=\"{Root}assets/img/circuitRF-mark.svg\" alt=\"\">");
        sb.AppendLine($"  <span>{E(Footer)}</span>");
        sb.AppendLine("  <span class=\"spacer\"></span>");
        sb.AppendLine($"  <a href=\"{Root}index.html\">Documentation home</a>");
        sb.AppendLine("</footer>");
        sb.AppendLine();
        // Deferred, so a page whose scripts have not run yet is complete apart from a search box that does nothing.
        foreach (string script in Scripts) sb.AppendLine($"<script src=\"{Root}{script}\" defer></script>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }
}
