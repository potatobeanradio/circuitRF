using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;

namespace CircuitRF.Design.ThreeD;

/// <summary>
/// Keeps finished 3D runs current across a file RENAME. A run records every file it read by path and hash, and the
/// document it solved with its technology's path; a renamed technology is then an input "no longer there" and a document
/// "since edited", and a result that took hours reads as out of date for a change that altered no number in it.
/// <para>Only what matched its run BEFORE the rename is carried across it: an input that was already different stays
/// different. Capture before the file moves, <see cref="Apply"/> after every reference has been rewritten.</para>
/// </summary>
public static class C3dRunRename
{
    internal sealed record Run(string Directory, string? Root, C3dRunDocument.Manifest Manifest, List<string> Paths, List<bool> Matched);

    /// <summary>The runs that name the file, as they stood before the rename.</summary>
    public sealed class Capture
    {
        internal string OldPath = "";
        internal IReadOnlyList<string> Views = [];
        internal List<Run> Runs { get; } = [];
    }

    /// <summary>Reads each run under <paramref name="runDirectories"/> that lists <paramref name="oldPath"/> as an input.</summary>
    /// <param name="views">The 3D views that name the file.</param>
    public static Capture Before(IEnumerable<string> runDirectories, string oldPath, IEnumerable<string> views)
    {
        var capture = new Capture { OldPath = Path.GetFullPath(oldPath), Views = [.. views.Where(IsView)] };
        foreach (string dir in runDirectories)
        {
            if (C3dRunDocument.ReadManifest(dir) is not { } manifest) continue;
            string? root = C3dRunDocument.WorkspaceRootOf(C3dRunDocument.InputsPathIn(dir));
            var paths = manifest.Files.Select(f => C3dRunDocument.Resolve(f.Path, root)).ToList();
            if (!paths.Contains(capture.OldPath, StringComparer.OrdinalIgnoreCase)) continue;
            var matched = manifest.Files.Zip(paths, (f, p) => File.Exists(p) && C3dRunDocument.HashOf(p, FormOf(manifest, f)) == f.Sha256).ToList();
            capture.Runs.Add(new Run(dir, root, manifest, paths, matched));
        }
        return capture;
    }

    /// <summary>Restates each captured run against the renamed file. Returns "path: message" per run that could not be written.</summary>
    public static IReadOnlyList<string> Apply(Capture capture, string newPath)
    {
        newPath = Path.GetFullPath(newPath);
        var failures = new List<string>();
        foreach (var run in capture.Runs)
        {
            string inputs = C3dRunDocument.InputsPathIn(run.Directory);
            try
            {
                var files = new List<C3dRunInput>(run.Manifest.Files.Count);
                for (int i = 0; i < run.Manifest.Files.Count; i++)
                {
                    var f = run.Manifest.Files[i];
                    string now = Same(run.Paths[i], capture.OldPath) ? newPath : run.Paths[i];
                    string hash = run.Matched[i] && C3dRunDocument.HashOf(now, FormOf(run.Manifest, f)) is { } h ? h : f.Sha256;
                    files.Add(f with { Path = C3dRunDocument.Store(now, run.Root), Sha256 = hash });
                }
                Rewrite(inputs, JsonSerializer.Serialize(run.Manifest with { Files = files }, C3dRunDocument.Json));
                RenameTechnology(run, capture, newPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                failures.Add($"{inputs}: {e.Message}");
            }
        }
        return failures;
    }

    /// <summary>The kept document's TechRef is spelled from the folder of the 3D view it is a copy of.</summary>
    private static void RenameTechnology(Run run, Capture capture, string newPath)
    {
        string kept = C3dRunDocument.PathIn(run.Directory);
        if (!File.Exists(kept) || JsonNode.Parse(File.ReadAllText(kept)) is not JsonObject doc) return;
        if (doc["TechRef"]?.GetValue<string>() is not { Length: > 0 } stored) return;
        foreach (string view in run.Paths.Where(IsView).Concat(capture.Views))
        {
            string dir = Path.GetDirectoryName(view)!;
            if (!Same(Path.GetFullPath(Path.Combine(dir, stored.Replace('\\', '/'))), capture.OldPath)) continue;
            doc["TechRef"] = Path.IsPathRooted(stored) ? newPath : Path.GetRelativePath(dir, newPath).Replace('\\', '/');
            Rewrite(kept, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return;
        }
    }

    /// <summary>Writes a run file and keeps its time: the kept document's is when the run was made.</summary>
    private static void Rewrite(string path, string text)
    {
        var written = File.GetLastWriteTimeUtc(path);
        AtomicFile.RewriteText(path, text);
        File.SetLastWriteTimeUtc(path, written);
        C3dRunDocument.ForgetCached(path);
    }

    private static bool IsView(string path) => path.EndsWith(C3dPersistence.Extension, StringComparison.OrdinalIgnoreCase);

    private static string FormOf(C3dRunDocument.Manifest m, C3dRunInput f) => m.Version >= 2 ? f.Form ?? C3dRunInput.Content : C3dRunInput.Content;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
