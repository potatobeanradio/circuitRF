using System;

namespace CircuitRF.Ui.Messages;

/// <summary>
/// Rewrites one <see cref="MessageEntry"/> in place while a long operation runs.
///
/// <para><b>The thread marshaller is injected rather than reached for.</b> Progress arrives from
/// whatever background thread the engine is running on, so every mutation has to land on the UI
/// thread — but taking <c>Dispatcher.UIThread</c> directly would make this class untestable without
/// one, and a headless test run does not reliably own the dispatcher thread (it is created by
/// whichever test touches it first, which under a parallel run is some other class). Handing in the
/// marshaller lets <see cref="MessagesTool"/> supply the dispatcher and a test supply "just run it".</para>
/// </summary>
internal sealed class LiveProgressMessage(MessageEntry entry, Action<Action> marshal, Action<MessageEntry>? settled = null)
    : IProgressMessage
{
    /// <summary>The row being rewritten — the handle's own view of it, independent of whether the
    /// owning collection has been mutated yet.</summary>
    internal MessageEntry Entry { get; } = entry;

    public void Update(string text, string? counter = null, double? percentComplete = null, bool indeterminate = false)
        => marshal(() =>
        {
            Entry.Touch(DateTime.Now);
            Entry.Text = text;
            Entry.ProgressText = counter;
            Entry.ProgressIndeterminate = indeterminate;
            if (percentComplete is { } pct)
                Entry.ProgressPercent = Math.Clamp(pct, 0, 100);
        });

    public void Hold(bool held) => marshal(() => Entry.ProgressHeld = held);

    /// <summary>The list the row is in (MessagesTool.Messages); null for a row that is in none.</summary>
    internal System.Collections.Generic.IList<MessageEntry>? Owner { get; init; }

    public IDisposable Withdraw()
    {
        int at = Owner?.IndexOf(Entry) ?? -1;
        if (at < 0) return NoScope.Instance;
        Owner!.RemoveAt(at);
        return new Restore(() => { if (!Owner.Contains(Entry)) Owner.Insert(Math.Min(at, Owner.Count), Entry); });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        private Action? _undo = undo;
        public void Dispose() { _undo?.Invoke(); _undo = null; }
    }

    public void Finish(MessageLevel level, string outcome, bool keepBar = true)
        => marshal(() =>
        {
            Entry.Touch(DateTime.Now);
            Entry.Level = level;
            Entry.IsLiveProgress = false;

            // Onto the END of the row: after the counter when there is one, so the outcome reads as
            // the tail of the sentence rather than landing mid-row before the bar.
            if (Entry.HasProgressText) Entry.ProgressText = $"{Entry.ProgressText} - {outcome}";
            else                       Entry.Text         = $"{Entry.Text} - {outcome}";

            if (keepBar)
            {
                // The bar stays, pinned full if it was indeterminate: a finished row still showing an
                // animating bar reads as a run that never stopped.
                if (Entry.ProgressIndeterminate) Entry.ProgressPercent = 100;
                Entry.ProgressIndeterminate = false;
            }
            else
            {
                // Owner request, 2026-08-14: "the simulation progress bar glyph should be removed
                // from the Messages window... after the simulation is complete. The text that says
                // simulation is complete should remain." ProgressPercent null hides only the
                // ProgressBar (its IsVisible is bound to HasProgress) — ProgressText/Text, already
                // appended above, keep rendering as plain text on the same row.
                Entry.ProgressIndeterminate = false;
                Entry.ProgressPercent       = null;
            }
            settled?.Invoke(Entry);
        });

    /// <summary>
    /// Hands the row the operation it is drawing, so the bar's right-click Cancel has something to
    /// stop. Marshalled like every other mutation — a caller may bind from whatever thread it
    /// started the run on.
    /// </summary>
    public void BindCancellation(RunCancellation? cancellation)
        => marshal(() => Entry.Cancellation = cancellation);

    public void SetProgressTip(string? tip)
        => marshal(() => Entry.ProgressTip = tip);

    public void SetButtons(System.Collections.Generic.IReadOnlyList<MessageButton> buttons)
        => marshal(() => Entry.SetButtons(buttons));

    public void Complete(MessageLevel level, string text)
        => marshal(() =>
        {
            Entry.Touch(DateTime.Now);
            Entry.Level = level;
            Entry.IsLiveProgress = false;
            Entry.Text  = text;
            Entry.ProgressText          = null;
            Entry.ProgressIndeterminate = false;
            Entry.ProgressPercent       = null;
            settled?.Invoke(Entry);
        });

    /// <summary>
    /// The same settle, with the button landing exactly where the bar was: both live in
    /// <c>InlineUIContainer</c>s on the one row, in that order, so dropping the bar and the counter
    /// and giving the row an action swaps one control for the other in place.
    /// </summary>
    public void CompleteWithAction(MessageLevel level, string text, string actionLabel, System.Func<System.Threading.Tasks.Task> action)
        => marshal(() =>
        {
            Entry.Touch(DateTime.Now);
            Entry.Level = level;
            Entry.IsLiveProgress = false;
            Entry.Text  = text;
            Entry.ProgressText          = null;
            Entry.ProgressIndeterminate = false;
            Entry.ProgressPercent       = null;
            Entry.SetAction(actionLabel, action);
            settled?.Invoke(Entry);
        });
}
