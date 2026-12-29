using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CircuitRF.Design.Revision;
using CircuitRF.Ui.Messages;

namespace CircuitRF.Ui.Theming;

/// <summary>
/// Settings ▸ General ▸ <b>On Launch Action</b> — what the shell opens with.
///
/// <para><b>Serialized as an ORDINAL, and the combobox that sets it is a positional
/// <c>string[]</c> whose index is cast straight back to this enum</b>
/// (<c>SettingsView.LoadGeneralPrefs</c>). So a member is <b>APPENDED, never inserted</b>, and that
/// array is appended to in the SAME change — reordering either one silently changes what every
/// already-saved <c>preferences.json</c> means, with no error anywhere and no way for the user to
/// tell that their setting moved. <c>SmithWindowTests</c> asserts the two against each
/// other so the next person cannot get it wrong quietly.</para>
///
/// <para>Most members open a document. <see cref="LineCalculator"/>, <see cref="ModelComposer"/> and <see cref="Plugin"/>
/// open the tool's own window, in front of a shell left on Welcome, and at launch only: a new workspace does not open
/// another.</para>
/// </summary>
public enum LaunchAction
{
    Welcome,
    NewSchematic,
    NewWorkspace,
    OpenWorkspace,
    NewDataDisplay,
    NewSymbol,
    NewLayout,
    NewHarmonica,

    /// <summary>A new scratch <c>.csmith</c> (smith-chart.md §5.9, owner instruction). APPENDED —
    /// see this type's own remarks.</summary>
    NewSmithChart,

    /// <summary>A scratch <c>.c3d</c> to draw in at once, written by its first Save As (3D editor bugs round 2). APPENDED —
    /// see this type's own remarks.</summary>
    New3DDesign,

    /// <summary>No document at all: the shell opens with an empty document area. APPENDED — see this
    /// type's own remarks; the Settings combobox lists it directly under Welcome through its explicit
    /// row table, which is what lets display order differ from ordinal order.</summary>
    DoNothing,

    /// <summary>The Line Calculator's window. APPENDED — see this type's own remarks.</summary>
    LineCalculator,

    /// <summary>A new Model Composer window. APPENDED — see this type's own remarks.</summary>
    ModelComposer,

    /// <summary>The installed plugin <see cref="AppPreferences.LaunchPlugin"/> names. With it gone, the shell stays on Welcome
    /// and says why; the choice is kept, so installing it again brings it back. APPENDED — see this type's own remarks.</summary>
    Plugin,
}

/// <summary>
/// Settings ▸ On Launch ▸ <b>Window Layout</b> — the dock arrangement the shell opens with, and the
/// one View ▸ Reset Layout resets TO (there is deliberately no second place to choose a layout).
///
/// <para>The first two members were the old <c>LaunchPane</c> enum (<c>ProjectTree</c>/<c>Palette</c>)
/// and keep its ORDINALS, because the preference is serialized as a number: an existing
/// <c>preferences.json</c> holding <c>"launch_pane": 1</c> still means "the Library" after the rename.
/// <see cref="AppPreferences.LegacyLaunchPane"/> is what carries that value across.</para>
/// </summary>
public enum WindowLayout
{
    /// <summary>Project Tree and Library tabbed together on the left, Project Tree on top.</summary>
    ProjectTreeFocus,

    /// <summary>The same arrangement, with the Library's tab on top.</summary>
    LibraryFocus,

    /// <summary>Project Tree on the left, Library in its own column to the RIGHT of the documents.</summary>
    ProjectTreeAndLibrary,
}

public sealed class AppPreferences
{
    [JsonPropertyName("active_theme_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActiveThemeName { get; set; }

    // MRU list of workspace .cws paths, most-recent first, capped at 10.
    [JsonPropertyName("recent_workspaces")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RecentWorkspaces { get; set; }

    // MRU list of recently-placed component kinds (SymbolKind.ToString()) and vendor library parts
    // (VendorPartRef.Serialize()), most-recent first, capped at 12 — see RecentPlacement.
    [JsonPropertyName("recently_placed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RecentlyPlaced { get; set; }

    // The document toolbars' size, as a scale of their default height — one value for every
    // document, set by dragging a toolbar's bottom edge (Views.Shared.ToolbarSize). Null is 1.
    [JsonPropertyName("toolbar_scale")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ToolbarScale { get; set; }

    // Clipboard render policy — null means use the default (FollowSystem / transparent).
    [JsonPropertyName("copy_color_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CopyColorMode? CopyColorMode { get; set; }

    [JsonPropertyName("copy_transparent_background")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CopyTransparentBackground { get; set; }

    // The data block of a copied or exported SVG or PDF (Clipboard.PictureMetadata). Null: on, without hidden parameters or stackup.
    [JsonPropertyName("picture_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PictureMetadata { get; set; }

    [JsonPropertyName("picture_hidden_parameters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PictureHiddenParameters { get; set; }

    [JsonPropertyName("picture_stackup")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PictureStackup { get; set; }

    // Settings ▸ General ▸ Theme — light/dark, or follow the OS. Null means the default, which is
    // AppearanceMode.System: following the operating system is what circuitRF did before this setting
    // existed, so an installation that has never touched it behaves exactly as it always has. Per
    // USER and not per workspace — it is how someone likes to look at a screen, not a property of any
    // design — and shared by all three applications, which is why it is read at startup by each.
    [JsonPropertyName("appearance_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppearanceMode? Appearance { get; set; }

    // Launch behavior — null means use the defaults (Welcome / WindowLayout.ProjectTreeAndLibrary).
    [JsonPropertyName("launch_action")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LaunchAction? LaunchAction { get; set; }

    // The id of the plugin LaunchAction.Plugin opens; null for every other action.
    [JsonPropertyName("launch_plugin")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LaunchPlugin { get; set; }

    // The dock arrangement the shell opens with, and what View ▸ Reset Layout resets to. Null means
    // the shipped default, WindowLayout.ProjectTreeAndLibrary — including on a machine with no
    // preferences.json at all, which is exactly the fresh-install case.
    [JsonPropertyName("window_layout")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowLayout? WindowLayout { get; set; }

    // The pre-2026-08-15 name for the same setting, read once on load and never written back (see
    // AppPreferencesIo.Load). Kept so a user who chose "Palette" before the rename still gets the
    // Library focused, rather than being silently moved onto the new default.
    [JsonPropertyName("launch_pane")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowLayout? LegacyLaunchPane { get; set; }

    // Whether the dockers (Project Tree, Library, Properties, Analyses, Messages) are shown at app
    // launch and when a new workspace is created. Null means the default, which is ON (shown) — the
    // same arrangement circuitRF has always opened with. When false, dockers are collapsed exactly as
    // View ▸ Hide Dockers would collapse them (WorkspaceViewModel.ApplyShowDockersOnLaunchPreference).
    [JsonPropertyName("show_dockers_on_launch")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowDockersOnLaunch { get; set; }

    // Whether the Library palette shows its part-list sort headers (Part, Value, Description, Range). Null means
    // the default, which is OFF: the palette is narrow and the list sorts by value without them.
    [JsonPropertyName("show_library_sort_headers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowLibrarySortHeaders { get; set; }

    // Which kits' PCell generator scripts this installation has agreed to run, keyed by the kit's
    // absolute directory. DELIBERATELY here and not in .cws: a decision recorded inside a shared
    // workspace could be written by whoever sent you the workspace, which would defeat the prompt
    // entirely. See PCellTrustStore for the full reasoning.
    [JsonPropertyName(CircuitRF.Design.Layout.PCells.Wire.PCellTrustStore.PreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, bool>? PCellTrust { get; set; }

    // brief-plg-1 — which PLUGINS this installation has agreed to run, keyed by the plugin's absolute installed
    // directory. Its own key, so revoking a kit never touches a plugin; never in .cws for PCellTrust's reason.
    [JsonPropertyName(CircuitRF.Design.Plugins.PluginTrustStore.PreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, bool>? PluginTrust { get; set; }

    // Whether plugins may run at all; null is the default, ON. Read only through PluginHost.Policy, where the
    // no-plugins file and CRF_NO_PLUGINS=1 override it.
    [JsonPropertyName(CircuitRF.Design.Plugins.PluginPolicy.PreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PluginsEnabled { get; set; }

    // Plugin id → the installed version that is active; absent, the highest is (brief-plg-6 writes it).
    [JsonPropertyName("plugin_active")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? PluginActiveVersions { get; set; }

    // Folders run in place as plugins — Link folder… (brief-plg-6) adds to it.
    [JsonPropertyName("plugin_links")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PluginLinkedFolders { get; set; }

    // Ids of the plugins listed on the Tools menu itself rather than in Tools ▸ Plugins. Read and written through PluginHost.
    [JsonPropertyName("plugin_tools_menu")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PluginToolsMenu { get; set; }

    // Plugin id → the width its parameter dialog was last left at, so a user who widened it to see a long path finds
    // it that wide next time. Read and written only through PluginHost.
    [JsonPropertyName("plugin_dialog_widths")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? PluginDialogWidths { get; set; }

    // brief-plg-2 — plugin id → its panel window as last left: size, split positions, selected tabs. Per user.
    [JsonPropertyName("plugin_windows")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, CircuitRF.Ui.Plugins.PluginWindowMemory>? PluginWindows { get; set; }

    // brief-plg-2 — "<plugin id>|<workspace folder>" → the parameter text last sent from its panel there, so the panel
    // reopens where it was left. Per user and never in .cws: a colleague opening the workspace starts from the defaults.
    [JsonPropertyName("plugin_last_params")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, Dictionary<string, string>>? PluginLastParams { get; set; }

    // Which Python environment runs each gdsfactory kit on this machine, keyed by the kit's module
    // name (brief-gdf-2 R-gdf2-2b). Per USER, beside the trust decisions, and never in .cws: a
    // colleague opening the workspace is asked for theirs rather than handed a path from this machine.
    [JsonPropertyName(CircuitRF.Design.Layout.PCells.Wire.GdsfactoryInterpreterPreferences.PreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? GdsfactoryInterpreters { get; set; }

    // L5b / R16d: "Export offers to run DRC first. Not mandatory, not silent." Null means the default,
    // which is ON — catching a spacing error before it reaches a fab is most of DRC's value, and a
    // check the user has to remember to run before every export is one they will forget before the
    // export that mattered. Per USER, not per workspace: it is a working habit, not a property of a
    // design, and a workspace arriving from someone else must not silently turn a user's check off.
    [JsonPropertyName("check_drc_on_export")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CheckDrcOnExport { get; set; }

    // brief-lvs-12-gui.md R-lvs12-1e: the same gate for LVS, and null means the default, which is
    // OFF — the one place the two deliberately differ.
    //
    // LVS needs a SCHEMATIC, and exporting artwork alone is a legitimate thing to do: a fab package
    // for a board whose drawing lives elsewhere, a footprint library, a panel of test coupons. On by
    // default, every one of those would meet a comparison that could not run and a dialog about it,
    // which is the prompt people learn to dismiss unread — and once learned, it gets dismissed on
    // the export that mattered too.
    //
    // OFF WITH THE BOX VISIBLE IS NOT THE SAME AS ABSENT. A user who wants the gate can have it, and
    // discovers it in the same place DRC's lives; a user who does not is never interrupted.
    [JsonPropertyName("check_lvs_on_export")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CheckLvsOnExport { get; set; }

    // brief-img-5 R-im5-7 (overview D5): whether Create … from Image keeps the source picture under the result, locked
    // and faded. Null means ON. The dialog's Advanced checkbox starts from it, per run. And whether that dialog's
    // Advanced expander opens expanded — remembered per user, null is collapsed.
    [JsonPropertyName("keep_source_picture_under_result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepSourcePictureUnderResult { get; set; }

    [JsonPropertyName("image_dialog_advanced_expanded")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ImageDialogAdvancedExpanded { get; set; }

    // brief-ptu-5 R-ptu5-3: whether the plot mode's traces table lists one row per piece (Detailed) rather than one per
    // colour group. Remembered per user as the Advanced expander is; null is Simple.
    [JsonPropertyName("image_dialog_plot_traces_detailed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ImageDialogPlotTracesDetailed { get; set; }

    // brief-pdg-4 R-pdg4-5: how the plot dialog reads — "automatic", or null for Manual (by hand). Digitise Plot… opens in
    // it; the Touchstone entries always open in Automatic. Remembered per user as the traces table's mode is.
    [JsonPropertyName("image_dialog_plot_read_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageDialogPlotReadMode { get; set; }

    // Designer report (round 15): whether a symbol's facing and its footprint's placement angle follow each other.
    // Null means ON, the behaviour until now: Update Layout from Schematic turns a footprint when its symbol was turned
    // since the last sync, and Create Schematic from Artwork draws a shunt part above or below its line by the side of
    // the trace its copper is on. OFF, the two drawings are independent — a resistor drawn across the page has no
    // reason to sit across the board. Per USER: a way of working, not a property of a design.
    [JsonPropertyName("link_schematic_layout_orientation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LinkSchematicLayoutOrientation { get; set; }

    // brief-sdl-1 R-sdl1-4: whether Update Layout from Schematic places parts the schematic joins so their pins meet.
    // Null means ON. OFF, every new part goes into the packed rows, as before connected placement existed. Per USER,
    // like the orientation link beside it: a way of working, not a property of a design.
    [JsonPropertyName("connect_parts_on_update_layout")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConnectPartsOnUpdateLayout { get; set; }

    // brief-sdl-5 R-sdl5-2b: whether Update Layout from Schematic creates an EM setup for the layout (or brings the ones
    // it has up to date with the schematic's Ports). Null means OFF: writing a new file is not something a re-run should
    // start doing unasked. Per USER, like Connect parts beside it.
    [JsonPropertyName("em_setup_on_update_layout")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? EmSetupOnUpdateLayout { get; set; }

    // Whether the Wire Profile and Array Inductance panels open when a layout first gets wires (a drawn wire, a palette
    // drop, a paste, Update Layout from Schematic). Null means ON. OFF, they open only from the layout toolbar. Per USER.
    [JsonPropertyName("show_wire_panels_on_new_wires")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowWirePanelsOnNewWires { get; set; }

    // brief-pcd-10 R-pcd10-3: whether the PCell Designer draws its parameters as dimensions on the canvas. Null means ON.
    [JsonPropertyName("pcell_designer_dimensions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PCellDesignerDimensions { get; set; }

    // R-rf3-7. Whether importing artwork turns a PAINTED pour — a copper fill expressed as thousands
    // of abutting scanline strokes — back into the region it paints. Null means the default, which is
    // ON: the region is the shape the renderer, the mesher, the DRC engine and every writer want, and
    // a board that arrived as 29,000 strokes is neither editable copper nor meshable, which the import
    // already had to say in words. It is here rather than nowhere because the one case the default
    // cannot serve is real — comparing an import against its CAM source, or chasing an import bug,
    // needs the primitives exactly as authored. Per USER for CheckDrcOnExport's own reason: it is a
    // working habit, not a property of any design.
    [JsonPropertyName("coalesce_raster_fill_on_import")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CoalesceRasterFillOnImport { get; set; }

    // How far a chord may stray from an arc when a Gerber import turns a curve into a polyline, in MICRONS
    // whatever unit Settings shows it in. Null means GerberImport.DefaultArcToleranceMicrons (1 µm). Per USER
    // for CheckDrcOnExport's own reason — it is a working habit, not a property of any design.
    [JsonPropertyName("gerber_arc_tolerance_um")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GerberArcToleranceMicrons { get; set; }

    // The size mode a newly placed layout ruler starts in. Null means Fixed (R-rul-4: the temporary
    // measurement is the common use, and it wants to read at the same size at every zoom). Per USER
    // for CheckDrcOnExport's own reason — a working habit, not a property of a design. Serialized as
    // a number, like the other enums here, so RulerSizeMode's ordinals are part of this file's format.
    [JsonPropertyName("default_ruler_size_mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RulerSizeMode? DefaultRulerSizeMode { get; set; }

    // brief-dfr22-1 R-dfr22-1-1: the length and frequency unit circuitRF chooses for something NEW — a
    // workspace's technology, a layout, an analysis, a plot, a placed part's F row. Null is Automatic,
    // the behaviour before these existed. Stored by NAME ("Mil", "GHz"), unlike the ordinal enums
    // above, and read through PreferredUnits, where an unknown name is Automatic. Per USER for
    // CheckDrcOnExport's own reason; nothing below the firewall reads them — each takes the unit as
    // an argument.
    [JsonPropertyName("preferred_length_unit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreferredLengthUnit { get; set; }

    [JsonPropertyName("preferred_frequency_unit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreferredFrequencyUnit { get; set; }

    // The Instances panel's "Include sub-cells". Null means the default, which is OFF: the top level
    // is what the canvas shows, and a search that reads every cell below it is the one the user asks
    // for. Per USER for CheckDrcOnExport's own reason — a working habit, not a property of a design.
    [JsonPropertyName("instances_include_sub_cells")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? InstancesIncludeSubCells { get; set; }

    // The built-in wire-to-wire clearance, in MIL — the one number circuitRF's own assembly rule set
    // states, applied when a wirebond design references no `.wasm`. Null means the default (0.5 mil).
    // Per USER for CheckDrcOnExport's own reason, and stored in mil because mil is the unit it is
    // stated, shown and edited in. See WBondWireClearance for the full argument.
    [JsonPropertyName("wire_clearance_mil")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? WireClearanceMil { get; set; }

    // R-h8-4: folders holding device kits, for harmonicaRF's Set DUT. A PREFERENCE and not a
    // workspace: DeviceWorkerProviderResolver's folder-list constructor needs nothing else (src/Cli's
    // --kits already ships that form), and standing up a WorkspaceViewModel to reach it would drag in
    // the project tree, the dock layout, technologies and PCell resolvers — none of which the device
    // path reads. Per user rather than per workspace, because harmonicaRF standalone has no workspace.
    [JsonPropertyName("harmonica_kit_folders")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? HarmonicaKitFolders { get; set; }

    // brief vendorlib-1 R-vl1-4c (overview D3): the vendor libraries this user has added, remembered
    // per USER so New Workspace can reference them from the start and a workspace whose library is
    // missing can be repaired in one click. The WORKSPACE stays the truth — this is the convenience.
    [JsonPropertyName("vendor_libraries")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<UserVendorLibrary>? VendorLibraries { get; set; }

    // brief vendorlib-15 D6, §5c: the library publishers this user trusts, name → key fingerprint. Per user and never in
    // a workspace, which would let anyone who sends one vouch for themselves. src/Design reads the same key read-only
    // (PublisherTrust.PreferenceKey) so a headless check judges against the trust given here.
    [JsonPropertyName("trusted_publishers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? TrustedPublishers { get; set; }

    // Message timestamp display — null means default (Time). Serialized as a number, like the others.
    [JsonPropertyName("message_timestamp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageTimestampMode? MessageTimestamp { get; set; }

    // wbond.md §6.4: the defaults a newly drawn wire gets — 7 points on the seed arch, 1 mil
    // diameter, gold. Per USER rather than per design: they are how one shop's bonder is set up,
    // not a property of any one package, and a `.wBond` arriving from someone else must not silently
    // change what the next wire you draw looks like. Null means the shipped default.
    //
    // Gold is both the RF packaging norm and the metal of the LW1 validation set in
    // mom-wirebond-kernel.md, so the shipped default and the validated path agree.
    [JsonPropertyName("wbond_wire_points")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WBondWirePoints { get; set; }

    [JsonPropertyName("wbond_wire_diameter_nm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WBondWireDiameterNm { get; set; }

    [JsonPropertyName("wbond_wire_material")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WBondWireMaterial { get; set; }

    /// <summary>
    /// The z every new wire's FEET land at (owner, 2026-08-17) — the shipped 4 mil when unset.
    /// It governs both the wires a new wBond component is created with and the wires drawn in the
    /// layout view, which is the whole point of it being one setting: <i>"being consistent is more
    /// important than being right, and we can't guess what height the user wants the wire landings"</i>.
    ///
    /// <para><b>Zero is a real value here, unlike every other wBond default beside it.</b> A foot at
    /// z = 0 is a wire landing on the reference plane, and a NEGATIVE one is a foot in a cavity below
    /// it — both are geometry someone bonds. So this is honoured whenever it is present, where
    /// <see cref="WBondWireDiameterNm"/> and friends treat a non-positive stored value as absent.</para>
    ///
    /// <para>Per USER like the three above it: it describes how one shop's parts sit, not a property
    /// of any one design, and a <c>.wBond</c> arriving from someone else must not change what the next
    /// wire you draw looks like.</para>
    /// </summary>
    [JsonPropertyName("wbond_wire_foot_z_nm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WBondWireFootZNm { get; set; }

    // `wbond_panels_arranged` lived here and is GONE (2026-08-17). It recorded that this installation
    // had had the two wirebond panels arranged once, and the scope was wrong: a panel's home is
    // per-WORKSPACE, so the flag was already spent by the time the user's second workspace asked, and
    // that workspace — having no home for either panel — got them floating. The correct gate is the
    // per-panel "does this layout already place it", which WorkspaceViewModel.ArrangeWBondPanels
    // applies to the live layout and which needs nothing remembered between runs. An existing key in
    // someone's preferences.json is simply ignored on load and dropped on the next save.

    /// <summary>
    /// How far a PASTED wire is offset from whatever is already there (owner, 2026-08-16). It governs
    /// PLACEMENT only: the pitch WITHIN a copied group is whatever the copied wires had, and pasting
    /// never re-spaces them. Null means the shipped 5 mil.
    ///
    /// <para>It exists because paste used to apply one fixed 5 mil offset every time, so a second
    /// paste of the same clipboard landed exactly on the first — two wires on identical geometry,
    /// which makes the inductance matrix singular and was reported as an error with no third wire.
    /// See <c>WBondViewModel.PasteWiresAtFreePitch</c>.</para>
    /// </summary>
    [JsonPropertyName("wbond_paste_pitch_nm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WBondPastePitchNm { get; set; }

    // R-emp-6: the EM solver's core cap. Null means automatic (unbounded, i.e. what every run did
    // before it existed). DELIBERATELY here and not in the .cem: a core count is a property of the
    // MACHINE, not of the design, and a .cem travels with the workspace — opening a colleague's EM
    // setup must not pin your core count to theirs. Same reasoning as HarmonicaKitFolders and the
    // wirebond defaults. It is SHOWN in the EM Setup panel, because that is where the user is
    // standing when the cost lands, and it enters no provenance hash (R-emp-7) because it cannot
    // change an answer.
    [JsonPropertyName("em_max_cores")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EmMaxCores { get; set; }

    // brief-em3d-136 R-em3d136-1a: where Palace solves, "cpu" or "gpu"; absent (or anything else) means the CPU. Per
    // MACHINE for EmMaxCores' reason exactly (owner decision D1): a .cem travels with the workspace, and opening a
    // colleague's setup must not move your run onto a GPU you do not have, or off one you do. Enters no provenance hash.
    // See EmPalaceDevicePreference.
    [JsonPropertyName("em_palace_device")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmPalaceDevice { get; set; }

    // brief-emi-9 R-emi9-3: where EMerge factorises, "cpu" or "gpu"; absent (or anything else) means Automatic, which uses the
    // GPU sparse solver for a driven problem it is measured to be faster on. Per MACHINE for EmPalaceDevice's reason exactly,
    // never in the .cem/.c3d, and hashed nowhere. See EmEmergeDevicePreference.
    [JsonPropertyName("em_emerge_device")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmEmergeDevice { get; set; }

    // Owner request, 2026-11-08: the solver a new .cem starts with ("palace", "emerge" or "openems"; absent is Planar) and the
    // solver a new .c3d setup starts with (the same spellings; absent is EMerge, owner 2026-12-10). See EmSolverPreference.
    [JsonPropertyName("em_preferred_layout_solver")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmPreferredLayoutSolver { get; set; }

    [JsonPropertyName("em_preferred_3d_solver")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmPreferred3DSolver { get; set; }

    // The solver a new analysis on a schematic starts with ("vacask" or "ngspice"; absent is circuitRF). See CircuitSolverPreference.
    [JsonPropertyName("circuit_preferred_solver")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CircuitPreferredSolver { get; set; }

    // brief-emi-10 R-emi10-4: the memory ceiling, GB, a 3D run's solver and mesher processes are held to, below this machine's
    // memory. Null is Automatic: this machine's memory. Per MACHINE for EmMaxCores' reason exactly, never in the .cem/.c3d,
    // and handed to the run as an argument. See EmMemoryLimitPreference.
    [JsonPropertyName("em_memory_limit_gb")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? EmMemoryLimitGb { get; set; }

    // The scratch folder: where Gmsh stages a mesh and an unsaved 3D view runs (CircuitRF.Design.ScratchFolder). Null is the
    // system temp folder. Per MACHINE — it names a disk on this computer. See ScratchFolderPreference.
    [JsonPropertyName(CircuitRF.Design.ScratchFolder.PreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScratchFolder { get; set; }

    // brief-em3d-44 R-em3d44-5: the 3D snap's switches — the master and one per kind. Per USER, not per
    // document: how someone likes to snap is a working habit, and a .c3d from someone else must not change it.
    // Null means the shipped default (on, every kind). See Snap3DPreference.
    [JsonPropertyName("snap3d_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Snap3DEnabled { get; set; }

    // Whether a 3D design opens in the realistic view (Settings ▸ General). Per USER, a property of the machine's GPU, so
    // never in the .c3d — a document from someone with a faster machine must not switch a slower one into it. Null means
    // the shipped default (off). See Realistic3DPreference.
    [JsonPropertyName("view3d_realistic_on_open")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? View3DRealisticOnOpen { get; set; }

    // Whether a plot ADDED to a Data Display starts as a card (Settings ▸ Appearance ▸ Background cards). Per USER: a look
    // the person prefers, applied to what they add; a plot's own Card flag is what the .cdd saves. Null means the shipped
    // default (on). See PlotCardPreference.
    [JsonPropertyName("data_display_plots_as_cards")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DataDisplayPlotsAsCards { get; set; }

    // Whether a 3D view the compositor offers no usable GPU interop to (a remote X session, a VM) reads each frame back
    // and draws it in software instead of refusing to draw (Settings ▸ General). Per USER, a property of the machine.
    // Null means the shipped default (on). Read by Viewer3DPane.Host when a view opens.
    [JsonPropertyName("view3d_software_present")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? View3DSoftwarePresent { get; set; }

    // Whether the 3D views take Hertzon's mouse and keys (Settings ▸ General ▸ 3D View): a plain left drag draws a selection
    // rectangle, the middle button orbits, Shift + left pans and a right drag zooms. Per USER, a working habit, never in the
    // .c3d. Null means the shipped default (on); false is circuitRF's own scheme. See Interaction3DPreference.
    [JsonPropertyName("view3d_hertzon_interactivity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? View3DHertzonInteractivity { get; set; }

    // Show Edges (Settings ▸ General ▸ 3D View): the default 3D view draws every body's edges in a dark ink. Per user, a matter of
    // taste like the theme, never in the .c3d. Null means the shipped default (on). See Edges3DPreference.
    [JsonPropertyName("view3d_show_edges")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? View3DShowEdges { get; set; }

    [JsonPropertyName("snap3d_kinds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Snap3DKinds { get; set; }

    // 3D vector copy and drawing export (2026-09-27): Export Drawing…'s last choices (views, hidden edges, legend, text,
    // page, format). Per USER — a working habit, like the snap. Null until the first export. See Drawing3DPreference.
    [JsonPropertyName("drawing3d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CircuitRF.Ui.ThreeD.Drawing3DChoices? Drawing3D { get; set; }

    // brief-em3d-48 R-em3d48-3c: the 3D view's triangle budget — beyond it, array elements farthest from the eye are
    // drawn as their bounding boxes (and the status line says so). Per USER, a property of the machine it runs on. Null
    // means the shipped default (Scene3DFramePlan.DefaultTriangleBudget). See Lod3DPreference.
    [JsonPropertyName("view3d_triangle_budget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? View3DTriangleBudget { get; set; }

    // R-h9r2-18a: what a BRAND NEW harmonicaRF document's tickle starts at. Null means the shipped
    // default (on, −50 dBm). Per USER, not per document — see HarmonicaTickleDefaults' own reasoning,
    // the same "a .charm from someone else must not change your own working habit" rule
    // WBondWirePoints etc. already follow above. HarmonicaSettings.TickleEnabled/TickleDbm are what a
    // document was actually solved with and always win once one exists; this only seeds a new one.
    [JsonPropertyName("harmonica_tickle_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? HarmonicaTickleEnabled { get; set; }

    [JsonPropertyName("harmonica_tickle_dbm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HarmonicaTickleDbm { get; set; }

    /// <summary>
    /// Whether circuitRF downloads new versions in the background and installs them at the next
    /// relaunch. Null means the default, which is <b>ON</b>.
    ///
    /// <para><b>The nullable idiom is what delivers the default, and it has to.</b> A machine with no
    /// preferences.json at all — the fresh-install case — reads <c>AutomaticUpdates ?? true</c> and
    /// gets automatic updates on without a single line of first-run seeding. Never write a default
    /// value into the file: absence IS the default, and a seeded file would make the two
    /// indistinguishable.</para>
    ///
    /// <para><b>Per USER, and therefore shared by all three applications</b>, because
    /// <see cref="AppDataRoot"/> is one directory: the toggle set in circuitRF governs harmonicaRF
    /// and wBond as well. That is intended — "should this machine update itself" is a property of the
    /// user, not of which binary they happened to open — and the settings help text says so, because
    /// the scope of a checkbox should not be a surprise.</para>
    ///
    /// <para>Read it through <c>Updates.UpdatePolicy.Current</c> and nowhere else: a policy file
    /// beside the install and <c>CRF_NO_UPDATE_CHECK=1</c> both override it, and an override that is
    /// honoured in one place and forgotten in another is an override that does not exist.</para>
    /// </summary>
    [JsonPropertyName("automatic_updates")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutomaticUpdates { get; set; }

    /// <summary>
    /// Whether prerelease versions are offered. Null means the default, which is <b>ON</b> while
    /// circuitRF itself ships as a beta: the releases that exist to be run ARE the prereleases, and
    /// a default that hid them left the ordinary user on a channel with nothing on it.
    ///
    /// <para>Null carries more than "unset": it means the user has never touched the box, which is
    /// what lets the default change under an existing installation. An explicit <c>false</c> is a
    /// decision and is never overridden. The property that makes null trustworthy is that the
    /// settings dialog writes this key only from a user-driven change, never on load.</para>
    ///
    /// <para>A sub-item of <see cref="AutomaticUpdates"/> in the UI, and disabled while that is off.
    /// Turning it off DISCARDS a staged prerelease, and leaves a staged stable version alone — a user
    /// who unchecks the box and is then moved onto a beta at the next relaunch has been lied to by
    /// the checkbox.</para>
    /// </summary>
    [JsonPropertyName("include_beta_updates")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IncludeBetaUpdates { get; set; }

    /// <summary>
    /// Whether the <b>Release Notes</b> dialog opens the first time a newly installed version is
    /// launched. Null means the default, which is <b>ON</b> — the same nullable idiom, and for the
    /// same reason, as <see cref="AutomaticUpdates"/> above: absence IS the default, so a machine with
    /// no preferences.json needs no first-run seeding and a seeded file would make "never chosen" and
    /// "chosen to be on" indistinguishable.
    ///
    /// <para><b>It governs whether the dialog is SHOWN, never whether the version is recorded as
    /// seen.</b> A user who turns it off and later turns it back on gets the notes for the next
    /// version they install, not a backlog of the ones they skipped — see
    /// <c>Updates.ReleaseNotesGate</c>, which is the only thing that reads this.</para>
    ///
    /// <para>Per USER and therefore shared by all three applications, like every key around it; only
    /// circuitRF has a window to show the dialog over, which is why the checkbox sits in the Updates
    /// section rather than growing a fourth settings surface.</para>
    /// </summary>
    [JsonPropertyName("show_release_notes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowReleaseNotes { get; set; }

    /// <summary>
    /// Whether a kit may run its own EXTERNAL DEVICE WORKER — the separate process circuitRF starts
    /// to evaluate a vendor device model. Null means the default, which is <b>ON</b>.
    ///
    /// <para><b>The companion to <see cref="PCellTrust"/>, and it exists because that one had no
    /// companion.</b> A kit declares two kinds of program: generator scripts in
    /// <c>pcell-generators.json</c>, which have been gated behind an explicit prompt since B6, and a
    /// worker in <c>device-provider.json</c>, whose <c>command</c> resolves against the kit's own
    /// folder — so a kit can ship an executable and circuitRF starts it. Until this key existed, only
    /// one of the two asked (security review, 2026-08-25).</para>
    ///
    /// <para><b>Why this is a switch and not per-kit consent like <see cref="PCellTrust"/>.</b> Every
    /// kit installed before it existed evaluates its devices through a worker, so a per-kit prompt
    /// defaulting to "not yet asked" would put a dialog in front of workspaces that have always just
    /// run — and a prompt everyone meets on their existing work is a prompt they learn to dismiss.
    /// One switch, on by default, is the honest version of what this buys: somewhere to say no, and
    /// something an administrator can hold shut.</para>
    ///
    /// <para>Read it through <c>Security.ExternalWorkerPolicy.Current</c> and nowhere else: a
    /// <c>no-device-workers</c> file beside the install and <c>CRF_NO_DEVICE_WORKERS=1</c> both
    /// override it, and an override that is honoured in one place and forgotten in another is an
    /// override that does not exist.</para>
    /// </summary>
    [JsonPropertyName("external_device_workers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ExternalDeviceWorkers { get; set; }

    /// <summary>
    /// The Verilog-A compiler circuitRF runs to build a <c>.va</c> into the compiled model it can
    /// load. Null — the default — means "look on PATH", which is what a machine with a compiler
    /// installed normally wants and needs no configuration at all.
    ///
    /// <para><b>Per USER and not per workspace (owner, 2026-09-03).</b> It is a property of the
    /// MACHINE, exactly like the Python interpreter the PCell path already locates: a design that
    /// travels to someone else must not pin their toolchain to the author's, and a path that is
    /// right here is meaningless there. Same reasoning as <see cref="EmMaxCores"/> and
    /// <see cref="HarmonicaKitFolders"/>.</para>
    ///
    /// <para><b>An explicitly named compiler OUTRANKS PATH</b> — see
    /// <c>VerilogACompilerDiscovery.Find</c>. A preference that lost to PATH would be inert on
    /// exactly the machine that needed it: one with a compiler already on PATH that is the wrong
    /// version or the wrong build.</para>
    ///
    /// <para>circuitRF ships no compiler and links to none; it starts the one named here as a
    /// separate process, which is the same arm's-length arrangement as building circuitRF with a C
    /// compiler.</para>
    /// </summary>
    [JsonPropertyName("veriloga_compiler")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VerilogACompiler { get; set; }

    /// <summary>
    /// The zig a Verilog-A build for another platform links with (brief vendorlib-18 R-vl18-2c), or null to search the
    /// environment variable and PATH — <see cref="VerilogACompiler"/>'s shape and its reasons: per USER, a named path
    /// outranking PATH (<c>ZigDiscovery.Find</c>). circuitRF ships no linker.
    /// </summary>
    [JsonPropertyName("zig_linker")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ZigLinker { get; set; }

    // ── 3D EM solvers (brief-em3d-6, docs/design/em-3d.md §7.1) ──────────────────────────────────
    //
    // Three paths, one per program, in VerilogACompiler's shape and for its reasons: per USER because
    // where a program is installed is a property of the MACHINE, null meaning "search", and a named
    // path OUTRANKING the environment variable and PATH (SolverDiscovery.Find). Read through
    // SolverDiscovery and nowhere else; Em3dSolverPathInstaller is the seam.

    /// <summary>The Palace circuitRF runs — its <c>palace</c> wrapper, normally. Null means search.</summary>
    [JsonPropertyName("em3d_palace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dPalacePath { get; set; }

    /// <summary>The Gmsh circuitRF runs to mesh a Palace problem. Null means search.</summary>
    [JsonPropertyName("em3d_gmsh")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dGmshPath { get; set; }

    /// <summary>The openEMS circuitRF runs. Null means search.</summary>
    [JsonPropertyName("em3d_openems")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dOpenEmsPath { get; set; }

    /// <summary>brief-emi-2 — the Python EMerge runs in: an interpreter, or the folder of its virtual environment. Null
    /// means search, which for EMerge is CIRCUITRF_EMERGE and then the copy circuitRF installed, never PATH.</summary>
    [JsonPropertyName("em3d_emerge")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dEmergePath { get; set; }

    /// <summary>brief TRN-7 R-trn7-3 — the ngspice a transient analysis with Solver=ngspice runs. Null means search
    /// (CIRCUITRF_NGSPICE, PATH, the default directories, conda, then the copy circuitRF installed).</summary>
    [JsonPropertyName("ngspice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NgspicePath { get; set; }

    /// <summary>brief VCK-1 R-vck1-1 — the VACASK a run with Solver=vacask uses. Null means search (CIRCUITRF_VACASK, then the copy
    /// circuitRF installed, PATH and the default directories).</summary>
    [JsonPropertyName("vacask")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VacaskPath { get; set; }

    /// <summary>brief VCK-7 R-vck7-2 — whether an analysis newly set to an external solver converts its S-parameter files with the snp2le
    /// plugin, or states <c>SnpAs=refuse</c>. A saved bench is never changed by it.</summary>
    [JsonPropertyName("auto_convert_touchstone")]
    public bool AutoConvertTouchstone { get; set; } = true;

    /// <summary>HZN-8 — Hertzon's <c>hertzon-cli</c>: the program, or the folder Hertzon is installed in. Null means search
    /// (CIRCUITRF_HERTZON, CIRCUITRF_HERTZON_HOME, PATH, then the installer's own folders).</summary>
    [JsonPropertyName("hertzon_cli")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HertzonCliPath { get; set; }

    /// <summary>The MPI launcher Palace runs under (<c>mpirun</c>). Null means search — which finds the
    /// MPI a Spack-built Palace was linked against with no setup (PalaceRun.FindMpiLauncher).</summary>
    [JsonPropertyName("em3d_mpirun")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dMpiLauncherPath { get; set; }

    /// <summary>brief-em3d-26 R-em3d26-1d — where Palace is looked for: null (Automatic), <c>native</c>, or
    /// <c>wsl:&lt;distribution&gt;</c> (<see cref="CircuitRF.Design.Em3d.PalaceLocation"/>). Only Windows shows it.</summary>
    [JsonPropertyName("em3d_palace_location")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Em3dPalaceLocation { get; set; }

    // ── Revision control (RC-4, docs/design/revision-control.md §10A) ─────────────────────────────
    //
    // NINE application-wide preferences, all nullable and all absent-means-the-documented-default, in
    // the shape VerilogACompiler above already has. Their defaults have names —
    // CircuitRF.Ui.Revision.RevisionPreferenceDefaults and RevisionArming.KeepHistoryDefault — rather
    // than being literals repeated at the control and again at the reader.
    //
    // The TENTH row on that tab, "revision control for this workspace", is deliberately NOT here: it is
    // per-workspace state and lives in the .cws (CwsFile.RevisionControl). An installation-wide flag
    // cannot gate per-workspace state — correct for the first workspace and silently wrong for the
    // second — which is a mistake this repository has already made once and recorded.

    /// <summary>
    /// The git circuitRF drives. Null — the default — means "search <c>PATH</c>", which is what a
    /// machine with git installed normally wants and needs no configuration at all.
    ///
    /// <para>Exactly <see cref="VerilogACompiler"/>'s arrangement, for exactly its reasons: per USER
    /// because it is a property of the MACHINE, and a NAMED path outranks <c>PATH</c> because a
    /// preference that lost to <c>PATH</c> would be inert on the one machine that needed it. Read
    /// through <c>GitDiscovery.Find</c> and nowhere else; <c>GitPathInstaller</c> is the seam.</para>
    ///
    /// <para><b>This is the one row of the tab that stays reachable when git is absent</b>
    /// (§4.3, R-rc4-3) — the whole tab is hidden otherwise, and this field is how somebody with git in
    /// an unusual location makes it available in the first place.</para>
    /// </summary>
    [JsonPropertyName("revision_git_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RevisionGitPath { get; set; }

    /// <summary>
    /// The name every commit circuitRF makes is authored under (§4.4).
    ///
    /// <para><b>Per USER, applying to every workspace this person opens on this machine, and written
    /// to NO git config file.</b> The user's global config is wrong because circuitRF has no business
    /// changing a setting that affects every other repository on the machine. The REPOSITORY's config
    /// is worse: it makes a person a property of a DIRECTORY, so on a network share the second designer
    /// to open a workspace commits under the first one's name — silently, until somebody reads a
    /// history and disbelieves it. rev 2 of the architecture specified exactly that and rev 3 corrected
    /// it.</para>
    ///
    /// <para><b>The key name is <c>RevisionIdentity.NameKey</c>, not a literal</b>, because
    /// <c>src/Design</c> reads this same file: <c>src/Cli</c> cannot reference <c>AppPreferences</c>,
    /// and letting the headless case fall through to git's own resolution names NOBODY on a fresh
    /// Windows machine — which refused the AI-batch checkpoint for exactly the population it protects.
    /// The two sides agree by this constant.</para>
    ///
    /// <para>Pre-filled in the settings tab from the user's existing global git identity if they have
    /// one, and never written back to it: reading it is unobjectionable, and only writing it was ever
    /// the problem.</para>
    /// </summary>
    [JsonPropertyName(RevisionIdentity.NameKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RevisionIdentityName { get; set; }

    /// <inheritdoc cref="RevisionIdentityName"/>
    [JsonPropertyName(RevisionIdentity.EmailKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RevisionIdentityEmail { get; set; }

    /// <summary>
    /// <b>Keep a history of my workspaces</b> — the switch that makes every other row on the tab
    /// reachable (§5.7a, §12 Q13). Null means <c>RevisionArming.KeepHistoryDefault</c>, which is
    /// <b>on</b>.
    ///
    /// <para><b>It ships on</b> because §12 Q5 puts the floor in before the capability arrives and a
    /// floor that has to be found in a settings tab is not one — and because §4.3 already makes the
    /// whole feature invisible to anyone without git, so the default only ever reaches somebody who
    /// installed git deliberately.</para>
    ///
    /// <para><b>It is the DEFAULT a workspace with no recorded setting of its own falls back to, not a
    /// flag that gates them</b> — <c>CwsFile.RevisionControl</c> outranks it, for that workspace only.
    /// Off means circuitRF writes nothing in any workspace and DELETES nothing in any workspace; every
    /// history already taken stays browsable and restorable, and turning it back on resumes them
    /// all.</para>
    /// </summary>
    [JsonPropertyName("revision_keep_history")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RevisionKeepHistory { get; set; }

    /// <summary>
    /// How long automatic restore points are kept, in days (§5.6). Null means
    /// <c>RevisionPreferenceDefaults.RetentionDays</c>.
    ///
    /// <para><b>An age can never override the count floor</b> below it. That is §5.6's first rule and
    /// it is what makes a clock jump harmless: a machine whose clock leaps a century forward would
    /// otherwise expire everything on the next sweep.</para>
    /// </summary>
    [JsonPropertyName("revision_retention_days")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevisionRetentionDays { get; set; }

    /// <summary>
    /// <b>Always keep at least N restore points</b>, whatever any timestamp says (§5.6 rule 1). Null
    /// means <c>RevisionPreferenceDefaults.MinimumRestorePoints</c>, and the value can never be set
    /// below <c>RevisionPreferenceDefaults.MinimumRestorePointsFloor</c> — including by typing one.
    /// </summary>
    [JsonPropertyName("revision_minimum_restore_points")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevisionMinimumRestorePoints { get; set; }

    /// <summary>
    /// Take a restore point when a workspace closes (§5.3). Null means on.
    ///
    /// <para>Close is the boundary §5.3 identifies as the one that reliably exists in every session,
    /// and it is behind the user rather than in front of them.</para>
    /// </summary>
    [JsonPropertyName("revision_checkpoint_on_close")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RevisionCheckpointOnClose { get; set; }

    /// <summary>
    /// The repository size at which circuitRF packs on its own, in megabytes (§2.4). Null means
    /// <c>RevisionPreferenceDefaults.PackThresholdMb</c>.
    ///
    /// <para>Ordinary users never touch this. It exists because §2.4 means somebody eventually asks
    /// where the disk went — and because git's OWN automatic trigger counts loose objects, which
    /// RC-3 measured never firing on a workspace repository at all. <b>Packing never reclaims.</b></para>
    /// </summary>
    [JsonPropertyName("revision_pack_threshold_mb")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevisionPackThresholdMb { get; set; }

    /// <summary>
    /// The age the reclaim action is proposed with, in days — reclaim space from restore points thinned
    /// longer ago than this (§5.6a). Null means <c>RevisionPreferenceDefaults.ReclaimAgeDays</c>.
    ///
    /// <para><b>This field on its own does nothing, and nothing reclaims on a schedule.</b> It is the
    /// value the tab's one confirmed destructive action opens on. Reclaiming destroys only states that
    /// have already been thinned — every live restore point and every commit survives — but after it
    /// those states cannot be brought back by anyone, which is why it is never automatic.</para>
    /// </summary>
    [JsonPropertyName("revision_reclaim_age_days")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RevisionReclaimAgeDays { get; set; }

    /// <summary>
    /// Settings ▸ Technology — which technology the New Workspace picker opens pre-selected on, by
    /// its file-stem id. Null means the user has never chosen, which reads as
    /// <c>ShippedTechnologies.DefaultId</c>.
    ///
    /// <para><b>Written here and read below the firewall.</b> The value is consumed by
    /// <see cref="CircuitRF.Design.Layout.TechnologyCatalog.DefaultId"/>, which <c>src/Cli</c> reads
    /// so that <c>circuitrf new workspace</c> with no <c>--tech</c> creates what the dialog would —
    /// R-aut3-3's rule, which a preference the CLI could not see would have quietly broken. The two
    /// agree by <c>TechnologyCatalog.DefaultIdPreferenceKey</c>, exactly as the commit identity's two
    /// keys are shared with <c>RevisionIdentity</c>.</para>
    ///
    /// <para><b>An id that no longer names anything is NOT cleaned up here.</b> Removing a technology
    /// leaves this naming it, and the catalog falls back to the shipped default — so re-installing the
    /// same file restores the choice rather than silently having forgotten it.</para>
    /// </summary>
    [JsonPropertyName(CircuitRF.Design.Layout.TechnologyCatalog.DefaultIdPreferenceKey)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultTechnologyId { get; set; }

    /// <summary>
    /// The Smith Chart tool's discrete capacitor ladder, <b>in FARADS</b> — what
    /// <c>SmithDesign.SnapToPreferredValues</c> snaps a capacitance onto.
    /// </summary>
    /// <remarks>
    /// <b>Null means the shipped ladder</b> (<see cref="CircuitRF.Design.Smith.SmithPreferredValues"/>
    /// — E12, 0.1 pF … 100 nF), and that is what makes <i>Revert to shipped values</i> a one-line
    /// operation rather than a second copy of the table: reverting writes null here, so a user who
    /// reverts then picks up whatever a later circuitRF ships instead of being frozen on today's
    /// list. An empty list is never stored — the editor refuses one, because a ladder with nothing
    /// on it leaves the toggle switched on and doing nothing with no symptom at all.
    ///
    /// <para><b>Base SI, and the field name carries the unit</b> — the `.csmith`'s own convention
    /// and, one level up, <c>src/Engine/RESOLVED.md</c>'s sweep-unit trap: a mark read without its
    /// scale once produced a run at 2 Hz that looked entirely normal. A list of bare picofarads
    /// here would be four orders of magnitude of silence.</para>
    ///
    /// <para><b>It is per-USER and not per-workspace</b>, on purpose: it describes the parts drawer
    /// somebody buys out of, which does not change when they open a different design.</para>
    /// </remarks>
    [JsonPropertyName("smith_preferred_capacitors_farad")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<double>? SmithPreferredCapacitorsFarad { get; set; }

    /// <summary>The same for inductance, <b>in HENRIES</b>. Null is the shipped ladder — E12,
    /// 0.1 nH … 100 µH. See <see cref="SmithPreferredCapacitorsFarad"/>.</summary>
    [JsonPropertyName("smith_preferred_inductors_henry")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<double>? SmithPreferredInductorsHenry { get; set; }

    /// <summary>The resistor ladder, <b>in OHMS</b> — what an optimizer entry with
    /// <c>discrete=preferred</c> on a resistance snaps to (brief-tuneopt-8 R-to8-2). Null is the
    /// shipped ladder — E24, 1 Ω … 10 MΩ. The Smith Chart never snaps a resistance (its §5.6a), so
    /// it reads only the other two. See <see cref="SmithPreferredCapacitorsFarad"/>.</summary>
    [JsonPropertyName("preferred_resistors_ohm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<double>? PreferredResistorsOhm { get; set; }

    // brief-oasis-gdstk.md R-oas-4b: the OASIS (gdstk) export dialog's four options, remembered from one
    // export to the next. Null is the default (OasisWriteOptions.Default: compression 6, rectangles and
    // trapezoids detected, CRC32, no standard properties). Per USER for CheckDrcOnExport's own reason:
    // how a user hands files to their mask shop is a working habit, not a property of a design.
    // Validation is stored by name ("none", "crc32", "checksum32") so the file stays readable.
    [JsonPropertyName("oasis_compression_level")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? OasisCompressionLevel { get; set; }

    [JsonPropertyName("oasis_detect_rectangles_and_trapezoids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OasisDetectRectanglesAndTrapezoids { get; set; }

    [JsonPropertyName("oasis_validation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OasisValidation { get; set; }

    [JsonPropertyName("oasis_standard_properties")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OasisStandardProperties { get; set; }

    // brief-wsc — Settings ▸ General ▸ Copy Window & Copy as Vector: what Copy Window puts on the clipboard. Per USER: how
    // someone pastes pictures into their documents is a working habit, not a property of a design. Null is each one's
    // default (SVG, text as text, a 3D view as its picture). Ordinals, like every enum here: APPEND members only.
    [JsonPropertyName("window_capture_format")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CircuitRF.Ui.Capture.WindowCaptureFormat? WindowCaptureFormat { get; set; }

    [JsonPropertyName("window_capture_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CircuitRF.Ui.Capture.WindowCaptureText? WindowCaptureText { get; set; }

    [JsonPropertyName("window_capture_3d")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CircuitRF.Ui.Capture.WindowCapture3D? WindowCapture3D { get; set; }

    /// <summary>The colour bands a field plot is drawn in, in a 3D view's vector picture (Em3dFieldBands.Choices); null is 32.</summary>
    [JsonPropertyName("window_capture_field_bands")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WindowCaptureFieldBands { get; set; }
}

/// <summary>One entry of the per-user vendor-library list (<see cref="AppPreferences.VendorLibraries"/>).</summary>
public sealed class UserVendorLibrary
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";

    /// <summary>Whether File ▸ New Workspace references it, ticked on Settings ▸ Vendor Libraries. OFF for a library
    /// added from now on (owner, 2026-12-13): on by default, every library added to any one workspace went into every
    /// later one, from a tick nobody had seen. An entry already saved keeps the value it was written with.</summary>
    [JsonPropertyName("use_in_new_workspaces")] public bool UseInNewWorkspaces { get; set; }
}

public static class AppPreferencesIo
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented              = true,
        DefaultIgnoreCondition     = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    // The one per-user state directory, so a tool can redirect it (see CircuitRF.Ui.AppDataRoot).
    private static string PrefsDir => AppDataRoot.Dir;

    private static string PrefsPath => Path.Combine(PrefsDir, "preferences.json");

    /// <summary>
    /// Whether a preferences file exists <i>at all</i> — the cheapest honest answer to "has this
    /// installation ever been used before", which is what
    /// <c>Updates.ReleaseNotesGate.CaptureAtStartup</c> has to settle before anything writes one.
    ///
    /// <para>Exposed rather than having callers rebuild the path, because the path is redirectable
    /// (<see cref="AppDataRoot"/>) and a second copy of it would be right until the day a tool moved
    /// the state directory.</para>
    /// </summary>
    public static bool FileExists => File.Exists(PrefsPath);

    /// <summary>
    /// The one in-process copy of the preferences (MW1 R-mw1-8). Read from disk once, on first use,
    /// and thereafter the authority: <see cref="Update"/> mutates it and writes the whole file back.
    ///
    /// <para><b>Why an instance and not a file lock.</b> Load → mutate one field → save loses the
    /// other window's edit whenever two of them do it at once, and Recent Workspaces is touched by
    /// every workspace open, so with two windows that stops being theoretical. Two windows in ONE
    /// process is the case that matters here — inventing cross-process file locking that then has to
    /// work on three platforms buys nothing this needs. (It was already latent: harmonicaRF and wBond
    /// share this file, as separate processes.)</para>
    /// </summary>
    private static AppPreferences? _current;
    private static readonly Lock _gate = new();

    /// <summary>
    /// A SNAPSHOT of the current preferences — safe to hand out and safe to mutate, because mutating
    /// it changes nothing until it is written back through <see cref="Update"/>. Returning the shared
    /// instance itself would make an incidental read-and-poke into a silent global edit.
    /// </summary>
    public static AppPreferences Load()
    {
        lock (_gate) return Copy(Shared());
    }

    /// <summary>The shared instance, read from disk on first use. Callers must hold <c>_gate</c>.</summary>
    private static AppPreferences Shared()
    {
        if (_current is not null) return _current;

        try
        {
            if (File.Exists(PrefsPath))
            {
                _current = Migrate(JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(PrefsPath), JsonOpts)
                                   ?? new AppPreferences());
                return _current;
            }
        }
        catch { /* corrupt prefs — start fresh */ }

        _current = new AppPreferences();
        return _current;
    }

    private static AppPreferences Copy(AppPreferences source)
    {
        try
        {
            return JsonSerializer.Deserialize<AppPreferences>(
                       JsonSerializer.Serialize(source, JsonOpts), JsonOpts)
                   ?? new AppPreferences();
        }
        catch { return new AppPreferences(); }
    }

    /// <summary>
    /// Forgets the in-memory copy, so the next read comes off disk again. For tests, and for anything
    /// that redirects <see cref="AppDataRoot"/> mid-process — the cached instance belongs to whichever
    /// directory it was read from.
    /// </summary>
    public static void InvalidateCache()
    {
        lock (_gate) _current = null;
    }

    /// <summary>
    /// Folds retired preference keys into their current ones, on READ rather than by rewriting the
    /// file — a user who runs an older build in between then still finds their setting where that
    /// build looks for it. Idempotent; separate from <see cref="Load"/> only so it is testable
    /// without a real preferences.json.
    /// </summary>
    public static AppPreferences Migrate(AppPreferences prefs)
    {
        // "launch_pane" (Focus Pane) → "window_layout" (Window Layout), 2026-08-15. The ordinals were
        // deliberately preserved by the rename, so this carries the value across as-is.
        prefs.WindowLayout   ??= prefs.LegacyLaunchPane;
        prefs.LegacyLaunchPane = null;
        return prefs;
    }

    /// <summary>
    /// Replaces the preferences wholesale. Adopts <paramref name="prefs"/> as the in-process copy, so
    /// a caller that saved a snapshot does not then read back the value it just overwrote.
    /// </summary>
    public static void Save(AppPreferences prefs)
    {
        lock (_gate)
        {
            _current = prefs;
            WriteLocked(prefs);
        }
    }

    /// <summary>
    /// Mutate → save in one step, against the ONE in-process copy, so partial writes never clobber
    /// other fields — including a field another WINDOW changed a moment ago (MW1 R-mw1-8). This is
    /// the single write path; everything that changes a preference goes through it.
    /// </summary>
    public static void Update(Action<AppPreferences> mutate)
    {
        lock (_gate)
        {
            var prefs = Shared();
            mutate(prefs);
            WriteLocked(prefs);
        }
    }

    /// <summary>
    /// brief-plg-6 §4 — the keys whose authority is the FILE, never this in-process copy. <c>circuitRF plugin deny</c>
    /// (and <c>plugin install --link</c>, <c>uninstall</c>) merge them into <c>preferences.json</c> while the window may be
    /// open; a whole-file save that wrote its own copy of them back would silently undo a revoked permission — a plugin
    /// the person denied would become allowed again. So every write keeps the file's value of each, and the window
    /// changes one only through <see cref="UpdatePluginTrust"/>, which merges a single key.
    /// </summary>
    private static readonly string[] FileOwnedKeys =
        [CircuitRF.Design.Plugins.PluginTrustStore.PreferenceKey, CircuitRF.Design.Plugins.PluginPreferences.LinksKey];

    /// <summary>
    /// Records one plugin decision — <paramref name="directoryKey"/> allowed, denied, or (null) forgotten — merged into
    /// the trust table AS THE FILE HOLDS IT NOW, every other row kept. The window's only way to change that table.
    /// </summary>
    public static void UpdatePluginTrust(string directoryKey, bool? allowed)
    {
        lock (_gate)
        {
            WriteLocked(Shared(), owned =>
            {
                string table = CircuitRF.Design.Plugins.PluginTrustStore.PreferenceKey;
                var rows = owned[table] as System.Text.Json.Nodes.JsonObject ?? [];
                foreach (string k in System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(rows, kv => kv.Key)))
                    if (string.Equals(k, directoryKey, StringComparison.OrdinalIgnoreCase)) rows.Remove(k);
                if (allowed is { } a) rows[directoryKey] = a;
                owned[table] = rows.Count == 0 ? null : rows.DeepClone();
            });
        }
    }

    private static void WriteLocked(AppPreferences prefs, Action<System.Text.Json.Nodes.JsonObject>? editFileOwned = null)
    {
        try
        {
            Directory.CreateDirectory(PrefsDir);
            var node = JsonSerializer.SerializeToNode(prefs, JsonOpts) as System.Text.Json.Nodes.JsonObject ?? [];

            // The file-owned keys come from the file as it is now. Only with no readable file at all — the first write
            // on this machine — is the in-process copy the best answer there is.
            System.Text.Json.Nodes.JsonObject? onDisk = null;
            try
            {
                if (File.Exists(PrefsPath)) onDisk = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(PrefsPath)) as System.Text.Json.Nodes.JsonObject;
            }
            catch (JsonException) { }
            var owned = new System.Text.Json.Nodes.JsonObject();
            foreach (string key in FileOwnedKeys)
                if ((onDisk ?? node)[key] is { } value) owned[key] = value.DeepClone();
            editFileOwned?.Invoke(owned);

            foreach (string key in FileOwnedKeys)
            {
                node.Remove(key);
                if (owned[key] is { } value) node[key] = value.DeepClone();
            }
            File.WriteAllText(PrefsPath, node.ToJsonString(JsonOpts));

            // The in-process copy follows what was written, so a later read in this window answers the same.
            prefs.PluginTrust = owned[CircuitRF.Design.Plugins.PluginTrustStore.PreferenceKey]?.Deserialize<Dictionary<string, bool>>(JsonOpts) is { } t
                ? new Dictionary<string, bool>(t, StringComparer.OrdinalIgnoreCase) : null;
            prefs.PluginLinkedFolders = owned[CircuitRF.Design.Plugins.PluginPreferences.LinksKey]?.Deserialize<List<string>>(JsonOpts);
        }
        catch { /* non-critical — preference loss is recoverable */ }
    }
}
