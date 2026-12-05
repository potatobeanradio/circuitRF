using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.ViewModels.Dock;

// ── Per-tile ViewModel ────────────────────────────────────────────────────────

/// <summary>
/// Observable wrapper around a <see cref="PaletteItem"/> for one tile in the Library Palette.
/// <see cref="IsArmed"/> is updated by <see cref="PaletteTool"/> when the armed state changes.
/// <see cref="ArmCommand"/> toggles the armed state via <see cref="PlacementService"/>.
/// </summary>
public sealed partial class PaletteTileVm : ObservableObject
{
    public PaletteItem Item { get; }

    [ObservableProperty]
    private bool _isArmed;

    public ICommand ArmCommand { get; }

    /// <summary>
    /// Second tooltip line. For a kit part this is the KIT it came from — the useful fact, and the
    /// one the user is actually asking when they hover. Its <see cref="ComponentCategory"/> is the
    /// catch-all bucket every kit part shares and says nothing.
    /// </summary>
    public string CategoryLabel => Item.Vendor?.Library ?? Item.Pdk?.KitName ?? Item.Category.ToString();

    /// <summary>
    /// The kind whose glyph the tile draws: a vendor part's own glyph (C or L) rather than the SPICE
    /// box every vendor part's kind would draw, so a Recently Used capacitor looks like one.
    /// </summary>
    public SymbolKind GlyphKind => Item.Vendor is { } v && VendorPartPlacement.GlyphKind(v.Glyph) is { } k ? k : Item.Kind;

    internal PaletteTileVm(PaletteItem item, Action<PaletteItem> arm)
    {
        Item       = item;
        ArmCommand = new RelayCommand(() => arm(item));
    }
}

// ── Category selector entry ───────────────────────────────────────────────────

/// <summary>
/// Category selector entry for the Library Palette header ComboBox.
/// Covers virtual (All / Common / Recently Used) and real <see cref="ComponentCategory"/> values.
/// </summary>
public sealed class PaletteCategoryEntry
{
    public string DisplayName { get; }
    internal PaletteCategoryKind Kind { get; }
    internal ComponentCategory? Real { get; }

    private PaletteCategoryEntry(string name, PaletteCategoryKind kind, ComponentCategory? real = null)
    {
        DisplayName = name;
        Kind        = kind;
        Real        = real;
    }

    /// <summary>
    /// What the Type button shows while this entry is selected — its place in the menu, e.g.
    /// <c>Library ▸ Capacitors ▸ Series</c> (R-vl2-1a). The display name for a top-level entry.
    /// </summary>
    public string Breadcrumb => _breadcrumb ?? DisplayName.Trim();
    private string? _breadcrumb;

    /// <summary>Kit name this entry filters to; null for every non-kit entry.</summary>
    internal string? KitName { get; private init; }

    /// <summary>The vendor library this entry shows; null for every other entry.</summary>
    internal string? VendorLibrary { get; private init; }

    /// <summary>
    /// The folder or file inside <see cref="VendorLibrary"/> this entry narrows to, relative to the
    /// library root with <c>/</c> separators; empty for the whole library.
    /// </summary>
    internal string VendorPath { get; private init; } = "";

    /// <summary>
    /// The kit's own sub-category this entry narrows to, or null for the kit's own entry — which
    /// shows everything the kit offers.
    /// </summary>
    internal string? KitCategory { get; private init; }

    internal static PaletteCategoryEntry ForAll()             => new("All",               PaletteCategoryKind.All);
    internal static PaletteCategoryEntry ForAllAlphabetical() => new("All - Alphabetical", PaletteCategoryKind.AllAlphabetical);
    internal static PaletteCategoryEntry ForCommon()          => new("Common",             PaletteCategoryKind.Common);
    internal static PaletteCategoryEntry ForRecentlyUsed()    => new("Recently Used",       PaletteCategoryKind.RecentlyUsed);

    internal static PaletteCategoryEntry ForReal(ComponentCategory cat) =>
        new(RealDisplayName(cat), PaletteCategoryKind.Real, cat);

    /// <summary>One imported kit, listed under its own name. Shows every part the kit offers.</summary>
    internal static PaletteCategoryEntry ForKit(string kitName) =>
        new(kitName, PaletteCategoryKind.Kit) { KitName = kitName };

    /// <summary>
    /// One of a kit's OWN groupings, listed directly beneath that kit and indented so the nesting
    /// reads at a glance — a flat combo cannot show a tree, and a kit with a hundred parts is
    /// unbrowsable without one.
    /// </summary>
    internal static PaletteCategoryEntry ForKitCategory(string kitName, string category) =>
        new(SubEntryIndent + category, PaletteCategoryKind.Kit)
        { KitName = kitName, KitCategory = category, _breadcrumb = kitName + VendorMenuTree.Step + category };

    /// <summary>A vendor library, or a folder or file inside it (brief vendorlib-2 R-vl2-1).</summary>
    internal static PaletteCategoryEntry ForVendor(string library, string path, string breadcrumb) =>
        new(breadcrumb, PaletteCategoryKind.Vendor)
        { VendorLibrary = library, VendorPath = path, _breadcrumb = breadcrumb };

    /// <summary>True when <paramref name="other"/> selects the same thing — what survives a rebuild.</summary>
    internal bool SameSelection(PaletteCategoryEntry? other)
        => other is not null && other.Kind == Kind && other.Real == Real
        && string.Equals(other.KitName, KitName, StringComparison.Ordinal)
        && string.Equals(other.KitCategory, KitCategory, StringComparison.Ordinal)
        && string.Equals(other.VendorLibrary, VendorLibrary, StringComparison.OrdinalIgnoreCase)
        && string.Equals(other.VendorPath, VendorPath, StringComparison.Ordinal);

    /// <summary>Leading spaces that make a sub-entry read as nested under the kit above it.</summary>
    private const string SubEntryIndent = "    ";

    private static string RealDisplayName(ComponentCategory c) => c switch
    {
        ComponentCategory.TransmissionLine => "Transmission Line",
        ComponentCategory.Mmic             => "MMIC",
        ComponentCategory.DataFiles        => "Data Files",
        _                                  => c.ToString()
    };
}

internal enum PaletteCategoryKind { All, AllAlphabetical, Common, RecentlyUsed, Real, Kit, Vendor }

// ── PaletteTool ───────────────────────────────────────────────────────────────

/// <summary>
/// Dock Tool hosting the Library Palette.
/// Carries category-filter and search-query state; exposes <see cref="DisplayedItems"/> computed
/// via <see cref="LibraryCatalog"/>.  Placement arming lives here (steps 4+).
/// </summary>
public sealed partial class PaletteTool : Tool, IActivatableTool
{

    // ── Activation focus (owner, 2026-08-25) ──────────────────────────────────
    //
    //  Clicking this panel's TAB leaves keyboard focus on the tab — Dock's chrome, outside this
    //  panel's view — so the view's key handler is not on the event's route and Page Up/Down never
    //  arrive. The view listens here and focuses its own content instead. Same mechanism document
    //  tabs have had all along (IActivatableDocument); tools were never given it.

    private readonly ActivationFocusRelay _activationFocus = new();

    public event Action? ActivationFocusRequested
    {
        add    => _activationFocus.Requested += value;
        remove => _activationFocus.Requested -= value;
    }

    public void RequestActivationFocus() => _activationFocus.Request();

    public bool ConsumeActivationFocus() => _activationFocus.Consume();

    // ── Opening width (owner, 2026-09-13) ─────────────────────────────────────

    private int _requestedGlyphColumns;

    /// <summary>
    /// Asks the panel to open at the DEFAULT number of glyph columns rather than at whatever its
    /// share of the window happens to come to.
    ///
    /// <para><b>Why this is not simply the layout's proportion.</b> A dock column's width is a
    /// FRACTION of the window, and <c>DockLayoutDefaults.LibraryColumnProportion</c> is the fraction
    /// that gives two glyph columns at the window's own OPENING size. Reset Layout on a window that
    /// has since been widened applies the same fraction to a bigger number and lands on three
    /// columns — the shipped default arrangement, not showing the shipped default palette. Only the
    /// view knows the pixel width, so the request is carried to it and
    /// <c>PaletteColumnPin</c> converts it back to a fraction against the window as it stands.</para>
    ///
    /// <para>Raised BEFORE the view exists, on every one of these paths — the dock tree is built
    /// first and laid out later — which is why it is a latch to be consumed rather than an event,
    /// exactly like <see cref="RequestActivationFocus"/> beside it.</para>
    /// </summary>
    public void RequestDefaultWidth() => RequestGlyphColumns(Views.Palette.PaletteColumnWidth.DefaultGlyphColumns);

    /// <summary>
    /// Asks the panel to open at <paramref name="columns"/> glyph columns — the count a workspace's
    /// saved arrangement recorded (<c>CwsDockLayout.LibraryGlyphColumns</c>). The same latch as
    /// <see cref="RequestDefaultWidth"/>, for the same reason: the saved proportion is a fraction of
    /// a window whose size was not saved. Zero or less asks nothing.
    /// </summary>
    public void RequestGlyphColumns(int columns)
    {
        if (columns > 0) _requestedGlyphColumns = columns;
    }

    /// <summary>Takes the pending request, if any, and clears it: the glyph count asked for, or 0 for
    /// none. Once honoured the panel is the user's again — the next drag or window resize is
    /// theirs.</summary>
    public int ConsumeGlyphColumnsRequest()
    {
        int pending = _requestedGlyphColumns;
        _requestedGlyphColumns = 0;
        return pending;
    }

    /// <summary>
    /// The glyph-column count the docked panel is holding now, as <c>PaletteColumnPin</c> last
    /// reported it; 0 when it has held none. Read when the arrangement is saved.
    /// </summary>
    public int HeldGlyphColumns { get; internal set; }

    /// <summary>
    /// The count a save records: a request not yet honoured wins — it is the arrangement being put
    /// up, and a Library tab never brought to the front this session never gets to honour it —
    /// otherwise the count being held. 0 when there is neither.
    /// </summary>
    public int GlyphColumnsToSave => _requestedGlyphColumns > 0 ? _requestedGlyphColumns : HeldGlyphColumns;

    /// <summary>Dock's own "this tab was chosen" hook.</summary>
    public override void OnSelected()
    {
        base.OnSelected();
        RequestActivationFocus();
    }

    // ── Placement service (injected by WorkspaceViewModel) ────────────────────

    private PlacementService? _svc;

    /// <summary>Inject the app-level placement service. Re-call after layout reset.</summary>
    public void SetPlacementService(PlacementService svc)
    {
        if (_svc is not null) _svc.PropertyChanged -= OnSvcPropertyChanged;
        _svc = svc;
        _svc.PropertyChanged += OnSvcPropertyChanged;
        UpdateArmedState();
    }

    private void OnSvcPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlacementService.Pending))
            UpdateArmedState();
    }

    private void UpdateArmedState()
    {
        var p = _svc?.Pending;
        foreach (var vm in _currentItems)
            vm.IsArmed = ArmedFor(p, vm.Item);
        UpdateArmedVendorRow(p);
    }

    /// <summary>
    /// Whether <paramref name="p"/> is this exact entry. A kit part is identified by its kit+part
    /// id, never by SymbolKind — every kit part shares one kind, so comparing kinds would light up
    /// every kit tile at once.
    /// </summary>
    private static bool ArmedFor(PendingPlacement? p, PaletteItem item)
    {
        if (p is null) return false;

        // A vendor part by library + part: every one of them is a SpiceModel, and neither it nor the
        // built-in SPICE tile may light up for another's placement.
        if (item.Vendor is { } part) return part.IsSamePart(p.Vendor);
        if (p.Vendor is not null) return false;

        if (item.Pdk is { } want)
            return p.Pdk is { } have &&
                   string.Equals(have.KitName, want.KitName, StringComparison.Ordinal) &&
                   string.Equals(have.PartId,  want.PartId,  StringComparison.Ordinal);

        return p.Pdk is null && p.Kind == item.Kind && p.PortCount == item.PortCount;
    }

    // ── Arm command ───────────────────────────────────────────────────────────

    private void ArmItem(PaletteItem item) => _svc?.Toggle(item);

    // ── MRU — in-memory empty list for step 3; persistence wired in step 4 ───

    private IReadOnlyList<RecentPlacement> _mruList = [];

    /// <summary>Replace the MRU list (called by WorkspaceViewModel on each placement commit).</summary>
    public void SetMru(IReadOnlyList<RecentPlacement> mru)
    {
        _mruList = mru;
        RebuildDisplayedItems();
    }

    /// <summary>
    /// Recently Used, in placement order: built-ins as their usual tiles, a vendor part as a compact
    /// tile of its own glyph labelled with its part number (R-vl2-2d).
    /// </summary>
    private IReadOnlyList<PaletteItem> RecentlyUsedItems()
    {
        var builtIns = LibraryCatalog.RecentlyUsed([.. _mruList.Where(e => e.Vendor is null).Select(e => e.Kind)])
                                     .ToDictionary(i => i.Kind);
        var list = new List<PaletteItem>(_mruList.Count);
        foreach (var e in _mruList)
        {
            if (e.Vendor is { } v)
                list.Add(new PaletteItem(SymbolKind.SpiceModel, 0, v.Part, ComponentCategory.DataFiles,
                                         [v.Library], IsCommon: false, Vendor: v));
            else if (builtIns.TryGetValue(e.Kind, out var item))
                list.Add(item);
        }
        return list;
    }

    // ── Category list (virtual + real, stable order) ─────────────────────────

    /// <summary>
    /// Ordered category entries for the header ComboBox: the virtual entries, then the built-in
    /// categories, then one entry per imported kit. Rebuilt when the imported-kit set changes.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<PaletteCategoryEntry> _categories = BuildCategories([], []);

    private static IReadOnlyList<PaletteCategoryEntry> BuildCategories(
        IReadOnlyList<PaletteItem> pdkItems, IReadOnlyList<string> vendorLibraries)
    {
        var list = new List<PaletteCategoryEntry>
        {
            PaletteCategoryEntry.ForAll(),
            PaletteCategoryEntry.ForAllAlphabetical(),
            PaletteCategoryEntry.ForCommon(),
            PaletteCategoryEntry.ForRecentlyUsed(),
        };
        foreach (var cat in new[]
        {
            ComponentCategory.Lumped,
            ComponentCategory.Devices,
            // Immediately after Devices: a system block is a signal-path part, so a user who has
            // found Devices is one row away from the blocks they want.
            ComponentCategory.System,
            ComponentCategory.Nonlinear,
            ComponentCategory.Sources,
            ComponentCategory.Terminals,
            ComponentCategory.TransmissionLine,
            ComponentCategory.Microstrip,
            ComponentCategory.Mmic,
            ComponentCategory.Matching,
            ComponentCategory.DataFiles,
        })
        {
            if (LibraryCatalog.ByCategory(cat).Count > 0)
                list.Add(PaletteCategoryEntry.ForReal(cat));
        }

        foreach (var kit in pdkItems
                     .Select(i => i.Pdk?.KitName)
                     .OfType<string>()
                     .Distinct(StringComparer.Ordinal)
                     .OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(PaletteCategoryEntry.ForKit(kit));

            // The kit's own groupings, immediately beneath it. Only where the kit states more than
            // one: a single sub-category would just repeat the kit entry above it in different
            // words, and every part of that kit is already reachable from the kit itself.
            var subs = pdkItems
                .Where(i => string.Equals(i.Pdk?.KitName, kit, StringComparison.Ordinal))
                .Select(i => i.Pdk!.Category)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (subs.Count > 1)
                foreach (var sub in subs)
                    list.Add(PaletteCategoryEntry.ForKitCategory(kit, sub));
        }

        // Each vendor library's own entry. Its folders and files are reached through the Type menu,
        // which builds them from the index (BuildTypeMenu).
        foreach (string lib in vendorLibraries)
            list.Add(PaletteCategoryEntry.ForVendor(lib, "", lib));

        return list.AsReadOnly();
    }

    /// <summary>
    /// The Type menu (R-vl2-1a): the virtual and built-in categories flat, then one sub-menu per kit,
    /// then one per vendor library following the library's own folder tree, then Add Vendor Library….
    /// Rebuilt with <see cref="Categories"/>.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<PaletteMenuNode> _typeMenu = [];

    /// <summary>File ▸ Add Vendor Library…, supplied by the workspace — the menu's last item.</summary>
    public ICommand? AddVendorLibraryCommand
    {
        get => _addVendorLibraryCommand;
        set { _addVendorLibraryCommand = value; TypeMenu = BuildTypeMenu(); }
    }
    private ICommand? _addVendorLibraryCommand;

    private IReadOnlyList<PaletteMenuNode> BuildTypeMenu()
    {
        var menu = new List<PaletteMenuNode>();
        var cats = Categories;

        foreach (var c in cats.Where(c => c.Kind is not (PaletteCategoryKind.Kit or PaletteCategoryKind.Vendor)))
            menu.Add(new PaletteMenuNode { Header = c.DisplayName, Entry = c });

        var kits = cats.Where(c => c.Kind == PaletteCategoryKind.Kit && c.KitCategory is null).ToList();
        if (kits.Count > 0) menu.Add(PaletteMenuNode.Separator);
        foreach (var kit in kits)
        {
            var subs = cats.Where(c => c.Kind == PaletteCategoryKind.Kit && c.KitCategory is not null &&
                                       string.Equals(c.KitName, kit.KitName, StringComparison.Ordinal)).ToList();
            menu.Add(subs.Count == 0
                ? new PaletteMenuNode { Header = kit.DisplayName, Entry = kit }
                : new PaletteMenuNode
                {
                    Header   = kit.DisplayName,
                    Children = [new PaletteMenuNode { Header = $"All in {kit.DisplayName}", Entry = kit },
                                .. subs.Select(c => new PaletteMenuNode { Header = c.KitCategory!, Entry = c })],
                });
        }

        if (_vendorLibs.Count > 0) menu.Add(PaletteMenuNode.Separator);
        foreach (var (name, root) in _vendorLibs)
            menu.Add(VendorLibraryMenu(name, root));

        menu.Add(PaletteMenuNode.Separator);
        menu.Add(new PaletteMenuNode
        {
            Header    = "Add Vendor Library…",
            Command   = _addVendorLibraryCommand,
            IsEnabled = _addVendorLibraryCommand is not null,
        });
        return menu;
    }

    /// <summary>
    /// Restores the selection after the category set changed, exactly as a kit selection always has:
    /// the same entry when it still exists, All when it does not (R-vl2-1c). A vendor folder or file
    /// is not in <see cref="Categories"/> — the menu holds those — so one is restored by matching the
    /// menu tree.
    /// </summary>
    private void RebuildCategoriesKeepingSelection()
    {
        var keep = SelectedCategory;

        Categories = BuildCategories(_pdkItems, [.. _vendorLibs.Select(l => l.Name)]);
        TypeMenu   = BuildTypeMenu();

        var restored = Categories.FirstOrDefault(c => c.SameSelection(keep))
                    ?? FindInMenu(TypeMenu, keep)
                    ?? VendorSelectionStillOffered(keep);

        // Assigning SelectedCategory rebuilds the tiles via its partial callback; when the selection
        // is unchanged that callback does not fire, so rebuild explicitly in that case.
        if (restored is not null && !ReferenceEquals(restored, SelectedCategory))
            SelectedCategory = restored;
        else if (restored is null)
            SelectedCategory = Categories[0];
        else
            RebuildDisplayedItems();
    }

    private static PaletteCategoryEntry? FindInMenu(IReadOnlyList<PaletteMenuNode> nodes, PaletteCategoryEntry? want)
    {
        if (want is null) return null;
        foreach (var n in nodes)
        {
            if (n.Entry is { } e && e.SameSelection(want)) return e;
            if (FindInMenu(n.Children, want) is { } hit) return hit;
        }
        return null;
    }

    // ── Imported kits ─────────────────────────────────────────────────────────

    private IReadOnlyList<PaletteItem> _pdkItems = [];

    /// <summary>
    /// Replace the set of parts contributed by imported kits. Each kit gains its own category, and
    /// its parts also appear under All and in search results alongside the built-ins.
    ///
    /// <para>The current category selection survives when it still exists after the rebuild — so
    /// re-importing a kit while browsing it does not throw the user back to All.</para>
    /// </summary>
    public void SetPdkParts(IReadOnlyList<PaletteItem> items)
    {
        _pdkItems = items ?? [];
        RebuildCategoriesKeepingSelection();
    }

    // ── Filter state ──────────────────────────────────────────────────────────

    [ObservableProperty]
    private PaletteCategoryEntry _selectedCategory = null!;   // set in ctor

    [ObservableProperty]
    private string _searchQuery = "";

    /// <summary>True when the search TextBox has text — drives the clear-button visibility.</summary>
    public bool HasSearchQuery => !string.IsNullOrEmpty(SearchQuery);

    // ── Displayed items (PaletteTileVm, with IsArmed maintained live) ─────────

    private List<PaletteTileVm> _currentItems = [];

    /// <summary>
    /// Filtered + searched tile ViewModels the tile grid binds to.
    /// Rebuilt when <see cref="SelectedCategory"/> or <see cref="SearchQuery"/> changes.
    /// Each tile's <see cref="PaletteTileVm.IsArmed"/> is updated live as the armed state changes.
    /// </summary>
    public IReadOnlyList<PaletteTileVm> DisplayedItems => _currentItems;

    /// <summary>True when <see cref="DisplayedItems"/> is empty.</summary>
    public bool HasNoItems => _currentItems.Count == 0;

    /// <summary>The tile grid shows — every selection but a vendor library's, which is a part list.</summary>
    public bool ShowTiles => !IsVendorSelection && !HasNoItems;

    /// <summary>"No matching components." — not under a vendor library, and not when the only matches
    /// are library parts, which their own rows above already announce.</summary>
    public bool ShowNoItems => !IsVendorSelection && HasNoItems && LibraryMatches.Count == 0;

    private void RebuildDisplayedItems()
    {
        RebuildVendorView();
        var raw = IsVendorSelection ? [] : ComputeRawItems();
        var p   = _svc?.Pending;
        _currentItems = raw
            .Select(item => new PaletteTileVm(item, ArmItem) { IsArmed = ArmedFor(p, item) })
            .ToList();
        OnPropertyChanged(nameof(DisplayedItems));
        OnPropertyChanged(nameof(HasNoItems));
        OnPropertyChanged(nameof(ShowNoItems));
        OnPropertyChanged(nameof(ShowTiles));
    }

    private IReadOnlyList<PaletteItem> ComputeRawItems()
    {
        if (SelectedCategory is null) return WithPdk(LibraryCatalog.AllItemsPinnedOrder());

        var q = SearchQuery?.Trim() ?? "";

        // A kit category shows that kit's parts only — never the built-ins. A sub-category narrows
        // further to the kit's own grouping; the kit's own entry carries none and shows all of them.
        if (SelectedCategory.Kind == PaletteCategoryKind.Kit)
        {
            var mine = _pdkItems
                .Where(i => string.Equals(i.Pdk?.KitName, SelectedCategory.KitName, StringComparison.Ordinal))
                .Where(i => SelectedCategory.KitCategory is not { } sub ||
                            string.Equals(i.Pdk!.Category, sub, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return string.IsNullOrWhiteSpace(q) ? mine : FilterBySearch(mine, q);
        }

        if (SelectedCategory.Kind == PaletteCategoryKind.Real)
            return LibraryCatalog.Search(q, SelectedCategory.Real);

        if (string.IsNullOrWhiteSpace(q))
        {
            return SelectedCategory.Kind switch
            {
                // Common and Recently Used stay built-in-only; both are curated over the built-in
                // library, and neither has a defined meaning for a kit part yet.
                PaletteCategoryKind.Common          => LibraryCatalog.Common,
                PaletteCategoryKind.RecentlyUsed    => RecentlyUsedItems(),
                PaletteCategoryKind.AllAlphabetical => WithPdkAlphabeticalByKit(LibraryCatalog.AllItemsAlphabetical()),
                _                                   => WithPdk(LibraryCatalog.AllItemsPinnedOrder()),
            };
        }

        return [.. LibraryCatalog.Search(q), .. FilterBySearch(_pdkItems, q)];
    }

    private IReadOnlyList<PaletteItem> WithPdk(IReadOnlyList<PaletteItem> builtIns) =>
        _pdkItems.Count == 0 ? builtIns : [.. builtIns, .. _pdkItems];

    /// <summary>
    /// "All - Alphabetical"'s PDK half: kit parts grouped by kit (kits themselves in alphabetical
    /// order, matching <see cref="BuildCategories"/>'s own kit ordering) and sorted alphabetically by
    /// <see cref="PaletteItem.DisplayName"/> WITHIN each kit — never interleaved across kits, per the
    /// owner's own spec (2026-08-16).
    /// </summary>
    private IReadOnlyList<PaletteItem> WithPdkAlphabeticalByKit(IReadOnlyList<PaletteItem> builtIns)
    {
        if (_pdkItems.Count == 0) return builtIns;

        var pdkOrdered = _pdkItems
            .GroupBy(i => i.Pdk?.KitName ?? "", StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase));

        return [.. builtIns, .. pdkOrdered];
    }

    /// <summary>Same case-insensitive substring rule <see cref="LibraryCatalog.Search"/> applies.</summary>
    private static IReadOnlyList<PaletteItem> FilterBySearch(IReadOnlyList<PaletteItem> items, string query)
    {
        var q = query.Trim().ToUpperInvariant();
        return items.Where(i =>
            i.DisplayName.ToUpperInvariant().Contains(q) ||
            i.SearchTerms.Any(t => t.ToUpperInvariant().Contains(q)) ||
            (i.Pdk?.KitName.ToUpperInvariant().Contains(q) ?? false)).ToList();
    }

    // ── Partial callbacks — recompute derived properties on state change ───────

    partial void OnSelectedCategoryChanged(PaletteCategoryEntry value)
    {
        RebuildDisplayedItems();
        OnPropertyChanged(nameof(IsVendorSelection));
        OnPropertyChanged(nameof(IsKitSelection));
        OnPropertyChanged(nameof(ShowVendorRows));
    }

    partial void OnSearchQueryChanged(string value)
    {
        RebuildDisplayedItems();
        OnPropertyChanged(nameof(HasSearchQuery));
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private void ClearSearch() => SearchQuery = "";

    // ── Construction ──────────────────────────────────────────────────────────

    public PaletteTool()
    {
        Id    = "Palette";
        Title = "Library";
        TypeMenu = BuildTypeMenu();
        SelectedCategory = Categories[0];   // triggers RebuildDisplayedItems via partial callback
        _activationFocus.Follow(this);
    }
}
