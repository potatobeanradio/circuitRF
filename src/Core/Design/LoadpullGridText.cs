using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace CircuitRF.Core.Design;

/// <summary>
/// A loadpull grid written in the directive itself, in place of a <c>.gam</c> file: <c>Grid="rect(R=2:0.5:6,X=-4:0.5:4)"</c>, a rectangle of
/// impedances in Ω (start:step:stop), or <c>Grid="smith(Z0=5,C=4+j*1,R=0.6,N=13)"</c>, a square lattice of N × N reflections referred to Z0, of radius R
/// round the impedance C, cut to that circle. <c>Also=5+j*2;3-j*1</c> in either adds single loads, after the others and in
/// their order. A load with no positive resistance is left out of either and counted.
/// </summary>
public static partial class LoadpullGridText
{
    [GeneratedRegex(@"^\s*(rect|smith)\s*\((.*)\)\s*$", RegexOptions.IgnoreCase)] private static partial Regex Form();
    [GeneratedRegex(@"^([+-]?[0-9.]+(?:[eE][+-]?[0-9]+)?)(?:([+-])j\*?([0-9.]+(?:[eE][+-]?[0-9]+)?))?$")] private static partial Regex Literal();

    /// <summary>The most loads one grid may have.</summary>
    public const int Most = 10_000;

    /// <summary>Whether a directive's <c>Grid</c> is a grid, not a path.</summary>
    public static bool Is(string? grid) => grid is not null && Form().IsMatch(grid);

    /// <summary>The loads in Ω, the reference impedance and how many were left out for having no positive resistance.</summary>
    /// <exception cref="FormatException">Written wrongly; the message says what is expected.</exception>
    public static (IReadOnlyList<Complex> Loads, double Z0, int LeftOut) Loads(string grid)
    {
        var m = Form().Match(grid);
        if (!m.Success) throw Wrong(grid);
        var set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in m.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 1 || !set.TryAdd(part[..eq].Trim(), part[(eq + 1)..].Trim())) throw Wrong(grid);
        }
        double z0 = set.Remove("Z0", out string? z) ? Number(z, grid) : 50;
        if (!(z0 > 0)) throw Wrong(grid);
        Complex[] also = set.Remove("Also", out string? more) ? [.. more.Split(';').Select(q => Value(q, grid))] : [];
        var all = new List<Complex>();
        if (m.Groups[1].Value.Equals("rect", StringComparison.OrdinalIgnoreCase))
        {
            if (!set.Remove("R", out string? r) || !set.Remove("X", out string? x) || set.Count > 0) throw Wrong(grid);
            double[] rs = Range(r, grid), xs = Range(x, grid);
            if ((long)rs.Length * xs.Length > Most) throw new LoadpullGridException(LoadpullDiagnostics.GridTooMany(grid, Most));
            foreach (double b in xs) foreach (double a in rs) all.Add(new(a, b));
        }
        else
        {
            var centre = set.Remove("C", out string? c) ? Value(c, grid) : z0;
            double radius = set.Remove("R", out string? r) ? Number(r, grid) : 0.8, n = set.Remove("N", out string? k) ? Number(k, grid) : 13;
            if (set.Count > 0 || !(radius > 0) || n < 2 || n > 100 || n != Math.Floor(n)) throw Wrong(grid);
            var g0 = (centre - z0) / (centre + z0);
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    var d = new Complex(2 * j / (n - 1) - 1, 2 * i / (n - 1) - 1);
                    if (d.Magnitude > 1 + 1e-9) continue;
                    var g = g0 + radius * d;
                    all.Add((1 - g).Magnitude < 1e-9 ? new Complex(-1, 0) : z0 * (1 + g) / (1 - g));
                }
        }
        all.AddRange(also);
        Complex[] kept = [.. all.Where(q => q.Real > 0)];
        return kept.Length == 0 ? throw new LoadpullGridException(LoadpullDiagnostics.GridEmpty(grid)) : (kept, z0, all.Count - kept.Length);
    }

    private static double[] Range(string s, string grid)
    {
        double[] p = [.. s.Split(':').Select(q => Number(q, grid))];
        if (p.Length == 1) return p;
        if (p.Length != 3 || !(p[1] > 0) || p[2] < p[0]) throw Wrong(grid);
        double n = Math.Floor((p[2] - p[0]) / p[1] + 1e-6);
        return n >= Most ? throw new LoadpullGridException(LoadpullDiagnostics.GridTooMany(grid, Most)) : [.. Enumerable.Range(0, (int)n + 1).Select(i => p[0] + i * p[1])];
    }

    private static double Number(string s, string grid) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : throw Wrong(grid);

    private static Complex Value(string s, string grid) => Literal().Match(s.Replace(" ", "")) is { Success: true } m
        ? new(Number(m.Groups[1].Value, grid), m.Groups[3].Success ? (m.Groups[2].Value == "-" ? -1 : 1) * Number(m.Groups[3].Value, grid) : 0) : throw Wrong(grid);

    private static LoadpullGridException Wrong(string grid) => new(LoadpullDiagnostics.GridMalformed(grid));
}
