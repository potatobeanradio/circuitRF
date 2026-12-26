using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Dock.Model.Core;
using CircuitRF.Ui.Commands;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Converters;

/// <summary>
/// Whether one of circuitRF's own entries applies to the document tab that was right-clicked —
/// bound from <c>Styles/DocumentTabContextMenu.axaml</c> to HIDE an item rather than disable it,
/// the convention the Reveal entry already set: an item that does not apply to this kind of document
/// is not an item that is temporarily unavailable.
///
/// <para><b>Visibility carries every decision the menu makes, deliberately.</b> The menu is one
/// shared <c>ContextMenu</c> whose DataContext changes as tabs are right-clicked; a converter on
/// <c>IsVisible</c> is re-evaluated on that change, which is what the Reveal item has always relied
/// on. Whether a parameterized command's <c>CanExecute</c> is re-queried at the same moment depends
/// on attachment order — and a stale grey-out on a dirty document is a save the user cannot reach,
/// with nothing on screen to explain it. So nothing here gates on dirtiness: "nothing to save" is
/// REPORTED by the route (WorkspaceViewModel.TabSave.cs), where it can say so.</para>
/// </summary>
public sealed class DocumentTabMenuVisibility : IValueConverter
{
    /// <summary>The Save item: shown on every document kind that has a Save route at all.</summary>
    public static readonly DocumentTabMenuVisibility Save = new(Kind.Save);

    /// <summary>The Save As… item: shown where the document can be written to a different file and
    /// followed there.</summary>
    public static readonly DocumentTabMenuVisibility SaveAs = new(Kind.SaveAs);

    /// <summary>The separator that closes circuitRF's block — shown when ANY of the three entries
    /// above it is, so no rule is ever left stranded at the top of Dock's own menu.</summary>
    public static readonly DocumentTabMenuVisibility Any = new(Kind.Any);

    /// <summary>The separator under Copy Path / Copy Full Path — shown when those are AND a save item
    /// follows them; otherwise the <see cref="Any"/> separator is the next rule and two would stack.</summary>
    public static readonly DocumentTabMenuVisibility AfterPaths = new(Kind.AfterPaths);

    /// <summary>The Reveal in Workspace Tree item: shown on a file of the open workspace's tree.</summary>
    public static readonly DocumentTabMenuVisibility RevealInTree = new(Kind.RevealInTree);

    /// <summary>The separator under Reveal in Workspace Tree and the Open &lt;view&gt; items — shown when any of them is
    /// AND a save item follows; otherwise the
    /// <see cref="Any"/> separator is the next rule and two would stack.</summary>
    public static readonly DocumentTabMenuVisibility AfterRevealInTree = new(Kind.AfterRevealInTree);

    /// <summary>Open Schematic / Open Symbol / Open Layout / Open 3D View: shown when the document belongs to a cell
    /// that has a primary view of that kind, and that kind is not the document's own.</summary>
    public static readonly DocumentTabMenuVisibility OpenSchematic = new(Kind.OpenSchematic);
    public static readonly DocumentTabMenuVisibility OpenSymbol    = new(Kind.OpenSymbol);
    public static readonly DocumentTabMenuVisibility OpenLayout    = new(Kind.OpenLayout);
    public static readonly DocumentTabMenuVisibility OpenThreeD    = new(Kind.OpenThreeD);

    /// <summary>Create Schematic / Create Symbol / Create Layout / Create 3D View: shown in the Open item's place when the
    /// document belongs to a cell that has no file of that view, and that kind is not the document's own.</summary>
    public static readonly DocumentTabMenuVisibility CreateSchematic = new(Kind.CreateSchematic);
    public static readonly DocumentTabMenuVisibility CreateSymbol    = new(Kind.CreateSymbol);
    public static readonly DocumentTabMenuVisibility CreateLayout    = new(Kind.CreateLayout);
    public static readonly DocumentTabMenuVisibility CreateThreeD    = new(Kind.CreateThreeD);

    /// <summary>Create EM Setup / View EM Setup on a saved layout inside a workspace: Create when the layout has no setup,
    /// View when it has one.</summary>
    public static readonly DocumentTabMenuVisibility CreateEmSetup = new(Kind.CreateEmSetup);
    public static readonly DocumentTabMenuVisibility ViewEmSetup   = new(Kind.ViewEmSetup);

    /// <summary>New Empty 3D View / New 3D View from Layout: on a layout tab whose layout belongs to a cell.</summary>
    public static readonly DocumentTabMenuVisibility LayoutNewThreeD = new(Kind.LayoutNewThreeD);

    /// <summary>Save As Cell / View in New Workspace… and the separator under them: a saved cell view inside a workspace.</summary>
    public static readonly DocumentTabMenuVisibility NewWorkspace = new(Kind.NewWorkspace);

    /// <summary>Duplicate… and Rename…: a technology or material library of this workspace.</summary>
    public static readonly DocumentTabMenuVisibility RenameFile = new(Kind.RenameFile);

    private enum Kind { RenameFile, Save, SaveAs, Any, AfterPaths, RevealInTree, AfterRevealInTree,
                        OpenSchematic, OpenSymbol, OpenLayout, OpenThreeD,
                        CreateSchematic, CreateSymbol, CreateLayout, CreateThreeD, CreateEmSetup, ViewEmSetup, LayoutNewThreeD, NewWorkspace }

    private static bool Opens(IDockable? dockable, ViewType view)
        => WorkspaceViewModel.RelatedViewPath(dockable, view) is not null;

    private static bool Creates(IDockable? dockable, ViewType view)
        => WorkspaceViewModel.CreatableViewCell(dockable, view) is not null;

    /// <summary>True when any Open &lt;view&gt;, Create &lt;view&gt;, New 3D View or EM Setup item shows. A layout in a workspace always
    /// shows one of the two EM Setup items, so whether it has a setup is not asked here.</summary>
    private static bool AnyOpen(IDockable? dockable)
    {
        if (IsWorkspaceLayout(dockable) || WorkspaceViewModel.LayoutTabCell(dockable) is not null) return true;
        foreach (var v in new[] { ViewType.Schematic, ViewType.Symbol, ViewType.Layout, ViewType.ThreeD })
            if (Opens(dockable, v) || Creates(dockable, v)) return true;
        return false;
    }

    private static bool IsWorkspaceLayout(IDockable? dockable)
        => WorkspaceViewModel.LayoutEmSetupWorkspace(dockable) is not null;

    private readonly Kind _kind;

    private DocumentTabMenuVisibility(Kind kind) => _kind = kind;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var dockable = value as IDockable;
        bool anySave = WorkspaceViewModel.HasSaveRoute(dockable) || WorkspaceViewModel.HasSaveAsRoute(dockable);
        return _kind switch
        {
            Kind.OpenSchematic => Opens(dockable, ViewType.Schematic),
            Kind.OpenSymbol    => Opens(dockable, ViewType.Symbol),
            Kind.OpenLayout    => Opens(dockable, ViewType.Layout),
            Kind.OpenThreeD    => Opens(dockable, ViewType.ThreeD),
            Kind.CreateSchematic => Creates(dockable, ViewType.Schematic),
            Kind.CreateSymbol    => Creates(dockable, ViewType.Symbol),
            Kind.CreateLayout    => Creates(dockable, ViewType.Layout),
            Kind.CreateThreeD    => Creates(dockable, ViewType.ThreeD),
            Kind.CreateEmSetup   => WorkspaceViewModel.LayoutEmSetupExists(dockable) == false,
            Kind.ViewEmSetup     => WorkspaceViewModel.LayoutEmSetupExists(dockable) == true,
            Kind.LayoutNewThreeD => WorkspaceViewModel.LayoutTabCell(dockable) is not null,
            Kind.RenameFile => WorkspaceViewModel.RenamableTabFile(dockable) is not null,
            Kind.Save   => WorkspaceViewModel.HasSaveRoute(dockable),
            Kind.SaveAs => WorkspaceViewModel.HasSaveAsRoute(dockable),
            Kind.NewWorkspace => NewWorkspaceFromCell.Applies(WorkspaceViewModel.CellViewPathOf(dockable)),
            Kind.RevealInTree => WorkspaceViewModel.HasTreeRevealRoute(dockable),
            Kind.AfterRevealInTree => anySave && (WorkspaceViewModel.HasTreeRevealRoute(dockable) || AnyOpen(dockable)),
            Kind.AfterPaths => FileBackedDocumentConverter.Instance.Convert(
                                   value, targetType, parameter, culture) is true
                               && (anySave || WorkspaceViewModel.HasTreeRevealRoute(dockable) || AnyOpen(dockable)),
            _           => anySave
                           || WorkspaceViewModel.HasTreeRevealRoute(dockable)
                           // the Reveal item's own rule, asked of the converter that states it
                           // rather than restated here — one file-backed test, not two.
                           || FileBackedDocumentConverter.Instance.Convert(
                                  value, targetType, parameter, culture) is true,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
