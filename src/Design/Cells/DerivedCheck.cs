using CircuitRF.Design.Workspace;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Cells;

/// <summary>
/// Whether the file a plugin derived a cell from is still the file it was derived from (brief S2L-2 R-s2l2-4): the cell's <c>derivedFrom</c> records
/// the file and its SHA-256, and this is the one function <c>check</c> and the instance menu both ask. A file that has changed, or that is gone, is
/// <c>derived.stale</c>, a warning: the cell still works, and says it is not what the file now gives.
/// </summary>
public static class DerivedCheck
{
    public const string StaleId = "derived.stale";

    /// <summary>The recorded source of the cell at <paramref name="cellDir"/>, or null when it has none or its <c>.ccell</c> does not read.</summary>
    public static CcellDerivedFrom? Recorded(string cellDir)
    {
        try { return CellPersistence.LoadFromFile(Path.Combine(cellDir, CellFolder.CcellFileName)).DerivedFrom; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The recorded file as an absolute path: workspace-relative as recorded, else as written.</summary>
    public static string? FileOf(string cellDir, CcellDerivedFrom derived)
    {
        if (derived.File.Length == 0) return null;
        if (Path.IsPathRooted(derived.File)) return derived.File;
        string? workspace = WorkspaceRootFinder.WorkspaceDirOf(cellDir);
        return workspace is null ? null : Path.GetFullPath(Path.Combine(workspace, derived.File));
    }

    /// <summary>The findings for the cell at <paramref name="cellDir"/>: none when it records no source, or the source is as recorded.</summary>
    public static IReadOnlyList<Diagnostic> Validate(string cellDir)
    {
        if (Recorded(cellDir) is not { } derived || derived.Sha256.Length == 0) return [];
        string cell = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(cellDir)));
        if (FileOf(cellDir, derived) is not { } path)
            return [Stale(cellDir, $"{cell} is derived from {derived.File}, which is not in a workspace this cell can find it in.")];
        if (!File.Exists(path))
            return [Stale(cellDir, $"{cell} is derived from {derived.File}, which is missing.")];
        string now = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        return string.Equals(now, derived.Sha256, StringComparison.Ordinal) ? []
            : [Stale(cellDir, $"{cell} is derived from {derived.File}, which has changed since: its SHA-256 is not the one recorded when {derived.Plugin} {derived.PluginVersion} made the cell. Convert Again makes it from the file as it is.")];
    }

    private static Diagnostic Stale(string cellDir, string sentence)
        => Diagnostic.Create(StaleId, DiagnosticSeverity.Warning, "{path}: {sentence}", ("path", cellDir), ("sentence", sentence));
}
