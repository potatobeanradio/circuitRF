using System.IO.Compression;

namespace CircuitRF.Design.ProcessKits;

/// <summary>A process kit inside a <c>.zip</c>.</summary>
/// <param name="Name">The kit's name, <see cref="ProcessKits.NameOf"/>'s.</param>
/// <param name="FolderName">The folder it unpacks as: its own in the archive, or the archive's name for a kit at the top of it.</param>
/// <param name="Prefix">Its folder in the archive, ending in <c>/</c>; empty at the top.</param>
public sealed record ProcessKitInArchive(string Name, string FolderName, string Prefix);

/// <summary>
/// A process kit delivered as a <c>.zip</c>: found before anything is unpacked, because a process kit is referenced where it is and so goes
/// where the user keeps it, while a foundry's PDK is unpacked into the workspace (<see cref="Schematic.KitArchive"/>).
/// </summary>
public static class ProcessKitArchive
{
    /// <summary>
    /// The process kits in <paramref name="archivePath"/>: at its top, or below folders that hold nothing but one folder. Judged by
    /// <see cref="ProcessKits.IsKit"/> itself, on a scratch copy of each technology file, the material libraries it may name, and empty folders of the names it sits with.
    /// </summary>
    public static IReadOnlyList<ProcessKitInArchive> Find(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var files = zip.Entries.Select(e => (Entry: e, Path: PathOf(e))).Where(f => IsContent(f.Path)).ToList();
        if (!files.Any(f => IsTechnology(f.Path))) return [];

        for (string at = ""; ;)
        {
            if (KitAt(at) is { } here) return [here];
            var below = FoldersIn(at);
            if (below.Select(d => KitAt(at + d + "/")).OfType<ProcessKitInArchive>().ToList() is { Count: > 0 } kits) return kits;
            if (below.Count != 1) return [];
            at += below[0] + "/";
        }

        List<string> FoldersIn(string prefix) => [.. files
            .Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal) && f.Path.IndexOf('/', prefix.Length) > 0)
            .Select(f => f.Path[prefix.Length..f.Path.IndexOf('/', prefix.Length)]).Distinct(StringComparer.Ordinal)];

        ProcessKitInArchive? KitAt(string prefix)
        {
            var techs = files.Where(f => IsTechnology(f.Path) && f.Path.LastIndexOf('/') + 1 == prefix.Length
                                      && f.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (techs.Count != 1) return null;
            string scratch = Directory.CreateTempSubdirectory("crf-kit-").FullName;
            try
            {
                Unpack(techs[0].Entry, techs[0].Path[prefix.Length..], scratch);
                foreach (var (entry, path) in files)
                    if (path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith(Layout.MaterialLibraryPersistence.Extension, StringComparison.OrdinalIgnoreCase))
                        Unpack(entry, path[prefix.Length..], scratch);
                foreach (string folder in new[] { ProcessKits.ModelsFolder, ProcessKits.FitsFolder }.Intersect(FoldersIn(prefix)))
                    Directory.CreateDirectory(Path.Combine(scratch, folder));
                if (!ProcessKits.IsKit(scratch)) return null;
            }
            finally { Directory.Delete(scratch, recursive: true); }
            string folderName = prefix.Length == 0 ? Path.GetFileNameWithoutExtension(archivePath) : prefix.TrimEnd('/').Split('/')[^1];
            return new(Path.GetFileNameWithoutExtension(techs[0].Path), folderName, prefix);
        }
    }

    /// <summary>
    /// Unpacks <paramref name="kit"/> as <c>&lt;parentDir&gt;/&lt;FolderName&gt;</c> and returns that folder. One already there is replaced
    /// only with <paramref name="overwrite"/>, and only once the archive has unpacked whole.
    /// </summary>
    public static string Extract(string archivePath, ProcessKitInArchive kit, string parentDir, bool overwrite)
    {
        string destination = Path.GetFullPath(Path.Combine(parentDir, kit.FolderName));
        if (HasContent(destination) && !overwrite) throw new IOException($"'{destination}' already exists.");

        string partial = Path.Combine(Path.GetFullPath(parentDir), $".{kit.FolderName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(partial);
        try
        {
            using (var zip = ZipFile.OpenRead(archivePath))
                foreach (var entry in zip.Entries)
                {
                    string path = PathOf(entry);
                    if (!IsContent(path) || !path.StartsWith(kit.Prefix, StringComparison.Ordinal)) continue;
                    Unpack(entry, path[kit.Prefix.Length..], partial);
                }
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
            Directory.Move(partial, destination);
        }
        catch
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            throw;
        }
        return destination;
    }

    /// <summary>True for a folder that exists and holds anything.</summary>
    public static bool HasContent(string dir) => Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();

    private static void Unpack(ZipArchiveEntry entry, string relative, string dir)
    {
        string to = Path.GetFullPath(Path.Combine(dir, relative));
        if (!to.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException($"The archive names a file outside itself: '{relative}'.");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        entry.ExtractToFile(to);
    }

    private static string PathOf(ZipArchiveEntry entry) => entry.FullName.Replace('\\', '/');

    private static bool IsTechnology(string path) => path.EndsWith(ProcessKits.TechExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>A file of the delivery: not a folder's own entry, not what macOS adds beside the files it zips, and not a path out of it.</summary>
    private static bool IsContent(string path)
        => !path.EndsWith('/') && !path.Split('/').Contains("..") && !path.StartsWith(Schematic.KitArchive.MacResourceFolder + "/", StringComparison.Ordinal)
           && Path.GetFileName(path) is var name && !name.StartsWith("._", StringComparison.Ordinal) && name != ".DS_Store";
}
