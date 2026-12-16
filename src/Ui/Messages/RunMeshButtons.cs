// The two buttons of a run's row, and of its row in Settings ▸ Remote: ask the host how the run is doing, and look at its mesh. The mesh button
// has one meaning at a time: Retrieve Mesh while the mesh is on the host only, Plot Mesh once there is one here.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;

namespace CircuitRF.Ui.Messages;

/// <param name="record">The run on its host; null while there is none, or once it is over.</param>
/// <param name="plot">Shows the mesh that is on this computer.</param>
/// <param name="ui">Runs a change on the thread the buttons are drawn on.</param>
internal sealed class RunMeshButtons
{
    public const string Plot = "Plot Mesh", Retrieve = "Retrieve Mesh", Ask = "Job Status";

    private readonly string? _host;
    private readonly Func<RemoteRunRecord?> _record;
    private readonly Func<IMessageSink?> _messages;
    private readonly Func<Task> _plot;
    private readonly Action<Action> _ui;
    private HostMeshFound? _found;
    private bool _here, _over, _copying;

    public RunMeshButtons(string? host, Func<RemoteRunRecord?> record, Func<IMessageSink?> messages, Func<Task> plot, Action<Action> ui)
    {
        (_host, _record, _messages, _plot, _ui) = (host, record, messages, plot, ui);
        Mesh = new(host is null ? Plot : Retrieve, PressMeshAsync)
        {
            MinWidth = host is null ? 0 : 92, Tip = host is null ? "The mesh is not made yet" : $"The mesh is not made on {host} yet. {Ask} looks again.",
        };
        Status = host is null ? null : new(Ask, AskAsync) { IsEnabled = true, MinWidth = 76, Tip = $"Ask {host} how this run is doing" };
    }

    public MessageButton Mesh { get; }

    /// <summary>Null for a run on this computer.</summary>
    public MessageButton? Status { get; }

    public IReadOnlyList<MessageButton> All => Status is { } s ? [s, Mesh] : [Mesh];

    /// <summary>There is a whole mesh on this computer.</summary>
    public void Here() => _ui(() =>
    {
        _here = true;
        (Mesh.Label, Mesh.Tip, Mesh.IsEnabled) = (Plot, "Show the mesh", true);
    });

    /// <summary>The host has made the mesh.</summary>
    public void There(HostMeshFound? found = null) => _ui(() =>
    {
        _found = found ?? _found;
        if (_here || _over || _copying) return;
        (Mesh.Label, Mesh.IsEnabled) = (Retrieve, true);
        Mesh.Tip = $"Copy the mesh from {_host} to this computer" + (_found is { } f ? $" ({Math.Max(0.1, f.Length / 1e6):0.#} MB)" : "");
    });

    /// <summary>The run is over: its folder on the host is no longer asked, and the mesh is here or not to be had.</summary>
    public void Over(bool here)
    {
        if (here) Here();
        _ui(() =>
        {
            _over = true;
            if (Status is { } s) (s.IsEnabled, s.Tip) = (false, "The run is over");
            if (!_here) (Mesh.IsEnabled, Mesh.Tip) = (false, "This run left no mesh on this computer");
        });
    }

    /// <summary>Looks on the host for the mesh, saying nothing: after the meshing stage of a run by the host's own circuitRF, which has no other
    /// word for it.</summary>
    public async Task LookAsync()
    {
        if (_here || _over || _record() is not { } record) return;
        if (await Task.Run(() => HostMesh.Look(record, out _)) is { } found) There(found);
    }

    private async Task AskAsync()
    {
        Status!.IsEnabled = false;
        try
        {
            if (_record() is not { } record) { _messages()?.Info($"The run is not on {_host} yet."); return; }
            var (row, found, failure) = await Task.Run(() =>
            {
                var session = new SshSession(record.Host);
                if (session.Status(out var bad) is not { } s) return (null, null, bad!.Sentence);
                var mine = RemoteRuns.List(session, s, out bad)?.FirstOrDefault(r => r.Record.Key == record.Key);
                var mesh = bad is null ? HostMesh.Look(record, out bad) : null;
                return (mine, mesh, bad?.Sentence);
            });
            if (failure is not null) { _messages()?.Warning(failure); return; }
            if (found is not null) There(found);
            string words = row?.Words ?? "not there any more";
            _messages()?.Info($"{record.Title} on {_host}: {words}{(found is not null && !_here ? ". Its mesh is ready" : "")}.");
        }
        finally { if (!_over) Status.IsEnabled = true; }
    }

    private async Task PressMeshAsync()
    {
        if (_here) { await _plot(); return; }
        if (_copying || _record() is not { } record) return;
        _copying = true;                 // an answer that arrives meanwhile does not offer it a second time
        (Mesh.IsEnabled, Mesh.Tip) = (false, $"Copying the mesh from {_host}…");
        var (found, why) = await Task.Run(() =>
        {
            if (HostMesh.Look(record, out var bad) is not { } at) return ((HostMeshFound?)null, bad?.Sentence ?? $"{_host} has no mesh of this run.");
            try { return (at, HostMesh.Bring(record, at, null, default)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or RemoteRefusalException or InvalidOperationException) { return (at, e.Message); }
        });
        _copying = false;
        if (why is null) { Here(); return; }
        _messages()?.Warning($"The mesh was not copied from {_host}: {why.TrimEnd('.')}.");
        There(found);
    }
}
