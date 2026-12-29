using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Render;
using SkiaSharp;

namespace CircuitRF.Cli;

/// <summary>
/// <c>circuitrf report &lt;deck.json&gt; -o review.pdf</c> — a design review as slides (<c>cli.md</c> §51).
///
/// <para><b>It draws no picture of its own.</b> Each picture on a slide is a <c>plot</c> or <c>render</c> command, run here by that verb
/// and taken where it would have been encoded (<see cref="VectorPage.Capture"/>), so it is the same drawing. <b>Everything in the report is
/// vector</b>: a picture that can only be a bitmap (<c>--look realistic</c>, a surface field) is refused by its own verb, which is asked for an SVG.</para>
///
/// <para>Relative paths in a deck are the deck's own folder's. Exit 0 written · 1 refused: a deck that cannot be read, or a picture whose
/// command failed, named by its slide.</para>
/// </summary>
internal static class ReportVerb
{
    private const string Verb = "report";

    public static int Run(string[] args)
    {
        string? input = null, output = null;
        for (int i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "-o" or "--output" when i + 1 < args.Length: output = args[++i]; break;
                case var a when a.StartsWith('-'): return JsonRun.Fail(CliDiagnostics.RunUnknownOption(Verb, a));
                case var a when input is not null: return JsonRun.Fail(CliDiagnostics.RunMultipleInputs(Verb, a));
                case var a: input = a; break;
            }
        if (input is null || output is null)
        {
            int code = JsonRun.Fail(input is null ? CliDiagnostics.InputRequired(Verb, "deck.json") : CliDiagnostics.ReportNeedsPdf());
            Console.Error.WriteLine("Usage: circuitrf report <deck.json> -o <review.pdf>");
            return code;
        }
        if (!output.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return JsonRun.Fail(CliDiagnostics.ReportNeedsPdf());
        JsonRun.InputPath = input;

        SlideDeck deck;
        try { deck = SlideDeck.Read(File.ReadAllText(input)); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return JsonRun.Fail(CliDiagnostics.ReportDeckUnreadable(input, e.Message)); }

        string folder = Path.GetDirectoryName(Path.GetFullPath(input))!, scratch = Directory.CreateTempSubdirectory("circuitrf-report-").FullName;
        var drawings = new List<IDisposable>();
        byte[] pdf;
        int drawn = 0, pictures = deck.Slides.Sum(s => s.Items?.Count(i => i.Picture is not null) ?? 0);
        try
        {
            pdf = SlideDeckDocument.Pdf(deck, (item, w, h) =>
            {
                RunHost.Cancellation.ThrowIfCancellationRequested();
                var picture = Draw(item, w, h, folder, scratch, drawings);
                RunHost.Observer?.Invoke(new CircuitRF.Engine.RunProgress("Drawing", ++drawn, Math.Max(drawn, pictures)));
                return picture;
            });
        }
        catch (PictureFailed e) { return JsonRun.Fail(CliDiagnostics.ReportPictureFailed(e.Command, e.Message)); }
        finally
        {
            foreach (var b in drawings) b.Dispose();
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(output)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllBytes(output, pdf);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return JsonRun.Fail(CliDiagnostics.RenderWriteFailed(output, e.Message)); }
        JsonRun.AddOutput("pdf", output);
        Console.WriteLine($"Wrote {output} ({deck.Slides.Count + 1} slides)");
        return 0;
    }

    private sealed class PictureFailed(string command, string why) : Exception(why) { public string Command { get; } = command; }

    private static SlidePicture Draw(SlideItem item, float w, float h, string folder, string scratch, List<IDisposable> keep)
    {
        var argv = item.Picture!.ToList();
        string said = string.Join(" ", argv);
        if (argv.Count < 2 || argv[0] is not ("plot" or "render")) throw new PictureFailed(said, "a picture is a plot or render command with its file.");
        if (argv.Contains("-o")) throw new PictureFailed(said, "leave out -o: the picture goes on the slide.");
        // the deck's own folder: its file, and the files its options name
        for (int i = 1; i < argv.Count; i++)
        {
            string local = Path.Combine(folder, argv[i]);
            if (!Path.IsPathRooted(argv[i]) && !argv[i].StartsWith('-') && File.Exists(local)) argv[i] = local;
            else argv[i] = System.Text.RegularExpressions.Regex.Replace(argv[i], "(?<=(^|,)file=)[^,]+", m => Path.IsPathRooted(m.Value) ? m.Value : Path.Combine(folder, m.Value));
        }
        // a drawing is laid out larger than its place, so its lines and lettering are as fine as they are in a file of their own
        float up = argv[0] == "plot" ? 1.25f : 2;
        if (argv[0] == "plot" && !argv.Contains("--size")) argv.Add("--fill");
        // a drawing's sheet is laid out in points: at the size of its place its text is the size it is meant to be
        if (argv.Contains("--drawing")) up = 1;
        if (!argv.Contains("--size")) argv.AddRange(["--size", $"{(int)(w * up)}x{(int)(h * up)}"]);
        if (!argv.Contains("--background")) argv.AddRange(["--background", "transparent"]);
        if (argv[0] == "render" && !argv[1].EndsWith(".cdd", StringComparison.OrdinalIgnoreCase)) argv.Add("--no-metadata");
        string file = Path.Combine(scratch, "p" + keep.Count + ".svg");
        argv.AddRange(["-o", file]);

        SlidePicture? got = null;
        VectorPage.Capture = (pw, ph, draw) =>
        {
            using var recorder = new SKPictureRecorder();
            draw(recorder.BeginRecording(new SKRect(0, 0, pw, ph)));
            var recorded = recorder.EndRecording();
            keep.Add(recorded);
            got = new SlidePicture(pw, ph, c => c.DrawPicture(recorded));
        };
        PluginVerbRunResult run;
        try { run = Quiet(argv); }
        finally { VectorPage.Capture = null; }
        if (run.Exit == 130) throw new OperationCanceledException();
        if (run.Exit != 0) throw new PictureFailed(said, run.Why);
        return got ?? throw new PictureFailed(said, "it drew nothing.");
    }

    private sealed record PluginVerbRunResult(int Exit, string Why);

    /// <summary>The verb with collectors of its own, as a plugin's host call runs one.</summary>
    private static PluginVerbRunResult Quiet(IReadOnlyList<string> argv)
    {
        var run = PluginVerbs.Instance.Run(argv, null, RunHost.Cancellation);
        string why = run.Document?["error"] is JsonValue v ? v.ToString()
            : (run.Document?["diagnostics"] as JsonArray)?.OfType<JsonObject>().LastOrDefault()?["message"]?.ToString() ?? "the command failed.";
        return new PluginVerbRunResult(run.ExitCode, why);
    }
}
