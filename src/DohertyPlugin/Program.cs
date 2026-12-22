// The Doherty Designer plugin: a thin shell over CircuitRF.Doherty (doherty-designer.md §12). Phases 1 and 2 (DOH-4):
// target, power ledger, die planner, architecture, candidates, driver budget and the working behind every number, kept as a
// .cdoherty document. Phase 3 extracts a reduced device from a nonlinear model through the simulate host call (DOH-6). The frame is the plugin wire's: two little-endian uint32 lengths, the JSON, then the binary payload
// (float64 values as their bit patterns). stdout carries frames only; stderr is the log.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Doherty.Plugin;

var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
var held = new Queue<JsonObject>();
// A host call (plugins.md §7) is sent before the reply to its request; anything else that arrives while it waits is held
// and answered afterwards, in order.
JsonObject Await(JsonObject call, string type, JsonNode? id)
{
    call["type"] = type;
    call["id"] = id?.DeepClone();
    Send(stdout, call, []);
    var other = new List<JsonObject>();
    while (Read(stdin) is { } m)
    {
        if ((string?)m["type"] == type + "Reply" && JsonNode.DeepEquals(m["id"], id)) { foreach (var o in other) held.Enqueue(o); return m; }
        other.Add(m);
    }
    throw new InvalidOperationException($"circuitRF closed the session during a {type} call.");
}
Designer.Host = (id, call) => Await(call, "host", id);
// open (plugins.md §8, a panel's too since DOH-13): a staged document opened in circuitRF; null, or why it was not
int opens = 0;
Designer.Open = path => (string?)Await(new JsonObject { ["path"] = path }, "open", $"open-{++opens}")["error"];
while (true)
{
    var msg = held.Count > 0 ? held.Dequeue() : Read(stdin);
    if (msg is null) return;
    switch ((string?)msg["type"])
    {
        case "bye": return;
        case "hello":
            Designer.Staging = (string?)msg["staging"];
            Designer.FrequencyUnit = (string?)msg["frequencyUnit"] is "kHz" or "GHz" ? (string)msg["frequencyUnit"]! : "MHz";
            Send(stdout, new JsonObject { ["type"] = "hello", ["apiVersion"] = 4 }, []);
            break;
        case "update" or "action" or "event":
            try
            {
                var (reply, payload) = Designer.Answer(msg);
                Send(stdout, reply, payload);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or ArithmeticException or IndexOutOfRangeException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(e);
                Send(stdout, new JsonObject
                {
                    ["type"] = "reply", ["id"] = msg["id"]?.DeepClone(),
                    ["messages"] = new JsonArray(new JsonObject { ["severity"] = "error", ["text"] = e.Message }),
                }, []);
            }
            break;
        case "commit":
            try { Send(stdout, Designer.Commit(msg), []); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(e);
                Send(stdout, new JsonObject
                {
                    ["type"] = "placed", ["id"] = msg["id"]?.DeepClone(), ["cells"] = new JsonArray(),
                    ["messages"] = new JsonArray(new JsonObject { ["severity"] = "error", ["text"] = e.Message }),
                }, []);
            }
            break;
    }
}

static JsonObject? Read(Stream stdin)
{
    var head = new byte[8];
    if (!ReadExact(stdin, head)) return null;
    int jl = (int)BinaryPrimitives.ReadUInt32LittleEndian(head), bl = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
    var body = new byte[jl];
    if (!ReadExact(stdin, body)) return null;
    if (bl > 0 && !ReadExact(stdin, new byte[bl])) return null;
    return JsonNode.Parse(body)!.AsObject();
}

static bool ReadExact(Stream s, byte[] buf)
{
    int n = 0;
    while (n < buf.Length) { int r = s.Read(buf, n, buf.Length - n); if (r <= 0) return false; n += r; }
    return true;
}

static void Send(Stream s, JsonObject o, List<double> payload)
{
    var j = Encoding.UTF8.GetBytes(o.ToJsonString());
    var bin = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(payload));
    var h = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(h, (uint)j.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), (uint)bin.Length);
    s.Write(h); s.Write(j);
    if (BitConverter.IsLittleEndian) s.Write(bin);
    else foreach (double d in payload) { var b = new byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(b, d); s.Write(b); }
    s.Flush();
}
