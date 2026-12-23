using System.Collections.Concurrent;
using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// One complex number per (slot, image depth), computed on first use and kept: a table per depth, in small pages, 16 bytes a number.
/// A dictionary keyed by the pair held the same numbers at about 86 bytes each, and a thin film asks for millions.
/// Reads and writes may race: a number is a function of its key, so whoever writes it writes the same bits, and its
/// imaginary part, written last, is NaN until both halves are there.
/// </summary>
internal sealed class DepthMemo
{
    private const int PageBits = 5, PageSize = 1 << PageBits;

    private sealed class Table { public double[]?[] Pages = []; }

    private readonly ConcurrentDictionary<Complex, Table> _byDepth = new();

    public Complex GetOrAdd<T>(int slot, Complex depth, Func<int, Complex, T, Complex> make, T arg)
    {
        var page = PageOf(_byDepth.GetOrAdd(depth, static _ => new Table()), slot >> PageBits);
        int k = 2 * (slot & (PageSize - 1));
        double im = Volatile.Read(ref page[k + 1]);
        if (!double.IsNaN(im)) return new Complex(page[k], im);
        var v = make(slot, depth, arg);
        page[k] = v.Real;
        Volatile.Write(ref page[k + 1], v.Imaginary);
        return v;
    }

    private static double[] PageOf(Table t, int at)
    {
        var pages = Volatile.Read(ref t.Pages);
        if (at < pages.Length && Volatile.Read(ref pages[at]) is { } have) return have;
        lock (t)
        {
            pages = t.Pages;
            if (at >= pages.Length)
            {
                Array.Resize(ref pages, Math.Max(at + 1, 2 * pages.Length));
                Volatile.Write(ref t.Pages, pages);
            }
            if (pages[at] is { } made) return made;
            var page = new double[2 * PageSize];
            Array.Fill(page, double.NaN);
            Volatile.Write(ref pages[at], page);
            return page;
        }
    }

    /// <summary>Drops every number whose depth is not among <paramref name="current"/>, the images the fill about to run will ask for.
    /// A fitted image moves with frequency, so without this a sweep adds a set of numbers at every point and never reads them
    /// again; a thin film's own images keep their depths and their numbers. A dropped number is recomputed by the same
    /// arithmetic, so the fill is unchanged bit for bit.</summary>
    public void Keep(IEnumerable<IReadOnlyList<ComplexImage>?> current)
    {
        if (_byDepth.IsEmpty) return;
        var keep = new HashSet<Complex>();
        foreach (var list in current)
            if (list is not null) foreach (var im in list) keep.Add(im.Depth);
        foreach (var depth in _byDepth.Keys)
            if (!keep.Contains(depth)) _byDepth.TryRemove(depth, out _);
    }

    /// <summary>How many numbers are held.</summary>
    public int Count
    {
        get
        {
            int n = 0;
            foreach (var t in _byDepth.Values)
                foreach (var page in t.Pages)
                    if (page is not null)
                        for (int k = 1; k < page.Length; k += 2) if (!double.IsNaN(page[k])) n++;
            return n;
        }
    }
}
