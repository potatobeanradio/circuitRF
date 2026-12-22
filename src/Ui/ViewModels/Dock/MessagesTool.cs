using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using CircuitRF.Ui.Messages;

namespace CircuitRF.Ui.ViewModels.Dock;

/// <summary>
/// Dock Tool for the Messages region (bottom). Implements IMessageSink so all app-layer
/// code can post messages here without referencing Avalonia directly.
/// Color + icon coded (never color alone — accessibility). Clickable file links reveal
/// the file in the OS file manager.
/// </summary>
public partial class MessagesTool : Tool, IMessageSink
{
    public ObservableCollection<MessageEntry> Messages { get; } = new();

    public MessagesTool()
    {
        Id    = "Messages";
        Title = "Messages";
    }

    // ---- IMessageSink ----------------------------------------------------------

    public void Post(MessageLevel level, string text, string? filePath = null)
    {
        var entry = new MessageEntry(level, text, filePath, System.DateTime.Now);
        Log(entry);

        // Always post on the UI thread — callers may be on background threads in 6e.
        OnUi(() => Insert(entry));
    }

    /// <summary>brief-dfr31-5 R-dfr31-5-4 — every line also goes to the day's log file, as it is posted; a live row
    /// once when it starts and once when it settles, never per update.</summary>
    private static void Log(MessageEntry entry)
    {
        string text = entry.ProgressText is { Length: > 0 } p ? $"{entry.Text} {p}" : entry.Text;
        MessagesLog.Current?.Append(entry.Level, text, entry.FilePath, entry.Timestamp);
    }

    /// <summary>
    /// <b>A new message lands ABOVE any row whose operation is still running</b> — owner request,
    /// 2026-09-13: "keep the simulation progress bar at the bottom of the messages list". The rule
    /// itself is <see cref="MessageOrdering"/>'s, so it can be gated without a dispatcher.
    /// </summary>
    private void Insert(MessageEntry entry) => MessageOrdering.Insert(Messages, entry);

    /// <summary>
    /// A message with an ACTION link on the end of it — see <see cref="IMessageSink.PostAction"/>.
    /// Marshalled to the UI thread exactly like <see cref="Post"/>; the action itself is invoked by
    /// the view, on the UI thread, when the link is tapped.
    /// </summary>
    public void PostAction(MessageLevel level, string text, string actionLabel,
                           System.Func<System.Threading.Tasks.Task> action, string? filePath = null)
    {
        var entry = new MessageEntry(level, text, filePath, System.DateTime.Now, actionLabel, action);
        Log(entry);
        OnUi(() => Insert(entry));
    }

    /// <summary>A message that expands to its items — see <see cref="IMessageSink.PostItems"/>.</summary>
    public void PostItems(MessageLevel level, string text, System.Collections.Generic.IReadOnlyList<MessageItem> items,
                          string? filePath = null)
    {
        var entry = new MessageEntry(level, text, filePath, System.DateTime.Now) { Items = items };
        Log(entry);
        OnUi(() => Insert(entry));
    }

    /// <summary>
    /// The live-message implementation: one real <see cref="MessageEntry"/> in the list, rewritten in
    /// place. Every mutation is marshalled to the UI thread exactly like <see cref="Post"/>, because
    /// the engine reports progress from the background thread it is running on.
    /// </summary>
    public IProgressMessage BeginProgress(string text)
    {
        var entry = new MessageEntry(MessageLevel.Info, text, null, System.DateTime.Now)
        {
            // Starts indeterminate: at the moment the run is announced nothing has reported a
            // denominator yet, and a bar sitting at 0% reads as stalled rather than starting.
            ProgressIndeterminate = true,
            ProgressPercent       = 0,
            // The row goes to the BOTTOM and stays there until the operation settles — see Insert.
            IsLiveProgress        = true,
        };

        Log(entry);
        OnUi(() => Messages.Add(entry));
        return new LiveProgressMessage(entry, OnUi, Log) { Owner = Messages };
    }

    private static void OnUi(System.Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public void Clear()
    {
        if (Dispatcher.UIThread.CheckAccess())
            Messages.Clear();
        else
            Dispatcher.UIThread.Post(Messages.Clear);
    }

    // ---- "Reveal in file manager" ---------------------------------------------
    // The per-platform argument forms live in FileReveal, stated once — see RESOLVED.md §4 for
    // what a second, subtly-different copy of them cost.

    // Generates ClearMessagesCommand — bound in MessagesView.axaml as ClearMessagesCommand
    [RelayCommand]
    private void ClearMessages() => ((IMessageSink)this).Clear();

    [RelayCommand]
    private static void RevealFile(string? filePath) => FileReveal.Reveal(filePath);

    /// <summary>R-dfr31-5-4 — the row menu's Open Log Folder: the folder the day's log files are in.</summary>
    [RelayCommand]
    private static void OpenLogFolder()
    {
        if (MessagesLog.Current is not { } log) return;
        try { System.IO.Directory.CreateDirectory(log.Dir); } catch (System.Exception) { return; }
        FileReveal.Reveal(log.Dir);
    }
}
