using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ViewModels.Dock;

namespace CircuitRF.Ui.Views.Messages;

public partial class MessagesView : UserControl
{
    private MessagesTool? _subscribed;

    public MessagesView()
    {
        InitializeComponent();
        // Auto-scroll to newest message when the Messages collection changes. UNSUBSCRIBED first:
        // DataContextChanged fires again every time this view is re-docked, and the old handler kept
        // the previous tool — and this view — alive and scrolling for the rest of the session.
        DataContextChanged += (_, _) =>
        {
            if (_subscribed is not null) _subscribed.Messages.CollectionChanged -= OnMessagesChanged;
            _subscribed = DataContext as MessagesTool;
            if (_subscribed is not null) _subscribed.Messages.CollectionChanged += OnMessagesChanged;
        };
    }

    private void OnMessagesChanged(object? sender,
                                   System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            ScrollToBottom();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        MessageDisplay.ModeChanged += OnTimestampModeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        MessageDisplay.ModeChanged -= OnTimestampModeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTimestampModeChanged(object? sender, EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is MessagesTool tool)
            {
                MessagesListBox.ItemsSource = null;          // force TimeText bindings to re-evaluate
                MessagesListBox.ItemsSource = tool.Messages;
            }
        });

    /// <summary>
    /// Bug report, 2026-08-14: "sometimes the Messages window does not scroll all the way to
    /// bottom after a new message is posted." <c>ObservableCollection&lt;T&gt;.CollectionChanged</c>
    /// fires the instant the item is added to the model — BEFORE Avalonia has run a layout pass for
    /// it, so the ListBox's <c>ScrollViewer.Extent</c> still reflects the size WITHOUT the new row.
    /// Calling <c>ScrollToEnd()</c> synchronously here scrolls to what was the bottom a moment ago,
    /// not the new one — visible whenever the new row adds height (wrapped text, a fresh live-progress
    /// row) rather than landing exactly where the old bottom already was. Deferred to
    /// <c>DispatcherPriority.Loaded</c>, the same fix already used for this exact class of race
    /// in <see cref="CircuitRF.Ui.Views.DataDisplay.PlotInspectorView.ScrollToEnd"/> — that priority
    /// runs after the pending layout pass, so <c>Extent</c> is current by the time this reads it.
    /// </summary>
    private void ScrollToBottom()
        => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var listBox = this.FindControl<ListBox>("MessagesListBox");
            if (listBox is null) return;

            // ── SCROLL THE LAST ITEM INTO VIEW, THEN scroll to the end ──────────────────────────
            //
            // `ScrollToEnd` alone is `Extent`-based, and with the panel virtualizing, `Extent` past
            // the realised window is an ESTIMATE from the rows it has measured — so a log whose rows
            // differ in height (a wrapped 300-character engine note beside a one-line message, which
            // is exactly what an EM run posts) lands short of the bottom. `ScrollIntoView` asks the
            // panel to realise that item and bring it in, which is a request about an item rather
            // than about a distance. Both, in this order, because the first settles which rows exist
            // and the second removes whatever the estimate was still off by.
            if (listBox.ItemCount > 0) listBox.ScrollIntoView(listBox.ItemCount - 1);
            listBox.FindDescendantOfType<ScrollViewer>()?.ScrollToEnd();
        }, Avalonia.Threading.DispatcherPriority.Loaded);

    /// <summary>
    /// Runs a row's action button. <c>async void</c> because it is an event handler, and wrapped
    /// because the one action this exists for — Relaunch — ends in either a process exit or a
    /// cancelled save prompt, and neither may leave an exception loose on the UI thread.
    ///
    /// <para><b>The button is not disabled afterwards and does not need to be.</b> The action is
    /// idempotent at its own end: a relaunch already in flight ignores a second request
    /// (<c>App.Quit</c>'s own <c>_isShuttingDown</c> guard), and one that was cancelled at a save
    /// prompt SHOULD be pressable again — that is the user changing their mind, not a double
    /// click.</para>
    /// </summary>
    private async void OnRunButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MessageButton button }) return;
        e.Handled = true;
        try { await button.Invoke(); }
        catch (Exception) { /* as below */ }
    }

    private async void OnActionButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: MessageEntry { ActionInvoke: { } action } }) return;

        e.Handled = true;
        try { await action(); }
        catch (Exception) { /* the action reports its own failures where the user can see them */ }
    }

    /// <summary>brief-artsch-8 R-as8-5: a double-click on an item under an expanded message does what its poster said
    /// — Create Schematic from Artwork's anchors select and zoom the artwork there.</summary>
    private void OnMessageItemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: MessageItem { Activate: { } activate } }) return;
        e.Handled = true;
        activate();
    }

    private void OnRevealPathTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: MessageEntry { FilePath: { } path } }
            && DataContext is MessagesTool tool)
        {
            tool.RevealFileCommand.Execute(path);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Copies the current selection, falling back to the whole message when there is none.
    ///
    /// <para>Deliberately does NOT read <c>SelectableTextBlock.SelectedText</c>: that is the property
    /// carrying the defect this handler exists to fix — it returns "" (and disables the stock Copy)
    /// whenever the selection end runs past <c>Inlines.Text.Length</c>, which an
    /// <c>InlineUIContainer</c> on every row makes easy to do. <see cref="MessageTextSelection.Clamp"/>
    /// re-derives the substring with the clamp Avalonia omits.</para>
    /// </summary>
    private void OnCopyMessageClick(object? sender, RoutedEventArgs e)
    {
        // The MenuItem's DataContext is the row's MessageEntry (the ContextMenu is declared inside
        // the ItemTemplate), which is also the fallback when nothing is selected.
        var entry = (sender as Control)?.DataContext as MessageEntry;

        var text = string.Empty;
        if (FindOwningTextBlock(sender) is { } stb)
        {
            var source = stb.Inlines?.Text ?? stb.Text;
            text = MessageTextSelection.Clamp(source, stb.SelectionStart, stb.SelectionEnd);
        }

        if (string.IsNullOrEmpty(text) && entry is not null)
            text = MessageTextSelection.FormatEntry(entry);

        CopyToClipboard(text);
    }

    /// <summary>
    /// Right-click ▸ Cancel on a live row's progress bar — the stop that every long operation has,
    /// including the ones with no window of their own to put a button on.
    ///
    /// <para>The MenuItem's DataContext is the row's <see cref="MessageEntry"/>, exactly as
    /// <see cref="OnCopyMessageClick"/> relies on. Two rows of one run hold the SAME
    /// <see cref="RunCancellation"/>, so cancelling from either stops the whole computation — and
    /// <see cref="RunCancellation.Cancel"/> is idempotent, so cancelling from both does not ask
    /// twice.</para>
    /// </summary>
    private void OnCancelRunClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is MessageEntry { Cancellation: { } cancellation })
            cancellation.Cancel();
    }

    /// <summary>
    /// Right-click ▸ Stop — finish the run now and KEEP what it has solved, as against Cancel
    /// directly below it, which abandons it. Same handle, same two-rows-one-run rule, same
    /// idempotence; see <see cref="RunCancellation.Stop"/> for why the two are separate requests
    /// rather than one with a flag.
    /// </summary>
    private void OnStopRunClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is MessageEntry { Cancellation: { } cancellation })
            cancellation.Stop();
    }

    private void OnCopyAllMessagesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MessagesTool tool)
            CopyToClipboard(MessageTextSelection.FormatAll(tool.Messages));
    }

    /// <summary>R-dfr31-5-4 — the folder the day's Messages log files are written to.</summary>
    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MessagesTool tool) tool.OpenLogFolderCommand.Execute(null);
    }

    /// <summary>
    /// Walks from the clicked MenuItem back to the SelectableTextBlock the ContextMenu belongs to.
    /// A ContextMenu is hosted in its own popup visual tree, so an ordinary ancestor walk from the
    /// MenuItem does not reach the row — <see cref="Control.Parent"/> on the menu itself does.
    /// </summary>
    private static SelectableTextBlock? FindOwningTextBlock(object? sender)
    {
        var current = sender as ILogical;
        while (current is not null)
        {
            if (current is ContextMenu menu)
                return menu.Parent as SelectableTextBlock;
            current = current.LogicalParent;
        }
        return null;
    }

    private void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        _ = clipboard.SetTextAsync(text);
    }
}
