using System.Reflection;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests.Layout;

/// <summary>A layout closed with Don't Save is not kept for the next open: reopening it read the declined edits back, dirty.</summary>
public sealed class DontSaveDropsTheLayoutSessionTests
{
    [Fact]
    public void ALayoutClosedWithDontSave_ReopensFromItsFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "crf-dontsave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string clay = Path.Combine(dir, "a.clay");
            LayoutPersistence.SaveToFile(clay, new LayoutView());
            var shell = new WorkspaceViewModel();
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            void Call(string name, object arg) => typeof(WorkspaceViewModel).GetMethod(name, Any, [typeof(Dock.Model.Core.IDockable)])!.Invoke(shell, [arg]);

            var vm = shell.GetOrCreateLayoutSession(clay);
            vm.IsDirty = true;
            var doc = new LayoutDocument("a", vm, clay);
            Call("DiscardDockableForClose", doc);
            Call("OnDockableClosed", doc);

            var reopened = shell.GetOrCreateLayoutSession(clay);
            Assert.NotSame(vm, reopened);
            Assert.False(reopened.IsDirty);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
