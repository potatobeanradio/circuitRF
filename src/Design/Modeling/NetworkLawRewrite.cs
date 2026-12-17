// Writing a network's named rules as laws in its schematic (docs/design/model-composer.md §4.3): Ld with the rule
// perFingerInverse becomes the drawn variable Ld = Ld0*N0/N over a new variable Ld0 that keeps Ld's value, unit, bounds,
// lock, tie and fitted error. The network is the same at every size, so nothing that was computed through it is stale; the
// user then edits the expression into whatever the layout follows. The window's action and `model laws` both call Run.

using System.Text.RegularExpressions;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Modeling;

/// <summary>What a rewrite did: the document after it, a line for each thing said, and each file it wrote with what was in it
/// before (null for a new one), so the window can undo it.</summary>
public sealed record LawRewriteResult(CmcDocument Document, IReadOnlyList<ModelLine> Lines, IReadOnlyList<(string Path, byte[]? Before)> Files);

public static class NetworkLawRewrite
{
    /// <summary>The law a rule is, over a coefficient; null for a rule a law cannot hold (the two that read the core's width
    /// offset) and for <c>fixed</c>.</summary>
    public static string? Law(string rule, string c) => rule switch
    {
        PeripheryScaling.PerFinger                => $"{c}*N/N0",
        PeripheryScaling.PerFingerInverse         => $"{c}*N0/N",
        PeripheryScaling.PerPeriphery             => $"{c}*N*W/(N0*W0)",
        PeripheryScaling.PerPeripheryInverse      => $"{c}*N0*W0/(N*W)",
        PeripheryScaling.PerWidth                 => $"{c}*W/W0",
        PeripheryScaling.PerWidthPerFingerInverse => $"{c}*W*N0/(W0*N)",
        _ => null,
    };

    /// <summary>Whether <paramref name="n"/> states a rule that could be written as a law.</summary>
    public static bool Applies(NetworkSettings n) => n.Schematic is not null && n.Variables.Values.Any(v => v.Scaling is { } r && Law(r, "c") is not null);

    /// <summary>
    /// Rewrites the rules of <paramref name="doc"/>'s network. A loose schematic is refused unless
    /// <paramref name="makeCell"/>, which makes a cell of it beside it first and leaves the file. Refused, nothing is changed.
    /// The document is returned, not written.
    /// </summary>
    public static LawRewriteResult Run(string cmcPath, CmcDocument doc, bool makeCell = false)
    {
        cmcPath = Path.GetFullPath(cmcPath);
        string dir = Path.GetDirectoryName(cmcPath)!;
        var n = CmcExtrinsic.Network(doc);
        if (n.Schematic is null) throw new ModelingException("Network", "there is no extrinsic network.");
        if (DeviceSizes.Base(doc) is not { } b)
            throw new ModelingException("BasePeriphery", "the base periphery is not set, and a law is written against it; state the measured device's fingers and unit width.");
        string path = DataImport.ResolveSource(dir, n.Schematic);
        var stale = CmcStamps.StaleSteps(cmcPath, doc);
        var before = SixPinNetwork.Of(dir, doc)!;
        var names = Convertible(before, n);
        if (names.Count == 0)
            throw new ModelingException("Network", "no value has a rule that can be written as a law.");

        var lines = new List<ModelLine>();
        var files = new List<(string Path, byte[]? Before)>();
        string? made = null;
        void Save(string file) { if (files.All(f => f.Path != file)) files.Add((file, File.Exists(file) ? File.ReadAllBytes(file) : null)); }
        try
        {
            var (model, view, cellName) = SchematicPersistence.LoadFromFile(path);
            if (NetworkCell.FolderOf(path) is not { } cell)
            {
                if (!makeCell)
                    throw new ModelingException(n.Schematic, "it is a loose schematic, and a law needs a cell to declare the device's size in; make it a cell first.");
                string loose = path;
                path = NetworkCell.Create(Path.GetDirectoryName(path)!, NameFor(Path.GetFileNameWithoutExtension(path)), model, b);
                cell = made = NetworkCell.FolderOf(path)!;
                foreach (string f in Directory.EnumerateFiles(cell, "*", SearchOption.AllDirectories)) files.Add((f, null));
                (model, view, cellName) = SchematicPersistence.LoadFromFile(path);
                n = n with { Schematic = Path.GetRelativePath(dir, path).Replace('\\', '/') };
                lines.Add(new ModelLine("cell", Path.GetFileName(cell), $"{Path.GetFileName(loose)} is now the cell {Path.GetFileName(cell)}; the file is left as it was."));
            }

            // The size parameters the laws read, unless the schematic draws a variable of the name, which would win.
            var needed = names.SelectMany(x => Regex.Matches(Law(x.Rule, "")!, "[NW]0?").Select(m => m.Value)).Distinct()
                              .OrderBy(x => NetworkSize.Names.ToList().IndexOf(x)).ToList();
            if (needed.Where(NetworkCell.Drawn(model).Contains).ToList() is { Count: > 0 } taken)
                throw new ModelingException(n.Schematic, $"it draws a variable called {taken[0]}, which a law needs for the device's size; rename it.");

            var used = before.Variables.Select(v => v.Name).Concat(before.Laws.Select(l => l.Name)).Concat(NetworkSize.Names)
                             .Concat(NetworkCell.Drawn(model)).ToHashSet(StringComparer.Ordinal);
            var vars = model.Components.Where(c => c.Symbol == SymbolKind.Var).ToList();
            var moved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, rule) in names)
            {
                if (vars.FirstOrDefault(c => c.Parameters.Any(p => p.Name == name)) is not { } block)
                    throw new ModelingException(n.Schematic, $"{name} is not drawn in a VAR, so it cannot be written as a law.");
                string c0 = new[] { name + "0", name + "_0", name + "_base" }.Concat(Enumerable.Range(1, 1000).Select(k => $"{name}_{k}")).First(used.Add);
                moved[name] = c0;
                int at = block.Parameters.FindIndex(p => p.Name == name);
                var value = block.Parameters[at];
                // An element field with a unit of its own reads a name that states one as it is; the law then states it too.
                bool unit = value.Unit.Length > 0 && model.Components.Any(c => c.Symbol != SymbolKind.Var && c.Parameters.Any(p => p.Unit.Length > 0 && Names(p.Expression, name)));
                block.Parameters.Insert(at, new EditableParameter
                {
                    Name = name, Expression = Law(rule, c0)!, Unit = unit ? value.Unit : "", Dimension = unit ? value.Dimension : UnitDimension.None,
                    ShowOnSchematic = value.ShowOnSchematic,
                });
                value.Name = c0;
            }
            // A value that named one of them stays a value: it is of the base device, as the coefficient is.
            foreach (var p in vars.SelectMany(c => c.Parameters).Where(p => !moved.ContainsKey(p.Name)))
                if (!before.Laws.Any(l => l.Name == p.Name))
                    foreach (var (name, c0) in moved) p.Expression = Regex.Replace(p.Expression, Whole(name), c0);

            Save(path);
            Save(Path.Combine(cell, CellFolder.CcellFileName));
            SchematicPersistence.SaveToFile(path, model, cellName, view.PanX, view.PanY, view.Zoom);
            NetworkCell.Declare(cell, needed, b);

            var after = doc with { };
            var settings = Moved(n, moved);
            after = CmcExtrinsic.With(after, settings);
            var network = SixPinNetwork.Of(dir, after)!;
            // The same network, at the base size and away from it: a unit the rewrite lost would be a factor, in silence.
            var (oldRules, newRules) = (DeviceSizes.Rules(n), DeviceSizes.Rules(settings));
            foreach (var size in new[] { b, new DeviceSize(b.Fingers * 3, b.UnitWidth * 0.7) })
            {
                var was = before.ElementValues(before.AtSize(before.Values(n.Values), oldRules, size));
                var now = network.ElementValues(network.AtSize(network.Values(settings.Values), newRules, size));
                foreach (var (element, x) in was)
                    if (!now.TryGetValue(element, out double y) || Math.Abs(y - x) > 1e-9 * Math.Abs(x))
                        throw new ModelingException(n.Schematic, $"{element} would change at {size}, from {x:G4} to {y:G4}: a value it reads states no unit in its VAR. Give it one, then write the rules as laws.");
            }
            after = CmcStamps.Restamp(cmcPath, after, stale);

            foreach (var (name, rule) in names)
                lines.Add(new ModelLine("law", name, $"{network.LawText(name)} (was {rule}); {moved[name]} holds the value, its range and its error."));
            foreach (var (name, s) in n.Variables)
                if (s.Scaling is PeripheryScaling.PerEffectivePeriphery or PeripheryScaling.PerEffectivePeripheryInverse)
                    lines.Add(new ModelLine("rule", name, $"{name} keeps {s.Scaling}: it reads the core's width offset, which a network does not have."));
            foreach (string other in OtherUsers(cmcPath, path))
                lines.Add(new ModelLine("document", other, $"{other} uses this network too, and the rules it states for {string.Join(", ", moved.Keys)} are no longer read."));
            return new LawRewriteResult(after, lines, files);
        }
        catch
        {
            Restore(files);
            if (made is not null && Directory.Exists(made)) Directory.Delete(made, recursive: true);
            throw;
        }
    }

    /// <summary>Reads, rewrites and writes the <c>.cmc</c>: the <c>model laws</c> verb.</summary>
    public static LawRewriteResult RunFile(string cmcPath, bool makeCell = false)
    {
        var r = Run(cmcPath, CmcFile.Read(cmcPath), makeCell);
        CmcFile.Write(cmcPath, r.Document);
        return r;
    }

    /// <summary>
    /// <paramref name="doc"/> with network block <paramref name="network"/> and the files that go with it — an undo or a redo of
    /// <see cref="Run"/>. The two networks are one, so a step that was fresh stays fresh, whatever has run since.
    /// </summary>
    public static CmcDocument Swap(string cmcPath, CmcDocument doc, NetworkSettings network, IReadOnlyList<(string Path, byte[]? Bytes)> files)
    {
        var stale = CmcStamps.StaleSteps(cmcPath, doc);
        Restore(files);
        return CmcStamps.Restamp(cmcPath, CmcExtrinsic.With(doc, network), stale);
    }

    /// <summary>Puts each file back as it was; one that was new is removed.</summary>
    public static void Restore(IReadOnlyList<(string Path, byte[]? Before)> files)
    {
        foreach (var (path, bytes) in files)
            if (bytes is null)
            {
                File.Delete(path);
                // The folders made for it go with it, a new cell's empty view folders among them.
                if (Path.GetFileName(path) == CellFolder.CcellFileName && Path.GetDirectoryName(path) is { } cell && Directory.Exists(cell))
                    foreach (string view in Directory.EnumerateDirectories(cell).Where(v => !Directory.EnumerateFileSystemEntries(v).Any()).ToList())
                        Directory.Delete(view);
                for (string? d = Path.GetDirectoryName(path); d is not null && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d))
                    Directory.Delete(d);
            }
            else if (Directory.CreateDirectory(Path.GetDirectoryName(path)!).Exists) AtomicFile.WriteAllBytes(path, bytes);
    }

    /// <summary>The variables whose rule has a law, in the order drawn. A tie holds at every size, so one that would join a law's
    /// coefficient to a value with another rule is refused.</summary>
    private static List<(string Name, string Rule)> Convertible(SixPinNetwork network, NetworkSettings n)
    {
        string? RuleOf(string name) => n.Variables.GetValueOrDefault(name)?.Scaling is { } r && Law(r, "") is not null ? r : null;
        var list = network.Variables.Where(v => !network.Sizing.IsCoefficient(v.Name) && RuleOf(v.Name) is not null)
                          .Select(v => (v.Name, RuleOf(v.Name)!)).ToList();
        foreach (var v in network.Variables)
            if (n.Variables.GetValueOrDefault(v.Name)?.Tie is { } t && (RuleOf(v.Name) is null) != (RuleOf(t.To) is null))
            {
                string Says(string name) => $"{name} ({n.Variables.GetValueOrDefault(name)?.Scaling ?? PeripheryScaling.Fixed})";
                throw new ModelingException($"Network.Variables.{v.Name}.Tie",
                    $"{Says(v.Name)} is tied to {Says(t.To)}, and only one of their rules becomes a law, so the tie would not hold from one size to the next. Remove the tie, or give both the same rule.");
            }
        return list;
    }

    /// <summary>The settings with each name in <paramref name="moved"/> replaced by its coefficient everywhere.</summary>
    private static NetworkSettings Moved(NetworkSettings n, IReadOnlyDictionary<string, string> moved)
    {
        string To(string name) => moved.GetValueOrDefault(name, name);
        return n with
        {
            Variables = n.Variables.ToDictionary(kv => To(kv.Key), kv => kv.Value with
            {
                Scaling = moved.ContainsKey(kv.Key) ? PeripheryScaling.Fixed : kv.Value.Scaling,
                Tie = kv.Value.Tie is { } t ? t with { To = To(t.To) } : null,
            }, StringComparer.Ordinal),
            Fit = n.Fit is { } f ? f with { StatedRules = [.. f.StatedRules.Where(r => !moved.ContainsKey(r))] } : null,
            Result = n.Result is { } r0 ? r0 with
            {
                Variables = r0.Variables.ToDictionary(kv => To(kv.Key), kv => kv.Value, StringComparer.Ordinal),
                Report = [.. r0.Report.Select(line => moved.Aggregate(line, (text, m) => Regex.Replace(text, Whole(m.Key), m.Value)))],
            } : null,
        };
    }

    /// <summary>The other <c>.cmc</c> files of the workspace (of this folder, outside one) that name the same schematic.</summary>
    private static IReadOnlyList<string> OtherUsers(string cmcPath, string schematic)
    {
        string dir = Path.GetDirectoryName(cmcPath)!;
        bool workspace = WorkspaceRootFinder.FindAncestorCws(dir) is not null;
        string root = workspace ? Path.GetDirectoryName(WorkspaceRootFinder.FindAncestorCws(dir))! : dir;
        var found = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = workspace, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(root, "*.cmc", options).Order(StringComparer.Ordinal))
        {
            if (string.Equals(Path.GetFullPath(file), cmcPath, StringComparison.Ordinal)) continue;
            try
            {
                if (CmcExtrinsic.Network(CmcFile.Read(file)).Schematic is { } s
                    && Path.GetFullPath(DataImport.ResolveSource(Path.GetDirectoryName(file)!, s)) == Path.GetFullPath(schematic))
                    found.Add(Path.GetRelativePath(dir, file).Replace('\\', '/'));
            }
            catch (Exception ex) when (ex is IOException or CmcFormatException or UnauthorizedAccessException) { }   // not this rewrite's to report
        }
        return found;
    }

    private static string Whole(string name) => $@"(?<![A-Za-z0-9_.]){Regex.Escape(name)}(?![A-Za-z0-9_])";

    private static bool Names(string expression, string name) => Regex.IsMatch(expression, Whole(name));

    private static string NameFor(string stem) => NameValidator.IsValid(stem) ? stem : "Extrinsic network";
}
