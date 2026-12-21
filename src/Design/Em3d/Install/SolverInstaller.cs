using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Net;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d.Install;

/// <summary>How an install attempt ended.</summary>
public enum InstallStatus
{
    /// <summary>Installed, checked by discovery, and published.</summary>
    Installed,

    /// <summary>A published home for this version was already there; nothing was done.</summary>
    AlreadyInstalled,

    /// <summary>Refused before anything was fetched: a prerequisite is missing, no recipe fits, another
    /// install holds the lock, or the path cannot be built in.</summary>
    Refused,

    /// <summary>A step failed, or the installed program did not pass discovery's checks.</summary>
    Failed,

    /// <summary>Cancelled. Nothing was published.</summary>
    Cancelled,
}

/// <summary>What the prerequisite check found (R-em3d24-2b).</summary>
/// <param name="Missing">Each missing prerequisite, in words.</param>
/// <param name="Commands">The commands the user runs, one per distinct remedy, in recipe order.</param>
/// <param name="Variables">Resolved paths the steps may name (<c>${git}</c>, <c>${python}</c>).</param>
public sealed record PrerequisiteCheck(IReadOnlyList<string> Missing, IReadOnlyList<string> Commands,
                                       IReadOnlyDictionary<string, string> Variables)
{
    public bool Ok => Missing.Count == 0;

    /// <summary>brief-emi-3 — every OPTIONAL prerequisite, by name: met or not, never part of <see cref="Missing"/>.</summary>
    public IReadOnlyDictionary<string, OptionalPrerequisiteCheck> Optional { get; init; } =
        new Dictionary<string, OptionalPrerequisiteCheck>();
}

/// <summary>brief-emi-3 R-emi3-2a — what one optional prerequisite's check found.</summary>
/// <param name="State">The prerequisite's state as a comparable stamp: what was found, what it answered and when it
/// last changed on disk, or <c>unmet</c>. A failed optional build is retried only once this differs (R-emi3-3).</param>
/// <param name="Why">For an unmet one, why, in words.</param>
public sealed record OptionalPrerequisiteCheck(bool Met, string State, string? Why);

/// <summary>brief-emi-3 R-emi3-3 — what <see cref="SolverInstaller.FinishOptional"/> did with one group of optional
/// steps: built them, or tried and failed (<paramref name="Detail"/> is the failing step's own last line).</summary>
public sealed record OptionalStepsOutcome(string When, OptionalStepsStatus Status, TimeSpan Elapsed, string? Detail, string? LogPath);

/// <summary>What an install attempt did, and the report a person reads.</summary>
/// <param name="Report">The whole report: success, refusal, or R-em3d24-3a's failure report.</param>
/// <param name="LogPath">The full log, when anything ran.</param>
/// <param name="FailedStep">The step that failed, by name.</param>
/// <param name="Verbatim">The upstream tool's own lines that the report quotes.</param>
/// <param name="Known">The known failure the lines matched, or null.</param>
public sealed record InstallOutcome(
    InstallStatus Status, string Report, InstallRecord? Record, string? LogPath,
    string? FailedStep = null, IReadOnlyList<string>? Verbatim = null, KnownFailure? Known = null);

/// <summary>
/// The install assistant: consent text, prerequisite check, then a recipe's steps, discovery's checks,
/// publication and the install record (brief-em3d-24, em-3d.md §7.2). <b>The one implementation</b> — the
/// Settings row, the refusal's action and <c>circuitrf solver install</c> all call it, which is the rule
/// <c>Authoring.cs</c> states for every capability with a headless spelling.
///
/// <para><b>circuitRF distributes nothing.</b> Every byte comes from the upstream a recipe names, under
/// that upstream's licence, at the user's request; the recipe is the only place a URL, a version or a
/// package appears.</para>
///
/// <para><b>No step runs a shell</b> (R-em3d24-1c). A step is a program and an argument list, started
/// through <see cref="Em3dProcessLauncher"/> with <see cref="ProcessStartInfo.ArgumentList"/>; the recipe's
/// <c>${…}</c> references are replaced inside single arguments, never spliced into a command line.</para>
///
/// <para><b>Nothing clever when it fails</b> (R-em3d24-3a): no retry, no second recipe, no patch. The
/// report names the step, quotes the tool's own lines, gives the log's path, and adds a known failure's
/// remedy only when circuitRF's own installs have met it.</para>
/// </summary>
public sealed class SolverInstaller
{
    /// <summary>The ParMETIS sentence (em-3d.md §2, §7.1): Palace's default build includes it, and the user
    /// who installs Palace accepts its terms directly — so the consent step says so, once, plainly.</summary>
    public const string ParmetisNote =
        "A default Palace build includes ParMETIS, whose licence allows commercial use for evaluation only. " +
        "By installing Palace you accept those terms.";

    public SolverInstaller(string? root = null) => Root = root ?? SolverHomes.DefaultRoot;

    /// <summary>Where every home goes (<see cref="SolverHomes.DefaultRoot"/> unless a test says otherwise).</summary>
    public string Root { get; }

    /// <summary>The discovery that checks an installed program — the shared instance, which a run also
    /// asks. A test hands in one of its own.</summary>
    public Func<SolverTool, SolverDiscovery> Discovery { get; init; } = SolverDiscovery.For;

    /// <summary>The HTTP client for circuitRF's own downloads; null creates one per install.</summary>
    public HttpClient? Http { get; init; }

    /// <summary>The environment every step inherits before the recipe's own changes — a seam so a test can
    /// plant a <c>SPACK_ROOT</c> without touching the process's environment.</summary>
    public Func<IReadOnlyDictionary<string, string>> InheritedEnvironment { get; init; } = ReadProcessEnvironment;

    /// <summary>The Linux distribution's <c>ID</c> and <c>ID_LIKE</c> words, for choosing a remedy command;
    /// null reads <c>/etc/os-release</c>.</summary>
    public IReadOnlyList<string>? Distribution { get; init; }

    /// <summary>The most bytes one circuitRF download may be. Upstream archives are tens of megabytes.</summary>
    public long MaxDownloadBytes { get; init; } = 4L * 1024 * 1024 * 1024;

    /// <summary>How long a download may receive nothing before it is abandoned.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Outer work units an install of <paramref name="recipe"/> reports — the prerequisites, each
    /// step, then the check. What a caller gives <see cref="RunControl.Total"/>.</summary>
    public static long WorkUnits(SolverRecipe recipe) => recipe.Steps.Count + 2;

    public string HomeFor(SolverRecipe recipe) => Target.Distribution is null
        ? SolverHomes.Home(Root, recipe.Tool, recipe.Version)
        : Target.Combine(Target.Combine(Root, SolverHomes.ToolId(recipe.Tool)), recipe.Version);

    /// <summary>brief-em3d-26 — where the steps act: this machine, or a Linux subsystem distribution.</summary>
    internal InstallTarget Target { get; init; } = InstallTarget.Native;

    /// <summary>brief-em3d-26 — this machine's side of a subsystem install: the lock, the logs and the
    /// mirrored record live under it. Null: <see cref="Root"/>, which natively is both.</summary>
    internal string? LocalRoot { get; init; }

    /// <summary>brief-em3d-26 — called with the record once the home is published (the subsystem install
    /// mirrors it onto this machine's side).</summary>
    internal Action<InstallRecord>? Published { get; init; }

    /// <summary>brief-em3d-26 R-em3d26-3c — what the consent adds about where the build takes place.</summary>
    internal string? ConsentNote { get; init; }

    /// <summary>
    /// The tool id a refusal may offer <i>Install …</i> for, or null (brief-em3d-24 §0): offered when this
    /// machine has a recipe for the tool and installing would change the answer — nothing usable was found,
    /// or what was found is not a validated version. Not offered when Settings or the environment variable
    /// NAMES a program, because a named program outranks an installed one and the install would change
    /// nothing a run sees; nor for a missing capability in a validated build, whose refusal names the build
    /// option instead.
    /// </summary>
    public static string? OfferFor(SolverReadiness readiness)
        => !readiness.Proceeds && WouldHelp(SolverDiscovery.For(readiness.Tool), readiness.Installation)
           && SolverInstallPlan.HasRoute(readiness.Tool)
            ? SolverHomes.ToolId(readiness.Tool)
            : null;

    /// <summary>Whether installing would change what <paramref name="discovery"/> finds: nothing usable was
    /// found or it is unvalidated, and no named route (Settings, the environment variable) outranks the
    /// Installed route.</summary>
    internal static bool WouldHelp(SolverDiscovery discovery, SolverInstallation? found)
    {
        if (found is { Validated: true }) return false;
        if (found?.HowFound is SolverHowFound.Settings or SolverHowFound.Environment or SolverHowFound.Installed) return false;
        return discovery.PreferredCommand?.Invoke()?.Trim() is not { Length: > 0 }
            && discovery.ReadEnvironment(discovery.EnvironmentVariable)?.Trim() is not { Length: > 0 };
    }

    /// <summary>
    /// Whether <i>Update to … </i> is offered: what discovery found is circuitRF's own install, on this machine or in its Linux
    /// subsystem, of a version older on the tested list than <paramref name="recipe"/>, the one that installs beside it. The update is the ordinary
    /// install of that recipe, beside the older home: discovery takes the newest, a failed install leaves the older one working,
    /// and the older one stays until it is removed (R-em3d25-3). Named routes are the user's own choice and are not offered one.
    /// </summary>
    public static bool OffersUpdate(SolverDiscovery discovery, SolverInstallation? found, SolverRecipe? recipe)
    {
        if (found is not { HowFound: SolverHowFound.Installed } || recipe is null) return false;
        // Palace and openEMS print a git hash, so the release it is known as comes first.
        string? version = found.Release ?? found.Version;
        if (recipe.Version == version) return false;
        var tested = discovery.ValidatedVersions.Select(v => v.Release).ToList();
        int newest = tested.IndexOf(recipe.Version);
        return newest >= 0 && tested.IndexOf(version ?? "") < newest;
    }

    // ── R-em3d24-2a: consent ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What the user is agreeing to, before anything is fetched: the program and version, every upstream
    /// URL, where it goes, what it cost when measured and on what machine, the ParMETIS sentence for
    /// Palace, and that it can be cancelled.
    /// </summary>
    public string Consent(SolverRecipe recipe)
    {
        string name = Discovery(recipe.Tool).Name;
        var sb = new StringBuilder();
        sb.AppendLine($"Install {name} {recipe.Version} for {SolverRecipes.Describe(recipe.Platform)} " +
                      $"{SolverRecipes.Describe(recipe.Architecture)} (recipe {recipe.Id}).");
        sb.AppendLine();
        sb.AppendLine("It fetches from these upstream sources, and from nowhere else:");
        foreach (var s in recipe.Sources)
        {
            // brief-em3d-135 — a checksum with a note is one the recipe pins itself (upstream publishes none), and says so.
            string check = s.Sha256 is { } sha
                ? s.ChecksumNote is { } pinned
                    ? $"checked against the SHA-256 {sha[..Math.Min(12, sha.Length)]}… this recipe pins ({pinned})"
                    : $"checked against upstream's SHA-256 {sha[..Math.Min(12, sha.Length)]}…"
                : s.ChecksumNote!;
            sb.AppendLine($"  • {s.Url} — fetched by {s.FetchedBy}; {check}");
        }
        sb.AppendLine();
        sb.AppendLine($"It installs into {HomeFor(recipe)}, and changes nothing outside it.");
        if (ConsentNote is { } where) sb.AppendLine(where);
        sb.AppendLine(DescribeMeasured(recipe.Measured));
        if (Target.Distribution is null)
            foreach (var older in new SolverUninstaller([Root]) { Discovery = Discovery }.Installed(recipe.Tool).Where(r => r.Version != recipe.Version))
                sb.AppendLine($"{name} {older.Version}, already installed, stays where it is. New runs use {recipe.Version}, and Settings ▸ Solvers offers to remove {older.Version}.");
        // From 0.20 ParMETIS is optional, and circuitRF's recipe leaves it out.
        if (recipe.Tool == SolverTool.Palace && recipe.SpackSpec?.Contains("~parmetis", StringComparison.Ordinal) != true) sb.AppendLine(ParmetisNote);
        foreach (string note in recipe.ConsentNotes) sb.AppendLine(note);
        if (recipe.EmulationNote is { } emulated) sb.AppendLine(emulated);
        // brief-emi-3 R-emi3-2 — the optional tail is part of what is agreed to here; nothing asks again later.
        foreach (var (when, steps) in recipe.OptionalGroups)
            sb.AppendLine($"Only with {when.Name}: {string.Join("; ", steps.Select(st => st.Name))}. Without {when.Name} these are " +
                          $"skipped, and circuitRF runs them later without asking again, as soon as it finds {when.Name}.");
        sb.AppendLine("It can be cancelled at any point. Cancelling leaves nothing " +
                      "circuitRF would find, and the next attempt removes what it left.");
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// brief-emi-9 R-emi9-2b — what the user agrees to when circuitRF fetches <paramref name="when"/> itself for one build
    /// (<see cref="FinishOptionalWithBootstrap"/>): what it fetches and from where, where it goes, what it builds with it, that
    /// it is deleted after, and what it measured. Null when <paramref name="when"/> has no bootstrap.
    /// </summary>
    public string? BootstrapConsent(SolverRecipe recipe, RecipePrerequisite when, string home)
    {
        if (when.Bootstrap is not { } boot) return null;
        string into = Expand(boot.Into, new Dictionary<string, string>(StringComparer.Ordinal) { ["home"] = home });
        var sb = new StringBuilder();
        sb.AppendLine($"circuitRF fetches {boot.Name} for one build, into {into}, from these upstream sources and from nowhere else:");
        foreach (var s in boot.Sources)
            sb.AppendLine($"  • {s.Url} — fetched by {s.FetchedBy}; " +
                          (s.Sha256 is { } sha ? $"checked against upstream's SHA-256 {sha[..Math.Min(12, sha.Length)]}…" : s.ChecksumNote!));
        sb.AppendLine();
        sb.AppendLine($"With it, it runs: {string.Join("; ", recipe.Steps.Where(st => st.When == when.Name).Select(st => st.Name))}.");
        sb.AppendLine($"Then it deletes {into}, whatever happened: nothing is left behind but what the build made, and removing " +
                      $"{Discovery(recipe.Tool).Name} removes that too. Your shell, your PATH and any copy of {when.Name} you install " +
                      "yourself are not touched.");
        string download = boot.DownloadMB is { } mb ? $", {mb:0} MB downloaded" : "";
        sb.AppendLine(boot.Measured.Minutes is { } min
            ? $"Measured: about {(min < 1.5 ? $"{min * 60:0} seconds" : $"{min:0} minutes")}{download} ({boot.Measured.Source})."
            : $"Time and download: not yet measured — {boot.Measured.Source}.");
        foreach (string note in boot.Notes) sb.AppendLine(note);
        foreach (string note in recipe.ConsentNotes) sb.AppendLine(note);
        sb.AppendLine("It can be cancelled at any point.");
        return sb.ToString().TrimEnd();
    }

    /// <summary>The minutes measured for <paramref name="recipe"/>, or null.</summary>
    public static double? ExpectedMinutes(SolverRecipe recipe) => recipe.Measured.Minutes;

    /// <summary>How long an install of <paramref name="recipe"/> takes, as a sentence: measured for it, or else the range measured
    /// for the same program elsewhere, installed the same way (built, or unpacked).</summary>
    public static string ExpectedTime(SolverRecipe recipe)
    {
        if (recipe.Measured.Minutes is { } own) return $"Expect {TimeWords(own)}.";
        bool builds = Builds(recipe);
        var others = SolverRecipes.All.Where(r => r.Tool == recipe.Tool && Builds(r) == builds)
                                      .Select(r => r.Measured.Minutes).OfType<double>().ToList();
        if (others.Count == 0) return "How long it takes has not been measured on this kind of computer.";
        double lo = others.Min(), hi = others.Max();
        return Math.Round(lo) == Math.Round(hi) || hi < 1.5
            ? $"Expect {TimeWords(hi)}, as measured on another kind of computer."
            : $"Expect between {Math.Max(1, lo):0} and {hi:0} minutes, as measured on other kinds of computer.";

        static bool Builds(SolverRecipe r) => r.Steps.Any(s => s.Kind == RecipeStepKind.Run);
    }

    /// <summary>brief VCK-1 R-vck1-3 — whether the recipe compiles its program on this computer (it runs a build tool) rather than
    /// unpacking upstream's.</summary>
    public static bool BuildsFromSource(SolverRecipe recipe) => recipe.Steps.Any(s => s.Kind == RecipeStepKind.Run);

    /// <summary>brief VCK-1 R-vck1-3/4 — what the row says of a source build: that it is one, and its measured time and disk.</summary>
    public static string BuildsFromSourceSentence(SolverRecipe recipe)
    {
        var m = recipe.Measured;
        string cost = m.Minutes is { } min && m.DiskGB is { } gb ? $" It takes {TimeWords(min)} and {(gb < 1 ? $"{gb * 1024:0} MB" : $"{gb:0.#} GB")} of disk."
                    : " Its time and disk have not been measured yet.";
        return $"Upstream publishes no build for this computer, so circuitRF builds it from source here.{cost}";
    }

    private static string TimeWords(double min)
        => min >= 90 ? $"about {min / 60:0.#} hours" : min < 1.5 ? "about a minute" : $"about {min:0} minutes";

    private static string DescribeMeasured(RecipeMeasured m)
    {
        if (m.Minutes is null && m.DiskGB is null) return $"Time and disk: not yet measured — {m.Source}.";
        string time = m.Minutes is { } min ? TimeWords(min) : "an unmeasured time";
        string disk = m.DiskGB is { } gb ? (gb < 1 ? $"{gb * 1024:0} MB" : $"{gb:0.#} GB") : "an unmeasured amount of disk";
        return $"Measured: {time} and {disk} ({m.Source}).";
    }

    // ── R-em3d24-2b: prerequisites ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Checks every prerequisite, fetching nothing. A missing one names the ONE command the user runs for
    /// this distribution; circuitRF runs none of them, never runs <c>sudo</c> and never asks for a password.
    /// </summary>
    public PrerequisiteCheck CheckPrerequisites(SolverRecipe recipe)
    {
        var missing   = new List<string>();
        var commands  = new List<string>();
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        var optional  = new Dictionary<string, OptionalPrerequisiteCheck>(StringComparer.Ordinal);
        var env       = Target.Environment(this);

        foreach (var p in recipe.Prerequisites)
        {
            string? found = null;
            string? why   = null;
            string answer = "";
            switch (p.Kind)
            {
                case "file" when p.Path is { } exactPath:
                    string path = ExpandStatic(exactPath, env);
                    if (Target.Exists(path)) found = path;
                    else why = $"{p.Name} ({path}) is not there";
                    break;

                case "file":
                    found = p.Search.Select(d => ExpandStatic(d, env))
                                    .SelectMany(d => Target.Entries(d, p.ProgramName)).FirstOrDefault();
                    if (found is null) why = $"{p.Name} is not installed (looked in {string.Join(", ", p.Search.Select(s => ExpandStatic(s, env)))})";
                    break;

                case "program":
                    found = p.Search.SelectMany(d => ExpandStatic(d, env).Split(Target.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                                    .Select(d => Target.ProgramIn(d, p.ProgramName)).FirstOrDefault(c => c is not null);
                    if (found is null) why = $"{p.Name} is not installed (looked in {string.Join(", ", p.Search.Select(s => ExpandStatic(s, env)))})";
                    else if (p.MinVersion is { } min)
                    {
                        var run = Target.Quick(found, p.Arguments.Count > 0 ? p.Arguments : ["--version"]);
                        var v   = Regex.Match(run.Output, @"\d+(?:\.\d+)+");
                        if (!v.Success || CompareVersions(v.Value, min) < 0)
                        {
                            why   = $"{p.Name} at {found} is {(v.Success ? "version " + v.Value : "of an unknown version")}; {min} or newer is needed";
                            found = null;
                        }
                    }
                    break;

                case "command":
                    // brief-emi-9 — a searched entry may be a PATH-like list (${env:PATH}), as a program's is.
                    string target = p.Path is { } exact ? ExpandStatic(exact, env)
                        : p.Search.SelectMany(d => ExpandStatic(d, env).Split(Target.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                                  .Select(d => Target.ProgramIn(d, p.ProgramName)).FirstOrDefault(c => c is not null) ?? p.ProgramName;
                    var r = Target.FileExists(target) ? Target.Quick(target, p.Arguments) : (ExitCode: -1, Output: "");
                    answer = FirstLine(r.Output);
                    if (r.ExitCode == 0) found = target;
                    else why = Target.FileExists(target)
                        ? $"{p.Name} ({target}) did not pass its check (exit {r.ExitCode}{(FirstLine(r.Output) is { Length: > 0 } l ? ": " + l : "")})"
                        : $"{p.Name} ({target}) is not there";
                    break;
            }

            if (found is not null && p.Variable is { Length: > 0 } name)
            {
                variables[name] = found;
                // brief-emi-9 — its directory too, for a step's PATH: a build tool that finds a program only on PATH.
                if (Path.GetDirectoryName(found) is { Length: > 0 } folder) variables[name + "Dir"] = folder;
            }
            if (p.Optional)
            {
                optional[p.Name] = new OptionalPrerequisiteCheck(found is not null, found is null ? "unmet" : StateOf(found, answer), why);
                continue;
            }
            if (found is not null) continue;
            missing.Add(why!);
            string remedy = RemedyFor(p);
            if (!commands.Contains(remedy, StringComparer.Ordinal)) commands.Add(remedy);
        }
        // brief-emi-9 — a group that also needs other optional prerequisites is met only with them, and its state is all of theirs.
        foreach (var p in recipe.Prerequisites.Where(p => p.Optional && p.Needs.Count > 0))
        {
            var own = optional[p.Name];
            var needed = p.Needs.Select(n => (Name: n, Check: optional[n])).ToList();
            var unmet = needed.FirstOrDefault(n => !n.Check.Met);
            optional[p.Name] = new OptionalPrerequisiteCheck(
                own.Met && unmet.Check is null,
                string.Join("+", needed.Select(n => n.Check.State).Prepend(own.State)),
                own.Why ?? (unmet.Check is { } u ? u.Why ?? $"{unmet.Name} is not installed" : null));
        }
        return new PrerequisiteCheck(missing, commands, variables) { Optional = optional };
    }

    /// <summary>
    /// brief-emi-3 R-emi3-3 — a met prerequisite's state: what was found, the first line it answered (a
    /// <c>command</c>'s, such as the folder <c>xcode-select -p</c> names) and the last write time of whichever of the
    /// two is a path on this machine. Reinstalling or updating the prerequisite moves it; nothing else does.
    /// </summary>
    private string StateOf(string found, string answer)
    {
        string? path = Target.Distribution is null && answer.Length > 0 && Path.IsPathRooted(answer) ? answer : found;
        string written = "";
        if (Target.Distribution is null)
            try
            {
                if (Directory.Exists(path)) written = Directory.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
                else if (File.Exists(path)) written = File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return $"met|{found}|{answer}|{written}";
    }

    /// <summary>The remedy a person reads for <paramref name="p"/>: the one command for this distribution.</summary>
    public string Remedy(RecipePrerequisite p) => RemedyFor(p);

    /// <summary>The refusal a failed prerequisite check becomes.</summary>
    public string DescribePrerequisites(SolverRecipe recipe, PrerequisiteCheck check)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Discovery(recipe.Tool).Name} {recipe.Version} cannot be installed yet, and nothing was downloaded:");
        foreach (string m in check.Missing) sb.AppendLine($"  • {m}.");
        // Inside a WSL distribution the commands are Linux ones: typed at a Windows prompt, `sudo` is not
        // found, and nothing in the bare command says where else it belongs (designer feedback round 10).
        string what  = check.Commands.Count == 1 ? "this" : "these, in order";
        string where = Target.Distribution is { } distribution ? $" inside the Linux distribution '{distribution}'" : "";
        string it    = check.Commands.Count == 1 ? "it" : "them";
        sb.AppendLine($"Run {what}{where}, then install again (circuitRF does not run {it} for you):");
        foreach (string c in check.Commands) sb.AppendLine($"    {c}");
        if (Target.Distribution is { } d)
            sb.AppendLine($"Open '{d}' from the Start menu, or type 'wsl -d {d}' in a terminal first: at a Command Prompt or " +
                          "PowerShell prompt the line fails with 'command not found'. The password sudo asks for is your " +
                          "Linux one, and nothing appears as you type it.");
        return sb.ToString().TrimEnd();
    }

    private string RemedyFor(RecipePrerequisite p)
    {
        foreach (string id in Distribution ?? Target.OsRelease())
            if (p.Remedy.TryGetValue(id, out var r)) return r;
        return p.Remedy.TryGetValue("default", out var d) ? d : p.Remedy.Values.First();
    }

    /// <summary>The <c>ID</c> then <c>ID_LIKE</c> words of an <c>/etc/os-release</c>.</summary>
    internal static IReadOnlyList<string> ParseOsRelease(string text)
    {
        var ids = new List<string>();
        foreach (string line in text.Split('\n'))
        {
            string l = line.Trim();
            if (l.StartsWith("ID=", StringComparison.Ordinal)) ids.Insert(0, l[3..].Trim('"', ' '));
            else if (l.StartsWith("ID_LIKE=", StringComparison.Ordinal))
                ids.AddRange(l[8..].Trim('"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return ids;
    }

    // ── the install ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Installs <paramref name="recipe"/>: refuses on a held lock, an unbuildable path or a missing
    /// prerequisite; removes what an earlier attempt left; runs every step; checks the result with
    /// discovery (version and every capability probe); then publishes and writes the record. Blocking —
    /// run it off the UI thread. Progress and cancellation ride <paramref name="control"/>.
    /// </summary>
    public InstallOutcome Install(SolverRecipe recipe, RunControl? control = null)
    {
        control ??= new RunControl();
        var discovery = Discovery(recipe.Tool);
        string name   = discovery.Name;
        string home   = HomeFor(recipe);
        string localRoot = LocalRoot ?? Root;
        string toolDir = SolverHomes.ToolDirectory(localRoot, recipe.Tool);

        if (!Target.IsRooted(Root) || !Path.IsPathRooted(localRoot))
            return new(InstallStatus.Refused,
                       $"{name} was not installed: circuitRF could not work out an absolute per-user folder to install into " +
                       $"(it got '{Root}'). Set {UserStateDirectory.EnvironmentVariable} to a folder of your own and try again.", null, null);

        FileStream? gate;
        try
        {
            Directory.CreateDirectory(toolDir);
            gate = new FileStream(Path.Combine(toolDir, SolverHomes.InstallLockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                  FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return new(InstallStatus.Refused, $"Another install of {name} is already running. Wait for it to finish, or cancel it.", null, null);
        }
        catch (UnauthorizedAccessException e)
        {
            return new(InstallStatus.Refused, $"{name} cannot be installed into {toolDir}: {e.Message}", null, null);
        }

        using (gate)
        {
            if (Target.ReadRecord(Target.Combine(home, SolverHomes.RecordFile)) is { } existing)
                return new(InstallStatus.AlreadyInstalled,
                           $"{name} {recipe.Version} is already installed by circuitRF at {existing.Home} ({existing.Program}).",
                           existing, null);

            if (recipe.NeedsSpaceFreePath && SolverHomes.HasWhitespace(home))
                return new(InstallStatus.Refused,
                           $"{name} is built from source, and its build refuses a directory whose path contains a space " +
                           $"('configure: error: unsafe srcdir value'). This install would go into {home}. " +
                           KnownFailures.Explain(KnownFailures.All.First(k => k.Id == "autotools-path-has-space")), null, null);

            // brief-em3d-26 — inside a distribution, only a recipe of steps that act THERE can run: circuitRF
            // downloads onto this machine, so a download or extract step has no subsystem form.
            if (Target.Distribution is not null && recipe.Steps.Any(st => st.Kind is RecipeStepKind.Download or RecipeStepKind.Extract))
                return new(InstallStatus.Refused, $"{name}'s recipe {recipe.Id} downloads archives onto this machine, which an install " +
                                                  "inside the Linux subsystem cannot use.", null, null);

            control.BeginStage("Checking what it needs");
            var prereqs = CheckPrerequisites(recipe);
            if (!prereqs.Ok) return new(InstallStatus.Refused, DescribePrerequisites(recipe, prereqs), null, null);

            // R-em3d24-2d — whatever an earlier attempt left goes now: a .partial, or a home with no record.
            string partial = SolverHomes.Partial(home);
            if (Target.Exists(partial) || Target.Exists(home)) control.SetStageDetail("removing what an earlier attempt left");
            Target.DeleteTree(partial);
            Target.DeleteTree(home);

            string build = recipe.Relocatable ? partial : home;
            Target.CreateDirectory(build);
            Directory.CreateDirectory(SolverHomes.LogDirectory(localRoot, recipe.Tool));
            string logPath = Path.Combine(SolverHomes.LogDirectory(localRoot, recipe.Tool),
                                          $"{recipe.Version}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var clock = Stopwatch.StartNew();

            using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            log.WriteLine($"circuitRF solver install — {recipe.Id} — {DateTimeOffset.Now:O}");
            log.WriteLine($"home: {home}{(recipe.Relocatable ? $" (built in {partial})" : " (built in place)")}" +
                          (Target.Distribution is { } distro ? $", inside the Linux subsystem distribution '{distro}'" : ""));

            var run = new Execution(this, recipe, build, prereqs.Variables, log, control);
            var sources = new List<InstallSource>();
            try
            {
                control.Tick();
                foreach (var step in recipe.Steps.Where(st => !st.Optional))
                {
                    control.ThrowIfCancellationRequested();
                    log.WriteLine();
                    log.WriteLine($"── {step.Name} ──");
                    if (run.Do(step, sources) is { } failure)
                        return Fail(recipe, name, step.Name, failure.Verbatim, failure.Summary, logPath);
                    control.Tick();
                }

                // brief-emi-3 R-emi3-2a — the optional tail: skipped when its prerequisite is unmet, and never the
                // reason an install fails. Either way it is on the record, which is what finishes it later.
                var optional = new List<OptionalStepsRecord>();
                foreach (var (when, steps) in recipe.OptionalGroups)
                {
                    var state = prereqs.Optional[when.Name];
                    if (!state.Met)
                    {
                        log.WriteLine();
                        log.WriteLine($"── skipped, {when.Name} is not installed: {string.Join("; ", steps.Select(st => st.Name))} ──");
                        foreach (var _ in steps) control.Tick();
                        optional.Add(new OptionalStepsRecord(when.Name, OptionalStepsStatus.Missing, state.State));
                        continue;
                    }
                    optional.Add(RunOptional(run, when, steps, state, sources, log, control));
                }
                control.ThrowIfCancellationRequested();

                // R-em3d24-2e — not a success until discovery agrees: the version, and every capability probe.
                control.BeginStage("Checking the installed program");
                log.WriteLine();
                log.WriteLine("── Checking the installed program ──");
                string program = run.Expand(recipe.Program);
                if (!Target.TryProbe(discovery, program, out var installed, out string? why))
                    return Fail(recipe, name, "Checking the installed program", [], $"the installed program at {program} did not answer: {why}.", logPath);
                log.WriteLine($"identified: {installed!.DescribeVersion()}");
                // brief-em3d-135 — the version the recipe NAMES, not merely one discovery would run: Gmsh runs any version,
                // and a recipe that built some other one (even a tested one) is broken.
                if (installed.Release != recipe.Version)
                    return Fail(recipe, name, "Checking the installed program", [installed.Banner],
                                installed.Validated
                                    ? $"{name} at '{installed.Where}' reports version {installed.DescribeVersion()}, but recipe {recipe.Id} installs {recipe.Version}."
                                    : discovery.DescribeUnvalidated(installed), logPath);
                foreach (var capability in CapabilitiesToCheck(recipe.Tool))
                {
                    var verdict = discovery.Probe(installed, capability);
                    log.WriteLine($"capability {capability}: {(verdict.Available ? "yes" : "no")} — {verdict.Detail}");
                    if (!verdict.Available)
                    {
                        string refusal = discovery.DescribeMissingCapability(installed, verdict);
                        return Fail(recipe, name, "Checking the installed program", [refusal], refusal, logPath);
                    }
                }
                control.Tick();

                // A downloaded archive has done its job once it is unpacked and its checksum is on the record;
                // keeping it would count its size twice in what the user is told the install costs.
                Target.DeleteTree(Target.Combine(build, "downloads"));

                // Every source the recipe names is on the record, checked or not — a source a step fetched
                // (git, Spack) carries the recipe's own note on how it is pinned.
                foreach (var s in recipe.Sources)
                    if (!sources.Any(x => x.Url == s.Url))
                        sources.Add(new InstallSource(s.Url, s.FetchedBy, s.Sha256, Verified: false, s.ChecksumNote));

                run.EndStep();
                // Publish. The record is written with the FINAL paths; for a relocatable home, the rename is
                // the publication, and for an in-place one the record's own atomic write is.
                var record = new InstallRecord
                {
                    Tool             = recipe.Tool,
                    Version          = recipe.Version,
                    Recipe           = recipe.Id,
                    Home             = home,
                    Program          = run.Expand(recipe.Program, home),
                    SpackInstallTree = recipe.SpackInstallTree is { } tree ? run.Expand(tree, home) : null,
                    Identified       = installed.DescribeVersion(),
                    InstalledAt      = DateTimeOffset.Now,
                    SizeBytes        = Target.MeasureBytes(build),
                    ElapsedSeconds   = Math.Round(clock.Elapsed.TotalSeconds),
                    Sources          = sources,
                    Distribution     = Target.Distribution,
                    Optional         = optional.Count > 0 ? optional : null,
                };
                Target.WriteRecord(record, Target.Combine(build, SolverHomes.RecordFile));
                if (recipe.Relocatable) Publish(partial, home, control);
                Published?.Invoke(record);
                log.WriteLine($"published: {home} ({record.SizeBytes:N0} bytes, {clock.Elapsed:hh\\:mm\\:ss})");

                return new(InstallStatus.Installed, DescribeSuccess(recipe, record, discovery, clock.Elapsed), record, logPath);
            }
            catch (OperationCanceledException)
            {
                run.KillRunning();
                log.WriteLine("cancelled");
                // brief VCK-1 R-vck1-3 — a source build is several GB and never resumed, so it goes now (the log, beside the homes, stays)
                bool discarded = false;
                if (recipe.DiscardOnCancel)
                    try { Target.DeleteTree(build); discarded = true; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.WriteLine($"could not remove {build}: {e.Message}"); }
                return new(InstallStatus.Cancelled,
                           discarded
                               ? $"The install of {name} {recipe.Version} was cancelled. Nothing was published, and what it had built was removed. The log is {logPath}."
                               : $"The install of {name} {recipe.Version} was cancelled. Nothing was published; what it left in " +
                                 $"{build} is removed at the next attempt. The log is {logPath}.", null, logPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return Fail(recipe, name, run.CurrentStep ?? "Publishing the install", [e.Message], e.Message, logPath);
            }
        }
    }

    /// <summary>
    /// The rename that publishes a relocatable home, tried again while Windows refuses it. A virus scanner, or the program the
    /// check just started, holds a file of the new tree for some seconds, and Windows refuses to rename a folder while one is
    /// open: the install was complete and reported as failed, every time, on the machine it was found on.
    /// </summary>
    private void Publish(string partial, string home, RunControl control)
    {
        var waited = Stopwatch.StartNew();
        while (true)
            try { Target.Move(partial, home); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && waited.Elapsed < PublishPatience)
            {
                control.SetStageDetail("waiting for Windows to release the new files");
                if (control.Token.WaitHandle.WaitOne(500)) control.ThrowIfCancellationRequested();
            }
    }

    /// <summary>How long the rename is tried for. Nothing holds a file this way off Windows.</summary>
    private static readonly TimeSpan PublishPatience = OperatingSystem.IsWindows() ? TimeSpan.FromMinutes(2) : TimeSpan.Zero;

    /// <summary>One group of optional steps, run in order; the first failure ends the group and is its record.</summary>
    private static OptionalStepsRecord RunOptional(Execution run, RecipePrerequisite when, IReadOnlyList<RecipeStep> steps,
                                                   OptionalPrerequisiteCheck state, List<InstallSource> sources,
                                                   StreamWriter log, RunControl control)
    {
        var clock = Stopwatch.StartNew();
        foreach (var step in steps)
        {
            control.ThrowIfCancellationRequested();
            log.WriteLine();
            log.WriteLine($"── {step.Name} (optional: needs {when.Name}) ──");
            StepFailure? failure;
            try { failure = run.Do(step, sources); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                failure = new(e.Message, [e.Message]);
            }
            if (failure is not null)
            {
                string last = failure.Verbatim.LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? failure.Summary;
                log.WriteLine($"optional step failed, the install goes on without it: {failure.Summary}");
                return new OptionalStepsRecord(when.Name, OptionalStepsStatus.Failed, state.State, $"{step.Name}: {last}");
            }
            control.Tick();
        }
        return new OptionalStepsRecord(when.Name, OptionalStepsStatus.Built, state.State, null, Math.Round(clock.Elapsed.TotalSeconds, 1));
    }

    /// <summary>
    /// brief-emi-3 R-emi3-3 — finishes what an install left for later: each group of <paramref name="recipe"/>'s
    /// optional steps that <paramref name="record"/> says is missing (or failed against a prerequisite state that has
    /// since changed) and whose prerequisite is met NOW, run in the published home under the install lock, with the
    /// record rewritten after. Never asks: the steps were part of the install the user agreed to. Returns what it ran
    /// (empty when nothing was due, or when another install or removal holds the lock — the next caller finishes it).
    /// A failure is returned, never thrown, and the record keeps the prerequisite's state so it is not retried until
    /// that state changes. Blocking; run it off the UI thread.
    /// </summary>
    public IReadOnlyList<OptionalStepsOutcome> FinishOptional(SolverRecipe recipe, InstallRecord record, RunControl? control = null)
    {
        if (record.Distribution is not null || recipe.Id != record.Recipe || recipe.OptionalGroups.Count == 0) return [];
        // Everything built: nothing to ask the machine. (A record with no entries predates the optional steps, and
        // finishing it is exactly what an older install needs.)
        if (record.Optional is { } known && recipe.OptionalGroups.All(g => known.Any(e => e.When == g.When.Name && e.Status == OptionalStepsStatus.Built)))
            return [];
        if (Due(recipe, record, CheckPrerequisites(recipe)).Count == 0) return [];
        return UnderInstallLock(recipe, record, (current, log, logPath, ctl) => FinishDue(this, recipe, current, log, logPath, ctl), control);
    }

    /// <summary>The groups whose prerequisite is met now and that are not built, less any that failed against this same
    /// state of their prerequisite.</summary>
    private static List<(RecipePrerequisite When, IReadOnlyList<RecipeStep> Steps)> Due(SolverRecipe recipe, InstallRecord record, PrerequisiteCheck prereqs)
        => recipe.OptionalGroups.Where(g =>
        {
            var check = prereqs.Optional[g.When.Name];
            var entry = record.Optional?.FirstOrDefault(e => e.When == g.When.Name);
            return check.Met && entry?.Status != OptionalStepsStatus.Built
                && !(entry is { Status: OptionalStepsStatus.Failed } && entry.PrerequisiteState == check.State);
        }).ToList();

    /// <summary>Runs the due groups with <paramref name="runner"/>'s environment, in <paramref name="current"/>'s home; the
    /// record's entries for what ran, and what each did.</summary>
    private static (List<OptionalStepsRecord> Entries, List<OptionalStepsOutcome> Outcomes, List<InstallSource> Checked)
        FinishDue(SolverInstaller runner, SolverRecipe recipe, InstallRecord current, StreamWriter log, string logPath, RunControl control)
    {
        var prereqs = runner.CheckPrerequisites(recipe);
        var run = new Execution(runner, recipe, current.Home, prereqs.Variables, log, control);
        var entries = (current.Optional ?? []).ToList();
        var outcomes = new List<OptionalStepsOutcome>();
        var checkedSources = new List<InstallSource>();
        try
        {
            foreach (var (when, steps) in Due(recipe, current, prereqs))
            {
                var clock = Stopwatch.StartNew();
                var done = RunOptional(run, when, steps, prereqs.Optional[when.Name], checkedSources, log, control);
                entries.RemoveAll(e => e.When == when.Name);
                entries.Add(done);
                outcomes.Add(new OptionalStepsOutcome(when.Name, done.Status, clock.Elapsed, done.Detail, logPath));
            }
        }
        catch (OperationCanceledException)
        {
            run.KillRunning();
            log.WriteLine("cancelled");
        }
        return (entries, outcomes, checkedSources);
    }

    /// <summary>
    /// The install lock around <paramref name="body"/>, with the record read again under it (another process may have finished
    /// the work while this one waited to look) and rewritten after when anything ran. Empty when the lock is held elsewhere —
    /// the next caller finishes it.
    /// </summary>
    private IReadOnlyList<OptionalStepsOutcome> UnderInstallLock(
        SolverRecipe recipe, InstallRecord record,
        Func<InstallRecord, StreamWriter, string, RunControl,
             (List<OptionalStepsRecord> Entries, List<OptionalStepsOutcome> Outcomes, List<InstallSource> Checked)> body,
        RunControl? control)
    {
        control ??= new RunControl();
        string toolDir = SolverHomes.ToolDirectory(LocalRoot ?? Root, recipe.Tool);
        FileStream? gate;
        try
        {
            Directory.CreateDirectory(toolDir);
            gate = new FileStream(Path.Combine(toolDir, SolverHomes.InstallLockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                  FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }

        using (gate)
        {
            string recordPath = Path.Combine(record.Home, SolverHomes.RecordFile);
            if (InstallRecord.TryRead(recordPath) is not { } current) return [];
            Directory.CreateDirectory(SolverHomes.LogDirectory(LocalRoot ?? Root, recipe.Tool));
            string logPath = Path.Combine(SolverHomes.LogDirectory(LocalRoot ?? Root, recipe.Tool),
                                          $"{recipe.Version}-optional-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            log.WriteLine($"circuitRF solver install — {recipe.Id}, its optional steps — {DateTimeOffset.Now:O}");
            log.WriteLine($"home: {current.Home}");

            var (entries, outcomes, checkedSources) = body(current, log, logPath, control);
            // A source the steps checked (a commit) replaces the record's unchecked entry for the same address.
            if (outcomes.Count > 0)
                (current with
                {
                    Optional = entries,
                    Sources  = [.. current.Sources.Select(x => checkedSources.FirstOrDefault(c => c.Url == x.Url) ?? x)],
                }).Write(recordPath);
            return outcomes;
        }
    }

    /// <summary>
    /// brief-emi-9 R-emi9-2b — the button that supplies a missing prerequisite for one build: under the install lock, fetches
    /// <paramref name="when"/>'s <see cref="RecipeBootstrap"/> into the home (its own steps, its own checked sources), finishes
    /// every group that is then due with the bootstrap's environment, and DELETES the bootstrap, whatever happened. Nothing
    /// outside the home is written: the bootstrap's environment says where everything goes. Empty when there is no such
    /// bootstrap, the record is not this recipe's, or the lock is held elsewhere. Blocking; run it off the UI thread.
    /// </summary>
    public IReadOnlyList<OptionalStepsOutcome> FinishOptionalWithBootstrap(SolverRecipe recipe, InstallRecord record, string when,
                                                                         RunControl? control = null)
    {
        if (record.Distribution is not null || recipe.Id != record.Recipe) return [];
        if (recipe.Prerequisites.FirstOrDefault(p => p.Optional && p.Name == when) is not { Bootstrap: { } boot }) return [];
        return UnderInstallLock(recipe, record, (current, log, logPath, ctl) =>
        {
            var home = new Dictionary<string, string>(StringComparer.Ordinal) { ["home"] = current.Home };
            string into = Expand(boot.Into, home);
            var added = boot.Environment.ToDictionary(kv => kv.Key, kv => Expand(kv.Value, home), StringComparer.Ordinal);
            var inherited = InheritedEnvironment;
            var runner = new SolverInstaller(Root)
            {
                Discovery = Discovery, Http = Http, Distribution = Distribution, MaxDownloadBytes = MaxDownloadBytes,
                StallTimeout = StallTimeout, Target = Target, LocalRoot = LocalRoot,
                InheritedEnvironment = () =>
                {
                    var env = new Dictionary<string, string>(inherited(), StringComparer.Ordinal);
                    foreach (var (k, v) in added) env[k] = v;
                    return env;
                },
            };
            var bootRecipe = new SolverRecipe(recipe.Id, recipe.Tool, recipe.Version, recipe.Platform, recipe.Architecture,
                                              recipe.Relocatable, recipe.LayoutNote, recipe.NeedsSpaceFreePath,
                                              [.. recipe.Sources, .. boot.Sources], recipe.Prerequisites, recipe.Environment,
                                              recipe.ClearEnvironment, boot.Steps, null, recipe.Program, null, boot.Measured, []);
            var clock = Stopwatch.StartNew();
            try
            {
                Target.DeleteTree(into);
                var setup = new Execution(runner, bootRecipe, current.Home, new Dictionary<string, string>(), log, ctl);
                try
                {
                    foreach (var step in boot.Steps)
                    {
                        ctl.ThrowIfCancellationRequested();
                        log.WriteLine();
                        log.WriteLine($"── {step.Name} (fetching {boot.Name} for this build only) ──");
                        if (setup.Do(step, []) is { } failure)
                        {
                            string last = failure.Verbatim.LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? failure.Summary;
                            return ((current.Optional ?? []).ToList(),
                                    [new OptionalStepsOutcome(when, OptionalStepsStatus.Failed, clock.Elapsed, $"{step.Name}: {last}", logPath)], []);
                        }
                        ctl.Tick();
                    }
                }
                catch (OperationCanceledException)
                {
                    setup.KillRunning();
                    log.WriteLine("cancelled");
                    return ((current.Optional ?? []).ToList(), [], []);
                }
                var finished = FinishDue(runner, recipe, current, log, logPath, ctl);
                if (finished.Outcomes.Count == 0 && !ctl.Token.IsCancellationRequested)
                {
                    string why = runner.CheckPrerequisites(recipe).Optional[when].Why ?? "nothing was due";
                    finished.Outcomes.Add(new OptionalStepsOutcome(when, OptionalStepsStatus.Failed, clock.Elapsed,
                                                                   $"{boot.Name} was fetched, but {why}", logPath));
                }
                return finished;
            }
            finally
            {
                // The toolchain and what fetched it go, whatever happened: nothing is left behind but what the steps built.
                try { Target.DeleteTree(into); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                try { Target.DeleteTree(Target.Combine(current.Home, "downloads")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                log.WriteLine($"removed {into}");
            }
        }, control);
    }

    /// <summary>What an install of <paramref name="tool"/> must prove it can do — every capability a run
    /// could ask of it, brief 23's rows included, so a build that could not run a wave port is not called
    /// installed. <b>Except <see cref="SolverCapability.Gpu"/></b> (brief-em3d-136): every recipe builds for the CPU,
    /// so asking it would fail every install, and a Settings row would pay a GPU solve for a user who never asked.</summary>
    public static IReadOnlyList<SolverCapability> CapabilitiesToCheck(SolverTool tool)
        => tool == SolverTool.Palace ? [.. Enum.GetValues<SolverCapability>().Where(c => c != SolverCapability.Gpu)] : [];

    private string DescribeSuccess(SolverRecipe recipe, InstallRecord record, SolverDiscovery discovery, TimeSpan elapsed)
    {
        var sb = new StringBuilder();
        sb.Append($"Installed {discovery.Name} {record.Identified} at {record.Program}, in {Minutes(elapsed)} " +
                  $"({record.SizeBytes / 1e9:0.00} GB). It passed the version check");
        sb.Append(recipe.Tool == SolverTool.Palace ? " and every capability probe." : ".");
        var found = discovery.Find(out _);
        // brief TRN-7 — ngspice is run by a transient analysis, not a 3D one
        string run = recipe.Tool == SolverTool.Ngspice ? "A transient run with Solver=ngspice"
                   : recipe.Tool == SolverTool.Vacask ? "A run with Solver=vacask" : "A 3D run";
        if (found is { HowFound: SolverHowFound.Installed } && found.Distribution == record.Distribution
            && (record.Distribution is null ? PathsEqual(found.Path, record.Program) : found.Path == record.Program))
            sb.Append($" {run} now finds it (installed by circuitRF).");
        else if (found is not null)
            sb.Append($" {run} still uses the {discovery.Name} {found.HowFoundText} ({found.Where}), which comes first; " +
                      "clear that in Settings ▸ Solvers to use this one.");
        // brief-emi-3 R-emi3-4 — EMerge's speed, in the sentence Settings and a run use.
        if (found is { HowFound: SolverHowFound.Installed } && EmergeAccelerator.Sentence(found) is { } speed)
            sb.Append(' ').Append(speed);
        sb.Append(DescribeSuperseded(recipe));
        return sb.ToString();
    }

    /// <summary>
    /// brief-em3d-25 R-em3d25-3 — every older version of this tool circuitRF installed, with its size,
    /// offered for removal and never removed: a user may still want to compare old results against it.
    /// </summary>
    internal string DescribeSuperseded(SolverRecipe recipe)
    {
        if (Target.Distribution is not null) return "";   // a subsystem's homes are listed by SolverUninstaller's mirror
        var older = new SolverUninstaller([Root]) { Discovery = Discovery }.Superseded(recipe.Tool, recipe.Version);
        if (older.Count == 0) return "";
        string name = Discovery(recipe.Tool).Name;
        var sb = new StringBuilder();
        sb.Append($" circuitRF also installed {(older.Count == 1 ? "an older version" : "older versions")} of {name}, kept so earlier results can be compared: ");
        sb.Append(string.Join("; ", older.Select(o => $"{name} {o.Record.Version} ({SolverUninstaller.Size(o.Bytes)}, at {o.Record.Home})")));
        sb.Append(". Settings ▸ Solvers offers to remove " + (older.Count == 1 ? "it" : "each") +
                  $", as does 'circuitrf solver remove {SolverHomes.ToolId(recipe.Tool)} --version <v>'.");
        return sb.ToString();
    }

    private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";

    private static bool PathsEqual(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                         OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // ── R-em3d24-3: the failure report ───────────────────────────────────────────────────────────

    private InstallOutcome Fail(SolverRecipe recipe, string name, string step, IReadOnlyList<string> output, string summary, string logPath)
    {
        var verbatim = QuoteVerbatim(output);
        var known    = KnownFailures.Match(output.Append(summary));
        var sb = new StringBuilder();
        sb.AppendLine($"{name} {recipe.Version} did not install. The step that failed: {step}. {summary}");
        if (verbatim.Count > 0)
        {
            sb.AppendLine("Its own output:");
            foreach (string l in verbatim) sb.AppendLine("    " + l);
        }
        sb.AppendLine($"The full log is {logPath}.");
        sb.Append(KnownFailures.Explain(known));
        return new(InstallStatus.Failed, sb.ToString(), null, logPath, step, verbatim, known);
    }

    /// <summary>R-em3d24-3a: the last lines containing <c>Error</c>, or else the last 20 lines — verbatim.</summary>
    public static IReadOnlyList<string> QuoteVerbatim(IReadOnlyList<string> lines)
    {
        var errors = lines.Where(l => l.Contains("Error", StringComparison.Ordinal)).ToList();
        var pick = errors.Count > 0 ? errors : lines.Where(l => l.Trim().Length > 0).ToList();
        return pick.Skip(Math.Max(0, pick.Count - 20)).ToList();
    }

    // ── one attempt's steps ──────────────────────────────────────────────────────────────────────

    private sealed record StepFailure(string Summary, IReadOnlyList<string> Verbatim);

    /// <summary>The state of one attempt: its variables, its log, the running process.</summary>
    private sealed class Execution(SolverInstaller owner, SolverRecipe recipe, string build,
                                   IReadOnlyDictionary<string, string> prerequisites, StreamWriter log, RunControl control)
    {
        private readonly Dictionary<string, string> _vars = new(prerequisites, StringComparer.Ordinal)
        {
            ["home"]      = build,
            ["recipeId"]  = recipe.Id,
            ["downloads"] = owner.Target.Combine(build, "downloads"),
            ["cores"]     = owner.Target.Cores().ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["jobs"]      = owner.Target.Jobs().ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        private readonly Lock _gate = new();
        private Process? _running;
        private Action? _stop;

        public string? CurrentStep { get; private set; }

        /// <summary>The steps are over: a failure from here on is not the last one's.</summary>
        public void EndStep() => CurrentStep = null;

        public string Expand(string text, string? homeOverride = null)
        {
            if (homeOverride is null) return owner.Expand(text, _vars);
            var vars = new Dictionary<string, string>(_vars, StringComparer.Ordinal)
            {
                ["home"] = homeOverride, ["downloads"] = owner.Target.Combine(homeOverride, "downloads"),
            };
            return owner.Expand(text, vars);
        }

        public void KillRunning()
        {
            lock (_gate)
            {
                // brief-em3d-26 — inside a distribution, the step's own process group first: killing wsl.exe
                // leaves every Linux process it started running.
                try { _stop?.Invoke(); } catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException) { }
                try { _running?.Kill(entireProcessTree: true); } catch { /* already gone */ }
            }
        }

        public StepFailure? Do(RecipeStep step, List<InstallSource> sources)
        {
            CurrentStep = step.Name;
            switch (step.Kind)
            {
                case RecipeStepKind.Download: return Download(step, sources);
                case RecipeStepKind.Extract:  return Extract(step);
                case RecipeStepKind.Symlink:  return Symlink(step);
                case RecipeStepKind.Write:    return WriteFile(step);
                default:                      return RunStep(step, sources);
            }
        }

        private StepFailure? Download(RecipeStep step, List<InstallSource> sources)
        {
            var src  = recipe.Sources.First(s => s.Id == step.Source);
            string dir  = _vars["downloads"];
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, src.File!);
            control.BeginStage(step.Name);
            log.WriteLine($"GET {src.Url} -> {dest}");

            long? length = null;
            long lastShown = -1;
            void Show(long n)
            {
                if (n - lastShown < 256 * 1024 && (length is null || n < length)) return;
                lastShown = n;
                control.SetStageDetail(length is { } l ? $"{n / 1048576.0:0.0} MB of {l / 1048576.0:0.0} MB" : $"{n / 1048576.0:0.0} MB");
            }

            var uri = new Uri(src.Url);
            if (uri.IsFile)
            {
                // A local file (a test's fake upstream). Copied through the same byte counter.
                using var input  = File.OpenRead(uri.LocalPath);
                using var output = File.Create(dest);
                length = input.Length;
                var buffer = new byte[128 * 1024];
                long total = 0;
                int n;
                while ((n = input.Read(buffer)) > 0)
                {
                    control.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    total += n;
                    Show(total);
                }
            }
            else
            {
                string partialFile = dest + SolverHomes.PartialSuffix;
                var http = owner.Http ?? CreateHttpClient();
                try
                {
                    var result = StreamingDownload.TransferAsync(
                        http, src.Url, partialFile, 0, owner.MaxDownloadBytes, owner.StallTimeout,
                        new SyncProgress(Show), keepGoing: null, control.Token, onLength: l => length = l)
                        .GetAwaiter().GetResult();
                    switch (result.End)
                    {
                        case TransferEnd.Completed: break;
                        case TransferEnd.Cancelled: control.Token.ThrowIfCancellationRequested(); break;
                        case TransferEnd.HttpError:
                            return new($"The server answered {result.StatusCode} for {src.Url}.", [$"HTTP {result.StatusCode} {src.Url}"]);
                        case TransferEnd.Stalled:
                            return new($"Nothing arrived from {src.Url} for {owner.StallTimeout.TotalSeconds:0} s.", []);
                        case TransferEnd.OverCap:
                            return new($"{src.Url} sent more than {owner.MaxDownloadBytes / 1048576} MB, which no archive here is.", []);
                        default:
                            return new($"The download from {src.Url} failed: {result.Error}", result.Error is { } e ? [e] : []);
                    }
                    if (length is { } expected && new FileInfo(partialFile).Length != expected)
                        return new($"The download from {src.Url} ended short: {new FileInfo(partialFile).Length:N0} of {expected:N0} bytes.", []);
                    File.Move(partialFile, dest, overwrite: true);
                }
                finally
                {
                    if (owner.Http is null) http.Dispose();
                }
            }

            string actual;
            using (var f = File.OpenRead(dest)) actual = Convert.ToHexStringLower(SHA256.HashData(f));
            log.WriteLine($"sha256 {actual}");
            if (src.Sha256 is { } published)
            {
                if (!string.Equals(published, actual, StringComparison.OrdinalIgnoreCase))
                    return new($"The file from {src.Url} does not match the checksum upstream publishes, so it was not used.",
                               [$"expected sha256 {published.ToLowerInvariant()}", $"received sha256 {actual}"]);
                sources.Add(new InstallSource(src.Url, src.FetchedBy, published, Verified: true, null));
            }
            else
            {
                sources.Add(new InstallSource(src.Url, src.FetchedBy, null, Verified: false,
                                              $"{src.ChecksumNote} (the file received had SHA-256 {actual})"));
            }
            return null;
        }

        private StepFailure? Extract(RecipeStep step)
        {
            var src = recipe.Sources.First(s => s.Id == step.Source);
            string archive = Path.Combine(_vars["downloads"], src.File!);
            string into = Expand(step.Into!);
            Directory.CreateDirectory(into);
            control.BeginStage(step.Name);
            log.WriteLine($"extract {archive} -> {into}");
            if (src.File!.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                ZipFile.ExtractToDirectory(archive, into, overwriteFiles: false);
            else if (src.File.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                SevenZip.Extract(archive, into, control.ThrowIfCancellationRequested);
            else
            {
                using var file = File.OpenRead(archive);
                using var gz   = new GZipStream(file, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gz, into, overwriteFiles: false);
            }
            control.ThrowIfCancellationRequested();
            return null;
        }

        private StepFailure? Symlink(RecipeStep step)
        {
            string link = Expand(step.Link!), target = Expand(step.Target!);
            control.BeginStage(step.Name);
            log.WriteLine($"symlink {link} -> {target}");
            owner.Target.Symlink(link, target);
            return null;
        }

        private StepFailure? WriteFile(RecipeStep step)
        {
            string path = Expand(step.Path!);
            control.BeginStage(step.Name);
            string text = string.Join("\n", step.Lines.Select(l => Expand(l))) + "\n";
            owner.Target.WriteText(path, text);
            log.WriteLine($"wrote {path}:");
            log.Write(text);
            return null;
        }

        private StepFailure? RunStep(RecipeStep step, List<InstallSource> sources)
        {
            var env = owner.StepEnvironment(recipe, _vars);
            if (step.Environment.Count > 0)
            {
                var own = new Dictionary<string, string>(env, env is Dictionary<string, string> d ? d.Comparer : StringComparer.Ordinal);
                foreach (var (k, v) in step.Environment) own[k] = owner.Expand(v, _vars);
                env = own;
            }
            string command = Expand(step.Command!);
            if (!owner.Target.IsRooted(command))
                command = (env.TryGetValue("PATH", out var searchPath) ? searchPath : "").Split(owner.Target.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                              .Select(d => owner.Target.ProgramIn(d, command)).FirstOrDefault(c => c is not null) ?? command;
            var args = step.Arguments.Select(a => Expand(a)).ToList();
            string cwd = step.WorkingDirectory is { } w ? Expand(w) : build;
            owner.Target.CreateDirectory(cwd);

            var psi = owner.Target.StartInfo(command, args, cwd, env, out var stop);

            log.WriteLine("$ " + string.Join(' ', new[] { command }.Concat(args).Select(Quote)));
            var lines    = new List<string>();
            var captured = new StringBuilder();
            var spack    = new SpackProgress(control, step, owner._spackTotal);
            var lastDetail = Stopwatch.StartNew();
            control.BeginStage(step.Name, step.Progress == RecipeProgress.SpackInstall ? owner._spackTotal : 0,
                               step.Progress == RecipeProgress.SpackInstall ? "package(s)" : "");

            void OnLine(string? line, bool stdout)
            {
                if (line is null) return;
                lock (lines)
                {
                    log.WriteLine(line);
                    lines.Add(line);
                    if (lines.Count > 4000) lines.RemoveRange(0, 1000);
                    if (stdout && step.CaptureAs is not null) captured.AppendLine(line);
                }
                if (step.Progress == RecipeProgress.Lines)
                {
                    if (lastDetail.ElapsedMilliseconds < 500) return;
                    lastDetail.Restart();
                    string t = line.Trim();
                    if (t.Length > 0) control.SetStageDetail(t.Length > 100 ? t[..100] + "…" : t);
                }
                else spack.OnLine(line);
            }

            Process? p;
            try { p = Em3dProcessLauncher.Start(psi, Em3dProcessKind.Installer); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return new($"'{command}' could not be started: {e.Message}.", [e.Message]);
            }
            if (p is null) return new($"'{command}' could not be started.", []);

            using (p)
            {
                lock (_gate) { _running = p; _stop = stop; }
                p.OutputDataReceived += (_, e) => OnLine(e.Data, stdout: true);
                p.ErrorDataReceived  += (_, e) => OnLine(e.Data, stdout: false);
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.StandardInput.Close();   // nothing a step runs may stop to ask a question
                while (!p.WaitForExit(250))
                {
                    if (control.Token.IsCancellationRequested)
                    {
                        KillRunning();
                        p.WaitForExit();
                        control.ThrowIfCancellationRequested();
                    }
                }
                p.WaitForExit();
                lock (_gate) { _running = null; _stop = null; }

                List<string> snapshot;
                lock (lines) snapshot = [.. lines];
                if (p.ExitCode != 0)
                    return new($"'{command[(command.LastIndexOfAny(['/', '\\']) + 1)..]}' exited with code {p.ExitCode}.", snapshot);

                if (step.Progress == RecipeProgress.SpackConcretize)
                {
                    owner._spackTotal = spack.ToBuild;
                    log.WriteLine($"concretized: {spack.ToBuild} package(s) to build");
                }

                if (step.CaptureAs is { } name)
                {
                    string value = captured.ToString().Trim();
                    if (value.Contains('\n')) value = value.Split('\n').Last(l => l.Trim().Length > 0).Trim();
                    _vars[name] = value;
                    log.WriteLine($"{name} = {value}");
                    if (step.Expect is { } expected && !string.Equals(Expand(expected), value, StringComparison.Ordinal))
                        return new($"It printed '{value}', and this recipe was validated against '{expected}'.", snapshot);
                    if (step.Expect is not null)
                        foreach (var s in recipe.Sources.Where(s => s.FetchedBy != "circuitRF" && s.Id == name))
                            sources.Add(new InstallSource(s.Url, s.FetchedBy, null, Verified: true, $"{s.ChecksumNote} (checked: {value})"));
                }
            }
            return null;
        }

        private static string Quote(string a) => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? a : $"'{a}'";
    }

    /// <summary>The number of packages the last concretize said it would build (R-em3d24-2c).</summary>
    private long _spackTotal;

    /// <summary>
    /// Spack's own lines as progress. <c>spack concretize</c> marks each node it will build with <c> - </c>
    /// before its hash; <c>spack install</c> prints <c>[+] &lt;hash&gt; &lt;name&gt;@&lt;version&gt; &lt;prefix&gt;</c>
    /// when one finishes (Spack v1.2.2, measured 2026-09-25 — the brief's "[+] &lt;prefix&gt;" is an older
    /// format, so both are read) and <c>[ ] &lt;hash&gt; &lt;name&gt;@&lt;version&gt; &lt;phase&gt;</c> while one builds.
    /// </summary>
    private sealed class SpackProgress(RunControl control, RecipeStep step, long total)
    {
        private static readonly Regex ToBuildLine  = new(@"^\s*-\s+([a-z0-9]{7})\s+\^?\S", RegexOptions.Compiled);
        private static readonly Regex InstalledLine = new(@"^\[\+\]\s+(?:[a-z0-9]{7}\s+)?(\S+)", RegexOptions.Compiled);
        private static readonly Regex BuildingLine  = new(@"^\[ \]\s+[a-z0-9]{7}\s+(\S+?)@\S*\s+(\S+)", RegexOptions.Compiled);
        private readonly HashSet<string> _toBuild = [];
        private readonly HashSet<string> _done = [];
        private readonly List<(string Package, string Phase)> _building = [];

        public long ToBuild => _toBuild.Count;

        // Both output streams call this, each on its own thread.
        public void OnLine(string line) { lock (_done) Read(line); }

        private void Read(string line)
        {
            if (step.Progress == RecipeProgress.SpackConcretize)
            {
                if (ToBuildLine.Match(line) is { Success: true } m) _toBuild.Add(m.Groups[1].Value);
                return;
            }
            if (InstalledLine.Match(line) is { Success: true } done)
            {
                string token = done.Groups[1].Value;
                string pkg = token.Contains('@') ? token[..token.IndexOf('@')]
                           : Regex.Replace(Path.GetFileName(token.TrimEnd('/')), @"-[a-z0-9]{32}$", "");
                _building.RemoveAll(b => b.Package == pkg);
                if (!_done.Add(pkg)) return;
                string label = total > 0 ? $"{step.Name}: package {_done.Count} of {total} — {pkg}" : $"{step.Name}: {pkg} installed";
                control.TickStage(1, label);
                ShowBuilding();
                return;
            }
            if (BuildingLine.Match(line) is { Success: true } b)
            {
                _building.RemoveAll(x => x.Package == b.Groups[1].Value);
                _building.Add((b.Groups[1].Value, b.Groups[2].Value));
                ShowBuilding();
            }
        }

        // Every package being built, not the last one that said something: one library can compile for ten minutes without a
        // line of its own while three others come and go.
        private void ShowBuilding()
            => control.SetStageDetail(_building.Count == 0 ? "" : "building " +
                   string.Join(", ", _building.Take(4).Select(b => $"{b.Package} ({b.Phase})")) +
                   (_building.Count > 4 ? $" and {_building.Count - 4} more" : ""));
    }

    // ── the environment and ${…} ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// The environment one step runs with: inherited, minus every variable the recipe clears (a trailing
    /// <c>*</c> clears a prefix — <c>SPACK_*</c> keeps the user's own Spack out of it), plus the recipe's own.
    /// Public so the gate can scan it (brief-em3d-24 gate 8).
    /// </summary>
    public IReadOnlyDictionary<string, string> StepEnvironment(SolverRecipe recipe, IReadOnlyDictionary<string, string> variables)
    {
        var inherited = Target.Environment(this);
        var env = new Dictionary<string, string>(inherited, OperatingSystem.IsWindows() && Target.Distribution is null
                                                                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string pattern in recipe.ClearEnvironment)
            foreach (string key in env.Keys.ToList())
                if (pattern.EndsWith('*') ? key.StartsWith(pattern[..^1], StringComparison.Ordinal) : key == pattern)
                    env.Remove(key);
        var vars = new Dictionary<string, string>(variables, StringComparer.Ordinal);
        foreach (var (k, v) in recipe.Environment) env[k] = Expand(v, vars, inherited);
        return env;
    }

    /// <summary>
    /// Every step of <paramref name="recipe"/> as it would run with <paramref name="home"/> as its home — the
    /// command, each argument, each file written, each link — with values only a step can produce left as
    /// <c>${name}</c>. Runs nothing. What gate 8 scans for a path outside the home.
    /// </summary>
    public IReadOnlyList<string> ResolvedPlan(SolverRecipe recipe, string home, IReadOnlyDictionary<string, string> prerequisites)
    {
        var vars = new Dictionary<string, string>(prerequisites, StringComparer.Ordinal)
        {
            ["home"] = home, ["recipeId"] = recipe.Id, ["downloads"] = Target.Combine(home, "downloads"), ["cores"] = "1", ["jobs"] = "1",
        };
        foreach (var s in recipe.Steps) if (s.CaptureAs is { } c) vars.TryAdd(c, "${" + c + "}");
        string X(string t) => Expand(t, vars);
        var plan = new List<string>();
        foreach (var s in recipe.Steps)
        {
            switch (s.Kind)
            {
                case RecipeStepKind.Run:
                    plan.Add(string.Join(' ', new[] { X(s.Command!) }.Concat(s.Arguments.Select(X))));
                    if (s.WorkingDirectory is { } w) plan.Add("cwd " + X(w));
                    break;
                case RecipeStepKind.Write:
                    plan.Add("write " + X(s.Path!));
                    plan.AddRange(s.Lines.Select(X));
                    break;
                case RecipeStepKind.Symlink:
                    plan.Add($"symlink {X(s.Link!)} -> {X(s.Target!)}");
                    break;
                case RecipeStepKind.Extract:
                    plan.Add("extract into " + X(s.Into!));
                    break;
            }
        }
        plan.Add("program " + X(recipe.Program));
        if (recipe.SpackInstallTree is { } tree) plan.Add("spack install tree " + X(tree));
        return plan;
    }

    private static readonly Regex Reference = new(@"\$\{(env:)?([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

    private string Expand(string text, IReadOnlyDictionary<string, string> vars)
        => Expand(text, vars, Target.Environment(this));

    /// <summary>Replaces <c>${name}</c> and <c>${env:NAME}</c>. An unknown name is left as written, which
    /// then fails visibly in the step that used it rather than silently becoming an empty argument.</summary>
    private static string Expand(string text, IReadOnlyDictionary<string, string> vars, IReadOnlyDictionary<string, string> env)
        => Reference.Replace(text, m => m.Groups[1].Success
            ? env.TryGetValue(m.Groups[2].Value, out var e) ? e : ""
            : vars.TryGetValue(m.Groups[2].Value, out var v) ? v : m.Value);

    private string ExpandStatic(string text, IReadOnlyDictionary<string, string> env)
        => Expand(text, new Dictionary<string, string>(StringComparer.Ordinal), env);

    private static IReadOnlyDictionary<string, string> ReadProcessEnvironment()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && e.Value is string v) map[k] = v;
        return map;
    }

    // ── small helpers ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>${jobs}</c>: parallel compile jobs for a source build — the physical cores, but no more than one
    /// per 2 GiB of the memory this process can see (a container's limit, not the host's). A C++ compile of
    /// MFEM or Palace takes of order a gigabyte, and a build that is OOM-killed half an hour in is the worst
    /// kind of failure to report. On F0's 16 GB M4 this gives 8, the -j F0 built with.
    /// </summary>
    public static int BuildJobs()
    {
        int cores = Math.Max(1, CircuitRF.Engine.Em3d.PhysicalCores.Count);
        long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        int byMemory = bytes > 0 ? (int)Math.Max(1, bytes / (2L * 1024 * 1024 * 1024)) : cores;
        return Math.Min(cores, byMemory);
    }

    /// <summary>A prerequisite's own question — seconds at most, counted as a probe.</summary>
    internal static (int ExitCode, string Output) RunQuick(string program, IReadOnlyList<string> arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(program)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (string a in arguments) psi.ArgumentList.Add(a);
            using var p = Em3dProcessLauncher.Start(psi, Em3dProcessKind.Probe);
            if (p is null) return (-1, "");
            p.StandardInput.Close();
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* gone */ }
                return (-1, "it did not answer within 30 s");
            }
            p.WaitForExit();
            return (p.ExitCode, o.GetAwaiter().GetResult() + e.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (-1, ex.Message);
        }
    }

    private static int CompareVersions(string a, string b)
    {
        var x = a.Split('.').Select(s => int.TryParse(s, out int n) ? n : 0).ToArray();
        var y = b.Split('.').Select(s => int.TryParse(s, out int n) ? n : 0).ToArray();
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    private static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    internal static long MeasureBytes(string dir)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", options)) total += f.Length;
        return total;
    }

    /// <summary>Removes a directory tree an earlier attempt left, making read-only directories writable
    /// first — a build tree can hold them, and a delete that stops half way would leave the next attempt
    /// building on top of the remains.</summary>
    internal static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget is null) return;
        try { Directory.Delete(dir, recursive: true); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (!OperatingSystem.IsWindows())
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Prepend(new DirectoryInfo(dir)))
                try { d.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute; } catch { }
        Directory.Delete(dir, recursive: true);
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        string version = typeof(SolverInstaller).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0";
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"circuitRF/{version.Split('+')[0]}");
        return http;
    }

    /// <summary>Delivers on the reporting thread; <see cref="Progress{T}"/> would post to the pool and race.</summary>
    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
