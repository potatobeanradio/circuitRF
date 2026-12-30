using CircuitRF.Design.Theming;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render;
using CircuitRF.Render.Scene3D;
using SkiaSharp;

namespace CircuitRF.Cli;

/// <summary>
/// <c>render &lt;view&gt;.c3d --filled</c>: the 3D view's Filled Lines picture, headless — hidden edges removed and every face filled, still
/// vector, orthographic. The drawing is <see cref="Em3dDrawingExport.Picture"/>, the one Copy as Vector and Export as Vector draw. What
/// <c>--hide</c> leaves out is reported, so a picture with its lid off can say so.
/// </summary>
internal static class RenderEm3dFilled
{
    public static int Draw(string path, RenderEm3d.Request req)
    {
        if (DocumentKinds.Classify(Path.GetFullPath(path)) != DocumentKind.ThreeD) return JsonRun.Fail(CliDiagnostics.RenderFieldOnCem("--filled", path));
        if (req.Field is not null || req.Realistic || req.Sections.Count > 0)
            return JsonRun.Fail(CliDiagnostics.RenderEm3dMultipleViews("--filled and " + (req.Field is not null ? "--field" : req.Realistic ? "--look realistic" : "--section")));
        var (projection, bad) = RenderEm3dField.Direction(req.ViewDir, req.Iso || req.ViewDir is null);
        if (bad is { } malformed) return malformed;
        if (RenderEm3d.Load(path, req with { Transparency = [] }, out var loaded, wiresDrawn: req.Setup is null) is { } notLoaded) return notLoaded;
        if (loaded.Refusal is { } why) return JsonRun.Fail(CliDiagnostics.RenderEm3dUnbuildable(path, why));
        var problem = loaded.Generated!.Problem!;
        var (theme, _, _, themeRefusal) = req.themeOf(loaded.Path);
        if (themeRefusal is { } tr) return tr;

        var leads = loaded.Generated.Origins.Where(o => o.Value.Lead).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        // a name is an object's or a material's; a material takes everything made of it
        var (omit, badHide) = Named(problem, leads, req.Hide);
        if (badHide is { } h1) return h1;
        var (focus, badFocus) = Named(problem, leads, req.Focus);
        if (badFocus is { } f1) return f1;

        if (RenderTransparency.Parse(req.Transparency, out var through) is { } badThrough) return badThrough;
        var see = loaded.Elaboration is { } made ? Scene3DTransparency.MapOf(made.Provenance).ToDictionary(StringComparer.Ordinal) : new Dictionary<string, Scene3DTransparency>(StringComparer.Ordinal);
        foreach (var (name, percent) in through)
        {
            var (these, unknown) = Named(problem, leads, [name]);
            if (unknown is { } u1) return u1;
            foreach (string one in these) see[one] = new Scene3DTransparency(percent);
        }

        // a package's leads let the board's copper under them show, unless the command says how much
        foreach (string lead in leads) see.TryAdd(lead, new Scene3DTransparency(LeadPercent));

        Console.Error.WriteLine("[circuitRF] draw...");
        var colours = Em3dSectionRenderer.ObjectColours(problem, loaded.Generated.Origins, loaded.Elaboration?.Technology ?? loaded.Resolution.Source?.Technology, theme, req.Variant);
        if (req.Colors.Count > 0)
        {
            var own = new Dictionary<string, SKColor>(colours, StringComparer.Ordinal);
            foreach (string entry in req.Colors)
            {
                int eq = entry.LastIndexOf('=');
                if (eq <= 0 || eq == entry.Length - 1) return JsonRun.Fail(CliDiagnostics.RenderLayerColorMalformed(entry));
                if (!Rgba.TryParseHex(entry[(eq + 1)..].Trim(), out var c)) return JsonRun.Fail(CliDiagnostics.RenderLayerColorBadValue(entry[..eq].Trim(), entry[(eq + 1)..].Trim()));
                var (these, unknown) = Named(problem, leads, [entry[..eq].Trim()]);
                if (unknown is { } u) return u;
                foreach (string one in these) own[one] = new SKColor(c.R, c.G, c.B);
            }
            colours = own;
        }
        int w = (int)Math.Round(req.Width * req.Scale), h = (int)Math.Round(req.Height * req.Scale);
        Em3dPictureWindow? window = null;
        if (focus.Count > 0)
        {
            var only = problem with { Solids = [.. problem.Solids.Where(x => focus.Contains(x.Name))], Sheets = [.. problem.Sheets.Where(x => focus.Contains(x.Name))], Ports = [] };
            var framed = Em3dSectionScene.Outline(only, projection, new Em3dOutlineOptions { Hidden = Em3dHiddenEdges.Shown }, out _);
            double hw = (framed.FrameMax.U - framed.FrameMin.U) / 2, hh = (framed.FrameMax.V - framed.FrameMin.V) / 2, shape = (double)w / (req.Heat is null ? h : h - LegendShare * h);
            if (hw < hh * shape) hw = hh * shape; else hh = hw / shape;
            window = new Em3dPictureWindow(new Uv((framed.FrameMin.U + framed.FrameMax.U) / 2, (framed.FrameMin.V + framed.FrameMax.V) / 2), hw, hh);
        }
        IReadOnlyList<Em3dPictureField>? heat = null;
        int top = 0;   // the page's top, kept for the legend
        Em3dPictureChrome? chrome = null;
        if (req.Heat is { } temps)
        {
            var (fields, legend, refusal) = RenderHeat.Load(temps, problem, loaded.Elaboration);
            if (refusal is not null) return JsonRun.Fail(CliDiagnostics.RenderHeatUnreadable(temps, refusal));
            heat = fields;
            chrome = new Em3dPictureChrome { PagePerDip = h * LegendShare / 72, Legends = [legend!] };
            top = (int)(LegendShare * h);
            // the parts step back, each in its own shade, so that the only strong colours are temperatures
            colours = colours.ToDictionary(c => c.Key, c => new SKColor(Pale(c.Value.Red), Pale(c.Value.Green), Pale(c.Value.Blue)), StringComparer.Ordinal);
        }
        // drawn large and brought down to the page, so an edge is thin beside a bond wire
        var picture = Em3dDrawingExport.Picture(problem, projection, colours, theme, omit, maxSide: Fine * Math.Max(req.Width, req.Height), window: window,
            transparency: see.Count > 0 ? see : null, fills: true, edges: true, fields: heat, bands: heat is null ? Em3dFieldBands.Count : RenderHeat.BandCount, ct: RunHost.Cancellation);
        if (picture.Note is { } note) Console.Error.WriteLine("note: " + note);

        // the page asked for, the drawing at its centre
        float k = (float)(1 - 2 * req.Margin) * Math.Min(w / picture.Width, (h - top) / picture.Height);
        byte[] bytes = req.emit(w, h, canvas =>
        {
            canvas.Save();
            if (!req.Transparent) canvas.Clear(SKColors.White);
            canvas.Translate((w - picture.Width * k) / 2, top + (h - top - picture.Height * k) / 2);
            canvas.Scale(k);
            canvas.ClipRect(new SKRect(0, 0, picture.Width, picture.Height));
            picture.Draw(canvas);
            canvas.Restore();
            if (chrome is not null) Em3dDrawingSheet.DrawChrome(canvas, w, h, 1, null, chrome, textAsPaths: true);
        });
        RunHost.Cancellation.ThrowIfCancellationRequested();
        if (bytes.Length == 0) return JsonRun.Fail(CliDiagnostics.RenderWriteFailed(req.Output, "the encoder produced no bytes"));
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(req.Output)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllBytes(req.Output, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return JsonRun.Fail(CliDiagnostics.RenderWriteFailed(req.Output, ex.Message)); }
        JsonRun.AddOutput(req.Format, req.Output);
        Console.WriteLine($"Wrote {req.Output} ({w}x{h}, {projection.Name}{(req.Hide.Count > 0 ? "; not shown: " + string.Join(", ", req.Hide) : "")})");
        return 0;
    }

    private static byte Pale(byte c) => (byte)(c + 0.55 * (255 - c));
    private const double LegendShare = 0.11;
    private const float Fine = 3;
    private const int LeadPercent = 40;

    /// <summary>The wire array a wire's name states: MD1 of "U1/wire/XP.MD1/3".</summary>
    private static string Array(string wire)
    {
        int last = wire.LastIndexOf('/');
        return last < 0 ? "" : wire[(wire.LastIndexOfAny(['/', '.'], last - 1) + 1)..last];
    }

    /// <summary>The objects <paramref name="names"/> are: a name is an object's, a wire array's, or a material's, which takes everything made of it, <c>airbox</c>, <c>ports</c>
    /// or a package's <c>leads</c>. A name nothing here has is refused with the ones there are.</summary>
    private static (HashSet<string> Objects, int? Refusal) Named(Em3dProblem problem, HashSet<string> leads, IReadOnlyList<string> names)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            bool Same(string s) => string.Equals(s, name, StringComparison.OrdinalIgnoreCase) || s.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase);
            string[] these = Same("airbox") ? [Scene3DBuilder.AirBoxEdgesName] : Same("ports") ? [.. problem.Ports.Select(p => p.Name)] : Same("leads") && leads.Count > 0 ? [.. leads]
                : [.. problem.Solids.Where(s => Same(s.Name) || Same(s.Material) || s.Primitive is Em3dSweep && Array(s.Name).Equals(name, StringComparison.OrdinalIgnoreCase)).Select(s => s.Name), .. problem.Sheets.Where(s => Same(s.Name) || Same(s.Material)).Select(s => s.Name)];
            if (these.Length == 0 && !Same("ports"))
                return (found, JsonRun.Fail(CliDiagnostics.RenderHideUnknown(name, string.Join(", ", problem.Solids.Select(s => s.Material).Concat(problem.Sheets.Select(s => s.Material)).Distinct().Order().Append("airbox").Append("ports")))));
            found.UnionWith(these);
        }
        return (found, null);
    }
}
