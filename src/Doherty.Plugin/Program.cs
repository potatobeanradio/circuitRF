// The Doherty Designer plugin (DOH-2): a thin shell over CircuitRF.Doherty. It reads the description file a parameter
// names, runs the evaluator and returns the grid as table views. The frame is the plugin wire's: two little-endian
// uint32 lengths, the JSON, then the binary payload (none here). stdout carries frames only; stderr is the log.
using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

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
        case "hello": Send(stdout, new JsonObject { ["type"] = "hello", ["apiVersion"] = 1 }); break;
        case "update" or "action" or "event": Send(stdout, Reply(msg)); break;
        case "commit":
            Send(stdout, new JsonObject
            {
                ["type"] = "placed", ["id"] = msg["id"]?.DeepClone(), ["cells"] = new JsonArray(),
                ["messages"] = Messages("error", "This version places nothing; the evaluator's results are its views."),
            });
            break;
    }
}

static JsonObject Reply(JsonObject msg)
{
    var reply = new JsonObject { ["type"] = "reply", ["id"] = msg["id"]?.DeepClone() };
    string path = msg["params"]?["description"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    if (path.Length == 0)
    {
        reply["messages"] = Messages("info", "Choose a description (.json): a family and its values, or devices, drives and a network.");
        return reply;
    }
    try
    {
        var request = DohertyJson.Read(File.ReadAllText(path));
        var g = Evaluator.Solve(request.Problem, request.Frequencies, request.Drives);
        var result = DohertyJson.Result(request, g);
        reply["views"] = Views(request, g, result);
        reply["readouts"] = Readouts(request, result);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException
                                  or InvalidOperationException or System.Text.Json.JsonException)
    {
        Console.Error.WriteLine(e);
        reply["messages"] = Messages("error", e.Message);
    }
    return reply;
}

static JsonObject Views(DohertyRequest r, Grid g, JsonObject result)
{
    var p = r.Problem;
    var cols = new List<string> { "Frequency", "Drive", "Pout", "Pdc", "Efficiency", "Gain", "Phase", "Lost to the swing limit" };
    var units = new List<string> { "Hz", "", "W", "W", "", "dB", "deg", "W" };
    foreach (var d in p.Devices)
    {
        cols.AddRange([$"{d.Name} swing / limit", $"{d.Name} current / peak", $"{d.Name} load R", $"{d.Name} load X"]);
        units.AddRange(["", "", "Ohm", "Ohm"]);
    }
    var rows = new JsonArray();
    for (int fi = 0; fi < g.Nf; fi++)
        for (int xi = 0; xi < g.Nx; xi++)
        {
            int i = g.Index(fi, xi);
            var row = new JsonArray(g.Frequencies[fi], g.Drives[xi], g.Pout[i], g.Pdc[i], g.Efficiency(fi, xi), Finite(g.GainDb(fi, xi)), g.PhaseDeg(fi, xi), g.ClipLoss[i]);
            for (int k = 0; k < g.Nd; k++)
            {
                var z = g.LoadAt(fi, xi, k);
                row.Add(g.SwingRatio(fi, xi, k)); row.Add(g.CurrentRatio(fi, xi, k)); row.Add(z.Real); row.Add(z.Imaginary);
            }
            rows.Add(row);
        }

    var a = (JsonArray)result["atOutputPower"]!;
    var b = (JsonArray)result["atBackoffFromActualPeak"]!;
    var freq = new JsonArray();
    for (int fi = 0; fi < g.Nf; fi++)
        freq.Add(new JsonArray(
            g.Frequencies[fi], a[fi]!["peakPower"]!.DeepClone(), a[fi]!["headroomDb"]?.DeepClone(), (bool)a[fi]!["lacksHeadroom"]! ? "lacks headroom" : "",
            a[fi]!["efficiency"]!.DeepClone(), a[fi]!["averageEfficiency"]!.DeepClone(),
            b[fi]!["power"]!.DeepClone(), b[fi]!["efficiency"]!.DeepClone(), b[fi]!["averageEfficiency"]!.DeepClone(), b[fi]!["averageDelivered"]!.DeepClone()));

    var views = new JsonObject
    {
        ["grid"] = new JsonObject { ["columns"] = Strings(cols), ["units"] = Strings(units), ["rows"] = rows },
        ["frequencies"] = new JsonObject
        {
            ["columns"] = Strings(["Frequency", "Peak power", "Headroom", "Note", "Efficiency at the back-off", "Average efficiency",
                                   "Power at back-off from actual peak", "Efficiency there", "Average efficiency there", "Average delivered there"]),
            ["units"] = Strings(["Hz", "W", "dB", "", "", "", "W", "", "", "W"]),
            ["rows"] = freq,
        },
    };
    if (result["powerLedger"] is JsonObject led)
    {
        var lr = new JsonArray();
        foreach (var x in (JsonArray)led["rows"]!)
            lr.Add(new JsonArray(x!["step"]!.DeepClone(), x["addsDb"]!.DeepClone(), x["peripheryMm"]!.DeepClone(), x["wPerMmAtConnector"]!.DeepClone(), x["source"]!.DeepClone()));
        views["powerLedger"] = new JsonObject
        {
            ["columns"] = Strings(["Step", "Adds", "Total periphery (mm)", "W/mm at the connector", "Source"]),
            ["units"] = Strings(["", "dB", "", "", ""]),
            ["rows"] = lr,
        };
    }
    return views;
}

static JsonObject Readouts(DohertyRequest r, JsonObject result)
{
    var p = r.Problem;
    var bw = result["bandwidth"]!;
    string devices = string.Join(", ", p.Devices.Select(d => $"{d.Name} {d.PeakCurrent:0.00} A peak, {d.SwingLimit:0.#} V swing"));
    string summary = $"{p.Devices.Count} devices ({devices}); specified peak {p.SpecifiedPeak:0.#} W, back-off {p.OboDb:0.##} dB; "
                     + $"{r.Frequencies.Length} frequencies x {r.Drives.Length} drives; signal: {r.Signal.Description}.";
    string band = $"{100 * (double)bw["fraction"]!:0.0} % ({(double)bw["low"]! / 1e6:0} to {(double)bw["high"]! / 1e6:0} MHz), limited by {bw["limitedBy"]}; {bw["conditions"]}.";
    if (result["bands"] is JsonObject bs)
        band += $" In the stated bands: worst efficiency {100 * (double?)bs["worstEfficiency"] ?? 0:0.0} % at {(double)bs["worstEfficiencyAt"]! / 1e6:0} MHz, "
                + $"worst peak {(double?)bs["worstPeakDb"] ?? 0:0.00} dB at {(double)bs["worstPeakAt"]! / 1e6:0} MHz: {((bool)bs["pass"]! ? "meets" : "does not meet")} the conditions.";
    return new JsonObject { ["summary"] = summary, ["bandwidth"] = band };
}

static JsonArray Strings(IEnumerable<string> s) => new([.. s.Select(x => (JsonNode)x)]);

static JsonNode? Finite(double v) => double.IsFinite(v) ? JsonValue.Create(v) : null;

static JsonArray Messages(string severity, string text) => [new JsonObject { ["severity"] = severity, ["text"] = text }];

static bool ReadExact(Stream s, byte[] buf)
{
    int n = 0;
    while (n < buf.Length) { int r = s.Read(buf, n, buf.Length - n); if (r <= 0) return false; n += r; }
    return true;
}

static void Send(Stream s, JsonObject o)
{
    var j = Encoding.UTF8.GetBytes(o.ToJsonString());
    var h = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(h, (uint)j.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), 0);
    s.Write(h); s.Write(j); s.Flush();
}
