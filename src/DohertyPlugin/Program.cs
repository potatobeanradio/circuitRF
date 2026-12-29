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
// stdin is read on its own thread, so a cancel (plugins.md §6) is seen while its request is being worked out: the work stops at the
// next stage and the request is answered empty.
var inbox = new System.Collections.Concurrent.BlockingCollection<JsonObject>();
long cancelled = -1;
new Thread(() =>
{
    try
    {
        while (Read(stdin) is { } m)
            if ((string?)m["type"] == "cancel") { if (m["id"] is JsonValue c && c.TryGetValue(out long id)) Interlocked.Exchange(ref cancelled, id); }
            else inbox.Add(m);
    }
    catch (Exception e) when (e is IOException or System.Text.Json.JsonException or ObjectDisposedException) { Console.Error.WriteLine(e); }
    inbox.CompleteAdding();
}) { IsBackground = true, Name = "stdin" }.Start();
JsonObject? Next() => inbox.TryTake(out var m, Timeout.Infinite) ? m : null;
// A host call (plugins.md §7) is sent before the reply to its request; anything else that arrives while it waits is held
// and answered afterwards, in order.
JsonObject Await(JsonObject call, string type, JsonNode? id)
{
    call["type"] = type;
    call["id"] = id?.DeepClone();
    Send(stdout, call, []);
    var other = new List<JsonObject>();
    while (Next() is { } m)
    {
        if ((string?)m["type"] == type + "Reply" && JsonNode.DeepEquals(m["id"], id)) { foreach (var o in other) held.Enqueue(o); return m; }
        other.Add(m);
    }
    throw new InvalidOperationException($"circuitRF closed the session during a {type} call.");
}
JsonNode? answering = null;      // the request progress is said for
Designer.Progress = (text, done) =>
{
    var line = new JsonObject { ["type"] = "progress", ["id"] = answering?.DeepClone(), ["text"] = text };
    if (done is { } d) line["fraction"] = d;
    Send(stdout, line, []);
};
Designer.Host = (id, call) => Await(call, "host", id);
// open (plugins.md §8, a panel's too since DOH-13): a staged document opened in circuitRF; null, or why it was not
int opens = 0;
Designer.Open = path => (string?)Await(new JsonObject { ["path"] = path }, "open", $"open-{++opens}")["error"];
while (true)
{
    var msg = held.Count > 0 ? held.Dequeue() : Next();
    if (msg is null) return;
    answering = msg["id"]?.DeepClone();
    switch ((string?)msg["type"])
    {
        case "bye": return;
        case "hello":
            Designer.Staging = (string?)msg["staging"];
            Designer.Workspace = (string?)msg["workspace"];
            Designer.FrequencyUnit = (string?)msg["frequencyUnit"] is "kHz" or "GHz" ? (string)msg["frequencyUnit"]! : "MHz";
            Send(stdout, new JsonObject { ["type"] = "hello", ["apiVersion"] = 4 }, []);
            break;
        case "update" or "action" or "event":
            try
            {
                Designer.Cancelled = () => msg["id"] is JsonValue v && v.TryGetValue(out long id) && Interlocked.Read(ref cancelled) == id;
                var (reply, payload) = Designer.Answer(msg);
                Send(stdout, reply, payload);
            }
            catch (OperationCanceledException) { Send(stdout, new JsonObject { ["type"] = "reply", ["id"] = msg["id"]?.DeepClone() }, []); }
            catch (Exception e)   // whatever goes wrong with one button is said: the panel and the design it holds go on
            {
                Console.Error.WriteLine(e);
                Send(stdout, new JsonObject
                {
                    ["type"] = "reply", ["id"] = msg["id"]?.DeepClone(),
                    ["messages"] = new JsonArray(new JsonObject { ["severity"] = "error", ["text"] = Said(e) }),
                }, []);
            }
            break;
        case "commit":
            try { Send(stdout, Designer.Commit(msg), []); }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                Send(stdout, new JsonObject
                {
                    ["type"] = "placed", ["id"] = msg["id"]?.DeepClone(), ["cells"] = new JsonArray(),
                    ["messages"] = new JsonArray(new JsonObject { ["severity"] = "error", ["text"] = Said(e) }),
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
    lock (s)     // a search says its progress from its own threads
    {
        s.Write(h); s.Write(j);
        if (BitConverter.IsLittleEndian) s.Write(bin);
        else foreach (double d in payload) { var b = new byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(b, d); s.Write(b); }
        s.Flush();
    }
}

// an unforeseen error names where it came from: the host shows only the end of what is written to stderr
static string Said(Exception e) => e is ArgumentException or InvalidOperationException or FormatException && e.Message.Length > 0 && e is not KeyNotFoundException ? e.Message
    : e.Message + string.Concat(new System.Diagnostics.StackTrace(e).GetFrames().Select(f => f.GetMethod()).Where(m => m?.DeclaringType?.FullName?.StartsWith("CircuitRF", StringComparison.Ordinal) == true).Take(3).Select(m => $" · {m!.DeclaringType!.Name}.{m.Name}"));
