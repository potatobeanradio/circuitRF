using System;
using System.Linq;
using Avalonia.Controls;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The circuitRF Settings dialog, one figure per topic.
///
/// <para><b>The real dialog, not a re-creation of it.</b> Each fixture constructs
/// <see cref="SettingsView"/>, lifts its content out (a Window cannot be hosted inside another
/// Window) and selects one topic. Everything a reader sees — the section headings, the control order,
/// the footer with the ? beside Revert — is therefore whatever the shipped XAML says it is, and
/// a control added to a tab appears in the figure the next time the docs are generated.</para>
///
/// <para><b>Populated on purpose.</b> The dialog fills its combo boxes and checkboxes from
/// <c>Loaded</c>, which never fires on a window that is never shown, so every fixture calls
/// <c>PopulateForCapture</c>. The values are first-launch defaults: <c>tools/DocGen</c> redirects the
/// per-user state directory to a throwaway one before anything reads a preference, so the figures
/// show what a new installation shows rather than whatever is set on the generating machine.</para>
/// </summary>
public static class DocSettingsFixtures
{
    /// <summary>The dialog's own declared size, less the synthetic title bar.</summary>
    public const int Width  = 1000;  // the dialog's MinWidth: the topic list plus ~730 px of page, inset on every side
    public const int Height = 506;

    // Each fixture selects its topic by INDEX in SettingsView.Topics, which is the TabItems' order:
    // RevisionControlSettingsTests.EachSettingsFigureSelectsTheTabItClaimsToShow checks every index
    // against the header declared there, so an insertion cannot silently re-point a figure.

    /// <summary>General: launch behaviour, light/dark, message timestamps, units, the 3D view.</summary>
    public static FigureScene General() => Tab(0);

    /// <summary>
    /// Technology: which technologies File ▸ New Workspace offers, and which one it opens on. The figure
    /// shows circuitRF's own four with none installed, because <c>tools/DocGen</c> redirects the per-user
    /// state directory to a throwaway one: what a reader sees is a first-launch installation, not
    /// whatever the generating machine has added.
    /// </summary>
    public static FigureScene Technology() => Tab(1);

    /// <summary>Vendor Libraries: the vendor part libraries this user keeps, and which of them new workspaces reference.
    /// Empty in the figure, for the reason Technology's shows only circuitRF's own: DocGen's per-user state is a
    /// throwaway one.</summary>
    public static FigureScene VendorLibraries() => Tab(2);

    /// <summary>
    /// Solvers (first headed "3D EM"): the Palace, Gmsh and openEMS rows (brief-em3d-6).
    ///
    /// <para>The status lines read "Not checked yet." in the figure: discovery runs when the page is
    /// SHOWN (its <c>Loaded</c>), which a captured page never is — and a figure that ran it would show
    /// whatever the generating machine has installed.</para>
    /// </summary>
    public static FigureScene Em3dSolvers() => Tab(3);

    /// <summary>Remote (brief-em3d-145): one host, added and tested. It is a made-up computer, and nothing is connected to.</summary>
    public static FigureScene Remote()
    {
        var status = HostStatus.Parse(new RemoteHost("you@lab-box", "lab-box"),
            "system Linux x86_64\nuser you\nhome /home/you\nlogical 64\n"
            + string.Concat(Enumerable.Range(0, 32).Select(i => $"cpu processor : {i}\ncpu physical id : 0\ncpu core id : {i}\n"))
            + "file user ~/.config/circuitrf/host.conf\nadmin max_memory_gb = 200\nuser keep_results_days = 14\n"
            + "memory 264000000 236000000 195312500 25000000\nwork /home/you/.circuitrf/runs\nwritable 1\ndisk 1900000000 800000000\n"
            + "linger yes\nqueue 1 /var/lib/circuitrf/queue\nclock 100000\n");
        SolverReadiness Found(SolverTool tool, string version, string? release) => new(tool, SolverDiscovery.For(tool).Name,
            new(tool, "/opt/" + tool, version, null, "", SolverHowFound.Path, "", release), [], [], null);
        RemoteSettingsView.SampleForCapture = (status,
            [Found(SolverTool.Palace, "0dc74cd", "0.18.1"), Found(SolverTool.Emerge, "3.0.10", "3.0.10"),
             new(SolverTool.OpenEms, SolverDiscovery.For(SolverTool.OpenEms).Name, null, [], [], "Not found."), Found(SolverTool.Gmsh, "4.15.0", "4.15.0")], new HostApp("/usr/bin/circuitrf", HostApp.Here));
        try { return Tab(4); }
        finally { RemoteSettingsView.SampleForCapture = null; }
    }

    /// <summary>Copy / Image Export: copied pictures, Copy Window, and 3D views as vector.</summary>
    public static FigureScene CopyExport() => Tab(5);

    /// <summary>Layout: Update Layout from Schematic, the default ruler mode, Gerber import, and the checks before an artwork export.</summary>
    public static FigureScene Layout() => Tab(6);

    /// <summary>Security &amp; Permissions: what circuitRF may RUN, and what it may FETCH.
    ///
    /// <para>The Generated Artwork list shows two sample kits, one allowed and one refused, rather than
    /// the throwaway state directory's empty list — the page's prose is about changing one kit's answer,
    /// and an empty list illustrates none of it. The paths are made up and belong to nobody.</para></summary>
    public static FigureScene Security()
    {
        PCellTrustSettingsView.RowsForCapture =
        [
            ("/opt/envs/rf/lib/python3.12/site-packages/synthkit", true, "/opt/envs/rf/bin/python3"),
            ("/home/you/kits/mmic-pcells", false, null),
        ];
        try { return Tab(7); }
        finally { PCellTrustSettingsView.RowsForCapture = null; }
    }

    /// <summary>
    /// Revision Control: which git, who changes are attributed to, what is kept and for how long.
    ///
    /// <para>Captured with the page forced available. Without a usable git its rows are greyed (§4.3),
    /// and a figure that depended on whether the generating machine had git installed would not be
    /// reproducible.</para>
    /// </summary>
    public static FigureScene RevisionControl() => Tab(8);

    /// <summary>Plugins (brief-plg-6): the paste-a-link box, the install buttons, and the Installed and Available lists — empty,
    /// as a new installation shows them, because <c>tools/DocGen</c> redirects the per-user state directory to a throwaway
    /// one.</summary>
    public static FigureScene Plugins() => Tab(9);

    /// <summary>Color Theme: the role list, the RGBA editor and the light/dark variant toggle.</summary>
    public static FigureScene ColorTheme() => Tab(10);

    /// <summary>Wirebond Defaults: the per-user creation defaults, and the built-in wire-clearance rule.</summary>
    public static FigureScene Wirebonds() => Tab(11);

    // ── Shared ────────────────────────────────────────────────────────────────

    private static FigureScene Tab(int index)
    {
        // The Revision Control tab is on every machine, but WITHOUT a git its rows are greyed and a
        // notice replaces them (owner, 2026-09-07) — so a figure taken here would show one of two
        // pictures depending on the generating machine's toolchain, which is not a reproducible
        // figure. This is the docs seam and nothing a user runs.
        RevisionControlSettingsView.ShowAsAvailableForCapture = true;
        // The Solvers tab's status lines are this machine's solver discovery: its home directory is written as ~ so no
        // author's path reaches a committed figure.
        Em3dSolverSettingsView.AnonymizeHomeForCapture = true;

        var dialog = new SettingsView(null);
        dialog.PopulateForCapture();

        if (index >= SettingsView.Topics.Length)
            throw new InvalidOperationException(
                $"SettingsView has {SettingsView.Topics.Length} topics; this figure asks for topic {index}. A topic "
              + "was removed or reordered, and the docs page's figures no longer match its prose.");

        // Selected before the content is lifted out, so the list row and the page agree.
        dialog.SelectTopic(index);

        var body = (Control)dialog.Content!;
        dialog.Content = null;
        return new FigureScene(body);
    }
}
