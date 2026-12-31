using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>Reads the result a <c>simulate</c> host call stages: one NumPy structured record, a field per cube, and a
/// <c>__meta__</c> field whose JSON names each cube's axes and labels. Only what the extraction needs: a complex cube's
/// value by sweep point, row label and harmonic.</summary>
internal sealed partial class Npy
{
    private readonly byte[] _data;
    private readonly Dictionary<string, (string Dtype, int[] Shape, int Offset)> _fields = [];
    private readonly JsonObject _meta;

    public string File { get; }

    public Npy(string path)
    {
        File = path;
        _data = System.IO.File.ReadAllBytes(path);
        if (_data.Length < 10 || _data[0] != 0x93) throw new FormatException($"{Path.GetFileName(path)} is not a NumPy file.");
        int major = _data[6], hl, start;
        if (major == 1) { hl = BitConverter.ToUInt16(_data, 8); start = 10; }
        else { hl = (int)BitConverter.ToUInt32(_data, 8); start = 12; }
        string header = Encoding.ASCII.GetString(_data, start, hl);
        int off = start + hl;
        foreach (Match m in Field().Matches(header))
        {
            string name = m.Groups[1].Value, dtype = m.Groups[2].Value;
            int[] shape = m.Groups[3].Success && m.Groups[3].Value.Trim().Length > 0
                ? [.. m.Groups[3].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse)]
                : [];
            _fields[name] = (dtype, shape, off);
            off += Size(dtype) * shape.Aggregate(1, (a, b) => a * b);
        }
        var (_, _, mo) = _fields["__meta__"];
        string meta = Encoding.UTF8.GetString(_data, mo, Size(_fields["__meta__"].Dtype)).TrimEnd('\0');
        _meta = JsonNode.Parse(meta)!.AsObject();
    }

    private static int Size(string dtype) => dtype switch
    {
        "<c16" => 16, "<f8" or "<i8" => 8, "<i4" => 4,
        _ when dtype.StartsWith("|S", StringComparison.Ordinal) => int.Parse(dtype[2..]),
        _ => throw new FormatException($"Unexpected field type {dtype}."),
    };

    /// <summary>The number of sweep points of <paramref name="cube"/> (its first axis).</summary>
    public int Points(string cube) => Of(cube).Shape[0];

    /// <summary>A complex curve over one axis as a result circuitRF plots, on a Smith chart where it is a reflection.</summary>
    public static void WriteComplex(string path, string axis, string unit, double[] x, string name, Complex[] y)
        => Write(path, axis, unit, x, "Complex", "<c16", [(name, [.. y.SelectMany(v => (double[])[v.Real, v.Imaginary])])]);

    /// <summary>A complex cube [point, row, harmonic] at one point, the row named <paramref name="label"/>; under more than one sweep the points count
    /// through all of them, the last fastest.</summary>
    public Complex At(string cube, int point, string label, int harmonic)
    {
        if (!_fields.TryGetValue(cube, out var f)) throw new FormatException($"The result has no {cube}.");
        var axes = _meta[cube]!["axes"]!.AsArray();
        var labels = axes[^2]!["labels"]!.AsArray().Select(l => (string?)l).ToList();
        int row = labels.FindIndex(l => string.Equals(l, label, StringComparison.OrdinalIgnoreCase));
        if (row < 0) throw new FormatException($"{label} is not in {cube}.");
        int nr = f.Shape[^2], nh = f.Shape[^1];
        int o = f.Offset + 16 * ((point * nr + row) * nh + harmonic);
        return new Complex(BitConverter.ToDouble(_data, o), BitConverter.ToDouble(_data, o + 8));
    }

    private (string Dtype, int[] Shape, int Offset) Of(string cube) => _fields.TryGetValue(cube, out var f) ? f : throw new FormatException($"{Path.GetFileName(File)} has no {cube}.");

    /// <summary>Whether the result has <paramref name="cube"/>.</summary>
    public bool Has(string cube) => _fields.ContainsKey(cube);

    /// <summary>A real cube's values, flattened in row-major order, with its shape.</summary>
    public (double[] Values, int[] Shape) Reals(string cube)
    {
        var f = Of(cube);
        int n = f.Shape.Aggregate(1, (a, b) => a * b);
        var v = new double[n];
        for (int i = 0; i < n; i++) v[i] = BitConverter.ToDouble(_data, f.Offset + 8 * i);
        return (v, f.Shape);
    }

    /// <summary>A complex cube's values, flattened in row-major order.</summary>
    public Complex[] Complexes(string cube)
    {
        var f = Of(cube);
        int n = f.Shape.Aggregate(1, (a, b) => a * b);
        var v = new Complex[n];
        for (int i = 0; i < n; i++) v[i] = new Complex(BitConverter.ToDouble(_data, f.Offset + 16 * i), BitConverter.ToDouble(_data, f.Offset + 16 * i + 8));
        return v;
    }

    /// <summary>The one frequency a cube is at, Hz, where its axes say it and there is one; null otherwise.</summary>
    public double? Frequency(string cube)
        => _meta[cube]?["axes"] is JsonArray axes && axes.FirstOrDefault(a => ((string?)a?["name"] ?? "").StartsWith("freq", StringComparison.OrdinalIgnoreCase) || (string?)a?["name"] == "RFfreq")?["values"] is JsonArray { Count: 1 } v ? (double?)v[0] : null;

    /// <summary>An S cube [freq, i, j] as one matrix per frequency, with its frequencies (empty when the meta has none).</summary>
    public (double[] F, List<Complex[,]> S) SMatrix(string cube, int ports)
    {
        var v = Complexes(cube);
        int nf = v.Length / (ports * ports);
        var list = new List<Complex[,]>();
        for (int k = 0; k < nf; k++)
        {
            var m = new Complex[ports, ports];
            for (int i = 0; i < ports; i++)
                for (int j = 0; j < ports; j++) m[i, j] = v[(k * ports + i) * ports + j];
            list.Add(m);
        }
        double[] f = _meta[cube]?["axes"]?[0]?["values"] is JsonArray fa ? [.. fa.Select(x => (double)x!)] : [];
        return (f, list);
    }

    /// <summary>The values along a cube's last axis.</summary>
    public double[] Last(string cube) => [.. _meta[cube]!["axes"]!.AsArray()[^1]!["values"]!.AsArray().Select(v => (double)v!)];

    /// <summary>The names along the axis before a cube's last.</summary>
    public string[] Rows(string cube) => [.. _meta[cube]!["axes"]!.AsArray()[^2]!["labels"]!.AsArray().Select(l => (string)l!)];

    /// <summary>The names along a cube's last axis.</summary>
    public string[] Labels(string cube) => [.. _meta[cube]!["axes"]!.AsArray()[^1]!["labels"]!.AsArray().Select(l => (string)l!)];

    /// <summary>Curves over one axis as a result circuitRF plots: a real cube each, all on <paramref name="axis"/>.</summary>
    public static void Write(string path, string axis, string unit, double[] x, params (string Name, double[] Y)[] curves) => Write(path, axis, unit, x, "Real", "<f8", curves);

    private static void Write(string path, string axis, string unit, double[] x, string kind, string dtype, (string Name, double[] Y)[] curves)
    {
        var meta = new JsonObject { ["format_version"] = 2 };
        foreach (var (name, _) in curves)
            meta[name] = new JsonObject { ["group"] = "", ["cube"] = name, ["kind"] = kind, ["axes"] = new JsonArray(new JsonObject { ["name"] = axis, ["unit"] = unit, ["values"] = new JsonArray([.. x.Select(v => (JsonNode)v)]) }) };
        byte[] text = Encoding.UTF8.GetBytes(meta.ToJsonString());
        string header = "{'descr': [" + string.Concat(curves.Select(c => $"('{c.Name}', '{dtype}', ({x.Length},)), ")) + $"('__meta__', '|S{text.Length}')], 'fortran_order': False, 'shape': (1,), }}";
        header = header.PadRight((header.Length + 11 + 63) / 64 * 64 - 11) + "\n";
        using var o = new BinaryWriter(System.IO.File.Create(path));
        o.Write([0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0]);
        o.Write((ushort)header.Length);
        o.Write(Encoding.ASCII.GetBytes(header));
        foreach (var (_, y) in curves) foreach (double v in y) o.Write(v);
        o.Write(text);
    }

    /// <summary>The cube names.</summary>
    public IReadOnlyCollection<string> Names => _fields.Keys.Where(k => k != "__meta__").ToList();

    [GeneratedRegex(@"\('([^']+)',\s*'([^']+)'(?:,\s*\(([^)]*)\))?\)")]
    private static partial Regex Field();
}
