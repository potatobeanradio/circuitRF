// ================================================================
//  SatwaveReader.cs — .satwave single-load drive-up reader
//
//  Brief LPW, R-lpw-5. A .satwave is one load's drive-up in .lpcwave's
//  columns: a "!" header naming the frequency, the characteristic
//  impedances and the source and load terminations, a "! TITLES:" line
//  naming the columns, then one row per drive — every column on every
//  row (no Point/Gamma/Phase, no "#" grid lines).
//
//      ! Frequency: 29 GHz
//      ! Char.Impedances = Source: 50 + 0j Ohm   Load: 50 + 0j Ohm
//      ! Load Impedances (Polar) = F0: 0.542<117.5(deg)
//      ! Source Impedances (Polar) = F0: 0.320<-179.6(deg)
//      ! TITLES:  Psource[dBm]  PinWaves[dBm]  …  A1reF0 … B2imF0 …
//
//  It reads as a one-point loadpull through LpcwaveReader.BuildBlock —
//  the same column handling, wave derivation and assembly, not a copy.
//
//  Brief PK-4: the scalar power sweep (.sat) has this header and no
//  wave columns — Pin, Pout, Gain, PAEff, OutEff as measured, which the
//  dialect maps. Both forms keep what the header states at every
//  harmonic: "Load/Source Impedances (Polar) = F0: … F1: …", with
//  "Load/Source Frequencies = F0: 10 GHz F1: 20 GHz" saying which
//  harmonic each Fk is (Fk = (k+1)·f0 when unstated). A harmonic load
//  is GammaLoad_<n>f0 unless the waves measured it; a harmonic source
//  is ZSource_<n>f0. The header lines, the reference plane among them,
//  are kept as the DataSet's provenance.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.RegularExpressions;
using RfCore.Data;

namespace RfCore.Loadpull
{
    public static class SatwaveReader
    {
        public static DataSet Read(string path)
        {
            using var reader = new StreamReader(path);
            return Assemble(new List<Parsed> { Parse(reader, Path.GetFileName(path)) });
        }

        public static DataSet Read(TextReader reader) => Assemble(new List<Parsed> { Parse(reader, ".satwave") });

        /// <summary>
        /// Several one-load files as one loadpull, one grid point per file in the order given (brief PK-4: a folder of power
        /// sweeps is a set of loads). They must share their columns, frequency and reference plane; the source termination
        /// and the reference impedances are the first file's.
        /// </summary>
        public static DataSet ReadLoads(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0) throw new FormatException("no file is named.");
            var parsed = new List<Parsed>();
            foreach (var p in paths)
            {
                using var r = new StreamReader(p);
                parsed.Add(Parse(r, Path.GetFileName(p)));
            }
            return Assemble(parsed);
        }

        /// <summary>One file: its lines, columns, f0 load, drive rows and frequency, and what its header states.</summary>
        private sealed record Parsed(string Name, List<string> Lines, string[] Titles, Complex Load, List<double[]> Rows, double FreqGhz,
                                     List<string> Provenance, Dictionary<int, Complex> Loads, double[]? LoadF,
                                     Dictionary<int, Complex> Sources, double[]? SourceF, string? Plane);

        private static Parsed Parse(TextReader reader, string name)
        {
            var lines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null) lines.Add(line);

            double freqGhz = 0;
            Complex? load = null;
            string[]? titles = null;
            var rows = new List<double[]>();
            var provenance = new List<string>();
            var loads = new Dictionary<int, Complex>();
            var sources = new Dictionary<int, Complex>();
            double[]? loadF = null, sourceF = null;
            string? plane = null;
            foreach (var l in lines)
            {
                var t = l.Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith('!'))
                {
                    var body = t.TrimStart('!').Trim();
                    if (body.StartsWith("TITLES:", StringComparison.OrdinalIgnoreCase))
                    {
                        titles = body["TITLES:".Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        continue;
                    }
                    if (titles is null && body.TrimStart('-').Length > 0) provenance.Add(body);
                    if (body.StartsWith("Frequency", StringComparison.OrdinalIgnoreCase))
                        freqGhz = ParseGhz(body);
                    else if (body.StartsWith("Load Impedances (Polar)", StringComparison.OrdinalIgnoreCase))
                    {
                        load = LpcwaveReader.ParsePolarF0(body);
                        loads = PolarByIndex(body);
                    }
                    else if (body.StartsWith("Source Impedances (Polar)", StringComparison.OrdinalIgnoreCase)) sources = PolarByIndex(body);
                    else if (body.StartsWith("Load Frequencies", StringComparison.OrdinalIgnoreCase)) loadF = FrequenciesByIndex(body);
                    else if (body.StartsWith("Source Frequencies", StringComparison.OrdinalIgnoreCase)) sourceF = FrequenciesByIndex(body);
                    else if (body.StartsWith("Reference Plane", StringComparison.OrdinalIgnoreCase) && body.IndexOfAny(new[] { '=', ':' }) is int k and > 0)
                        plane = body[(k + 1)..].Trim();
                    continue;
                }
                // brief-pk-7: the same sweep written as an MDIF block — "BEGIN powersweep", a "%" column line, "END".
                if (t.StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase) || t.Equals("END", StringComparison.OrdinalIgnoreCase)) continue;
                if (t.StartsWith('%'))
                {
                    if (titles is null) titles = Array.ConvertAll(t[1..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), MdifColumnTitle);
                    continue;
                }
                if (titles is null) continue;
                var parts = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var row = new double[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    row[i] = double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
                rows.Add(row);
            }

            if (titles is null) throw new FormatException($"{name}: no column line ('! TITLES:', or '%' in a BEGIN block).");
            if (load is null) throw new FormatException($"{name}: no '! Load Impedances (Polar)' line, so the load is not known.");
            if (rows.Count == 0) throw new FormatException($"{name}: no data rows.");
            return new Parsed(name, lines, titles, load.Value, rows, freqGhz, provenance, loads, loadF, sources, sourceF, plane);
        }

        private static DataSet Assemble(List<Parsed> files)
        {
            var first = files[0];
            foreach (var f in files)
            {
                if (!f.Titles.AsSpan().SequenceEqual(first.Titles))
                    throw new FormatException($"{f.Name}: its columns differ from {first.Name}'s; a set of loads shares one set of columns.");
                if (f.FreqGhz != first.FreqGhz)
                    throw new FormatException($"{f.Name}: it is at {f.FreqGhz:G6} GHz and {first.Name} at {first.FreqGhz:G6} GHz; a set of loads is at one frequency.");
                if (!string.Equals(f.Plane, first.Plane, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException($"{f.Name}: its reference plane is '{f.Plane}' and {first.Name}'s '{first.Plane}'; a set of loads shares one plane.");
            }

            var header = LpcwaveReader.ReadHeader(first.Lines);
            var block = LpcwaveReader.BuildBlock(first.Titles, files.ConvertAll(f => LoadpullWaves.To50(f.Load, header.Z0Load)),
                                                 files.ConvertAll(f => f.Rows), first.FreqGhz, isLoadpull: true, fixedLoadZ: null, header);

            // The load each header states above f0, per load (NaN where a file states none); a harmonic the waves measured stands.
            var stated = new Dictionary<string, Complex[]>(StringComparer.Ordinal);
            for (int gi = 0; gi < files.Count; gi++)
                foreach (var (k, g) in files[gi].Loads)
                    if (Harmonic(k, files[gi].LoadF, first.FreqGhz) is int n and >= 2)
                    {
                        string name = LoadpullWaves.HarmonicGammaName(n);
                        if (block.LoadComplex.ContainsKey(name)) continue;
                        if (!stated.TryGetValue(name, out var arr))
                        {
                            stated[name] = arr = new Complex[files.Count];
                            Array.Fill(arr, new Complex(double.NaN, double.NaN));
                        }
                        arr[gi] = LoadpullWaves.To50(g, header.Z0Load);
                    }
            foreach (var (name, arr) in stated) block.LoadComplex[name] = arr;

            var ds = LpcwaveReader.Assemble(new List<LpcwaveReader.FreqBlock> { block }, first.Provenance);
            var fa = new Axis("freq", new[] { first.FreqGhz * 1e9 }, "Hz");
            foreach (var (k, g) in first.Sources)
                if (Harmonic(k, first.SourceF, first.FreqGhz) is int n and >= 2)
                    ds.Add(LoadpullWaves.HarmonicSourceZName(n), new DataCube(new[] { fa }, new[] { header.Z0Source * (1 + g) / (1 - g) }));
            return ds;
        }

        private static readonly Regex MdifUnitSuffix = new(@"^(.*)_(dBm|dB|V|mV|A|mA|uA|W|mW|deg|GHz|MHz|Hz)$", RegexOptions.CultureInvariant);

        /// <summary>
        /// An MDIF column name as the TITLES dialect spells it: the type suffix dropped (<c>Pout_dBm(real)</c> → <c>Pout[dBm]</c>),
        /// a trailing <c>_unit</c> written <c>[unit]</c>, and an efficiency, which MDIF writes with no unit, in percent.
        /// </summary>
        internal static string MdifColumnTitle(string column)
        {
            string c = Regex.Replace(column, @"\((real|int|integer|string|complex)\)$", "", RegexOptions.IgnoreCase);
            if (c is "PAEff" or "OutEff" or "DrainEff") return c + "[%]";
            var m = MdifUnitSuffix.Match(c);
            return m.Success ? $"{m.Groups[1].Value}[{m.Groups[2].Value}]" : c;
        }

        private static readonly Regex PolarEntry = new(@"F(\d+)\s*:\s*([-+0-9.eE]+)\s*[<,]\s*([-+0-9.eE]+)\s*\(deg\)",
                                                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FrequencyEntry = new(@"F(\d+)\s*:\s*([-+0-9.eE]+)\s*(GHz|MHz|kHz|Hz)?",
                                                           RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"… = F0: 0.500&lt;40.0(deg)  F1: 0.600&lt;-170.0(deg)" → {0: Γ0, 1: Γ1}.</summary>
        private static Dictionary<int, Complex> PolarByIndex(string body)
        {
            var map = new Dictionary<int, Complex>();
            foreach (Match m in PolarEntry.Matches(body))
                if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double mag)
                    && double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg))
                    map[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = Complex.FromPolarCoordinates(mag, deg * Math.PI / 180.0);
            return map;
        }

        /// <summary>"… = F0: 10 GHz   F1: 20 GHz" → [10, 20] in GHz, by index; NaN where an index is not stated.</summary>
        private static double[] FrequenciesByIndex(string body)
        {
            var found = new SortedDictionary<int, double>();
            foreach (Match m in FrequencyEntry.Matches(body))
                if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    found[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = m.Groups[3].Value.ToUpperInvariant() switch
                    { "HZ" => v / 1e9, "KHZ" => v / 1e6, "MHZ" => v / 1e3, _ => v };
            int count = 0;
            foreach (var k in found.Keys) count = Math.Max(count, k + 1);
            var f = new double[count];
            Array.Fill(f, double.NaN);
            foreach (var (k, v) in found) f[k] = v;
            return f;
        }

        /// <summary>Which harmonic Fk is: its stated frequency over f0 when that is a whole number, k + 1 when it is not
        /// stated, else null (not a harmonic of f0, so not a harmonic termination).</summary>
        private static int? Harmonic(int k, double[]? freqs, double f0Ghz)
        {
            if (freqs is null || k >= freqs.Length || double.IsNaN(freqs[k]) || !(f0Ghz > 0)) return k + 1;
            double r = freqs[k] / f0Ghz;
            int n = (int)Math.Round(r);
            return n >= 1 && Math.Abs(r - n) < 1e-6 * n ? n : null;
        }

        /// <summary>"Frequency: 29 GHz" / "Frequency = 29 GHz" → 29; a unit other than GHz is scaled.</summary>
        private static double ParseGhz(string body)
        {
            int sep = body.IndexOfAny(new[] { ':', '=' });
            if (sep < 0) return 0;
            var tokens = body[(sep + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || !double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return 0;
            string unit = tokens.Length > 1 ? tokens[1].ToUpperInvariant() : "GHZ";
            return unit switch { "HZ" => v / 1e9, "KHZ" => v / 1e6, "MHZ" => v / 1e3, _ => v };
        }
    }
}
