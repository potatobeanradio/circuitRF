// ================================================================
//  MdifReader.cs — multi-bias MDIF text
//
//  Brief PK-4, R-pk4-1. A measurement file that holds many bias points, each a block headed by the variables that
//  set its bias:
//
//      ! comment lines start with '!'
//      VAR VGS(real) = -0.4          ← name, optional (real|int|string) type, value
//      VAR VDS = 3
//      !IDS= 12.3 mA; IGS= -0.001 mA ← a stated measured quantity, kept (MdifBlock.Stated)
//      BEGIN ACDATA                  ← any case; ACDATA holds network data
//      # GHZ S MA R 50               ← a Touchstone option line
//      % F n11x n11y n21x n21y n12x n12y n22x n22y
//      1  0.981 -12.5  …
//      END
//
//      VAR vd(real)=3
//      Begin dciv                    ← a DC block: swept voltages and currents, one row per sweep point
//      %vg(real) id(real) ig(real)
//      -1.0  1.2E-06  -3.4E-08
//      End
//
//  A block closes at END, at the next BEGIN, at a VAR line, or at the end of the file. A VAR set holds for every block
//  after it until a variable is set again. A column's type suffix is honoured: a string column or variable is text,
//  never a number. A block of any other name is network data when its COLUMNS say so — a frequency, then one complex
//  S[i,j] column per element of a square matrix, as some measurement systems write a block named after the device:
//
//      BEGIN device
//      % freq(real) S[1,1](complex) S[1,2](complex) S[2,1](complex) S[2,2](complex)
//      2E+09  0.74896 -0.3143  0.25208 0.31064  …       ← each complex value is two numbers, real and imaginary
//
//  read with its own option line, or, with none, in hertz and real/imaginary against 50 Ω, and said so (MdifFile.Notes).
//  Any other block is SKIPPED and reported (MdifFile.Skipped), never read as network or DC data.
//
//  A network block is read through TouchstoneIO from its own option line and its own number tokens, put in Touchstone
//  order by the column names (n<i><j>x/y), so the same numbers in a Touchstone file and in an MDIF block give the same
//  matrices bit for bit.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using RfCore.Data;

namespace RfCore.Mdif
{
    /// <summary>A variable's or a column's declared type: <c>real</c> (also when no type is given), <c>int</c> or <c>string</c>.</summary>
    public enum MdifType { Real, Int, String }

    /// <summary>What a block holds: network parameters (<c>ACDATA</c>) or DC sweeps (<c>DCIV</c>, <c>DCDATA</c>, <c>DC</c>).</summary>
    public enum MdifBlockKind { Network, Dc }

    /// <summary>One <c>VAR</c>: its name, type and value — the number for a real or int, NaN for a string.</summary>
    public sealed record MdifVariable(string Name, MdifType Type, string Text)
    {
        public double Value => Type == MdifType.String ? double.NaN
            : double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
    }

    /// <summary>A quantity a comment states (<c>IDS= 12.3 mA</c>): its name, the number as written and its unit (may be empty).</summary>
    public sealed record MdifStated(string Name, double Value, string Unit)
    {
        /// <summary>The value in base SI for a current, a voltage or a power stated with a metric prefix (<c>mA</c>,
        /// <c>uA</c>, <c>mV</c>); the number as written when there is no unit; NaN for a unit that is none of those.</summary>
        public double Si => MdifReader.SiScale(Unit) is { } s ? Value * s : double.NaN;
    }

    /// <summary>One column of a block's <c>%</c> line.</summary>
    public sealed record MdifColumn(string Name, MdifType Type);

    /// <summary>One block, with the variables in force where it opened and the comments since the block before it.</summary>
    public sealed class MdifBlock
    {
        /// <summary>The kind as the file spells it (<c>ACDATA</c>, <c>dciv</c>).</summary>
        public required string KindText { get; init; }
        public required MdifBlockKind Kind { get; init; }
        /// <summary>The 1-based line its BEGIN is on.</summary>
        public required int Line { get; init; }
        public required IReadOnlyList<MdifVariable> Variables { get; init; }
        /// <summary>Comment lines since the previous block, and inside this one, without the <c>!</c>.</summary>
        public required IReadOnlyList<string> Comments { get; init; }
        /// <summary>Every <c>name = number [unit]</c> the comments state, in order.</summary>
        public required IReadOnlyList<MdifStated> Stated { get; init; }
        /// <summary>A network block's option line (<c># GHZ S MA R 50</c>); null for a DC block or when absent.</summary>
        public string? OptionLine { get; init; }
        public required IReadOnlyList<MdifColumn> Columns { get; init; }
        /// <summary>The data rows as their tokens, one array per row.</summary>
        public required IReadOnlyList<string[]> Rows { get; init; }

        public MdifVariable? Variable(string name) =>
            Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

        public int ColumnIndex(string name)
        {
            for (int i = 0; i < Columns.Count; i++)
                if (string.Equals(Columns[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>Row <paramref name="row"/>'s number in column <paramref name="col"/>; NaN for a string column or a token that is not a number.</summary>
        public double Number(int row, int col)
        {
            if (col < 0 || col >= Columns.Count || Columns[col].Type == MdifType.String) return double.NaN;
            var r = Rows[row];
            return col < r.Length && double.TryParse(r[col], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        }

        /// <summary>A short label of the variables: <c>VGS=-0.4, VDS=3</c>.</summary>
        public string BiasLabel => string.Join(", ", Variables.Select(v => $"{v.Name}={v.Text}"));

        /// <summary>
        /// A network block as an <see cref="SNP"/>: its option line and number tokens read by <see cref="TouchstoneIO"/>.
        /// The columns after the frequency are matched by name (<c>n11x n11y n21x …</c>, any order) and put in Touchstone
        /// order; columns not named that way are taken in Touchstone order as they stand.
        /// </summary>
        public SNP ToSnp()
        {
            if (Kind != MdifBlockKind.Network) throw new InvalidOperationException($"line {Line}: a {KindText} block holds no network data.");
            int values = Columns.Count - 1;
            int ports = (int)Math.Round(Math.Sqrt(values / 2.0));
            if (values < 2 || 2 * ports * ports != values)
                throw new FormatException($"line {Line}: {Columns.Count} columns are not a frequency and the two parts of an N×N matrix.");

            // Touchstone's element order: 11 21 12 22 for a 2-port, row by row otherwise.
            var order = new List<(int I, int J)>();
            if (ports == 2) order.AddRange([(1, 1), (2, 1), (1, 2), (2, 2)]);
            else for (int i = 1; i <= ports; i++) for (int j = 1; j <= ports; j++) order.Add((i, j));

            var idx = new int[2 * order.Count];
            bool byName = true;
            for (int k = 0; k < order.Count && byName; k++)
            {
                int x = ElementColumn(order[k].I, order[k].J, 'x'), y = ElementColumn(order[k].I, order[k].J, 'y');
                if (x < 0 || y < 0) byName = false;
                else { idx[2 * k] = x; idx[2 * k + 1] = y; }
            }
            if (!byName) for (int k = 0; k < idx.Length; k++) idx[k] = k + 1;

            var sb = new StringBuilder();
            sb.Append(OptionLine ?? "# GHZ S MA R 50").Append('\n');
            foreach (var r in Rows)
            {
                if (r.Length < Columns.Count) throw new FormatException($"line {Line}: a {KindText} row has {r.Length} values for {Columns.Count} columns.");
                sb.Append(r[0]);
                foreach (int c in idx) sb.Append(' ').Append(r[c]);
                sb.Append('\n');
            }
            return TouchstoneIO.Read(new StringReader(sb.ToString()), ports, readComments: false);
        }

        private int ElementColumn(int i, int j, char part)
        {
            string a = $"n{i}{j}{part}", b = $"s{i}{j}{part}";
            for (int c = 1; c < Columns.Count; c++)
                if (string.Equals(Columns[c].Name, a, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Columns[c].Name, b, StringComparison.OrdinalIgnoreCase)) return c;
            return -1;
        }
    }

    /// <summary>A block the reader did not read, and why.</summary>
    public sealed record MdifSkipped(int Line, string Kind, string Why);

    /// <summary>An MDIF file: its blocks in file order, and every block it skipped.</summary>
    public sealed class MdifFile
    {
        public required IReadOnlyList<MdifBlock> Blocks { get; init; }
        public required IReadOnlyList<MdifSkipped> Skipped { get; init; }
        /// <summary>How a block was read that the file did not name the kind of — one sentence each, for a caller to report.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];

        public IEnumerable<MdifBlock> Of(MdifBlockKind kind) => Blocks.Where(b => b.Kind == kind);

        /// <summary>One sentence per skipped block, for a caller to report.</summary>
        public IReadOnlyList<string> SkippedSentences =>
            [.. Skipped.Select(s => $"line {s.Line}: a '{s.Kind}' block was not read — {s.Why}")];

        /// <summary>
        /// The file as a DataSet the Data Display plots. Network blocks: <c>S</c> over {bias, freq, i, j} with <c>Z0</c>,
        /// each numeric variable and each stated quantity (base SI) over {bias}. DC blocks, in the group <c>DC</c>: each
        /// numeric column over {bias, the first column's values when every block sweeps the same ones, else row}, each
        /// numeric variable over {bias}. Refused when the network blocks differ in ports, frequencies or reference.
        /// </summary>
        public DataSet ToDataSet()
        {
            var ds = new DataSet();
            var net = Of(MdifBlockKind.Network).ToList();
            if (net.Count > 0)
            {
                var snps = net.Select(b => b.ToSnp()).ToList();
                var s0 = snps[0];
                for (int k = 1; k < snps.Count; k++)
                {
                    if (snps[k].Ports != s0.Ports) throw new FormatException($"line {net[k].Line}: a {snps[k].Ports}-port block after a {s0.Ports}-port one.");
                    if (!snps[k].Frequencies.SequenceEqual(s0.Frequencies)) throw new FormatException($"line {net[k].Line}: its frequencies differ from the first block's.");
                    if (snps[k].Z0 != s0.Z0) throw new FormatException($"line {net[k].Line}: its reference impedance differs from the first block's.");
                }
                int n = s0.Ports, nf = s0.FrequencyCount;
                var bias = BiasAxis(net);
                var ports = Enumerable.Range(1, n).Select(p => (double)p).ToArray();
                var s = new Complex[net.Count * nf * n * n];
                for (int b = 0; b < net.Count; b++)
                    for (int f = 0; f < nf; f++)
                        for (int i = 0; i < n; i++)
                            for (int j = 0; j < n; j++)
                                s[((b * nf + f) * n + i) * n + j] = snps[b].Matrices[f][i, j];
                ds.Add("S", new DataCube([bias, new Axis("freq", s0.Frequencies, "Hz"), new Axis("i", ports, "port"), new Axis("j", ports, "port")], s));
                ds.Add("Z0", DataSetBuilder.BuildZ0Cube([.. Enumerable.Repeat(s0.Z0, n)]));
                foreach (var (name, values) in PerBlock(net)) ds.Add(name, new DataCube([bias], values));
            }

            var dc = Of(MdifBlockKind.Dc).ToList();
            if (dc.Count > 0)
            {
                var bias = BiasAxis(dc);
                int rows = dc.Max(b => b.Rows.Count);
                var first = dc[0];
                bool shared = first.Columns.Count > 0 && dc.All(b => b.Rows.Count == rows && b.Columns.Count > 0
                    && string.Equals(b.Columns[0].Name, first.Columns[0].Name, StringComparison.OrdinalIgnoreCase)
                    && Enumerable.Range(0, rows).All(r => b.Number(r, 0).Equals(first.Number(r, 0))));
                var sweep = shared && Enumerable.Range(0, rows).All(r => double.IsFinite(first.Number(r, 0)))
                    ? new Axis(first.Columns[0].Name, [.. Enumerable.Range(0, rows).Select(r => first.Number(r, 0))])
                    : new Axis("row", [.. Enumerable.Range(0, rows).Select(r => (double)r)]);
                var names = dc.SelectMany(b => b.Columns.Where(c => c.Type != MdifType.String).Select(c => c.Name))
                              .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string name in names)
                {
                    var v = new double[dc.Count * rows];
                    Array.Fill(v, double.NaN);
                    for (int b = 0; b < dc.Count; b++)
                    {
                        int c = dc[b].ColumnIndex(name);
                        for (int r = 0; r < dc[b].Rows.Count && c >= 0; r++) v[b * rows + r] = dc[b].Number(r, c);
                    }
                    ds.AddToGroup("DC", name, new DataCube([bias, sweep], v));
                }
                foreach (var (name, values) in PerBlock(dc))
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) ds.AddToGroup("DC", name, new DataCube([bias], values));
            }
            if (net.Count == 0 && dc.Count == 0) throw new FormatException("the file holds no network or DC block.");
            return ds;
        }

        private static Axis BiasAxis(List<MdifBlock> blocks) =>
            new("bias", [.. Enumerable.Range(0, blocks.Count).Select(i => (double)i)], "", [.. blocks.Select(b => b.BiasLabel)]);

        /// <summary>Each numeric variable and each stated quantity (SI), one value per block, NaN where a block lacks it.</summary>
        private static IEnumerable<(string Name, double[] Values)> PerBlock(List<MdifBlock> blocks)
        {
            var seen = new List<string>();
            foreach (var b in blocks)
            {
                foreach (var v in b.Variables)
                    if (v.Type != MdifType.String && !seen.Contains(v.Name, StringComparer.OrdinalIgnoreCase)) seen.Add(v.Name);
                foreach (var st in b.Stated)
                    if (!seen.Contains(st.Name, StringComparer.OrdinalIgnoreCase)) seen.Add(st.Name);
            }
            foreach (string name in seen)
            {
                var values = blocks.Select(b => b.Variable(name) is { } v ? v.Value
                    : b.Stated.LastOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } st ? st.Si
                    : double.NaN).ToArray();
                if (values.Any(double.IsFinite)) yield return (name, values);
            }
        }
    }

    public static class MdifReader
    {
        /// <summary>The extensions an MDIF file carries, with the dot, lower case.</summary>
        public static readonly IReadOnlyList<string> Extensions = [".mdf", ".mdif"];

        public static bool IsMdifExtension(string? extension) =>
            extension is not null && Extensions.Contains(extension.ToLowerInvariant());

        public static MdifFile ReadFile(string path)
        {
            using var r = new StreamReader(path);
            return Read(r);
        }

        private static readonly string[] NetworkKinds = ["ACDATA"];
        private static readonly string[] DcKinds = ["DCIV", "DCDATA", "DC"];

        public static MdifFile Read(TextReader reader)
        {
            var vars = new List<MdifVariable>();
            var pendingComments = new List<string>();
            var blocks = new List<MdifBlock>();
            var skipped = new List<MdifSkipped>();
            var notes = new List<string>();
            bool unnamed = false;               // the block's name is neither kind: its columns decide
            List<string> rawColumns = new();

            // The open block, if any.
            string? kindText = null; int beginLine = 0; bool skipping = false, unnamedNetwork = false;
            string? option = null; List<MdifColumn>? columns = null; List<string[]> rows = new();
            List<string> comments = new();

            void Close()
            {
                if (kindText is null) return;
                if (!skipping && unnamed)
                {
                    if (columns is not null && ComplexNetwork(rawColumns, out var expanded))
                    {
                        notes.Add($"line {beginLine}: the '{kindText}' block was read as network data from its columns, a frequency and complex S" +
                                  (option is null ? "; it has no option line, so its frequency is in Hz and its reference 50 Ω." : "."));
                        option ??= "# HZ S RI R 50";
                        columns = expanded;
                        unnamedNetwork = true;
                    }
                    else
                    {
                        skipping = true;
                        skipped.Add(new MdifSkipped(beginLine, kindText,
                            "only network data (ACDATA, or a frequency and complex S columns) and DC data (DCIV, DCDATA, DC) are read."));
                    }
                }
                if (!skipping)
                {
                    var kind = unnamedNetwork || NetworkKinds.Contains(kindText.ToUpperInvariant()) ? MdifBlockKind.Network : MdifBlockKind.Dc;
                    if (columns is null)
                        skipped.Add(new MdifSkipped(beginLine, kindText, "it has no '%' line naming its columns."));
                    else
                        blocks.Add(new MdifBlock
                        {
                            KindText = kindText, Kind = kind, Line = beginLine, Variables = [.. vars],
                            Comments = [.. comments], Stated = [.. comments.SelectMany(ParseStated)],
                            OptionLine = kind == MdifBlockKind.Network ? option : null, Columns = columns, Rows = [.. rows],
                        });
                }
                kindText = null; skipping = false; option = null; columns = null; rows = new(); comments = new();
                unnamed = false; unnamedNetwork = false; rawColumns = new();
            }

            string? line; int ln = 0;
            while ((line = reader.ReadLine()) != null)
            {
                ln++;
                string t = line.Trim();
                if (t.Length == 0) continue;
                if (t[0] == '!')
                {
                    (kindText is null ? pendingComments : comments).Add(t[1..].Trim());
                    continue;
                }
                if (Keyword(t, "VAR"))
                {
                    Close();
                    var v = ParseVar(t[3..], ln);
                    int at = vars.FindIndex(x => string.Equals(x.Name, v.Name, StringComparison.OrdinalIgnoreCase));
                    if (at >= 0) vars[at] = v; else vars.Add(v);
                    continue;
                }
                if (Keyword(t, "BEGIN"))
                {
                    Close();
                    kindText = t[5..].Trim();
                    beginLine = ln;
                    comments = pendingComments;
                    pendingComments = new();
                    string upper = kindText.ToUpperInvariant();
                    unnamed = !NetworkKinds.Contains(upper) && !DcKinds.Contains(upper);
                    continue;
                }
                if (Keyword(t, "END"))
                {
                    Close();
                    continue;
                }
                if (kindText is null || skipping) continue;
                if (t[0] == '#') { option = t; continue; }
                if (t[0] == '%')
                {
                    rawColumns = [.. t[1..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
                    columns = [.. rawColumns.Select(c => ParseColumn(c, ln))];
                    continue;
                }
                int bang = t.IndexOf('!');
                string data = bang >= 0 ? t[..bang] : t;
                var tokens = data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0) rows.Add(tokens);
            }
            Close();
            return new MdifFile { Blocks = blocks, Skipped = skipped, Notes = notes };
        }

        private static readonly Regex SElement = new(@"^S[\[(]?(\d)[,_]?(\d)[\])]?\(complex\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Whether a block's '%' line is a frequency, then a complex S column per element of an N×N matrix; if so the columns
        /// as a network block names them, two per element (<c>n11x n11y …</c>), in the file's order.
        /// </summary>
        private static bool ComplexNetwork(IReadOnlyList<string> raw, out List<MdifColumn> expanded)
        {
            expanded = [];
            if (raw.Count < 2 || raw[0].IndexOf("freq", StringComparison.OrdinalIgnoreCase) < 0 && !raw[0].StartsWith("F(", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(raw[0], "F", StringComparison.OrdinalIgnoreCase)) return false;
            int n = (int)Math.Round(Math.Sqrt(raw.Count - 1));
            if (n * n != raw.Count - 1) return false;
            expanded.Add(new MdifColumn("F", MdifType.Real));
            foreach (string c in raw.Skip(1))
            {
                var m = SElement.Match(c);
                if (!m.Success) return false;
                expanded.Add(new MdifColumn($"n{m.Groups[1].Value}{m.Groups[2].Value}x", MdifType.Real));
                expanded.Add(new MdifColumn($"n{m.Groups[1].Value}{m.Groups[2].Value}y", MdifType.Real));
            }
            return true;
        }

        /// <summary>True when <paramref name="t"/> begins with the keyword, any case, followed by a space, a tab or nothing.</summary>
        private static bool Keyword(string t, string word) =>
            t.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (t.Length == word.Length || char.IsWhiteSpace(t[word.Length]));

        private static MdifVariable ParseVar(string body, int ln)
        {
            int eq = body.IndexOf('=');
            if (eq < 0) throw new FormatException($"line {ln}: a VAR line has no '='.");
            var (name, type) = NameAndType(body[..eq].Trim(), ln);
            string text = body[(eq + 1)..].Trim().Trim('"');
            return new MdifVariable(name, type, text);
        }

        private static MdifColumn ParseColumn(string token, int ln)
        {
            var (name, type) = NameAndType(token, ln);
            return new MdifColumn(name, type);
        }

        /// <summary><c>vg(real)</c> → (vg, Real); <c>vg</c> → (vg, Real); <c>name(string)</c> → (name, String).</summary>
        private static (string Name, MdifType Type) NameAndType(string s, int ln)
        {
            int open = s.IndexOf('(');
            if (open < 0) return (s, MdifType.Real);
            int close = s.IndexOf(')', open);
            string name = s[..open].Trim();
            string type = (close > open ? s[(open + 1)..close] : s[(open + 1)..]).Trim().ToLowerInvariant();
            return type switch
            {
                "real" or "double" or "complex" => (name, MdifType.Real),
                "int" or "integer" => (name, MdifType.Int),
                "string" => (name, MdifType.String),
                _ => throw new FormatException($"line {ln}: '{type}' is not a type (real, int or string)."),
            };
        }

        private static readonly Regex StatedPattern = new(
            @"([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)\s*([A-Za-zµ]*)",
            RegexOptions.CultureInvariant);

        /// <summary>Every <c>name = number [unit]</c> in one comment line.</summary>
        internal static IEnumerable<MdifStated> ParseStated(string comment)
        {
            foreach (Match m in StatedPattern.Matches(comment))
                if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    yield return new MdifStated(m.Groups[1].Value, v, m.Groups[3].Value);
        }

        /// <summary>The factor to base SI of a current, voltage or power unit with an optional metric prefix; 1 for no unit; null otherwise.</summary>
        internal static double? SiScale(string unit)
        {
            if (unit.Length == 0) return 1;
            char baseUnit = unit[^1];
            if (baseUnit is not ('A' or 'V' or 'W')) return null;
            return unit.Length switch
            {
                1 => 1,
                2 => unit[0] switch
                {
                    'k' => 1e3, 'm' => 1e-3, 'u' or 'µ' => 1e-6, 'n' => 1e-9, 'p' => 1e-12, 'f' => 1e-15,
                    _ => null,
                },
                _ => null,
            };
        }
    }
}
