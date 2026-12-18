using System.Security.Cryptography;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// Watches the documents a plugin document refers to (X1, DOH-3) and says ONCE when one of them changes. A save is
/// several file-system events — a temporary file, a rename, a write — so each path's events are gathered for
/// <see cref="Quiet"/>, and a change is reported only when the file's bytes differ from the last ones seen: touching a
/// file, or a save that wrote the same content, says nothing.
/// </summary>
public sealed class PluginReferenceWatcher : IDisposable
{
    private readonly Action<string> _changed;
    private readonly object _gate = new();
    private readonly Dictionary<string, (FileSystemWatcher Watcher, string? Hash)> _watched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _pending = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <param name="changed">Hears each changed path, on a worker thread.</param>
    public PluginReferenceWatcher(Action<string> changed) => _changed = changed;

    /// <summary>How long a path's events are gathered before its content is compared.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The paths watched now.</summary>
    public IReadOnlyList<string> Paths { get { lock (_gate) return [.. _watched.Keys]; } }

    /// <summary>Watches exactly <paramref name="paths"/>: new ones start (their content as it is now is the baseline),
    /// ones no longer named stop.</summary>
    public void Watch(IEnumerable<string> paths)
    {
        var want = paths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (_disposed) return;
            foreach (string gone in _watched.Keys.Where(k => !want.Contains(k)).ToList())
            {
                _watched[gone].Watcher.Dispose();
                _watched.Remove(gone);
            }
            foreach (string path in want.Where(p => !_watched.ContainsKey(p)))
            {
                string? dir = Path.GetDirectoryName(path);
                if (dir is null || !Directory.Exists(dir)) continue;
                var w = new FileSystemWatcher(dir, Path.GetFileName(path))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                };
                string watched = path;
                w.Changed += (_, _) => Poke(watched);
                w.Created += (_, _) => Poke(watched);
                w.Renamed += (_, _) => Poke(watched);
                w.EnableRaisingEvents = true;
                _watched[path] = (w, Hash(path));
            }
        }
    }

    private void Poke(string path)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed) return;
            if (_pending.TryGetValue(path, out var old)) old.Cancel();
            _pending[path] = cts = new CancellationTokenSource();
        }
        _ = Task.Delay(Quiet, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            string? now = Hash(path);
            lock (_gate)
            {
                if (_disposed || !_watched.TryGetValue(path, out var entry) || entry.Hash == now) return;
                _watched[path] = (entry.Watcher, now);
                _pending.Remove(path);
            }
            _changed(path);
        }, TaskScheduler.Default);
    }

    private static string? Hash(string path)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var (w, _) in _watched.Values) w.Dispose();
            _watched.Clear();
            foreach (var c in _pending.Values) c.Cancel();
            _pending.Clear();
        }
    }
}
