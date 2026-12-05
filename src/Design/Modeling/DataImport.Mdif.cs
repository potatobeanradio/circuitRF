// The MDIF importer (brief PK-4, R-pk4-1): a multi-bias MDIF text file into NormalisedData, read by RfCore's MdifReader.
//
//   S-parameter sets   one point per network block. Its bias from the block's variables; its currents from the
//                      variables, or else from what the block's comments state (IDS= 12.3 mA) — a measured current is
//                      kept, not discarded. The matrices are the block read through TouchstoneIO, so the same numbers
//                      in a Touchstone set import to the same NormalisedData bit for bit. Point id: "<source>#<line>".
//   DC-IV sets         one point per row of every DC block. A quantity is read from the row's columns first, then the
//                      block's variables (the stepped bias), then the comments. Point id: "<source>#<line>:<row>".
//
// Where each quantity comes from is the import's Arrays map (quantity → variable, column or stated name); a quantity it
// does not name is found by its usual spellings (vgs/vg, vds/vd, id/ids, ig/igs), and the import says which it took. A
// diode's spellings are found too (va for vgs, vc for vds, ia for id): a Diode document reads the anode as the gate and
// the cathode as the drain (DiodeStep).
// Every block of the other kind, and every block the reader skipped, is reported in the import's notes.
// Voltages and currents are read in SI unless ArrayUnits names a unit; a stated quantity carries its own.

using System.Globalization;
using RfCore.Mdif;
using CircuitRF.Engine;

namespace CircuitRF.Design.Modeling;

public static partial class DataImport
{
    private static readonly Dictionary<string, string[]> MdifSpellings = new(StringComparer.Ordinal)
    {
        ["vgs"] = ["vgs", "vg", "va"], ["vds"] = ["vds", "vd", "vc"], ["id"] = ["id", "ids", "ia"], ["ig"] = ["ig", "igs"],
    };

    private static NormalisedData Mdif(CmcDataSet set, string dir, RunControl? rc, List<string> notes)
    {
        var im = set.Import;
        bool dcSet = set.Kind is DataSetKind.DcIv or DataSetKind.PulsedIv;
        var want = dcSet ? MdifBlockKind.Dc : MdifBlockKind.Network;
        var points = new List<BiasPoint>();
        var s = new List<System.Numerics.Complex>();
        double[]? freqs = null;
        double z0 = double.NaN;
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (string src in set.Sources)
        {
            rc?.ThrowIfCancellationRequested();
            string path = ResolveSource(dir, src);
            if (!File.Exists(path)) throw new DataImportException(src, "the file does not exist.");
            MdifFile file;
            try { file = MdifReader.ReadFile(path); }
            catch (Exception ex) when (ex is FormatException or IOException)
            { throw new DataImportException(src, $"it is not a readable MDIF file ({ex.Message})."); }

            notes.AddRange(file.SkippedSentences.Select(x => $"{src}, {x}"));
            notes.AddRange(file.Notes.Select(x => $"{src}, {x}"));
            int other = file.Blocks.Count(b => b.Kind != want);
            if (other > 0)
                notes.Add($"{src}: {other} {(dcSet ? "network" : "DC")} block(s) not read into a {set.Kind} set.");
            var blocks = file.Of(want).ToList();
            if (blocks.Count == 0)
                throw new DataImportException(src, $"it holds no {(dcSet ? "DC" : "network (ACDATA)")} block.");

            foreach (var b in blocks)
            {
                string where = $"{src}#{b.Line}";
                if (dcSet)
                {
                    for (int r = 0; r < b.Rows.Count; r++)
                    {
                        double Q(string q) => MdifValue(b, r, q, im, where, found);
                        double vgs = Q("vgs"), vds = Q("vds");
                        if (double.IsNaN(vgs) || double.IsNaN(vds))
                            throw new DataImportException(where, MdifMissing(b, double.IsNaN(vgs) ? "vgs" : "vds"));
                        points.Add(new BiasPoint($"{where}:{r + 1}", vgs, vds, Q("ig"), Q("id")) { AmbientC = Q("T") });
                    }
                }
                else
                {
                    double Q(string q) => MdifValue(b, -1, q, im, where, found);
                    double vgs = Q("vgs"), vds = Q("vds");
                    if (double.IsNaN(vgs) || double.IsNaN(vds))
                        throw new DataImportException(where, MdifMissing(b, double.IsNaN(vgs) ? "vgs" : "vds"));
                    RfCore.SNP snp;
                    try { snp = b.ToSnp(); }
                    catch (FormatException ex) { throw new DataImportException(where, $"its network data does not read ({ex.Message})."); }
                    if (snp.Type != RfCore.MatrixType.S) throw new DataImportException(where, $"it holds {snp.Type}-parameters; a data set reads S.");
                    if (snp.Ports != 2) throw new DataImportException(where, $"it is a {snp.Ports}-port; a FET's data is a 2-port.");
                    if (double.IsNaN(z0)) z0 = snp.Z0.Real;
                    else if (snp.Z0.Real != z0) throw new DataImportException(where, $"its Z0 is {G(snp.Z0.Real)} Ω and the set's first block {G(z0)} Ω.");
                    if (freqs is null) freqs = snp.Frequencies;
                    else if (!SameAxis(freqs, snp.Frequencies))
                        throw new DataImportException(where, "its frequencies differ from the set's first block; one data set shares one frequency axis.");
                    points.Add(new BiasPoint(where, vgs, vds, Q("ig"), Q("id")) { AmbientC = Q("T") });
                    foreach (var m in snp.Matrices)
                        for (int i = 0; i < 2; i++)
                            for (int j = 0; j < 2; j++)
                                s.Add(m[i, j]);
                }
            }
            rc?.TickStage();
        }
        if (found.Count > 0)
            notes.Add("read " + string.Join(", ", found.Select(kv => $"{kv.Key} from {kv.Value}")) + ".");
        return dcSet
            ? new NormalisedData { Points = points }
            : new NormalisedData { Points = points, Ports = 2, FrequenciesHz = freqs, S = [.. s], Z0 = z0 };
    }

    /// <summary>
    /// Quantity <paramref name="q"/> for row <paramref name="row"/> of <paramref name="b"/> (−1: the block as a whole): from
    /// the column, else the variable, else the stated quantity the map (or, unmapped, the usual spelling) names. NaN when
    /// none carries it. <paramref name="found"/> records the name each quantity was found under.
    /// </summary>
    private static double MdifValue(MdifBlock b, int row, string q, ImportSettings im, string where, IDictionary<string, string> found)
    {
        string[] names = im.Arrays?.GetValueOrDefault(q) is { } mapped ? [mapped]
                       : MdifSpellings.GetValueOrDefault(q) ?? [q];
        string? unit = im.ArrayUnits?.GetValueOrDefault(q);
        double Scaled(double v)
        {
            if (unit is null || double.IsNaN(v)) return v;
            if (q == "T") return unit.Trim() == "K" ? v - 273.15 : v;
            return v * (CmcFile.UnitScale(unit) ?? 1);
        }
        foreach (string name in names)
        {
            if (row >= 0 && b.ColumnIndex(name) is >= 0 and var c)
            {
                if (b.Columns[c].Type == MdifType.String) throw new DataImportException(where, $"column '{b.Columns[c].Name}' is text, not {q}.");
                found.TryAdd(q, $"column {b.Columns[c].Name}");
                return Scaled(b.Number(row, c));
            }
            if (b.Variable(name) is { } v)
            {
                if (v.Type == MdifType.String) throw new DataImportException(where, $"VAR {v.Name} is text, not {q}.");
                found.TryAdd(q, $"VAR {v.Name}");
                return Scaled(v.Value);
            }
            if (b.Stated.LastOrDefault(st => string.Equals(st.Name, name, StringComparison.OrdinalIgnoreCase)) is { } stated)
            {
                found.TryAdd(q, $"the comment's {stated.Name}");
                if (stated.Unit.Length == 0) return Scaled(stated.Value);
                return CmcFile.UnitScale(stated.Unit) is { } scale ? stated.Value * scale
                    : throw new DataImportException(where, $"'{stated.Name}= {G(stated.Value)} {stated.Unit}': '{stated.Unit}' is not a unit circuitRF knows.");
            }
        }
        return double.NaN;
    }

    private static string MdifMissing(MdifBlock b, string q)
    {
        var held = b.Variables.Select(v => $"VAR {v.Name}").Concat(b.Columns.Select(c => $"column {c.Name}")).ToList();
        return $"no variable or column gives {q}; it holds {(held.Count == 0 ? "none" : string.Join(", ", held))} — map one with --map <name>={q}.";
    }
}
