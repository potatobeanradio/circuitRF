---
title: Settings
slug: reference/settings.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Settings
lede: Every topic of the circuitRF Settings dialog, control by control — what each one changes, when it takes effect, and which of them are shared with harmonicaRF and wBond.
keywords: preferences, options, configuration, search settings, copy, export, gerber import, theme, dark mode, colours, colors, technology, ctech, stackup, default technology, vendor library, part library
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#opening">Opening it, and when a change takes effect</a></li>
<li><a href="#general">General</a></li>
<li><a href="#technology">Technology</a></li>
<li><a href="#vendor-libraries">Vendor Libraries</a></li>
<li><a href="#em3d">Solvers</a></li>
<li><a href="#remote">Remote</a></li>
<li><a href="#copy-export">Copy / Image Export</a></li>
<li><a href="#layout">Layout</a></li>
<li><a href="#security">Security &amp; Permissions</a></li>
<li><a href="#revision-control">Revision Control</a></li>
<li><a href="#plugins">Plugins</a></li>
<li><a href="#color-theme">Color Theme</a></li>
<li><a href="#wirebonds">Wirebond Defaults</a></li>
<li><a href="#footer">The footer: Help, Revert, Cancel, Close</a></li>
<li><a href="#where">Where the settings are stored</a></li>
</ol>
</nav>

Settings are **per user, not per workspace**, with one deliberate exception noted below. A workspace
someone sends you cannot change how your copy of circuitRF behaves — that is the reason several of these
controls exist here rather than in the document that uses them.

<div class="callout note">
<span class="label">The one setting that does travel</span>
<p><b>Keep a history of this workspace</b>, on the Revision Control page, is stored <i>with the
workspace</i> and not with your preferences. It has to be: an application-wide switch would be right for
the first workspace you open and silently wrong for the second. So that one row travels with a copy of
the workspace, and it is the only thing on this dialog that does. Everything else here is yours.</p>
</div>

## Opening it, and when a change takes effect {#opening}

**File ▸ Settings…**, or `Ctrl` `,`. On macOS it is in the application menu instead — **circuitRF ▸
Settings…**, `⌘` `,` — where that platform's users look for it.

The dialog is **not modal**. It stays open while you carry on working, so you can change a setting and
watch what it does without closing anything.

The topics are listed down the left side; click one to show its page. Settings opens on the topic you last looked
at, until circuitRF quits; after that it opens on General. To find a setting without
knowing its topic, type in the **Search settings** box above the list. Every setting whose name, choices or
tooltip holds all the words you type is highlighted on its page, each topic with a match shows how many
it has, and the topics with none are dimmed. If the page showing has no match, the first topic that has
one is shown. **Esc** clears the search; **↓** moves from the box into the list.

<div class="callout note">
<span class="label">Every page but Color Theme writes immediately</span>
<p>A combo box, a checkbox or a number on every other page is saved the moment you change it. There is no "apply" step, and
<b>Cancel does not undo it</b> — Cancel and Revert act on the colour editor only, which is the one page
that edits a live document-like thing you might want to abandon.</p>
</div>

Most settings apply to the next thing you do: a launch setting takes effect at the next launch, a
wirebond default applies to the next wire you draw. Three are live: the **theme**, which recolours
every open window as you click it, the **message timestamp format**, which re-renders the Messages
panel as you change it, and every **colour role**, which repaints the application as you drag the
slider.

## General {#general}

{{ui: settings-general}}

### On Launch

| Control | What it does |
|---|---|
| **Action** | What circuitRF does with no file to open: show the Welcome screen, show nothing at all (**Do Nothing** leaves the document area empty), or go straight to a new Schematic, Workspace, Data Display, Symbol or Layout, open a workspace, start harmonicaRF or a Smith Chart, open the **Line Calculator** or the **Model Composer** in its own window, open a plugin, or open a new **3D Design** to draw in at once. The list ends with every installed plugin that has a panel or a window; if the one you chose is uninstalled later, circuitRF opens on Welcome and says so. A new 3D Design is not a file until you save it — its first save asks where, and **Simulate** asks for that save before it runs; until then it uses the open workspace's technology, or the default one when no workspace is open. The default is **Welcome**. |
| **Window Layout** | The dock arrangement the shell opens with — *Project Tree Focus* and *Library Focus* tab the two panels together on the left and differ only in which tab is on top; *Project Tree &amp; Library* (the default) puts the Project Tree on the left and the Library in its own column to the right of the documents. |
| **Show Dockers** | Whether the tool panels are open at launch and when a new workspace is created. Turn it off and they start collapsed, exactly as **View ▸ Hide Dockers** collapses them. |

<div class="callout note">
<span class="label">Window Layout is also what Reset Layout resets to</span>
<p><b>View ▸ Reset Layout</b> deliberately offers no choices of its own — it restores whatever this
setting names, so there is one place a layout is chosen and not two that can disagree. The panels
themselves are described in {{anchor: workspace.html#panels|the workspace chapter}}.</p>
</div>

### Appearance

**Theme** is three buttons, one of them always in force: **System** follows your operating system's light/dark
setting, **Light** and **Dark** pin circuitRF to one of them regardless. The change is immediate and
applies to every open window and everything drawn in them.

This is the light/dark *variant*. Which colour each thing is drawn in is the
{{anchor: settings#color-theme|Color Theme}} page, and every colour theme carries both variants — the two
settings compose rather than competing.

**Message times** — how the Messages panel stamps each line: *Time*, *Date + Time*, or *Hidden*. This one
is live; the panel re-renders as you change it.

**Background cards** starts every plot you add to a Data Display on a card: a panel a shade off the background with
a hairline border and rounded corners. The plot's marker boxes and marker table follow it. It is on by default. Each
plot keeps its own **Card Background** setting (its right-click menu, or **Card** in the Plot inspector's Labels
section), which is what a saved display remembers, so a display opens the same on any machine and turning this off
changes no plot already on one.

### Units

**Length** and **Frequency**, *Automatic* by default, are the units circuitRF uses for anything new. A preferred
length unit is written into the technology a new workspace copies, so its layouts and newly placed lines (MLIN,
CPWG, SLIN…) read in it, and a new layout opens in it. A preferred frequency unit is what new analyses, new Data
Display plots and their markers, the Match Designer's band edges, a placed part's frequency rows and the sweep
fields of **Create Schematic from Artwork** show. Either one changes only how a value is shown: no stored number
and no result changes, an existing workspace, layout or schematic keeps the units it already has, and any of them
can still choose its own. *Automatic* takes the technology's unit for length and, for frequency, the unit that
suits each value.

### 3D View {#view-3d}

**Open in Realistic View** opens every 3D design with the realistic view already on, as if you had
pressed its toolbar button. It is off by default, and it takes effect the next time a design opens — one
already open keeps whatever its toolbar button says.

It is a setting rather than something a design remembers because whether the realistic view is quick
enough to leave on depends on **your** graphics card, not on the design. A design someone with a faster
machine sends you opens the way you have chosen here. The look itself — environment, exposure, edges,
grid — *is* saved in each design, so turning the view on shows it the way it was set up.

**Show Edges** draws the edges of every object in a 3D view as a thin, near-black line, so each face stands apart
from its neighbours and a thin layer stays visible against the one under it. It is on by default and takes effect
at once, in views already open too. It applies to the ordinary view only: the realistic view has its own **Edges**
setting in its look. Copy Window's *Filled Lines* and the 3D view's **Copy as Vector** follow it — with it on,
their objects are outlined in the same near-black; with it off, they are fills alone. *Lines* is a drawing of the
edges and keeps them either way.

**Use Hertzon interactivity** steers every 3D view with Hertzon's mouse buttons instead of circuitRF's own. It is
on by default and takes effect at once, in views already open too. With it on:

| Gesture | Does |
|---|---|
| Left drag | Selects everything that lies wholly inside the rectangle, in the selection mode in force (objects, faces, edges or vertices). A group is taken only when all of its shown members are inside. **Ctrl/Cmd** + drag adds to the selection |
| Left click | Selects what is under the cursor; **Ctrl/Cmd**-click adds it or takes it out, as **Shift**-click does |
| Middle drag | Orbits; with **Ctrl**, pans; with **Shift**, zooms |
| Shift + left drag | Pans |
| Alt + left drag | Orbits; with **Shift** too, zooms |
| Right drag | Zooms (up is in); a right click without a drag still opens the menu |
| Scroll, pinch | Zoom, as always |

Turned off, a left drag orbits and the right, middle, Alt and Shift drags pan. While a drawing tool or Measure waits for a click, a plain left click is still that click, and **Ctrl/Cmd** + left
drag still orbits. The keys are the same in both schemes; Hertzon's own **Ctrl/Cmd+E** (fit the selection, or everything shown when nothing is selected) works
in either. Hertzon's **Ctrl+D** (fit all) is not taken: **Ctrl/Cmd+D** is Duplicate here, and **Home** or
**Ctrl/Cmd+0** fit.

**Software 3D without GPU interop** (Linux only) decides what a 3D view does where the window cannot show
the graphics card's frames directly — a remote desktop, a virtual machine, a session without GPU acceleration.
On, the default, the view copies each frame back and draws it in software: slower, but it draws, and a line in
**Messages** says so. Off, the view says it cannot draw there and names this setting. It takes effect the next
time a 3D view opens, or when you press the view's **Reconnect**. On Windows and macOS the 3D view has no software path, so the setting is not
shown there.

## Technology {#technology}

{{ui: settings-technology}}

Which technologies **File ▸ New Workspace** offers, and which one it opens on. A technology is a
`.ctech` file — the drawing layers, the stackup, the design rules and the drafting defaults of one
board or one process — and it is what a layout is drawn against. The four circuitRF ships are listed
here, and you can add your own.

| Control | What it does |
|---|---|
| **Add…** | Copies a `.ctech` into circuitRF's own technologies folder, so it is offered for every new workspace from then on. Pick several at once and each is reported on its own terms. |
| **Remove** | Stops offering a technology you added, and deletes circuitRF's copy of it. It asks first. Only your own can be removed; the four circuitRF ships cannot. |
| **Set as Default** | Makes the selected technology the one the New Workspace picker opens pre-selected on. |
| **Open Folder** | Opens the folder your technologies live in. A `.ctech` copied there by hand is offered exactly as one added here. |

Right-click a technology in the list for **Set as Default**, **Create New Workspace…**, **Reveal in Finder** (Explorer
on Windows, File Manager on Linux) and **Remove**, which names the technology. **Create New Workspace…** closes Settings
and opens a new window, already asking for the new workspace with that technology chosen. **Reveal in Finder** shows a
technology you added in its folder, or opens a process kit's folder; the technologies circuitRF ships are built in and
have no folder.

Selecting a technology shows what it is made of — how many drawing layers it declares, how many
conductors, dielectrics and vias are in its stackup, what those add up to, how many design rules it
carries and which units its editors open in. It is enough to tell two boards apart without opening
either.

<div class="callout note">
<span class="label">Removing a technology cannot break a design</span>
<p>Creating a workspace <b>copies</b> the technology into that workspace's own <code>tech/</code>
folder, and everything in the workspace reads that copy from then on. So this list is about what is
<i>offered</i>, never about what an existing design depends on — removing one here leaves every
workspace made with it exactly as it was, and is also why a workspace opens correctly on a machine
that has never seen the file.</p>
</div>

<div class="callout note">
<span class="label">The file name is the id</span>
<p>A technology's <b>name</b> is what this list displays and comes from inside the file; its
<b>id</b> is the file's name without the extension, and that is what a workspace records, what
<code>--tech</code> takes on the command line, and what the default setting stores. Two technologies
cannot share one — adding a file whose name is already in use is refused, naming the collision,
rather than one of them quietly shadowing the other. Rename the file you are adding, or remove the
one that is there.</p>
</div>

<div class="callout note">
<span class="label">The default is a pre-selection, not a rule</span>
<p>Every new workspace can still choose a different technology, or <b>None</b> — a workspace with no
technology is a supported state, and layouts in it draw on a fallback palette. The default is also
what <code>circuitrf new workspace</code> uses when it is given no <code>--tech</code>, so the
command line creates what the dialog would; see {{anchor: cli.html|the command-line chapter}}. If
you remove the technology you had set as the default, new workspaces go back to circuitRF's own
until you choose another.</p>
</div>

To author or edit a technology rather than install one, see
{{anchor: stackup.html|the stackup chapter}} — the technology editor is where its layers, its stackup
and its design rules are written, and **File ▸ Save As** from it produces exactly the `.ctech` this
page installs.

## Vendor Libraries {#vendor-libraries}

{{ui: settings-vendor-libraries}}

The vendor part libraries you keep, and which of them to include as a reference in each new workspace. A library you
add to a workspace is listed here too. This list is yours, on this machine, and nothing in it is stored
with a workspace. What one workspace references is in **File ▸ Manage Libraries**, and that is saved with the
workspace.

| Control | What it does |
|---|---|
| **Include as reference in new workspace** | Ticked, every workspace you create from then on includes this library as a reference, and its parts are in its palette. A workspace that already exists is not changed. A library starts unticked. |
| **Add…** | Keeps a folder of vendor part models in the list, under the folder's name. A process kit is not added here: add it on the [Technology](#technology) page, which offers its technology too. |
| **Remove** | Asks, then takes the library off the list, so no new workspace includes it. Workspaces that already include it keep it, and the folder is not touched. |
| **Validate** | Re-reads the library and reports the parts it offers and the files it could not read, with a green, amber or red mark. |
| **Reveal in Finder** | Shows the library's folder (Explorer on Windows, File Manager on Linux). |

Right-click a library in the list for the same actions. A library marked **New workspaces** in the list is ticked.

## Solvers {#em3d}

{{ui: settings-3d-em}}

A 3D EM setup runs one of three separately installed solvers — **EMerge** (FEM), **Palace** (FEM) or
**openEMS** (FDTD) — and Palace's problems are meshed by **Gmsh**. circuitRF includes none of these
programs. The page starts with the solvers a new setup starts with, then the **Memory limit**, which holds every solver and
mesher alike, and the **Scratch folder**, then gives each
program a panel of its own, and each says what circuitRF found: the version, whether
it is one circuitRF has tested, where the program is, and how it was found.
Beside each program's name, a green check and **Installed** means a run would find it; a grey **Not Installed**
means it would not. The MPI launcher is part of Palace, so it sits inside Palace's panel.

**Circuit** comes last, below the 3D solvers, with two programs: **ngspice**, for DC, S-parameter, AC and
transient analyses (`Solver=ngspice`), and **VACASK**, below. The ngspice row works like the others. Blank searches `CIRCUITRF_NGSPICE`, then a copy circuitRF installed, then
`PATH`, then the usual folders (Homebrew's on macOS, `/usr/bin` on Linux, `C:\Spice64\bin` on Windows), then conda environments.
The version is what `ngspice -v` prints. On Windows the program is ngspice's console build, `ngspice_con.exe`.
**Install ngspice …** fetches upstream's own build: on Windows the official archive (on Windows arm64 that is the x64
build, which Windows runs under emulation, and the row says so), and on macOS and Linux x64 the conda-forge package, put
into a folder of circuitRF's own. conda-forge builds no ngspice for macOS or Linux on arm64, so there the row says how to
get one; an ngspice from the system's package manager is found with nothing to set. An analysis card's ngspice
choice is enabled only while this row finds one, and follows it as soon as an install finishes, a path is set here, or
an uninstall completes.

**VACASK** is a second engine for DC, AC, S-parameter, transient, harmonic-balance and oscillator analyses. Blank searches `CIRCUITRF_VACASK`, then a copy
circuitRF installed, then `PATH`, then the usual folders. **Install VACASK …** fetches its package on Windows and Linux x64, and builds it on macOS, where each
Homebrew package it needs is listed with a **Copy** button. [Installing it](vacask.html#install) has each platform.

| Control | Default | What it does |
|---|---|---|
| **Preferred layout solver** | Planar (MoM) | The solver a new EM setup (`.cem`) starts with, from File ▸ New ▸ EM Setup or the layout editor's EM button: **Planar (MoM)**, **EMerge (FEM)**, **Palace (FEM)** or **openEMS (FDTD)**. A solver that is not installed is listed greyed and cannot be chosen. An EM setup's own Solver can still be changed afterwards. Thermal is not offered: a thermal setup lives in a 3D view. |
| **Preferred 3D solver** | EMerge (FEM) | The solver a new analysis setup in a 3D view (`.c3d`) starts with: EMerge, Palace or openEMS, greyed when not installed, or **Thermal (FEM)**, circuitRF's own thermal solver, greyed when Gmsh is not installed. With Thermal chosen, the Setups panel's **+** adds a thermal setup, as **Add Thermal** does. It also decides the solver of the 3D setup that **New 3D View from Layout** makes from a planar EM setup with component ports; it solves S-parameters, so with Thermal chosen, or until a solver is chosen here, that setup takes the first one installed — EMerge, else Palace, else openEMS — and the Messages line says which. |
| **Preferred circuit solver** | circuitRF | The solver a new analysis on a schematic starts with: **circuitRF**, **VACASK** or **ngspice**, greyed when not installed. An analysis type the chosen solver does not run starts on circuitRF: ngspice runs DC, S-parameters, AC and transient, and loadpull, pursuit and envelope run on circuitRF alone. The analysis's own Solver can still be changed, and saved analyses do not change. |
| **Memory limit** | blank (this computer's memory) | The memory a 3D solver or mesher may reach before it is stopped and its run writes nothing, in GB, and the memory a planar run is sized on: a planar run past it is asked about when you press Simulate and starts on **Simulate Anyway**. **Blank is Automatic**, this computer's memory, which the box shows greyed. Only a lower limit can be set; a value at or above this computer's memory is refused and not saved. It belongs to this computer, not to a setup; an EM setup has no memory limit of its own. See [Solver — planar or 3D](em-setup.html#solver-3d) and [the planar budget](mom-engine.html#budget). |
| **Scratch folder** | the system temp folder | Where Gmsh makes a mesh before it is moved into the run's folder, and where a 3D view that has never been saved runs. A mesh can take several GB while it is being made. **Choose…** picks a folder, for example on an external drive when the startup disk is short of space; **Default** goes back to the system temp folder. If the folder you chose is not there when a run starts (its drive is not connected), the run is refused rather than written to the startup disk. A saved design's results are still written to its workspace's `results` folder. The command line's `em` uses the same folder and says which in its output. It belongs to this computer, not to a setup. |
| **Auto Convert Touchstone** (VACASK) | on | Whether a **new** VACASK or ngspice analysis converts its S-parameter blocks to lumped elements. ngspice reads the files itself in DC, S-parameter and AC analyses, so there it applies to a transient only. Saved analyses do not change. Greyed until the [snp2le plugin](snp2le.html) is installed. See [Touchstone](vacask.html#touchstone). |
| **Path** (one per program) | blank | The program to run. **Browse…** opens at the folder of the program the row found. **Blank means search**: the environment variable (`CIRCUITRF_PALACE`, `CIRCUITRF_GMSH`, `CIRCUITRF_OPENEMS`), then a copy circuitRF installed, then `PATH`, then the usual install folders (`~/.local/bin`, `/opt/homebrew/bin`, `/usr/local/bin`, and `~/opt/openEMS/bin` for openEMS), then Spack's install record, which is where a Palace built with Palace's own recipe is found, then conda environments. A path you name here always wins, and if it does not work circuitRF says so rather than using a different one it found somewhere else. EMerge's row searches less, below. |
| **Location** (Palace, Windows only) | Automatic | Where Palace is looked for. **Automatic** uses a native Palace if there is one, then the Linux subsystem (WSL 2), trying each distribution in the order `wsl -l` lists them. **Native** looks on this computer only, and **Linux subsystem: *name*** looks in that one distribution only. **Install Palace …** builds it in the distribution chosen here, or in the default one. See [Palace on Windows](em-setup.html#palace-windows). |
| **Install …** (one per program) | shown when it would help | Installs the program from its own upstream, after showing you what it will fetch and where it will go. Shown when this computer has an install recipe for it and no tested version was found. For an EMerge or a Palace circuitRF installed, it reads **Update to …** when circuitRF has tested a newer one: that installs beside the older version, and new runs use it. See [Letting circuitRF install them](em-setup.html#install-assistant). |
| **Uninstall …** (one per version circuitRF installed) | shown when there is one | Removes that copy, after showing the space it frees. An older version reads **Remove older …**. A Palace installed in the Linux subsystem names its distribution, and one whose distribution was removed reads **Clean up … (missing)**. See [Removing the 3D solvers](em-setup.html#uninstall-solvers). |
| **Remove all solvers …** | shown when there is one | Removes every solver circuitRF installed for you, ngspice and VACASK included, after one confirmation. Nothing is removed if one of them is in use. On macOS and with a Linux `.deb`, removing circuitRF leaves the solvers behind, so use this first to get the space back ([Uninstalling circuitRF](em-setup.html#uninstall-circuitrf)). |
| **…** (one per program) | shown when it is found | Shows where the program is, in Finder, Explorer or your file manager: the whole folder when circuitRF installed it, otherwise the program itself in its folder. |
| **MPI launcher** (in Palace's panel) | blank | The `mpirun` that lets Palace use more than one core. A Palace circuitRF installed brings its own, which its badge reads **Installed with Palace**: **Uninstall Palace …** removes it too, so it has no Uninstall of its own. **Blank means search**: `CIRCUITRF_MPIRUN`, then an `mpirun` beside Palace, then — for a Palace built with Spack — the MPI that build was linked against, then `PATH` and the usual install folders. The row shows which one a run would use. Without one, Palace still runs, on one core. For a Palace in the Linux subsystem, the row shows the `mpirun` found inside that distribution, and the path box is not used. |

**Each row says which kind of program it found.** *Installed by circuitRF* is a copy the install
assistant put there, and it has an **Uninstall …** button. Anything else reads *Found at …*, and
circuitRF never offers to remove it.

**A version circuitRF has not tested still runs.** The row and every run say, in the same words, that it is not
tested and which versions are. The same check runs at the start of every
3D run and in `circuitrf explain`, so all three always agree.

The Palace row also carries its licence note: up to 0.19, a default Palace build includes ParMETIS, which may be
used commercially for evaluation only. The Palace 0.20.0 circuitRF installs is built without it. If you build Palace, you accept those terms.

**The EMerge row names a Python, not a program.** EMerge runs as a Python package, so its path is a
Python interpreter that has EMerge installed, or the folder of the virtual environment it is installed
in. **Blank searches `CIRCUITRF_EMERGE`, then the copy circuitRF installed, and never `PATH`**: a Python
found there is far more likely to be one of your own environments than one meant for circuitRF. The
status line gives the EMerge version and whether circuitRF has tested it, then which sparse solver
EMerge would use — *Fast sparse solver*, or *Baseline sparse solver, one core* — then where it was
found. circuitRF asks EMerge once and keeps the answer until that environment changes. Any EMerge version
you installed yourself runs; one circuitRF has not tested is flagged, as Gmsh's is, and the row and every
run name the versions that are tested.

**Install EMerge …** puts a Python of its own, the newest tested EMerge and every package EMerge needs
into one folder of circuitRF's, each at a pinned version and checked against a recorded checksum; no Python of yours is read
or changed. It takes a few minutes and 1 to 2 GB. On Linux, if system libraries it needs are missing, it says
which before downloading anything and gives you the command that installs them. EMerge and Gmsh are free software under the GNU GPL;
on an x64 computer, EMerge's own dependencies also include a vendor's multi-threaded sparse-solver
library under that vendor's licence. The install says so before anything is downloaded.

**EMerge's fastest sparse solver comes with it**: SPARTA, which EMerge uses on every computer, and on an
arm64 macOS computer also on the GPU. So does CORVID, an iterative solver for a model too large for a
direct solve's memory. Nothing is built on your computer. What each is worth, measured, is in
[EM Solvers ▸ Getting the most speed from EMerge](em-solvers.html#emerge-speed).

**When circuitRF has tested a newer EMerge than the one you installed**, **Update to EMerge …** takes the
place of the Install button. It works as an install does, and shows what it will download first. The new
version goes in beside the one you have, so if it fails nothing changes; when it succeeds, new runs use it,
and **Remove older EMerge …** removes the old one when you no longer want to compare against it. A Python
you named yourself is left alone and is not offered this.

**Uninstall …** on the EMerge row removes the whole folder: its Python, EMerge, and every solver built
into it. The install puts nothing of EMerge's anywhere else.

**On an arm64 macOS computer EMerge also solves on the GPU**, and the status line says *GPU sparse solver
installed*. On Linux and Windows it solves on the CPU. SPARTA and CORVID are free software under the GNU Affero
GPL; EMerge runs them in its own process, and circuitRF distributes nothing.

**Device** (EMerge) says where EMerge factorises. **Automatic**, the default, and **CPU** solve on the CPU,
which is as fast as the GPU or faster; **GPU** uses the GPU sparse solver for every driven problem when it is
installed. It belongs to this computer, not to a setup. With no EMerge found it is
greyed out, and the choice it holds applies again once one is. See
[Solvers ▸ EMerge on a GPU](em-solvers.html#emerge-gpu).

How each program was installed for validation is in
{{anchor: em-setup.html#install-3d-solvers|Installing the 3D solvers by hand}}.

**The geometry kernel row** is the one program here that circuitRF *does* include: Open CASCADE
Technology, behind a small helper program in the `geometry-kernel` folder beside circuitRF, which runs
booleans, fillets and chamfers and reads and writes STEP. The row is read-only — there is nothing to
choose, because it is part of the installation. It shows the version and where it is, or, when it is
missing or does not start, what is wrong and what fixes it; commands that need it show the same sentence
while they are disabled. **Check again** looks for it once more without restarting circuitRF. circuitRF
keeps the shapes it builds on disk, so a document with a large imported part reopens at once; the row
shows how much space that takes, and **Clear** deletes it (anything needed is rebuilt).

## Remote {#remote}

{{ui: settings-remote}}

Remote computers, running Linux, macOS or Windows, that solve runs for this one. [Remote Simulation](remote-runs.html) explains how to set it up.

| Control | What it does |
|---|---|
| **Run on** | Where each kind of work is done: *This computer* or a host. **Circuit simulation** is the Optimizer's and Yield's too. **Simulate ▸ Run On** and the button beside an EM setup's Simulate change the same choice. |
| **Hosts** | The computers you have added. **Add Host…** takes what you type after `ssh`. **Remove** forgets one, and deletes nothing there. |
| **Test** | Connects, and reports the computer, its circuitRF, its solvers and whether runs go on after a lost connection. |
| **Install** *version* **on** *host* | Shown when a Linux host has no circuitRF, or another version. Puts this version in your account there. It needs no administrator. |
| **Runs on** *host* | Its queue, and the runs started from this computer, with **Collect**, **Move Back**, and **Stop** or **Remove**. |
| **Host Configuration** (*host*) | The limits of the host selected above, not of this computer. Kept on the host and shared by everybody who uses your account there. One its administrator has set cannot be changed here. [The list](remote-host.html#limits). |

## Copy / Image Export {#copy-export}

{{ui: settings-copy-export}}

Everything that decides what a copied or exported picture looks like. There are two different copies, and the boxes say
which is which: **Edit ▸ Copy** puts what you selected on the clipboard as a picture, and **Edit ▸ Copy Window**
copies a whole window as it is on screen.

### Copied and Exported Pictures

How **Edit ▸ Copy** draws a selection copied from a schematic, a symbol or a layout, how **File ▸ Export ▸ Picture…**
draws a schematic or a layout, and the pictures the stackup,
RF chain, railRF and phased-array windows copy and export.

| Control | What it does |
|---|---|
| **Colors** | *As on Screen*, the default, draws the picture light or dark as circuitRF is showing now (see **Appearance** on the General page). *Light* and *Dark* always draw it in that one: *Light* is for pasting into a white document while you work in dark. |
| **Transparent background** | On by default: the picture has no background, so it takes the colour of whatever it is pasted onto. Off, it carries the background it was drawn on. |

### Copy Window {#window-capture}

**Edit ▸ Copy Window** puts the window that has focus on the clipboard as a picture, vector unless **Format** is *Bitmap*, with the
same frame and title bar as the window pictures in this documentation. **Ctrl+Alt+Shift+C** (**Cmd+Option+Shift+C**
on macOS) does the same from any circuitRF window: the main window, a floating panel, a tool window or a dialog. The
**Copy Window** box's title shows the key.
A popup that is open at the time, such as **Plot Properties** or an open list, is copied with the window. Tooltips
are left out. On macOS every window, dialogs included, shows **Copy Window** in its **Edit** menu. With a vector format, a
bitmap of the same picture is put on the clipboard as well, for an application that accepts no vector format.

A window holding a large 3D view drawn as lines can take a while to copy. The copy is made in the background, and if
it takes longer than a second a progress row appears in the Messages panel; right-click the row and choose
**Cancel** to stop it, and nothing is copied.

Each copy's line in the Messages panel has a **Save to File…** button that saves that copy, independent of what is
currently on the clipboard, so you can copy several windows and save them afterwards. It saves in the format the copy
was made in: PNG for *Bitmap*, otherwise SVG, PDF or EMF. The file name it suggests is the tab name of the document
that had focus when you copied, or the window's title. Clearing the Messages panel discards the copies its lines were
holding.

**Copy** in the [Line Calculator](line-calculator.html) uses this **Format** and **Text** for its drawing and its plot.

| Control | What it does |
|---|---|
| **Format** | *SVG*, the default, or *PDF*. On Windows there is also *EMF*, a metafile, which is the default there because office applications paste it as a vector picture. EMF always draws text as outlines, so **Text** shows *Outlines* and cannot be changed while EMF is chosen. *Bitmap* copies the window as a bitmap only, with its 3D views as the screen shows them, so **Text** cannot be changed while it is chosen; the **3D Views** box still sets how **Copy as Vector** draws, which stays vector. |
| **Text** | *Text*, the default, keeps words as text, so they can be searched and edited after pasting. Both formats carry circuitRF's fonts with them, so the text shows in the right font on a computer that does not have them installed. *Outlines* turns every letter into a shape, so the picture looks the same everywhere, but its words are no longer text. |

### 3D Views {#capture-3d}

How a 3D view is drawn by **Copy Window**, and by the 3D view's own **Copy as Vector** and **Export as Vector…**.

| Control | What it does |
|---|---|
| **Draw as** | *Filled Lines*, the default, draws a 3D view as vector lines with hidden edges removed and each object filled in its colour where it shows, shaded by the way each face is turned, with its field plots as bands of colour, its mesh as thin lines and its drawing grid when the grid is showing. *Lines* draws the same without the fills, the same drawing as the 3D view's **Copy as Vector**. *Bitmap* puts a 3D view in the copy as it looks on screen, with shading, transparency, field plots and mesh, as an image inside the vector picture. The 3D view's **Copy as Vector** and **Export as Vector…** are always vector: they draw *Lines* when *Lines* is chosen and *Filled Lines* otherwise, *Bitmap* included. A field the view shows with no field plot is left out, and the message after the copy says so. The rest of the window is vector either way. |
| **Field bands** | How many bands of colour a field plot is drawn in when a 3D view is copied as lines: *16*, *32* (the default), *64*, *128* or *256*. More bands follow the colour map more smoothly and make a larger file. It applies to **Copy as Vector** and **Export as Vector…** too, and to the electric field in the [Line Calculator](line-calculator.html). |

### Metadata {#picture-metadata}

A copied or exported SVG or PDF of a layout, schematic or 3D view, and the EMF a copy makes on Windows, can carry the drawing's data beside the picture, so that someone
who has only the picture can rebuild the drawing. It never holds layer names, the technology's name or a folder on your
computer. **Copy Window** never carries it.

| Control | What it does |
|---|---|
| **Include metadata** | On by default. A layout's picture carries its shapes in exact units, their GDS layer and datatype numbers, its cells by name, and its bond wires with their heights. A schematic's carries its components, instance names, pins, shown parameters, wires and net labels. A 3D view's carries where it was seen from and its scale. Turn it off for smaller files, or to share only the picture. |
| **Hidden parameters** | Off by default: the metadata only says how many parameters the schematic does not show. On, it holds their values too. |
| **Stackup** | Off by default. On, a layout's metadata holds the thickness and material of each stackup layer, and a 3D view's holds its objects and their materials. A process kit's stackup may be confidential. |

**File ▸ Import ▸ Drawing from Picture…** rebuilds the drawing from an SVG, a PDF, an EMF, or a saved document that holds one. Pasting
such a picture into a layout, a schematic or a 3D view does too, when the program it was copied from kept its data. A 3D
view can be rebuilt only from a picture made with **Stackup** on.

The metadata is left out when it is larger than 1 MB in a copy, or 10 MB in an exported file. An export then says so in
the Messages panel.

## Layout {#layout}

{{ui: settings-layout}}

### Schematic and Layout

**Link symbol and footprint orientation**, on by default, keeps a part's symbol and its footprint turned alike:
turning a symbol turns its footprint at the next **Update Layout from Schematic**, a part that command places faces
the way its symbol does, and **Create Schematic from Artwork** draws each shunt part on the side of its line its
copper is on. Off, the schematic and the layout are arranged independently &mdash; a resistor drawn across the page
has no reason to sit across the board.

**Connect parts on Update Layout from Schematic**, on by default, places the parts the schematic joins pin to pin so
their pins meet, and reports a loop whose lengths do not close (see
{{anchor: layout-editor.html#schematic-flow|Update Layout from Schematic}}). Off, every new part is placed in rows and
the ratsnest shows what joins what. On, the schematic's ports also become EM ports on the layout.

**Create or update EM setup on Update Layout from Schematic**, off by default, has that command write the layout's
EM setup as well: a new one with the schematic's port impedances and S-parameter sweep when the layout has none, and
an impedance for each new port number in the ones it has. An impedance set in a setup by hand is never changed (see
{{anchor: layout-editor.html#schematic-flow|Update Layout from Schematic}}).

**Show wire panels when wires are added**, on by default, opens the Wire Profile and Array Inductance panels when a
layout gets its first wires. Off, open them from the layout toolbar.

**Default Ruler Size Mode**, Fixed by default, is the size mode a ruler starts in when it is placed. A Fixed
ruler's readout is the same size on screen at every zoom; a Scaled one is a height in the layout and grows and
shrinks with the artwork. Rulers already placed keep their own mode, which the Properties panel changes.

### Gerber Import {#gerber-import}

These two apply to importing Gerber and board files.

**Coalesce imported painted fill into regions**, on by default, turns a copper pour that a Gerber or board file
paints as thousands of abutting strokes back into the one region it paints &mdash; the shape that draws quickly,
meshes for EM and checks against design rules. Off, every primitive arrives exactly as it was authored. The import
reports each layer it coalesced either way.

**Arc tolerance**, 1 µm by default, is how far a straight segment may stray from a curve when a Gerber
import turns an arc into straight segments &mdash; round pads and strokes, arcs in pours, holes and thermals. It is
shown in the **Length** unit chosen under General ▸ Units. Smaller follows curves more closely and makes the layout larger and
slower to work with: 1 µm is far finer than any PCB process, and a tenth of that can more than double the size of a
board with many curved pours. It applies to the next import; a board already imported keeps its shapes.

### Before Exporting Artwork {#before-export}

**Run DRC before exporting** runs a design-rule check before writing GDSII, DXF or Gerber.
It is on by default and it is **not** a gate: a clean design exports with no interruption, and when
there are violations they are listed first and you can still go ahead. Catching a spacing error before
it reaches a fabricator is most of what DRC is worth, and a check you have to remember to run by hand
is one you will forget before the export that mattered.

**Run LVS before exporting** makes the same offer for
{{anchor: lvs|layout versus schematic}}, and it is **off** by default. The difference is that a
design-rule check needs only artwork, and LVS needs a drawing to compare the artwork against &mdash;
exporting artwork on its own is a legitimate thing to do, so this one is opt-in. Off with the box
visible is not the same as absent: you can see that the offer exists.

The rules themselves, and the panel that lists the violations, are in
{{anchor: layout-editor.html|the layout editor chapter}}.

## Security &amp; Permissions {#security}

{{ui: settings-security}}

This page answers one question: **what is circuitRF allowed to run, and what is it allowed to fetch?**
Everything with that shape is collected here rather than living in whichever page it happened to arrive
in, so that a user auditing what this binary may do has one place to look.

Each control carries its explanation as a tooltip — hover it to read what it governs.

### External PDKs — Generated Artwork

A kit can ship **generator scripts** that draw the artwork for its parameterised cells, and circuitRF
asks before running any of them. The answer is remembered per kit, keyed by that kit's directory on
disk, so the prompt does not nag — and because a refusal is remembered too, there has to be a way back.

Every kit you have answered for is listed on its own row: its folder name, the directory the answer is
kept under and, for a gdsfactory kit, the Python environment it runs in.

- **Allowed** turns that kit on or off. The change applies at once in every open workspace: unticking a
  kit stops its code, and its cells draw as placeholders; ticking it builds them.
- **Clear** removes that kit's answer. The next workspace that uses the kit asks about it again, and
  nothing of it runs until you answer.
- **Clear All** removes every answer.
- **Filter kits** narrows a long list to the kits whose name or directory contains what you type. The
  line under the list counts the kits, and how many of them are not allowed.

A row whose directory is no longer there says **Not found on this machine**: the kit was moved or
uninstalled, and Clear removes it.

<div class="callout note">
<span class="label">Trust never travels with a workspace</span>
<p>These answers live in this installation's preferences and are deliberately absent from the
<code>.cws</code>. A workspace arriving from somebody else with its scripts pre-marked trusted would run
them on open with no prompt, which would defeat the question entirely. See
{{anchor: pdk-authoring.html|the kit-authoring chapter}} for what a generator script is.</p>
</div>

### External Device Workers

The **other** kind of program a kit can make circuitRF run. A kit may ship its own executable for
evaluating its device models, and circuitRF starts it the first time a design uses one of that kit's
parts.

**Allow kits to run their own device workers** is on by default — every kit installed before this
checkbox existed evaluates its devices through a worker, and shipping it off would have broken those
workspaces silently at the next Run. Turn it off and those parts cannot be simulated; the rest of the
design is unaffected, and a refusal is reported rather than swallowed. How a kit declares a worker, and
what happens when one refuses, is in {{anchor: pdk-integration.html#models|the kit-integration chapter}}.

If your administrator has fixed this setting for the machine, the checkbox is disabled and a line
underneath says so.

### Updates

| Control | What it does |
|---|---|
| **Automatic updates** | Downloads new versions in the background and installs them the next time the application is relaunched. |
| **Include beta releases** | Includes pre-release builds when looking for a new version. **On by default while circuitRF is in beta**, since that is where the releases are; untick it to be offered stable releases only. A sub-item of the box above, and disabled while it is off. Turning it off discards a staged beta; a staged stable version is left alone. |
| **Show release notes after an update** | Opens the release notes once, the first time a newly installed version is launched — never on a fresh installation, and never twice for the same version. If releases went out while the application was not launched, **the versions you skipped are listed underneath**, newest first, up to ten of them; a single update shows one set of notes as before. **Not** a sub-item of automatic updates, and deliberately not disabled with it: a version installed by hand is still a new version, and its notes are still worth reading. |

**Last checked** underneath is read from the updater's own state file and is never written here. It is
the first thing to look at when wondering whether the feature is working at all.

### Verilog-A Compiler

circuitRF loads **compiled** models (`.osdi`). Point a component at Verilog-A source (`.va`) instead and
circuitRF builds it once with the compiler named here, caching the result until the source changes.

**Leave the box blank** and the compiler on your `PATH` is used, which is what most machines want. The
row is here for the machine that has two compilers, or has one somewhere `PATH` does not reach; a named
compiler outranks `PATH`. **Browse…** picks one from disk, and **Test** runs it and reports what it says
it is, in place, so you find out now rather than at the first simulation.

<div class="callout note">
<span class="label">circuitRF ships no compiler and links to none</span>
<p>It starts the one you name as a separate process — the same arm's-length arrangement as building
circuitRF itself with a C compiler. That is why this row belongs on the Security &amp; Permissions page
at all: it names a program circuitRF is permitted to <b>run</b>. Which compiler to install, what it does
with the source and where the built artefact is cached are all in
{{anchor: veriloga.html#compiler|the Verilog-A chapter}}.</p>
</div>

## Revision Control {#revision-control}

{{ui: settings-revision-control}}

circuitRF can keep a **history** of a workspace: the state of every file in it at points you can go back
to. This page is where you say whether it does, and what it keeps.

<div class="callout note">
<span class="label">Nothing here works without git</span>
<p>circuitRF keeps a history by running <b>git</b> as a separate program. It bundles none and links to
none. If your machine has no usable git, everything on this page below the <b>Git</b> row is greyed out,
a line says so, and <b>no history is being kept for any workspace</b> — whatever the switches appear to
say. The <b>Git</b> row itself stays available, because it is how you fix that: name a git, or install
one and press <b>Detect</b>. The rest of the page comes to life as soon as Detect finds one.</p>
<p>Elsewhere in circuitRF the feature is simply absent on a machine with no git — no restore-point list,
no menu items, nothing. This page is the one place it is shown and disabled instead, so that "circuitRF
is not keeping a history for me" is something you can find out rather than something you assume.</p>
</div>

### Git

Leave the box **blank** and the git on your `PATH` is used, which is what most machines want. The row is
here for the machine that has two of them, or has one somewhere `PATH` does not reach; a git named here
outranks `PATH`. **Browse…** picks one from disk.

**Detect** finds it and reports the path and the version it identifies itself as, in place. That is the
answer to *"it says it can't find git"* without anyone needing to ask you for a log. It is also the one
place circuitRF will tell you your git is **too old** — naming the version you have and the version it
needs. Everywhere else, a git below that floor is simply treated as though it were not installed.

### Commit Identity

Your name and email, recorded against every change circuitRF keeps.

They are **yours, not the workspace's**: they apply to every workspace you open on this machine.
circuitRF writes them into **no git configuration file at all** — not the workspace's, and not your own.
Storing them with a workspace would mean that on a shared drive, the next person to open it would have
their changes recorded under your name, and nobody would notice until they read a history and did not
believe it.

If you already use git and have set an identity, these boxes are filled in from it as a convenience.
circuitRF only ever *reads* that setting; it never changes it.

**Both are needed before circuitRF starts keeping a history.** The page says so, rather than letting the
first attempt fail.

### What Is Kept

Two switches, answering two different questions.

| | |
|---|---|
| **Keep a history of my workspaces** | *Do I want this at all?* Your own preference, applying to every workspace. **On by default.** |
| **Keep a history of "*this workspace*"** | *Not for this one.* This workspace's own answer, which **overrides the setting above for it alone**. |

The second is stored **with the workspace**, which is why it travels: a copy of a workspace that was
switched off arrives switched off, whatever the person opening it prefers.

<div class="callout note">
<span class="label">Turning either of these off deletes nothing</span>
<p>Off means circuitRF <b>stops writing</b>. It does not remove anything it has already kept: every
restore point stays listed and can still be restored, and turning it back on carries on where it left
off. Nobody expects a checkbox to be irreversible, and this one is not.</p>
<p>If you genuinely want a history <i>gone</i>, that is deleting one plainly named <code>.git</code>
folder inside the workspace, with your file manager. circuitRF does not offer a button for it, on
purpose. <b>Doing it cannot harm your design</b> — a workspace is ordinary files in a folder, and the
history sits beside them rather than containing them. Delete it and the workspace opens exactly as it
did, with every file present and current.</p>
</div>

A workspace is armed at the first moment there is something to record, never simply because you opened
it. Looking at a colleague's workspace on a shared drive creates nothing in it.

### Restore Points

**Keep them for** *N* days is how long an automatic restore point survives. After that it is **thinned**:
it is no longer offered, and the state it held is no longer something you can return to. Changes you
recorded yourself are never thinned.

**Always keep at least** *N* restore points is the rule that makes the one above safe. The newest *N* are
kept **however old they are**. That matters more than it sounds: a computer's clock is not trustworthy —
a flat battery, a bad time sync, or a machine that disagrees with itself about time zones can make
everything look years old at once. The count floor means a wrong clock costs you nothing, which is why
the field will not go below its minimum.

**Take a restore point when a workspace is closed** is on by default. Closing is the one moment that
reliably happens in every session, and it is behind you rather than in front of you. A session in which
nothing was written records nothing.

**Take a restore point before an AI edit** is always on and cannot be switched off. It is the reason the
rest of this page exists: an edit made on your behalf can span many files at once, and circuitRF records
where you were first. It is shown rather than hidden so you never have to wonder whether it is
happening.

### Disk Space

Most people never touch either of these. They are here because a history accumulates, and one day
somebody asks where the disk went. The two answers are not the same answer.

**Both buttons name the workspace they act on** — the one you have open. Neither opens a chooser, so
the name is in the button rather than in a dialog you would have to reach to find out. With no
workspace open they are greyed out and the line beneath says so.

**Compact above** *N* MB, and the **Compact** button beside it, store the same history in less space.
**Nothing is discarded** and nothing becomes unavailable. circuitRF does this on its own once a history
passes the size named here.

**Reclaim after** *N* days, and the **Reclaim Space in…** button beside it, are different, and this is
**the one destructive control in circuitRF's revision control**. When a restore point is thinned its contents are not actually
freed — circuitRF never destroys anything on its own, so a thinning you did not mean is recoverable.
Reclaiming is you saying: those are really gone.

<div class="callout warning">
<span class="label">What reclaiming destroys</span>
<p>It permanently frees the states behind restore points that were <b>already thinned</b>, more than the
number of days you name. <b>After it, nobody can bring them back</b> — not you, and not anybody you send
the workspace to.</p>
<p>Every restore point still listed, and every change you recorded yourself, <b>survives it unchanged</b>.
Your design files are not touched. It asks first, and tells you how many states it would destroy.
<b>Nothing ever reclaims on a schedule</b> — the number in the field does nothing on its own.</p>
</div>

## Plugins {#plugins}

{{ui: settings-plugins}}

Plugins are tools other people write that circuitRF runs as separate programs and draws the panels of. This page is
where they are installed, allowed and removed; {{anchor: plugins.html|Using Plugins}} covers the whole subject and
{{anchor: writing-plugins.html|Writing a Plugin}} how to make one.

- **Allow plugins to run** turns every plugin on or off for you. A managed installation can turn them off for everyone
  (`CRF_NO_PLUGINS=1`, or a `no-plugins` file beside the application); the page then says which, and the box is disabled.
- **Paste a GitHub or GitLab link** — a repository's page, a clone address, or a link to a release or tag — and
  **Install…** asks which version and installs it. **Install from Folder…** copies a plugin folder in; **Link Folder…**
  runs one in place, for its author; **Install from Address…** is the paste box as a dialog.
- **Installed** lists each plugin with its version, where it came from, and whether it is permitted — **Ask**,
  **Allowed** or **Denied**, changed here. This and the prompt a plugin shows the first time it opens are the only places
  permission is given: the command line and MCP can deny, never allow. **Update**, **Roll Back**, **Uninstall** and
  **Open Folder** act on the selected plugin.
- **Available** is the vetted list: **Install** downloads a reviewed release and checks it against the list before
  unpacking anything; **Refresh List** fetches the newest list, used only if its signature verifies.

Nothing on this page reaches the network until you press Install, Update or Refresh List.

## Color Theme {#color-theme}

{{ui: settings-color-theme}}

Every colour circuitRF paints with is a named **role** — schematic wire, layout metal, plot trace,
selection, grid — and a theme is a value for each role, in each variant. Editing a role repaints the
application immediately, so the picture you are judging is the real one.

| Control | What it does |
|---|---|
| **Color Theme** | The theme to edit. The list is every theme circuitRF can find; edit a role and the selection reads *Custom* until you save. |
| **Light / Dark** | Which variant you are editing. A theme holds **both**, so switching here changes the values under the sliders, not the theme. It opens on whichever variant the application is currently rendering. |
| **Save Theme…** | Writes the current values out as a named theme and makes it the active one. A theme that comes with circuitRF is saved as *Custom* instead, so it is always there to go back to. |
| **Role list** | Every role, each with a swatch of its current value. Select one to edit it; **double-click** one to open the colour picker instead of using the sliders. |
| **R / G / B / A sliders** | The selected role's colour, 0–255 per channel. The box at the right of each slider takes a typed number. |
| **#** | The same colour as hex — `RRGGBB` or `RRGGBBAA`. |

The path under the editor is the role's own name, which is what a `.ccolor` file records.

Two themes come with circuitRF:

- **Default** follows your system: buttons, tabs, check boxes and selected rows take the system's accent
  colour, and the windows its light or dark look.
- **Matrix** is green throughout, windows and plots included: phosphor on black in dark, green ink on white
  in light.

A theme sets the windows and plots with the `Ui.*` and `Plot.*` roles. They are listed only for a theme that
has them; one without them, such as `Default`, leaves the windows to the system.

<div class="callout note">
<span class="label">Where a theme is looked for</span>
<p>A <code>.ccolor</code> beside the workspace wins, then one in your per-user themes folder, then the
palette built into the application. A workspace can therefore carry its own house colours without
changing anything on your machine. Opening Settings from the macOS application menu when no workspace is
open simply omits the first of the three.</p>
<p><b>Which theme is active is yours, not the project's.</b> The choice is recorded in the workspace's
<code>.cwsuser</code> (see <a href="file-formats.html#cwsuser">Your own view of a workspace</a>), so a
workspace you receive from somebody else does not switch your theme — its <code>.ccolor</code> files
travel with it and are there in the list, but you pick one.</p>
</div>

## Wirebond Defaults {#wirebonds}

{{ui: settings-wirebonds}}

These are **creation defaults**, per user. They describe how one shop's bonder is set up, so a `.wBond`
arriving from somebody else must not change what the next wire you draw looks like. Existing wires keep
whatever they were drawn with.

| Control | Default | What it does |
|---|---|---|
| **Points per wire** | 7 | How many points a new wire's profile is built from — the resolution of the loop, not a mesh setting. |
| **Wire diameter** | 1 mil | The wire gauge a new wire is created at. Shown in mil because that is the unit a bonder is specified in; stored in nanometres like every other wBond dimension. |
| **Wire material** | Gold | Gold, Aluminium, Copper or Silver. Gold is both the RF packaging norm and the metal the 3D kernel was validated against. |
| **Wire z-height** | 4 mil | Where **both** feet of a new wire land — a wire drawn in the layout view, and the wires a new wBond component is created with. |
| **Paste pitch** | 5 mil | How far a pasted wire steps in +y to land clear of what is already there. It never re-spaces the wires on the clipboard. |

<div class="callout note">
<span class="label">Zero and negative z are real values</span>
<p>Wire z-height is the one preference here where "absent" and "zero" are different things: a foot at
z = 0 lands on the reference plane and a negative one sits in a cavity below it, and both are geometry
somebody bonds. The <b>profile view's</b> own wire tool ignores this setting entirely — there you click
the height you want, which is the whole point of drawing in that view.</p>
</div>

Nudge steps stay at 1 mil and 5 mil and are not settings: they are bonder-process quantities, not
display preferences.

### Design Rules

**Wire clearance** (default 0.5 mil) is circuitRF's own built-in assembly rule: how close two wires may
pass, measured surface to surface between their outer edges. It is reported as an error by a design-rule
check **whether or not** a `.wasm` assembly rule file is referenced — a house's rule file is not what
makes overlapping metal invalid. Zero reports only wires that actually touch. A `.wasm`'s own spacing
rules are checked **as well as** this one, never instead of it.

Everything about the wires themselves — loop height, span, the array basis, the inductance the kernel
computes and the S-parameters it exports — is in {{anchor: wbond.html|the wBond chapter}}.

## The footer: Help, Revert, Cancel, Close {#footer}

**Help**, the **?** button, opens this page. It sits at the trailing edge, a little apart from the buttons that act on
the dialog.

| Button | What it does |
|---|---|
| **Revert** | Puts the colour editor back to the theme that was active when the dialog opened, without closing it. It does **not** undo anything on the other pages — those were already saved. |
| **Cancel** | The same restore, and closes. Again, colours only. |
| **Close** | Keeps the current colours and records the active theme as your preference. |

## Where the settings are stored {#where}

One `preferences.json`, in circuitRF's per-user state directory —
`%LOCALAPPDATA%\circuitRF` on Windows, `~/Library/Application Support/circuitRF` on macOS,
`~/.local/share/circuitRF` on Linux. Saved themes are `.ccolor` files in a `themes` folder beside it, and the technologies you add are
`.ctech` files in a `technologies` folder beside that.

<div class="callout note">
<span class="label">One file serves all three applications</span>
<p>circuitRF, harmonicaRF and wBond share that directory, so <b>External Device Workers</b>,
<b>Updates</b> and the <b>Verilog-A Compiler</b> are one setting each, not three — set in any of the
three applications, honoured by all of them. harmonicaRF has no workspace and therefore its own smaller
Settings dialog, which hosts those same three sections; the controls are literally the same controls,
not a second copy of them.</p>
</div>

An absent key means the default, so a machine with no `preferences.json` at all is a correctly
configured one. Nothing here is written until you change something.
