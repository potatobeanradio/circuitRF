using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace CircuitRF.Ui.Converters;

/// <summary>
/// Re-asks every item of the document tab menu whether it shows, each time the menu opens. The menu is one shared
/// <c>ContextMenu</c>, and its <see cref="DocumentTabMenuVisibility"/> bindings re-evaluate only when its DataContext
/// changes — right-clicking a DIFFERENT tab. Right-clicking the same tab again after the cell changed (a second 3D view
/// made from this very menu) showed the answers of the first right-click: an Open 3D View for a cell that no longer had a
/// primary, which then did nothing.
/// </summary>
public static class DocumentTabMenuRefresh
{
    public static readonly AttachedProperty<bool> OnOpenProperty =
        AvaloniaProperty.RegisterAttached<ContextMenu, bool>("OnOpen", typeof(DocumentTabMenuRefresh));

    static DocumentTabMenuRefresh() =>
        OnOpenProperty.Changed.AddClassHandler<ContextMenu>((menu, e) =>
        {
            if (e.NewValue is true) menu.Opened += Refresh;
            else menu.Opened -= Refresh;
        });

    public static bool GetOnOpen(ContextMenu menu) => menu.GetValue(OnOpenProperty);
    public static void SetOnOpen(ContextMenu menu, bool value) => menu.SetValue(OnOpenProperty, value);

    // Opened, not Opening: Opening is raised on a pointer's context request and not by ContextMenu.Open, so a menu opened
    // any other way kept its stale items. Opened is raised however the menu opens, before its first frame is drawn.
    private static void Refresh(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        foreach (var item in menu.Items)
            if (item is Control c) BindingOperations.GetBindingExpressionBase(c, Visual.IsVisibleProperty)?.UpdateTarget();
    }
}
