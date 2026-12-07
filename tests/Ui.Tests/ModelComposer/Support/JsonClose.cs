using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Two JSON documents equal in every key, every string and every structure, with every number — and every number written
/// inside a string, such as a schematic's <c>R=12.5 Ohm</c> — equal within a relative tolerance. A refit's result is the
/// same result when it differs only by round-off: an unrelated change to the order of a sum moves the last digits.
/// An ERROR measure — a fit's residual, a leave-one-out error — is near zero when the fit is exact, and its digits are
/// then round-off themselves: the keys named in <c>errors</c> are compared to an absolute tolerance instead. And an array
/// of numbers — a law's coefficients — and the numbers of one string are compared against their largest: a term the fit
/// drove near zero (truly zero, its value the fit's residue) changes in digits that move the law by round-off only.
/// </summary>
public static partial class JsonClose
{
    /// <summary>Relative agreement far below anything a fit or a model resolves, far above a double's round-off.</summary>
    public const double DefaultRelative = 1e-9;

    /// <summary>The passive fit's error measures, each dimensionless (a fraction or an |ΔS|).</summary>
    public static readonly IReadOnlyCollection<string> PassiveErrors = ["DeltaS", "LeaveOneOut", "HeldOutRms", "HeldOutMax"];

    public static void Equal(string expected, string actual, double relative = DefaultRelative, IReadOnlyCollection<string>? errors = null)
    {
        _errors = errors ?? [];
        Compare(JsonNode.Parse(expected), JsonNode.Parse(actual), "$", relative);
    }

    [ThreadStatic] private static IReadOnlyCollection<string>? _errors;

    private static void Compare(JsonNode? e, JsonNode? a, string path, double rel)
    {
        switch (e)
        {
            case null:
                Assert.True(a is null, $"{path}: expected null, got {a?.ToJsonString()}");
                return;
            case JsonObject eo:
                var ao = Assert.IsType<JsonObject>(a);
                Assert.True(eo.Select(kv => kv.Key).SequenceEqual(ao.Select(kv => kv.Key)),
                            $"{path}: keys [{string.Join(", ", eo.Select(kv => kv.Key))}] against [{string.Join(", ", ao.Select(kv => kv.Key))}]");
                foreach (var (k, v) in eo) Compare(v, ao[k], $"{path}.{k}", rel);
                return;
            case JsonArray ea:
                var aa = Assert.IsType<JsonArray>(a);
                Assert.True(ea.Count == aa.Count, $"{path}: {ea.Count} items against {aa.Count}");
                if (ea.Count > 0 && ea.All(Numeric) && aa.All(Numeric))
                {
                    double[] xs = [.. ea.Select(n => n!.GetValue<double>())], ys = [.. aa.Select(n => n!.GetValue<double>())];
                    double scale = Math.Max(xs.Max(Math.Abs), ys.Max(Math.Abs));
                    for (int i = 0; i < xs.Length; i++)
                        Assert.True(Math.Abs(xs[i] - ys[i]) <= rel * scale,
                                    $"{path}[{i}]: {xs[i].ToString("R", CultureInfo.InvariantCulture)} against {ys[i].ToString("R", CultureInfo.InvariantCulture)} (largest {scale:R})");
                    return;
                }
                for (int i = 0; i < ea.Count; i++) Compare(ea[i], aa[i], $"{path}[{i}]", rel);
                return;
            default:
                var ev = e.AsValue();
                Assert.True(a is JsonValue, $"{path}: expected {e.ToJsonString()}, got {a?.ToJsonString()}");
                var av = a!.AsValue();
                if (ev.TryGetValue(out double x) && av.TryGetValue(out double y))
                {
                    string key = path[(path.LastIndexOf('.') + 1)..];
                    if (_errors!.Contains(key))
                        Assert.True(Math.Abs(x - y) <= rel, $"{path}: {x.ToString("R", CultureInfo.InvariantCulture)} against {y.ToString("R", CultureInfo.InvariantCulture)}, an error measure");
                    else Close(x, y, path, rel);
                }
                else if (ev.TryGetValue(out string? s) && av.TryGetValue(out string? t)) Strings(s, t, path, rel);
                else Assert.True(e.ToJsonString() == a.ToJsonString(), $"{path}: expected {e.ToJsonString()}, got {a.ToJsonString()}");
                return;
        }
    }

    private static bool Numeric(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double _);

    /// <summary>The same text between the numbers, and each number close.</summary>
    private static void Strings(string s, string t, string path, double rel)
    {
        if (s == t) return;
        var ns = Number().Matches(s);
        var nt = Number().Matches(t);
        Assert.True(Number().Replace(s, "#") == Number().Replace(t, "#") && ns.Count == nt.Count, $"{path}: expected \"{s}\", got \"{t}\"");
        // Against the string's largest number, as an array: an exported law is its coefficients written into an expression.
        double[] xs = [.. ns.Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))];
        double[] ys = [.. nt.Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))];
        double scale = Math.Max(xs.Max(Math.Abs), ys.Max(Math.Abs));
        for (int i = 0; i < xs.Length; i++)
            Assert.True(Math.Abs(xs[i] - ys[i]) <= rel * scale,
                        $"{path} (\"{s}\"): {xs[i].ToString("R", CultureInfo.InvariantCulture)} against {ys[i].ToString("R", CultureInfo.InvariantCulture)}");
    }

    private static void Close(double x, double y, string path, double rel) =>
        Assert.True(x == y || Math.Abs(x - y) <= rel * Math.Max(Math.Abs(x), Math.Abs(y)),
                    $"{path}: {x.ToString("R", CultureInfo.InvariantCulture)} against {y.ToString("R", CultureInfo.InvariantCulture)}");

    [GeneratedRegex(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")]
    private static partial Regex Number();
}
