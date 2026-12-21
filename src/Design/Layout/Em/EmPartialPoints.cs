// A planar sweep's solved points, kept on disk while the sweep goes on: a run killed part way (a timeout, a closed
// terminal, a machine that went to sleep) keeps every point it finished instead of none. The file sits beside the
// result as <name>.partial.sNp and is removed once the full result is published, so one found later is always a run
// that did not finish.

using System.Numerics;
using RfCore;
using NumFlat;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The points a planar run has solved so far, as a Touchstone file beside its result.</summary>
public static class EmPartialPoints
{
    /// <summary>Where a run's partial points go: the Touchstone's own name with <c>.partial</c> before its extension.</summary>
    public static string PathFor(EmResultPaths paths, int ports) => paths.SnpBase + $".partial.s{ports}p";

    /// <summary>The note a run gives with the first point it writes.</summary>
    public static string Note(string path) =>
        $"Each solved frequency point is written to {path} as the sweep goes on; it is removed when the run finishes.";

    /// <summary>A writer for <see cref="Engine.Mom.PlanarSolveSettings.SolvedSoFar"/>: every call replaces the file with the
    /// points given. A failed write is let go: the points are a convenience, and the run must not stop for one.</summary>
    public static Action<IReadOnlyList<(double FrequencyHz, Mat<Complex> S)>> Writer(string path, Complex z0) => points =>
    {
        if (points.Count == 0) return;
        try
        {
            var snp = new SNP([.. points.Select(p => p.FrequencyHz)], [.. points.Select(p => p.S)], MatrixType.S, MatrixFormat.RI, z0);
            snp.Comments.Add(new CommentEntry(-1, $" Partial: {points.Count} solved point(s) of a run that has not finished."));
            string temp = path + ".tmp";
            TouchstoneIO.WriteFile(snp, temp);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    };

    /// <summary>Removes a run's partial points, if any.</summary>
    public static void Remove(string path)
    {
        try { File.Delete(path); File.Delete(path + ".tmp"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
