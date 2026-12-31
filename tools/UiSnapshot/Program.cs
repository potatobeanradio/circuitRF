using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using CircuitRF.Ui;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Signals;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.DataDisplay;
using CircuitRF.Ui.Views.Signals;
using CircuitRF.Ui.ViewModels.Dock;
using CircuitRF.Ui.Views.Tuning;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Views.Layout;
using CircuitRF.Design.Layout;

// UiSnapshot <file.cdd> -o <out.png> [--view canvas|inspector|display|display-properties] [--plot n] [--size WxH] [--results <dir>]
//            [--click x,y] [--drag x0,y0:x1,y1] [--key <Key>] [--shot <png>] ...
// UiSnapshot --signal "<carrier>" [--signal "<carrier>"] -o <out.png> [--tab n] [--fc <expr>] [--size WxH] [steps]
// UiSnapshot --chain <file.cchain> -o <out.png> [--select <stage>] [--blocks-png <png>] [--chain-tab <header>] [--size WxH] [steps]
//   the RF Chain Budget window; --blocks-png also writes the Blocks view's Copy picture, the clipboard's 2x bitmap;
//   --chain-tab selects the tab with that header ("Link", "Distance sweep"); --chain-scroll <px> scrolls its pane down
// UiSnapshot --snp <file.sNp> -o <out.png> [--size WxH] [steps]
// UiSnapshot --standalone [--iq <file>] -o <out.png> [--tab n] [--size WxH] [steps]
// UiSnapshot --tuning <file.csch> -o <out.png> [--size WxH] [steps]
// UiSnapshot --optimizer <file.csch> -o <out.png> [--optimize | --optimize-for <seconds>] [--size WxH] [steps]
// UiSnapshot --yield <file.csch> -o <out.png> [--mode sensitivity|montecarlo|yield|corners|centering|doe] [--run]
//            [--by entry|port|instance] [--select <key>] [--expand <label>] [--exclude <instance>]... [--snp-off] [--sens-display] [--size WxH] [steps]
// UiSnapshot --symbol-pin <file.csym>#<pin> -o <out.png> [--size WxH]   (the symbol editor's inspector on that pin)
// UiSnapshot --pcell-designer <cell folder> -o <out.png> [--size WxH]
// UiSnapshot --clay <file.clay> -o <out.png> [--hide <layer>] [--lock <layer>] [--size WxH] [steps]
//            [--rclick x,y] [--menu <header>] [--type <text>] [--button <label>]
//            [--impedance <freq|none>] [--impedance-layer <name>]... [--finding <kind>] [--impedance-panel]
//            [--planes-of <file.cem>]
// UiSnapshot --cem <file.cem> -o <out.png> [--size WxH] [steps]
// UiSnapshot --review-panel checks|result|many|mmic -o <out.png> [--size WxH]
// UiSnapshot --symbol <stem> [-o <dir>]
// UiSnapshot --footprint-picker <row, e.g. 0402 or QFN-4x4-20> -o <out.png>
// UiSnapshot --cmc <file.cmc|new:|new:Passive|new:Active|new:Diode> -o <out.png> [--import <data>] [--step <name>] [--run <key>] [--marker]... [--library-button] [--report-dialog] [--size WxH] [steps]
//
// Opens the display through DisplayWindowViewModel.LoadAllAsync — the GUI's own Open — and photographs one
// real view: the plot canvas of the active tab, plot n's Plot Inspector (its trace cards), or the whole Data
// Display document view (toolbar, canvas and its key bindings). The input steps run IN ORDER, as real pointer and
// key events through the window, before the final capture; --shot captures an intermediate frame.
//
// --tuning opens the Tuning window on a schematic, its rows the ones the file has ticked Tune; after each step it
// prints what holds the keyboard and every row's value, so a key's effect is read rather than guessed from pixels.
//
// --optimizer opens the Optimizer window on a schematic as the shell hosts it, its circuit prepared as the workspace's
// own PrepareTunedCircuit prepares it; --optimize presses Run and waits for the run to finish before the capture. It
// prints the algorithm menu (a greyed entry with its reason), every variable row and the status line.
//
// --yield opens the Yield panel on a schematic as the shell hosts it — or, with --mode sensitivity, the Sensitivity
// panel (the same view over a one-mode panel, brief-sens-3). --exclude unticks an S-parameter block and --snp-off the
// S-parameters master, each as the panel's own edit (on the loaded copy; nothing is saved); --run presses Run and waits;
// --by picks the ranking's level, --expand opens an Instance row, --select picks a ranked row (or a block) by label or
// key, which shows an SnP instance's matrix tile. It prints the blocks, the cost and the ranked rows.
//
// --signal opens the Signal Designer window itself on a MOD_Source carrying those carriers (netlist form,
// Carrier[i]), waits for its preview — generated through the cache a simulation reads — and photographs the
// window; --tab 1 shows the second preview tab (EVM, Pulse or Frequency). --standalone opens it as Tools ▸ Signal
// Designer does, on no MOD_Source; --iq then reads an I/Q file through Load custom.
//
// --clay opens the layout editor view on a .clay, its technology resolved as the workspace resolves it, fitted. A step
// point written @x,y is in the layout's micrometres. --rclick opens the canvas's context menu, --menu clicks one of its
// items by header (prefix), --type types into the open dialog's text box and --button clicks a dialog button by its
// label. --hide and --lock untick a layer's row in the layer list ("Ports" names the Ports row); --layer-list opens it. Messages print as they are posted. An open context
// menu is drawn in the window's own frame; a dialog is its own window, so a capture also writes <out>.dialog.png.
// --impedance runs the Impedance Analysis on the editor with that highest frequency (6GHz, or none) and prints each
// trace's findings; --finding then selects the first finding of that kind (pad-shunt, return-broken, …) as the
// panel's row does and zooms to it, so the canvas shows its marker selected. --impedance-layer narrows the run to the
// named copper layers. --impedance-panel then shows the real Impedance panel on the editor, waits for its export
// page counts, prints the export choice and its note, and writes <out>.impedance.png scrolled to the Export button.
//
// --review-panel shows the real Review panel (brief-review-6) on a layout seeded with no artwork: "checks" is the checks
// list with one threshold edited through its row; "mmic" the switch set to MMIC and the checks of a die; "result" a seeded result with a not-run check, an accepted finding
// and a check with no findings; "many" a seeded result of 5,000 findings in one check, its layers opened, and prints
// how many rows the list holds against how many row containers it realised — the proof that it virtualises.
//
// --place <code> (with --clay) drops one component at the origin through the layout palette's own drop, so the
// picture is what placing it draws.
//
// --ipc2581-steps <file.xml> shows the step chooser on a file's own steps; --ipc2581-report <file.xml> imports it and shows the Messages panel holding the report, printing where the technology landed.
// --nets-panel nets|filter|selected|none|many|nolayout shows the Nets panel on a seeded layout and prints where its action row landed.
// --nets a,b (with --clay) shows the real Nets panel on the editor with those rows selected, --nets-filter x narrows it first,
// --nets-dim ticks Dim other copper and --nets-zoom presses Zoom to net; the panel is written beside -o as <out>.nets.png.
// --review (with --clay) runs the editor's own Layout Review and draws its markers on the canvas, as the open Review
// panel does; each finding prints.
//
// --c3d-setup-panel <x.c3d> opens a .c3d's first EM embedded setup in the same panel, embedded, with its Component ports list
// over the document's placed layouts (brief-emb-1); --check-component-ports presses Check, and what it posts to Messages prints.
//
// --cem opens the EM Setup editor on a .cem, as the workspace opens one: the file's setup, its own view model, the real
// EmSetupEditorView. Every named CheckBox's state and tooltip is printed, so a setting is read as well as seen.
// --build-mesh (with --cem) builds the planar mesh first, as the panel's Mesh button does, and prints the summary line.
//
// --cmc opens the Model Composer window on a .cmc (OpenFile + BeginLoad, as File ▸ Open does) or on a new document of
// the named kind, chosen. --step selects a step and --run runs one of its tasks (propose, analyse, fit, ...) to the end;
// the status line and any proposal note print. Each --marker adds a marker on the S plot's first trace, its info box
// placed as a new marker's is. --import opens the Import Data dialog on the document instead — for an
// unsaved one the importer works against its provisional .cmc beside the data — after choosing <data> as its source.

//
// Vendor libraries (brief vendorlib-1…3). Each indexes the workspace's referenced vendor libraries first, as a
// workspace open starts them, so captions, counts and lists are filled in:
//   --palette <workspace> [--category <name>] [--search <q>]   the Library palette, a Type entry and a query chosen
//   --schematic <file.csch> [--select <instance>]             the schematic beside the Parameter Editor on one part;
//                                                              --type Name=VendorPartBox types into the Part field
//                                                              --dialog opens the Component Parameters dialog instead
//   --archive <workspace>                                     the Archive Workspace dialog
//   --place-instance-3d <workspace>                           Place Cell Instance's picker as a 3D view opens it (HZN-9: Hertzon designs listed)
//   --manage-libraries <workspace>                            File ▸ Manage Libraries… (written to <out>.dialog.png)
//   --add-vendor-library <folder>                             Add Vendor Library's confirm step (<out>.dialog.png)
//   --export-to-library <cell> [--export-library <dir>]       Export to Library's dialog on a cell (<out>.dialog.png)
//     [--export-protect [run]] [--export-encapsulate [run]] [--export-protect-view] [--export-compile-models]
//     [--export-protect [run]] [--export-compile-models]        Compile netlist / Compile Verilog-A models ticked
//       [--export-build <rid>=<path>]…                        with rows of Builds for other platforms
//       [--export-protect [run]]                              Compile netlist ticked; run also exports and shows Builds
//   --yield <csch> --generate-corners                         the Yield panel's Generate Corners dialog (<out>.dialog.png)
//   --import-schematic <file>                                 File ▸ Import ▸ Schematic…'s dialog on a design file (<out>.dialog.png)
//   --repoint-question <part>                                 Copy to Workspace…'s re-point question (<out>.dialog.png)
// With --schematic, a step point written #<instance> is the middle of that part's pins, so --rclick #X1 opens the
// canvas's context menu on X1; the schematic is hosted with a hierarchy host, so its library-part items are offered.
// A list drop-down, a context menu and a button's menu flyout are drawn in the window's own frame; a popup that opens
// as a top level of its own instead is written to <out>.popup.png.

// --symbol <stem> writes a component's documentation symbol (both variants) through the generator DocGen uses,
// into -o's directory — the same bytes a full DocGen run writes for it. No window is opened.
if (Array.IndexOf(args, "--symbol") is >= 0 and var si && si + 1 < args.Length)
{
    string stem = args[si + 1];
    int oi = Array.IndexOf(args, "-o");
    string dir = oi >= 0 && oi + 1 < args.Length ? Path.GetFullPath(args[oi + 1]) : Path.GetFullPath("docs/user/assets/symbols");
    var written = CircuitRF.Ui.Diagnostics.SymbolArtworkGenerator.GenerateAll(dir, f => f == stem);
    if (written.Count == 0) { Console.Error.WriteLine($"--symbol: no symbol figure '{stem}'"); return 2; }
    foreach (var f in written) Console.WriteLine($"wrote {f}");
    return 0;
}

// --c3d is the 3D editor's picture: no Avalonia window, so it branches off before the headless platform starts (Snapshot3D.cs).
if (args.Contains("--c3d")) return Snapshot3D.Run(args);
// --cem-3d is a .cem's Show 3D, on the same GPU capture (SnapshotCem3D.cs).
if (args.Contains("--cem-3d")) return SnapshotCem3D.Run(args);

string? impedance = null, finding = null;
var impedanceLayers = new List<string>();
bool impedancePanel = false;
string? reviewPanel = null;
string? drcPanel = null;   // --drc-panel <x.clay>: the Design Rules panel after Check on that layout, with its wires
string? netsPanel = null;
string? tabMenu = null;
string? ipc2581Steps = null, ipc2581Report = null;
string? netsHighlight = null;
// --figure <id>: one row of the docs' figure catalogue (FigureCatalog), rendered as DocGen renders it, light unless --dark.
string? figureId = null;
string? netsFilter = null;
bool netsDim = false, netsZoom = false;
bool planarMemoryDialog = false;
string? pictureChooser = null;     // --picture-chooser <document>: File > Import > Drawing from Picture's choice between a document's pictures
string? readme = null;            // --readme <file.md>: a README as the workspace opens it, pictures included
string? dxfMappingDialog = null;     // brief DFR38-1: the Layer Mapping dialog and its preview on a DXF
string? dxfMappingTech = null, dxfMappingMap = null;
bool gltfExportDialog = false;                                   // File > Export > glTF
string? hznExportDialog = null, hznInto = null, hznName = null;   // HZN-4: File > Export > Hertzon Project
string? lineCalcInstance = null; bool lineCalcUpdate = false;   // the calculator on a placed part, file.csch#TL1, and its Update button pressed
string? lineCalc = null, lineCalcSet = null; bool lineCalcSynthesize = false, lineCalcFormula = false, lineCalcEdit = false;   // Tools > Line Calculator, by LineCalcPart
string? lineCalcFinish = null; string? lineCalcCover = null, lineCalcCurve = null; bool lineCalcField = false, lineCalcDb = false, lineCalcMagnetic = false, lineCalcArrows = false; string? lineCalcOpen = null, lineCalcWorkspace = null, lineCalcImport = null, lineCalcLayer = null, lineCalcAir = null;   // what is above the line, the curve of the second tab, the field drawn
string? lineCalcCopy = null; // writes what Copy and Export... make of the drawing and the plot, and Copy Window of the window, at this stem
int lineCalcBands = 32;
string? lineCalcUnits = null;        // the LayoutUnit its lengths open in
string? lineCalcTech = null;         // the .ctech it opens on
string? pluginInstanceMenu = null;   // brief S2L-1: the instance menu's plugin rows in one of four states
bool unsavedSetupDialog = false;     // the question New 3D View from Layout asks of an EM setup with unsaved edits
bool settingsGeneral = false;
string? settingsTopic = null, settingsSearch = null;
string? settingsHost = null;
bool settingsSolvers = false;
bool reviewRun = false;
bool solverGeometry = false;          // brief-icp-7: with --component-ports, the layout's solver-geometry preview on
var expandInstances = new List<string>();   // brief-icp-7: --expand-instance <path> opens a cut instance's options in the setup panel
string? componentPortsCem = null;   // brief-lcp-4: --clay with a .cem's component ports drawn as the open .cem pushes them
string? planarMeshCem = null;       // brief-pms-4: --clay with a .cem's planar mesh drawn on the canvas, as Mesh draws it
string? planarRunCem = null;        // brief-pms-6: --clay with a .cem RUN, its mesh and current-density map on the canvas
string? place = null;
string? cdd = null, output = null, view = "canvas", results = null, fc = "2", iq = null, tuning = null, clay = null, cem = null;
string? chainFile = null, chainBlocksPng = null, chainTab = null;
double chainScroll = 0;
// brief-dfr32-3 — a .c3d's setup cards beside its Properties panel: --delete-fields runs a card's Delete Saved Fields (into a
// scratch folder, never the Trash) and --c3d-row selects an Object Tree row (a field plot) for the panel.
string? c3dSetups = null, c3dDeleteFields = null, c3dRow = null;
string? c3dSetupPanel = null;      // brief-emb-1 — a .c3d's embedded setup in the EM Setup panel, Component ports listed
bool componentPortsCheck = false;
string? planesOf = null;        // --planes-of (with --clay): the .cem whose moved reference planes the layout shows
bool buildPlanarMesh = false;   // PCM-9 — --build-mesh (with --cem): the planar mesh built before the panel is drawn
// --c3d-pick <object>: the 3D view's click on that object (hovered at a pixel the CPU picker says shows it).
CircuitRF.Ui.ThreeD.C3dEditorViewModel? c3dShown = null;
string? optimizer = null;
string? yieldCsch = null, yieldMode = null, yieldBy = null, yieldExpand = null;
bool yieldRun = false, yieldSnpOff = false, yieldDisplay = false, yieldGenerate = false;
var yieldExclude = new List<string>();
string? ctech = null;
bool optimize = false;
double optimizeFor = 300;              // seconds into the run the capture is taken, when it has not ended
string? cmc = null, cmcImport = null, cmcStep = null, cmcRun = null, cmcPlotTab = null, cmcPlane = null;
bool cmcCommonGate = false;   // brief-mc-cg: the importer's Measured as set to common gate
bool cmcLibraryButton = false;
bool cmcReportDialog = false;   // the Model Validation Report dialog on the document, its PA hints resolved
bool cmcCompareDialog = false;  // the Model Comparison dialog on the document, its kit list and measurement read
string? cmcCompareKit = null;   // --compare-kit <dir>: the process kit the comparison dialog lists models from
// File ▸ Export Data… over a results folder (its .npy files are the datasources); --button picks a format.
string? exportData = null;
string? image = null, imageTech = null;
bool digitise = false, makeSchematic = false, stripGeometry = false;
string? imageScalePoints = null;
int cmcMarkers = 0;
var libraryPress = new List<string>();   // with --manage-libraries: press these buttons of it, in order
bool kitMissing = false;               // with --settings-technology: the kit's folder has since gone
string? settingsTechKit = null;
string? exportPicture = null;   // --export-picture: with --clay or --schematic
string? palette = null, paletteCategory = null, paletteSearch = null, schematic = null, select = null;
double inspectorWidth = 360;   // --inspector-width: the Parameter Editor column beside --schematic
bool parameterDialog = false;
string? analysisDialog = null, emSolvesDialog = null;   // brief-sdl-6
string? cellExistsDialog = null;                       // brief-isc-1
string? hznConvertDialog = null, hznConvertFolder = null, hznConvertName = null;   // HZN-6
string? hznUnsavedDialog = null;   // HZN integration
string? hertzonMode = null, hertzonProject = null, hertzonDesign = null;   // HZN-8
string? pluginsMenu = null, pluginTrust = null, pluginDialog = null, pluginWorkspace = null;   // brief-plg-1
double? pluginDialogWidth = null;
string? pluginPanel = null, pluginState = null;   // brief-plg-2
var pluginSets = new Dictionary<string, string>(StringComparer.Ordinal);
bool pluginShiftCheck = false;
int? pluginTab = null; double? pluginDragMarker = null, pluginDragHandle = null;   // brief-plg-3
string? pluginAction = null;   // brief-plg-4
string? pluginDoc = null; int? pluginStep = null, pluginSubTab = null; string? pluginPicture = null;   // DOH-3
(string Name, string Text)? pluginType = null;      // --plugin-type <param>=<text>: a slider's value typed in place, checked
string? pluginDrag = null;      // --plugin-drag <param>: its slider dragged across, a pixel at a time
string? pluginWindow = null;      // --plugin-window <id>: one of ui.windows in place of the panel
string? settingsPlugins = null; bool pluginAddressDialog = false, pluginInstallProgress = false;   // brief-plg-6
string? processKitDialog = null;   // brief-pk-2
string? analysisBody = null;   // LP-1: lp | lpp; R-hbv-1: hb
string? phasedArray = null, paBlock = null, paColor = "amplitude", paTab = "beam";   // brief-paa-9
string? filterDesigner = null; bool fdBusy = false, fdEm = false, fdTips = false; double? fdLeft = null, fdBottom = null;
string? pcellDesigner = null;
int paDrag = 0;
double paTo = 30;
string? pluginImage = null; (double, double)? pluginClick = null;
string? emRunSettings = null;   // brief-cosim-pattern-2
string? placeInstance3d = null, archive = null, manageLibraries = null, addVendorLibrary = null, exportToLibrary = null, exportLibrary = null, importSchematic = null;
var exportBuilds = new List<(string Rid, string Path)>();
string? exportProtect = null;
string? exportEncapsulate = null;   // brief vendorlib-19
bool exportProtectView = false;
bool exportCompileModels = false;
string? repointQuestion = null;
// --project-tree <workspace> [--reveal <file>] [--filter-open] [--filter-all-off]: the Workspace Tree panel; --reveal runs
// a document tab's Reveal in Workspace Tree on that file, --filter-open opens the category filter's flyout.
string? projectTree = null, revealPath = null;
bool filterOpen = false, filterAllOff = false;
// HZN-3: --tree-expand <row> (repeatable) and --tree-menu <row> on --project-tree; --hzn-open <file.hzn> --hzn-design <name>.
var treeExpand = new List<string>();
bool wbondWire = false;   // --wbond-wire: the wBond wire panel on one wire bonded to a pad, its group following pads
bool wbondNoPlane = false;     // --wbond-no-plane: with --wbond-wire, the ground plane off
bool wbondWireMulti = false;   // --wbond-wire-multi: the same panel on two selected wires, one of them locked
string? c3dLook = null;   // --c3d-look <file.c3d>: that view's Look panel (the realistic view's Show rows, lighting, fields)
bool hznLook = false;   // --hzn-look: the opened design's Look panel instead of the editor (what a .hzn design opens showing)
bool treeNewest = false;             // the tree's newest-first order
string? treeMenu = null, hznOpen = null, hznDesign = null, hznSaveDialog = null;   // HZN-5: --hzn-save-dialog changed|refused
CircuitRF.Ui.ViewModels.Dock.ProjectTreeTool? projectTreeTool = null;
string? gdsfactory = null, gdsfactoryPython = null, gdsfactoryKit = null, gdsfactoryCell = null, gdsfactoryWorkspace = null;
string? csym = null, csymPick = null;
bool dark = false;
var layerToggles = new List<(string Name, bool Hide)>();
bool layerList = false;
bool addBumps = false;          // --add-bumps with --select: the Add Bumps dialog on that die, beside -o
bool layoutInspector = false;
string? inspectorSection = null;
string? placePart = null;
bool c3dEditor = false;
// --untick <row> (with --c3d-setups): clears that Object Tree row's visibility tick, as a click on it does. Repeatable.
var c3dUntick = new List<string>();
bool standalone = false;
var signal = new List<string>();
string? snp = null;
string? filterForm = null;
string? symbolPin = null;
string? filterSpec = null;
bool filterSearch = false;
int plotIndex = 1, previewTab = 0;
bool sizeGiven = false;
bool scrollEnd = false;
bool openExpanders = false;
double width = 1000, height = 700;
var steps = new List<(string Kind, string Arg)>();
string? workspaceWindow = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-o" when i + 1 < args.Length:     output = args[++i]; break;
        case "--view" when i + 1 < args.Length: view = args[++i]; break;
        case "--plot" when i + 1 < args.Length: plotIndex = int.Parse(args[++i]); break;
        case "--results" when i + 1 < args.Length: results = args[++i]; break;
        case "--signal" when i + 1 < args.Length: signal.Add(args[++i]); break;
        case "--chain" when i + 1 < args.Length: chainFile = Path.GetFullPath(args[++i]); break;
        case "--blocks-png" when i + 1 < args.Length: chainBlocksPng = Path.GetFullPath(args[++i]); break;
        case "--chain-tab" when i + 1 < args.Length: chainTab = args[++i]; break;
        case "--chain-scroll" when i + 1 < args.Length: chainScroll = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--snp" when i + 1 < args.Length: snp = Path.GetFullPath(args[++i]); break;
        case "--filter" when i + 1 < args.Length: filterForm = args[++i]; break;
        case "--symbol-pin" when i + 1 < args.Length: symbolPin = args[++i]; break;
        case "--filter-spec" when i + 1 < args.Length: filterSpec = args[++i]; break;
        case "--filter-search": filterSearch = true; break;
        case "--tab" when i + 1 < args.Length: previewTab = int.Parse(args[++i]); break;
        case "--standalone": standalone = true; break;
        case "--iq" when i + 1 < args.Length: iq = Path.GetFullPath(args[++i]); break;
        case "--tuning" when i + 1 < args.Length: tuning = Path.GetFullPath(args[++i]); break;
        case "--optimizer" when i + 1 < args.Length: optimizer = Path.GetFullPath(args[++i]); break;
        case "--optimize": optimize = true; break;
        case "--optimize-for" when i + 1 < args.Length: optimize = true; optimizeFor = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--yield" when i + 1 < args.Length: yieldCsch = Path.GetFullPath(args[++i]); break;
        case "--mode" when i + 1 < args.Length: yieldMode = args[++i].ToLowerInvariant(); break;
        case "--by" when i + 1 < args.Length: yieldBy = args[++i].ToLowerInvariant(); break;
        case "--expand" when i + 1 < args.Length: yieldExpand = args[++i]; break;
        case "--exclude" when i + 1 < args.Length: yieldExclude.Add(args[++i]); break;
        case "--snp-off": yieldSnpOff = true; break;
        case "--sens-display": yieldDisplay = true; break;
        case "--generate-corners": yieldGenerate = true; break;
        case "--clay" when i + 1 < args.Length: clay = Path.GetFullPath(args[++i]); break;
        case "--cem" when i + 1 < args.Length: cem = Path.GetFullPath(args[++i]); break;
        case "--planes-of" when i + 1 < args.Length: planesOf = Path.GetFullPath(args[++i]); break;
        case "--ctech" when i + 1 < args.Length: ctech = Path.GetFullPath(args[++i]); break;
        case "--cmc" when i + 1 < args.Length: cmc = args[++i]; break;
        // brief vendorlib-17: connects Model Composer's Export to Library… to a stand-in for the workspace, so the button
        // shows the state an open workspace gives it (without it, the button says it needs one).
        case "--library-button": cmcLibraryButton = true; break;
        case "--report-dialog": cmcReportDialog = true; break;
        case "--compare-dialog": cmcCompareDialog = true; break;
        case "--compare-kit": cmcCompareKit = args[++i]; break;
        case "--image" when i + 1 < args.Length: image = Path.GetFullPath(args[++i]); break;
        case "--tech" when i + 1 < args.Length: imageTech = Path.GetFullPath(args[++i]); break;
        case "--digitise": digitise = true; break;
        case "--make-schematic": makeSchematic = true; break;
        case "--strip-geometry": stripGeometry = true; break;
        case "--scale-points" when i + 1 < args.Length: imageScalePoints = args[++i]; break;
        // `--import none` photographs the importer before a file is chosen.
        case "--import" when i + 1 < args.Length: cmcImport = args[++i] == "none" ? "none" : Path.GetFullPath(args[i]); break;
        case "--common-gate": cmcCommonGate = true; break;
        case "--export-data" when i + 1 < args.Length: exportData = Path.GetFullPath(args[++i]); break;
        case "--step" when i + 1 < args.Length: cmcStep = args[++i]; break;
        case "--plot-tab" when i + 1 < args.Length: cmcPlotTab = args[++i]; break;
        case "--plane" when i + 1 < args.Length: cmcPlane = args[++i]; break;
        // A bare --run (nothing after it, or another flag) is the Yield panel's Run; with a value, the composer's key.
        case "--run" when i + 1 >= args.Length || args[i + 1].StartsWith('-'): yieldRun = true; break;
        case "--run" when i + 1 < args.Length: cmcRun = args[++i]; break;
        case "--marker": cmcMarkers++; break;
        case "--hide" when i + 1 < args.Length: layerToggles.Add((args[++i], true)); break;
        case "--impedance" when i + 1 < args.Length: impedance = args[++i]; break;
        case "--finding" when i + 1 < args.Length: finding = args[++i]; break;
        case "--impedance-layer" when i + 1 < args.Length: impedanceLayers.Add(args[++i]); break;
        case "--impedance-panel": impedancePanel = true; break;
        case "--drc-panel" when i + 1 < args.Length: drcPanel = Path.GetFullPath(args[++i]); break;
        case "--review-panel" when i + 1 < args.Length: reviewPanel = args[++i]; break;
        case "--nets-panel" when i + 1 < args.Length: netsPanel = args[++i]; break;
        case "--tab-menu" when i + 1 < args.Length: tabMenu = args[++i]; break;
        case "--ipc2581-steps" when i + 1 < args.Length: ipc2581Steps = Path.GetFullPath(args[++i]); break;
        case "--ipc2581-report" when i + 1 < args.Length: ipc2581Report = Path.GetFullPath(args[++i]); break;
        case "--nets" when i + 1 < args.Length: netsHighlight = args[++i]; break;
        case "--nets-filter" when i + 1 < args.Length: netsFilter = args[++i]; break;
        case "--nets-dim": netsDim = true; break;
        case "--nets-zoom": netsZoom = true; break;
        case "--planar-memory-dialog": planarMemoryDialog = true; break;
        case "--picture-chooser" when i + 1 < args.Length: pictureChooser = Path.GetFullPath(args[++i]); break;
        case "--readme" when i + 1 < args.Length: readme = Path.GetFullPath(args[++i]); break;
        case "--dxf-mapping-dialog" when i + 1 < args.Length: dxfMappingDialog = Path.GetFullPath(args[++i]); break;
        case "--dxf-mapping-tech" when i + 1 < args.Length: dxfMappingTech = args[++i]; break;
        case "--dxf-mapping-map" when i + 1 < args.Length: dxfMappingMap = args[++i]; break;
        case "--unsaved-setup-dialog": unsavedSetupDialog = true; break;
        case "--line-calc" when i + 1 < args.Length: lineCalc = args[++i]; break;
        case "--line-calc-instance" when i + 1 < args.Length: lineCalcInstance = args[++i]; break;
        case "--line-calc-update": lineCalcUpdate = true; break;
        case "--line-calc-set" when i + 1 < args.Length: lineCalcSet = args[++i]; break;
        case "--line-calc-cover" when i + 1 < args.Length: lineCalcCover = args[++i]; break;
        case "--line-calc-finish" when i + 1 < args.Length: lineCalcFinish = args[++i]; break;
        case "--line-calc-curve" when i + 1 < args.Length: lineCalcCurve = args[++i]; break;
        case "--line-calc-copy" when i + 1 < args.Length: lineCalcCopy = Path.GetFullPath(args[++i]); break;
        case "--line-calc-bands" when i + 1 < args.Length: lineCalcBands = int.Parse(args[++i]); break;
        case "--line-calc-db": lineCalcField = lineCalcDb = true; break;
        case "--line-calc-field": lineCalcField = true; break;
        case "--line-calc-magnetic": lineCalcField = lineCalcMagnetic = true; break;
        case "--line-calc-arrows": lineCalcField = lineCalcArrows = true; break;
        case "--line-calc-open": lineCalcOpen = args[++i]; break;
        case "--line-calc-workspace": lineCalcWorkspace = Path.GetFullPath(args[++i]); break;
        case "--line-calc-air": lineCalcAir = args[++i]; break;
        case "--line-calc-import": lineCalcImport = args[++i]; break;
        case "--line-calc-layer": lineCalcLayer = args[++i]; break;
        case "--line-calc-synthesize": lineCalcSynthesize = true; break;
        case "--line-calc-formula": lineCalcFormula = true; break;
        case "--line-calc-edit": lineCalcEdit = true; break;
        case "--line-calc-units" when i + 1 < args.Length: lineCalcUnits = args[++i]; break;
        case "--line-calc-tech" when i + 1 < args.Length: lineCalcTech = Path.GetFullPath(args[++i]); break;
        case "--plugin-instance-menu" when i + 1 < args.Length: pluginInstanceMenu = args[++i]; break;
        case "--gltf-export-dialog": gltfExportDialog = true; break;
        case "--hzn-export-dialog" when i + 1 < args.Length: hznExportDialog = Path.GetFullPath(args[++i]); break;
        case "--hzn-into" when i + 1 < args.Length: hznInto = Path.GetFullPath(args[++i]); break;
        case "--hzn-name" when i + 1 < args.Length: hznName = args[++i]; break;
        case "--settings-general": settingsGeneral = true; break;
        // The Settings dialog on one topic (its title, e.g. "Copy / Image Export"), and/or with a search typed.
        case "--settings-topic" when i + 1 < args.Length: settingsGeneral = true; settingsTopic = args[++i]; break;
        case "--settings-search" when i + 1 < args.Length: settingsGeneral = true; settingsSearch = args[++i]; break;
        // brief-wsc: Settings ▸ General's Window Capture group as Windows shows it (EMF offered, and the default).
        case "--capture-as-windows": CircuitRF.Ui.Capture.WindowCaptureSettings.OnWindows = true; break;
        // brief-em3d-145: with CRF_STATE_DIR on a scratch folder, adds this host, sends 3D EM to it, presses Test and waits for the answers.
        case "--settings-host" when i + 1 < args.Length: settingsHost = args[++i]; break;
        case "--settings-solvers": settingsSolvers = true; break;
        case "--kit-missing": kitMissing = true; break;
        case "--settings-technology" when i + 1 < args.Length: settingsTechKit = Path.GetFullPath(args[++i]); break;
        case "--analysis-dialog" when i + 1 < args.Length: analysisDialog = Path.GetFullPath(args[++i]); break;
        case "--em-solves-dialog" when i + 1 < args.Length: emSolvesDialog = Path.GetFullPath(args[++i]); break;
        case "--cell-exists-dialog" when i + 1 < args.Length: cellExistsDialog = args[++i]; break;
        case "--hzn-convert-dialog" when i + 1 < args.Length: hznConvertDialog = args[++i]; break;
        case "--hzn-unsaved-dialog" when i + 1 < args.Length: hznUnsavedDialog = args[++i]; break;
        case "--hertzon" when i + 1 < args.Length: hertzonMode = args[++i]; break;
        case "--hertzon-project" when i + 1 < args.Length: hertzonProject = Path.GetFullPath(args[++i]); break;
        case "--hertzon-design" when i + 1 < args.Length: hertzonDesign = args[++i]; break;
        case "--hzn-convert-folder" when i + 1 < args.Length: hznConvertFolder = Path.GetFullPath(args[++i]); break;
        case "--hzn-convert-name" when i + 1 < args.Length: hznConvertName = args[++i]; break;
        case "--plugins-menu" when i + 1 < args.Length: pluginsMenu = args[++i]; break;
        case "--plugin-trust" when i + 1 < args.Length: pluginTrust = Path.GetFullPath(args[++i]); break;
        case "--settings-plugins" when i + 1 < args.Length: settingsPlugins = args[++i]; break;
        case "--process-kit-dialog" when i + 1 < args.Length: processKitDialog = args[++i]; break;
        case "--analysis-body" when i + 1 < args.Length: analysisBody = args[++i]; break;
        case "--phased-array" when i + 1 < args.Length: phasedArray = Path.GetFullPath(args[++i]); break;
        case "--filter-designer" when i + 1 < args.Length: filterDesigner = args[++i].ToLowerInvariant(); break;
        case "--pcell-designer" when i + 1 < args.Length: pcellDesigner = args[++i]; break;
        case "--fd-busy": fdBusy = true; break;
        case "--fd-em": fdEm = true; break;
        case "--fd-tips": fdTips = true; break;
        case "--fd-left" when i + 1 < args.Length: fdLeft = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--fd-bottom" when i + 1 < args.Length: fdBottom = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--block" when i + 1 < args.Length: paBlock = args[++i]; break;
        case "--pa-color" when i + 1 < args.Length: paColor = args[++i].ToLowerInvariant(); break;
        case "--pa-tab" when i + 1 < args.Length: paTab = args[++i].ToLowerInvariant(); break;
        case "--pa-drag" when i + 1 < args.Length: paDrag = int.Parse(args[++i]); break;
        case "--pa-to" when i + 1 < args.Length: paTo = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--plugin-address-dialog": pluginAddressDialog = true; break;
        case "--plugin-install-progress": pluginInstallProgress = true; break;
        case "--plugin-dialog" when i + 1 < args.Length: pluginDialog = Path.GetFullPath(args[++i]); break;
        case "--plugin-workspace" when i + 1 < args.Length: pluginWorkspace = Path.GetFullPath(args[++i]); break;
        case "--plugin-panel" when i + 1 < args.Length: pluginPanel = Path.GetFullPath(args[++i]); break;
        case "--plugin-state" when i + 1 < args.Length: pluginState = args[++i]; break;
        case "--plugin-set" when i + 1 < args.Length && args[i + 1].Contains('='):
            { string kv = args[++i]; pluginSets[kv[..kv.IndexOf('=')]] = kv[(kv.IndexOf('=') + 1)..]; break; }
        case "--plugin-shift-check": pluginShiftCheck = true; break;
        case "--plugin-tab" when i + 1 < args.Length: pluginTab = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--plugin-drag-marker" when i + 1 < args.Length: pluginDragMarker = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--plugin-drag-handle" when i + 1 < args.Length: pluginDragHandle = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--plugin-action" when i + 1 < args.Length: pluginAction = args[++i]; break;
        case "--plugin-doc" when i + 1 < args.Length: pluginDoc = Path.GetFullPath(args[++i]); break;
        case "--plugin-type" when i + 1 < args.Length: { var kv = args[++i].Split('=', 2); pluginType = (kv[0], kv[1]); break; }
        case "--plugin-drag" when i + 1 < args.Length: pluginDrag = args[++i]; break;
        case "--plugin-window" when i + 1 < args.Length: pluginWindow = args[++i]; break;
        case "--plugin-picture" when i + 1 < args.Length: pluginPicture = Path.GetFullPath(args[++i]); break;   // the layout view shown, as Export… writes it
        case "--plugin-subtab" when i + 1 < args.Length: pluginSubTab = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;   // the tab inside the toolbar tab shown
        case "--plugin-step" when i + 1 < args.Length: pluginStep = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--plugin-image" when i + 1 < args.Length: pluginImage = Path.GetFullPath(args[++i]); break;
        case "--plugin-click" when i + 1 < args.Length:
            { var xy = args[++i].Split(','); pluginClick = (double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture)); break; }
        case "--plugin-dialog-width" when i + 1 < args.Length: pluginDialogWidth = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--em-run-settings" when i + 1 < args.Length: emRunSettings = Path.GetFullPath(args[++i]); break;
        case "--review": reviewRun = true; break;
        case "--component-ports" when i + 1 < args.Length: componentPortsCem = Path.GetFullPath(args[++i]); break;
        case "--solver-geometry": solverGeometry = true; break;
        case "--expand-instance" when i + 1 < args.Length: expandInstances.Add(args[++i]); break;
        case "--planar-mesh" when i + 1 < args.Length: planarMeshCem = Path.GetFullPath(args[++i]); break;
        case "--planar-run" when i + 1 < args.Length: planarRunCem = Path.GetFullPath(args[++i]); break;
        case "--place" when i + 1 < args.Length: place = args[++i]; break;
        // <library>|<folder>: a model library part (a process kit's device or passive) dropped on the layout, as the
        // canvas drops one dragged from the Library palette.
        case "--place-part" when i + 1 < args.Length: placePart = args[++i]; break;
        case "--lock" when i + 1 < args.Length: layerToggles.Add((args[++i], false)); break;
        case "--layer-list": layerList = true; break;
        case "--add-bumps": addBumps = true; break;
        case "--inspector": layoutInspector = true; break;
        case "--section" when i + 1 < args.Length: inspectorSection = args[++i].ToLowerInvariant(); break;
        case "--editor": c3dEditor = true; break;
        case "--edit-text": break;
        case "--dc-op": break;   // with --schematic: View ▸ Show DC Operating Point on, from a DC solve
        case "--push" when i + 1 < args.Length: i++; break;   // with --schematic: pushed into X1, or X1.X3 for two levels
        case "--mesh-plane-panel": break;   // with --c3d-setups --editor: the mesh plane's drop-down, opened as a click does
        case "--untick" when i + 1 < args.Length: c3dUntick.Add(args[++i]); break;
        case "--fc" when i + 1 < args.Length: fc = args[++i]; break;
        case "--c3d-setups" when i + 1 < args.Length: c3dSetups = Path.GetFullPath(args[++i]); break;
        case "--c3d-setup-panel" when i + 1 < args.Length: c3dSetupPanel = Path.GetFullPath(args[++i]); break;
        case "--check-component-ports": componentPortsCheck = true; break;
        case "--build-mesh": buildPlanarMesh = true; break;
        case "--delete-fields" when i + 1 < args.Length: c3dDeleteFields = args[++i]; break;
        case "--c3d-row" when i + 1 < args.Length: c3dRow = args[++i]; break;
        case "--palette" when i + 1 < args.Length: palette = Path.GetFullPath(args[++i]); break;
        case "--csym" when i + 1 < args.Length: csym = Path.GetFullPath(args[++i]); break;
        case "--pick" when i + 1 < args.Length: csymPick = args[++i]; break;
        case "--dark": dark = true; break;
        case "--workspace-window" when i + 1 < args.Length: workspaceWindow = Path.GetFullPath(args[++i]); break;
        case "--figure" when i + 1 < args.Length: figureId = args[++i]; break;
        case "--messages" or "--film-prompt" or "--run-progress" or "--copy-midway" or "--run-buttons": break;
        case "--run-messages" when i + 1 < args.Length: i++; break;
        case "--category" when i + 1 < args.Length: paletteCategory = args[++i]; break;
        case "--search" when i + 1 < args.Length: paletteSearch = args[++i]; break;
        case "--export-picture" when i + 1 < args.Length: exportPicture = Path.GetFullPath(args[++i]); break;
        case "--schematic" when i + 1 < args.Length: schematic = Path.GetFullPath(args[++i]); break;
        case "--select" when i + 1 < args.Length: select = args[++i]; break;
        case "--inspector-width" when i + 1 < args.Length: inspectorWidth = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--dialog": parameterDialog = true; break;
        case "--archive" when i + 1 < args.Length: archive = Path.GetFullPath(args[++i]); break;
        case "--place-instance-3d" when i + 1 < args.Length: placeInstance3d = Path.GetFullPath(args[++i]); break;
        case "--library-press" when i + 1 < args.Length: libraryPress.Add(args[++i]); break;
        case "--manage-libraries" when i + 1 < args.Length: manageLibraries = Path.GetFullPath(args[++i]); break;
        case "--project-tree" when i + 1 < args.Length: projectTree = Path.GetFullPath(args[++i]); break;
        case "--reveal" when i + 1 < args.Length: revealPath = Path.GetFullPath(args[++i]); break;
        case "--filter-open": filterOpen = true; break;
        case "--tree-expand" when i + 1 < args.Length: treeExpand.Add(args[++i]); break;
        case "--tree-newest": treeNewest = true; break;
        case "--tree-menu" when i + 1 < args.Length: treeMenu = args[++i]; break;
        case "--hzn-open" when i + 1 < args.Length: hznOpen = Path.GetFullPath(args[++i]); break;
        case "--hzn-design" when i + 1 < args.Length: hznDesign = args[++i]; break;
        case "--hzn-look": hznLook = true; break;
        case "--c3d-look" when i + 1 < args.Length: c3dLook = Path.GetFullPath(args[++i]); break;
        case "--wbond-wire": wbondWire = true; break;
        case "--wbond-wire-multi": wbondWire = true; wbondWireMulti = true; break;
        case "--wbond-no-plane": wbondNoPlane = true; break;
        case "--hzn-save-dialog" when i + 1 < args.Length: hznSaveDialog = args[++i]; break;
        case "--filter-all-off": filterAllOff = true; break;
        case "--add-vendor-library" when i + 1 < args.Length: addVendorLibrary = Path.GetFullPath(args[++i]); break;
        // brief vendorlib-10: Export to Library's dialog on a cell folder, its Library field set to --export-library.
        case "--export-to-library" when i + 1 < args.Length: exportToLibrary = Path.GetFullPath(args[++i]); break;
        case "--export-library" when i + 1 < args.Length: exportLibrary = Path.GetFullPath(args[++i]); break;
        case "--export-build" when i + 1 < args.Length:
        {
            string spec = args[++i];
            int eq = spec.IndexOf('=');
            if (eq > 0) exportBuilds.Add((spec[..eq], Path.GetFullPath(spec[(eq + 1)..])));
            break;
        }
        // brief vendorlib-16: Compile netlist ticked; "run" also runs the export, so the Builds table is drawn.
        case "--export-protect":
            exportProtect = i + 1 < args.Length && args[i + 1] == "run" ? args[++i] : "tick";
            break;
        // brief vendorlib-19: Protect the model ticked with Encapsulated netlist (preselected); "run" also exports.
        case "--export-encapsulate":
            exportEncapsulate = i + 1 < args.Length && args[i + 1] == "run" ? args[++i] : "tick";
            break;
        // The Protected model section scrolled into view, nothing ticked.
        case "--export-protect-view": exportProtectView = true; break;
        // Compile Verilog-A models ticked.
        case "--export-compile-models": exportCompileModels = true; break;
        case "--import-schematic" when i + 1 < args.Length: importSchematic = Path.GetFullPath(args[++i]); break;
        case "--repoint-question" when i + 1 < args.Length: repointQuestion = args[++i]; break;
        // brief-gdf-2: the gdsfactory views — trust | pick | interpreter | report | prompt | permissions — with the
        // interpreter that has gdsfactory and (for trust/interpreter/report) a kit source tree.
        case "--gdsfactory" when i + 1 < args.Length: gdsfactory = args[++i]; break;
        case "--python" when i + 1 < args.Length: gdsfactoryPython = args[++i]; break;
        case "--kit" when i + 1 < args.Length: gdsfactoryKit = Path.GetFullPath(args[++i]); break;
        case "--cell" when i + 1 < args.Length: gdsfactoryCell = args[++i]; break;
        case "--workspace" when i + 1 < args.Length: gdsfactoryWorkspace = Path.GetFullPath(args[++i]); break;
        case "--scroll-end": scrollEnd = true; break;
        // brief-wsc — Edit ▸ Copy Window's own path (WindowCapture.Record + Build) instead of the docs figures':
        // -o out.svg or out.pdf chooses the format, and the fallback PNG and the outlined SVG are written beside it.
        case "--float-capture" when i + 1 < args.Length: i++; break;
        case "--copy-async": break;
        case "--copy-vector": break;   // with --float-capture: the 3D view's Copy as Vector, and where its report went   // with --float-capture: Edit ▸ Copy Window's own CopyAsync too, and what it said
        case "--window-capture": SnapshotSave.WindowCapture = SnapshotSave.WindowCapture ?? CircuitRF.Ui.Capture.WindowCaptureSettings.Default; break;
        case "--capture-text" when i + 1 < args.Length:
            SnapshotSave.WindowCapture = (SnapshotSave.WindowCapture ?? CircuitRF.Ui.Capture.WindowCaptureSettings.Default)
                with { Text = Enum.Parse<CircuitRF.Ui.Capture.WindowCaptureText>(args[++i], ignoreCase: true) };
            break;
        case "--capture-3d" when i + 1 < args.Length:
            SnapshotSave.WindowCapture = (SnapshotSave.WindowCapture ?? CircuitRF.Ui.Capture.WindowCaptureSettings.Default)
                with { ThreeD = Enum.Parse<CircuitRF.Ui.Capture.WindowCapture3D>(args[++i], ignoreCase: true) };
            break;
        case "--open-expanders": openExpanders = true; break;
        case "--dpd-tab" when i + 1 < args.Length: OpenComboArg.DpdTab = args[++i]; break;
        case "--open-combo" when i + 1 < args.Length: OpenComboArg.Name = args[++i]; break;
        case "--size" when i + 1 < args.Length:
            var wh = args[++i].Split('x');
            width = double.Parse(wh[0]); height = double.Parse(wh[1]);
            sizeGiven = true;
            break;
        case "--click" or "--dclick" or "--drag" or "--drag-hold" or "--key" or "--shot" or "--rclick" or "--menu" or "--submenu" or "--type" or "--button" or "--hover" or "--wait" or "--chars"
            or "--unit" or "--rename-stackup" or "--rename-tech" or "--kit-row" or "--c3d-pick" or "--c3d-pick-add" or "--c3d-boolean-menu" or "--c3d-menu"
            when i + 1 < args.Length:
            steps.Add((args[i], args[++i]));
            break;
        default: cdd = args[i]; break;
    }
}
// A catalogue figure: the same Build and RenderScene call DocGen makes for a {{ui: …}} figure, into -o (an .svg).
if (figureId is not null && output is not null)
{
    SnapshotApp.DocsRemap = true;
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    CircuitRF.Ui.Diagnostics.UiArtworkGenerator.AdvanceFrames = frames => AvaloniaHeadlessPlatform.ForceRenderTimerTick(frames);
    CircuitRF.Ui.Diagnostics.UiArtworkGenerator.HeadlessCapture = true;
    var rows = CircuitRF.Ui.Diagnostics.FigureCatalog.Catalog;
    var row = rows.FirstOrDefault(r => r.Id == figureId);
    if (row.Id is null)
    {
        Console.Error.WriteLine($"no figure '{figureId}'. Figures: {string.Join(", ", rows.Select(r => r.Id))}");
        return 1;
    }
    using var scene = row.Build();
    CircuitRF.Ui.Diagnostics.UiArtworkGenerator.RenderScene(scene, sizeGiven ? (int)width : row.Width, sizeGiven ? (int)height : row.Height,
        dark ? CircuitRF.Render.ColorVariant.Dark : CircuitRF.Render.ColorVariant.Light, output, row.Chrome, row.MustContainPopup);
    Console.WriteLine($"wrote {output} ({row.Caption})");
    return 0;
}
// --float-capture <c3d>: the .c3d's tab torn off, and Copy Window on its floating window (FloatCapture.cs).
if (Array.IndexOf(args, "--float-capture") is int floatAt and >= 0 && floatAt + 1 < args.Length && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return FloatCapture.Run(Path.GetFullPath(args[floatAt + 1]), output, SnapshotSave.WindowCapture ?? CircuitRF.Ui.Capture.WindowCaptureSettings.Default,
                            copyAsync: args.Contains("--copy-async"), copyVector: args.Contains("--copy-vector"));
}
// --impedance-window <clay>: the workspace window with a finding's section under its layout (ImpedanceWindow.cs).
if (Array.IndexOf(args, "--impedance-window") is int reviewAt and >= 0 && reviewAt + 1 < args.Length && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ImpedanceWindow.Run(Path.GetFullPath(args[reviewAt + 1]), output,
        name => Array.IndexOf(args, name) is int at and >= 0 && at + 1 < args.Length ? args[at + 1] : null);
}
// An .svg output: controls that rasterise for live-frame speed draw as geometry, as in a docs figure.
if (output is not null && SnapshotSave.IsSvg(output) && SnapshotSave.WindowCapture is null)
{
    CircuitRF.Ui.Diagnostics.UiArtworkGenerator.HeadlessCapture = true;
    SnapshotApp.DocsRemap = true;
}
if (args.Contains("--film-prompt") && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var prompt = args.Contains("--film-level")
        ? CircuitRF.Ui.Views.Dialogs.ResistorFilmPromptDialog.LevelForm(["Nitride", "Line Marker", "New layer…"], ["Metal1", "TFR Isolation", "GaAs"], "TFR Isolation")
        : new CircuitRF.Ui.Views.Dialogs.ResistorFilmPromptDialog();
    prompt.Show();
    Dispatcher.UIThread.RunJobs();
    prompt.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
// --change-tech <workspace>: the technology picker's rows for that workspace (its own .ctech files, then the process kits it
// references), through the picker's no-layout form, which lists the same choices.
if (args.SkipWhile(a => a != "--change-tech").Skip(1).FirstOrDefault() is { } changeTechWs && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var picker = new CircuitRF.Ui.Views.Dialogs.ChangeTechnologyDialog("Choose the technology this layout is drawn with.", Path.GetFullPath(changeTechWs), []);
    picker.Show();
    Dispatcher.UIThread.RunJobs();
    picker.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
if ((ipc2581Steps ?? ipc2581Report) is { } ipcFile && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ipc2581Steps is not null ? ShowIpc2581Steps(ipcFile, output) : ShowIpc2581Report(ipcFile, output, sizeGiven ? width : 760, sizeGiven ? height : 420);
}
if (args.SkipWhile(a => a != "--footprint-picker").Skip(1).FirstOrDefault() is { } pickerRow && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var picker = new CircuitRF.Ui.Views.Dialogs.FootprintPickerDialog();
    picker.Show();
    Dispatcher.UIThread.RunJobs();
    var list = picker.FindControl<ListBox>("CaseList")!;
    list.SelectedItem = list.Items.Cast<string>().FirstOrDefault(r => r.StartsWith(pickerRow, StringComparison.OrdinalIgnoreCase)) ?? list.SelectedItem;
    for (int k = 0; k < 5; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); picker.UpdateLayout(); }
    picker.CaptureRenderedFrame()!.Save(output);
    return 0;
}
if (args.SkipWhile(a => a != "--run-messages").Skip(1).FirstOrDefault() is { } runMessagesCsch && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ShowRunMessages(Path.GetFullPath(runMessagesCsch), output, sizeGiven ? width : 900, sizeGiven ? height : 320);
}
if (args.Contains("--run-progress") && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } darkApp) darkApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ShowRunProgress(output, sizeGiven ? width : 700, sizeGiven ? height : 160);
}
if (args.Contains("--messages") && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } darkApp) darkApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    if (args.Contains("--run-buttons")) return ShowRunButtons(output, sizeGiven ? width : 860, sizeGiven ? height : 330);
    return ShowMessagesPanel(output, sizeGiven ? width : 700, sizeGiven ? height : 260);
}
if (dxfMappingDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ShowDxfMappingDialog(dxfMappingDialog, dxfMappingTech ?? "pcb-2layer_RO4350B_20mil_1oz", dxfMappingMap, output, width, height, sizeGiven);
}
if (readme is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } darkApp) darkApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ShowReadme(readme, output, sizeGiven ? width : 1000, sizeGiven ? height : 1400);
}
if (pictureChooser is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var read = CircuitRF.Design.PictureData.PictureDataReader.ReadFile(pictureChooser);
    if (read.Refusal is not null) { Console.WriteLine(read.Refusal); return 1; }
    var chooser = new CircuitRF.Ui.Views.Dialogs.PictureChooserDialog(read.Pictures);
    chooser.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); chooser.UpdateLayout(); }
    chooser.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}

if (planarMemoryDialog && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ShowPlanarMemoryDialog(output, args.Contains("--accelerated"), args.Contains("--otherwise"));
}
if (gltfExportDialog && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return GltfExportSnapshot.Show(output);
}
if (hznExportDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return HznExportSnapshot.Show(hznExportDialog, hznInto, hznName, output);
}
if (pluginInstanceMenu is { } menuState && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return PluginInstanceMenuSnapshot.Show(menuState, output);
}
if (unsavedSetupDialog && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var dialog = new CircuitRF.Ui.Views.Dialogs.SaveChangesDialog(
        args.Contains("--run") ? WorkspaceViewModel.UnsavedRunText(["Amp_pkg.clay", "Amp_line.clay"]) : "'Setup.cem' has unsaved changes, and a 3D view takes its ports from the setup as saved. Save them first?",
        dontSaveLabel: "Use Saved", title: "Unsaved EM Setup");
    dialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    dialog.CaptureRenderedFrame()!.Save(output);
    return 0;
}
// --em-run-settings <file.cemr>: brief-cosim-pattern-2 R-cp2-6 — the settings a saved EM result was made with, what differs from its setup marked.
if (emRunSettings is { } runSettingsRecord && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var settingsDialog = CircuitRF.Ui.Views.Dialogs.EmRunSettingsDialog.Build(runSettingsRecord);
    settingsDialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); settingsDialog.UpdateLayout(); }
    settingsDialog.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
// --cell-exists-dialog <workspace>/<cell>: brief-isc-1 — the question Create now asks when the cell it would make exists.
if (cellExistsDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    string full = Path.GetFullPath(cellExistsDialog);
    // a folder of cells asks as Place does, once for all of them
    int inFolder = File.Exists(Path.Combine(full, ".ccell")) || !Directory.Exists(full) ? 0 : Directory.GetDirectories(full).Length;
    var dialog = inFolder == 0 ? CircuitRF.Ui.Views.Dialogs.CellExistsDialog.Build(Path.GetDirectoryName(full)!, Path.GetFileName(full), _ => { })
        : CircuitRF.Ui.Views.Dialogs.CellExistsDialog.Build(Path.GetDirectoryName(full)!, Path.GetFileName(full), _ => { }, "Place in Workspace",
            CircuitRF.Ui.Views.Dialogs.CellExistsDialog.FolderQuestion(inFolder, true), $"{Path.GetFileName(full)} already exists");
    dialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    dialog.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
// --hertzon <run-dialog|progress|mismatch> [--hertzon-project <file.hzn>] [--hertzon-design <name>]: HZN-8 — Run in Hertzon (SnapshotHertzon.cs).
if (hertzonMode is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } hertzonApp) hertzonApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return SnapshotHertzon.Run(hertzonMode, hertzonProject, hertzonDesign, output, sizeGiven ? width : 0, sizeGiven ? height : 0);
}
// --hzn-convert-dialog <design> [--hzn-convert-folder <dir>] [--hzn-convert-name <cell>]: HZN-6 — Convert to .c3d….
if (hznConvertDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } hznApp) hznApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    var dialog = CircuitRF.Ui.Views.Dialogs.HznConvertDialog.Build(hznConvertDialog, hznConvertFolder ?? Directory.GetCurrentDirectory(), _ => { }, hznConvertName);
    dialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    dialog.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
// --hzn-unsaved-dialog <Run Anyway|Convert Anyway> [--hzn-design <name>] [--hzn-open <file.hzn>]: the question before Run in Hertzon or Convert reads a file whose open design has unsaved edits.
if (hznUnsavedDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } unsavedApp) unsavedApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    var unsaved = CircuitRF.Ui.ViewModels.WorkspaceViewModel.HznUnsavedDialog(hznDesign ?? "Line", hznOpen ?? "microstrip-line.hzn", hznUnsavedDialog);
    unsaved.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); unsaved.UpdateLayout(); }
    unsaved.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
// --hzn-save-dialog changed|refused --hzn-open <project.hzn> --hzn-design <name>: HZN-5 — a save that was refused.
if (hznSaveDialog is not null && hznOpen is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } saveApp) saveApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return HznSaveSnapshot.Show(hznSaveDialog, hznOpen, hznDesign ?? throw new InvalidOperationException("--hzn-save-dialog needs --hzn-design"), output);
}
// brief-plg-2 — a panel plugin's window, with the plugin running (PluginPanelSnapshot).
if (pluginPanel is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } panelApp) panelApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return PluginPanelSnapshot.Run(pluginPanel, pluginState ?? "idle", pluginSets, pluginWorkspace, pluginShiftCheck,
                                   sizeGiven ? width : null, sizeGiven ? height : null, output, pluginTab, pluginDragMarker, pluginDragHandle, pluginAction,
                                   pluginDoc, pluginStep, pluginWindow, pluginType, pluginDrag, pluginSubTab, pluginPicture);
}
// brief-plg-3 — a plugin's image view, in a one-view panel scripted here (--plugin-image <png|svg> [--plugin-click fx,fy]).
if (pluginImage is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } imgApp) imgApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return PluginPanelSnapshot.RunImage(pluginImage, sizeGiven ? width : null, sizeGiven ? height : null, output, pluginClick);
}
// The Filter Designer window (--filter-designer any|mlad|mcrc|mcla [--fd-busy] [--fd-em] [--fd-tips] [--fd-left px] [--fd-bottom px]).
if (filterDesigner is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } fdApp) fdApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return FilterDesignerSnapshot.Run(filterDesigner, fdBusy, fdEm, fdLeft, fdBottom, output, sizeGiven ? width : 1100, sizeGiven ? height : 780, fdTips);
}
// brief-pcd-8 — the PCell Designer window on a designed cell (--pcell-designer <cell folder>).
if (pcellDesigner is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } pcdApp) pcdApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return PCellDesignerSnapshot.Run(pcellDesigner, output, sizeGiven ? width : 1200, sizeGiven ? height : 800);
}
// brief-paa-9 — the Phased Array tool window on one array of a .cnl bench (--phased-array bench.cnl).
if (phasedArray is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } paApp) paApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return PhasedArraySnapshot.Run(phasedArray, paBlock, paColor, paTab, paDrag, paTo, output, sizeGiven ? width : 1320, sizeGiven ? height : 900);
}
// LP-1 — a loadpull or pursuit analysis body, Advanced section open (--analysis-body lp|lpp).
if (analysisBody is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } bodyApp) bodyApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return AnalysisBodySnapshot.Run(analysisBody, output, sizeGiven ? width : 520, sizeGiven ? height : 900);
}
// brief-pk-2 — File ▸ New ▸ Process Kit (--process-kit-dialog new) and New Workspace with a kit chosen
// (--process-kit-dialog workspace <kit folder>, the folder passed as the next argument).
if (processKitDialog is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } pkApp) pkApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ProcessKitDialogSnapshot.Run(processKitDialog, output);
}
// brief-plg-6 — Settings ▸ Plugins (--settings-plugins empty|full|outside|policy|dialog), the install-from-a-link dialog
// (--plugin-address-dialog) and an install in progress (--plugin-install-progress). Nothing is fetched.
if ((settingsPlugins is not null || pluginAddressDialog || pluginInstallProgress) && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } plg6App) plg6App.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return settingsPlugins is { } scenario ? PluginsSettingsSnapshot.Tab(scenario, output, sizeGiven ? width : 790, sizeGiven ? height : 700)
         : pluginAddressDialog ? PluginsSettingsSnapshot.AddressDialog(output)
         : PluginsSettingsSnapshot.InstallProgress(output);
}
// brief-plg-1 — Tools ▸ Plugins (--plugins-menu <folder of plugin folders> | none), the permission prompt
// (--plugin-trust <plugin folder>) and an action plugin's parameter dialog (--plugin-dialog <plugin folder>
// [--plugin-workspace <dir>] for its pickers). Nothing is started: each reads manifests only.
if ((pluginsMenu ?? pluginTrust ?? pluginDialog) is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } plgApp) plgApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    Window shown;
    if (pluginsMenu is not null)
    {
        var linked = pluginsMenu == "none" ? [] : Directory.GetDirectories(Path.GetFullPath(pluginsMenu)).Order().ToList();
        var entries = CircuitRF.Design.Plugins.PluginCatalog.Discover(new CircuitRF.Design.Plugins.PluginCatalogSources(null, linked));
        // The submenu as it drops down: its own rows, and beside them the first group's rows, each in the presenter a
        // real menu draws (a popup is a separate top level and does not land in a window capture).
        var plugins = new MenuItem { Header = "Plugins" };
        CircuitRF.Ui.Plugins.PluginsMenu.Fill(plugins, entries, _ => { });
        var columns = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8) };
        static Control Column(System.Collections.IEnumerable items) => new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = Avalonia.Media.Brushes.Gray, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Child = new MenuFlyoutPresenter { ItemsSource = items.Cast<object>().ToList() },
        };
        var top = plugins.Items.Cast<object>().ToList();
        plugins.Items.Clear();
        columns.Children.Add(Column(top));
        foreach (var group in top.OfType<MenuItem>().Where(m => m.Items.Count > 0).ToList())
        {
            var rows = group.Items.Cast<object>().ToList();
            group.Items.Clear();
            group.Items.Add(new MenuItem { Header = "…" });
            columns.Children.Add(Column(rows));
        }
        shown = new Window { Width = 640, Height = 160, Content = columns };
        shown.Bind(Window.BackgroundProperty, shown.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
    }
    else if (pluginTrust is not null)
        shown = CircuitRF.Ui.Plugins.PluginTrustDialog.Build(CircuitRF.Design.Plugins.PluginCatalog.Read(pluginTrust, CircuitRF.Design.Plugins.PluginSource.Linked), _ => { });
    // a plugin whose documents have several types: what New asks
    else if (CircuitRF.Design.Plugins.PluginCatalog.Read(pluginDialog!, CircuitRF.Design.Plugins.PluginSource.Linked).Manifest is { TypeParam: not null } typed)
        shown = CircuitRF.Ui.Plugins.PluginTypeDialog.Build(typed, _ => { });
    else
        shown = CircuitRF.Ui.Plugins.PluginActionDialog.Build(
            CircuitRF.Design.Plugins.PluginCatalog.Read(pluginDialog!, CircuitRF.Design.Plugins.PluginSource.Linked), pluginWorkspace,
            (_, _, _, _) => Task.FromResult(new CircuitRF.Ui.Plugins.PluginRunAnswer(false, [])), pluginDialogWidth);
    shown.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); shown.UpdateLayout(); }
    shown.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    return 0;
}
if ((analysisDialog ?? emSolvesDialog) is { } sdl6Csch && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return analysisDialog is not null ? ShowAnalysisDialog(sdl6Csch, select, output, sizeGiven ? height : null, scrollEnd, openExpanders) : ShowEmSolvesDialog(sdl6Csch, output);
}
// --settings-solvers: the real Solvers tab, on whatever CRF_STATE_DIR holds (so a scratch install shows its own row).
if (settingsSolvers && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } solverApp) solverApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ShowSettingsSolvers(output, sizeGiven ? width : 820, sizeGiven ? height : 1000);
}
// --settings-technology <kit folder>: Settings ▸ Technology on a throwaway state directory, the kit added through its own
// Add Process Kit path, then the New Workspace dialog's Technology rows printed.
if (settingsTechKit is not null && output is not null)
{
    Environment.SetEnvironmentVariable("CRF_STATE_DIR", Path.Combine(Path.GetTempPath(), "crf-tech-" + Guid.NewGuid().ToString("N")[..8]));
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    var techView = new CircuitRF.Ui.Views.Dialogs.TechnologySettingsView();
    var techWindow = new Window { Width = sizeGiven ? width : 820, Height = sizeGiven ? height : 520, Content = techView, Padding = new Thickness(16) };
    techWindow.Show();
    void SettleTech() { for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); techWindow.UpdateLayout(); } }
    SettleTech();
    techView.AddKit(settingsTechKit);
    if (kitMissing)
    {
        foreach (string link in Directory.GetFiles(CircuitRF.Design.Layout.TechnologyCatalog.UserDirectory, "*.ckit"))
            File.WriteAllText(link, "{\"ProcessKit\": \"/kits/moved/kit\"}");
        techView.Load();
    }
    SettleTech();
    techWindow.CaptureRenderedFrame()!.Save(output);
    Console.WriteLine($"wrote {output}");
    var nw = new CircuitRF.Ui.Views.Dialogs.NewWorkspaceDialog(Path.GetTempPath());
    var combo = nw.FindControl<ComboBox>("TechCombo")!;
    Console.WriteLine("New Workspace Technology: " + string.Join(" | ", combo.Items.OfType<CircuitRF.Ui.Views.Dialogs.NewWorkspaceTechItem>()
        .Select(i => i.DisplayName + (i.KitDir is null ? "" : $" [kit {i.KitDir}]"))));
    return 0;
}
if (settingsGeneral && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } darkApp) darkApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ShowSettingsGeneral(output, sizeGiven ? width : 0, sizeGiven ? height : 0, settingsTopic, settingsSearch, settingsHost);
}
if (drcPanel is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ShowDrcPanel(drcPanel, output, sizeGiven ? width : 420, sizeGiven ? height : 760);
}
if (reviewPanel is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return ShowReviewPanel(reviewPanel, output, sizeGiven ? width : 420, sizeGiven ? height : 760);
}
if (tabMenu is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    return TabMenuSnapshot.Show(tabMenu, output, sizeGiven ? width : 360, sizeGiven ? height : 520);
}
if (netsPanel is not null && output is not null)
{
    AppBuilder.Configure<SnapshotApp>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();
    if (dark && Application.Current is { } netsApp) netsApp.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    return ShowSeededNetsPanel(netsPanel, output, sizeGiven ? width : 320, sizeGiven ? height : 460);
}
bool vendorMode = placeInstance3d is not null || projectTree is not null || palette is not null || schematic is not null || archive is not null || manageLibraries is not null || addVendorLibrary is not null || exportToLibrary is not null || importSchematic is not null || gdsfactory is not null || csym is not null || repointQuestion is not null;
if ((cdd is null && c3dSetups is null && c3dLook is null && !wbondWire && hznOpen is null && c3dSetupPanel is null && signal.Count == 0 && chainFile is null && snp is null && filterForm is null && symbolPin is null && (lineCalc ?? lineCalcInstance) is null && !standalone && tuning is null && optimizer is null && yieldCsch is null && clay is null && cem is null && ctech is null && cmc is null && image is null && exportData is null && !vendorMode) || output is null || view is not ("canvas" or "inspector" or "display" or "display-properties" or "control-inspector" or "axes-limits" or "axes-labels"))
{
    Console.Error.WriteLine("usage: UiSnapshot <file.cdd> -o <out.png> [--view canvas|inspector|display|display-properties] [--plot n] [--size WxH] "
                          + "[--results <dir>] [--click x,y] [--drag x0,y0:x1,y1] [--key <Key>] [--shot <png>] ...\n"
                          + "       UiSnapshot --signal \"<carrier>\" ... -o <out.png> [--tab n] [--fc <expr>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --snp <file.sNp> -o <out.png> [--size WxH] [steps]\n"
                          + "       UiSnapshot --filter <Lowpass|Highpass|Bandpass|Bandstop> -o <out.png> [--size WxH] [steps]\n"
                          + "       UiSnapshot --standalone [--iq <file>] -o <out.png> [--tab n] [--size WxH] [steps]\n"
                          + "       UiSnapshot --tuning <file.csch> -o <out.png> [--size WxH] [steps]\n"
                          + "       UiSnapshot --optimizer <file.csch> -o <out.png> [--optimize | --optimize-for <seconds>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --yield <file.csch> -o <out.png> [--mode sensitivity|…] [--run] [--by entry|port|instance] [--select <key>] [--expand <label>] [--exclude <instance>]... [--snp-off] [--size WxH] [steps]\n"
                          + "       UiSnapshot --clay <file.clay> -o <out.png> [--hide <layer>] [--lock <layer>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --cem <file.cem> -o <out.png> [--size WxH] [steps]\n"
                          + "       UiSnapshot --c3d-setup-panel <file.c3d> -o <out.png> [--check-component-ports] [--size WxH] [steps]\n"
                          + "       UiSnapshot --ctech <file.ctech> -o <out.png> [--tab n] [--unit <unit>] [--rename-stackup old=new] [--rename-tech <name>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --cmc <file.cmc|new:|new:Passive|new:Active|new:Diode> -o <out.png> [--import <data>] [--step <name>] [--run <key>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --export-data <results dir> -o <out.png> [--button <format label>] [--size WxH] [steps]\n"
                          + "       UiSnapshot --image <picture> -o <out.png> [--tech <file.ctech>] [--digitise] [--make-schematic] [--scale-points x0,y0,x1,y1=<len>] [--strip-geometry] [--size WxH] [steps]");
    return 2;
}

AppBuilder.Configure<SnapshotApp>()
    .UseSkia()
    // UseHeadlessDrawing = false is load-bearing: the default stubs drawing out and every frame is blank.
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

Window host;
PaletteTool? paletteTool = null;
CircuitRF.Ui.Recognition.ImageSourceViewModel? imageVm = null;
TuningTool? tuningTool = null;
ParameterEditorViewModel? parameterEditor = null;
OptimizerTool? optimizerTool = null;
LayoutCanvas? layoutCanvas = null;
LayoutEditorViewModel? layoutVm = null;
TechEditorViewModel? techVm = null;
SymbolPrimitiveInspectorViewModel? csymInspector = null;
CircuitRF.Design.Symbol.SymbolPrimitive? csymPicked = null;
if (dark && Application.Current is { } app)
{
    app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    CircuitRF.Render.ThemeService.CurrentVariant = CircuitRF.Render.ColorVariant.Dark;   // App keeps the two in step
}
if (vendorMode)
{
    host = VendorView();
    host.Show();
    Pump();
    if (manageLibraries is not null) OpenManageLibraries(manageLibraries);
    if (addVendorLibrary is not null) OpenAddVendorLibrary(addVendorLibrary);
    if (exportToLibrary is not null) OpenExportToLibrary(exportToLibrary, exportLibrary);
    if (importSchematic is not null) OpenImportSchematic(importSchematic);
    if (repointQuestion is not null)
    {
        CircuitRF.Ui.Views.Dialogs.RepointCopyDialog.Build(repointQuestion, repointQuestion + "_2", 3, c => Console.WriteLine($"answer: {c}")).Show(host);
        Pump();
    }
    if (gdsfactory is not null && !OpenGdsfactory(gdsfactory)) return 2;
    if (projectTreeTool is { } treeTool)
    {
        if (filterAllOff) treeTool.FilterState.AllOn = false;
        if (revealPath is not null)
        {
            Console.WriteLine($"reveal {revealPath}: {(treeTool.Reveal(revealPath) ? "selected " + treeTool.SelectedItem?.RelativePath : "not listed")}");
            for (int k = 0; k < 6; k++) { Pump(); Thread.Sleep(10); }
            Console.WriteLine($"focus {host.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"}");
        }
        if (treeExpand.Count > 0 || treeMenu is not null) SnapshotHzn.PrepareTree(treeTool, host, treeExpand, treeMenu, Pump);
        if (filterOpen && host.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Flyout is not null
                && ToolTip.GetTip(b) as string == "Filter categories") is { } filterButton)
        {
            filterButton.Flyout!.ShowAt(filterButton);
            Pump();
        }
    }
}
else if (hznOpen is not null)
{
    host = SnapshotHzn.Open(hznOpen, hznDesign ?? throw new InvalidOperationException("--hzn-open needs --hzn-design"),
                            sizeGiven ? width : 1100, sizeGiven ? height : 700, hznLook);
    host.Show();
    Pump();
}
else if (workspaceWindow is not null)
{
    // The workspace window itself on a .cws, with the .cdd (if one was given) in front: for a picture of a panel where
    // the user has it. CRF_STATE_DIR keeps the run off this computer's own settings and recent list.
    var shell = new CircuitRF.Ui.ViewModels.WorkspaceViewModel();
    host = new CircuitRF.Ui.Views.WorkspaceWindow { DataContext = shell };
    host.Width = sizeGiven ? width : 1440;
    host.Height = sizeGiven ? height : 900;
    host.Show();
    Pump();
    Task opening = shell.OpenWorkspacePathAsync(workspaceWindow);
    for (var clock = System.Diagnostics.Stopwatch.StartNew(); !opening.IsCompleted && clock.Elapsed.TotalSeconds < 30; Thread.Sleep(5)) Pump();
    if (!opening.IsCompleted) { Console.Error.WriteLine($"--workspace-window: {workspaceWindow} did not open in 30 s"); return 2; }
    opening.GetAwaiter().GetResult();
    Pump();
    if (cdd is not null) shell.OpenDataDisplayDocument(Path.GetFullPath(cdd));
    for (int k = 0; k < 40; k++) { Pump(); Thread.Sleep(10); }
}
else if (wbondWire)
{
    const long mil = 25_400;
    var wbDesign = new CircuitRF.WBond.WBondDesign();
    wbDesign.GroundPlane.Enabled = !wbondNoPlane;
    var wbWire = CircuitRF.WBond.LoopShape.CreateSeedWire(new CircuitRF.WBond.Point3(0, 0, 0), new CircuitRF.WBond.Point3(60 * mil, 0, 4 * mil),
                                                          diameterNm: mil, material: "Gold", loopHeightNm: 10 * mil);
    wbWire.StartPad = new CircuitRF.WBond.PadBond("U1/BP1", 0, 0);
    wbDesign.Arrays.Add(new CircuitRF.WBond.WireArray { Name = "RF", Wires = [wbWire] });
    if (wbondWireMulti)
    {
        var second = CircuitRF.WBond.LoopShape.CreateSeedWire(new CircuitRF.WBond.Point3(0, 8 * mil, 0), new CircuitRF.WBond.Point3(60 * mil, 8 * mil, 4 * mil),
                                                              diameterNm: mil, material: "Gold", loopHeightNm: 10 * mil);
        second.Locked = true;
        wbDesign.Arrays[0].Wires.Add(second);
    }
    var wbVm = new CircuitRF.Ui.WBond.WBondViewModel(wbDesign)
    {
        Selection = new CircuitRF.WBond.WireSelection { Wires = wbondWireMulti ? [0, 1] : [0] },
    };
    var wbPanel = new CircuitRF.Ui.WBond.WBondWirePropertiesViewModel();
    wbPanel.SetContext(wbVm);
    host = new Window
    {
        Width = sizeGiven ? width : 320, Height = sizeGiven ? height : 560,
        Content = new CircuitRF.Ui.Views.Properties.WBondWirePropertiesView { DataContext = wbPanel },
    };
    host.Show();
    Pump();
}
else if (c3dLook is not null)
{
    var lookVm = new CircuitRF.Ui.ThreeD.C3dEditorViewModel(c3dLook, CircuitRF.Design.ThreeD.C3dPersistence.LoadFromFile(c3dLook),
        CircuitRF.Ui.Viewer3D.Viewer3DBackends.Create, () => null, a => Dispatcher.UIThread.Post(a));
    host = new Window
    {
        Width = sizeGiven ? width : 360, Height = sizeGiven ? height : 900,
        Content = new CircuitRF.Ui.Views.ThreeD.LookPanel { DataContext = lookVm.LookPanel },
    };
    host.Show();
    Pump();
}
else if (c3dSetups is not null)
{
    // The 3D view's setup list (the Analyses panel's cards) and its Properties panel on one editor view model, results read
    // from the workspace's results/ folder as WorkspaceViewModel.EmResultsRoot gives them.
    string? c3dCws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(c3dSetups));
    // What the editor posts goes to a real Messages panel as well, drawn to <out>.messages.png.
    var c3dMessages = new MessagesTool();
    var c3dVm = new CircuitRF.Ui.ThreeD.C3dEditorViewModel(c3dSetups, CircuitRF.Design.ThreeD.C3dPersistence.LoadFromFile(c3dSetups),
        CircuitRF.Ui.Viewer3D.Viewer3DBackends.Create, () => c3dCws, a => Dispatcher.UIThread.Post(a))
    {
        ResultsRootProvider = c3dCws is null ? null : () => Path.Combine(Path.GetDirectoryName(c3dCws)!, "results"),
        PostMessage = (text, warning) =>
        {
            Console.WriteLine($"{(warning ? "warning" : "info")}: {text}");
            c3dMessages.Post(warning ? MessageLevel.Warning : MessageLevel.Info, text);
        },
        PostError = text => { Console.WriteLine($"error: {text}"); c3dMessages.Post(MessageLevel.Error, text); },
    };
    bool portsChecked = false;
    c3dVm.LayoutPortsChecked += () => portsChecked = true;
    c3dVm.RestoreActiveSetup(null);
    c3dShown = c3dVm;
    c3dVm.Viewer.Resized(400, 300);
    c3dVm.Viewer.Session.EnsureBackend();
    c3dVm.Start();
    var c3dWait = System.Diagnostics.Stopwatch.StartNew();
    while (c3dVm.AdoptedGeneration != c3dVm.Viewer.Source.Requested && c3dWait.Elapsed < TimeSpan.FromMinutes(1)) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    c3dVm.RunFinished();
    foreach (var card in c3dVm.SetupItems)
        Console.WriteLine($"setup {card.Name}: run folder {c3dVm.SavedFieldsRunDirectory(card.Name) ?? "none"}, saved fields {(c3dVm.HasSavedFields(card.Name) ? "yes" : "no")}");
    if (c3dDeleteFields is not null)
    {
        string scratch = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output!))!, "trash");
        c3dVm.MoveToTrash = d => { Directory.CreateDirectory(scratch); Directory.Move(d, Path.Combine(scratch, Guid.NewGuid().ToString("N"))); return null; };
        Console.WriteLine(c3dVm.DeleteSavedFields(c3dDeleteFields)?.Sentence ?? c3dVm.StatusMessage);
    }
    foreach (string name in c3dUntick)
        (c3dVm.Tree.SelectMany(g => g.Items).FirstOrDefault(t => t.Name == name)
            ?? throw new InvalidOperationException($"--untick: no tree row named '{name}'")).IsVisible = false;
    if (c3dRow is not null)
    {
        static IEnumerable<CircuitRF.Ui.ThreeD.C3dTreeItem> Walk(CircuitRF.Ui.ThreeD.C3dTreeItem t) => t.Children.SelectMany(Walk).Prepend(t);
        c3dVm.SelectedTreeItem = c3dVm.Tree.SelectMany(g => g.Items).SelectMany(Walk).FirstOrDefault(t => t.Name == c3dRow)
                                 ?? throw new InvalidOperationException($"--c3d-row: no tree row named '{c3dRow}'; the rows are " +
                                        string.Join(", ", c3dVm.Tree.SelectMany(g => g.Items).SelectMany(Walk).Select(t => $"'{t.Name}'")));
    }
    for (int k = 0; k < 100; k++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    // brief-port-width-planar-and-c3d R-pw1-4 — the placed layouts' ports are checked off the UI thread after adoption.
    for (var w = System.Diagnostics.Stopwatch.StartNew(); !portsChecked && c3dVm.Document.Ports.Count > 0 &&
                                                         w.Elapsed < TimeSpan.FromSeconds(30);)
    { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    if (output is not null && c3dMessages.Messages.Count > 0)
    {
        string messagesPng = Path.ChangeExtension(output, ".messages.png");
        var mw = new Window { Width = 900, Height = 200, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = c3dMessages } };
        mw.Show();
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); mw.UpdateLayout(); }
        mw.CaptureRenderedFrame()!.Save(messagesPng);
        Console.WriteLine($"wrote {messagesPng}");
    }
    c3dVm.Properties.Reload();
    var c3dPanel = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
    var cards = new CircuitRF.Ui.Views.ThreeD.C3dSetupAnalysesView { DataContext = c3dVm };
    var props = new CircuitRF.Ui.Views.ThreeD.C3dPropertiesView { DataContext = c3dVm.Properties };
    Grid.SetColumn(props, 1);
    c3dPanel.Children.Add(cards);
    c3dPanel.Children.Add(props);
    // --editor: the whole 3D editor view (toolbar, Object Tree, canvas) instead of the cards and Properties panel.
    Control c3dContent = c3dEditor
        ? new CircuitRF.Ui.Views.ThreeD.C3dEditorView { DataContext = new CircuitRF.Ui.ThreeD.C3dEditorDocument(c3dVm) }
        : c3dPanel;
    host = new Window { Width = sizeGiven ? width : 900, Height = sizeGiven ? height : 700, Content = c3dContent };
    host.Show();
    Pump();
    if (args.Contains("--mesh-plane-panel") && c3dContent is CircuitRF.Ui.Views.ThreeD.C3dEditorView c3dEditorView)
    {
        var planeButton = c3dEditorView.FindControl<Button>("MeshPlaneButton")!;
        Console.WriteLine($"mesh available: {c3dVm.Viewer.CanShowMesh}");
        planeButton.Flyout!.ShowAt(planeButton);
        for (var w = System.Diagnostics.Stopwatch.StartNew(); w.Elapsed < TimeSpan.FromSeconds(8) && !c3dVm.Viewer.MeshText.StartsWith("Mesh:", StringComparison.Ordinal);)
        { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Console.WriteLine($"mesh plane on: {c3dVm.Viewer.MeshPlaneEnabled}, mesh shown: {c3dVm.Viewer.ShowMesh}; {c3dVm.Viewer.MeshText}");
        Pump();
    }
    if (c3dVm.FieldPlot(c3dRow ?? "") is { } shownPlot) Console.WriteLine($"plot {shownPlot.Name}: {c3dVm.FieldPlotProblem(shownPlot) ?? "draws"}");
}
else if (clay is not null)
{
    // The layout editor as the workspace opens a path-backed layout: the view model on the file, its technology
    // resolved from the document's TechRef, the layer list's own rows for hide and lock, the real LayoutEditorView.
    var model = LayoutPersistence.LoadFromFile(clay);
    if (placePart is not null
        && CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(clay)!) is { } partWs)
    {
        // The workspace's kit generators, found as opening the workspace finds them (a process kit referenced by its .cws).
        CircuitRF.Design.Layout.PCells.PCellRegistry.AddResolver(new CircuitRF.Design.Layout.PCells.Wire.PCellWorkerResolver(partWs,
            report: m => Console.WriteLine($"[pcell] {m}"),
            trust: _ => CircuitRF.Design.Layout.PCells.Wire.PCellTrustDecision.Allowed));
    }
    layoutVm = new LayoutEditorViewModel(model, clay, new ConsoleSink());
    var (resolution, _) = TechnologyResolver.ResolveForDocument(model.TechRef, clay, null, new TechnologyCache());
    layoutVm.ResolveTechAt = (techRef, dir) => TechnologyResolver.ResolveForDocument(techRef, Path.Combine(dir, "x.clay"), null, new TechnologyCache()).Resolution;
    layoutVm.Technology = resolution.Tech;   // ApplyTechResolution is internal; TechRefFrom falls back to the stored TechRef
    layoutVm.OpenCreatedLayout = p => { Console.WriteLine($"opens {p}"); return Task.CompletedTask; };
    layoutVm.ShowLayerList = layerList;
    if (planesOf is not null)
    {
        var tech = resolution.Tech;
        var planesVm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel(planesOf, CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(planesOf))
        {
            ResolveLayout = _ => new CircuitRF.Design.Layout.Em.EmLayoutSource(clay, model, tech, model.DbuPerMicron),
        };
        planesVm.Refresh();
        while (!planesVm.WhenRefreshed.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Dispatcher.UIThread.RunJobs();
        layoutVm.ShiftedPlanes = planesVm.ShiftedPlanes;
        foreach (var q in planesVm.ShiftedPlanes) Console.WriteLine($"port {q.Port} plane ({q.A.X * 1e3:0.###}, {q.A.Y * 1e3:0.###})-({q.B.X * 1e3:0.###}, {q.B.Y * 1e3:0.###}) mm");
    }
    CircuitRF.Ui.WBond.WBondCellAttach.TryAttach(layoutVm, clay, Console.WriteLine);   // the cell's bond wires, as opening the layout brings them
    bool hideAll = false;
    foreach (var (name, hide) in layerToggles)
    {
        // The Ports row (brief-dfr33-1) governs every port label whatever its layer; it is not one of LayerRows.
        if (name == "Ports")
        {
            if (hide) layoutVm.PortsVisible = false; else layoutVm.PortsSelectable = false;
            continue;
        }
        if (hide && name is "Chips" or "Bond wires" or "all")
        {
            if (name == "Chips") layoutVm.ChipsVisible = false;
            else if (name == "Bond wires") layoutVm.WiresVisible = false;
            else hideAll = true;   // the eye above the list, once a frame has said what the layout holds
            continue;
        }
        var row = layoutVm.LayerRows.FirstOrDefault(r => r.Name == name);
        if (row is null)
        {
            Console.Error.WriteLine($"no layer '{name}'; the layer list has: {string.Join(", ", layoutVm.LayerRows.Select(r => r.Name))}");
            return 2;
        }
        if (hide) row.Visible = false; else row.Selectable = false;
    }
    var layoutDoc = new LayoutDocument(Path.GetFileName(clay), layoutVm, clay);
    Control layoutContent = new LayoutEditorView { DataContext = layoutDoc };
    if (layoutInspector)
    {
        // The Properties Inspector beside the canvas, on the editor's own selection, as the shell docks it.
        var props = new LayoutShapePropertiesViewModel();
        props.SetContext(layoutVm);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,300") };
        grid.Children.Add(layoutContent);
        var inspector = new CircuitRF.Ui.Views.Properties.LayoutShapePropertiesView { DataContext = props };
        layoutDoc.ShapePropertiesRequested += props.RequestCoordinateFocus;   // a double-click on a shape, as the shell routes it
        Grid.SetColumn(inspector, 1);
        grid.Children.Add(inspector);
        layoutContent = grid;
    }
    host = new Window { Width = width, Height = height, Content = layoutContent };
    host.Show();
    Pump();
    layoutCanvas = host.GetVisualDescendants().OfType<LayoutCanvas>().First();
    if (hideAll)
    {
        host.CaptureRenderedFrame()?.Dispose();
        Pump();
        layoutVm.AllListedLayersVisible = false;
        Pump();
    }
    if (place is not null)
    {
        // The layout palette's own drop, at the origin: what a user placing the part gets.
        if (!CircuitRF.Design.Schematic.ComponentTypeRegistry.TryParseCode(place, out var placeKind, out int placePorts))
        { Console.Error.WriteLine($"--place: '{place}' is not a component code"); return 2; }
        if (!layoutVm.CommitPaletteDrop(placeKind, placePorts is > 0 ? placePorts : 2, 0, 0))
        { Console.Error.WriteLine($"--place: the layout refused {place}"); return 2; }
        Pump();
        Console.WriteLine($"placed {place}: {layoutVm.Model.Instances.Count} instance(s), {layoutVm.SelectionStatusText}");
    }
    if (placePart is not null)
    {
        var bar = placePart.Split('|');
        var partRef = new CircuitRF.Design.VendorLibraries.VendorPartRef(bar[0], Path.GetFileName(bar[1]), bar[1], "", IsModel: true);
        if (!layoutVm.CanDropLibraryPart(partRef) || !layoutVm.CommitLibraryPartDrop(partRef, 0, 0))
        { Console.Error.WriteLine($"--place-part: the layout refused {placePart}: {layoutVm.LibraryDropRefusal(partRef)}"); return 2; }
        Pump();
        layoutVm.SelectInstance(layoutVm.Model.Instances.Count - 1);
        Pump();
        Console.WriteLine($"placed {bar[1]}: {layoutVm.Model.Instances.Count} instance(s), {layoutVm.SelectionStatusText}");
    }
    if (select is not null)   // --select: a placement by its designator, for --inspector
    {
        int chosen = layoutVm.Model.Instances.FindIndex(i => i.DisplayRefDes == select);
        if (chosen < 0) { Console.Error.WriteLine($"--select: nothing placed is named '{select}'"); return 2; }
        layoutVm.SelectInstance(chosen);
        Pump();
        if (addBumps && output is not null && new WorkspaceViewModel() is var bumpShell
            && bumpShell.PlanBumps(bumpShell.GetOrCreateLayoutSession(clay), layoutVm.Model.Instances[chosen]) is { } bumpPlan)
        {
            var bumpDialog = CircuitRF.Ui.Views.Dialogs.AddBumpsDialog.Build(bumpPlan, _ => { });
            bumpDialog.Show();
            Pump();
            bumpDialog.CaptureRenderedFrame()!.Save(Path.ChangeExtension(output, ".bumps.png"));
            bumpDialog.Close();
        }
    }
    layoutCanvas.ZoomToFit();
    if (impedance is not null && !RunImpedance(layoutVm, impedance, finding, impedanceLayers)) return 2;
    if (impedancePanel && output is not null) ShowImpedancePanel(layoutVm, Path.ChangeExtension(output, ".impedance.png"));
    if (netsHighlight is not null || netsFilter is not null)
    {
        // The real panel on the editor, as the dock shows it, its rows chosen in the list. The canvas is captured as -o.
        if (output is null) return 2;
        ShowNetsPanelOn(layoutVm, netsFilter, netsHighlight, netsDim, netsZoom, Path.ChangeExtension(output, ".nets.png"));
        Pump();
    }
    if (reviewRun)
    {
        // The editor's own review run, its markers on as the open Review panel turns them on.
        layoutVm.ShowReviewMarkers = true;
        var run = layoutVm.RunReviewAsync(new CircuitRF.Engine.RunControl());
        Await(run);
        if (run.Result is { } review)
            foreach (var f in review.Findings) Console.WriteLine($"{f.CheckId} {f.LayerName}: {f.Sentence}");
    }
    if (planarMeshCem is not null)
    {
        // brief-pms-4: the .cem's planar mesh on this editor's model — meshed by the preflight `check` and `em --dry-run`
        // run, on the same extraction and mesher the panel's Mesh uses — drawn by the canvas's own overlay.
        var meshSetup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(planarMeshCem);
        var pre = CircuitRF.Design.Layout.Em.EmRunService.Preflight(meshSetup,
            new CircuitRF.Design.Layout.Em.EmLayoutSource(clay, layoutVm.Model, layoutVm.Technology, layoutVm.Model.DbuPerMicron),
            null);
        if (pre.PlanarMesh is not { } meshReport)
        { Console.Error.WriteLine($"--planar-mesh: no planar mesh ({pre.Refusal})"); return 2; }
        layoutVm.PlanarMeshReport = meshReport;
        layoutVm.ShowPlanarMesh = true;
        Console.WriteLine($"planar mesh: {meshReport.CellCount:N0} cells, {meshReport.UnknownCount:N0} unknowns" +
                          (meshReport.LocalGrid ? $", local grid, {meshReport.RefinementSteps:N0} refinement steps" : "") +
                          (pre.Refusal is { } refused ? $"; refused: {refused}" : ""));
        Pump();
    }
    if (planarRunCem is not null)
    {
        // brief-pms-6: the .cem RUN on this editor's model, through EmRunService as Simulate runs it (into a scratch results
        // folder), and its mesh and current-density map drawn by the canvas's own overlay.
        var runSetup = CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(planarRunCem);
        string runRoot = Path.Combine(Path.GetTempPath(), "uisnapshot-run-" + Guid.NewGuid().ToString("N"));
        var run = CircuitRF.Design.Layout.Em.EmRunService.Run(runSetup,
            new CircuitRF.Design.Layout.Em.EmLayoutSource(clay, layoutVm.Model, layoutVm.Technology, layoutVm.Model.DbuPerMicron),
            runRoot);
        if (run.PlanarMesh is not { } runMesh || run.CurrentDensity is not { } density)
        { Console.Error.WriteLine($"--planar-run: {run.Status}: {run.Error}"); return 2; }
        layoutVm.PlanarMeshReport = runMesh;
        layoutVm.PlanarCurrentDensity = density;
        layoutVm.ShowPlanarMesh = true;
        Console.WriteLine($"planar run: {runMesh.UnknownCount:N0} unknowns{(runMesh.LocalGrid ? ", local grid" : "")}; " +
                          $"{density.Pieces?.Count ?? density.Magnitude.Count:N0} map pieces; {density.ScaleCaption}");
        Pump();
    }
    if (componentPortsCem is not null)
    {
        // brief-lcp-4: the .cem builds its component ports on this editor's model and pushes them, as the workspace does.
        var cemVm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel(componentPortsCem, CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(componentPortsCem))
        {
            ResolveLayout = _ => new CircuitRF.Design.Layout.Em.EmLayoutSource(clay, layoutVm.Model, layoutVm.Technology, layoutVm.Model.DbuPerMicron),
            ComponentPortMarksSettle = TimeSpan.Zero,
        };
        // brief-icp-7 R-icp7-6 — the layout's preview toggle, as the workspace routes it to the .cem.
        if (solverGeometry) { cemVm.SolverGeometryWanted = true; layoutVm.ShowSolverGeometry = true; }
        cemVm.Refresh();
        Await(cemVm.WhenRefreshed);                  // brief-icp-2 R-icp2-8: the refresh lands off the UI thread, and schedules the marks
        Await(cemVm.ComponentPortMarksBuilding);
        layoutVm.ShowComponentPortMarks(Path.GetFileName(componentPortsCem), cemVm.ComponentPortMarks, cemVm.ComponentPortMarksEditCount,
                                        cemVm.ComponentCutMarks, cemVm.SolverGeometry);
        foreach (var m in cemVm.ComponentPortMarks)
            Console.WriteLine($"mark {m.Text} {m.Name}{(m.Cut ? " (cut face)" : "")}: gap at ({m.Gap.X}, {m.Gap.Y}) {m.Gap.PortDirection}, strip {m.Strip.X1},{m.Strip.Y1}..{m.Strip.X2},{m.Strip.Y2}");
        foreach (var c in cemVm.ComponentCutMarks)
            Console.WriteLine($"cut {c.Path}: {(c.Box ? "box" : "outline")} of {c.Outline.Count} polygon(s); pins {string.Join(", ", c.Pins.Select(p => $"{p.Kind}@({p.X},{p.Y})"))}");
        if (cemVm.SolverGeometry is { } geo) Console.WriteLine($"solver geometry: {geo.Count} shape(s)");
        foreach (var n in cemVm.Warnings.Concat(cemVm.Notes).Where(n => n.Contains("component port", StringComparison.OrdinalIgnoreCase) || n.Contains("left out", StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine($"note {n}");
        Pump();
    }
}
else if (image is not null)
{
    // The picture dialog as the workspace opens it: Create Layout from Image… (Create Schematic… with --make-schematic),
    // or --digitise for Tools ▸ Digitise Image…, which opens empty and is handed the picture as a drop is. The workspace
    // is the picture's folder; --tech is its one technology (else none).
    string ws = Path.GetDirectoryName(image)!;
    var source = CircuitRF.Design.Imaging.ImageSource.FromFile(image).Source ?? throw new InvalidOperationException($"{image} is not a picture");
    CircuitRF.Ui.Recognition.ImageTechnologyChoice[] techs = imageTech is null ? [] : [new(Path.GetFileNameWithoutExtension(imageTech), imageTech)];
    imageVm = new CircuitRF.Ui.Recognition.ImageSourceViewModel(ws, techs, 0, digitise ? null : source, makeSchematic,
                                                                post: a => Dispatcher.UIThread.Post(a), debounce: TimeSpan.Zero);
    if (digitise)
    {
        imageVm.StartPlotMode(csv: true, manual: true, classify: true);
        imageVm.LoadFile(image);
    }
    host = new CircuitRF.Ui.Recognition.CreateSchematicFromArtworkDialog(imageVm);
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    Pump();
    WaitImage();
    if (imageScalePoints is not null)
    {
        // Two points… as the user takes it: x0,y0,x1,y1=<distance>, in the picture's pixels.
        int eq = imageScalePoints.IndexOf('=');
        double[] xy = [.. imageScalePoints[..eq].Split(',').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture))];
        imageVm.Scale.StartTwoPointsCommand.Execute(null);
        imageVm.Scale.Click(new CircuitRF.Design.Layout.Recognition.Image.PixelPoint(xy[0], xy[1]));
        imageVm.Scale.Click(new CircuitRF.Design.Layout.Recognition.Image.PixelPoint(xy[2], xy[3]));
        imageVm.Scale.DistanceText = imageScalePoints[(eq + 1)..];
        imageVm.Scale.ApplyDistanceCommand.Execute(null);
        Pump();
        WaitImage();
    }
    PrintImage();
    if (stripGeometry) return StripGeometry();
}
else if (ctech is not null)
{
    // The technology editor as the workspace opens a .ctech (OpenOrActivateTech): the file's own content, its libraries
    // resolved by the editor, the real TechEditorView on a TechDocument. --tab picks the section (1 = Stackup).
    techVm = new TechEditorViewModel(ctech, TechPersistence.LoadOwnFromFile(ctech), p => new TechnologyCache().LoaderFor(p));
    techVm.SelectedTabIndex = previewTab;
    host = new Window { Width = sizeGiven ? width : 1100, Height = sizeGiven ? height : 1400,
                        Content = new TechEditorView { DataContext = new TechDocument(Path.GetFileName(ctech), techVm, ctech) } };
    host.Show();
    Pump();
    PrintTech("opened");
}
else if (c3dSetupPanel is not null)
{
    // brief-emb-1 R-emb1-8 — a .c3d's (only, or first EM) embedded setup in the real EM Setup panel, as the 3D editor opens it,
    // with its Component ports list over the document's placed layouts; --check-component-ports presses Check.
    var c3dDoc = CircuitRF.Design.ThreeD.C3dPersistence.LoadFromFile(c3dSetupPanel);
    string? panelCws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(c3dSetupPanel));
    // the first EM setup; a view with none shows its first (thermal) setup, its thermal page reading the document
    var setupList = CircuitRF.Design.ThreeD.C3dSetups.Read(c3dDoc);
    var embedded = setupList.FirstOrDefault(s => s.Setup is { IsThermal: false }) ?? setupList.First(s => s.Setup is not null);
    var elaboration = new CircuitRF.Design.ThreeD.C3dElaborator().Elaborate(c3dDoc, c3dSetupPanel, panelCws);
    var panelVm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel(c3dSetupPanel, embedded.Setup!, embedded: true)
    {
        ComponentPortsHost = new CircuitRF.Ui.Layout.Em.C3dComponentPortsHost(() => c3dDoc, () => c3dSetupPanel, () => panelCws, () => elaboration,
                                                                               (text, warning) => Console.WriteLine($"message ({(warning ? "warning" : "info")}): {text}")),
    };
    if (embedded.Setup!.IsThermal)
        panelVm.ThermalContext = new CircuitRF.Ui.Layout.Em.EmThermalContext(() => c3dDoc,
            () => CircuitRF.Design.ThreeD.C3dResolver.Resolve(c3dDoc, CircuitRF.Design.ThreeD.C3dCell.Of(c3dSetupPanel)), () => elaboration);
    // The parts are listed off the UI thread: pump until they are.
    while (!panelVm.ComponentPartsListing.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    Dispatcher.UIThread.RunJobs();
    if (componentPortsCheck)
    {
        // Check runs off the UI thread and finishes on it: pump until it has.
        var checking = panelVm.CheckComponentPortsCommand.ExecuteAsync(null);
        while (!checking.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }
    foreach (var row in panelVm.ComponentPortRows)
        Console.WriteLine($"{row.Refdes} [{(row.IsIncluded ? "x" : " ")}] {row.PadsText}{(row.IsRefused ? " (left out)" : "")}");
    Console.WriteLine($"status: {panelVm.ComponentPortsStatus}");
    host = new Window { Width = sizeGiven ? width : 700, Height = sizeGiven ? height : 2000,
                        Content = new EmSetupEditorView { DataContext = new CircuitRF.Ui.Layout.Em.EmSetupDocument(embedded.Name, panelVm, c3dSetupPanel) } };
    host.Show();
    Pump();
    // a thermal page's check and estimate run off the UI thread and land on it: pump until the newest has (and the page shows it)
    for (var until = DateTime.Now.AddMinutes(2); !panelVm.ThermalChecksDone.IsCompleted && DateTime.Now < until; Thread.Sleep(5))
        Dispatcher.UIThread.RunJobs();
    Pump();
    if (host.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "ComponentPortsSection") is { } section)
        Console.WriteLine($"Component ports section at {section.TranslatePoint(default, host)?.Y:0} px, {section.Bounds.Height:0} px tall");
}
else if (cem is not null)
{
    var setupVm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel(cem, CircuitRF.Design.Layout.Em.EmSetupPersistence.LoadFromFile(cem))
    {
        // The layout and its technology, resolved as `circuitrf em` resolves them (the workspace adds only the live
        // model of an open .clay), so the panel shows the layout's ports and the stackup's layers.
        ResolveLayout = r => CircuitRF.Design.Layout.Em.EmSetupResolver.Resolve(
            cem, r, CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(cem)), new CircuitRF.Design.Layout.TechnologyCache()).Source,
        PostMessage = (text, warning) => Console.WriteLine($"message ({(warning ? "warning" : "info")}): {text}"),
        // brief-isc-1 — the workspace sets it, so the panel shows Create now; pressing it here makes nothing.
        CreateSchematicRequested = _ => Task.CompletedTask,
    };
    setupVm.Refresh();
    // brief-icp-2 R-icp2-8 — the refresh lands off the UI thread, and it is what resolves the layout the list reads.
    while (!setupVm.WhenRefreshed.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    Dispatcher.UIThread.RunJobs();
    // brief-lcp-3 — the Component ports list is read off the UI thread: pump until it is; --check-component-ports presses Check.
    while (!setupVm.ComponentPartsListing.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    Dispatcher.UIThread.RunJobs();
    if (componentPortsCheck)
    {
        var checking = setupVm.CheckComponentPortsCommand.ExecuteAsync(null);
        while (!checking.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }
    foreach (var row in setupVm.ComponentPortRows)
        Console.WriteLine($"{row.Refdes} [{(row.IsIncluded ? "x" : " ")}] {row.PadsText}{(row.IsRefused ? " (left out)" : "")}");
    // brief-icp-7 — the cell instance tree, its by-cell rows and the instances whose options are opened.
    foreach (var row in setupVm.ComponentCellRows) Console.WriteLine($"cell row [{(row.IsIncluded ? "x" : " ")}] {row.Text}");
    foreach (var row in setupVm.ComponentInstanceRows)
    {
        if (expandInstances.Contains(row.Path, StringComparer.OrdinalIgnoreCase)) row.IsExpanded = true;
        Console.WriteLine($"{new string(' ', 2 * row.Item.Depth)}{row.Name} ({row.CellLabel}) [{(row.IsIncluded ? "x" : " ")}]{(row.IsEnabled ? "" : " disabled")} {row.Verdict}");
    }
    foreach (var row in setupVm.PortRows)
        Console.WriteLine($"port row: {row.Label} Z0 '{row.Text}' ({row.Z0Placeholder}){(row.IsComponent ? $" width '{row.WidthText}' ({row.WidthPlaceholder}) ref {row.ReferenceChoice?.Display}" : "")}");
    if (setupVm.ShowComponentPorts) Console.WriteLine($"status: {setupVm.ComponentPortsStatus}");
    if (buildPlanarMesh)
    {
        setupVm.BuildPlanarMesh();
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine($"boundary cells: {setupVm.PlanarBoundaryCells}; summary: {setupVm.PlanarMeshSummary}");
    }
    host = new Window { Width = sizeGiven ? width : 900, Height = sizeGiven ? height : 1200,
                        Content = new EmSetupEditorView { DataContext = new CircuitRF.Ui.Layout.Em.EmSetupDocument(Path.GetFileName(cem), setupVm, cem) } };
    host.Show();
    Pump();
    if (host.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "ComponentPortsSection") is { IsEffectivelyVisible: true } section)
        Console.WriteLine($"Component ports section at {section.TranslatePoint(default, host)?.Y:0} px, {section.Bounds.Height:0} px tall");
    foreach (var box in host.GetVisualDescendants().OfType<CheckBox>().Where(b => b.Name is { Length: > 0 } && b.IsEffectivelyVisible))
    {
        var at = box.TranslatePoint(default, host);
        Console.WriteLine($"{box.Name}: {(box.IsChecked == true ? "on" : "off")} at {at?.X:0},{at?.Y:0} — {ToolTip.GetTip(box)}");
    }
    // PCM-9 — where the planar mesh group's combos sit, so two snapshots can be compared for a shifted control.
    foreach (var combo in host.GetVisualDescendants().OfType<ComboBox>().Where(b => b.Name is "PlanarBoundaryCellsCombo" or "PlanarCurrentModelCombo" && b.IsEffectivelyVisible))
    {
        var at = combo.TranslatePoint(default, host);
        Console.WriteLine($"{combo.Name}: '{combo.SelectedItem}' of [{string.Join(", ", combo.Items.Cast<object>())}] at {at?.X:0},{at?.Y:0}, {combo.Bounds.Width:0} wide");
    }
}
else if (cmc is not null)
{
    CircuitRF.Ui.ModelComposer.ModelComposerViewModel composer;
    if (cmc.StartsWith("new:", StringComparison.Ordinal))
    {
        composer = new CircuitRF.Ui.ModelComposer.ModelComposerViewModel();
        if (cmc.Length > 4) composer.ChooseKindCommand.Execute(cmc[4..]);     // bare "new:" photographs the kind chooser
    }
    else
    {
        composer = CircuitRF.Ui.ModelComposer.ModelComposerViewModel.OpenFile(Path.GetFullPath(cmc));
        composer.BeginLoad();
        WaitIdle(composer);
    }
    if (cmcImport is not null)
    {
        // The importer as Import a data set opens it: the document's path, or null for an unsaved document.
        var importer = new CircuitRF.Ui.ModelComposer.ModelImportViewModel(composer.DocumentPath, composer.Document);
        if (cmcImport != "none") importer.SetSources([cmcImport]);
        if (cmcCommonGate) importer.MeasuredAs = "common gate";
        Console.WriteLine($"importer: .cmc {importer.CmcPath} (provisional {importer.IsProvisional}); sources {string.Join(", ", importer.Sources)}");
        Console.WriteLine($"importer: pattern '{importer.Pattern}', refused {importer.Refused}: {importer.Line}");
        host = new CircuitRF.Ui.Views.ModelComposer.ModelImportDialog(importer);
        if (sizeGiven) { host.Width = width; host.Height = height; }
    }
    else if (cmcCompareDialog)
    {
        if (cmcCompareKit is { } kitDir)
            composer.CompareKitsSource = () => [(Path.GetFileName(Path.GetFullPath(kitDir).TrimEnd('/', '\\')), Path.GetFullPath(kitDir))];
        var compare = new CircuitRF.Ui.ModelComposer.ModelCompareViewModel(composer);
        Await(compare.LoadTask);
        if (compare.SelectedModel is null && compare.Models.Count > 0) compare.SelectedModel = compare.Models[^1];
        Console.WriteLine($"compare dialog: {compare.Models.Count} model(s), selected '{compare.SelectedModel?.Name}'; measured {compare.HasMeasured}: " +
                          $"{compare.ConditionsNote} | frequency '{compare.FrequencyPlaceholder}', Vds '{compare.VdsPlaceholder}', " +
                          $"bias '{compare.BiasPlaceholder}', size '{compare.SizePlaceholder}'");
        host = new CircuitRF.Ui.Views.ModelComposer.ModelCompareDialog(compare);
        if (sizeGiven) { host.Width = width; host.Height = height; }
    }
    else if (cmcReportDialog)
    {
        var report = new CircuitRF.Ui.ModelComposer.ModelReportViewModel(composer);
        if (report.PaPlaceholdersTask is { } pa) Await(pa);
        Console.WriteLine($"report dialog: frequency '{report.FrequencyPlaceholder}', Vgs '{report.VgsPlaceholder}', Vds '{report.VdsPlaceholder}', " +
                          $"R_opt '{report.RoptPlaceholder}', source '{report.SourcePlaceholder}', drive start {report.PinStart}");
        host = new CircuitRF.Ui.Views.ModelComposer.ModelReportDialog(report);
        if (sizeGiven) { host.Width = width; host.Height = height; }
    }
    else
    {
        host = new CircuitRF.Ui.Views.ModelComposer.ModelComposerWindow { DataContext = composer };
        if (sizeGiven) { host.Width = width; host.Height = height; }
        if (cmcLibraryButton)
        {
            composer.PublishToLibrary = (_, _) => Task.CompletedTask;
            composer.RefreshExportToLibrary();
            Console.WriteLine($"export to library: {(composer.ExportToLibraryBlocked is null ? "live" : "greyed")} — {composer.ExportToLibraryTip}");
        }
    }
    host.Show();
    Pump();
    if (cmcImport is null && !cmcReportDialog && !cmcCompareDialog)
    {
        if (cmcStep is not null)
            composer.SelectedStep = composer.Steps.FirstOrDefault(st => st.Name == cmcStep)
                ?? throw new InvalidOperationException($"--step '{cmcStep}': the steps are {string.Join(", ", composer.Steps.Select(st => st.Name))}");
        Pump();
        if (cmcRun is not null)
        {
            Console.WriteLine($"--run {cmcRun}: {(Await2(composer.RunKey(cmcRun)) ? "ok" : "false")}");
            WaitIdle(composer);
        }
        if (cmcPlotTab is not null)
        {
            WaitIdle(composer);
            // A model step's plot data is computed off the UI thread after the step is chosen: wait for it to land. A step
            // that builds none (Data, Pads) has no task to wait for; counting builds instead waited the whole two minutes there.
            for (var until = DateTime.UtcNow.AddSeconds(120); composer.PlotsTask is { IsCompleted: false } && DateTime.UtcNow < until; Thread.Sleep(5))
                Dispatcher.UIThread.RunJobs();
            Pump();
            composer.SelectedPlotTab = composer.PlotTabs.FirstOrDefault(t => t == cmcPlotTab)
                ?? throw new InvalidOperationException($"--plot-tab '{cmcPlotTab}': the tabs are {string.Join(", ", composer.PlotTabs)}");
            if (cmcPlane is not null) composer.LoadpullPlane = cmcPlane.Equals("z", StringComparison.OrdinalIgnoreCase) ? CircuitRF.Ui.ModelComposer.ModelComposerViewModel.ImpedancePlane : CircuitRF.Ui.ModelComposer.ModelComposerViewModel.GammaPlane;
            Pump();
            WaitIdle(composer);
            Pump();
            var shown = composer.ShowsSmithPlot ? composer.SmithPlot : composer.RectPlot;
            var w = shown.Axes.Window;
            Console.WriteLine($"step plots built {composer.StepPlotBuilds}, data {(composer.StepPlots is null ? "none" : "yes")}, status: {composer.StatusText}");
            Console.WriteLine($"plot tab '{composer.SelectedPlotTab}': {shown.Traces.Count} trace(s), window x {w.Left:G4}..{w.Left + w.Width:G4}, y {w.Y:G4}..{w.Y + w.Height:G4}, legend {shown.Legend}, title {shown.CustomTitle}, step {composer.StepName}, tabs {string.Join("/", composer.PlotTabs)}");
            foreach (var ct in shown.Traces.Where(t => t.IsContourTrace))
                Console.WriteLine($"  contour {ct.CubeName}: grid {(ct.ContourData?.Grid is { } g ? $"{g.XSpace.Length}x{g.YSpace.Length}" : "none")}, \u0393 plane {ct.ContourData?.GammaPlane}, status {ct.ContourData?.Status ?? "ok"}");
        }
        // A marker per --marker on the rectangular plot's first data trace, its box placed as a new marker's is.
        var markedTrace = composer.RectPlot.Traces.FirstOrDefault(t => !t.IsAnnotation && t.Points.Count > 8);
        for (int k = 0; k < cmcMarkers && markedTrace is not null; k++)
        {
            var marker = new CircuitRF.Render.DataDisplay.Marker(markedTrace, 0, false, false, k + 1)
                { PositionStatic = markedTrace.Points[markedTrace.Points.Count * (k + 1) / (cmcMarkers + 1)] };
            markedTrace.Markers.Add(marker);
            composer.RectContainer.OnPlotChanged(null, EventArgs.Empty);     // the plot's change builds the info box first
            composer.RectContainer.OnMarkerAdded(marker, markedTrace);
            composer.PlaceNewInfoBox(composer.RectContainer, marker);
            Pump();
        }
        if (cmcMarkers > 0)
            Console.WriteLine($"markers: trace {markedTrace?.CubeName ?? "none"}; {string.Join(", ", composer.RectPlot.Traces.SelectMany(t => t.Markers).Select(m => $"box at {m.InfoBoxPos}"))}"
                            + $"; {composer.PlotHost.MarkerInfoBoxes.Count} info box view model(s)");
        Console.WriteLine($"status: {composer.StatusText}");
        if (composer.ProposalNote.Length > 0) Console.WriteLine($"proposal note: {composer.ProposalNote}");
        Console.WriteLine($"proposals: {string.Join(" | ", composer.Proposals.Select(r => r.Title))}");
    }
}
else if (exportData is not null)
{
    // The Export Data dialog as the Data Display opens it, over a results folder.
    host = new CircuitRF.Ui.Views.Dialogs.DataExporterDialog(new CircuitRF.Ui.DataDisplay.ViewModels.DataExporterViewModel(exportData));
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
}
else if (tuning is not null)
{
    // The Tuning window as the shell hosts it: a TuningTool whose panel follows one schematic.
    var (model, _, _) = SchematicPersistence.LoadFromFile(tuning);
    tuningTool = new TuningTool();
    // Start runs a real session on the file's circuit, with no display to publish to (brief-sdl-7: so a running
    // session's toolbar — Solve EM here — can be looked at).
    string tuningFile = tuning;
    tuningTool.Panel.CreateSession = (_, analyses) => CircuitRF.Ui.Tuning.TuneSession.ForCircuit(
        CircuitRF.Design.Circuit.PreparedCircuit.FromSchematic(tuningFile), null, a => Dispatcher.UIThread.Post(a), analyses);
    tuningTool.Panel.SetActiveSchematic(new SchematicViewModel(model, messageSink: null), Path.GetFileName(tuning));
    host = new Window { Width = sizeGiven ? width : 420, Height = sizeGiven ? height : 500,
                        Content = new TuningToolView { DataContext = tuningTool } };
    host.Show();
}
else if (optimizer is not null)
{
    // The Optimizer window as the shell hosts it, its circuit prepared as WorkspaceViewModel.PrepareTunedCircuit
    // prepares it: the extraction, its netlist text, and the extraction's vendor parts beside it.
    var (model, _, _) = SchematicPersistence.LoadFromFile(optimizer);
    var vm = new SchematicViewModel(model, messageSink: null);
    optimizerTool = new OptimizerTool();
    var panel = optimizerTool.Panel;
    panel.PostToUi = a => Dispatcher.UIThread.Post(a);
    panel.PrepareCircuit = t =>
    {
        string name = Path.GetFileNameWithoutExtension(optimizer);
        var extracted = NetExtractor.Extract(t.EditModel, name, DiskCellResolver.Instance);
        string text = CircuitRF.Core.Netlist.CnlWriter.Write(extracted.TestBench, extracted.Library, "optimizer snapshot");
        string? ws = CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(optimizer));
        var prepared = CircuitRF.Design.Circuit.PreparedCircuit.FromText(text, ws ?? Path.GetDirectoryName(optimizer), ws, name, extracted);
        prepared.SourcePath = optimizer;
        return prepared;
    };
    panel.SetActiveSchematic(vm, Path.GetFileName(optimizer));
    host = new Window { Width = sizeGiven ? width : 520, Height = sizeGiven ? height : 640,
                        Content = new CircuitRF.Ui.Views.Optimization.OptimizerToolView { DataContext = optimizerTool } };
    host.Show();
    Pump();
    if (optimize)
    {
        // What the run posts goes to a real Messages panel, drawn to <out>.messages.png.
        var said = new MessagesTool();
        panel.BeginMessage   = text => ((IMessageSink)said).BeginProgress(text);
        panel.ReportProblem  = text => said.Post(MessageLevel.Error, $"Optimizer: {text}");
        panel.ReportMessages = (summary, lines) =>
        {
            said.Post(MessageLevel.Info, summary);
            foreach (var line in lines) said.Post(MessageLevel.Info, "  " + line);
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        panel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(panel.StatusText)) Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0} s  {panel.StatusText}");
        };
        panel.RunCommand.Execute(null);
        while (panel.IsRunActive && clock.Elapsed.TotalSeconds < optimizeFor) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump();
        string saidPng = Path.ChangeExtension(output!, ".messages.png");
        var sw = new Window { Width = 900, Height = 160, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = said } };
        sw.Show();
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); sw.UpdateLayout(); }
        sw.CaptureRenderedFrame()!.Save(saidPng);
        sw.Close();
        Console.WriteLine($"wrote {saidPng}");
    }
    Console.WriteLine("algorithms: " + string.Join(", ", panel.Algorithms.Select(a => a.IsAvailable ? a.Label : $"[{a.Label}: greyed]")));
    if (panel.Algorithms.FirstOrDefault(a => !a.IsAvailable) is { } greyed) Console.WriteLine($"greyed because: {greyed.DisabledReason}");
    foreach (var r in panel.Variables)
        Console.WriteLine($"variable {r.Key}: {r.DiscreteText} | {r.MinText} .. {r.MaxText} | best {r.BestText} {r.UnitText}");
    Console.WriteLine($"status: {panel.StatusText} | {panel.RunStatusText}");
}
else if (yieldCsch is not null)
{
    // The Yield panel — or the Sensitivity panel, the same view over a one-mode panel — as the shell hosts it, its
    // circuit prepared as the Optimizer's branch prepares it, its catalog discovered in the file's workspace.
    var (model, _, _) = SchematicPersistence.LoadFromFile(yieldCsch);
    var vm = new SchematicViewModel(model, messageSink: null);
    string? ws = CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(yieldCsch));
    CircuitRF.Ui.ViewModels.Dock.YieldPanelTool tool = yieldMode == "sensitivity"
        ? new CircuitRF.Ui.ViewModels.Dock.SensitivityTool() : new CircuitRF.Ui.ViewModels.Dock.YieldTool();
    var panel = tool.Panel;
    panel.PostToUi = a => Dispatcher.UIThread.Post(a);
    panel.Discover = t => CircuitRF.Design.Optimization.TunableCatalog.Discover(t.EditModel, DiskCellResolver.Instance, ws);
    panel.PrepareCircuit = t =>
    {
        string name = Path.GetFileNameWithoutExtension(yieldCsch);
        var extracted = NetExtractor.Extract(t.EditModel, name, DiskCellResolver.Instance);
        string text = CircuitRF.Core.Netlist.CnlWriter.Write(extracted.TestBench, extracted.Library, "yield snapshot");
        return CircuitRF.Design.Circuit.PreparedCircuit.FromText(text, ws ?? Path.GetDirectoryName(yieldCsch), ws, name, extracted);
    };
    panel.SourcePathFor = _ => yieldCsch;
    // The placed library parts, as the shell asks for them (brief vendorlib-13).
    panel.LibraryPartsFor = t => panel.PrepareCircuit!(t) is { Tb: { } ltb, Lib: { } llib }
        ? CircuitRF.Design.Statistics.LibraryParts.Placed(ltb, llib) : null;
    // The shell's doors that open another panel: present, so their buttons show as the shell shows them.
    panel.OpenYieldOnRanked = n => Console.WriteLine($"Run Yield on these: {n} untoleranced");
    // The display button writes <design>.sens.cdd as the shell does; snapshot that file with the .cdd mode.
    panel.OpenSensitivityDisplay = (path, data, level, responses) =>
    {
        string cddPath = Path.ChangeExtension(Path.GetFullPath(path), ".cdd");
        var doc = CircuitRF.Render.DataDisplay.ContributionParetoPreset.Document(data, Path.GetFullPath(path),
            CircuitRF.Design.Statistics.SensitivityRun.ResultGroup, level.ToString().ToLowerInvariant(), responses);
        if (doc is null) { Console.WriteLine("display: nothing ranked"); return Task.CompletedTask; }
        File.WriteAllText(cddPath, System.Text.Json.JsonSerializer.Serialize(doc, CircuitRF.Render.DataDisplay.DataDisplayJson.Options));
        Console.WriteLine($"display: wrote {cddPath}");
        return Task.CompletedTask;
    };
    panel.SetActiveSchematic(vm, Path.GetFileName(yieldCsch));
    if (yieldMode is not null and not "sensitivity")
        panel.Mode = yieldMode switch
        {
            "montecarlo" => CircuitRF.Ui.Yield.YieldMode.MonteCarlo, "corners" => CircuitRF.Ui.Yield.YieldMode.Corners,
            "centering" => CircuitRF.Ui.Yield.YieldMode.Centering, "doe" => CircuitRF.Ui.Yield.YieldMode.Doe,
            _ => CircuitRF.Ui.Yield.YieldMode.Yield,
        };
    foreach (var inst in yieldExclude) panel.SetSnpIncluded(inst, false);
    if (yieldSnpOff) panel.SensSnp = false;
    host = new Window { Width = sizeGiven ? width : 460, Height = sizeGiven ? height : 720,
                        Content = new CircuitRF.Ui.Views.Yield.YieldToolView { DataContext = tool } };
    host.Show();
    Pump();
    if (yieldRun)
    {
        panel.RunCommand.Execute(null);
        var until = DateTime.UtcNow.AddSeconds(300);
        while (panel.IsRunActive && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump();
    }
    if (yieldBy is not null)
        panel.SensLevel = yieldBy switch
        {
            "port" => CircuitRF.Ui.Yield.SensitivityLevel.Port, "instance" => CircuitRF.Ui.Yield.SensitivityLevel.Instance,
            _ => CircuitRF.Ui.Yield.SensitivityLevel.Entry,
        };
    if (yieldDisplay) panel.OpenDisplayCommand.Execute(null);
    if (yieldGenerate) { panel.GenerateCornersCommand.Execute(null); Pump(); }
    if (yieldExpand is not null && panel.SensRows.FirstOrDefault(r => r.Label == yieldExpand) is { CanExpand: true } open)
        open.ToggleExpandCommand.Execute(null);
    if (select is not null)   // --select, shared with the schematic branch
    {
        if (panel.SensRows.FirstOrDefault(r => r.Label == select || r.Keys.Contains(select)) is { } row) panel.SelectedSensRow = row;
        else if (panel.SnpBlocks.FirstOrDefault(b => b.Instance == select) is { } block) panel.SelectedSnpBlock = block;
        else Console.Error.WriteLine($"--select: nothing named '{select}'");
    }
    Pump();
    foreach (var b in panel.SnpBlocks) Console.WriteLine($"block {(b.IsIncluded ? "[x]" : "[ ]")}{(b.IsEnabled ? "" : " (disabled)")} {b.Instance}: {b.Summary}");
    Console.WriteLine($"plan: {panel.SensPlanText}");
    foreach (var r in panel.SensRows)
        Console.WriteLine($"row {new string(' ', 2 * r.Depth)}{r.Label} | {r.Basis} | {r.DeltaText} | {r.ShareText}{(r.IsExcluded ? " | excluded" : "")}{(r.StatusTip is { } tip ? " | " + tip.Replace('\n', ' ') : "")}");
    foreach (var g in panel.Goals) Console.WriteLine($"goal {g.Name}: {g.SensText} {g.EstimateText}");
    if (panel.SnpTile is { } tile) Console.WriteLine($"tile {tile.Instance}: {tile.Ports} ports, tied={tile.IsTied}, {tile.TieTip}, max {tile.LegendMaxText}");
    Console.WriteLine($"status: {panel.StatusText}");
}
else if (standalone)
{
    // Tools ▸ Signal Designer: the view model's own SetStandalone, and Load custom's own path for a file.
    var designer = new SignalDesignerViewModel();
    designer.SetStandalone(preview: false);
    if (iq is not null) designer.LoadCustomFile(iq);
    host = new SignalDesignerWindow { DataContext = designer };
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    Pump();
    Await(designer.PreviewAsync());
    designer.PreviewTab = previewTab;
    Console.WriteLine(designer.Status);
}
else if (symbolPin?.Split('#') is [var symbolFile, var pinNumber])
{
    var drawn = CircuitRF.Design.Symbol.SymbolPersistence.LoadFromFile(symbolFile);
    var editable = new CircuitRF.Ui.Schematic.EditableSymbol { UserEditable = true };
    editable.Primitives.AddRange(drawn.Primitives);
    editable.Pins.AddRange(drawn.Pins);
    var editor = new SymbolEditorViewModel(editable);
    var pin = drawn.Pins.First(p => p.PortIndex == int.Parse(pinNumber) - 1);
    editor.OnPointerPressed(pin.LocalX, pin.LocalY, Avalonia.Input.KeyModifiers.None, clickCount: 1);
    var pinInspector = new SymbolPrimitiveInspectorViewModel();
    pinInspector.SetContext(editor);
    host = new Window { Width = sizeGiven ? width : 300, Height = sizeGiven ? height : 260,
                        Content = new CircuitRF.Ui.Views.Properties.SymbolPrimitiveInspectorView { DataContext = pinInspector } };
    host.Show();
    Pump();
}
else if (filterForm is not null)
{
    // The LC Filter Designer as Synthesise… opens it: a default Filter on a sheet, seeded, at the given form.
    var model = new SchematicEditModel { GridSize = 100 };
    var filter = new EditableComponent { InstanceName = "FLT1", Symbol = SymbolKind.Filter };
    filter.Parameters.AddRange(CircuitRF.Ui.Filters.FilterPlacement.DefaultParameters());
    model.Components.Add(filter);
    var designer = new CircuitRF.Ui.Filters.LcFilterDesignerViewModel { Schematic = new SchematicViewModel(model, messageSink: null), Target = filter };
    designer.SeedFrom(filter);
    designer.Form = Enum.Parse<CircuitRF.Core.Matching.NetworkForm>(filterForm, ignoreCase: true);
    // --filter-spec "Response=Chebyshev;Order=Minimum;A=1000;B=1300;Ap=0.5;Ripple=0.5;As=30;Values=E12"
    foreach (var item in (filterSpec ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var kv = item.Split('=', 2);
        if (kv.Length != 2) continue;
        switch (kv[0])
        {
            case "Response": designer.Response = Enum.Parse<CircuitRF.Core.Systems.FilterResponse>(kv[1], true); break;
            case "Order": designer.OrderMode = Enum.Parse<CircuitRF.Design.Filters.FilterOrderMode>(kv[1], true); break;
            case "N": designer.OrderText = kv[1]; break;
            case "A": designer.FaText = kv[1]; break;
            case "B": designer.FbText = kv[1]; break;
            case "C": designer.FcText = kv[1]; break;
            case "D": designer.FdText = kv[1]; break;
            case "Ap": designer.ApText = kv[1]; break;
            case "Ripple": designer.RippleText = kv[1]; break;
            case "As": designer.AsText = kv[1]; break;
            case "Values": designer.Series = Enum.Parse<CircuitRF.Design.Filters.FilterSeriesKind>(kv[1], true); break;
        }
    }
    host = new CircuitRF.Ui.Views.Filters.LcFilterDesignerWindow { DataContext = designer };
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    Pump();
    Await(designer.DesignAsync(0));
    if (filterSearch && designer.CanSearchValues)
    {
        Console.WriteLine(designer.Status);
        Await(designer.SearchValuesAsync());
    }
    designer.RefreshPlacement();
    Console.WriteLine(designer.Status);
}
else if (lineCalc is not null || lineCalcInstance is not null)
{
    // --line-calc Coplanar --line-calc-set "Z0=900" --line-calc-synthesize
    CircuitRF.Ui.LineCalc.LineCalcInstance? placedLine = null;
    if (lineCalcInstance?.Split('#') is [var csch, var line])
    {
        var placedOn = new SchematicViewModel(SchematicPersistence.LoadFromFile(csch).model);
        placedOn.EditModel.SchematicDirectory = Path.GetDirectoryName(Path.GetFullPath(csch));
        (placedLine, var refusal) = CircuitRF.Ui.LineCalc.LineCalcInstance.Of(placedOn, placedOn.EditModel.Components.Single(c => c.InstanceName == line));
        if (placedLine is null) throw new InvalidOperationException(refusal);
        lineCalcTech ??= SchematicTechnology.PathOf(placedOn.EditModel);
    }
    var calc = new CircuitRF.Ui.LineCalc.LineCalcViewModel(
        lineCalcTech is null ? null : CircuitRF.Design.Layout.TechPersistence.LoadFromFile(lineCalcTech), lineCalcUnits is null ? null : Enum.Parse<CircuitRF.Design.Layout.LayoutUnit>(lineCalcUnits, true), instance: placedLine);
    if (lineCalc is not null) calc.Element = calc.Elements.Single(e => e.Part.ToString().Equals(lineCalc, StringComparison.OrdinalIgnoreCase));
    if (lineCalcFinish is not null) calc.Finish = CircuitRF.Ui.LineCalc.LineCalcViewModel.Finishes.First(c => c.Finish.ToString().Equals(lineCalcFinish, StringComparison.OrdinalIgnoreCase));
    if (openExpanders) calc.ShowDetails = true;
    foreach (var item in (lineCalcSet ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var kv = item.Split('=', 2);
        if (kv[0] == "Shield") calc.Shield = true;
        (kv[0] == "Centres" ? calc.Centres : kv[0] == "Start" ? calc.StartFrequency : kv[0] == "Stop" ? calc.StopFrequency : calc[kv[0]]).Text = kv[1];
    }
    if (lineCalcCover is not null) calc.Cover = calc.CoverChoices.First(c => c.Cover.ToString().Equals(lineCalcCover, StringComparison.OrdinalIgnoreCase));
    host = new CircuitRF.Ui.Views.LineCalc.LineCalcWindow { DataContext = calc, WorkspaceRoot = () => lineCalcWorkspace };
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    if (lineCalcFormula) calc.Method = calc.Methods.First(m => !m.Field);
    if (lineCalcSynthesize)
    {
        var synthesis = calc.SynthesizeCommand.ExecuteAsync(null);
        while (!synthesis.IsCompleted) { Pump(); Thread.Sleep(10); }
    }
    if (lineCalcImport is not null) calc.Import(CircuitRF.Design.Layout.TechPersistence.LoadFromFile(lineCalcImport));
    if (lineCalcLayer is not null) calc.Layer = lineCalcLayer;
    if (lineCalcAir is not null) calc.Air.Text = lineCalcAir;
    calc.Editing = lineCalcEdit;
    calc.ShowField = lineCalcField;
    if (lineCalcMagnetic) calc.FieldShown = calc.FieldChoices[2];
    calc.FieldInDb = lineCalcDb;
    calc.FieldArrows = lineCalcArrows;
    calc.Tab = previewTab;
    if (lineCalcCurve is not null) calc.Curve = lineCalcCurve;
    while (!calc.Settled.IsCompleted || !calc.Studied.IsCompleted) { Pump(); Thread.Sleep(10); }
    if (lineCalcUpdate) calc.PlaceCommand.Execute(null);
    if (placedLine is not null) Console.WriteLine($"{calc.Title} | {calc.PlaceText} | {calc.Status}");
    Pump();
    if (lineCalcOpen is not null)
    {
        var opened = host.FindControl<Control>(lineCalcOpen)!;
        if (opened is ComboBox list) list.IsDropDownOpen = true; else opened.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    if (lineCalcCopy is not null)
    {
        var shownCalc = (CircuitRF.Ui.Views.LineCalc.LineCalcWindow)host;
        var copySettings = CircuitRF.Ui.Capture.WindowCaptureSettings.DefaultFor(false) with { FieldBands = lineCalcBands };
        foreach (var (name, picture) in new[] { ("drawing", shownCalc.DrawingPicture()), ("plot", shownCalc.PlotPicture()) })
            foreach (var format in CircuitRF.Ui.Capture.PictureCopy.Formats(copySettings))
            {
                byte[] bytes = CircuitRF.Ui.Capture.PictureCopy.Bytes(picture!, format, copySettings)!;
                string file = $"{lineCalcCopy}-{name}.{(format == CircuitRF.Ui.Capture.WindowCaptureFormat.Bitmap ? "png" : format.ToString().ToLowerInvariant())}";
                File.WriteAllBytes(file, bytes);
                Console.WriteLine($"{Path.GetFileName(file)}: {bytes.Length / 1024.0:N0} kB");
            }
        SnapshotSave.WindowCapture = copySettings;
        SnapshotSave.Save(shownCalc, lineCalcCopy + "-window.svg");
        SnapshotSave.WindowCapture = null;
    }
}
else if (snp is not null)
{
    // The S-Parameter Viewer through ShowForFile itself, so its pickers and its questions are wired as the
    // application wires them; the file is read off the UI thread, and this waits for it.
    var shown = CircuitRF.Ui.Views.SParameters.SParameterViewerWindow.ShowForFile(snp, owner: null);
    host = shown;
    if (sizeGiven) { host.Width = width; host.Height = height; }
    var viewer = (CircuitRF.Ui.SParameters.SParameterViewerViewModel)shown.DataContext!;
    var until = DateTime.UtcNow.AddSeconds(120);
    while (viewer.IsLoading && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    Console.WriteLine(viewer.Status);
}
else if (chainFile is not null)
{
    // The RF Chain Budget window on a .cchain, as opening the file from the workspace tree shows it; --select names
    // the stage selected in the stage list and both views.
    var chainVm = new CircuitRF.Ui.Chain.ChainBudgetViewModel(CircuitRF.Design.Chain.ChainDesignIo.LoadFromFile(chainFile));
    if (select is not null) chainVm.SelectedStage = chainVm.Stages.FirstOrDefault(st => st.Name == select);
    if (chainBlocksPng is not null)
    {
        var (compose, page) = CircuitRF.Ui.Chain.ChainBlocksGraphicExport.Composition(
            CircuitRF.Ui.Chain.ChainBlocksGraphicExport.BlocksOf(chainVm), CircuitRF.Render.ColorVariant.Light, transparentBackground: false);
        File.WriteAllBytes(chainBlocksPng, CircuitRF.Render.DataDisplay.PlotDocumentWriter.BuildPngBytes(compose, page, CircuitRF.Ui.Chain.ChainBlocksGraphicExport.BitmapScale)!);
        Console.WriteLine($"wrote {chainBlocksPng} ({page.Width:0} x {page.Height:0} pt page)");
    }
    host = new CircuitRF.Ui.Views.Chain.ChainBudgetWindow { DataContext = chainVm };
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    Pump();
    if (chainTab is not null)
    {
        var tabs = host.GetVisualDescendants().OfType<TabItem>().ToList();
        (tabs.FirstOrDefault(t => t.Header as string == chainTab)
            ?? throw new InvalidOperationException($"--chain-tab '{chainTab}': the tabs are {string.Join(" | ", tabs.Select(t => t.Header))}")).IsSelected = true;
        Pump();
        if (chainScroll > 0 && host.GetVisualDescendants().OfType<TabControl>()
                .Select(tc => tc.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(sv => sv.IsEffectivelyVisible && sv.Extent.Height > sv.Viewport.Height))
                .LastOrDefault(sv => sv is not null) is { } pane)
        {
            pane.Offset = new Vector(0, chainScroll);
            Pump();
        }
    }
}
else if (signal.Count > 0)
{
    // The Designer as the inspector's Design signal... opens it: a MOD_Source in a schematic, SetTarget, the window.
    var model = new SchematicEditModel();
    var src = new EditableComponent { InstanceName = "SRC1", Symbol = SymbolKind.ModSource };
    src.Parameters.Add(new EditableParameter { Name = "Fc", Expression = fc, Unit = "GHz", Dimension = UnitDimension.Frequency });
    src.Parameters.Add(new EditableParameter { Name = "Pavg", Expression = "10", Unit = "dBm", Dimension = UnitDimension.Power });
    for (int k = 0; k < signal.Count; k++)
        src.Parameters.Add(new EditableParameter { Name = $"Carrier[{k + 1}]", Expression = "\"" + signal[k] + "\"" });
    model.Components.Add(src);
    var designer = new SignalDesignerViewModel();
    designer.SetTarget(new SchematicViewModel(model, messageSink: null), src, preview: false);
    host = new SignalDesignerWindow { DataContext = designer };
    if (sizeGiven) { host.Width = width; host.Height = height; }
    host.Show();
    Pump();
    Await(designer.PreviewAsync());
    designer.PreviewTab = previewTab;
    Console.WriteLine(designer.Status);
}
else
{
var document = new DataDisplayDocumentViewModel();
var window   = document.Window;
// A relative source reference resolves beside the .cdd first and then against a workspace's results/ folder, which
// in the application the workspace supplies (EMB-5 R-emb5-14). Here the results folder is --results, else the
// results/ of the workspace the .cdd belongs to — exactly as the application resolves it, so a display that would
// open empty there opens empty here too. Defaulting to the .cdd's own folder hid exactly that.
string? resultsRoot = results is not null ? Path.GetFullPath(results)
    : CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(Path.GetFullPath(cdd!))!) is { } cddCws
        ? CircuitRF.Design.Results.ResultsWriter.ResultsDirectory(Path.GetDirectoryName(cddCws)!)
        : null;
window.DataSourceLibrary.ResultsRootProvider = () => resultsRoot;
window.DataSourceLibrary.RefreshAvailableDataSources();
// Never block on a Task here: its continuations are posted to this same dispatcher, so GetResult() deadlocks.
Await(window.LoadAllAsync(Path.GetFullPath(cdd!)));

var tab = window.ActiveTab ?? throw new InvalidOperationException("the display opened no tab");
Control content;
if (view == "canvas")
    content = new PlotCanvasView { DataContext = tab };
else if (view is "display" or "display-properties")
{
    content = new DataDisplayView { DataContext = new DataDisplayDocument(Path.GetFileName(cdd!), document, cdd) };
    if (view == "display-properties")
    {
        var properties = new CircuitRF.Ui.ViewModels.Dock.PropertiesTool();
        properties.SetActiveDataDisplay(window.ActiveInspector, window);
        window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DisplayWindowViewModel.ActiveInspector))
                properties.SetActiveDataDisplay(window.ActiveInspector, window);
        };
        var panel = new CircuitRF.Ui.Views.Properties.PropertiesView { DataContext = properties, Width = 250 };
        DockPanel.SetDock(panel, Avalonia.Controls.Dock.Left);
        content = new DockPanel { Children = { panel, content } };
    }
}
else if (view == "control-inspector")
{
    // The Properties panel's control inspector on the tab's first control, selected as a click on it selects it.
    if (tab.DataDisplay.Controls.Count == 0)
    {
        Console.Error.WriteLine("--view control-inspector: the active tab has no control");
        return 2;
    }
    tab.DataDisplay.SelectOnly(tab.DataDisplay.Controls[0]);
    var inspector = tab.DataDisplay.ControlInspector;
    void PrintControl()
    {
        var m = tab.DataDisplay.Controls[0].Model;
        string detail = m switch
        {
            CircuitRF.Render.DataDisplay.SteppedControl sl =>
                $"{m.KindName} {sl.Domain} {(sl as CircuitRF.Render.DataDisplay.SliderControl)?.Orientation} stops={sl.Stops.Count} value={sl.CurrentValue:G6} {sl.DisplayUnit}"
                + (sl.Domain == CircuitRF.Render.DataDisplay.SliderDomain.Bound ? $" src={sl.SourcePath} cube={sl.CubeName} axis={sl.AxisName}" : ""),
            CircuitRF.Render.DataDisplay.ButtonControl b => $"button {b.Mode} on={b.On} label={b.LabelPlacement}",
            CircuitRF.Render.DataDisplay.ReadoutControl r => $"readout {r.SourceName} {r.Show} {r.Axis} text='{r.Text}'",
            _ => m.KindName,
        };
        Console.WriteLine($"control {m.Name} label='{m.Label}' {m.Size} {m.Width:0}x{m.Height:0} accent={m.Accent ?? "default"} "
                        + $"locked={m.Locked} {detail} problem='{inspector.Problem}' nameError='{inspector.NameError}'");
        if (inspector.IsBound)
            Console.WriteLine($"  sources [{string.Join(" | ", inspector.SourceItems)}]  quantities [{string.Join(" | ", inspector.QuantityItems)}]"
                            + $"  axes [{string.Join(" | ", inspector.AxisItems)}]");
    }
    PrintControl();
    tab.DataDisplay.ControlChanged += _ => PrintControl();
    // Hosted in the real Properties panel, wired as the workspace wires it, so the panel's own routing is what is seen.
    var properties = new CircuitRF.Ui.ViewModels.Dock.PropertiesTool();
    properties.SetActiveDataDisplay(window.ActiveInspector, window);
    content = new CircuitRF.Ui.Views.Properties.PropertiesView { DataContext = properties };
}
else
{
    var plots = tab.DataDisplay.Plots;
    if (plotIndex < 1 || plotIndex > plots.Count)
    {
        Console.Error.WriteLine($"--plot {plotIndex}: the active tab has {plots.Count} plot(s)");
        return 2;
    }
    var shownInspector = plots[plotIndex - 1].Inspector;
    // --section traces|labels|axes: the inspector opened on that section, as the section strip opens it.
    switch (inspectorSection)
    {
        case "labels": shownInspector.ShowLabelsSectionCommand.Execute(null); break;
        case "axes": shownInspector.ShowAxesSectionCommand.Execute(null); break;
    }
    // The limits and labels flyouts a plot whose properties are not edited opens in place of the inspector.
    var shownPlot = plots[plotIndex - 1].PlotVM.Plot;
    content = view switch
    {
        "axes-limits" => new CircuitRF.Ui.Views.DataDisplay.AxesLimitsView
            { DataContext = new AxesLimitsViewModel(shownPlot, () => { }), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top },
        "axes-labels" => new CircuitRF.Ui.Views.DataDisplay.AxesLabelsFlyout
            { DataContext = new AxesLabelsViewModel(shownPlot, () => { }), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top },
        _ => new PlotInspectorView { DataContext = shownInspector },
    };
}

host = new Window { Width = width, Height = height, Content = content };
// The workspace window binds Escape at Window level (DisarmPlacement), and a Window KeyBinding claims the key before it
// is routed. Bound here too, so a scripted --key Escape reaches the display as it does in the application.
host.KeyBindings.Add(new Avalonia.Input.KeyBinding
{
    Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.Escape),
    Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
});
host.Show();
}
Pump();

foreach (var (kind, arg) in steps)
{
    switch (kind)
    {
        case "--click":
        {
            var p = PointOf(arg);
            host.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
            host.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
            break;
        }
        case "--dclick":
        {
            // Two presses at one point with nothing between them: the second is a double-click (an inline editor's way in).
            var p = PointOf(arg);
            for (int k = 0; k < 2; k++)
            {
                host.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
                host.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
            }
            break;
        }
        case "--drag":
        {
            // Pressed, moved in steps — a gesture crosses a click threshold before it becomes a drag — and released.
            // A modifier may lead: "Alt+x0,y0:x1,y1" holds Alt through the whole gesture.
            var mods = RawInputModifiers.None;
            var spec = arg;
            while (spec.IndexOf('+') is var plus and > 0 && !char.IsDigit(spec[0]) && spec[0] != '-')
            {
                string m = spec[..plus];
                mods |= Enum.Parse<RawInputModifiers>(m.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : m, ignoreCase: true);
                spec = spec[(plus + 1)..];
            }
            var ends = spec.Split(':');
            Point a = PointOf(ends[0]), b = PointOf(ends[1]);
            host.MouseDown(a, MouseButton.Left, mods);
            for (int k = 1; k <= 10; k++)
            {
                host.MouseMove(a + (b - a) * (k / 10.0), RawInputModifiers.LeftMouseButton | mods);
                Pump();
            }
            host.MouseUp(b, MouseButton.Left, mods);
            break;
        }
        case "--drag-hold":
        {
            // The same gesture, not released, so a capture shows its live chrome. A modifier may lead, as on --drag.
            var mods = RawInputModifiers.None;
            var spec = arg;
            while (spec.IndexOf('+') is var plus and > 0 && !char.IsDigit(spec[0]) && spec[0] != '-')
            {
                string m = spec[..plus];
                mods |= Enum.Parse<RawInputModifiers>(m.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : m, ignoreCase: true);
                spec = spec[(plus + 1)..];
            }
            var ends = spec.Split(':');
            Point a = PointOf(ends[0]), b = PointOf(ends[1]);
            host.MouseDown(a, MouseButton.Left, mods);
            for (int k = 1; k <= 10; k++)
            {
                host.MouseMove(a + (b - a) * (k / 10.0), RawInputModifiers.LeftMouseButton | mods);
                Pump();
            }
            break;
        }
        case "--key":
        {
            // "Back", "Delete", "Escape", or with modifiers: "Meta+Z", "Ctrl+Shift+A".
            var parts = arg.Split('+');
            var mods  = RawInputModifiers.None;
            foreach (var m in parts[..^1])
                mods |= Enum.Parse<RawInputModifiers>(m.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : m, ignoreCase: true);
            var key = Enum.Parse<Key>(parts[^1], ignoreCase: true);
            host.KeyPress(key, mods, PhysicalKey.None, null);
            host.KeyRelease(key, mods, PhysicalKey.None, null);
            break;
        }
        case "--chars":
        {
            // Typed one character at a time as a keyboard does: the key's down, its text, its up — into whatever has focus. A key
            // a control handled types no text, as in a real window.
            bool taken = false;
            void OnTyped(object? _, KeyEventArgs e) => taken = e.Handled;
            host.AddHandler(InputElement.KeyDownEvent, OnTyped, RoutingStrategies.Bubble, handledEventsToo: true);
            foreach (char ch in arg)
            {
                var key = ch switch
                {
                    >= '0' and <= '9' => Key.D0 + (ch - '0'),
                    >= 'a' and <= 'z' => Key.A + (ch - 'a'),
                    >= 'A' and <= 'Z' => Key.A + (ch - 'A'),
                    '.' => Key.OemPeriod, ' ' => Key.Space, '-' => Key.OemMinus,
                    _ => Key.None,
                };
                taken = false;
                host.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, ch.ToString());
                if (!taken) host.KeyTextInput(ch.ToString());
                host.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, ch.ToString());
                Pump();
            }
            host.RemoveHandler(InputElement.KeyDownEvent, OnTyped);
            if (c3dShown is { } shownVm)
                Console.WriteLine($"  properties error '{shownVm.Properties.Error}', status '{shownVm.StatusMessage}'");
            Console.WriteLine($"--chars '{arg}': focus is {(host.FocusManager?.GetFocusedElement() as Control)?.GetType().Name ?? "none"}" +
                              $"{(host.FocusManager?.GetFocusedElement() is Control { } focusedNow && !focusedNow.IsAttachedToVisualTree() ? " (DETACHED)" : "")} " +
                              $"'{(host.FocusManager?.GetFocusedElement() as TextBox)?.Text}'");
            break;
        }
        case "--shot":
            Capture(arg);
            break;
        case "--c3d-pick" or "--c3d-pick-add":
        {
            // --c3d-pick-add (brief-hzn-10): the same click with Shift, which adds the object to the selection.
            bool add = kind == "--c3d-pick-add";
            // The canvas cannot draw headless, but picking is on the CPU: hover a pixel that shows the object, then the
            // viewer's own Click — the path a real click takes, an armed draw tool and an armed terminal Pick included.
            var v = (c3dShown ?? throw new InvalidOperationException("--c3d-pick needs --c3d-setups")).Viewer;
            var obj = v.Scene.Objects.FirstOrDefault(o => o.Name == arg)
                      ?? throw new InvalidOperationException($"--c3d-pick: no object '{arg}'; the scene has {string.Join(", ", v.Scene.Objects.Select(o => o.Name))}");
            var (vw, vh) = v.ViewSize;
            bool hit = false;
            for (int y = 0; y < vh && !hit; y += 2)
                for (int x = 0; x < vw && !hit; x += 2)
                {
                    var (id, face) = CircuitRF.Render.Scene3D.Scene3DPicking.PairAtPixel(v.Scene, v.View.Camera, x, y, vw, vh, v.View.Visible);
                    if (id != obj.Id) continue;
                    v.Hover(x, y);
                    // OnPicked is internal (the GPU ID pass's answer); the tool has no InternalsVisibleTo, so by reflection.
                    typeof(CircuitRF.Ui.Viewer3D.Viewer3DViewModel).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Single(m => m.Name == "OnPicked" && m.GetParameters().Length == 5)
                        .Invoke(v, [id, face, System.Numerics.Vector3.Zero, true, null]);
                    v.Click(add);
                    hit = true;
                }
            // brief-dfr34-1 — a port inside the board is never the front pixel: hover its projected centre and let the viewer's
            // own ranking (a port first) decide what the click takes.
            if (!hit && obj.Kind == CircuitRF.Render.Scene3D.Scene3DKind.Port && v.Scene.FeaturesOf(obj.Id) is { Table: { } table } f)
            {
                var corners = Enumerable.Range(0, table.Vertices.Length).Select(f.Vertex).ToList();
                var c = new CircuitRF.Engine.Em3d.Point3(corners.Average(p => p.X), corners.Average(p => p.Y), corners.Average(p => p.Z));
                var (px, py, front) = v.View.Camera.Project(v.Scene.ToLocal(c.X, c.Y, c.Z), vw, vh);
                if (front)
                {
                    v.Hover(px, py);
                    var (id, face) = CircuitRF.Render.Scene3D.Scene3DPicking.PairAtPixel(v.Scene, v.View.Camera, px, py, vw, vh, v.View.Visible);
                    typeof(CircuitRF.Ui.Viewer3D.Viewer3DViewModel).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Single(m => m.Name == "OnPicked" && m.GetParameters().Length == 5)
                        .Invoke(v, [id, face, System.Numerics.Vector3.Zero, id != 0, null]);
                    v.Click(false);
                    hit = true;
                    Console.WriteLine($"--c3d-pick: '{arg}' is behind other content; hovered its centre at ({px:F0}, {py:F0}): selection {string.Join(", ", v.Selection.Select(s => v.Scene.Object(s.Object)?.Name))}");
                }
            }
            if (!hit) throw new InvalidOperationException($"--c3d-pick: '{arg}' is not visible from the camera");
            break;
        }
        case "--c3d-menu":
        {
            // The selected Object Tree row's menu (--c3d-row), else the canvas's: every item printed, then the one named run
            // as a click on it does, the scene settled again, and each port row's refusal printed.
            var vm3 = c3dShown ?? throw new InvalidOperationException("--c3d-menu needs --c3d-setups");
            var items = vm3.SelectedTreeItem is { } selRow ? vm3.TreeMenuItems(selRow) : vm3.Viewer.ContextMenuItems();
            Console.WriteLine($"{kind} {arg}: menu [{string.Join(" | ", items.Where(m => !m.IsSeparator).Select(m => m.Enabled ? m.Header : m.Header + " (disabled)"))}]");
            var item = items.FirstOrDefault(m => m.Header == arg) ?? throw new InvalidOperationException($"--c3d-menu: no item '{arg}'");
            item.Run?.Invoke();
            for (var w = System.Diagnostics.Stopwatch.StartNew(); w.Elapsed < TimeSpan.FromSeconds(60) && vm3.AdoptedGeneration != vm3.Viewer.Source.Requested;)
            { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            Pump();
            static IEnumerable<CircuitRF.Ui.ThreeD.C3dTreeItem> WalkRows(CircuitRF.Ui.ThreeD.C3dTreeItem t) => t.Children.SelectMany(WalkRows).Prepend(t);
            foreach (var row in vm3.Tree.SelectMany(g => g.Items).SelectMany(WalkRows).Where(r => r.Kind == "Port"))
                Console.WriteLine($"{kind} {arg}: {row.Name} — {row.Refusal ?? "drawn"}");
            Console.WriteLine($"{kind} {arg}: status '{vm3.StatusMessage}', dirty {vm3.IsDirty}");
            break;
        }
        case "--c3d-boolean-menu":
        {
            // brief-hzn-10 — the canvas's Boolean submenu for the selection as it is, built by the view's own Viewer3DContextMenu
            // (the canvas cannot open its menu headless), opened at x,y with the first item's tooltip showing; every item's
            // state and tip printed.
            var items = (c3dShown ?? throw new InvalidOperationException("--c3d-boolean-menu needs --c3d-setups")).DrawMenuItems()
                .Single(m => m.Header == "Boolean").Children!;
            var menu = new ContextMenu();
            CircuitRF.Ui.Viewer3D.Viewer3DContextMenu.Fill(menu, [.. items], []);
            host.MouseMove(PointOf(arg), RawInputModifiers.None);
            menu.Placement = PlacementMode.Pointer;
            Pump();
            menu.Open(host);
            Pump();
            foreach (var mi in menu.Items.OfType<MenuItem>())
                Console.WriteLine($"{mi.Header}: {(mi.IsEnabled ? "enabled" : "disabled")} — {ToolTip.GetTip(mi)}");
            if (menu.Items.OfType<MenuItem>().FirstOrDefault() is { } first) { ToolTip.SetIsOpen(first, true); Pump(); }
            break;
        }
        case "--hover":
        {
            // "Ctrl+x,y" hovers with the key held.
            var mods = RawInputModifiers.None;
            var at = arg;
            while (at.IndexOf('+') is var plus and > 0)
            {
                string m = at[..plus];
                mods |= Enum.Parse<RawInputModifiers>(m.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : m, ignoreCase: true);
                at = at[(plus + 1)..];
            }
            host.MouseMove(PointOf(at), mods);
            break;
        }
        case "--wait":
        {
            // Real time passes with the dispatcher's MAIN LOOP running, so a DispatcherTimer the view runs fires: RunJobs alone
            // never promotes a timer (an eased scroll's animator stood still under it). Render ticks and layout passes run
            // beside it every 16 ms, as a window's render loop would.
            int ms = int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture);
            using var stopLoop = new CancellationTokenSource();
            var frames = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Normal,
                                             (_, _) => { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); host?.UpdateLayout(); });
            var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Normal, (s, _) =>
            {
                ((DispatcherTimer)s!).Stop();
                stopLoop.Cancel();
            });
            frames.Start();
            stop.Start();
            Dispatcher.UIThread.MainLoop(stopLoop.Token);
            frames.Stop();
            Pump();
            break;
        }
        case "--rclick":
        {
            var p = PointOf(arg);
            host.MouseDown(p, MouseButton.Right, RawInputModifiers.None);
            host.MouseUp(p, MouseButton.Right, RawInputModifiers.None);
            break;
        }
        case "--submenu":
        {
            // Opens a row's submenu and leaves it open, for a --shot.
            var menu = OpenContextMenu() ?? throw new InvalidOperationException("--submenu: no context menu is open");
            var parent = menu.Items.OfType<MenuItem>().First(m => m.Header is string h && h.StartsWith(arg, StringComparison.Ordinal));
            parent.IsSubMenuOpen = true;
            Pump();
            break;
        }
        case "--menu":
        {
            // The item's own Click handler, raised on the real MenuItem the menu was built with; then the menu closes,
            // as a click on an item closes it.
            var menu = OpenContextMenu() ?? throw new InvalidOperationException("--menu: no context menu is open");
            var all = MenuItems(menu.Items.OfType<MenuItem>()).ToList();
            var item = all.FirstOrDefault(m => m.Header is string h && h.StartsWith(arg, StringComparison.Ordinal))
                // "Copy to Layer/Outline": a submenu's row by the text it shows, its header being a swatch and a name.
                ?? (arg.Split('/') is [var parent, var row]
                    ? all.FirstOrDefault(m => m.Header is string h && h.StartsWith(parent, StringComparison.Ordinal))?.Items.OfType<MenuItem>()
                         .FirstOrDefault(m => m.Header is Panel p && p.Children.OfType<TextBlock>().Any(t => t.Text == row))
                    : null);
            if (item is null)
                throw new InvalidOperationException($"--menu '{arg}': the menu has {string.Join(" | ", all.Select(m => m.Header))}");
            if (!item.IsEnabled) Console.WriteLine($"--menu '{arg}': the item is disabled ({ToolTip.GetTip(item)})");
            else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            break;
        }
        case "--type":
        {
            // Name=text with no dialog open types into that named box of the hosted view itself (the 3D Properties panel's).
            var dialog = TopDialog() ?? (imageVm is not null || vendorMode || cem is not null || snp is not null || arg.IndexOf('=') > 0
                ? host : throw new InvalidOperationException("--type: no dialog is open"));
            // Name=text types into the text box of that x:Name (an inline box: SizeInput, DistanceInput); else the dialog's
            // first text box.
            int eq = arg.IndexOf('=');
            var named = eq > 0 ? dialog.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == arg[..eq]) : null;
            string text = named is not null ? arg[(eq + 1)..] : arg;
            var box = named ?? dialog.GetVisualDescendants().OfType<TextBox>().First();
            box.Focus();
            box.SelectAll();
            if (named is not null) named.Text = text; else dialog.KeyTextInput(text);
            break;
        }
        case "--unit":
        {
            // The header's "Unit for new layouts" combo, given the unit as a pick from its own list gives it.
            var combo = host.GetVisualDescendants().OfType<ComboBox>().First(c => c.SelectedItem is LayoutUnit);
            combo.SelectedItem = combo.Items.OfType<LayoutUnit>().First(u => LayoutUnits.Suffix(u) == arg || u.ToString().Equals(arg, StringComparison.OrdinalIgnoreCase));
            break;
        }
        case "--rename-stackup":
        {
            // old=new: the stackup card's own name box, typed into and committed with Enter through its KeyDown handler.
            int eq = arg.IndexOf('=');
            var box = host.GetVisualDescendants().OfType<TextBox>()
                .First(t => t.Tag as string == "Name" && t.DataContext is StackupLayerRowViewModel && t.Text == arg[..eq]);
            box.Focus();
            box.Text = arg[(eq + 1)..];
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });
            break;
        }
        case "--rename-tech":
        {
            // A real double-click on the header's name, then the text typed into whatever took focus — the box, if it
            // opened and focused itself. Enter is left to a following --key Enter, so the open box can be --shot first.
            var label = host.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Text == techVm!.Working.Name && t.FontWeight == Avalonia.Media.FontWeight.SemiBold);
            var c = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), host)!.Value;
            for (int k = 0; k < 2; k++)
            {
                host.MouseDown(c, MouseButton.Left, RawInputModifiers.None);
                host.MouseUp(c, MouseButton.Left, RawInputModifiers.None);
            }
            Pump();
            Console.WriteLine($"focus after double-click: {(host.FocusManager?.GetFocusedElement() as Control)?.Name ?? "none"}");
            host.KeyTextInput(arg);
            break;
        }
        case "--kit-row":
        {
            // allow:<kit> | deny:<kit> | clear:<kit> — a real click on that kit's Allowed box or Clear
            // button in Settings' Generated Artwork list (the "permissions" gdsfactory step).
            var dialog = TopDialog() ?? host;
            int colon = arg.IndexOf(':');
            string verb = arg[..colon], kitName = arg[(colon + 1)..];
            var controls = dialog.GetVisualDescendants().OfType<Control>()
                .Where(c => c.DataContext is CircuitRF.Ui.Views.Dialogs.PCellTrustRow r && r.Name == kitName && c.IsEffectivelyVisible);
            Control target = verb == "clear"
                ? controls.OfType<Button>().First(b => b is not Avalonia.Controls.Primitives.ToggleButton)
                : controls.OfType<CheckBox>().First(cb => (cb.IsChecked == true) != (verb == "allow"));
            var c = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(c, MouseButton.Left, RawInputModifiers.None);
            dialog.MouseUp(c, MouseButton.Left, RawInputModifiers.None);
            Pump();
            Console.WriteLine($"{arg}: recorded {string.Join(", ", CircuitRF.Ui.Layout.PCells.PCellTrustPreferences.Load().Select(kv => $"{Path.GetFileName(kv.Key)}={(kv.Value ? "allowed" : "refused")}"))}");
            break;
        }
        case "--button":
        {
            // A real press and release on the button's centre, in the dialog's own window.
            var dialog = TopDialog() ?? (imageVm is not null || vendorMode || cem is not null || snp is not null || exportData is not null || c3dShown is not null ? host : throw new InvalidOperationException("--button: no dialog is open"));
            var buttons = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            // "Label#n": the n-th button with that label (1-based), for a table with one per row.
            string label = arg;
            int nth = 1;
            if (arg.LastIndexOf('#') is > 0 and var hash && int.TryParse(arg[(hash + 1)..], out int n)) { label = arg[..hash]; nth = n; }
            // A toolbar button's content is an icon beside a TextBlock, so its label is matched too.
            var matches = buttons.Where(b => b.Content is string c && c == label).ToList();
            if (matches.Count == 0) matches = [.. buttons.Where(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label))];
            var button = matches.Count >= nth ? matches[nth - 1]
                : throw new InvalidOperationException($"--button '{arg}': the dialog has {string.Join(" | ", buttons.Select(b => b.Content))}");
            var c = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(c, MouseButton.Left, RawInputModifiers.None);
            dialog.MouseUp(c, MouseButton.Left, RawInputModifiers.None);
            break;
        }
    }
    Pump();
    if (imageVm is not null)
    {
        WaitImage();
        Console.Write($"{kind} {arg}: ");
        PrintImage();
    }
    if (c3dShown?.SetupEditor?.ViewModel is { IsStaticSetup: true } esVm)
        Console.WriteLine($"{kind} {arg}: terminals [{string.Join(" | ", esVm.TerminalRows.Select(r => $"{r.Name}={r.Net}{(r.IsPicking ? " (Pick armed)" : "")}"))}], "
                        + $"ground '{esVm.Ground3DText}', bodies '{esVm.BodiesStatus}', view selection [{string.Join(",", c3dShown.Viewer.SelectedObjects().Select(o => o.Name))}], "
                        + $"status '{c3dShown.StatusMessage}', dialog {(TopDialog() is { } td ? "open" : "closed")}");
    // --editor: what a key or click did to the 3D editor (a copy, a paste), and where the keys go now.
    if (c3dShown is not null && c3dEditor && kind is "--key" or "--click")
        Console.WriteLine($"{kind} {arg}: status '{c3dShown.StatusMessage}', objects {c3dShown.Document.Objects.Count}, "
                        + $"selected [{string.Join(",", c3dShown.SelectedTreeItems.Select(t => t.Name))}], "
                        + $"focus {host?.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"}, "
                        + $"camera distance {c3dShown.Viewer.View.Camera.Distance * 1e3:0.###} mm");
    if (parameterEditor is { IsVendorPart: true } pev)
        Console.WriteLine($"{kind} {arg}: vendor part tuned {pev.IsVendorPartTuned}, optimized {pev.IsVendorPartOptimized}");
    if (techVm is not null) PrintTech($"{kind} {arg}");
    if (csymInspector is not null)
        Console.WriteLine($"{kind} {arg}: fill box '{csymInspector.FieldFillText}', slider {csymInspector.FieldFillSlider:0.#}, "
                        + $"stored {(csymPicked is null ? "-" : (CircuitRF.Design.Symbol.SymbolFill.Of(csymPicked) * 100).ToString("0.#"))} %"
                        + (csymInspector.FillInvalid ? $", refused: {csymInspector.FillError}" : ""));
    if (paletteTool is not null)
        Console.WriteLine($"{kind} {arg}: focus {host.FocusManager?.GetFocusedElement()?.GetType().Name ?? "none"}; armed "
                        + (paletteTool.VendorRows.FirstOrDefault(r => r.IsArmed)?.Part ?? "none")
                        + "; Type menu " + TypeMenuState() + "; selected " + (paletteTool.SelectedCategory?.Breadcrumb ?? "none"));
    if (tuningTool is not null)
    {
        var focused = host.FocusManager?.GetFocusedElement();
        string tag = focused is Control { Tag: CircuitRF.Ui.Tuning.TuningRowViewModel r } ? $" (row {r.Key})" : "";
        Console.WriteLine($"{kind} {arg}: focus {focused?.GetType().Name ?? "none"}{tag}; "
                        + string.Join(", ", tuningTool.Panel.Rows.Select(r => $"{r.Key}={r.ValueBoxText}")));
    }
}

Capture(output!);
return 0;

// brief-dfr30-3 gate 1 — the layout tool strip's geometry in every state: no tool armed, each tool armed in turn by a real
// click on it, a hand via selected, and Other… chosen for its drill. Every control of the strip, the legend and the options
// row must keep one place throughout; exit 1 when any moved.
int StripGeometry()
{
    var v = imageVm!;
    if (!v.DrawToolsShown) { Console.WriteLine("strip: this picture has no drawing tools"); return 1; }
    var strip = host.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "ToolStrip");
    var options = host.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "ToolOptions");
    string Label(Control c) => c switch
    {
        Border b when b.Classes.Contains("pill") => "legend",
        ContentControl { Content: string t } => t,
        ContentControl { Content: StackPanel p } => string.Concat(p.Children.OfType<TextBlock>().Select(t => t.Text)),
        _ => ToolTip.GetTip(c) as string ?? c.GetType().Name,
    };
    List<(string Name, Rect Box)> Read()
    {
        Pump();
        var controls = strip.GetVisualDescendants().OfType<Control>()
                            .Where(c => c.IsEffectivelyVisible && (c is Button || c is Border { Classes: var k } && k.Contains("pill")))
                            .Append(options).ToList();
        return [.. controls.Select(c => (Label(c), new Rect(c.TranslatePoint(default, host)!.Value, c.Bounds.Size)))];
    }
    void Click(string tool)
    {
        var b = strip.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(t => !t.Classes.Contains("legend") && Label(t) == tool);
        var c = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), host)!.Value;
        host.MouseDown(c, MouseButton.Left, RawInputModifiers.None);
        host.MouseUp(c, MouseButton.Left, RawInputModifiers.None);
        Pump();
        WaitImage();
    }
    var states = new List<(string State, List<(string Name, Rect Box)> Boxes)> { ("nothing armed", Read()) };
    foreach (string tool in new[] { "Crop", "Paint Fill", "Via", "Copper", "Outline" })
    {
        Click(tool);
        states.Add(($"{tool} armed ({v.DrawTool})", Read()));
        Click(tool);
    }
    var raster = v.Source!.Raster;
    v.DrawTool = CircuitRF.Ui.Recognition.PictureDrawTool.Via;
    v.PlaceVia(new CircuitRF.Design.Layout.Recognition.Image.PixelPoint(raster.Width / 2.0, raster.Height / 2.0));
    WaitImage();
    v.DrawTool = CircuitRF.Ui.Recognition.PictureDrawTool.None;
    v.SelectedCorrection = v.Corrections.ToList().FindLastIndex(c => c.Kind == CircuitRF.Design.Layout.Recognition.Image.ImageCorrectionKind.Via);
    states.Add(("hand via selected", Read()));
    v.ViaDrill = v.ViaDrillChoices[^1];
    states.Add(($"{v.ViaDrill?.Label} chosen", Read()));
    Click("Via");
    states.Add(("Via armed, Other… chosen", Read()));

    bool same = true;
    var first = states[0].Boxes;
    foreach (var (state, boxes) in states)
    {
        bool ok = boxes.Count == first.Count && boxes.Zip(first).All(p => p.First.Name == p.Second.Name && p.First.Box == p.Second.Box);
        same &= ok;
        Console.WriteLine($"{(ok ? "same " : "MOVED")} {state}: {string.Join(" | ", boxes.Select(b => $"{b.Name} {b.Box.X:0.#},{b.Box.Y:0.#} {b.Box.Width:0.#}×{b.Box.Height:0.#}"))}");
    }
    if (output is not null) Capture(output);
    Console.WriteLine(same ? "strip geometry: identical in every state" : "strip geometry: MOVED");
    return same ? 0 : 1;
}

// A reading is scheduled through the dispatcher, then runs off it and posts back: pump until it has settled.
void WaitImage()
{
    var until = DateTime.UtcNow.AddSeconds(120);
    int quiet = 0;
    while (quiet < 20 && DateTime.UtcNow < until)
    {
        Pump();
        Thread.Sleep(10);
        quiet = imageVm!.IsRecognising || !imageVm.Recognition.IsCompleted ? 0 : quiet + 1;
    }
    Pump();
}

void PrintImage()
{
    var v = imageVm!;
    Console.WriteLine($"{v.Title} | kind {v.EffectiveKind} | make {(v.MakeSchematic ? "schematic" : v.MakeLayout ? "layout" : v.MakeCsv ? "csv" : "touchstone")}"
                    + $" (schematic offered {v.MakeSchematicEnabled}) | scale {v.Scale.ValueText} | tool {v.Scale.Tool}"
                    + $"{(v.Scale.SizeError.Length > 0 ? $" | size error '{v.Scale.SizeError}'" : "")} | prompt '{v.CanvasPromptText}'{(v.CanvasPromptOffersScale ? " + scale buttons" : "")} | status '{v.Status}'");
}

void Pump()
{
    for (int i = 0; i < 8; i++)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        host?.UpdateLayout();
    }
}

// The stackup cards as drawn — each thickness box with the unit label beside it — then every via's span and the
// editor's own problems, which are what the banner shows.
void PrintTech(string when)
{
    Console.WriteLine($"{when}: name '{techVm!.Working.Name}'{(techVm.IsEditingName ? $" (editing: '{techVm.StagedTechName}')" : "")}, "
                    + $"{(techVm.IsDirty ? "unsaved" : "saved")}, unit for new layouts {techVm.DefaultDisplayUnit}");
    foreach (var box in host.GetVisualDescendants().OfType<TextBox>().Where(t => t.Tag as string == "Thickness" && t.IsEffectivelyVisible))
    {
        var label = (box.Parent as Panel)?.Children.SkipWhile(c => c != box).Skip(1).OfType<TextBlock>().FirstOrDefault()?.Text;
        Console.WriteLine($"  {((StackupLayerRowViewModel)box.DataContext!).StagedName}: thickness {box.Text} {label}");
    }
    foreach (var via in techVm.Working.Stackup.Layers.Where(l => l.Kind == StackupKind.Via))
        Console.WriteLine($"  via {via.Name}: {via.SpanFromLayer} -> {via.SpanToLayer}");
    foreach (var problem in techVm.ValidationProblems) Console.WriteLine($"  problem: {problem.Message}");
    if (techVm.ValidationProblems.Count == 0) Console.WriteLine("  problems: none");
}

void Capture(string path)
{
    Pump();
    SnapshotSave.Save(host, path);
    Console.WriteLine($"wrote {path}");
    // --export-picture: Export Picture… of the layout or schematic shown, without the file dialog, with the metadata Settings gives.
    if (exportPicture is not null)
    {
        var metadata = CircuitRF.Ui.Clipboard.PictureMetadata.ForFile();
        if (host.GetVisualDescendants().OfType<LayoutEditorView>().FirstOrDefault() is { } layoutView)
            layoutView.BuildPictureExport(layoutVm!).Write(exportPicture, metadata, new ConsoleSink());
        else if (host.GetVisualDescendants().OfType<CircuitRF.Ui.Views.Content.SchematicView>().FirstOrDefault() is { DataContext: CircuitRF.Ui.Schematic.SchematicDocument shown } schematicView)
            schematicView.BuildPictureExport(shown).Write(exportPicture, metadata, new ConsoleSink());
    }
    if (TopDialog() is { } dialog)
    {
        string d = Path.ChangeExtension(path, ".dialog.png");
        dialog.CaptureRenderedFrame()!.Save(d);
        Console.WriteLine($"wrote {d} ({dialog.Title})");
    }
    // A popup that opened as a top level of its own (rather than in the window's overlay layer).
    var popups = new List<TopLevel>();
    foreach (var w in new Window[] { host }.Concat(host.OwnedWindows))
        foreach (var root in w.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>()
                              .Where(p => p.IsOpen && p.Child is not null).Select(p => TopLevel.GetTopLevel(p.Child)).OfType<TopLevel>())
            if (!popups.Contains(root) && !ReferenceEquals(root, w)) popups.Add(root);
    foreach (var (root, k) in popups.Select((r, k) => (r, k)))
    {
        string pp = Path.ChangeExtension(path, k == 0 ? ".popup.png" : $".popup{k + 1}.png");
        root.CaptureRenderedFrame()!.Save(pp);
        Console.WriteLine($"wrote {pp}");
    }
}

// The palette's Type menu: open or not, and the size its presenter laid out at — a menu that opens with no
// items lays out a couple of pixels wide, which is how an empty menu shows up here.
string TypeMenuState()
{
    var button = host.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "TypeButton");
    if (button?.Flyout is not MenuFlyout flyout) return "absent";
    var popup = typeof(Avalonia.Controls.Primitives.PopupFlyoutBase).GetProperty("Popup",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(flyout) as Avalonia.Controls.Primitives.Popup;
    var size = popup?.Child?.Bounds.Size;
    return $"{(flyout.IsOpen ? "open" : "closed")}, {flyout.Items.Count} items, presenter {size?.Width:0}x{size?.Height:0}";
}

// The vendor-library views, built as the workspace builds them (see the usage note at the top).
Window VendorView()
{
    string? ws = palette ?? archive ?? manageLibraries
              ?? (schematic is not null ? CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(schematic)) : null);
    if (ws is not null) IndexVendorLibraries(ws);

    if (projectTree is not null)
    {
        var tree = projectTreeTool = new CircuitRF.Ui.ViewModels.Dock.ProjectTreeTool();
        if (treeMenu is not null) tree.SetActions(new WorkspaceViewModel());   // HZN-3: a menu's items answer as the workspace's actions do
        tree.SetWorkspace(projectTree);
        tree.FilterState.NewestFirst = treeNewest;
        return new Window { Width = sizeGiven ? width : 320, Height = sizeGiven ? height : 360,
                            Content = new CircuitRF.Ui.Views.ProjectTree.ProjectTreeView { DataContext = tree } };
    }
    if (palette is not null)
    {
        var tool = paletteTool = new PaletteTool();
        tool.SetPlacementService(new CircuitRF.Ui.Schematic.PlacementService());   // so a row arms, as in the shell
        tool.SetVendorLibraries(VendorLibrariesOf(palette));
        if (paletteCategory is not null)
            tool.SelectedCategory = tool.Categories.FirstOrDefault(c => c.DisplayName == paletteCategory)
                ?? throw new InvalidOperationException($"--category '{paletteCategory}': {string.Join(", ", tool.Categories.Select(c => c.DisplayName))}");
        if (paletteSearch is not null) tool.SearchQuery = paletteSearch;
        return new Window { Width = sizeGiven ? width : 300, Height = sizeGiven ? height : 640,
                            Content = new CircuitRF.Ui.Views.Palette.PaletteToolView { DataContext = tool } };
    }
    if (schematic is not null)
    {
        var (model, _, _) = SchematicPersistence.LoadFromFile(schematic);
        var vm = new SchematicViewModel(model, messageSink: new ConsoleSink());
        CircuitRF.Ui.Schematic.DcOpRun? dcRun = null;
        if (args.Contains("--dc-op"))
        {
            var ext = NetExtractor.Extract(model, "tb", DiskCellResolver.Instance);
            var nl  = new CircuitRF.Core.Elaboration.Elaborator(ext.Library).Elaborate(ext.TestBench);
            var dc  = CircuitRF.Engine.DcResultPacker.Pack(CircuitRF.Engine.NonlinearDcEngine.Run(nl), nl);
            dcRun = new(ext, dc, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        // The surfaces the shell gives every session (WorkspaceViewModel): the Tuning, Yield and Optimizer panels
        // following this schematic, so the Inspector shows the Tune, Tolerance and Optimize toggles it shows there.
        var tuningPanel = new CircuitRF.Ui.Tuning.TuningPanelViewModel();
        var yieldPanel  = new CircuitRF.Ui.Yield.YieldPanelViewModel();
        var optPanel    = new CircuitRF.Ui.Optimization.OptimizerPanelViewModel();
        tuningPanel.SetActiveSchematic(vm, Path.GetFileName(schematic));
        yieldPanel.SetActiveSchematic(vm, Path.GetFileName(schematic));
        optPanel.SetActiveSchematic(vm, Path.GetFileName(schematic));
        vm.Tuning    = new CircuitRF.Ui.Tuning.TuningSurfaceRelay(() => tuningPanel);
        vm.Tolerance = new CircuitRF.Ui.Yield.ToleranceSurfaceRelay(() => yieldPanel);
        vm.Optimize  = new CircuitRF.Ui.Optimization.OptimizeSurfaceRelay(() => optPanel);
        var editor = new ParameterEditorViewModel();
        parameterEditor = editor;
        var target = select is null ? null : model.Components.FirstOrDefault(c => c.InstanceName == select)
            ?? throw new InvalidOperationException($"--select '{select}': {string.Join(", ", model.Components.Select(c => c.InstanceName))}");
        if (target is not null) editor.SetTargetDirect(vm, target, showClose: parameterDialog);
        // The dialog a double-click on the part opens (SchematicView.OpenParameterEditorFor), at its own width.
        if (parameterDialog)
            return new CircuitRF.Ui.Views.Dialogs.ParameterEditorDialog { DataContext = editor };
        var doc = new CircuitRF.Ui.Schematic.SchematicDocument(Path.GetFileNameWithoutExtension(schematic), vm, schematic)
            { Hierarchy = new SnapshotHierarchy() };
        doc.SetDcOperatingPoint(dcRun);
        doc.ShowDcOp = dcRun is not null;
        if (Array.IndexOf(args, "--push") is >= 0 and var push)
            foreach (string name in args[push + 1].Split('.'))
            {
                var parent = doc.ActiveViewModel.EditModel;
                var child  = SchematicPersistence.LoadFromFile(HierarchyResolver.ResolvePrimaryPath(parent.Components.First(c => c.InstanceName == name), parent)!).model;
                doc.PushIn(new SchematicViewModel(child, messageSink: new ConsoleSink()), name);
            }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"*,{inspectorWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)}") };
        grid.Children.Add(new CircuitRF.Ui.Views.Content.SchematicView { DataContext = doc });
        Control pe = new CircuitRF.Ui.Views.ParameterEditor.ParameterEditorView { DataContext = editor };
        // --shape-inspector: the first free shape selected, with the Properties panel's Shape inspector in the column.
        if (args.Contains("--shape-inspector") && model.CanvasObjects.OfType<EditablePrimitive>().FirstOrDefault() is { } shape)
        {
            vm.Selection.SetAll([shape.Id]);
            var shapeInspector = new SchematicShapeInspectorViewModel();
            shapeInspector.SetContext(vm);
            pe = new CircuitRF.Ui.Views.Properties.SchematicShapeInspectorView { DataContext = shapeInspector };
        }
        Grid.SetColumn(pe, 1);
        grid.Children.Add(pe);
        var window = new Window { Width = sizeGiven ? width : 1200, Height = sizeGiven ? height : 720, Content = grid };
        window.Opened += (_, _) => Dispatcher.UIThread.Post(doc.RequestZoomToFit);
        // --edit-text: the inline editor open on the schematic's first text, as a double-click opens it.
        if (args.Contains("--edit-text") && model.CanvasObjects.OfType<EditableText>().FirstOrDefault() is { } editedText)
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                var view = grid.Children.OfType<CircuitRF.Ui.Views.Content.SchematicView>().First();
                typeof(CircuitRF.Ui.Views.Content.SchematicView).GetMethod("OnCanvasTextDoubleTapped", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(view, [null, editedText]);
            }, DispatcherPriority.Background);
        return window;
    }
    if (csym is not null)
    {
        // The symbol editor beside its Properties inspector, as the shell docks them, with one shape selected by a
        // click through the editor's own pointer handling: --pick x,y in symbol coordinates, else the centre of the
        // first tinted shape (whose inside is part of it), else nothing selected.
        var symbol = CircuitRF.Design.Symbol.SymbolPersistence.LoadFromFile(csym);
        var editable = CircuitRF.Ui.Schematic.EditableSymbol.FromSymbol(symbol);
        var vm = new SymbolEditorViewModel(editable);
        (double X, double Y)? pick = null;
        if (csymPick is { } p)
        {
            var xy = p.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            pick = (xy[0], xy[1]);
        }
        else if (symbol.Primitives.FirstOrDefault(p => CircuitRF.Design.Symbol.SymbolFill.Of(p) is > 0 and < 1) is { } tinted)
        {
            var (x0, y0, x1, y1) = CircuitRF.Design.Symbol.SymbolGeometry.BboxOf(tinted);
            pick = ((x0 + x1) / 2, (y0 + y1) / 2);
        }
        if (pick is { } at)
        {
            vm.OnPointerPressed(at.X, at.Y, KeyModifiers.None);
            vm.OnPointerReleased(at.X, at.Y);
        }
        var inspector = csymInspector = new SymbolPrimitiveInspectorViewModel();
        inspector.SetContext(vm);
        if (vm.Overlay.SelectedIndices.Count == 1) csymPicked = editable.Primitives[vm.Overlay.SelectedIndices.First()];
        Console.WriteLine($"selected: {(pick is null ? "nothing" : $"at {pick}")}; fill row {inspector.ShowFill}: {inspector.FieldFillText}");
        var doc = new CircuitRF.Ui.Schematic.SymbolEditorDocument(Path.GetFileNameWithoutExtension(csym), vm);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,300") };
        grid.Children.Add(new CircuitRF.Ui.Views.Content.SymbolEditorView { DataContext = doc });
        var props = new CircuitRF.Ui.Views.Properties.SymbolPrimitiveInspectorView { DataContext = inspector };
        Grid.SetColumn(props, 1);
        grid.Children.Add(props);
        var window = new Window { Width = sizeGiven ? width : 1100, Height = sizeGiven ? height : 640, Content = grid };
        window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            window.GetVisualDescendants().OfType<CircuitRF.Ui.Controls.SymbolEditorCanvas>().FirstOrDefault()?.ZoomToFit());
        return window;
    }
    if (placeInstance3d is not null)
    {
        var picker = new CircuitRF.Ui.Views.Dialogs.InstanceCellPickerDialog(
            placeInstance3d, Path.Combine(placeInstance3d, "Top", "3d"), null, CircuitRF.Design.Cells.ViewType.ThreeD, true);
        if (sizeGiven) { picker.Width = width; picker.Height = height; }
        return picker;
    }
    if (archive is not null)
    {
        var dialog = new CircuitRF.Ui.Views.Dialogs.ArchiveWorkspaceDialog(CircuitRF.Ui.Archive.WorkspaceArchiveScanner.Scan(archive), new ConsoleSink());
        if (sizeGiven) { dialog.Width = width; dialog.Height = height; }
        return dialog;
    }
    return new Window { Width = sizeGiven ? width : 900, Height = sizeGiven ? height : 600 };
}

void OpenManageLibraries(string ws)
{
    var cws = CircuitRF.Design.Workspace.WorkspacePersistence.LoadFromFile(Path.Combine(ws, ".cws"));
    var ctx = new CircuitRF.Ui.Views.Dialogs.ManagePdksDialog.Context(
        ws, cws.PdkRefs ?? [], [], () => { }, _ => { }, () => { }, (l, t) => Console.WriteLine($"[{l}] {t}"),
        VendorRefs: cws.VendorLibraries ??= [],
        AddProcessKit: kit => (CircuitRF.Design.ProcessKits.ProcessKits.AddTo(cws, ws, kit, useTechnology: false), null));
    _ = CircuitRF.Ui.Views.Dialogs.ManagePdksDialog.ShowAsync(host, ctx);
    Pump();
    foreach (string press in libraryPress)
    {
        var button = host.OwnedWindows.SelectMany(w => w.GetVisualDescendants().OfType<Button>()).First(b => b.IsVisible && b.Content as string == press);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 40; i++) { Pump(); System.Threading.Thread.Sleep(25); }
    }
}

// The gdsfactory import's views, each opened as the application opens it (brief-gdf-2 §6).
bool OpenGdsfactory(string step)
{
    var python = gdsfactoryPython ?? "python3";
    var tree = gdsfactoryKit is null ? null : CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitDiscovery.FindSourceTree(gdsfactoryKit);
    switch (step)
    {
        case "prompt":
            _ = CircuitRF.Ui.Views.Dialogs.PdkImportPromptDialog.PickAsync(host);
            break;
        case "pick":
            _ = CircuitRF.Ui.Views.Dialogs.GdsfactoryKitDialog.PickKitAsync(host, [python]);
            break;
        case "interpreter":
            _ = CircuitRF.Ui.Views.Dialogs.GdsfactoryKitDialog.PickInterpreterAsync(host, tree?.Module ?? "synthkit", [python]);
            break;
        case "trust":
        {
            string dir = Path.Combine(Path.GetTempPath(), "ws", $"{tree?.Module ?? "synthkit"}-pcells");
            var kit = new CircuitRF.Design.Layout.PCells.Wire.PCellKit(dir, Path.Combine(dir, "kit_entry.py"))
            {
                Module = tree?.Module ?? "synthkit", ModuleVersion = "0.4.1",
                Location = tree?.InstalledDirectory ?? "/opt/envs/rf/lib/python3.12/site-packages/synthkit",
                Interpreter = python,
            };
            kit = kit with { TrustKey = kit.Location! };
            _ = CircuitRF.Ui.Views.Dialogs.PCellTrustDialog.ShowAsync(host, [kit]);
            break;
        }
        case "report" or "report-open":
        {
            if (tree is null) { Console.Error.WriteLine("--gdsfactory report needs --kit <source tree>"); return false; }
            var report = CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitImport.ReadReport(python, tree, out var problem);
            if (report is null) { Console.Error.WriteLine($"no report: {problem}"); return false; }
            Console.WriteLine(report.Tally());
            // Two of the kit's parts declaring the two models the synthetic kit's cells declare: one the
            // cell covers, one asking for a parameter the cell does not take — so both pairing rows show.
            IReadOnlyList<CircuitRF.Design.Schematic.PaletteItem> parts =
            [
                new(SymbolKind.Generic, 2, "synth_res_part", ComponentCategory.Other, [], false,
                    Pdk: new CircuitRF.Design.Schematic.PdkPartRef("upstream", "synth_res_part", ModelName: "synth_res", ParameterNames: ["size", "count"])),
                // Two parts on one model, each asking for something the cell does not take: refused.
                new(SymbolKind.Generic, 2, "synth_cap_part", ComponentCategory.Other, [], false,
                    Pdk: new CircuitRF.Design.Schematic.PdkPartRef("upstream", "synth_cap_part", ModelName: "synth_cap", ParameterNames: ["w", "l"])),
                new(SymbolKind.Generic, 2, "synth_cap_rf_part", ComponentCategory.Other, [], false,
                    Pdk: new CircuitRF.Design.Schematic.PdkPartRef("upstream", "synth_cap_rf_part", ModelName: "synth_cap", ParameterNames: ["length", "w"])),
            ];
            var kits = report.Offered.ToDictionary(c => c, _ => "synthkit-pcells");
            var parameters = report.Parameters.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value);
            var composed = CircuitRF.Ui.Schematic.KitPaletteMerge.Compose(parts, kits, report.Models, parameters);
            var pairings = CircuitRF.Ui.Schematic.KitPaletteMerge.ExplainModelPairings(composed, report.Models, parameters);
            // The technology offer, read as the application reads it (brief-gdf-3 R-gdf3-3a).
            var stack = CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitImport.ReadTechnology(python, tree, out _, out var techProblem);
            if (techProblem is not null) Console.WriteLine($"technology: {techProblem}");
            var offer = stack is { Stack.Count: > 0 }
                ? new CircuitRF.Ui.Views.Dialogs.GdsfactoryImportReportDialog.TechnologyOffer(stack.Stack.Count, stack.Materials.Count, tree.Module + ".ctech")
                : null;
            // The kit's drawings made into symbols, as Import PDK makes them, into a scratch kit folder (brief-gdf-4).
            string symbolFolder = Path.Combine(Path.GetTempPath(), "crf-gdf4-report-" + Guid.NewGuid().ToString("N")[..8]);
            var symbols = CircuitRF.Design.Schematic.KitGlyphSymbol.Install(symbolFolder, report);
            Console.WriteLine(symbols.Tally());
            var dialog = CircuitRF.Ui.Views.Dialogs.GdsfactoryImportReportDialog.Build(tree, report, null, pairings, allowed: true, offer, symbols);
            // report: as it first opens, every section collapsed; report-open: every section but the
            // long list of offered cells expanded, so the rest is on screen.
            if (step == "report-open")
                foreach (var expander in dialog.GetLogicalDescendants().OfType<Expander>().Skip(1)) expander.IsExpanded = true;
            _ = dialog.ShowDialog(host);
            if (step == "report-open")
            {
                Pump();
                dialog.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
            }
            break;
        }
        case "pdk-report":
        {
            // The ordinary Import PDK report for a folder, as File ▸ Import PDK opens it — through the one
            // import both callers run, into a scratch workspace (brief-gdf-6 R-gdf6-2). On a folder holding
            // a kit tree and a gdsfactory package it says that both are imported, and from where.
            if (gdsfactoryKit is null) { Console.Error.WriteLine("--gdsfactory pdk-report needs --kit <kit folder>"); return false; }
            string scratch = Path.Combine(Path.GetTempPath(), "crf-gdf6-report-" + Guid.NewGuid().ToString("N")[..8]);
            var created = CircuitRF.Design.Workspace.WorkspaceCreate.Create(scratch, "ws", technologyId: null);
            var result = CircuitRF.Design.Schematic.PdkWorkspaceImport.Import(gdsfactoryKit, created.CwsPath);
            Console.WriteLine(CircuitRF.Design.Schematic.PdkWorkspaceImport.TallySentence(result.Report));
            Console.WriteLine(result.Gdsfactory is { } gf ? $"gdsfactory half: {gf.Module} at {gf.InstalledDirectory}" : "no gdsfactory half");
            _ = CircuitRF.Ui.Views.Dialogs.PdkImportReportDialog.ShowAsync(host, result.Report);
            break;
        }
        case "tech-overwrite":
        {
            // "Also build the kit's technology" over a .ctech of the same name (brief-gdf-3 R-gdf3-3a): the
            // merge question File ▸ Import ▸ Technology asks, against an existing file someone has edited
            // (a recoloured layer and a renamed slab), so the conflicts it lists are real ones.
            if (tree is null) { Console.Error.WriteLine("--gdsfactory tech-overwrite needs --kit <source tree>"); return false; }
            var stack = CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitImport.ReadTechnology(python, tree, out var table, out var problem);
            if (stack is null) { Console.Error.WriteLine($"no technology: {problem}"); return false; }
            var built = CircuitRF.Design.Layout.TechImport.GdsfactoryStackConverter.Convert(stack, table, tree.Module);
            Console.WriteLine(built.Summary);
            var existing = TechPersistence.Deserialize(TechPersistence.Serialize(built.Technology));
            if (existing.Layers.Count > 0) existing.Layers[0].Color = new CircuitRF.Design.Theming.Rgba(200, 40, 40);
            if (existing.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor) is { } c) c.SigmaSm = 5.8e7;
            var sections = CircuitRF.Ui.Layout.TechnologyMerge.SectionsPresentIn(built.Technology);
            var conflicts = CircuitRF.Ui.Layout.TechnologyMerge.FindConflicts(existing, built.Technology, sections);
            _ = new CircuitRF.Ui.Views.Dialogs.TechnologyMergeDialog(tree.Module + ".ctech", sections, isReimport: true, conflicts)
                .ShowDialog<CircuitRF.Ui.Views.Dialogs.TechnologyMergeResult?>(host);
            break;
        }
        case "cell":
        {
            // A real gdsfactory cell, generated through the worker, placed in --clay's layout: the
            // palette tile beside the layout, and the cell's parameter dialog with each row's tooltip.
            if (clay is null) { Console.Error.WriteLine("--gdsfactory cell needs --clay <layout in a workspace that declares the kit>"); return false; }
            string ws = CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(clay)!)
                        ?? throw new InvalidOperationException($"'{clay}' is not in a workspace");
            var resolver = new CircuitRF.Design.Layout.PCells.Wire.PCellWorkerResolver(ws,
                report: m => Console.WriteLine($"[pcell] {m}"),
                trust: _ => CircuitRF.Design.Layout.PCells.Wire.PCellTrustDecision.Allowed,
                moduleInterpreter: _ => python);
            CircuitRF.Design.Layout.PCells.PCellRegistry.AddResolver(resolver);
            string cellId = gdsfactoryCell ?? "kinds";

            var model = LayoutPersistence.LoadFromFile(clay);
            var vm = new LayoutEditorViewModel(model, clay, new ConsoleSink());
            var (resolution, _) = TechnologyResolver.ResolveForDocument(model.TechRef, clay, null, new TechnologyCache());
            vm.Technology = resolution.Tech;
            if (!vm.PlacePCell(cellId, resolver.DeclaredDefaults(cellId) ?? new Dictionary<string, CircuitRF.Design.Layout.PCells.PCellValue>(), 0, 0))
            { Console.Error.WriteLine($"'{cellId}' could not be placed"); return false; }

            var models = new Dictionary<string, string>();
            foreach (var gid in resolver.KnownGeneratorIds)
                if (resolver.DeclaredDefaults(gid)?.FirstOrDefault(kv => kv.Key == "model") is { Key: not null } m)
                    models[gid] = m.Value.ToString().Split(':').Last();
            var tool = new PaletteTool();
            tool.SetPdkParts(CircuitRF.Ui.Schematic.KitPaletteMerge.Compose([], resolver.KitNameByGeneratorId, models));
            tool.SearchQuery = cellId;

            var doc = new LayoutDocument(Path.GetFileName(clay), vm, clay);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*") };
            grid.Children.Add(new CircuitRF.Ui.Views.Palette.PaletteToolView { DataContext = tool });
            var editor = new LayoutEditorView { DataContext = doc };
            Grid.SetColumn(editor, 1);
            grid.Children.Add(editor);
            host.Content = grid;
            host.Width = 1100; host.Height = 640;
            Pump();
            host.GetVisualDescendants().OfType<LayoutCanvas>().FirstOrDefault()?.ZoomToFit();

            var props = new LayoutShapePropertiesViewModel();
            props.SetContext(vm);
            props.PinToInstance(0);
            foreach (var row in props.PCellParamRows?.ToList() ?? [])
                Console.WriteLine($"row {row.Label}: {row.ValueText}  tip: {row.Tip ?? "(none)"}");
            var dialog = new CircuitRF.Ui.Views.Dialogs.LayoutPCellParameterDialog { DataContext = props };
            dialog.Show(host);
            Pump();
            // The tooltip of the first real-valued row, open, so the capture shows it.
            if (dialog.GetVisualDescendants().OfType<TextBlock>()
                      .FirstOrDefault(t => t.DataContext is PCellParamRowViewModel r && r.Tip is { } tip
                                           && tip.Contains("kit units") && ToolTip.GetTip(t) is not null) is { } label)
                ToolTip.SetIsOpen(label, true);
            break;
        }
        case "symbols":
        {
            // brief-gdf-4: the kit's own drawings made into symbols as Import PDK makes them — the real bridge
            // report, KitGlyphSymbol.Install into a fresh workspace's kit folder — then mounted as the workspace
            // mounts them, each placed on a schematic through the placement path, beside the palette tiles.
            if (tree is null) { Console.Error.WriteLine("--gdsfactory symbols needs --kit <source tree>"); return false; }
            var report = CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitImport.ReadReport(python, tree, out var problem);
            if (report is null) { Console.Error.WriteLine($"no report: {problem}"); return false; }
            string parent = Path.Combine(Path.GetTempPath(), "crf-gdf4-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(parent);
            string ws = CircuitRF.Design.Workspace.WorkspaceCreate.Create(parent, "glyphs", null).WorkspaceDir;
            string folder = CircuitRF.Design.Layout.PCells.Wire.GdsfactoryKitImport.Declare(ws, tree, out var declareProblem, out _)
                            ?? throw new InvalidOperationException(declareProblem);
            var installed = CircuitRF.Design.Schematic.KitGlyphSymbol.Install(folder, report);
            Console.WriteLine(installed.Tally());
            foreach (var (cell, text, warning) in installed.Lines) Console.WriteLine($"{(warning ? "warning" : "note")}: {cell}: {text}");

            string kitName = Path.GetFileName(folder);
            var parts = new List<CircuitRF.Design.Schematic.PdkKitPart>();
            var tiles = new List<CircuitRF.Design.Schematic.PaletteItem>();
            foreach (string cell in report.Offered)
                if (CircuitRF.Design.Schematic.PCellKitSchematicParts.TryBuild(kitName, cell, folder, null, out var partProblem) is { } part)
                {
                    parts.Add(part);
                    tiles.Add(CircuitRF.Design.Schematic.PCellKitSchematicParts.PaletteItemFor(kitName, part));
                    foreach (var pin in part.Symbol.Pins) Console.WriteLine($"{cell}: pin {pin.Name} at ({pin.LocalX}, {pin.LocalY}) {pin.NameAlign}");
                }
                else if (partProblem is not null) Console.WriteLine($"{cell}: {partProblem}");
            CircuitRF.Design.Schematic.PdkKitRegistry.SetPCellParts(ws, kitName, parts);
            var composed = CircuitRF.Ui.Schematic.KitPaletteMerge.Compose(tiles, report.Offered.ToDictionary(c => c, _ => kitName));

            var tool = new PaletteTool();
            tool.SetPlacementService(new CircuitRF.Ui.Schematic.PlacementService());
            tool.SetPdkParts(composed);
            // The kit's own heading, where a user browsing the kit finds its tiles.
            tool.SelectedCategory = tool.Categories.FirstOrDefault(c => c.DisplayName == kitName) ?? tool.SelectedCategory;
            if (gdsfactoryCell is not null) tool.SearchQuery = gdsfactoryCell;
            Console.WriteLine($"palette: {string.Join(", ", tool.Categories.Select(c => c.DisplayName))}");

            string schDir = Path.Combine(ws, "glyphs");
            Directory.CreateDirectory(schDir);
            var model = new SchematicEditModel { SchematicDirectory = schDir };
            var vm = new SchematicViewModel(model, messageSink: new ConsoleSink());
            double x = 0;
            foreach (var part in parts)
            {
                Await(vm.CommitCellPlacementAsync(CircuitRF.Design.Schematic.PdkKitRegistry.RefFor(kitName, part.PartId), x, 0, SymbolRotation.R0));
                x += 800;
            }
            vm.Selection.Clear();
            var doc = new CircuitRF.Ui.Schematic.SchematicDocument("glyphs", vm, Path.Combine(schDir, "glyphs.csch"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*") };
            grid.Children.Add(new CircuitRF.Ui.Views.Palette.PaletteToolView { DataContext = tool });
            var view = new CircuitRF.Ui.Views.Content.SchematicView { DataContext = doc };
            Grid.SetColumn(view, 1);
            grid.Children.Add(view);
            host.Content = grid;
            host.Width = sizeGiven ? width : 1200; host.Height = sizeGiven ? height : 560;
            Pump();
            doc.RequestZoomToFit();
            break;
        }
        case "palette":
        {
            // brief-gdf-5: a workspace's kit section of the Library palette as a workspace open composes it — every
            // referenced kit's own parts, then its generators (gdsfactory or otherwise) with their declared models and
            // parameters, the parts synthesised from a kit's own drawings, then KitPaletteMerge — and the tiles counted:
            // symbol and artwork, symbol only, layout only. Every kit is allowed to run, as a user who said Allow.
            if (gdsfactoryWorkspace is null) { Console.Error.WriteLine("--gdsfactory palette needs --workspace <dir>"); return false; }
            string ws = gdsfactoryWorkspace;
            var refs = CircuitRF.Design.Workspace.WorkspacePersistence.LoadFromFile(Path.Combine(ws, ".cws")).PdkRefs ?? [];
            var roots = CircuitRF.Ui.Schematic.PdkReferenceManager.LibraryRootsIn(ws, refs);
            var parts = new List<PaletteItem>();
            foreach (var r in refs.Where(x => !x.IsLibraryOnly))
            {
                var read = PdkWorkspaceImport.ReadReferenced(r, ws, roots);
                if (read.Outcome is not { } outcome) { Console.WriteLine($"{r.Provider}: not loaded: {read.Refusal ?? "missing"}"); continue; }
                PdkKitRegistry.SetKit(ws, r.Provider, outcome.Parts ?? [], outcome.OsdiModels);
                parts.AddRange(outcome.Items);
            }

            var resolver = new CircuitRF.Design.Layout.PCells.Wire.PCellWorkerResolver(ws,
                report: m => Console.WriteLine($"[pcell] {m}"),
                trust: _ => CircuitRF.Design.Layout.PCells.Wire.PCellTrustDecision.Allowed,
                moduleInterpreter: _ => python);
            CircuitRF.Design.Layout.PCells.PCellRegistry.AddResolver(resolver);
            var builtIn = new HashSet<string>(CircuitRF.Design.Layout.PCells.PCellRegistry.KnownGeneratorIds, StringComparer.OrdinalIgnoreCase);
            var kits = resolver.KitNameByGeneratorId.Where(kv => !builtIn.Contains(kv.Key))
                                                     .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            var synthesised = new List<PaletteItem>();
            var mounted = new Dictionary<string, List<PdkKitPart>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (gid, kitName) in kits)
            {
                if (resolver.DeclaredDefaults(gid) is { } d)
                {
                    names[gid] = [.. d.Keys];
                    if (d.FirstOrDefault(kv => string.Equals(kv.Key, "model", StringComparison.OrdinalIgnoreCase)) is { Key: not null } hit
                        && hit.Value.ToString() is { Length: > 0 } raw)
                        models[gid] = (raw.IndexOf(':') is var colon and >= 0 ? raw[(colon + 1)..] : raw).Trim();
                }
                if (PCellKitSchematicParts.TryBuild(kitName, gid, resolver.KitDirectoryByGeneratorId.GetValueOrDefault(gid),
                                                    resolver.DeclaredParameters(gid), out _) is { } part)
                {
                    (mounted.TryGetValue(kitName, out var list) ? list : mounted[kitName] = []).Add(part);
                    synthesised.Add(PCellKitSchematicParts.PaletteItemFor(kitName, part));
                }
            }
            foreach (var (kitName, list) in mounted) PdkKitRegistry.SetPCellParts(ws, kitName, list);
            foreach (var g in kits.GroupBy(kv => kv.Value)) Console.WriteLine($"generators {g.Key}: {g.Count()}");
            var claimed = parts.Where(i => i.Pdk is not null).Select(i => (i.Pdk!.KitName, i.Pdk.PartId)).ToHashSet();
            IReadOnlyList<PaletteItem> withSymbols = [.. parts, .. synthesised.Where(i => !claimed.Contains((i.Pdk!.KitName, i.Pdk.PartId)))];
            var composed = CircuitRF.Ui.Schematic.KitPaletteMerge.Compose(withSymbols, kits, models, names);

            // A layout-only tile carries a PdkPartRef too (named after its generator), so "has a symbol" is "was
            // one of the parts that went in", never "has a Pdk".
            var symbolled = withSymbols.Where(i => i.Pdk is not null).Select(i => (i.Pdk!.KitName, i.Pdk.PartId)).ToHashSet();
            bool HasSymbol(PaletteItem i) => i.Pdk is { } r && symbolled.Contains((r.KitName, r.PartId));
            foreach (var group in composed.GroupBy(i => i.Pdk?.KitName ?? "?"))
                Console.WriteLine($"palette {group.Key}: {group.Count(i => HasSymbol(i) && i.PCellGeneratorId is not null)} symbol and artwork, " +
                                  $"{group.Count(i => HasSymbol(i) && i.PCellGeneratorId is null)} symbol only, " +
                                  $"{group.Count(i => !HasSymbol(i) && i.PCellGeneratorId is not null)} layout only");

            var tool = new PaletteTool();
            tool.SetPlacementService(new CircuitRF.Ui.Schematic.PlacementService());
            tool.SetPdkParts(composed);
            if (paletteCategory is not null)
                tool.SelectedCategory = tool.Categories.FirstOrDefault(c => c.DisplayName == paletteCategory) ?? tool.SelectedCategory;
            if (gdsfactoryCell is not null) tool.SearchQuery = gdsfactoryCell;
            Console.WriteLine($"palette headings: {string.Join(", ", tool.Categories.Select(c => c.DisplayName))}");
            // --cell naming parts with symbols (comma-separated): each placed on a schematic through the placement path,
            // so its symbol can be looked at at full size — beside the palette for one, in a row on their own for several.
            var toPlace = (gdsfactoryCell ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => composed.FirstOrDefault(i => HasSymbol(i) && string.Equals(i.Pdk!.PartId, n, StringComparison.OrdinalIgnoreCase)))
                .Where(i => i is not null).Select(i => i!.Pdk!).ToList();
            if (toPlace.Count > 0)
            {
                string schDir = Path.Combine(ws, "palette-snapshot");
                Directory.CreateDirectory(schDir);
                var model = new SchematicEditModel { SchematicDirectory = schDir };
                var vm = new SchematicViewModel(model, messageSink: new ConsoleSink());
                foreach (var part in toPlace)
                    if (PdkKitRegistry.Find(PdkKitRegistry.RefFor(part.KitName, part.PartId), ws) is { } kp)
                        Console.WriteLine($"pins {part.PartId}: {string.Join(" ", kp.Symbol.Pins.Select(p => $"{p.Name}({p.LocalX:0.##},{p.LocalY:0.##})"))}");
                for (int k = 0; k < toPlace.Count; k++)
                    Await(vm.CommitCellPlacementAsync(PdkKitRegistry.RefFor(toPlace[k].KitName, toPlace[k].PartId), k * 600, 0, SymbolRotation.R0));
                vm.Selection.Clear();
                var doc = new CircuitRF.Ui.Schematic.SchematicDocument("palette", vm, Path.Combine(schDir, "palette.csch"));
                var view = new CircuitRF.Ui.Views.Content.SchematicView { DataContext = doc };
                if (toPlace.Count == 1)
                {
                    var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*") };
                    grid.Children.Add(new CircuitRF.Ui.Views.Palette.PaletteToolView { DataContext = tool });
                    Grid.SetColumn(view, 1);
                    grid.Children.Add(view);
                    host.Content = grid;
                }
                else host.Content = view;
                host.Width = sizeGiven ? width : 1100; host.Height = sizeGiven ? height : 560;
                Pump();
                doc.RequestZoomToFit();
                break;
            }
            host.Content = new CircuitRF.Ui.Views.Palette.PaletteToolView { DataContext = tool };
            host.Width = sizeGiven ? width : 320; host.Height = sizeGiven ? height : 720;
            break;
        }
        case "permissions" or "permissions-many":
        {
            // Settings ▸ Security & Permissions on a throwaway state directory seeded with three answers:
            // a gdsfactory package allowed (with its interpreter), a script kit refused, and a kit that
            // is no longer on disk — so each row shape shows, and --kit-row changes are real writes.
            string state = Path.Combine(Path.GetTempPath(), "crf-permissions-" + Guid.NewGuid().ToString("N")[..8]);
            CircuitRF.Ui.AppDataRoot.RedirectTo(state);
            string package = tree?.InstalledDirectory ?? Path.Combine(state, "site-packages", "synthkit");
            Directory.CreateDirectory(package);
            if (tree is null) File.WriteAllText(Path.Combine(package, "__init__.py"), "");
            string scripts = Path.Combine(state, "kits", "mmic-pcells");
            Directory.CreateDirectory(scripts);
            File.WriteAllText(Path.Combine(scripts, "pcell-generators.json"), "{}");
            CircuitRF.Ui.Layout.PCells.PCellTrustPreferences.Set(package, true);
            CircuitRF.Ui.Layout.PCells.PCellTrustPreferences.Set(scripts, false);
            CircuitRF.Ui.Layout.PCells.PCellTrustPreferences.Set(Path.Combine(state, "old-env", "lib", "python3.12", "site-packages", "retired_kit"), true);
            CircuitRF.Ui.Layout.PCells.GdsfactoryInterpreterChoices.Record(Path.GetFileName(package), python);
            // permissions-many: two hundred more, the scale a shared tool area reaches, for the list's own scrolling.
            if (step == "permissions-many")
                CircuitRF.Ui.Theming.AppPreferencesIo.Update(p =>
                {
                    for (int k = 0; k < 200; k++)
                        p.PCellTrust![Path.Combine(state, "area", $"cell_lib_{k:D3}")] = k % 7 != 0;
                });
            var settings = new CircuitRF.Ui.Views.Dialogs.SettingsView(null);
            if (sizeGiven) { settings.Width = width; settings.Height = height; }
            _ = settings.ShowDialog(host);
            Pump();
            settings.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex = 2;
            break;
        }
        default:
            Console.Error.WriteLine($"--gdsfactory: unknown step '{step}' (prompt, pick, interpreter, trust, report, report-open, tech-overwrite, cell, symbols, palette, permissions, permissions-many)");
            return false;
    }
    Pump();
    return true;
}

void OpenAddVendorLibrary(string folder)
{
    var build = CircuitRF.Design.VendorLibraries.VendorLibraryIndex.Build(folder);
    _ = CircuitRF.Ui.Views.Dialogs.AddVendorLibraryDialog.AskAsync(host, folder,
            CircuitRF.Design.VendorLibraries.VendorLibraryRefs.DefaultName(folder), build.SummaryLines(), build.Signature);
    Pump();
}

void OpenExportToLibrary(string cell, string? library)
{
    var vm = new CircuitRF.Ui.ViewModels.ExportToLibraryViewModel(cell, [], library);
    // brief vendorlib-15: rows of Builds for other platforms, each added through the dialog's own command.
    foreach (var (rid, path) in exportBuilds)
    {
        vm.AddBuildCommand.Execute(null);
        vm.BuildRows[^1].Rid = rid;
        vm.BuildRows[^1].Path = path;
    }
    if (exportProtect is not null) vm.CompileNetlist = true;
    if (exportEncapsulate is not null) vm.ProtectModel = true;
    if (exportCompileModels) vm.CompileModels = true;
    _ = CircuitRF.Ui.Views.Dialogs.ExportToLibraryDialog.AskAsync(host, vm);
    Pump();
    // The plan's continuation runs on this dispatcher, so it is pumped for, never waited on.
    for (int k = 0; k < 1500 && (vm.IsPlanning || !vm.Replanned.IsCompleted); k++) { Pump(); Thread.Sleep(20); }
    Pump();
    bool runs = exportProtect == "run" || exportEncapsulate == "run";
    if (runs && vm.CanExport)
    {
        var running = vm.Export(replace: false);
        for (int k = 0; k < 6000 && !running.IsCompleted; k++) { Pump(); Thread.Sleep(20); }
        var done = running.Result;
        if (done.Succeeded && (done.Builds.Count > 0 || done.Protection is not null)) vm.ShowBuilds(done);
        Console.WriteLine($"export: {(done.Succeeded ? done.Message : done.Refusal)}");
        Pump();
    }
    foreach (var l in vm.ProtectLines) Console.WriteLine($"  protect: {l}");
    // The Protected model rows sit low in the left column: bring them into view for the capture.
    if ((exportProtect is not null || exportEncapsulate is not null || exportProtectView || exportCompileModels) && TopDialog() is { } shown
        && shown.GetVisualDescendants().OfType<Avalonia.Controls.CheckBox>().FirstOrDefault(c => c.Name == "ProtectModelBox") is { } box)
    {
        box.BringIntoView();
        Pump();
        if (box.FindAncestorOfType<Avalonia.Controls.ScrollViewer>() is { } sv)
        {
            if (runs) sv.ScrollToEnd();
            else sv.Offset = sv.Offset.WithY(Math.Max(0, sv.Offset.Y + 120));
        }
        Pump();
    }
    Console.WriteLine($"plan: {vm.RefusalLines.Count} refusal(s), {vm.CopyLines.Count} copy line(s), symbol {vm.CurrentSymbol?.Value}, can export {vm.CanExport}");
    foreach (var r in vm.RefusalLines) Console.WriteLine($"  refusal: {r}");
}

void OpenImportSchematic(string file)
{
    // Into a throwaway folder: the dialog only reads until Import is pressed.
    string into = Path.Combine(Path.GetTempPath(), "crf-snap-import-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(into);
    if (CircuitRF.Design.Interchange.Abl.AblReader.LooksLikeAbl(file))
    {
        var abl = new CircuitRF.Ui.ViewModels.ImportAblViewModel(file, into);
        _ = new CircuitRF.Ui.Views.Dialogs.ImportAblDialog(abl).ShowDialog<object?>(host);
        for (int k = 0; k < 1500 && !abl.Loaded.IsCompleted; k++) { Pump(); Thread.Sleep(20); }
        for (int k = 0; k < 50; k++) { Pump(); Thread.Sleep(20); }
        return;
    }
    var vm = new CircuitRF.Ui.ViewModels.ImportSchematicViewModel(file, into);
    _ = new CircuitRF.Ui.Views.Dialogs.ImportSchematicDialog(vm).ShowDialog<object?>(host);
    for (int k = 0; k < 1500 && !vm.Loaded.IsCompleted; k++) { Pump(); Thread.Sleep(20); }
    for (int k = 0; k < 50; k++) { Pump(); Thread.Sleep(20); }
}

static IReadOnlyList<(string Name, string? Root)> VendorLibrariesOf(string ws)
{
    var cws = CircuitRF.Design.Workspace.WorkspacePersistence.LoadFromFile(Path.Combine(ws, ".cws"));
    return [.. (cws.VendorLibraries ?? []).Select(r =>
        (r.Name, CircuitRF.Design.VendorLibraries.VendorLibraryRefs.ResolveLibraryRoot(ws, r.Name, out _)))];
}

static void IndexVendorLibraries(string ws)
{
    foreach (var (name, root) in VendorLibrariesOf(ws))
    {
        if (root is null) { Console.WriteLine($"vendor library '{name}': does not resolve"); continue; }
        var build = CircuitRF.Design.VendorLibraries.VendorLibraryIndex.StartBuild(root);
        Await(build);
        Console.WriteLine($"vendor library '{name}': {build.Result.Entries.Count} parts");
    }
}

Window? TopDialog() => host.OwnedWindows.LastOrDefault(w => w.IsVisible);

ContextMenu? OpenContextMenu()
    => layoutCanvas?.ContextMenu is { IsOpen: true } m ? m
     : host.GetVisualDescendants().OfType<SchematicCanvas>().FirstOrDefault()?.ContextMenu is { IsOpen: true } s ? s
     // A plot opens the menu it keeps, which is no control's ContextMenu.
     : host.GetVisualDescendants().OfType<CircuitRF.Ui.DataDisplay.Controls.PlotControl>()
           .Select(p => p.GetType().GetField("_contextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(p) as ContextMenu)
           .FirstOrDefault(c => c is { IsOpen: true }) is { } plotMenu ? plotMenu
     // Any other control's own menu, open: the RF Chain Budget's Blocks view's, for one.
     : host.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).FirstOrDefault(m => m is { IsOpen: true });

static IEnumerable<MenuItem> MenuItems(IEnumerable<MenuItem> items)
{
    foreach (var m in items)
    {
        yield return m;
        foreach (var sub in MenuItems(m.Items.OfType<MenuItem>())) yield return sub;
    }
}

// x,y in the window's DIPs; @x,y in the layout's micrometres, through the canvas's own viewport.
Point PointOf(string xy)
{
    if (xy.StartsWith('@') && layoutCanvas is not null && layoutVm is not null)
    {
        var w = ParsePoint(xy[1..]);
        double dbu = layoutVm.Model.DbuPerMicron;
        var (sx, sy) = layoutCanvas.WorldToScreen(w.X * dbu, w.Y * dbu);
        return layoutCanvas.TranslatePoint(new Point(sx, sy), host)!.Value;
    }
    if (xy.StartsWith('#') && host.GetVisualDescendants().OfType<SchematicCanvas>().FirstOrDefault() is { } canvas
        && host.GetVisualDescendants().OfType<CircuitRF.Ui.Views.Content.SchematicView>().FirstOrDefault()?.DataContext
               is CircuitRF.Ui.Schematic.SchematicDocument sdoc)
    {
        // The middle of the part's pins, which lies on its body.
        var model = sdoc.ActiveViewModel.EditModel;
        var comp = model.Components.FirstOrDefault(c => c.InstanceName == xy[1..])
                   ?? throw new InvalidOperationException($"{xy}: no such part");
        var pins = comp.CellRef is null
            ? Enumerable.Range(0, comp.EffectivePortCount).Select(comp.GetPortWorldCoord).ToList()
            : CellSymbolResolver.Resolve(comp.ExternalSymbolRef!, model.SchematicDirectory, model.HostWorkspaceRoot).Symbol!.Pins
                  .Select(p => (X: comp.X + p.LocalX, Y: comp.Y + p.LocalY)).ToList();
        var (sx, sy) = canvas.WorldToScreen(pins.Average(p => p.X), pins.Average(p => p.Y));
        return canvas.TranslatePoint(new Point(sx, sy), host)!.Value;
    }
    return ParsePoint(xy);
}

static Point ParsePoint(string xy)
{
    var parts = xy.Split(',');
    return new Point(double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                     double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
}

// A Model Composer task posts its result back through the dispatcher: pump until nothing is running.
static void WaitIdle(CircuitRF.Ui.ModelComposer.ModelComposerViewModel vm)
{
    var until = DateTime.UtcNow.AddSeconds(120);
    do { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); } while (vm.IsRunning && DateTime.UtcNow < until);
}

// --impedance: the editor's own run (RunTraceImpedanceAsync), then --finding selected as the panel's row selects it.
static bool RunImpedance(LayoutEditorViewModel vm, string freq, string? kind, List<string> layerNames)
{
    List<CircuitRF.Design.Layout.LayerKey>? layers = null;
    if (layerNames.Count > 0)
    {
        layers = [];
        foreach (string name in layerNames)
        {
            var def = vm.Technology?.Layers.FirstOrDefault(l => l.Name == name);
            if (def is null) { Console.Error.WriteLine($"--impedance-layer: no layer '{name}'"); return false; }
            layers.Add(def.Key);
        }
    }
    double? hz = null;
    if (!freq.Equals("none", StringComparison.OrdinalIgnoreCase))
    {
        var m = System.Text.RegularExpressions.Regex.Match(freq, @"^([0-9.]+)\s*(GHz|MHz|kHz|Hz)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) { Console.Error.WriteLine($"--impedance takes a frequency with its unit (6GHz) or none, not '{freq}'"); return false; }
        hz = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
           * m.Groups[2].Value.ToLowerInvariant() switch { "ghz" => 1e9, "mhz" => 1e6, "khz" => 1e3, _ => 1 };
    }
    var task = vm.RunTraceImpedanceAsync(new CircuitRF.Design.Layout.Em.TraceImpedanceOptions { MaxFrequencyHz = hz, Layers = layers },
                                         new CircuitRF.Engine.RunControl());
    Await(task);
    if (task.Result is not { } report) { Console.Error.WriteLine("the Impedance Analysis gave no report"); return false; }
    foreach (var t in report.AllTraces)
    {
        Console.WriteLine($"{t.Id} {t.Verdict} on {t.LayerName}");
        foreach (var i in t.Issues) Console.WriteLine($"  {i.Kind} {i.Severity}: {i.Text}");
    }
    if (kind is null) return true;
    string Id(CircuitRF.Design.Layout.Em.TraceIssueKind k) =>
        System.Text.RegularExpressions.Regex.Replace(k.ToString(), "(?<=[a-z])(?=[A-Z])", "-").ToLowerInvariant();
    var hit = report.AllTraces.SelectMany(t => t.Issues.Select(i => (t, i))).FirstOrDefault(p => Id(p.i.Kind) == kind.ToLowerInvariant());
    if (hit.t is null) { Console.Error.WriteLine($"no {kind} finding"); return false; }
    vm.SelectImpedance(hit.t, hit.i);
    vm.ZoomToImpedance(hit.t, hit.i);
    Console.WriteLine($"selected {hit.t.Id}'s {kind}; {vm.SelectionStatusText}");
    return true;
}

// --clay ... --nets a,b [--nets-filter x] [--nets-dim] [--nets-zoom]: the real Nets panel on the editor, the named rows selected in
// its list so the highlight reaches the canvas by the path a click takes. The panel is written beside -o as <out>.nets.png.
static void ShowNetsPanelOn(LayoutEditorViewModel vm, string? filter, string? nets, bool dim, bool zoom, string path)
{
    var tool = new CircuitRF.Ui.ViewModels.Dock.NetsTool();
    tool.SetActiveLayout(vm);
    var window = new Window { Width = 320, Height = 620, Content = new CircuitRF.Ui.Views.Nets.NetsToolView { DataContext = tool } };
    window.Show();
    void Settle() { for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); } }
    Settle();
    var panel = tool.Panel;
    if (filter is not null) panel.FilterText = filter;
    Settle();
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "RowsList");
    foreach (string name in (nets ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
    {
        var row = panel.Rows.FirstOrDefault(r => r.Name == name);
        if (row is null) { Console.Error.WriteLine($"no net '{name}'; the panel lists: {string.Join(", ", panel.Rows.Take(40).Select(r => r.Name))}"); continue; }
        list.SelectedItems!.Add(row);
    }
    panel.DimOtherCopper = dim;
    if (zoom) panel.ZoomToNetCommand.Execute(null);
    Settle();
    Console.WriteLine($"header: {panel.HeaderText}");
    foreach (var r in panel.Rows.Take(30)) Console.WriteLine($"  {r.Name,-24} {r.ShapeCount,6}  {r.LayersText}");
    Console.WriteLine($"overlay nets: {string.Join(", ", vm.Overlay?.NetHighlights.Select(h => $"{h.Net} ({h.Shapes.Count})") ?? [])}");
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
}

// --nets-panel nets|filter|selected|none|many: the panel on a seeded layout, and where its action row landed, so the row can be
// compared across the states.
static int ShowSeededNetsPanel(string seed, string path, double w, double h)
{
    LayerKey top = new(1, 0), bottom = new(2, 0);
    var view = new LayoutView { DisplayUnit = LayoutUnit.Mm };
    var vm = new LayoutEditorViewModel(view)
    {
        Technology = new Technology
        {
            Layers =
            [
                new LayerDef { Key = top, Name = "Top Copper", Color = new CircuitRF.Design.Theming.Rgba(200, 60, 60), ZOrder = 2 },
                new LayerDef { Key = bottom, Name = "Bottom Copper", Color = new CircuitRF.Design.Theming.Rgba(60, 90, 200), ZOrder = 1 },
            ],
        },
    };
    void Add(string net, LayerKey layer, long x) =>
        view.Shapes.Add(new RectShape { Layer = layer, X1 = x, Y1 = 0, X2 = x + 1000, Y2 = 1000, Net = net });
    if (seed == "many")
        for (int i = 0; i < 5000; i++) Add($"N{i}", top, i * 2000);
    else if (seed != "none")
    {
        string[] nets = ["+3V3", "GND", "N2", "N10", "N11", "RF_IN", "RF_OUT", "A_VERY_LONG_NET_NAME_THAT_DOES_NOT_FIT_ON_ONE_ROW_OF_THE_PANEL"];
        for (int i = 0; i < nets.Length; i++)
        {
            for (int k = 0; k <= i * 7 % 5; k++) Add(nets[i], top, (i * 10 + k) * 2000);
            if (i % 2 == 0) Add(nets[i], bottom, i * 2000);
        }
        view.Instances.Add(new LayoutInstance { CellRef = "Part" });
    }
    view.NotifyChanged();

    var tool = new CircuitRF.Ui.ViewModels.Dock.NetsTool();
    tool.SetActiveLayout(seed == "nolayout" ? null : vm);
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Nets.NetsToolView { DataContext = tool } };
    window.Show();
    void Settle() { for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); } }
    Settle();

    var panel = tool.Panel;
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "RowsList");
    switch (seed)
    {
        case "filter": panel.FilterText = "rf"; break;
        case "selected":
            list.SelectedItems!.Add(panel.Rows[1]);
            list.SelectedItems!.Add(panel.Rows[3]);
            break;
        case "edit":
            // The list is replaced by a document change and by a filter; the real list box has to come back holding the same nets.
            list.SelectedItems!.Add(panel.Rows[3]);
            Settle();
            string Held() => $"list [{string.Join(", ", list.SelectedItems!.OfType<LayoutNetRow>().Select(r => r.Name))}] panel [{string.Join(", ", panel.SelectedRows.Select(r => r.Name))}] overlay [{string.Join(", ", vm.Overlay.NetHighlights.Select(n => $"{n.Net}:{n.Shapes.Count}"))}]";
            Console.WriteLine($"selected:       {Held()}");
            view.Shapes.Add(new RectShape { Layer = top, X1 = 0, Y1 = 5000, X2 = 1000, Y2 = 6000, Net = panel.SelectedRows[0].Name });
            view.NotifyChanged();
            Settle();
            Console.WriteLine($"after an edit:  {Held()}");
            panel.FilterText = "N";
            Settle();
            Console.WriteLine($"filter keeps:   {Held()}");
            panel.FilterText = "RF";
            Settle();
            Console.WriteLine($"filter hides:   {Held()}");
            panel.FilterText = "";
            Settle();
            Console.WriteLine($"filter cleared: {Held()}");
            list.SelectedItems!.Add(panel.Rows[0]);
            Settle();
            Console.WriteLine($"click again:    {Held()}");
            break;
    }
    Settle();

    Console.WriteLine($"{seed}: header '{panel.HeaderText}'; empty '{panel.EmptyText}'; rows {panel.Rows.Count:N0}; realised {list.GetRealizedContainers().Count()}; selected {panel.SelectedRows.Count}");
    foreach (var name in new[] { "FilterBox", "ZoomButton", "SelectButton", "DimCheck" })
    {
        var control = window.GetVisualDescendants().OfType<Control>().First(c => c.Name == name);
        var at = control.TranslatePoint(new Point(0, 0), window)!.Value;
        Console.WriteLine($"  {name} x={at.X:0.#} y={at.Y:0.#} w={control.Bounds.Width:0.#} h={control.Bounds.Height:0.#} enabled={control.IsEffectivelyEnabled}");
    }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --impedance-panel: the real panel on the editor, as the dock shows it, its export counted, scrolled to Export.
static void ShowImpedancePanel(LayoutEditorViewModel vm, string path)
{
    var tool = new CircuitRF.Ui.ViewModels.Dock.ImpedanceTool();
    tool.SetActiveLayout(vm);
    var window = new Window { Width = 400, Height = 900, Content = new CircuitRF.Ui.Views.Impedance.ImpedanceToolView { DataContext = tool } };
    window.Show();
    var until = DateTime.UtcNow.AddSeconds(120);
    do { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    while ((tool.Panel.FullPageCount is null || tool.Panel.IsSurveying) && DateTime.UtcNow < until);
    var panel = tool.Panel;
    Console.WriteLine($"export: [{(panel.ExportFull ? "x" : " ")}] {panel.FullStyleText}   [{(panel.ExportSummary ? "x" : " ")}] {panel.SummaryStyleText}");
    Console.WriteLine($"note: {(panel.ExportStyleNote.Length > 0 ? panel.ExportStyleNote : "(none)")}");
    for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToEnd();
    for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
}

// --messages: the real Messages panel holding one row of each kind — plain text, a file link, a live progress bar, the
// Relaunch button and an expandable row. Prints each row's height and where its text and its inline control sit, so a
// row that draws taller than the others, or a control off the text's centre line, is read rather than eyeballed.
static int ShowIpc2581Steps(string file, string path)
{
    var listing = CircuitRF.Design.Layout.Interchange.Ipc2581Import.ListSteps(file);
    if (listing.Refusal is { } refusal) { Console.Error.WriteLine(refusal); return 1; }
    var window = new CircuitRF.Ui.Views.Dialogs.Ipc2581StepDialog(listing.Steps!);
    window.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

static int ShowIpc2581Report(string file, string path, double w, double h)
{
    string dir = Directory.CreateTempSubdirectory("ipc2581-report-").FullName;
    var result = CircuitRF.Design.Layout.Interchange.Ipc2581Import.Import(
        file, dir, Path.GetFileNameWithoutExtension(file), new Technology { Name = "report" }, LayoutUnits.DefaultDbuPerMicron);
    if (result.Refusal is { } refusal) { Console.Error.WriteLine(refusal); return 1; }
    var tool = new MessagesTool();
    tool.Post(MessageLevel.Success, $"Imported {result.CreatedCellDirs.Count} cell(s) from the IPC-2581 file into '{Path.GetFileName(dir)}'.");
    foreach (var message in result.Messages) tool.Post(MessageLevel.Info, message);
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = tool } };
    window.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    Console.WriteLine($"technology {result.TechPath}");
    return 0;
}

// --run-messages <csch>: a real run of a schematic, as Simulate posts it to a real Messages panel, the plan first and the run's
// own row last; and the dialog its radiation-pattern row opens, to <out>.details.png.
static int ShowRunMessages(string csch, string path, double w, double h)
{
    var circuit = CircuitRF.Design.Circuit.PreparedCircuit.FromSchematic(csch);
    var request = new CircuitRF.Design.Circuit.CircuitEvaluationRequest();
    var plan = CircuitRF.Design.Circuit.CircuitEvaluation.Plan(circuit, request);
    var tool = new MessagesTool();
    foreach (string line in plan.Notes.Concat(plan.Lines)) tool.Post(MessageLevel.Info, line);
    var live = tool.BeginProgress($"Running '{Path.GetFileName(csch)}'");
    var result = CircuitRF.Design.Circuit.CircuitEvaluation.Evaluate(circuit, request);
    RunMessages.Post(tool, result, () => null);
    if (result.Status == CircuitRF.Design.Circuit.RunStatus.Success) live.Finish(RunMessages.OutcomeLevel(result), result.Summary, keepBar: false);
    else live.Finish(MessageLevel.Error, result.StatusMessage, keepBar: false);
    tool.Post(MessageLevel.Info, $"Finished '{Path.GetFileName(csch)}'.");
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = tool } };
    window.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}; {result.Notes.Count} notes, {result.Notes.Count(CircuitRF.Design.Circuit.RunNotes.IsDetail)} folded");
    var folded = result.Notes.Where(CircuitRF.Design.Circuit.RunNotes.IsDetail).ToList();
    if (folded.Count > 0)
    {
        var dialog = CircuitRF.Ui.Views.Dialogs.TextConfirmDialog.Build("Radiation pattern", RunMessages.Sentence(folded), RunMessages.Text(folded), null, _ => { }, centerOnOwner: false);
        dialog.Show();
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
        dialog.CaptureRenderedFrame()!.Save(path + ".details.png");
    }
    return 0;
}

// --run-progress: the live "Running" row mid-HB, as WorkspaceViewModel.ReportRunProgress writes it from a Newton loop's report
// (designer round 38), beside a row with no live figure. Reached by reflection: the formatter is internal to the Ui assembly.
static int ShowRunProgress(string path, double w, double h)
{
    var tool = new MessagesTool();
    tool.Post(MessageLevel.Info, "HB 'HB1': f0=5E-08 GHz, K=10");
    var report = typeof(CircuitRF.Ui.ViewModels.WorkspaceViewModel).GetMethod("ReportRunProgress",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
    var quiet = tool.BeginProgress("Running 'quiet.csch'");
    report.Invoke(null, [quiet, "quiet.csch", new CircuitRF.Engine.RunProgress("TRAN1", 0, 3)]);
    var live = tool.BeginProgress("Running '15VAC_to_5VDC.csch'");
    report.Invoke(null, [live, "15VAC_to_5VDC.csch",
        new CircuitRF.Engine.RunProgress("HB1", 1, 3, StageDetail: "Newton iteration 12, residual 3.4E-04 A")]);
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = tool } };
    window.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --run-buttons: a run's row in Messages in each state of its two buttons, and the same run's row in Settings ▸ Remote.
static int ShowRunButtons(string path, double w, double h)
{
    var tool = new MessagesTool();
    void Row(string text, string? host, Action<CircuitRF.Ui.Messages.RunMeshButtons> state, bool settle = false)
    {
        var live = tool.BeginProgress(text);
        live.Update(text, "solving", 40);
        var b = new CircuitRF.Ui.Messages.RunMeshButtons(host, () => null, () => tool, () => Task.CompletedTask, a => a());
        live.SetButtons(b.All);
        state(b);
        if (settle) live.Finish(MessageLevel.Success, "solved 1 point", keepBar: false);
    }
    tool.Post(MessageLevel.Info, "Plain message before");
    Row("EM 'patch'", null, b => b.Over(true), settle: true);
    tool.Post(MessageLevel.Info, "Plain message between");
    Row("EM 'local, meshing'", null, _ => { });
    Row("EM 'local, meshed'", null, b => b.Here());
    Row("EM 'remote, meshing'", "lab-box", _ => { });
    Row("EM 'remote, meshed'", "lab-box", b => b.There(new("in", 45_300_000, "/tmp")));
    Row("EM 'remote, mesh here'", "lab-box", b => b.Here());
    var rows = new StackPanel { Margin = new(12), Spacing = 4 };
    var settings = new CircuitRF.Ui.Views.Dialogs.RemoteSettingsView();
    foreach (var (title, state, words) in new[] { ("patch", CircuitRF.Design.Remote.RemoteRunState.Running, "running"), ("filter", CircuitRF.Design.Remote.RemoteRunState.Waiting, "waiting, 1 ahead") })
        rows.Children.Add(settings.RunRow(new(new(title, CircuitRF.Design.Remote.RemoteHost.Parse("lab-box", null, out _)!, CircuitRF.Design.Remote.RemoteWork.Em3d, title, DateTimeOffset.Now), state, words, null)));
    var window = new Window { Width = w, Height = h, Content = new DockPanel { Children = { rows, new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = tool } } } };
    DockPanel.SetDock(rows, Avalonia.Controls.Dock.Bottom);
    window.Show();
    for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

static int ShowMessagesPanel(string path, double w, double h)
{
    var tool = new MessagesTool();
    tool.Post(MessageLevel.Info, "Plain message before");
    tool.Post(MessageLevel.Info, "Wrote results to", "/tmp/demo/results/SP1.s2p");
    tool.Post(MessageLevel.Info, "Plain message between ▸ a glyph Inter lacks");
    tool.PostAction(MessageLevel.Info, "circuitRF 1.6.3 installed", "Relaunch", () => Task.CompletedTask);
    tool.Post(MessageLevel.Info, "Plain message after");
    tool.PostAction(MessageLevel.Info, "Copied the window as SVG (412 kB).", CircuitRF.Ui.Capture.WindowCaptureSnapshot.SaveLabel, () => Task.CompletedTask);
    tool.PostItems(MessageLevel.Warning, "Three places need attention", [new("one"), new("two"), new("three")]);
    var live = tool.BeginProgress("S-parameter analysis SP1");
    live.Update("S-parameter analysis SP1", "12 / 51", 24);
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Messages.MessagesView { DataContext = tool } };
    if (Environment.GetCommandLineArgs().Contains("--install-rows"))
    {
        // A solver install's and a removal's live rows (SolverInstallRunner.LiveRow), mid-build and settled.
        var update = new CircuitRF.Ui.Views.Dialogs.SolverInstallRunner.LiveRow(tool.BeginProgress("Update Palace"), "Update Palace 0.18.1 to 0.20.0", 24);
        update.Report(new CircuitRF.Engine.RunProgress("Build Palace and its dependencies: package 13 of 24 — libxsmm", 13, 16, 13, 24,
                                                      "package(s)", "building openmpi (autoreconf), libxsmm (install)"));
        var gmsh = tool.BeginProgress("Install Gmsh");
        using (var row = new CircuitRF.Ui.Views.Dialogs.SolverInstallRunner.LiveRow(gmsh, "Install Gmsh 4.15.2", 0.5))
            row.Report(new CircuitRF.Engine.RunProgress("Download Gmsh 4.15.2", 1, 4, StageDetail: "19.2 MB of 34.6 MB"));
        for (int k = 0; k < 3; k++) Dispatcher.UIThread.RunJobs();
        gmsh.Complete(MessageLevel.Success, "Installed Gmsh 4.15.2 at ~/.circuitRF/solvers/gmsh/4.15.2/bin/gmsh, in 18 s (0.10 GB). It passed the version check.");
        var pending = tool.BeginProgress("Install Palace");
        pending.Update("Install Palace", "checking the Linux subsystem", indeterminate: true);
    }
    window.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    if (Environment.GetCommandLineArgs().Contains("--copy-midway"))
    {
        // Copy Window asked for with the panel scrolled to its top; the copy takes long enough for its progress row to appear,
        // which scrolls the panel to its end. The capture must show neither.
        for (int k = 1; k <= 30; k++) tool.Post(MessageLevel.Info, $"Filler message {k}");
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroller.Offset = default;
        window.UpdateLayout();
        var scrolls = CircuitRF.Ui.Capture.ScrollSnapshot.Take(window);
        var copying = tool.BeginProgress("Copying the window");
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        Console.WriteLine($"asked at offset 0; while copying the panel is at {scroller.Offset.Y:0} of {scroller.Extent.Height - scroller.Viewport.Height:0}");
        SnapshotSave.Midway = (scrolls, copying);
        SnapshotSave.Save(window, path);
        Console.WriteLine($"after the copy the panel is at {scroller.Offset.Y:0}; the row is {(tool.Messages.Contains(((CircuitRF.Ui.Messages.LiveProgressMessage)copying).Entry) ? "back" : "missing")}");
        return 0;
    }
    foreach (var item in window.GetVisualDescendants().OfType<ListBoxItem>())
    {
        var entry = (MessageEntry)item.DataContext!;
        var row = item.TranslatePoint(default, window) ?? default;
        var text = item.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        var textAt = text.TranslatePoint(default, window) ?? default;
        string inline = "";
        foreach (var c in item.GetVisualDescendants().OfType<Control>()
                     .Where(c => c is Button or ProgressBar or (SelectableTextBlock and { Name: null }) && c != text && c.IsEffectivelyVisible))
        {
            var at = c.TranslatePoint(default, window) ?? default;
            inline += $"; {c.GetType().Name} y {at.Y:0.0}..{at.Y + c.Bounds.Height:0.0} (centre {at.Y + c.Bounds.Height / 2:0.0})";
        }
        Console.WriteLine($"row '{entry.Text}': y {row.Y:0.0}, height {item.Bounds.Height:0.0}; text y {textAt.Y:0.0} height {text.Bounds.Height:0.0} "
                        + $"(centre {textAt.Y + text.Bounds.Height / 2:0.0}){inline}");
    }
    SnapshotSave.Save(window, path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --planar-memory-dialog: the question Simulate asks before a planar run past this machine's memory — the verdict from
// PlanarMemoryCheck on a de-embedded 36,000-unknown run with 2 GB of calibration standards, in the dialog
// WorkspaceViewModel.ConfirmEmMemory opens for it.
// --dxf-mapping-dialog <file.dxf> [--dxf-mapping-tech <id>] [--dxf-mapping-map <map>]: brief DFR38-1 — the real import up to
// its question, the real dialog on the answer it asks for, and Cancel: the temporary folder it was given stays empty.
static int ShowDxfMappingDialog(string dxf, string techId, string? map, string path, double width, double height, bool sizeGiven)
{
    var tech = CircuitRF.Design.Layout.ShippedTechnologies.Load(techId);
    string scratch = Directory.CreateTempSubdirectory("uisnapshot-dxf-").FullName;
    using var stream = File.OpenRead(dxf);
    CircuitRF.Design.Layout.Interchange.DxfImport.Import(stream, scratch, tech, 1000, rawUnits => CircuitRF.Design.Layout.Interchange.DxfUnits.Millimeters,
        resolveMapping: request =>
        {
            if (map is not null)
            {
                var (rows, refusal) = CircuitRF.Design.Layout.Interchange.DxfBoardReading.ApplyMap(map, request.Rows, tech);
                if (rows is null) { Console.WriteLine(refusal); return null; }
                request = request with { Rows = rows };
            }
            var dialog = new CircuitRF.Ui.Views.Dialogs.LayerMappingDialog("Import DXF — Layer Mapping", tech, request);
            if (sizeGiven) { dialog.Width = width; dialog.Height = height; }
            dialog.Show();
            for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
            dialog.StartPreview().GetAwaiter().GetResult();
            for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
            dialog.CaptureRenderedFrame()!.Save(path);
            Console.WriteLine($"wrote {path}");
            return null;
        });
    Console.WriteLine($"cancelled: {Directory.GetFileSystemEntries(scratch).Length} item(s) created");
    Directory.Delete(scratch, recursive: true);
    return 0;
}

// --readme <file.md>: the read-only README document as a workspace opens it (MarkdownDocument + its view).
static int ShowReadme(string md, string path, double w, double h)
{
    var window = new Window
    {
        Width = w, Height = h,
        Content = new CircuitRF.Ui.Views.Content.MarkdownDocumentView
        {
            DataContext = CircuitRF.Ui.Markdown.MarkdownDocument.Load(md),
        },
    };
    window.Show();
    for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --planar-memory-dialog [--accelerated]: with --accelerated, BST-8's question — an accelerated multi-level run whose
// estimate is only a lower bound (F3 at 20 GHz: 20,912 unknowns, at least 5.3 GB, which passed 9 GB when run).
// With --otherwise: the 3D run a plugin asks for, with the plugin's own way (Use Split) beside Run Anyway.
static int ShowPlanarMemoryDialog(string path, bool accelerated = false, bool otherwise = false)
{
    const int n = 36_000, cells = 18_000;
    const long std = 2_000_000_000;
    long physical = CircuitRF.Design.Em3d.MachineMemory.PhysicalBytes;
    var size = accelerated
        ? new CircuitRF.Engine.Mom.PlanarRunSize(20_912, 10_842, Accelerated: true, DenseResidentBytes: null)
          { PastMachineCeiling = true, AcceleratedResidentBytes = 5_300_000_000, AcceleratedLowerBound = true,
            CeilingUnknowns = 44_735 }
        : new CircuitRF.Engine.Mom.PlanarRunSize(n, cells, false,
            CircuitRF.Engine.Mom.PlanarSystem.ResidentBytes(n, cells) + std) { StandardBytes = std };
    var verdict = CircuitRF.Design.Layout.Em.PlanarMemoryCheck.Evaluate(size, physical);
    Console.WriteLine($"{verdict.Level}: {verdict.Text}");
    var dialog = new CircuitRF.Ui.Views.Dialogs.SaveChangesDialog(
        verdict.Text ?? "", saveLabel: "Simulate Anyway", dontSaveLabel: null, cancelLabel: "Don't Simulate",
        title: "This Run May Not Fit in Memory");
    if (otherwise)
    {
        var solve = CircuitRF.Design.Em3d.EmergeMemory.Verdict(new(108_000, 128_000, 219_000), CircuitRF.Design.Layout.Em.EmergeSettings.Resolve(null), CircuitRF.Design.Em3d.EmergeLinearSolve.Sparta, 10_000_000_000, iterativeAvailable: true);
        dialog = CircuitRF.Ui.ViewModels.WorkspaceViewModel.OtherwiseDialog(solve, "Use Split", solve.Lead + (solve.Options.Count > 0 ? "\n\n" + CircuitRF.Design.Em3d.Em3dMemoryVerdict.OptionsHeader : ""), solve.Closing ?? "");
    }
    dialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    dialog.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --analysis-dialog <csch> [--select <analysis>]: brief-sdl-6 — the Edit Analysis dialog on one of the schematic's
// analyses, as the Analyses panel opens it, with its Simulate by and EM setup row.
static int ShowAnalysisDialog(string csch, string? name, string path, double? height = null, bool scrollEnd = false, bool openExpanders = false)
{
    var (model, _, _) = SchematicPersistence.LoadFromFile(csch);
    model.SchematicDirectory = Path.GetDirectoryName(csch);
    var existing = name is null ? model.Analyses.First(a => a is not CircuitRF.Core.Design.ParametricSweepAnalysis)
                                : model.Analyses.First(a => a.Name == name);
    var vm = new AnalysisEditorViewModel(model, existing);
    var dialog = new CircuitRF.Ui.Views.Dialogs.AnalysisEditorDialog(vm, isEdit: true);
    // --size: the height, so a long analysis body is seen whole — the dialog sizes to its content up to a MaxHeight,
    // which a snapshot lifts.
    if (height is double h) { dialog.MaxHeight = h; dialog.Height = h; }
    if (OpenComboArg.DpdTab is { } dt)
    {
        vm.DpdBody.SelectedTab = int.Parse(dt.Split(':')[0]);
        if (dt.EndsWith(":orx")) vm.DpdBody.ShowOrx = true; else if (dt.EndsWith(":iq")) vm.DpdBody.ShowIq = true;
    }
    dialog.Show();
    // Enough frames for an open Expander's reveal to finish: at six, a long one is drawn part-way through it.
    for (int k = 0; k < 40; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    if (openExpanders)
    {
        // --open-expanders: every Expander in the dialog opened (an analysis body's More), then the reveal let finish.
        foreach (var ex in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog).OfType<Avalonia.Controls.Expander>())
            ex.IsExpanded = true;
        for (int k = 0; k < 40; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    }
    if (scrollEnd)
    {
        // --scroll-end: every scroll region of the dialog at its end, for the rows an analysis body keeps below its fold.
        foreach (var sv in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog).OfType<Avalonia.Controls.ScrollViewer>())
            sv.ScrollToEnd();
        for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    }
    Console.WriteLine($"Simulate by: {vm.SimulateByOptions[vm.SimulateByIndex]}; EM setup: {vm.EmSetupOptions[vm.EmSetupIndex]} " +
                      $"(choosable: {vm.EmSetupChoosable})");
    if (vm.IsFields)
        foreach (var row in vm.FieldsBody.Drives)
            Console.WriteLine($"Drive: {row.Driver}; amplitude: '{row.Weight}'; list: {string.Join(" | ", row.Items)}; problem: {row.Problem ?? "none"}");
    if (OpenComboArg.Name is { } comboName)
    {
        // --open-combo model|learning|solver|drive|plant|rfpoints|simulateby: that DPD card list opened, captured with its drop-down
        var source = comboName.ToLowerInvariant() switch
        {
            "learning" => (object)CircuitRF.Ui.ViewModels.DpdBodyViewModel.LearningOptions,
            "solver" => CircuitRF.Ui.ViewModels.DpdBodyViewModel.SolverOptions,
            "drive" => CircuitRF.Ui.ViewModels.DpdBodyViewModel.DriveOptions,
            "plant" => CircuitRF.Ui.ViewModels.DpdBodyViewModel.PlantOptions,
            "rfpoints" => vm.DpdBody.RfPointsOptions,
            "simulateby" => vm.SimulateByOptions,
            _ => CircuitRF.Ui.ViewModels.DpdBodyViewModel.ModelOptions,
        };
        var combo = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(dialog).OfType<Avalonia.Controls.ComboBox>()
            .First(c => ReferenceEquals(c.ItemsSource, source));
        combo.IsDropDownOpen = true;
        for (int k = 0; k < 20; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
        SnapshotSave.Save(dialog, path);
        Console.WriteLine($"wrote {path}");
        return 0;
    }
    dialog.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --em-solves-dialog <csch>: brief-sdl-6 D5 — the question Simulate asks when a run needs more than one uncached EM solve,
// with the count the run's own function takes of the schematic, in the dialog WorkspaceWindow opens for it.
static int ShowEmSolvesDialog(string csch, string path)
{
    var plan = CircuitRF.Design.Circuit.CircuitEvaluation.Plan(CircuitRF.Design.Circuit.PreparedCircuit.FromSchematic(csch),
                                                                new CircuitRF.Design.Circuit.CircuitEvaluationRequest());
    var count = CircuitRF.Design.Circuit.CircuitEvaluation.CountEmSolves(plan);
    Console.WriteLine(count.Sentence);
    var dialog = new CircuitRF.Ui.Views.Dialogs.SaveChangesDialog(
        count.Sentence + " Run them?", saveLabel: "Run", dontSaveLabel: null, cancelLabel: "Cancel", title: "EM Solves");
    dialog.Show();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); }
    dialog.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

// --settings-general: Settings ▸ General on a throwaway per-user state directory, Create or update EM setup on
// (brief-sdl-5), scrolled to the Update Layout from Schematic options.
static int ShowSettingsSolvers(string path, double w, double h)
{
    // Redirecting app data would also hide CRF_STATE_DIR's installs, which are what this mode exists to show.
    if (Environment.GetEnvironmentVariable("CRF_STATE_DIR") is not { Length: > 0 })
        CircuitRF.Ui.AppDataRoot.RedirectTo(Path.Combine(Path.GetTempPath(), "crf-settings-" + Guid.NewGuid().ToString("N")[..8]));
    var view = new CircuitRF.Ui.Views.Dialogs.Em3dSolverSettingsView();
    var window = new Window { Width = w, Height = h, Content = view };
    window.Show();
    // The rows ask discovery off the UI thread, and EMerge's probe starts a Python: pump until its row has answered.
    var install = view.FindControl<Button>("EmergeInstall")!;
    var status = view.FindControl<SelectableTextBlock>("EmergeStatus")!;
    var palace = view.FindControl<SelectableTextBlock>("PalaceStatus")!;
    // The rows are asked twice as the view opens, so an answer counts once it has stood for two seconds.
    for (int k = 0, stood = 0; k < 1800 && stood < 20; k++)
    {
        stood = new[] { status, palace }.Any(t => string.IsNullOrEmpty(t.Text) || t.Text == "Checking…") ? 0 : stood + 1;
        Dispatcher.UIThread.RunJobs();
        System.Threading.Thread.Sleep(100);
    }
    for (int k = 0; k < 20; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); System.Threading.Thread.Sleep(50); }
    status.BringIntoView();
    for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}: install button '{install.Content}', visible {install.IsVisible}");
    // The preferred-solver combos (owner request, 2026-11-08): each row, whether it can be chosen, and which one is selected.
    foreach (string name in new[] { "PreferredLayoutSolverBox", "Preferred3DSolverBox", "PreferredCircuitSolverBox" })
    {
        var box = view.FindControl<ComboBox>(name)!;
        Console.WriteLine($"{name}: " + string.Join(", ", box.Items.OfType<ComboBoxItem>().Select(i =>
            $"{i.Content}{(i.IsEnabled ? "" : " (greyed)")}{(ReferenceEquals(i, box.SelectedItem) ? " [selected]" : "")}")));
    }
    return 0;
}

static int ShowSettingsGeneral(string path, double w, double h, string? topic = null, string? search = null, string? host = null)
{
    if (host is not null && Environment.GetEnvironmentVariable("CRF_STATE_DIR") is not { Length: > 0 })
    {
        Console.Error.WriteLine("--settings-host writes the host into Settings: set CRF_STATE_DIR to a scratch folder first.");
        return 2;
    }
    if (host is null) CircuitRF.Ui.AppDataRoot.RedirectTo(Path.Combine(Path.GetTempPath(), "crf-settings-" + Guid.NewGuid().ToString("N")[..8]));
    else if (host.Length > 0)
        CircuitRF.Design.Remote.RemoteSettings.Update(s =>
        {
            var h = CircuitRF.Design.Remote.RemoteHost.Parse(host, null, out _)!;
            s.Add(h);
            s.Choose(CircuitRF.Design.Remote.RemoteWork.Em3d, h);
        });
    CircuitRF.Ui.Theming.AppPreferencesIo.Update(p => p.EmSetupOnUpdateLayout = true);
    var settings = new CircuitRF.Ui.Views.Dialogs.SettingsView(null);
    if (w > 0) { settings.Width = w; settings.Height = h; }
    settings.Show();
    void Settle() { for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); settings.UpdateLayout(); } }
    Settle();
    bool asWindows = CircuitRF.Ui.Capture.WindowCaptureSettings.OnWindows && !OperatingSystem.IsWindows();
    if (topic is not null || search is not null)
    {
        if (topic is not null) settings.SelectTab(topic);
        if (search is not null) settings.FindControl<TextBox>("SearchBox")!.Text = search;
        Settle();
        if (host is { Length: > 0 })
        {
            settings.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content is "Test")?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle();
            settings.CaptureRenderedFrame()!.Save(Path.ChangeExtension(path, ".testing.png"));
            for (var end = DateTime.UtcNow.AddSeconds(25); DateTime.UtcNow < end;) { Thread.Sleep(50); Settle(); }
        }
        settings.CaptureRenderedFrame()!.Save(path);
        Console.WriteLine($"wrote {path}; hits per topic: {string.Join(", ", settings.SearchHitCounts)}; "
                          + $"status '{settings.FindControl<TextBlock>("SearchStatus")!.Text}'");
        return 0;
    }
    if (asWindows) settings.FindControl<ComboBox>("CaptureFormatCombo")?.BringIntoView();
    else settings.FindControl<CheckBox>("EmSetupOnUpdateCheck")?.BringIntoView();
    Settle();
    settings.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    if (asWindows)
    {
        // The Window Capture group before and after choosing SVG: Text is Outlines and disabled under EMF only.
        var format = settings.FindControl<ComboBox>("CaptureFormatCombo")!;
        var text = settings.FindControl<ComboBox>("CaptureTextCombo")!;
        var threeD = settings.FindControl<ComboBox>("Capture3DCombo")!;
        var bands = settings.FindControl<ComboBox>("CaptureBandsCombo")!;
        string State() => $"format {format.SelectedItem}, text {text.SelectedItem} ({(text.IsEnabled ? "enabled" : "disabled")}), "
                          + $"3D views {threeD.SelectedItem} ({(threeD.IsEnabled ? "enabled" : "disabled")}), "
                          + $"bands {bands.SelectedItem} ({(bands.IsEnabled ? "enabled" : "disabled")})";
        Console.WriteLine("as Windows: " + State());
        format.SelectedIndex = 0;
        Settle();
        string after = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path) + ".svg-chosen.png");
        settings.CaptureRenderedFrame()!.Save(after);
        Console.WriteLine($"SVG chosen: {State()}; wrote {after}");
        format.SelectedIndex = 2;
        Settle();
        Console.WriteLine("EMF again: " + State());
        // Bitmap: Text disabled, showing its saved choice; 3D views and Field bands stay, for Copy as Vector.
        format.SelectedIndex = 3;
        Settle();
        string bitmap = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path) + ".bitmap-chosen.png");
        settings.CaptureRenderedFrame()!.Save(bitmap);
        Console.WriteLine($"Bitmap chosen: {State()}; wrote {bitmap}");
        format.SelectedIndex = 0;
        Settle();
        Console.WriteLine("SVG again: " + State());
    }
    return 0;
}

// --review-panel: the real Review panel on a seeded layout — no artwork is reviewed, the result is handed in.
static int ShowDrcPanel(string clay, string path, double w, double h)
{
    var model = LayoutPersistence.LoadFromFile(clay);
    var vm = new LayoutEditorViewModel(model, clay, new ConsoleSink())
    {
        Technology = TechnologyResolver.ResolveForDocument(model.TechRef, clay, null, new TechnologyCache()).Resolution.Tech,
        WireDesign = CircuitRF.Design.Layout.WBondCell.FindFor(clay) is { } wires ? CircuitRF.WBond.WBondIo.ReadFile(wires) : null,
    };
    var tool = new CircuitRF.Ui.ViewModels.Dock.DrcTool();
    tool.SetActiveLayout(vm);
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Drc.DrcToolView { DataContext = tool } };
    window.Show();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    vm.RunDrc();
    Console.WriteLine($"{vm.DrcSummaryText} ({clock.ElapsedMilliseconds} ms)");
    for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

static int ShowReviewPanel(string seed, string path, double w, double h)
{
    var view = new LayoutView { DisplayUnit = LayoutUnit.Um };
    var vm = new LayoutEditorViewModel(view);
    var tool = new ReviewTool();
    tool.SetActiveLayout(vm);
    var panel = tool.Panel;
    var window = new Window { Width = w, Height = h, Content = new CircuitRF.Ui.Views.Review.ReviewToolView { DataContext = tool } };
    window.Show();
    void Settle() { for (int k = 0; k < 4; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); } }
    Settle();

    long Mm(double mm) => (long)Math.Round(mm * 1000 * view.DbuPerMicron);
    CircuitRF.Design.Layout.Review.ReviewFinding Finding(string check, string layer, double x, double y, string sentence, string? measured)
    {
        var box = new Bbox(Mm(x), Mm(y), Mm(x + 0.3), Mm(y + 0.3));
        return new(check, new LayerKey(1, 0), CircuitRF.Design.Layout.Review.ReviewSeverity.Warning, sentence, measured,
                   [[box.MinX, box.MinY, box.MaxX, box.MinY, box.MaxX, box.MaxY, box.MinX, box.MaxY]], box,
                   CircuitRF.Design.Layout.Review.ReviewFinding.KeyOf(check, new LayerKey(1, 0), box)) { LayerName = layer };
    }
    string Title(string id) => CircuitRF.Design.Layout.Review.LayoutReview.FindCheck(id)!.Title;
    CircuitRF.Design.Layout.Review.ReviewCheckRow Row(string id, CircuitRF.Design.Layout.Review.ReviewCheckState state, string? why, int n) =>
        new(id, Title(id), state, why, n, 0);

    switch (seed)
    {
        case "checks":
        {
            var row = panel.Checks.First(c => c.Def.Id == "edge-copper").Thresholds[0];
            row.Text = "500";
            Console.WriteLine($"edge-copper pullback edited to {row.Text} {row.UnitText}; modified: {row.IsModified}; saved: "
                + string.Join(", ", view.Review?.Thresholds?.Select(kv => $"{kv.Key}={kv.Value}") ?? []));
            break;
        }
        case "result":
        {
            var vias = new[]
            {
                Finding("via-in-pad", "Top copper", 1, 1, "A 0.3 mm drill in C209 pad 2 (0.6 × 0.5 mm).", "0.3 mm"),
                Finding("via-in-pad", "Top copper", 4, 2, "A 0.3 mm drill in U3 pad 7 (1.0 × 1.0 mm).", "0.3 mm"),
            };
            var result = new CircuitRF.Design.Layout.Review.LayoutReviewResult(
                [Row("via-in-pad", CircuitRF.Design.Layout.Review.ReviewCheckState.Ran, null, 2),
                 Row("ground-via-distance", CircuitRF.Design.Layout.Review.ReviewCheckState.NotRun,
                     "No ground reference is flagged in the stackup. Flag the ground plane in the Technology Editor.", 0),
                 Row("edge-copper", CircuitRF.Design.Layout.Review.ReviewCheckState.Ran, null, 0)],
                vias, "Seeded", [], false) { DisplayUnit = LayoutUnit.Mm };
            view.ReviewAcceptances.Add(CircuitRF.Design.Layout.Review.ReviewAcceptance.For(vias[1], "Top copper", "Filled and capped via", DateTime.UtcNow));
            vm.ReviewResult = CircuitRF.Design.Layout.Review.ReviewAcceptance.Apply(result, view.ReviewAcceptances);
            break;
        }
        case "many":
        {
            var findings = Enumerable.Range(0, 5000).Select(i => Finding("stacked-traces", i % 2 == 0 ? "Top copper" : "Inner 1",
                i % 100 * 0.5, i / 100 * 0.5, $"Traces of two nets run on top of each other for {1 + i % 7}.2 mm.", $"{1 + i % 7}.2 mm")).ToList();
            vm.ReviewResult = new CircuitRF.Design.Layout.Review.LayoutReviewResult(
                [Row("stacked-traces", CircuitRF.Design.Layout.Review.ReviewCheckState.Ran, null, findings.Count)],
                findings, "Seeded", [], false) { DisplayUnit = LayoutUnit.Mm };
            Settle();
            foreach (var layer in panel.Rows.OfType<CircuitRF.Ui.Layout.Review.ReviewLayerResultRow>().ToList())
                if (!layer.IsExpanded) panel.Rows.OfType<CircuitRF.Ui.Layout.Review.ReviewLayerResultRow>().First(r => r.Title == layer.Title).ToggleExpandedCommand.Execute(null);
            break;
        }
        case "mmic":
            panel.IsMmic = true;
            Console.WriteLine($"reviewing as MMIC: {string.Join(", ", panel.Checks.Select(c => c.Def.Id))}");
            break;
        default:
            Console.Error.WriteLine($"--review-panel takes checks, result, many or mmic, not '{seed}'");
            return 2;
    }
    Settle();
    var list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "RowsList");
    int realised = list.GetRealizedContainers().Count();
    Console.WriteLine($"rows: {panel.Rows.Count:N0}; realised row containers: {realised}");
    foreach (var c in panel.Rows.OfType<CircuitRF.Ui.Layout.Review.ReviewCheckResultRow>())
        Console.WriteLine($"  {c.Title}: {c.CountText}{(c.HasDetail ? " — " + c.DetailText : "")}");
    window.CaptureRenderedFrame()!.Save(path);
    Console.WriteLine($"wrote {path}");
    return 0;
}

static bool Await2(Task<bool> task)
{
    Await(task);
    return task.Result;
}

static void Await(Task task)
{
    var until = DateTime.UtcNow.AddSeconds(120);
    while (!task.IsCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    if (!task.IsCompleted) throw new TimeoutException("the display did not finish loading");
    task.GetAwaiter().GetResult();
}

/// <summary>The application's own styles, resources and view templates, without circuitRF's App — whose
/// start-up opens windows and restores a workspace. Unlike tools/DocGen's DocsApp it merges no docs-only paint
/// remap, so the picture is what the application paints.</summary>
sealed class SnapshotApp : Application
{
    public override void Initialize()
    {
        var baseUri = new Uri("avares://CircuitRF.Ui/");
        Resources.MergedDictionaries.Add(
            new ResourceInclude(baseUri) { Source = new Uri("avares://CircuitRF.Ui/Styles/CircuitRfResources.axaml") });
        Styles.Add(
            new StyleInclude(baseUri) { Source = new Uri("avares://CircuitRF.Ui/Styles/CircuitRfStyles.axaml") });
        // An .svg capture takes the docs factory's black-alpha remap (DocsPaintRemap): Skia's SVG device drops the
        // fill of a translucent pure-black brush, which then draws as an opaque black slab. Merged last so it wins;
        // a PNG capture never takes it, so it stays exactly the application's paint.
        if (DocsRemap) Resources.MergedDictionaries.Add(CircuitRF.Ui.Diagnostics.DocsPaintRemap.Build(this));
        var app = new App();
        app.Initialize();
        foreach (var template in app.DataTemplates) DataTemplates.Add(template);
    }

    /// <summary>Set before the platform starts when the output is an .svg.</summary>
    public static bool DocsRemap { get; set; }
}

/// <summary>What the shell gives a hosted schematic for Push In and the library-part commands: the answers, printed
/// rather than acted on.</summary>
sealed class SnapshotHierarchy : CircuitRF.Ui.Schematic.IHierarchyHost
{
    public bool CanPushInto(EditableComponent? comp, SchematicEditModel? parentModel, out string? reason)
        => HierarchyResolver.CanPushInto(comp, parentModel, out reason);
    public void PushIntoCell(CircuitRF.Ui.Schematic.SchematicDocument doc, EditableComponent comp) => Console.WriteLine($"push into {comp.InstanceName}");
    public void PopOutOf(CircuitRF.Ui.Schematic.SchematicDocument doc) { }
    public void PopToLevel(CircuitRF.Ui.Schematic.SchematicDocument doc, int frameIndex) { }
    public void OpenCellInNewTab(CircuitRF.Ui.Schematic.SchematicDocument fromDoc, EditableComponent comp) { }
    public Task SaveSchematicDocumentAsync(CircuitRF.Ui.Schematic.SchematicDocument doc) => Task.CompletedTask;
    public Task ReReferenceCellAsync(CircuitRF.Ui.Schematic.SchematicDocument doc, EditableComponent comp) => Task.CompletedTask;
    public Task<string?> ReferenceExternalCellAsync() => Task.FromResult<string?>(null);
    public bool CanReferenceExternalCell => true;
    public void ShowStatus(string text) => Console.WriteLine($"[status] {text}");
}

/// <summary>The Messages panel, for --clay: each line printed as it is posted.</summary>
sealed class ConsoleSink : IMessageSink
{
    public void Post(MessageLevel level, string text, string? filePath = null) => Console.WriteLine($"[{level}] {text}");
    public void Clear() { }
}

/// <summary>--open-combo: the DPD card list to show opened in --analysis-dialog.</summary>
static class OpenComboArg { public static string? Name; /* --dpd-tab n[:orx|iq]: the DPD card's tab, and its Impairments page */ public static string? DpdTab; }
