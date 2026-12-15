// brief-em3d-146 M3 — a run's own types as text: the options it was asked with, its progress and its result, between this circuitRF and
// the host's. The types are the ones the panels use, so a field added to one travels with no change here; what cannot travel (a
// callback, a cancellation token, a live run object) is left out.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Statistics;
using CircuitRF.Diagnostics;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Circuit;

/// <summary>Reads and writes them. Data sets are files of their own beside the text, in <paramref name="folder"/>; without one they are left out.</summary>
/// <param name="known">A data set that is in a file already, by that file's name.</param>
internal sealed class RunWire(string? folder = null, (DataSet Data, string File)? known = null)
{
    private readonly Dictionary<DataSet, string> _written = known is { } k ? new(ReferenceEqualityComparer.Instance) { [k.Data] = k.File } : new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, DataSet> _read = new(StringComparer.Ordinal);
    private JsonSerializerOptions? _json;

    private JsonSerializerOptions Json => _json ??= new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(), new ComplexJson(), new DiagnosticJson(), new ValueJson(), new TableJson(), new DataSetJson(this) },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Leave } },
    };

    /// <summary>A document with such numbers in it, written out.</summary>
    public static readonly JsonSerializerOptions Plain = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    private static void Leave(JsonTypeInfo type)
    {
        for (int i = type.Properties.Count - 1; i >= 0; i--)
        {
            var t = type.Properties[i].PropertyType;
            if (typeof(Delegate).IsAssignableFrom(t) || t == typeof(CancellationToken) || t == typeof(StatisticalRun)
                || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IProgress<>)) type.Properties.RemoveAt(i);
        }
    }

    public string Text<T>(T value) => JsonSerializer.Serialize(value, Json);
    public JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Json);

    /// <param name="places">Turns the host's paths in it into this computer's.</param>
    public T? Read<T>(JsonNode? node, RunPlaces? places = null)
        => node is null ? default : (places is null ? node : Layout.Em.EmRunReport.Here(node, places)).Deserialize<T>(Json);

    private sealed class DataSetJson(RunWire wire) : JsonConverter<DataSet>
    {
        public override DataSet? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { } name) { reader.Skip(); return null; }
            if (wire._read.TryGetValue(name, out var had)) return had;
            string path = Path.Combine(wire.Folder ?? "", Path.GetFileName(name));
            return File.Exists(path) ? wire._read[name] = DataSetImporter.Import(path).DataSet : null;
        }

        public override void Write(Utf8JsonWriter writer, DataSet value, JsonSerializerOptions options)
        {
            if (!wire._written.TryGetValue(value, out string? name))
            {
                if (wire.Folder is not { } folder) { writer.WriteNullValue(); return; }
                wire._written[value] = name = $"data-{wire._written.Count + 1}.npy";
                using var file = File.Create(Path.Combine(folder, name));
                DataSetExporter.ExportNpy(value, file);
            }
            writer.WriteStringValue(name);
        }
    }

    private string? Folder => folder;

    private sealed class ComplexJson : JsonConverter<Complex>
    {
        public override Complex Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<double[]>(ref reader, options) is [var re, var im] ? new(re, im) : default;
        public override void Write(Utf8JsonWriter writer, Complex value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, new[] { value.Real, value.Imaginary }, options);
    }

    /// <summary>A sentence with its arguments: numbers as numbers, anything else as it is said.</summary>
    private sealed class DiagnosticJson : JsonConverter<Diagnostic>
    {
        private sealed record Wire(string Id, DiagnosticSeverity Severity, string Template, Dictionary<string, JsonNode?> Arguments);

        public override Diagnostic? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<Wire>(ref reader, options) is { } w
             ? new(w.Id, w.Severity, w.Template, w.Arguments.ToDictionary(a => a.Key, a => a.Value is not JsonValue v ? null
                 : v.TryGetValue(out long l) ? l : v.TryGetValue(out double d) ? d : v.TryGetValue(out bool b) ? b : (object?)v.ToString(), StringComparer.Ordinal))
             : null;

        public override void Write(Utf8JsonWriter writer, Diagnostic value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, new Wire(value.Id, value.Severity, value.DefaultTemplate, value.Arguments.ToDictionary(a => a.Key, a => a.Value switch
            {
                null => null,
                bool b => JsonValue.Create(b),
                int or long or short or byte => JsonValue.Create(Convert.ToInt64(a.Value, CultureInfo.InvariantCulture)),
                double d when double.IsFinite(d) => JsonValue.Create(d),
                IFormattable f => JsonValue.Create(f.ToString(null, CultureInfo.InvariantCulture)),
                var other => (JsonNode?)JsonValue.Create(other.ToString() ?? ""),
            })), options);
    }

    /// <summary>A goal's value at a point. A cube is data, and stays where it was computed.</summary>
    private sealed class ValueJson : JsonConverter<Value>
    {
        public override Value Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var v = JsonSerializer.Deserialize<JsonElement>(ref reader, options);
            return v.ValueKind switch
            {
                JsonValueKind.Number => new(v.GetDouble()),
                JsonValueKind.True or JsonValueKind.False => new(v.GetBoolean()),
                JsonValueKind.Array when v.GetArrayLength() == 2 => new(v.Deserialize<Complex>(options)),
                JsonValueKind.String => double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsFinite(d) ? new(d) : new(v.GetString()!),
                _ => new(double.NaN),
            };
        }

        public override void Write(Utf8JsonWriter writer, Value value, JsonSerializerOptions options)
        {
            switch (value.Kind)
            {
                case ValueKind.Real: JsonSerializer.Serialize(writer, value.AsReal(), options); break;
                case ValueKind.Complex: JsonSerializer.Serialize(writer, value.AsComplex(), options); break;
                case ValueKind.Bool: writer.WriteBooleanValue(value.AsBool()); break;
                case ValueKind.String: writer.WriteStringValue(value.AsString()); break;
                // A whole curve: only an evaluated point carries one, for the run that made it.
                default: writer.WriteNullValue(); break;
            }
        }
    }

    /// <summary>A table of numbers, by rows.</summary>
    private sealed class TableJson : JsonConverter<double[,]>
    {
        public override double[,]? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (JsonSerializer.Deserialize<double[][]>(ref reader, options) is not { } rows) return null;
            var t = new double[rows.Length, rows.Length == 0 ? 0 : rows[0].Length];
            for (int i = 0; i < rows.Length; i++) for (int j = 0; j < rows[i].Length; j++) t[i, j] = rows[i][j];
            return t;
        }

        public override void Write(Utf8JsonWriter writer, double[,] value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, Enumerable.Range(0, value.GetLength(0)).Select(i => Enumerable.Range(0, value.GetLength(1)).Select(j => value[i, j]).ToArray()).ToArray(), options);
    }
}
