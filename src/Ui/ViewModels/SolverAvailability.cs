using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Threading;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Whether a usable external solver is discovered, as an analysis card's Solver row shows it (brief TRN-7 R-trn7-7, generalised by
/// VCK-3 R-vck3-2 to one source per solver). Asked off the UI thread (<c>ngspice -v</c> is a short process), and asked again whenever
/// that can change: an install finishing, an uninstall completing, a path set in Settings ▸ Solvers. A card follows it live, with
/// no restart and no re-opening. Each source asks the very question a run asks (<see cref="NgspiceRunner.Locate"/>,
/// <see cref="VacaskRunner.Locate"/>), so the card and a run cannot disagree.
/// </summary>
public sealed class SolverAvailability<T> where T : class
{
    private readonly Func<T?> _locate;
    private T? _current;
    private bool _known;
    private int _generation;
    private readonly List<WeakReference<Action>> _listeners = [];

    public SolverAvailability(Func<T?> locate, SolverTool tool)
    {
        _locate = locate;
        // an install finishing, or any removal (Remove all included), can change the answer
        Views.Dialogs.SolverInstallRunner.Finished += t => { if (t == tool) _ = Refresh(); };
        Views.Dialogs.SolverRemovalRunner.Finished += () => _ = Refresh();
    }

    /// <summary>The program discovered at the last check, or null (none, or not checked yet).</summary>
    public T? Current => _current;

    /// <summary>Whether a check has answered yet.</summary>
    public bool Known => _known;

    /// <summary>Calls <paramref name="changed"/> on the UI thread whenever the answer changes. Held weakly: a card that is closed
    /// is not kept alive by this list, so the caller keeps its own reference to the delegate.</summary>
    public void Subscribe(Action changed)
    {
        lock (_listeners) _listeners.Add(new WeakReference<Action>(changed));
        if (!_known) _ = Refresh();
    }

    /// <summary>Asks discovery again, off the UI thread, and tells every listener the answer.</summary>
    public Task Refresh()
    {
        int gen = System.Threading.Interlocked.Increment(ref _generation);
        return Task.Run(() =>
        {
            T? found;
            try { found = _locate(); }
            catch (Exception) { found = null; }
            if (gen == _generation) Publish(found);
        });
    }

    /// <summary>Sets the answer — a test's stub — superseding any check still running, and tells every listener.</summary>
    public void Set(T? program)
    {
        System.Threading.Interlocked.Increment(ref _generation);
        Publish(program);
    }

    private void Publish(T? program)
    {
        _current = program;
        _known = true;
        void Notify()
        {
            var alive = new List<Action>();
            lock (_listeners)
            {
                _listeners.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in _listeners) if (w.TryGetTarget(out var a)) alive.Add(a);
            }
            foreach (var a in alive) a();
        }
        // with no application running (a test, a headless tool) there is no UI thread to post to
        if (Avalonia.Application.Current is null || Dispatcher.UIThread.CheckAccess()) Notify();
        else Dispatcher.UIThread.Post(Notify);
    }
}

/// <summary>The ngspice source of the Solver row (brief TRN-7 R-trn7-7).</summary>
public static class NgspiceAvailability
{
    private static readonly SolverAvailability<NgspiceProgram> Source = new(NgspiceRunner.Locate, SolverTool.Ngspice);
    public static NgspiceProgram? Current => Source.Current;
    public static bool Known => Source.Known;
    public static void Subscribe(Action changed) => Source.Subscribe(changed);
    public static Task Refresh() => Source.Refresh();
    public static void Set(NgspiceProgram? program) => Source.Set(program);
}

/// <summary>The VACASK source of the Solver row (brief VCK-3 R-vck3-2).</summary>
public static class VacaskAvailability
{
    private static readonly SolverAvailability<VacaskProgram> Source = new(VacaskRunner.Locate, SolverTool.Vacask);
    public static VacaskProgram? Current => Source.Current;
    public static bool Known => Source.Known;
    public static void Subscribe(Action changed) => Source.Subscribe(changed);
    public static Task Refresh() => Source.Refresh();
    public static void Set(VacaskProgram? program) => Source.Set(program);
}
