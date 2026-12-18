// ================================================================
//  DpdModel.cs  —  a fitted linear-in-parameters model: spec + coefficients
//
//  Fit: rows n = [start, start+count) of Φ(x_in) against d(n), by
//  DpdSolve (LS or ridge). Apply: Φ(x) c over a whole record. The same
//  object is the PA (forward) model and the predistorter (inverse).
//  Save / load: JSON with the spec and the coefficients (re, im).
// ================================================================

using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RfCore.Dpd
{
    public sealed class DpdModel
    {
        public DpdModelSpec Spec { get; }
        public DpdBasis Basis { get; }
        public Complex[] Coeffs { get; private set; }
        /// <summary>The last fit's solver readout (λ, cond Φ, ‖c‖, fit NMSE); null before a fit.</summary>
        public DpdSolveResult? LastFit { get; private set; }

        public DpdModel(DpdModelSpec spec)
        {
            Spec = spec;
            Basis = new DpdBasis(spec);
            Coeffs = Identity(Basis);
        }

        /// <summary>The coefficients of the identity map: 1 on the linear, zero-delay term, zero elsewhere.</summary>
        public static Complex[] Identity(DpdBasis basis)
        {
            var c = new Complex[basis.Count];
            if (basis.IdentityIndex >= 0) c[basis.IdentityIndex] = Complex.One;
            return c;
        }

        public int CoeffCount => Basis.Count;
        public int FlopsPerSample => Basis.FlopsPerSample;

        public Complex[] Apply(ReadOnlySpan<Complex> x, bool periodic) => Basis.Apply(x, Coeffs, periodic);

        /// <summary>Fits Φ(x_in) c ≈ d over <paramref name="count"/> rows from <paramref name="start"/>; start defaults to
        /// the model's memory span so a non-periodic record's zero edge never enters the fit.</summary>
        public DpdSolveResult Fit(ReadOnlySpan<Complex> xIn, ReadOnlySpan<Complex> d, DpdSolveOptions? options = null,
                                  int start = -1, int count = -1, bool periodic = false,
                                  Func<Complex[], Complex[]>? columnFilter = null)
        {
            if (xIn.Length != d.Length) throw new ArgumentException("input and target records must have the same length");
            if (start < 0) start = periodic ? 0 : Basis.MaxLag;
            if (count < 0) count = xIn.Length - start - (periodic ? 0 : Basis.MaxLead);
            if (start + count > xIn.Length) throw new ArgumentException("the training rows run past the record");
            Complex[][] cols;
            if (columnFilter is null) cols = Basis.Columns(xIn, start, count, periodic);
            else
            {
                // band-limited basis (D14): each column over the whole periodic record, filtered, then the training rows
                if (!periodic) throw new ArgumentException("a band-limited fit needs a periodic record");
                var full = Basis.Columns(xIn, 0, xIn.Length, true);
                cols = new Complex[full.Length][];
                for (int j = 0; j < full.Length; j++) cols[j] = columnFilter(full[j]).AsSpan(start, count).ToArray();
            }
            var res = DpdSolve.Solve(cols, d.Slice(start, count), options);
            Coeffs = res.Coeffs;
            LastFit = res;
            return res;
        }

        public void SetCoeffs(ReadOnlySpan<Complex> c)
        {
            if (c.Length != Basis.Count) throw new ArgumentException($"the model has {Basis.Count} terms, not {c.Length}");
            Coeffs = c.ToArray();
        }

        // ── JSON ─────────────────────────────────────────────────────────────

        private sealed record Dto(DpdModelSpec Spec, double[] Re, double[] Im);
        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public string ToJson() => JsonSerializer.Serialize(new Dto(Spec, [.. Coeffs.Select(c => c.Real)], [.. Coeffs.Select(c => c.Imaginary)]), Json);

        public static DpdModel FromJson(string json)
        {
            var dto = JsonSerializer.Deserialize<Dto>(json, Json) ?? throw new FormatException("not a DPD model file");
            var m = new DpdModel(dto.Spec);
            if (dto.Re.Length != m.CoeffCount || dto.Im.Length != m.CoeffCount)
                throw new FormatException($"the file holds {dto.Re.Length} coefficients for a model of {m.CoeffCount} terms");
            m.Coeffs = [.. dto.Re.Zip(dto.Im, (r, i) => new Complex(r, i))];
            return m;
        }
    }
}
