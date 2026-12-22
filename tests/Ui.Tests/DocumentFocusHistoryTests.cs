using System.Linq;
using CircuitRF.Ui.Docking;
using CircuitRF.Ui.ViewModels.Dock;
using Dock.Model.Controls;
using Dock.Model.Core;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// Closing the document being worked in focuses the one that had focus before it (CircuitRfDockFactory.History.cs):
/// Edit Technology… from a layout, then closing the .ctech, returns to the layout rather than to the tab beside the
/// .ctech.
/// </summary>
public sealed class DocumentFocusHistoryTests
{
    private static (CircuitRfDockFactory F, IRootDock Root) Factory()
    {
        var f = new CircuitRfDockFactory();
        var root = f.CreateLayout();
        f.InitLayout(root);
        f.RemoveWelcomeStub();
        return (f, root);
    }

    private static StubDocument Doc(string name) => new(name, StubDocument.StubKind.Welcome);

    private static void Focus(CircuitRfDockFactory f, IDockable d)
    {
        f.SetActiveDockable(d);
        f.SetFocusedDockable((IDock)d.Owner!, d);
    }

    [Fact]
    public void ClosingTheFocusedDocument_FocusesThePreviousOne_NotItsNeighbour()
    {
        var (f, root) = Factory();
        var layout = Doc("board.clay"); var sch = Doc("amp.csch"); var dd = Doc("amp.cdd");
        f.OpenDocument(layout); f.OpenDocument(sch); f.OpenDocument(dd);
        Focus(f, layout);

        var tech = Doc("pcb.ctech");
        f.OpenDocument(tech);                     // Edit Technology… opens it last, beside amp.cdd
        f.CloseDockable(tech);

        Assert.Same(layout, f.DocumentDock!.ActiveDockable);
        Assert.Same(layout, root.FocusedDockable);
        Assert.DoesNotContain(tech, f.DocumentHistory);

        // Closing that one too goes back another step: amp.cdd was focused before the layout.
        f.CloseDockable(layout);
        Assert.Same(dd, f.DocumentDock!.ActiveDockable);
    }

    [Fact]
    public void ClosingABackgroundTab_LeavesFocusWhereItIs()
    {
        var (f, root) = Factory();
        var a = Doc("a"); var b = Doc("b"); var c = Doc("c");
        f.OpenDocument(a); f.OpenDocument(b); f.OpenDocument(c);
        Focus(f, a);

        f.CloseDockable(b);                       // never the one being worked in
        Assert.Same(a, f.DocumentDock!.ActiveDockable);
        Assert.Same(a, root.FocusedDockable);
        Assert.Equal([a, c], f.DocumentHistory.ToArray());
    }

    [Fact]
    public void ThePreviousDocument_IsFocusedInItsOwnPane()
    {
        var (f, root) = Factory();
        var layout = Doc("board.clay"); var tech = Doc("pcb.ctech"); var other = Doc("other");
        f.OpenDocument(layout); f.OpenDocument(other); f.OpenDocument(tech);
        Assert.True(f.SplitDocumentRightOf(tech, layout, 0.3));
        Focus(f, layout);
        Focus(f, tech);

        f.CloseDockable(tech);
        Assert.Same(layout, root.FocusedDockable);
        Assert.Same(layout, ((IDock)layout.Owner!).ActiveDockable);
    }
}
