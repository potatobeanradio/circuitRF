namespace CircuitRF.Core.Devices.External;

/// <summary>
/// One device worker as several processes, for a worker whose instances are stateless
/// (<see cref="DeviceWorkerProvider.StatelessInstances"/>).
///
/// <para><b>Why.</b> A worker answers one request at a time on one channel, and every bench a run
/// solves in parallel shares the provider the registry holds for the kit, so the run's threads
/// queue on that channel: a model report across a family of sizes ran at a quarter of one core.
/// Each <see cref="Create"/> here goes to the process with the fewest live instances, and a
/// process is started when every one already has some, up to <see cref="MaxProcesses"/>. An
/// instance stays on the process that created it, so its evaluations go there too.</para>
///
/// <para>Only a worker that says its instances are stateless is pooled: then an instance on one
/// process evaluates exactly as it would on another. A worker that says nothing stays one process,
/// as before.</para>
/// </summary>
public sealed class DeviceWorkerPool : IExternalDeviceProvider, IDisposable
{
    private readonly Func<DeviceWorkerProvider> _start;
    private readonly List<DeviceWorkerProvider> _members;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>The most processes one pool runs.</summary>
    public static int MaxProcesses { get; set; } = Math.Clamp(Environment.ProcessorCount, 1, 12);

    public DeviceWorkerPool(DeviceWorkerProvider first, Func<DeviceWorkerProvider> start)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(start);
        _start = start;
        _members = [first];
        Name = first.Name;
    }

    public string Name { get; }

    /// <summary>The processes running now.</summary>
    public int Processes { get { lock (_gate) return _members.Count; } }

    public bool IsUsable { get { lock (_gate) return !_disposed && _members[0].IsUsable; } }

    public string RecentErrorOutput { get { lock (_gate) return _members[0].RecentErrorOutput; } }

    public IReadOnlyList<ExternalDeviceDescriptor> Describe() => _members[0].Describe();

    public IReadOnlyDictionary<string, string>? DeclaredDefaults(string typeId) => _members[0].DeclaredDefaults(typeId);

    public IExternalDeviceInstance Create(string typeId, IReadOnlyDictionary<string, string> parameters)
    {
        DeviceWorkerProvider member;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _members.RemoveAll(m => !m.IsUsable && !ReferenceEquals(m, _members[0]));
            member = _members.Where(m => m.IsUsable).MinBy(m => m.LiveInstances) ?? _members[0];
            if (member.LiveInstances > 0 && _members.Count < MaxProcesses)
            {
                try
                {
                    var started = _start();
                    _members.Add(started);
                    member = started;
                }
                catch (ExternalDeviceException) { /* run on the processes there are */ }
            }
        }
        return member.Create(typeId, parameters);
    }

    public void Dispose()
    {
        DeviceWorkerProvider[] members;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            members = [.. _members];
        }
        foreach (var m in members)
        {
            try { m.Dispose(); } catch { /* teardown must not throw */ }
        }
    }
}
