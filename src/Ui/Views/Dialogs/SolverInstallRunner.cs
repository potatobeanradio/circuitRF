using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Em3d.Install;
using CircuitRF.Engine;
using CircuitRF.Ui.Messages;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// The GUI's <i>Install …</i> (brief-em3d-24 §0): offered from a 3D run's refusal and from each Settings ▸
/// 3D EM row. It asks for consent, then runs <see cref="SolverInstaller.Install"/> — the one function
/// <c>circuitrf solver install</c> also calls — off the UI thread, as a live Messages row with a Cancel
/// button, on the <see cref="RunControl"/> an EM run uses (R-em3d24-2c). It owns no install logic: this
/// file is a dialog, a progress row and a report.
///
/// <para>A day-long build must not hold a window hostage, so nothing here is modal after the consent
/// dialog closes. One install per tool at a time in this process; the installer's own lock refuses a
/// second process as well.</para>
/// </summary>
internal static class SolverInstallRunner
{
    private static readonly HashSet<SolverTool> Running = [];

    /// <summary>Raised on the UI thread when an install attempt ends, however it ended — the Settings rows
    /// re-ask discovery on it.</summary>
    public static event Action<SolverTool>? Finished;

    public static bool IsRunning(SolverTool tool) => Running.Contains(tool);

    /// <param name="messages">Where the progress row goes; null uses the last active workspace window's
    /// Messages panel (the Settings dialog has none of its own).</param>
    public static async Task InstallAsync(SolverTool tool, Window? owner, IMessageSink? messages)
    {
        messages ??= (App.LastActiveWorkspace?.DataContext as ViewModels.WorkspaceViewModel)?.Messages;
        string name = SolverDiscovery.For(tool).Name;

        if (!Running.Add(tool))
        {
            messages?.Info($"{name} is already being installed — its progress is in the Messages panel.");
            return;
        }
        // The row is there from the click: on Windows the Linux subsystem may have to start, which can take a minute.
        var live = messages?.BeginProgress($"Install {name}");
        live?.Update($"Install {name}", SolverInstallPlan.UsesSubsystem(tool) ? "checking the Linux subsystem" : "checking this computer",
                     indeterminate: true);
        try
        {
            var (level, report) = await InstallAsync(tool, name, owner, messages, live);
            if (live is not null) live.Complete(level, report);
            else messages?.Post(level, report);
        }
        catch (Exception e)
        {
            live?.Complete(MessageLevel.Error, $"{name} was not installed: {e.Message}");
            throw;
        }
        finally
        {
            Running.Remove(tool);
            Finished?.Invoke(tool);
        }
    }

    private static async Task<(MessageLevel Level, string Report)> InstallAsync(SolverTool tool, string name, Window? owner,
                                                                                IMessageSink? messages, IProgressMessage? live)
    {
        // brief-em3d-26 — on Windows, Palace's plan runs inside the Linux subsystem; asking for it lists the
        // distributions and reads one's home, so off the UI thread.
        string? refusal = null;
        var plan = await Task.Run(() => SolverInstallPlan.For(tool, null, out refusal));
        if (plan is null)
            return (MessageLevel.Error, refusal ?? $"circuitRF has no install recipe for {name} on this computer. Recipes exist for: " +
                                       $"{SolverRecipes.PlatformsFor(tool)}." +
                                       (SolverRecipes.ByHand(tool) is { } byHand ? " " + byHand : ""));
        var (recipe, installer) = (plan.Recipe, plan.Installer);

        string title = plan.Title();
        live?.Update(title, "waiting for your answer", indeterminate: true);
        live?.Hold(true);
        owner ??= App.DialogOwner();
        bool agreed = owner is not null && await Views.Dialogs.SolverInstallConsentDialog.AskAsync(owner, name, recipe.Version, installer.Consent(recipe));
        live?.Hold(false);
        if (!agreed) return (MessageLevel.Info, $"{title}: not started. Nothing was downloaded.");

        using var cts = new CancellationTokenSource();
        var cancellation = new RunCancellation($"the install of {name}", () =>
        {
            messages?.Info($"Cancelling the install of {name}. The running step is stopped, and nothing is published.");
            cts.Cancel();
        });
        live?.BindCancellation(cancellation);
        live?.SetProgressTip(SolverInstaller.ExpectedTime(recipe));

        InstallOutcome outcome;
        using var row = new LiveRow(live, title, SolverInstaller.ExpectedMinutes(recipe));
        var control = new RunControl { Token = cts.Token, Total = SolverInstaller.WorkUnits(recipe), Progress = row };
        try
        {
            // brief-em3d-97 R-em3d97-4 — an install in the subsystem holds it, so the memory dialog will not restart it.
            using var inSubsystem = plan.Distribution is { } distro
                ? CircuitRF.Design.Em3d.Wsl.WslInUse.Hold(distro, $"the install of {name}") : null;
            outcome = await Task.Run(() => installer.Install(recipe, control));
        }
        finally
        {
            cancellation.Finish();
        }
        return (outcome.Status switch
        {
            InstallStatus.Installed        => MessageLevel.Success,
            InstallStatus.AlreadyInstalled => MessageLevel.Info,
            InstallStatus.Cancelled        => MessageLevel.Info,
            _                              => MessageLevel.Error,
        }, outcome.Report);
    }

    /// <summary>
    /// brief-emi-9 R-emi9-2b — Settings' <i>Enable GPU solving…</i>: the consent (<see cref="SolverInstaller.BootstrapConsent"/>,
    /// the text <c>circuitrf solver install emerge --gpu</c> prints), then <see cref="EmergeAccelerator.EnableGpu"/> off the UI
    /// thread as a live Messages row with a Cancel button, as an install runs. It owns no install logic.
    /// </summary>
    public static async Task EnableEmergeGpuAsync(SolverRecipe recipe, InstallRecord record, RecipePrerequisite when, Window? owner,
                                                  IMessageSink? messages)
    {
        messages ??= (App.LastActiveWorkspace?.DataContext as ViewModels.WorkspaceViewModel)?.Messages;
        var installer = new SolverInstaller();
        if (installer.BootstrapConsent(recipe, when, record.Home) is not { } consent) return;
        if (!Running.Add(SolverTool.Emerge))
        {
            messages?.Info("EMerge is already being installed or built — its progress is in the Messages panel.");
            return;
        }
        try
        {
            owner ??= App.DialogOwner();
            if (owner is null || !await TextConfirmDialog.AskAsync(owner, "Enable GPU solving", "Enable GPU solving for EMerge?", consent,
                                                                   "_Enable GPU solving"))
                return;
            const string title = "Enable GPU solving for EMerge";
            var live = messages?.BeginProgress(title);
            live?.Update(title, "starting", indeterminate: true);
            using var cts = new CancellationTokenSource();
            var cancellation = new RunCancellation("enabling GPU solving", () =>
            {
                messages?.Info("Cancelling. The running step is stopped, and the toolchain circuitRF fetched is deleted.");
                cts.Cancel();
            });
            live?.BindCancellation(cancellation);
            using var row = new LiveRow(live, title, null);
            var control = new RunControl { Token = cts.Token, Progress = row };
            IReadOnlyList<OptionalStepsOutcome> done;
            try { done = await Task.Run(() => EmergeAccelerator.EnableGpu(recipe, record, when, control, installer)); }
            finally { cancellation.Finish(); }

            var (level, report) = cts.IsCancellationRequested
                ? (MessageLevel.Info, "Enabling GPU solving was cancelled; the toolchain circuitRF fetched was deleted.")
                : done.Count == 0
                    ? (MessageLevel.Info, "Nothing was built: another circuitRF is installing EMerge, or the GPU sparse solver is already there.")
                    : (done.All(o => o.Status == OptionalStepsStatus.Built) ? MessageLevel.Success : MessageLevel.Error,
                       string.Join(" ", done.Select(o => EmergeAccelerator.Outcome(o, recipe))));
            if (live is not null) live.Complete(level, report);
            else messages?.Post(level, report);
        }
        finally
        {
            Running.Remove(SolverTool.Emerge);
            Finished?.Invoke(SolverTool.Emerge);
        }
    }

    /// <summary>
    /// What circuitRF finishes by itself when Settings is shown (<see cref="EmergeAccelerator.FinishIfDue"/>), with a Messages
    /// row once there is something to do. Blocking, as it is: call it off the UI thread.
    /// </summary>
    public static void FinishEmergeIfDue(SolverInstallation? found)
    {
        const string title = "Finish installing EMerge";
        IProgressMessage? live = null;
        LiveRow? row = null;
        var control = new RunControl
        {
            Progress = new Inline(p =>
            {
                row ??= Dispatcher.UIThread.Invoke(() =>
                {
                    live = (App.LastActiveWorkspace?.DataContext as ViewModels.WorkspaceViewModel)?.Messages.BeginProgress(title);
                    return new LiveRow(live, title, null);
                });
                row.Report(p);
            }),
        };
        var recipe = EmergeAccelerator.RecordOf(found) is { } r ? SolverRecipes.All.FirstOrDefault(x => x.Id == r.Recipe) : null;
        IReadOnlyList<OptionalStepsOutcome> done = [];
        try { done = EmergeAccelerator.FinishIfDue(found, control: control); }
        finally
        {
            if (row is not null)
                Dispatcher.UIThread.Post(() =>
                {
                    row.Dispose();
                    live?.Complete(done.Count > 0 && done.All(o => o.Status == OptionalStepsStatus.Built) ? MessageLevel.Success : MessageLevel.Warning,
                                   done.Count == 0 ? $"{title}: stopped." : string.Join(" ", done.Select(o => EmergeAccelerator.Outcome(o, recipe))));
                });
        }
    }

    /// <summary>
    /// An install's Messages row: the step, how far it is, and the time so far, which moves every second whether or not the
    /// step says anything. Made and disposed on the UI thread; reported to from any.
    /// </summary>
    internal sealed class LiveRow : IProgress<RunProgress>, IDisposable
    {
        private readonly IProgressMessage? _live;
        private readonly string _title;
        private readonly double? _expected;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly DispatcherTimer _timer;
        private RunProgress _last = new("starting", 0, 0);
        private bool _ended;

        public LiveRow(IProgressMessage? live, string title, double? expectedMinutes)
        {
            (_live, _title, _expected) = (live, title, expectedMinutes);
            _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Show());
            _timer.Start();
            Show();
        }

        public void Report(RunProgress p) => Dispatcher.UIThread.Post(() => { _last = p; Show(); });

        private void Show()
        {
            if (_ended) return;
            var p = _last;
            _live?.Update($"{_title}: {p.Stage}", Counter(p, _clock.Elapsed, _expected),
                          p.StageTotal > 0 ? 100.0 * p.StageCompleted / p.StageTotal
                                           : p.Total > 0 ? 100.0 * p.Completed / p.Total : null,
                          indeterminate: p.StageTotal == 0 && p.Total == 0);
        }

        public void Dispose() { _ended = true; _timer.Stop(); }
    }

    /// <summary>The changing tail of the row: the step, the stage's own figure, then the time so far and the time expected.</summary>
    internal static string Counter(RunProgress p, TimeSpan elapsed, double? expectedMinutes)
    {
        string step  = p.Total > 0 ? $"step {Math.Min(p.Completed + 1, p.Total)} of {p.Total}" : "";
        // Not when the step's own name already counts it ("package 13 of 24").
        string stage = p.StageTotal > 0 && !p.Stage.Contains($"{p.StageCompleted} of {p.StageTotal}", StringComparison.Ordinal)
            ? $"{p.StageCompleted} / {p.StageTotal} {p.StageUnit}".TrimEnd() : "";
        string time  = elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss")
                     + (expectedMinutes is { } m ? $" of about {Math.Max(1, m):0} min" : "");
        return string.Join(" · ", new[] { step, stage, p.StageDetail, time }.Where(s => s.Length > 0));
    }

    private sealed class Inline(Action<RunProgress> report) : IProgress<RunProgress>
    {
        public void Report(RunProgress value) => report(value);
    }
}
