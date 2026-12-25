// What every picture's data block has in common, whatever it is of: the head, the size limit and how JSON is written.
//
// Written straight to JSON record by record rather than built as a tree first, so a drawing far past the size limit stops
// being written at the limit instead of being held twice in memory to find out that it does not fit.

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CircuitRF.Design.PictureData;

/// <summary>A picture's data block. <paramref name="Omitted"/>: the drawing was over the limit, and <paramref name="Json"/>
/// is the head alone, saying so.</summary>
public sealed record PictureDataBlock(string Json, bool Omitted)
{
    public const string Format = "circuitrf/picture-data";
    public const int Version = 1;

    /// <summary>The largest block an exported file carries.</summary>
    public const int FileLimitBytes = 10_000_000;

    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Null only: a coordinate of 0 must be written, or a reader cannot tell it from a missing one.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <param name="kind">layout, schematic or 3d.</param>
    /// <param name="about">How to read the block, for a reader that has only the file.</param>
    /// <param name="head">The rest of the head, kept when the body is left out.</param>
    /// <param name="body">The drawing. False when <see cref="Writer.Fits"/> was found false part-way.</param>
    internal static PictureDataBlock Build(string kind, string about, Action<Writer> head, Func<Writer, bool> body, int limitBytes)
    {
        PictureDataBlock? Try(Func<Writer, bool> rest)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using var json = new Utf8JsonWriter(buffer);
            var w = new Writer(json, limitBytes);
            json.WriteStartObject();
            json.WriteString("format", Format);
            json.WriteNumber("version", Version);
            json.WriteString("kind", kind);
            json.WriteString("about", about);
            head(w);
            if (!rest(w)) return null;
            json.WriteEndObject();
            json.Flush();
            return new(Encoding.UTF8.GetString(buffer.WrittenSpan), false);
        }

        return Try(w => body(w) && w.Fits)
            ?? Try(w => { w.Json.WriteString("omitted", "size"); return true; })! with { Omitted = true };
    }

    /// <summary>The JSON being written, and whether it is still within the limit.</summary>
    internal sealed class Writer(Utf8JsonWriter json, int limitBytes)
    {
        public Utf8JsonWriter Json => json;
        public bool Fits => json.BytesCommitted + json.BytesPending <= limitBytes;

        public void Value<T>(string name, T value)
        {
            json.WritePropertyName(name);
            JsonSerializer.Serialize(json, value, JsonOpts);
        }

        /// <summary>An array, one record at a time; false when the limit was passed.</summary>
        public bool Array<T>(string name, IEnumerable<T> records)
        {
            json.WriteStartArray(name);
            foreach (var record in records)
            {
                JsonSerializer.Serialize(json, record, JsonOpts);
                if (!Fits) return false;
            }
            json.WriteEndArray();
            return true;
        }
    }
}

/// <summary>Names as a block writes them: a cell's own name, never where it is.</summary>
internal sealed class PictureCellNames
{
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    /// <summary>
    /// The last part of a cell's folder or reference. A generated cell's folder ends in a key of its parameters and technology
    /// (<c>MLIN_2fbfa302d4f9</c>), which means nothing outside the workspace that made it, so only the generator's part is kept.
    /// </summary>
    public static string Of(string path)
    {
        string[] parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "";
        string name = parts[^1];
        int key = name.LastIndexOf('_');
        bool generated = parts.Length > 1 && parts[^2] == Workspace.ReservedFolders.GeneratedCells
                         && key > 0 && name.Length - key == 13 && name[(key + 1)..].All(char.IsAsciiHexDigitLower);
        return generated ? name[..key] : name;
    }

    /// <summary><paramref name="name"/>, or with _2, _3 … when another cell in the block has it.</summary>
    public string Unique(string name)
    {
        string candidate = name;
        for (int n = 2; !_used.Add(candidate); n++) candidate = $"{name}_{n}";
        return candidate;
    }
}
