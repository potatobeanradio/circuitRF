using CircuitRF.Design.Layout;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// The technologies a plugin may choose from when the workspace does not hold the one it needs (<c>"anywhere": true</c> on a
/// <c>technology</c> parameter, apiVersion 5): the workspace's own, circuitRF's built-in and installed ones by id, and any <c>.ctech</c> by
/// its path. A placed cell names one the same way, and one from outside is copied into the workspace's <c>tech/</c> first, so
/// the workspace still opens on another computer.
/// </summary>
public static class PluginTechnologies
{
    /// <summary>What the picker lists: the workspace's files, then each catalog technology the workspace has no copy of.</summary>
    public static IReadOnlyList<string> Choices(string? workspaceDir)
    {
        var own = PluginParams.TechnologyChoices(workspaceDir);
        var have = own.Select(p => Path.GetFileNameWithoutExtension(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. own, .. TechnologyCatalog.All.Select(e => e.Id).Where(id => !have.Contains(id))];
    }

    /// <summary>The technology <paramref name="text"/> names, and its file when it is one.</summary>
    public static (Technology? Tech, string? Path) Load(string text, string? workspaceDir)
    {
        if (FileOf(text, workspaceDir) is { } file) return (TechnologyResolver.LoadForPath(file), file);
        return TechnologyCatalog.Find(text) is { } entry ? (TechnologyCatalog.Load(entry), entry.FilePath) : (null, null);
    }

    /// <summary>The workspace's own file for <paramref name="text"/>, copied there when it is not in the workspace yet: a catalog
    /// technology as New Workspace copies one, any other file with the material libraries it names. A different technology
    /// already there under the name is left alone and the copy takes the next free one.</summary>
    public static (string? Path, string? Refusal) Bring(string text, string? stagingDir, string workspaceDir)
    {
        string? file = FileOf(text, workspaceDir) ?? (stagingDir is null ? null : FileOf(text, stagingDir));
        if (file is null)
            return TechnologyCatalog.Find(text) is { } entry ? (WorkspaceCreate.InstallTechnology(workspaceDir, entry.Id), null)
                : (null, $"{text} is not a technology in the workspace, one circuitRF has, or a .ctech file.");
        if (WorkspaceTree.IsInside(file, workspaceDir)) return (file, null);
        // read without its material libraries: a generic one that is not beside it is filled in from the built-in
        Technology tech;
        try { tech = TechPersistence.DeserializeUnresolved(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException or NotSupportedException)
        { return (null, $"{Path.GetFileName(file)} is not a technology circuitRF can read: {e.Message}"); }
        var libraries = TechnologyCatalog.LibrariesToCarry(file, tech.MaterialLibraries, out string? refusal);
        if (refusal is not null) return (null, refusal);

        string json = File.ReadAllText(file), dir = Path.Combine(workspaceDir, "tech"), stem = Path.GetFileNameWithoutExtension(file);
        string target = Path.Combine(dir, stem + ".ctech");
        for (int n = 2; File.Exists(target) && File.ReadAllText(target) != json; n++) target = Path.Combine(dir, $"{stem}-{n}.ctech");
        if (File.Exists(target)) return (target, null);
        Directory.CreateDirectory(dir);
        File.WriteAllText(target, json);
        TechnologyCatalog.WriteLibrariesBeside(target, libraries);
        return (target, null);
    }

    /// <summary>A file of the technology <paramref name="text"/> names: the workspace's or its own, or for a built-in one a copy in
    /// <paramref name="scratchDir"/>. Null when it names none.</summary>
    public static string? PathOf(string text, string? workspaceDir, string scratchDir)
        => FileOf(text, workspaceDir) ?? FileOf(text, scratchDir)
           ?? (TechnologyCatalog.Find(text) is { } entry ? entry.FilePath ?? WorkspaceCreate.InstallTechnology(scratchDir, entry.Id) : null);

    private static string? FileOf(string text, string? dir)
    {
        if (!text.EndsWith(".ctech", StringComparison.OrdinalIgnoreCase) || (dir is null && !Path.IsPathRooted(text))) return null;
        string full = dir is null ? text : Path.GetFullPath(text, dir);
        return File.Exists(full) ? full : null;
    }
}
