using System.Globalization;

namespace CircuitRF.Design.Remote;

/// <summary>What a run about to be sent would ask of the host.</summary>
/// <param name="What">Its kind with the solver's version: what its time may be compared with.</param>
/// <param name="Size">How large it is, in whatever its kind counts (unknowns, cells); 0 when not known yet.</param>
public sealed record HostAsk(string Kind, string What, double Size, int Cores, long MemoryBytes, long ExpectedSeconds = 0)
{
    public bool Small => HostJob.IsSmall(MemoryBytes, ExpectedSeconds);
}

/// <summary>A length of time nobody can promise.</summary>
/// <param name="Seconds">The part that is known.</param>
/// <param name="AtLeast">Something in it is not.</param>
public readonly record struct HostTime(double Seconds, bool AtLeast)
{
    public bool Unknown => AtLeast && Seconds <= 0;

    public override string ToString() => Unknown ? "unknown" : (AtLeast ? "at least " : "about ") + Words(Seconds);

    /// <summary>"now", "40 s", "40 min", "3 h 20 min", "2 days 4 h".</summary>
    public static string Words(double seconds)
    {
        var c = CultureInfo.InvariantCulture;
        if (seconds < 1) return "no time";
        if (seconds < 60) return Math.Ceiling(seconds).ToString("0", c) + " s";
        long minutes = (long)Math.Ceiling(seconds / 60);
        if (minutes < 60) return $"{minutes} min";
        if (minutes < 48 * 60) return minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
        return $"{minutes / 1440} days {minutes % 1440 / 60} h";
    }
}

/// <summary>When a job would start on a host and how long it would take, from what is known and never from a guess (R-em3d145-24).</summary>
/// <param name="Start">How long until it starts.</param>
/// <param name="Ahead">How many jobs wait before it.</param>
public sealed record HostForecast(HostTime Start, HostTime Takes, int Ahead, int Running)
{
    /// <summary>Whether it would start at once.</summary>
    public bool Now => !Start.AtLeast && Start.Seconds <= 0;

    /// <summary>
    /// Earlier jobs of the same kind on this host, scaled by size and by cores: the five nearest in size, their middle one.
    /// Zero when there are none, or when the size is not known.
    /// </summary>
    public static (long Seconds, long MemoryBytes) FromPast(IReadOnlyList<HostPast> past, string what, double size, int cores)
    {
        var same = past.Where(p => p.What == what && p.Seconds >= 0).ToList();
        if (size > 0)
        {
            var near = same.Where(p => p.Size > 0).OrderBy(p => Math.Abs(Math.Log(p.Size / size))).Take(5).ToList();
            return near.Count == 0 ? (0, 0) : ((long)Math.Ceiling(Math.Max(1, Middle(near.Select(p => p.Seconds * (size / p.Size) * Math.Max(1, p.Cores) / Math.Max(1, cores))))),
                                              (long)Middle(near.Select(p => p.PeakBytes * (size / p.Size))));
        }
        // Not meshed yet, so not sized: what such jobs have needed here says how much memory to ask for, and nothing about the time.
        return same.Count == 0 ? (0, 0) : (0, same.Max(p => p.PeakBytes));
    }

    private static double Middle(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    private sealed class Sim(long number, long mem, long used, int cores, bool small, double left, bool sure)
    {
        public readonly long Number = number, Memory = Math.Max(mem, used);
        public readonly int Cores = cores;
        public readonly bool Small = small, Unsized = mem <= 0, Sure = sure;
        public readonly double Length = left;
        public double End;
    }

    /// <summary>
    /// Plays the queue forward by the rules the supervisors follow (Scripts/supervisor.sh, may_start) until
    /// <paramref name="ask"/> would start. A job whose length nobody knows counts for nothing and makes the answer "at least".
    /// </summary>
    /// <param name="ticket">The job's own ticket when it already waits; null: it would be sent now.</param>
    public static HostForecast For(HostStatus host, HostAsk ask, int? ticket = null)
    {
        double now = host.Clock;
        int places = Math.Max(1, (int)host.Conf.Number("max_jobs", 1)), smalls = (int)host.Conf.Number("max_small_jobs", 2),
            cores = (int)host.Conf.Number("max_cores", 0);
        var running = new List<Sim>();
        bool unsure = false;
        foreach (var j in host.Running)
        {
            double end = j.LeftUntil > 0 ? j.LeftUntil : j.ExpectedSeconds > 0 ? j.StartedAt + j.ExpectedSeconds : now;
            // One that has passed the time it gave is going on, and for how long nobody knows.
            running.Add(new(j.Number, j.MemoryBytes, j.UsedBytes, j.Cores, j.Small, 0, end > now) { End = Math.Max(now, end) });
        }
        long mine = ticket ?? long.MaxValue;
        var waiting = host.Waiting.Where(j => j.Number < mine)
                          .Select(j => new Sim(j.Number, j.MemoryBytes, 0, j.Cores, j.Small, j.ExpectedSeconds, j.ExpectedSeconds > 0)).ToList();
        int ahead = waiting.Count;
        var me = new Sim(mine, ask.MemoryBytes, 0, ask.Cores, ask.Small, ask.ExpectedSeconds, true);
        waiting.Add(me);
        // Other people's programs stay as they are; the queue's own memory comes and goes.
        long others = Math.Max(0, host.MemoryBytes - host.AvailableBytes - host.Running.Sum(j => j.UsedBytes));
        long room = Math.Min(host.CapBytes, host.MemoryBytes - others - host.ReserveBytes);

        double at = now;
        while (true)
        {
            for (int i = 0; i < waiting.Count;)
            {
                if (!Starts(waiting[i], i)) { i++; continue; }
                var s = waiting[i];
                if (s == me) return new(new(at - now, unsure), new(ask.ExpectedSeconds, ask.ExpectedSeconds <= 0), ahead, host.Running.Count());
                s.End = at + s.Length;
                running.Add(s);
                waiting.RemoveAt(i);
            }
            if (running.Count == 0) return new(new(at - now, true), new(ask.ExpectedSeconds, ask.ExpectedSeconds <= 0), ahead, host.Running.Count());
            var next = running.MinBy(r => r.End)!;
            unsure |= !next.Sure;
            at = Math.Max(at, next.End);
            running.Remove(next);
        }

        bool Starts(Sim s, int position)
        {
            int large = running.Count(r => !r.Small), small = running.Count(r => r.Small);
            bool place = large < places && position == 0 || s.Small && !waiting.Take(position).Any(w => w.Small) && small < smalls;
            if (!place) return false;
            if (s.Unsized || running.Any(r => r.Unsized)) return running.Count == 0;
            if (cores > 0 && running.Count > 0 && running.Sum(r => r.Cores) + s.Cores > cores) return false;
            return running.Count == 0 || running.Sum(r => r.Memory) + s.Memory <= room;
        }
    }
}
