using System.Text;
using CircuitRF.Design.Em3d.Wsl;

namespace CircuitRF.Design.Em3d.Install;

/// <summary>One home a removal would delete, measured when the plan was made.</summary>
/// <param name="Missing">brief-em3d-26 — a home inside a Linux subsystem distribution that has VANISHED (the
/// distribution was unregistered, or the home deleted there): only circuitRF's mirrored record is left, and
/// removing it is a clean-up.</param>
public sealed record PlannedRemoval(InstallRecord Record, long Bytes, bool Missing = false)
{
    /// <summary>Where the home is, as a person reads it.</summary>
    public string Where => Record.Distribution is { } d ? $"{Record.Home} in the Linux subsystem distribution '{d}'" : Record.Home;
}

/// <summary>
/// What a removal would do, before it does it (brief-em3d-25 R-em3d25-1b): the homes, their size measured
/// NOW rather than read from the record, and the confirmation a person reads — or the refusal that
/// stops it before anything is asked.
/// </summary>
/// <param name="Leftovers">Each <c>*.removing</c> directory an interrupted removal left, with its size: no
/// longer a solver anyone can run, but still disk the user was told they would get back (R-em3d25-1d).</param>
/// <param name="Refusal">Why nothing can be removed, or null.</param>
public sealed record SolverRemovalPlan(IReadOnlyList<PlannedRemoval> Homes, IReadOnlyList<(string Path, long Bytes)> Leftovers,
                                       string? Refusal, string Confirmation)
{
    public long TotalBytes => Homes.Sum(h => h.Bytes) + Leftovers.Sum(l => l.Bytes);
    public bool CanProceed => Refusal is null && (Homes.Count > 0 || Leftovers.Count > 0);
}

/// <summary>How a removal ended.</summary>
public enum RemovalStatus
{
    /// <summary>Every planned home is gone.</summary>
    Removed,

    /// <summary>Nothing was removed: in use, an install running, or nothing of circuitRF's to remove.</summary>
    Refused,

    /// <summary>Every home was taken out of discovery's sight, but some files could not be deleted; they
    /// are listed, and the next removal finishes them.</summary>
    Incomplete,
}

/// <summary>What a removal did.</summary>
/// <param name="NotRemoved">Each file or directory that could not be deleted, by path.</param>
public sealed record RemovalOutcome(RemovalStatus Status, string Report, IReadOnlyList<string> Removed, IReadOnlyList<string> NotRemoved);

/// <summary>
/// Removes what the install assistant installed (brief-em3d-25, em-3d.md §7.2 "What the assistant
/// installs, it can uninstall"). <b>The one implementation</b> — the Settings rows, <i>Remove all 3D
/// solvers</i>, the Windows Apps-list uninstall and <c>circuitrf solver remove</c> all call it.
///
/// <para><b>By the record, and by nothing else</b> (R-em3d25-1a). A home is removable because its
/// <c>install.json</c> says circuitRF put it there; removal is that directory, because every version's
/// home is self-contained. F0 found a live package inside a dead Spack tree, so "delete what looks
/// unused" is not a rule this class may follow. A program found any other way — Settings, an environment
/// variable, <c>PATH</c>, Spack, conda — has no removal at all, and asking for one is a refusal naming
/// where it was found.</para>
///
/// <para><b>All or nothing</b> (R-em3d25-2). Every home is checked — no install running on its tool, no
/// run holding it (<see cref="SolverInUse"/>) — before any is touched, so <i>Remove all</i> never
/// removes some and leaves others.</para>
///
/// <para><b>Rename, then delete</b> (R-em3d25-1d). A home becomes <c>&lt;home&gt;.removing</c> first,
/// which discovery never reads, so a delete that fails part way (a file held open on Windows) leaves
/// nothing a run would find; the next removal finishes it and the report names what was left.</para>
///
/// <para><b>Never called by an upgrade</b> (R-em3d25-5a). The updater's version swap and the macOS bundle
/// exchange do not reference this type, which <c>SolverUninstallTests</c> holds by a source scan.</para>
/// </summary>
public sealed class SolverUninstaller
{
    public SolverUninstaller(IReadOnlyList<string>? roots = null) => Roots = roots ?? SolverHomes.DefaultRoots;

    /// <summary>Every root the install assistant may have written into.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>The discovery a refusal asks where a tool NOT installed by circuitRF was found. A test
    /// hands in one of its own.</summary>
    public Func<SolverTool, SolverDiscovery> Discovery { get; init; } = SolverDiscovery.For;

    /// <summary>Deletes one file. A seam, so a test can make a delete fail part way on any platform.</summary>
    internal Action<string> DeleteFile { get; init; } = File.Delete;

    /// <summary>brief-em3d-26 — the Linux subsystem a mirrored home is removed through. Null reads Palace's
    /// discovery's (the real <c>wsl.exe</c> on Windows); a test hands in a fake.</summary>
    internal IWsl? Subsystem { get; init; }

    private IWsl? ResolvedSubsystem => Subsystem ?? Discovery(SolverTool.Palace).Subsystem;

    /// <summary>Every circuitRF-installed home of <paramref name="tool"/>, newest first — on this machine, and
    /// (brief-em3d-26) inside a Linux subsystem distribution, read from its Windows-side mirror.</summary>
    public IReadOnlyList<InstallRecord> Installed(SolverTool tool)
        => SolverHomes.Published(tool, Roots).Concat(WslSolverHomes.Mirrors(Roots, tool))
                      .OrderByDescending(r => r.InstalledAt).ToList();

    /// <summary>
    /// One home as a plan lists it. A native home is measured now. A home in the Linux subsystem is listed at
    /// the size its record measured at install and checked for having vanished, WITHOUT starting the
    /// distribution (R-em3d26-3a: Settings sees it without starting the subsystem).
    /// </summary>
    private PlannedRemoval Planned(InstallRecord r)
        => r.Distribution is null
            ? new(r, SolverInstaller.MeasureBytes(r.Home))
            : new(r, r.SizeBytes, WslSolverHomes.Missing(ResolvedSubsystem, r));

    /// <summary>The Windows-side mirror directory of a subsystem home, under whichever root holds it.</summary>
    private string MirrorOf(InstallRecord r)
        => Roots.Select(root => WslSolverHomes.MirrorDirectory(root, r)).FirstOrDefault(Directory.Exists)
           ?? WslSolverHomes.MirrorDirectory(Roots[0], r);

    /// <summary>The directory an install of this home holds its lock in: the tool directory, on this machine's side.</summary>
    private string LockDirectory(InstallRecord r) => Path.GetDirectoryName(r.Distribution is null ? r.Home : MirrorOf(r))!;

    /// <summary>Every circuitRF-installed home of every tool.</summary>
    public IReadOnlyList<InstallRecord> InstalledAll()
        => Enum.GetValues<SolverTool>().SelectMany(Installed).ToList();

    /// <summary>
    /// The circuitRF-installed homes of <paramref name="tool"/> other than <paramref name="current"/>'s
    /// version, measured — what R-em3d25-3 lists after a newer version is installed.
    /// </summary>
    public IReadOnlyList<PlannedRemoval> Superseded(SolverTool tool, string current)
        => Installed(tool).Where(r => r.Version != current).Select(Planned).ToList();

    // ── plans ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The plan to remove one version of <paramref name="tool"/>. <paramref name="version"/> null means
    /// the only one installed; with several installed that is a refusal listing them, because removing a
    /// guessed one of two is not something to do to a day-long build.
    /// </summary>
    public SolverRemovalPlan PlanOne(SolverTool tool, string? version = null)
    {
        string name = Discovery(tool).Name;
        var homes = Installed(tool);
        var leftovers = Leftovers([tool]);
        if (homes.Count == 0)
            return leftovers.Count > 0 && version is null
                ? new([], leftovers, null, Confirm([], leftovers, all: false))
                : Refuse(NotOurs(tool, name));

        InstallRecord? chosen;
        if (version is not null)
        {
            chosen = homes.FirstOrDefault(r => string.Equals(r.Version, version, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
                return Refuse($"circuitRF has not installed {name} {version}. It installed {Versions(homes)}.");
        }
        else if (homes.Count > 1)
            return Refuse($"circuitRF has installed {homes.Count} versions of {name}: {Versions(homes)}. Name the one to remove.");
        else chosen = homes[0];

        var planned = new[] { Planned(chosen) };
        return new(planned, leftovers, null, Confirm(planned, leftovers, all: false));
    }

    /// <summary>The plan for <i>Remove all 3D solvers</i>: every circuitRF-installed home, one confirmation.</summary>
    public SolverRemovalPlan PlanAll()
    {
        var homes = InstalledAll();
        var leftovers = Leftovers(Enum.GetValues<SolverTool>());
        if (homes.Count == 0 && leftovers.Count == 0)
            return Refuse("circuitRF has installed no 3D solvers for this account, so there is nothing to remove. " +
                          "A solver you installed yourself is yours to remove.");
        var planned = homes.Select(Planned).ToList();
        return new(planned, leftovers, null, Confirm(planned, leftovers, all: true));
    }

    private static SolverRemovalPlan Refuse(string why) => new([], [], why, "");

    /// <summary>Every <c>*.removing</c> directory under <paramref name="tools"/>' directories, measured.</summary>
    private List<(string Path, long Bytes)> Leftovers(IEnumerable<SolverTool> tools)
    {
        var found = new List<(string, long)>();
        foreach (var tool in tools)
            foreach (string root in Roots.Distinct(StringComparer.Ordinal))
            {
                string dir = SolverHomes.ToolDirectory(root, tool);
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (string d in Directory.EnumerateDirectories(dir, "*" + SolverHomes.RemovingSuffix))
                        found.Add((d, SolverInstaller.MeasureBytes(d)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        return found;
    }

    /// <summary>The refusal for a tool circuitRF did not install: where it WAS found, if anywhere.</summary>
    private string NotOurs(SolverTool tool, string name)
    {
        SolverInstallation? found = null;
        try { found = Discovery(tool).Find(out _); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return found is null
            ? $"circuitRF has not installed {name} for this account, so there is nothing to remove."
            : $"The {name} a run uses is at {found.Path}, {found.HowFoundText}. circuitRF did not install it, so it " +
              "has no Uninstall and circuitRF will not remove it; remove it the way it was installed.";
    }

    private static string Versions(IEnumerable<InstallRecord> homes) => string.Join(", ", homes.Select(r => r.Version));

    /// <summary>
    /// R-em3d25-1b — the space, measured; that removal is permanent; what getting it back costs, from the
    /// install's own measured time; and that documents are not touched.
    /// </summary>
    private string Confirm(IReadOnlyList<PlannedRemoval> planned, IReadOnlyList<(string Path, long Bytes)> leftovers, bool all)
    {
        var sb = new StringBuilder();
        if (GmshDependents(planned) is { } dependents) { sb.AppendLine(dependents); sb.AppendLine(); }
        if (all && planned.Count > 0) sb.AppendLine("This removes every solver circuitRF installed for this account:");
        foreach (var p in planned)
            sb.AppendLine(p.Missing
                ? $"{(all ? "  • " : "Clean up ")}{Discovery(p.Record.Tool).Name} {p.Record.Version} — MISSING: its home in the Linux subsystem " +
                  $"distribution '{p.Record.Distribution}' is gone, so this removes only circuitRF's record of it"
                : $"{(all ? "  • " : "Remove ")}{Discovery(p.Record.Tool).Name} {p.Record.Version} — {Size(p.Bytes)}" +
                  $"{(p.Record.Distribution is null ? "" : " (as measured when it was installed)")}, at {p.Where}");
        if (leftovers.Count > 0)
        {
            sb.AppendLine((planned.Count > 0 ? "It also finishes" : "This finishes") + " an earlier removal that stopped part way:");
            foreach (var l in leftovers) sb.AppendLine($"  • {l.Path} — {Size(l.Bytes)}");
        }
        long total = planned.Sum(p => p.Bytes) + leftovers.Sum(l => l.Bytes);
        sb.AppendLine(planned.Count + leftovers.Count > 1 ? $"Together they free {Size(total)}." : $"This frees {Size(total)}.");
        if (planned.Count == 0) return sb.ToString().TrimEnd();
        sb.AppendLine();
        sb.AppendLine("Removal is permanent. Getting a solver back is a reinstall:");
        foreach (var p in planned) sb.AppendLine($"  {Discovery(p.Record.Tool).Name}: {ReinstallCost(p.Record)}");
        sb.AppendLine();
        // brief VCK-1 R-vck1-4 — VACASK is a circuit solver, and on macOS circuitRF built it with Homebrew's packages, which
        // other programs may use: they are the user's, and stay as they are.
        bool circuitOnly = planned.All(p => CircuitSolvers.Tools.Contains(p.Record.Tool));
        sb.Append("Your documents are not touched: setups, meshes, results and run directories live in your workspaces, " +
                  "and every one of them stays. Solvers you installed yourself stay too. " +
                  (circuitOnly ? "Afterwards Settings ▸ Solvers offers Install … again." : "Afterwards a 3D run offers Install … again."));
        if (planned.Any(p => p.Record.Tool == SolverTool.Vacask && p.Record.Distribution is null) && OperatingSystem.IsMacOS())
            sb.Append(" Homebrew's packages, which VACASK was built with, are left as they are: other programs may use them.");
        // brief-em3d-26 R-em3d26-3c — the distribution, and what the user installed on circuitRF's advice, stay theirs.
        foreach (string d in planned.Where(p => p.Record.Distribution is not null).Select(p => p.Record.Distribution!).Distinct(StringComparer.OrdinalIgnoreCase))
            sb.Append($" The Linux subsystem distribution '{d}' stays, and so do any packages you installed in it on circuitRF's " +
                      "advice (the build tools): they are yours, and yours to remove.");
        return sb.ToString();
    }

    /// <summary>
    /// When the plan removes the Gmsh a run would use: the solvers still here that stop working with it — Palace, which meshes
    /// with it, and circuitRF's own thermal solver — and those that only lose a sweep's 0 Hz point, which every driven run's
    /// conduction solve meshes with it. EMerge meshes with the copy in its own environment, so it keeps running. Null when no
    /// working feature depends on what is removed: an older Gmsh, or one a run does not find.
    /// </summary>
    private string? GmshDependents(IReadOnlyList<PlannedRemoval> planned)
    {
        if (!planned.Any(p => p.Record.Tool == SolverTool.Gmsh && !p.Missing && p.Record.Distribution is null)) return null;
        bool Removed(SolverInstallation found) => found.Distribution is null && planned.Any(p => p.Record.Distribution is null && Inside(found.Path, p.Record.Home));
        bool Kept(SolverTool tool) => TryFind(tool) is { } found && !Removed(found);
        if (TryFind(SolverTool.Gmsh) is not { } gmsh || !Removed(gmsh)) return null;

        var sb = new StringBuilder("The following solvers will no longer function:");
        if (Kept(SolverTool.Palace)) sb.Append($"{Environment.NewLine}  • {Discovery(SolverTool.Palace).Name}");
        sb.Append($"{Environment.NewLine}  • circuitRF's thermal solver (built in)");
        var dc = new[] { SolverTool.Emerge, SolverTool.OpenEms }.Where(Kept).Select(t => Discovery(t).Name).ToList();
        if (dc.Count > 0)
            sb.Append($"{Environment.NewLine}{string.Join(" and ", dc)} still {(dc.Count > 1 ? "run" : "runs")}, but a sweep that includes " +
                      "0 Hz will no longer get its DC point, which Gmsh meshes.");
        return sb.ToString();
    }

    private SolverInstallation? TryFind(SolverTool tool)
    {
        try { return Discovery(tool).Find(out _); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    private static bool Inside(string path, string home)
    {
        string full = Path.GetFullPath(path), root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The install's own measured time on this computer, or the recipe's measurement when the
    /// record has none.</summary>
    internal static string ReinstallCost(InstallRecord record)
    {
        if (record.ElapsedSeconds >= 1)
            return $"installing it took {Minutes(record.ElapsedSeconds)} on this computer ({record.InstalledAt:yyyy-MM-dd}).";
        if (SolverRecipes.All.FirstOrDefault(r => r.Id == record.Recipe) is { Measured.Minutes: { } m } recipe)
            return $"about {Minutes(m * 60)} ({recipe.Measured.Source}).";
        return "the same install again; its time was not measured.";
    }

    private static string Minutes(double seconds)
        => seconds >= 5400 ? $"about {seconds / 3600:0.#} hours"
         : seconds >= 90   ? $"{seconds / 60:0} minutes"
         : seconds >= 60   ? "a minute"
         : $"{seconds:0} seconds";

    /// <summary>Bytes as a person reads them.</summary>
    public static string Size(long bytes)
        => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.00} GB"
         : bytes >= 1_000_000     ? $"{bytes / 1e6:0.0} MB"
         : $"{Math.Max(bytes, 0) / 1e3:0} kB";

    // ── the removal ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Carries out <paramref name="plan"/>: refuses as a whole when any home's tool has an install
    /// running or any home is in use; otherwise renames each home out of discovery's sight and deletes it,
    /// finishing any removal an earlier attempt left.
    /// </summary>
    public RemovalOutcome Remove(SolverRemovalPlan plan)
    {
        if (plan.Refusal is { } why) return new(RemovalStatus.Refused, why, [], []);
        if (!plan.CanProceed) return new(RemovalStatus.Refused, "Nothing to remove.", [], []);

        // An install holds its tool's lock for its whole length, in this process or another, so taking
        // that lock is what refuses a removal while one runs — and keeps one from starting mid-delete.
        var gates = new List<FileStream>();
        try
        {
            foreach (var tool in plan.Homes.Select(h => h.Record.Tool).Distinct())
            {
                string name = Discovery(tool).Name;
                foreach (string toolDir in plan.Homes.Where(h => h.Record.Tool == tool)
                                                     .Select(h => LockDirectory(h.Record)).Distinct())
                {
                    try
                    {
                        Directory.CreateDirectory(toolDir);
                        gates.Add(new FileStream(Path.Combine(toolDir, SolverHomes.InstallLockFile), FileMode.OpenOrCreate,
                                                 FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
                    }
                    catch (IOException)
                    {
                        return new(RemovalStatus.Refused,
                                   $"Nothing was removed: an install of {name} is running. Wait for it to finish, or cancel it, and try again.", [], []);
                    }
                    catch (UnauthorizedAccessException e)
                    {
                        return new(RemovalStatus.Refused, $"Nothing was removed: {toolDir} cannot be changed ({e.Message}).", [], []);
                    }
                }
            }

            var busy = plan.Homes.Select(h => (h, Holders: SolverInUse.HoldersOf(h.Record.Distribution is null ? h.Record.Home : MirrorOf(h.Record))))
                                 .Where(x => x.Holders.Count > 0).ToList();
            if (busy.Count > 0)
            {
                var sb = new StringBuilder("Nothing was removed: ");
                sb.Append(string.Join("; ", busy.Select(b =>
                    $"{Discovery(b.h.Record.Tool).Name} {b.h.Record.Version} is in use by {string.Join(" and ", b.Holders)}")));
                sb.Append(". Wait for it to finish, or cancel it, and try again.");
                return new(RemovalStatus.Refused, sb.ToString(), [], []);
            }

            // brief-em3d-26 R-em3d26-3d — a home inside a distribution is removed THROUGH it, so a distribution
            // that cannot start refuses the whole removal, naming why, before anything is touched.
            foreach (string d in plan.Homes.Where(h => h.Record.Distribution is not null && !h.Missing)
                                           .Select(h => h.Record.Distribution!).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string? stuck = ResolvedSubsystem is { } wsl ? new WslSession(wsl, d).CannotStart() : "the Linux subsystem is not available here";
                if (stuck is not null)
                    return new(RemovalStatus.Refused,
                               $"Nothing was removed: circuitRF installed Palace inside the Linux subsystem distribution '{d}', and {stuck}. " +
                               "Make it start, then remove again.", [], []);
            }

            var removed = new List<string>();
            var left    = new List<string>();
            foreach (var h in plan.Homes)
            {
                if (h.Record.Distribution is not null)
                {
                    RemoveInSubsystem(h, removed, left);
                    continue;
                }
                string home = h.Record.Home;
                if (!Directory.Exists(home)) { removed.Add(home); continue; }
                string removing = home + SolverHomes.RemovingSuffix;
                try
                {
                    DeleteQuietly(removing, left);   // an earlier attempt's remains, under the same name
                    Directory.Move(home, removing);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Not renamed means still published: the record goes first, which is what unpublishes it.
                    try { DeleteFile(Path.Combine(home, SolverHomes.RecordFile)); }
                    catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
                    {
                        left.Add(home);
                        continue;
                    }
                    removing = home;
                }
                DeleteQuietly(removing, left);
                removed.Add(home);
            }
            foreach (string toolDir in plan.Homes.Where(h => h.Record.Distribution is null).Select(h => Path.GetDirectoryName(h.Record.Home)!)
                                                 .Concat(plan.Leftovers.Select(l => Path.GetDirectoryName(l.Path)!)).Distinct())
                FinishInterrupted(toolDir, left);
            removed.AddRange(plan.Leftovers.Select(l => l.Path).Where(p => !Directory.Exists(p)));

            return new(left.Count == 0 ? RemovalStatus.Removed : RemovalStatus.Incomplete, Report(plan, left), removed, left);
        }
        finally
        {
            foreach (var g in gates) g.Dispose();
        }
    }

    /// <summary>
    /// brief-em3d-26 R-em3d26-3d — a home inside a distribution: renamed out of discovery's sight
    /// (<c>mv</c>, as natively), deleted (<c>rm -rf</c>), then its Windows-side mirror. A vanished home has
    /// only the mirror left to remove. Where the rename fails, the record inside is removed first, which is
    /// what unpublishes it.
    /// </summary>
    private void RemoveInSubsystem(PlannedRemoval h, List<string> removed, List<string> left)
    {
        var r = h.Record;
        if (!h.Missing && ResolvedSubsystem is { } wsl)
        {
            var session = new WslSession(wsl, r.Distribution!);
            string removing = r.Home + SolverHomes.RemovingSuffix;
            session.RemoveTree(removing);   // an earlier attempt's remains, under the same name
            if (!session.Exec(["mv", "-T", "--", r.Home, removing]).Ok)
            {
                if (!session.Exec(["rm", "-f", "--", WslPaths.Combine(r.Home, SolverHomes.RecordFile)]).Ok)
                {
                    left.Add(h.Where);
                    return;
                }
                removing = r.Home;
            }
            if (!session.RemoveTree(removing).Ok)
            {
                left.Add($"{removing} in the Linux subsystem distribution '{r.Distribution}'");
                return;
            }
        }
        DeleteQuietly(MirrorOf(r), left);
        removed.Add(h.Where);
    }

    /// <summary>Deletes every <c>*.removing</c> directory an interrupted removal left in <paramref name="toolDir"/>.</summary>
    private void FinishInterrupted(string toolDir, List<string> left)
    {
        IEnumerable<string> debris;
        try { debris = Directory.Exists(toolDir) ? Directory.EnumerateDirectories(toolDir, "*" + SolverHomes.RemovingSuffix).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (string d in debris) DeleteQuietly(d, left);
    }

    private string Report(SolverRemovalPlan plan, IReadOnlyList<string> left)
    {
        var sb = new StringBuilder();
        var names = plan.Homes.Select(h => $"{Discovery(h.Record.Tool).Name} {h.Record.Version}")
                              .Concat(plan.Leftovers.Count > 0 ? ["what an earlier removal left"] : []).ToList();
        if (left.Count == 0)
        {
            sb.Append($"Removed {string.Join(", ", names)}, freeing {Size(plan.TotalBytes)}. Your documents were not touched. ");
            sb.Append(plan.Homes.Count > 0 && plan.Homes.All(h => CircuitSolvers.Tools.Contains(h.Record.Tool))
                ? "Settings ▸ Solvers now offers Install … again."
                : "A 3D run that needs it now offers Install … again.");
            return sb.ToString();
        }
        sb.AppendLine($"Removed {string.Join(", ", names)} from circuitRF's sight — a run no longer finds " +
                      (names.Count == 1 ? "it" : "them") + " — but these could not be deleted:");
        foreach (string p in left.Take(20)) sb.AppendLine("    " + p);
        if (left.Count > 20) sb.AppendLine($"    … and {left.Count - 20} more.");
        sb.Append("A program still running from there holds them. Close it, then remove again: the next removal finishes the job.");
        return sb.ToString();
    }

    /// <summary>
    /// Deletes <paramref name="dir"/> bottom up, never following a link, making read-only entries writable
    /// on the way, and adding each entry it could not delete to <paramref name="left"/> by path instead of
    /// stopping at the first.
    /// </summary>
    private void DeleteQuietly(string dir, List<string> left)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists && info.LinkTarget is null) return;
        if (info.LinkTarget is not null)
        {
            try { info.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(dir); }
            return;
        }
        bool clean = DeleteChildren(info, left);
        if (!clean) return;
        try { MakeWritable(info); info.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(dir); }
    }

    private bool DeleteChildren(DirectoryInfo dir, List<string> left)
    {
        MakeWritable(dir);
        IEnumerable<FileSystemInfo> entries;
        try { entries = dir.EnumerateFileSystemInfos().ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(dir.FullName); return false; }

        bool clean = true;
        foreach (var e in entries)
        {
            try
            {
                if (e is DirectoryInfo d && d.LinkTarget is null)
                {
                    if (!DeleteChildren(d, left)) { clean = false; continue; }
                    d.Delete();
                }
                else if (e is DirectoryInfo link) link.Delete();   // a link is removed, never followed
                else
                {
                    if (OperatingSystem.IsWindows() && e.Attributes.HasFlag(FileAttributes.ReadOnly))
                        e.Attributes &= ~FileAttributes.ReadOnly;
                    DeleteFile(e.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(e.FullName);
                clean = false;
            }
        }
        return clean;
    }

    private static void MakeWritable(DirectoryInfo d)
    {
        try
        {
            if (OperatingSystem.IsWindows()) { if (d.Attributes.HasFlag(FileAttributes.ReadOnly)) d.Attributes &= ~FileAttributes.ReadOnly; }
            else d.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
