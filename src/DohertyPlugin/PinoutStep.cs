// The Pinout page: which pin of the package does what. A module takes one of the ready-made pinouts or the table's own; a leadless package's table says which
// pad is which gate and drain. The picture is the package from above, each pin in its function's colour.
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static class PinoutStep
{
    public const string Standard = "Standard", Typed = "Typed";
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The table's rows: a pin's number and its net.</summary>
    public static List<(string Pin, string Net)> Rows(JsonObject p) =>
        [.. (p["pins"] as JsonArray ?? []).OfType<JsonObject>().Select(r => (Inputs.S(r, "pin", "").Trim(), Pinout.FromWords(Inputs.S(r, "function", ""))?.Net ?? "NC")).Where(r => r.Item1.Length > 0)];

    /// <summary>The module's pins as the page has them; its own where the table is not a module's.</summary>
    public static IReadOnlyList<ModulePin> Module(string pinout, IReadOnlyList<(string Pin, string Net)> rows) =>
        pinout != Typed ? Pinout.Ready.FirstOrDefault(r => r.Name == pinout).Pins ?? DohertyModule.Pins
            : IsModule(rows) ? Pinout.Of([.. rows.Select(r => (int.Parse(r.Pin, CultureInfo.InvariantCulture), r.Net))]) : DohertyModule.Pins;

    private static bool IsModule(IReadOnlyList<(string Pin, string Net)> rows) => Same(rows, [.. DohertyModule.Pins.Select(q => q.Number.ToString(CultureInfo.InvariantCulture))]);
    private static bool Same(IReadOnlyList<(string Pin, string Net)> rows, IReadOnlyList<string> pins) => rows.Count == pins.Count && rows.Select(r => r.Pin).ToHashSet().SetEquals(pins);

    /// <summary>What the module's pinout is refused for; null where it can be drawn.</summary>
    public static string? Refusal(Inputs inp) => Pinout.Check(inp.ModulePins).FirstOrDefault(q => q.Error)?.Text;

    /// <summary>One pin as the picture draws it, mm from the middle of the package.</summary>
    internal sealed record Drawn(string Pin, string Net, double X, double Y, double W, double H);

    /// <summary>The page: the table filled from a ready-made pinout, the picture, where each function is, and what is wrong.</summary>
    public static void Show(Inputs inp, Heavy h, JsonObject set, JsonObject enabled, JsonObject pickers, JsonObject ro, JsonObject steps, JsonObject views, JsonArray messages)
    {
        views["pinoutPicture"] = null;
        ro["pinoutTable"] = Designer.Table([""], [""], []);
        bool module = ModuleStep.Can(inp);
        var pads = module ? null : Networks.LeadlessPads();
        if (!module && pads is null)
        {
            steps["pinout"] = "notStarted";
            enabled["pinout"] = false;
            enabled["pins"] = false;
            messages.Add(Designer.Msg("info", inp.Package.Length == 0 ? "Pinout: pick a package first." : $"Pinout: {inp.Package} has fixed leads.", "pinout"));
            return;
        }

        List<Drawn> drawn;
        IReadOnlyList<PinoutProblem> found;
        double wide, high;
        (double W, double H) middle;
        var amps = Amps(inp, h);
        if (module)
        {
            pickers["pinout"] = Designer.Strings([.. Pinout.Ready.Select(r => r.Name), Typed]);
            bool stray = inp.Pinout == Typed && inp.PinRows.Count > 0 && !IsModule(inp.PinRows);      // the table of another package
            if (stray) { set["pinout"] = Standard; messages.Add(Designer.Msg("info", "Pinout: the table was another package's; back to Standard.", "pinout")); }
            drawn = [.. inp.ModulePins.Select(q => new Drawn(q.Number.ToString(CultureInfo.InvariantCulture), q.Name, q.X, q.Y, DohertyModule.PinSize, DohertyModule.PinSize))];
            found = Pinout.Check(inp.ModulePins, amps);
            (wide, high, middle) = (DohertyModule.Width * 1e3, DohertyModule.Height * 1e3, (2 * DohertyModule.PadX, 2 * DohertyModule.PadY));
        }
        else
        {
            pickers["pinout"] = Designer.Strings([Standard, Typed]);
            var (all, roles, body, pad) = pads!.Value;
            bool stray = inp.Pinout == Typed && inp.PinRows.Count > 0 && !Same(inp.PinRows, [.. all.Select(q => q.Pin)]);
            if (stray) { set["pinout"] = Standard; messages.Add(Designer.Msg("info", "Pinout: the table was another package's; back to Standard.", "pinout")); }
            bool typed = inp.Pinout == Typed && !stray && inp.PinRows.Count > 0;
            string Net(string pin) => typed ? inp.PinRows.First(r => r.Pin == pin).Net
                : Pinout.Functions.FirstOrDefault(f => f.Role.Length > 0 && roles.TryGetValue(f.Role, out string? on) && on == pin)?.Net ?? "NC";
            drawn = [.. all.Select(q => q with { Net = Net(q.Pin) })];
            found = typed ? Pinout.CheckPads(inp.PinRows) : [];
            // gates at the bottom and drains at the top, as the report's assembly drawings have it
            drawn = [.. drawn.Select(q => q with { X = -q.Y, Y = q.X, W = q.H, H = q.W })];
            (wide, high, middle) = (body.H, body.W, (pad.H, pad.W));
            // pads typed as text before there was this page: the same thing in the table
            if (inp.Pinout != Typed && inp.Pads.Trim() is { Length: > 0 } old && !old.Equals("auto", StringComparison.OrdinalIgnoreCase)) { set["pinout"] = Typed; set["pads"] = "auto"; }
        }

        if (!Matches(inp.PinRows, drawn) && (inp.Pinout != Typed || inp.PinRows.Count == 0) || set["pinout"] is not null)
            set["pins"] = new JsonArray([.. drawn.Select(q => (JsonNode)new JsonArray(q.Pin, Pinout.Function(q.Net).Words))]);
        enabled["pinout"] = true;
        enabled["pins"] = ((string?)set["pinout"] ?? inp.Pinout) == Typed;
        foreach (var q in found) messages.Add(Designer.Msg(q.Error ? "error" : "warning", "Pinout: " + q.Text, "pins"));
        steps["pinout"] = found.Count > 0 ? "attention" : "done";
        string Where(Drawn q) => Pinout.Side(new ModulePin(0, "", q.X * DohertyModule.Width * 1e3 / wide, q.Y * DohertyModule.Height * 1e3 / high));
        ro["pinoutTable"] = Designer.Table(["Function", "Pin", "Side", "Peak A"], ["", "", "", ""],
            [.. Pinout.Functions.Where(f => f.Net is not ("GND" or "NC")).SelectMany(f => drawn.Where(q => q.Net == f.Net).Select(q => (string[])[f.Words, q.Pin, Where(q), amps.TryGetValue(f.Net, out double a) ? a.ToString("0.0", CultureInfo.InvariantCulture) : ""]))]);
        if (Designer.Staging is not { } folder) return;
        File.WriteAllText(Path.Combine(folder, "pinout.svg"), Picture(drawn, wide, high, middle, inp.Package));
        views["pinoutPicture"] = new JsonObject { ["file"] = "pinout.svg" };
    }

    private static bool Matches(IReadOnlyList<(string Pin, string Net)> rows, List<Drawn> drawn) => rows.Count == drawn.Count && rows.Zip(drawn).All(z => z.First.Pin == z.Second.Pin && z.First.Net == z.Second.Net);

    /// <summary>The most each final-stage supply draws, A: the peak power at 70 % between the two devices as their widths are, both at their own supply.</summary>
    private static Dictionary<string, double> Amps(Inputs inp, Heavy h)
    {
        double peak = inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10) / 0.7, alpha = Architecture.AlphaOf(inp.Architecture);
        if (inp.SizesTyped) alpha = inp.PeakMm / inp.MainMm;
        return new() { ["VDD_M"] = peak / (1 + alpha) / inp.MainVdd, ["VDD_P"] = peak * alpha / (1 + alpha) / inp.MainVdd };
    }

    /// <summary>The package from above: its body, the pad under it, and every pin in its function's colour with its number on it and its function beside it.</summary>
    internal static string Picture(IReadOnlyList<Drawn> pins, double wide, double high, (double W, double H) middle, string name)
    {
        const double size = 640, margin = 150;
        double k = (size - 40) / Math.Max(wide, high), cx = margin + wide * k / 2, cy = 0.8 * margin + high * k / 2, w = wide * k + 2 * margin, h = high * k + 1.6 * margin;
        double X(double mm) => cx + mm * k;
        double Y(double mm) => cy - mm * k;
        var b = new StringBuilder();
        b.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(w)}\" height=\"{F(h)}\" viewBox=\"0 0 {F(w)} {F(h)}\" font-family=\"sans-serif\">");
        b.Append($"<rect width=\"{F(w)}\" height=\"{F(h)}\" fill=\"#ffffff\"/>");
        b.Append($"<rect x=\"{F(X(-wide / 2))}\" y=\"{F(Y(high / 2))}\" width=\"{F(wide * k)}\" height=\"{F(high * k)}\" fill=\"#f3f4f6\" stroke=\"#495057\" stroke-width=\"2\"/>");
        if (middle.W > 0)
        {
            b.Append($"<rect x=\"{F(X(-middle.W / 2))}\" y=\"{F(Y(middle.H / 2))}\" width=\"{F(middle.W * k)}\" height=\"{F(middle.H * k)}\" fill=\"{Pinout.Function("GND").Colour}\" fill-opacity=\"0.35\"/>");
            b.Append($"<text x=\"{F(cx)}\" y=\"{F(cy + 6)}\" font-size=\"18\" text-anchor=\"middle\" fill=\"#343a40\">Ground, heat</text>");
        }
        foreach (var q in pins)
        {
            var f = Pinout.Function(q.Net);
            double x = X(q.X), y = Y(q.Y), pw = q.W * k, ph = q.H * k;
            bool plain = q.Net is "GND" or "NC", side = Math.Abs(q.X) / wide > Math.Abs(q.Y) / high, first = q.X < 0, up = q.Y > 0;
            b.Append($"<rect x=\"{F(x - pw / 2)}\" y=\"{F(y - ph / 2)}\" width=\"{F(pw)}\" height=\"{F(ph)}\" rx=\"2\" fill=\"{f.Colour}\" stroke=\"#343a40\" stroke-width=\"1\"/>");
            b.Append($"<text x=\"{F(x)}\" y=\"{F(y + 5)}\" font-size=\"14\" text-anchor=\"middle\" fill=\"{(q.Net == "NC" ? "#343a40" : "#ffffff")}\">{q.Pin}</text>");
            string words = plain ? q.Net : f.Words, ink = plain ? "#868e96" : f.Colour;
            if (side) b.Append($"<text x=\"{F(first ? X(-wide / 2) - 8 : X(wide / 2) + 8)}\" y=\"{F(y + 5)}\" font-size=\"{(plain ? 13 : 16)}\" text-anchor=\"{(first ? "end" : "start")}\" fill=\"{ink}\">{words}</text>");
            else
            {
                // under or over the package, turned, so that neighbours do not run into each other
                double at = up ? Y(high / 2) - 8 : Y(-high / 2) + 8;
                b.Append($"<text transform=\"translate({F(x + 5)} {F(at)}) rotate(-90)\" font-size=\"{(plain ? 13 : 16)}\" text-anchor=\"{(up ? "start" : "end")}\" fill=\"{ink}\">{words}</text>");
            }
        }
        // pin 1's corner
        if (pins.Count > 0) b.Append($"<circle cx=\"{F(X(pins[0].X + Math.Sign(-pins[0].X) * (pins[0].W / 2 + 0.25)))}\" cy=\"{F(Y(pins[0].Y))}\" r=\"5\" fill=\"#343a40\"/>");
        b.Append($"<text x=\"{F(w - 8)}\" y=\"{F(h - 8)}\" font-size=\"13\" text-anchor=\"end\" fill=\"#868e96\">{name}, from above</text></svg>");
        return b.ToString();
    }
}
