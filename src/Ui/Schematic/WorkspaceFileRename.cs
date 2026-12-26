using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Ui.Schematic;

/// <summary>
/// Renaming and duplicating a file other documents point AT — a technology (<c>.ctech</c>), a material library
/// (<c>.cmat</c>) or a Touchstone file — with every reference to it repaired.
///
/// <para><b>It is a move that stays in its folder</b>, so it goes through <see cref="WorkspaceMove"/> and the one table
/// in <see cref="MoveRefRegistry"/>. A reference is repaired when it RESOLVES to this exact file, never because it is
/// spelled like it: another open workspace with its own <c>tech/board.ctech</c> keeps it.</para>
///
/// <para>What is scanned is the workspaces that are OPEN. A workspace nobody has open is never read or written, which is
/// why a file belonging to another workspace is refused here (<see cref="WhyNotRename"/>).</para>
/// </summary>
public static class WorkspaceFileRename
{
    /// <summary>True for the file kinds Rename… and Duplicate… are offered on.</summary>
    public static bool Applies(string? path)
        => !string.IsNullOrEmpty(path)
        && (IsTechnology(path) || IsMaterialLibrary(path) || RfCore.TouchstoneIO.ParsePortsFromExtension(path) is > 0);

    private static bool IsTechnology(string path) => Path.GetExtension(path).Equals(".ctech", StringComparison.OrdinalIgnoreCase);

    private static bool IsMaterialLibrary(string path)
        => Path.GetExtension(path).Equals(MaterialLibraryPersistence.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Why this file cannot be renamed from the workspace at <paramref name="workspaceRoot"/>, or null when it can.</summary>
    public static string? WhyNotRename(string path, string workspaceRoot)
    {
        string name = Path.GetFileName(path);
        if (!File.Exists(path)) return $"'{name}' is not there any more.";
        if (WhyNotOurs(path, workspaceRoot, "renamed") is { } why) return why;

        // The next run of the setup writes the old name again, and every design would be left on the renamed copy.
        if (EmRecordOf(path) is { } record)
            return $"'{name}' is written by an EM setup, so the next run would write it again under its old name. "
                 + $"Change the setup's Output name instead ('{Path.GetFileName(record)}' holds the run).";
        return null;
    }

    /// <summary>Why this file's folder is not this workspace's to write in, or null when it is.</summary>
    public static string? WhyNotOurs(string path, string workspaceRoot, string verb)
    {
        string name = Path.GetFileName(path);
        string dir  = Path.GetDirectoryName(Path.GetFullPath(path))!;

        string? owner = WorkspaceRootFinder.WorkspaceDirOf(dir);
        if (owner is not null && !OwningRoot.Same(owner, workspaceRoot))
            return $"'{name}' belongs to another workspace, so it cannot be {verb} from here. Open that workspace and do it there.";

        if (OwningRoot.Of(dir) is { } root && !OwningRoot.Same(root, owner))
            return $"'{name}' is part of an installed model library, so it cannot be {verb}.";

        if (KitHolding(path, workspaceRoot) is { } kit)
            return $"'{name}' is part of the kit '{kit}', so it cannot be {verb}.";
        return null;
    }

    private static string? KitHolding(string path, string workspaceRoot)
    {
        try
        {
            var cws = WorkspacePersistence.LoadFromFile(Path.Combine(workspaceRoot, ".cws"));
            foreach (var kit in cws.PdkRefs ?? [])
                if (kit.Path.Length > 0
                    && !WorkspaceRootFinder.IsOutside(path, WorkspaceRefs.Resolve(kit.Path, workspaceRoot)))
                    return kit.Provider;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return null;
    }

    /// <summary>The run record beside a Touchstone that an EM run wrote, or null.</summary>
    private static string? EmRecordOf(string path)
    {
        if (RfCore.TouchstoneIO.ParsePortsFromExtension(path) is not > 0) return null;
        string[] records;
        try { records = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(path))!, "*" + EmResultNames.RecordExtension); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return records.FirstOrDefault(r => EmResultRecord.Load(r).Record is { } record && record.Files.Snp.Length > 0
                                        && string.Equals(EmResultRecord.Resolve(r, record.Files.Snp), Path.GetFullPath(path),
                                                         StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The file named <paramref name="stem"/> beside <paramref name="path"/>. The extension is kept: it says
    /// what the file is, and on a Touchstone how many ports it has.</summary>
    public static string Sibling(string path, string stem)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, stem + Path.GetExtension(path));

    /// <summary>A stem as typed: someone who types the extension too means the same file.</summary>
    public static string StemOf(string typed, string path)
        => typed.EndsWith(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase)
           ? typed[..^Path.GetExtension(path).Length] : typed;

    /// <summary>The name a duplicate is offered: <c>name_copy</c>, numbered when that is taken.</summary>
    public static string CopyStem(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path) + "_copy";
        string name = stem;
        for (int n = 2; File.Exists(Sibling(path, name)); n++) name = stem + n;
        return name;
    }

    /// <summary>What a rename is about to touch: every reference as it resolves BEFORE the file moves.</summary>
    public sealed class Plan
    {
        internal string OldPath { get; init; } = "";
        internal WorkspaceMove.MoveCapture Capture { get; init; } = new();
        internal C3dRunRename.Capture Runs { get; init; } = new();

        /// <summary>The files holding a reference to the renamed one.</summary>
        public IReadOnlyList<string> Referrers { get; internal init; } = [];
    }

    /// <summary>Reads every reference under <paramref name="openWorkspaceRoots"/>. Writes nothing.</summary>
    public static Plan Prepare(string oldPath, IReadOnlyList<string> openWorkspaceRoots)
    {
        oldPath = Path.GetFullPath(oldPath);
        var capture   = WorkspaceMove.Capture(openWorkspaceRoots);
        var referrers = capture.FilesNaming(oldPath);
        return new Plan
        {
            OldPath   = oldPath,
            Capture   = capture,
            Referrers = referrers,
            Runs      = C3dRunRename.Before(
                openWorkspaceRoots.SelectMany(WorkspaceMove.EnumerateFiles)
                    .Where(f => Path.GetFileName(f) == C3dRunDocument.InputsFileName)
                    .Select(f => Path.GetDirectoryName(f)!).Distinct(), oldPath, referrers),
        };
    }

    /// <summary>
    /// Renames the file and repairs every reference <paramref name="plan"/> found. The rename itself throws when it
    /// fails, with nothing changed; a reference that could not be written is reported and never rolled back
    /// (<see cref="WorkspaceMove"/>'s rule).
    /// </summary>
    public static MoveRewriteResult Rename(Plan plan, string newPath)
    {
        newPath = Path.GetFullPath(newPath);
        // A change of letter case alone finds its own file already there on Windows and macOS.
        bool caseOnly = string.Equals(plan.OldPath, newPath, StringComparison.OrdinalIgnoreCase);
        if (File.Exists(newPath) && !caseOnly) throw new IOException($"'{Path.GetFileName(newPath)}' already exists.");
        File.Move(plan.OldPath, newPath, overwrite: false);

        var result   = WorkspaceMove.Apply(plan.Capture, plan.OldPath, newPath);
        var failures = result.Failures.ToList();
        try { NameTechnologyAfter(newPath, onlyIfNamed: Path.GetFileNameWithoutExtension(plan.OldPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { failures.Add($"{newPath}: {e.Message}"); }
        failures.AddRange(C3dRunRename.Apply(plan.Runs, newPath));   // last: it hashes the files as they now are
        return new MoveRewriteResult(result.RewrittenFiles, failures);
    }

    /// <summary>
    /// Copies the file to <paramref name="newPath"/>, which must not exist. <paramref name="unsaved"/> is the document's
    /// text when it is open with unsaved edits: the copy is of what is on screen, and the original is left as it is.
    /// </summary>
    public static void Duplicate(string path, string newPath, string? unsaved = null)
    {
        if (File.Exists(newPath)) throw new IOException($"'{Path.GetFileName(newPath)}' already exists.");
        if (unsaved is not null) CircuitRF.Design.Cells.AtomicFile.WriteAllText(newPath, unsaved);
        else
        {
            File.Copy(path, newPath, overwrite: false);
            // A copy of a read-only file is made to be edited.
            if (new FileInfo(newPath) is { IsReadOnly: true } copy) copy.IsReadOnly = false;
        }
        NameTechnologyAfter(newPath, onlyIfNamed: null);
    }

    /// <summary>
    /// A technology's own Name follows its file's. On a rename only when it was the old file's name
    /// (<paramref name="onlyIfNamed"/>): a name somebody gave it — "RO4350B 20 mil" — is theirs. A duplicate always
    /// takes its own, or two technologies would read alike in every list.
    /// </summary>
    private static void NameTechnologyAfter(string path, string? onlyIfNamed)
    {
        if (!IsTechnology(path)) return;
        if (JsonNode.Parse(GzipTextFile.ReadAllTextAutoGzip(path)) is not JsonObject tech) return;
        if (onlyIfNamed is not null && tech["Name"]?.GetValue<string>() != onlyIfNamed) return;
        tech["Name"] = Path.GetFileNameWithoutExtension(path);
        CircuitRF.Design.Cells.AtomicFile.RewriteText(path, tech.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
