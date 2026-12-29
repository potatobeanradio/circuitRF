using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Core.Design;
using CircuitRF.Design.Plugins;
using RfCore.Data;

namespace CircuitRF.Ui.Schematic;

/// <summary>
/// View ▸ Show DC Operating Point: a finished run's DC result as text on the schematic. Framework-free.
///
/// <para>Reads only what the run already stored (<c>DcResultPacker</c>'s cubes): <c>V</c> on the <c>node</c> axis —
/// written at one pin of each net — <c>I</c> on the <c>branch</c> axis beside each current probe, and <c>OP</c> on the
/// <c>opvar</c> axis beside each compact-model device, keyed <c>&lt;instance&gt;.&lt;variable&gt;</c>. A swept DC,
/// HB and transient keep no single operating point of this shape, so they give none. The nets come from the
/// extraction the run used (<see cref="NetExtractor.PinNet"/>), so a label sits where the run bound that net.</para>
/// </summary>
public static class DcOperatingPoint
{
    private const double Gap  = 30;   // world units off the pin, so the text clears the pin dot
    private const double Step = 80;   // one text line
    private const double Repeat = 300; // a label's width, about: a repeat of it nearer than this is left out

    // ponytail: a fixed list of the variables worth a glance; a model declaring tens more keeps them in the Data Display.
    private static readonly HashSet<string> Shown = new(StringComparer.OrdinalIgnoreCase)
    {
        "ic", "ib", "ie", "id", "ids", "ig", "vbe", "vce", "vbc", "vgs", "vds", "vbs", "vth",
        "gm", "gds", "go", "region", "p", "pd", "pdiss",
    };

    /// <summary>The labels for the first single-point DC result among <paramref name="results"/>, or null when the
    /// run produced none.</summary>
    public static IReadOnlyList<DcOpLabel>? Build(IReadOnlyList<NetExtractor.PinNet> pins, IEnumerable<AnalysisResult> results)
        => SinglePoint(results) is { } dc ? Build(pins, dc, "", n => n) : null;

    /// <summary>The first single-point DC result among <paramref name="results"/>, or null.</summary>
    internal static DataSet? SinglePoint(IEnumerable<AnalysisResult> results) => results.Select(r => r.Data).FirstOrDefault(d =>
        d.Contains("V") && d["V"] is { Rank: 1 } v && v.Axes[0].Name == "node" && v.Axes[0].Labels is not null);

    /// <summary>
    /// The labels for the cell reached through the instances named by <paramref name="path"/>, outermost first (empty: the
    /// bench itself). Null when the run did not descend that way: an instance it left out, or a cell that is no schematic.
    /// </summary>
    internal static IReadOnlyList<DcOpLabel>? Build(NetExtractor.ExtractionResult run, DataSet dc, IReadOnlyList<string> path)
    {
        if (path.Count == 0) return Build(run.PinNets, dc, "", n => n);

        // The elaborator's own naming: a port takes the parent's net, any other net the instance path in front of its name.
        IReadOnlyList<Instance> instances = run.TestBench.Instances;
        Func<string, string> resolve = n => n;
        string prefix = "";
        Cell? cell = null;
        foreach (string name in path)
        {
            if (instances.FirstOrDefault(i => i.InstanceName == name) is not { } inst || run.Library.Find(inst.Reference) is not { } c) return null;
            var ports = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < Math.Min(c.Ports.Count, inst.NetBindings.Count); i++) ports[c.Ports[i]] = resolve(inst.NetBindings[i]);
            string inside = prefix += name + ".";
            resolve = n => n == "0" ? "0" : ports.TryGetValue(n, out var net) ? net : inside + n;
            (cell, instances) = (c, c.Instances);
        }
        return run.CellPinNets.TryGetValue(cell!.Name, out var pins) ? Build(pins, dc, prefix, resolve) : null;
    }

    private static List<DcOpLabel> Build(IReadOnlyList<NetExtractor.PinNet> pins, DataSet dc, string prefix, Func<string, string> resolve)
    {
        var labels = new List<DcOpLabel>();

        // Node voltages, one per net, at the first pin on it. Ground needs no label; a cell's port the parent grounds gets
        // one, because nothing drawn in the cell says so.
        var volts = Values(dc["V"]);
        volts["0"] = 0;
        // Two nets at one voltage whose first pins are close (the two sides of a current probe) would print the same text
        // over itself, so the second is left out: the reading is the same.
        foreach (var pin in pins.GroupBy(p => p.Net).Select(g => g.First()))
            if (pin.Net != "0" && volts.TryGetValue(resolve(pin.Net), out double v))
            {
                var label = new DcOpLabel(pin.X + Gap, pin.Y - Gap, PluginValueFormat.Number(v, "V"));
                if (!labels.Any(l => l.Text == label.Text && Math.Abs(l.X - label.X) < Repeat && Math.Abs(l.Y - label.Y) < Step))
                    labels.Add(label);
            }

        // Per part: a probe's current, then its operating-point variables, stacked beside the part's pins.
        var lines = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (dc.Contains("I") && dc["I"] is { Rank: 1 } ic && ic.Axes[0].Name == "branch")
            foreach (var (name, i) in Values(ic))
                Line(name, PluginValueFormat.Number(i, "A"));
        if (dc.Contains("OP") && dc["OP"] is { Rank: 1 } op)
            foreach (var (key, x) in Values(op))
            {
                int dot = key.LastIndexOf('.');
                if (dot <= 0 || !Shown.Contains(key[(dot + 1)..])) continue;
                string name = key[(dot + 1)..];
                Line(key[..dot], $"{name} = {PluginValueFormat.Number(x, UnitOf(name))}");
            }

        foreach (var part in pins.GroupBy(p => p.Instance))
        {
            if (!lines.TryGetValue(prefix + part.Key, out var text)) continue;
            // A line below the pins: the net voltage written up and right of a pin then never shares its row.
            double x = part.Max(p => p.X) + Gap, y = part.Average(p => p.Y) + Step;
            for (int k = 0; k < text.Count; k++)
                labels.Add(new DcOpLabel(x, y + k * Step, text[k]));
        }
        return labels;

        void Line(string instance, string text)
        {
            if (!lines.TryGetValue(instance, out var l)) lines[instance] = l = [];
            l.Add(text);
        }
    }

    private static Dictionary<string, double> Values(DataCube cube)
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        var names = cube.Axes[0].Labels!;
        var vals  = cube.RealValues;
        for (int k = 0; k < names.Length; k++) d.TryAdd(names[k], vals[k]);
        return d;
    }

    // ponytail: the run stores no unit per operating-point variable; the first letter's convention covers the shown list.
    private static string? UnitOf(string name) => char.ToLowerInvariant(name[0]) switch
    {
        'i' => "A", 'v' => "V", 'g' => "S", 'p' => "W", _ => null,
    };
}

/// <summary>A run's single-point DC result with the extraction it was made from. It belongs to the TAB whose test bench was
/// run, never to a cell's session: the session is shared by every tab and every instance showing that cell.</summary>
/// <param name="Extraction">Null for a run whose drawing is not at hand (one collected from another computer): no labels.</param>
/// <param name="Taken">When the extraction was taken, as a <see cref="System.Diagnostics.Stopwatch"/> time stamp.</param>
public sealed record DcOpRun(NetExtractor.ExtractionResult? Extraction, DataSet Data, long Taken)
{
    /// <summary>The run's DC result, or null when it has no single-point one.</summary>
    public static DcOpRun? Of(NetExtractor.ExtractionResult? extraction, IEnumerable<AnalysisResult> results, long taken)
        => DcOperatingPoint.SinglePoint(results) is { } dc ? new(extraction, dc, taken) : null;

    /// <summary>The labels of the schematic reached through <paramref name="path"/>'s instances; null when it has none.</summary>
    public IReadOnlyList<DcOpLabel>? LabelsAt(IReadOnlyList<string> path) => Extraction is null ? null : DcOperatingPoint.Build(Extraction, Data, path);
}

/// <summary>What a schematic canvas writes for View ▸ Show DC Operating Point; <paramref name="Stale"/> draws it greyed.</summary>
public sealed record DcOpText(IReadOnlyList<DcOpLabel> Labels, bool Stale);
