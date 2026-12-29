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

    /// <summary>The one real reference a run's Touchstone is written at: port 1's resistance, or 50 when it has none.</summary>
    public static double FileReferenceOhms(IReadOnlyList<Complex> portZ0s) =>
        portZ0s.Count > 0 && portZ0s[0].Real > 0 ? portZ0s[0].Real : 50;

    /// <summary>A writer for <see cref="Engine.Mom.PlanarSolveSettings.SolvedSoFar"/>: every call replaces the file with the
    /// points given. A failed write is let go: the points are a convenience, and the run must not stop for one.
    /// <paramref name="portZ0s"/> are the references the points are in, one per port. The file states one reference, so the
    /// points are converted to <see cref="FileReferenceOhms"/> first, as the finished run's Touchstone is.</summary>
    public static Action<IReadOnlyList<(double FrequencyHz, Mat<Complex> S)>> Writer(string path, IReadOnlyList<Complex> portZ0s) => points =>
    {
        if (points.Count == 0) return;
        try
        {
            Complex z0 = FileReferenceOhms(portZ0s);
            Complex[] from = [.. portZ0s], to = [.. portZ0s.Select(_ => z0)];
            bool convert = from.Any(z => z != z0);
            var snp = new SNP([.. points.Select(p => p.FrequencyHz)],
                              [.. points.Select(p => convert ? RFNetwork.SToS(p.S, from, to) : p.S)],
                              MatrixType.S, MatrixFormat.RI, z0);
            snp.Comments.Add(new CommentEntry(-1, $" Partial: {points.Count} solved point(s) of a run that has not finished."));
            // A first run's results folder is otherwise made when the run publishes, too late for these.
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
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
