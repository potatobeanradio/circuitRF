// The Doherty Designer plugin: a thin shell over CircuitRF.Doherty (doherty-designer.md §12). Phases 1 and 2 (DOH-4):
// target, power ledger, die plan, architecture, candidates, driver budget and the working behind every number, kept as a
// .cdoherty document. The frame is the plugin wire's: two little-endian uint32 lengths, the JSON, then the binary payload
// (float64 values as their bit patterns). stdout carries frames only; stderr is the log.
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Doherty.Plugin;

var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
var head = new byte[8];
while (true)
{
    if (!ReadExact(stdin, head)) return;
    int jl = (int)BinaryPrimitives.ReadUInt32LittleEndian(head), bl = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
    var body = new byte[jl];
    if (!ReadExact(stdin, body)) return;
    if (bl > 0 && !ReadExact(stdin, new byte[bl])) return;
    var msg = JsonNode.Parse(body)!.AsObject();
    switch ((string?)msg["type"])
    {
        case "bye": return;
        case "hello": Send(stdout, new JsonObject { ["type"] = "hello", ["apiVersion"] = 2 }, []); break;
        case "update" or "action" or "event":
            try
            {
                var (reply, payload) = Designer.Answer(msg);
                Send(stdout, reply, payload);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or ArithmeticException or IndexOutOfRangeException)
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
            Send(stdout, new JsonObject
            {
                ["type"] = "placed", ["id"] = msg["id"]?.DeepClone(), ["cells"] = new JsonArray(),
                ["messages"] = new JsonArray(new JsonObject { ["severity"] = "info", ["text"] = "Phases 1 and 2 place nothing; the circuit comes in phase 5." }),
            }, []);
            break;
    }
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
