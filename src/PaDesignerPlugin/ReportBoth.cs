// One report of both: the slides of the design on equations and of the design on 3D EM, each built as it is on its own, set side by side. No number is made here,
// so each is the one of its own report. What is the same in both stands once.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

internal static class ReportBoth
{
    /// <summary>What the two are called on a slide, in a table's columns and before a sentence.</summary>
    private sealed record Names(string Em, string Eq);

    private static readonly Names ByResult = new(EmStep.EmModel, EmStep.EqModel);
    private static readonly Names ByVersion = new("Tuned on the " + EmStep.EmModel, "Tuned on the " + EmStep.EqModel);

    internal const string OpenItems = "Open items";

    /// <summary>The mark of what the version tuned on 3D has on the other model alone.</summary>
    internal const string OnOther = "Run on the " + EmStep.EqModel;

    /// <summary>A name inside a sentence: the models keep their capitals.</summary>
    private static string Low(string name) => name.StartsWith("Tuned", StringComparison.Ordinal) ? "t" + name[1..] : name;

    /// <summary>Curves of one plot that can still be told apart; with more, each design has a plot of its own on the same axes.</summary>
    private const int Curves = 6;

    /// <summary>The two side by side. <paramref name="beside"/> is the slide that compares them, for two versions of a design.</summary>
    internal static JsonObject Deck(ReportStep.Part eq, ReportStep.Part em, JsonObject? beside, bool two)
    {
        var (e, q) = (Keyed(em.Deck), Keyed(eq.Deck));
        var slides = new List<JsonObject>();
        int next = 0;
        foreach (var (key, slide) in e)
        {
            int at = q.FindIndex(next, s => s.Key == key);
            // what only the equations have comes where they have it
            if (at >= 0) { for (; next < at; next++) slides.Add(Alone(q[next].Slide, two ? ByVersion.Eq : ByResult.Eq, EmStep.EmModel)); next = at + 1; }
            if (at < 0) slides.Add(Alone(slide, two ? ByVersion.Em : ByResult.Em, EmStep.EqModel));
            else slides.AddRange(Pair(slide, q[at].Slide, two, eq.Name, em.Name));
        }
        slides.AddRange(q.Skip(next).Select(s => Alone(s.Slide, two ? ByVersion.Eq : ByResult.Eq, EmStep.EmModel)));
        // after the results and the line-up of both
        if (beside is not null) slides.Insert(slides.FindLastIndex(s => (string)s["title"]! is var t && (t.StartsWith("Requirements and result", StringComparison.Ordinal) || t.StartsWith("Line-up", StringComparison.Ordinal))) is var last and >= 0 ? last + 1 : Math.Min(1, slides.Count), beside);
        var deck = (JsonObject)em.Deck.DeepClone();
        string[] cover = ((string)deck["subtitle"]!).Split('\n');
        deck["title"] = eq.Deck["title"]!.DeepClone();
        deck["subtitle"] = string.Join('\n', [.. cover.Take(2), two ? "Two versions, each on the model it was tuned on" : "One design, simulated on both models", $"{em.On}. Bench: {em.Bench}", $"{EmStep.EqModel}. Bench: {eq.Bench}"]);
        deck["slides"] = new JsonArray([.. slides.Select(s => (JsonNode)s)]);
        return deck;
    }

    /// <summary>The part with the files its pictures draw under names of their own: the other's build writes the same names.</summary>
    internal static ReportStep.Part Kept(ReportStep.Part part, string tag)
    {
        string folder = Designer.Staging!;
        foreach (var argv in Items(part.Deck).Select(i => i["picture"]).OfType<JsonArray>())
            for (int k = 0; k < argv.Count; k++)
                if ((string?)argv[k] is { } arg && arg.Contains(folder, StringComparison.Ordinal))
                    argv[k] = Regex.Replace(arg, Regex.Escape(folder) + @"[\\/]([^,\\/]+)", m =>
                    {
                        string to = Path.Combine(folder, $"{tag}-{m.Groups[1].Value}");
                        File.Copy(m.Value, to, true);
                        return to;
                    });
        return part;
    }

    private static IEnumerable<JsonObject> Items(JsonObject deck) => ((JsonArray)deck["slides"]!).OfType<JsonObject>().SelectMany(ItemsOf);
    private static IEnumerable<JsonObject> ItemsOf(JsonObject slide) => (slide["items"] as JsonArray ?? []).OfType<JsonObject>();

    private static List<(string Key, JsonObject Slide)> Keyed(JsonObject deck)
    {
        var seen = new Dictionary<string, int>();
        return [.. ((JsonArray)deck["slides"]!).OfType<JsonObject>().SelectMany(Halves).Select(s =>
        {
            string title = (string)s["title"]!;
            seen[title] = seen.GetValueOrDefault(title) + 1;
            return ($"{title}#{seen[title]}", s);
        })];
    }

    /// <summary>Loadlines and the loads below them are two slides here: with both in each they are too small to read on one.</summary>
    private static JsonObject[] Halves(JsonObject slide)
    {
        string title = (string)slide["title"]!, takeaway = (string?)slide["takeaway"] ?? "";
        if (!title.Contains("oadlines", StringComparison.Ordinal) || !takeaway.Contains("Smith charts:", StringComparison.Ordinal)) return [slide];
        var items = ItemsOf(slide).ToList();
        bool Chart(JsonObject i) => (i["picture"] as JsonArray)?.Any(v => (string?)v == "smith") == true;
        JsonObject Half(string named, string said, Func<JsonObject, bool> of)
        {
            var s = (JsonObject)slide.DeepClone();
            (s["title"], s["takeaway"]) = (named, said);
            s["items"] = new JsonArray([.. items.Where(of).Select(i =>
            {
                var o = (JsonObject)i.DeepClone();
                // a chart's heading stands over the loadline above it
                if (Chart(i) && o["heading"] is null) o["heading"] = items.FirstOrDefault(j => (int?)j["column"] == (int?)i["column"] && j["heading"] is not null)?["heading"]?.DeepClone();
                return (JsonNode)o;
            })]);
            return s;
        }
        bool Line(JsonObject i) => i["picture"] is not null && !Chart(i);
        string loads = title.StartsWith("Loadlines and loads", StringComparison.Ordinal) ? title.Replace("Loadlines and loads", "Loads", StringComparison.Ordinal) : title.Replace("loadlines", "loads", StringComparison.Ordinal);
        return [Half(title.Replace("Loadlines and loads", "Loadlines", StringComparison.Ordinal), Regex.Replace(takeaway, @"\s*Smith charts: [^.]*\.", ""), Line), Half(loads, takeaway, i => !Line(i))];
    }

    private static JsonObject Alone(JsonObject slide, string whose, string other)
    {
        var s = (JsonObject)slide.DeepClone();
        string title = (string)s["title"]!, mark = (string?)s["mark"] ?? "";
        if (mark.Length == 0 && title is "How it was solved" or "3D EM solves") return s;
        // a run one of the two has not had is said
        bool run = title.Contains("predistortion", StringComparison.OrdinalIgnoreCase) || title.Contains("average performance", StringComparison.OrdinalIgnoreCase);
        s["mark"] = (mark.Length == 0 ? whose : mark) + (run ? $"; {other}: not run" : "");
        return s;
    }

    private static JsonObject[] Pair(JsonObject em, JsonObject eq, bool two, string nameEq, string nameEm)
    {
        string mark = (string?)em["mark"] ?? "", its = (string?)eq["mark"] ?? "", title = (string)em["title"]!;
        // on one footing, what differs is the design; otherwise it is what each was simulated on
        bool alike = mark.Length == 0 && its.Length == 0 || mark == its || mark == OnOther;
        var names = two && alike ? ByVersion : ByResult;
        bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b) || a is not null && b is not null && Plain(a, nameEm, nameEq) == Plain(b, nameEm, nameEq);

        var s = (JsonObject)em.DeepClone();
        if (mark.Length > 0 || its.Length > 0) s["mark"] = alike ? two ? "Both versions run on the " + EmStep.EqModel : its : $"{mark}; {EmStep.EqModel}";
        var (a, b) = (ItemsOf(em).ToList(), ItemsOf(eq).ToList());
        bool same = a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second)) && Same(em["takeaway"], eq["takeaway"]);
        if (same) { if (alike && its.Length > 0) s["mark"] = its; return [s]; }

        JsonObject[] Apart()
        {
            JsonObject One(JsonObject from, string whose, string marked)
            {
                var o = (JsonObject)from.DeepClone();
                o["title"] = $"{title}: {Low(whose)}";
                if (marked.Length > 0) o["mark"] = marked;
                return o;
            }
            return [One(em, names.Em, mark), One(eq, names.Eq, alike && two && its.Length > 0 ? OnOther : its)];
        }

        if (title.StartsWith("Result with digital", StringComparison.Ordinal)) return Apart();
        if (title == "Assumptions and open items")
        {
            // what both say, then each one's own under its name; what is open of two designs fills a slide
            JsonObject Part(int column, string head, IEnumerable<string> said) => new() { ["column"] = column, ["heading"] = head, ["bullets"] = Designer.Strings(said) };
            return [.. a.Zip(b).Select(p =>
            {
                string head = (string?)p.First["heading"] ?? "";
                string[] x = [.. (p.First["bullets"] as JsonArray ?? []).Select(v => (string)v!)], y = [.. (p.Second["bullets"] as JsonArray ?? []).Select(v => (string)v!)];
                var items = new[] { Part(0, "Both", x.Where(y.Contains)), Part(0, names.Em, x.Except(y)), Part(1, names.Eq, y.Except(x)) }.Where(i => ((JsonArray)i["bullets"]!).Count > 0);
                return new JsonObject { ["title"] = head == "Open" ? OpenItems : "Assumptions", ["columns"] = new JsonArray(1, 1), ["items"] = new JsonArray([.. items]) };
            })];
        }

        // two drawings of one kind that differ are beside each other where each is one picture, else on a slide each
        bool Drawn(JsonObject i) => (string?)i["picture"]?[0] == "render";
        if (a.Count == b.Count && a.Zip(b).Any(p => Drawn(p.First) && !Same(p.First, p.Second)) || a.Any(Drawn) && a.Count != b.Count)
        {
            if (a.Count != 1 || b.Count != 1 || ((JsonArray)a[0]["picture"]!).Any(v => (string?)v == "--drawing")) return Apart();
            JsonObject Half(JsonObject i, int column, string head) { var o = (JsonObject)i.DeepClone(); o["column"] = column; o["heading"] = head; return o; }
            s["columns"] = new JsonArray(1, 1);
            s["items"] = new JsonArray(Half(a[0], 0, names.Em), Half(b[0], 1, names.Eq));
            s["takeaway"] = Sentences((string?)em["takeaway"], (string?)eq["takeaway"], names);
            return [s];
        }

        var pairs = Paired(a, b);
        if (pairs is null) return Apart();
        double[] shares = em["columns"] is JsonArray { Count: > 0 } c ? [.. c.Select(Share)] : [1];
        double Width(int column) => (888 - 18 * (shares.Length - 1)) * shares[Math.Clamp(column, 0, shares.Length - 1)] / shares.Sum();
        // each reflection is drawn against the reference its own slide states
        bool oneChart = Chart(em) == Chart(eq), list = title is "Run it again" or "Models", wide = false;
        var items = new List<JsonObject>();
        // tables of one slide are laid out alike: each pair of columns side by side, with some of the other column's width where that takes it, or else a row for each
        var both1 = pairs.Where(p => p.Em?["table"] is JsonObject && p.Eq?["table"] is JsonObject && !Same(p.Em, p.Eq)).Select(p => (Em: (JsonObject)p.Em!["table"]!, Eq: (JsonObject)p.Eq!["table"]!, Column: (int?)p.Em["column"] ?? 0)).ToList();
        bool Beside(Func<int, double> width) => both1.All(t => Tables(t.Em, t.Eq, names, width(t.Column), Laid.Beside) is not null);
        Func<int, double> widths = Width;
        var laid = Laid.Either;
        if (!list && both1.Count > 0)
        {
            const double More = 1.35;
            if (Beside(Width)) laid = Laid.Beside;
            else if (shares.Length == 2 && Math.Abs(shares[0] - shares[1]) < 0.01 && both1.Select(t => t.Column).Distinct().Count() == 1 && Beside(_ => 870 * More / (1 + More)))
            {
                (laid, widths) = (Laid.Beside, _ => 870 * More / (1 + More));
                s["columns"] = both1[0].Column == 0 ? new JsonArray(More, 1) : new JsonArray(1, More);
            }
            else if (both1.All(t => Tables(t.Em, t.Eq, names, 0, Laid.Under) is not null)) laid = Laid.Under;
        }
        foreach (var (x, y) in pairs)
        {
            if (x is null || y is null)
            {
                var only = (JsonObject)(x ?? y)!.DeepClone();
                string whose = x is null ? names.Eq : names.Em;
                only["heading"] = (string?)only["heading"] is { } h ? $"{h}: {whose}" : whose;
                items.Add(only);
                continue;
            }
            if (Same(x, y)) { items.Add((JsonObject)x.DeepClone()); continue; }
            int column = (int?)x["column"] ?? 0;
            var o = (JsonObject)x.DeepClone();
            if ((string?)x["heading"] != (string?)y["heading"]) o["heading"] = Headed((string?)x["heading"] ?? "", (string?)y["heading"] ?? "");
            if (x["caption"] is not null || y["caption"] is not null) o["caption"] = Sentences((string?)x["caption"], (string?)y["caption"], names);
            if (x["table"] is JsonObject tx && y["table"] is JsonObject ty)
            {
                var joined = list ? Listed(tx, ty, names, two && title != "Models") : Tables(tx, ty, names, widths(column), laid, shares.Length > 2);
                if (joined is null) return Apart();
                o["table"] = joined;
            }
            else if (x["text"] is not null) o["text"] = Sentences((string?)x["text"], (string?)y["text"], names);
            else if (x["bullets"] is JsonArray bx && y["bullets"] is JsonArray by) o["bullets"] = Designer.Strings(Lines([.. bx.Select(v => (string)v!)], [.. by.Select(v => (string)v!)], names));
            else if (x["figures"] is JsonArray fx && y["figures"] is JsonArray fy) o["figures"] = Figures(fx, fy);
            else if (x["picture"] is JsonArray px && y["picture"] is JsonArray py)
            {
                var (one, both) = Plots(px, py, names, oneChart);
                if (one is not null)
                {
                    o["picture"] = one;
                    string said = $"Solid: {Low(names.Em)}. Dashed: {Low(names.Eq)}.";
                    if (one.Any(v => ((string?)v)?.Contains("glyphcolor=", StringComparison.Ordinal) == true)) said = said.Replace("Solid:", "Solid, darker marks:", StringComparison.Ordinal).Replace("Dashed:", "Dashed, paler marks:", StringComparison.Ordinal);
                    if (one.Any(v => ((string?)v)?.Contains("line=dashed", StringComparison.Ordinal) == true)) o["caption"] = (string?)o["caption"] is { } was ? $"{was} {said}" : said;
                }
                else
                {
                    var second = (JsonObject)y.DeepClone();
                    (o["picture"], second["picture"]) = (both!.Value.Em, both.Value.Eq);
                    string head = (string?)x["heading"] is { } h ? h + ": " : "", other = (string?)y["heading"] is { } g ? g + ": " : "";
                    (o["heading"], second["heading"]) = (head + names.Em, other + names.Eq);
                    // four pictures under each other are too small to read
                    if (shares.Length > 1 && a.Count(i => i["picture"] is not null && ((int?)i["column"] ?? 0) == column) > 1) return Apart();
                    if (shares.Length == 1) { wide = true; second["column"] = 1; } else second["column"] = column;
                    items.Add(o); items.Add(second);
                    continue;
                }
            }
            else return Apart();
            items.Add(o);
        }
        if (wide) s["columns"] = new JsonArray(1, 1);
        if ((bool?)em["large"] == true && !Same(em["takeaway"], eq["takeaway"])) s["large"] = false;
        // the result's figures say both already
        s["takeaway"] = title == "Requirements and result" ? Whose(names.Em, (string?)em["takeaway"] ?? "") : Sentences((string?)em["takeaway"], (string?)eq["takeaway"], names);
        s["items"] = new JsonArray([.. items.Select(i => (JsonNode)i)]);
        return [s];
    }

    private static string Chart(JsonObject slide) => Regex.Match((string?)slide["takeaway"] ?? "", @"Smith charts: [^.]*").Value;

    /// <summary>Each item with its fellow: by its place where both slides have the same kinds of them, else by its heading. Null where more than two have none.</summary>
    private static List<(JsonObject? Em, JsonObject? Eq)>? Paired(List<JsonObject> a, List<JsonObject> b)
    {
        static string Kind(JsonObject i) => new[] { "table", "text", "bullets", "figures", "picture" }.FirstOrDefault(k => i[k] is not null) ?? "";
        if (a.Count == b.Count && a.Zip(b).All(p => Kind(p.First) == Kind(p.Second))) return [.. a.Zip(b).Select(p => ((JsonObject?)p.First, (JsonObject?)p.Second))];
        // what has no heading is known by its place alone
        if (a.Concat(b).Any(i => Kind(i) == "text" && i["heading"] is null)) return null;
        var left = b.ToList();
        var pairs = new List<(JsonObject?, JsonObject?)>();
        foreach (var i in a)
        {
            var y = left.FirstOrDefault(j => Kind(j) == Kind(i) && (string?)j["heading"] == (string?)i["heading"]);
            if (y is not null) left.Remove(y);
            pairs.Add((i, y));
        }
        pairs.AddRange(left.Select(j => ((JsonObject?)null, (JsonObject?)j)));
        return pairs.Count(p => p.Item1 is null || p.Item2 is null) > 2 ? null : pairs;
    }

    // ── words ───────────────────────────────────────────────────────────────────

    /// <summary>What both say, once, then what each says for itself.</summary>
    internal static string? Sentences(string? em, string? eq) => Sentences(em, eq, ByResult);
    private static string? Sentences(string? em, string? eq, Names names)
    {
        if (em == eq || eq is null) return em;
        if (em is null) return $"{names.Eq}: {eq}";
        static string[] Cut(string s) => [.. Regex.Split(s, @"(?<=[.;])\s+(?=\p{Lu}|\(|3D )").Where(v => v.Length > 0)];
        var (a, b) = (Cut(em), Cut(eq));
        static string Ended(string s) => s.Length == 0 || char.IsPunctuation(s[^1]) ? s : s + ".";
        string both = string.Join(' ', a.Where(b.Contains)), one = string.Join(' ', a.Where(v => !b.Contains(v))), two = string.Join(' ', b.Where(v => !a.Contains(v)));
        return string.Join(' ', new[] { one.Length > 0 ? Whose(names.Em, Ended(one)) : "", two.Length > 0 ? Whose(names.Eq, both.Length > 0 ? Ended(two) : two) : "", both }.Where(v => v.Length > 0));
    }

    /// <summary>What one of them says, under its name; a sentence that begins with its model's name is not given it twice.</summary>
    private static string Whose(string name, string text)
    {
        foreach (string model in new[] { EmStep.EmModel, EmStep.EqModel })
            if (name.EndsWith(model, StringComparison.Ordinal) && text.StartsWith(model + ": ", StringComparison.Ordinal)) text = char.ToUpperInvariant(text[model.Length + 2]) + text[(model.Length + 3)..];
        return $"{name}: {text}";
    }

    /// <summary>One heading of two that begin alike: "Main drain: 5.2 Ω at 122 MHz; Equation-based: 5.3 Ω at 130 MHz".</summary>
    private static string Headed(string em, string eq)
    {
        int same = 0;
        while (same < em.Length && same < eq.Length && em[same] == eq[same]) same++;
        same = same == 0 ? 0 : em.LastIndexOf(' ', Math.Min(same, em.Length) - 1) + 1;
        return $"{em}; {EmStep.EqBased}: {eq[(same < 4 ? 0 : same)..]}";
    }

    private static IEnumerable<string> Lines(string[] em, string[] eq, Names names) =>
        [.. em.Where(eq.Contains), .. em.Where(v => !eq.Contains(v)).Select(v => Whose(names.Em, v)), .. eq.Where(v => !em.Contains(v)).Select(v => Whose(names.Eq, v))];

    /// <summary>The key figures on 3D EM against their goals, what the equations give under each.</summary>
    internal static JsonArray Figures(JsonArray em, JsonArray eq)
    {
        var all = new JsonArray();
        // DPD may have been run at the band's centre in one and over the band in the other: one figure still, which says at what
        const string Dpd = "ACLR with DPD";
        static string? Label(JsonObject f) => (string?)f["label"] is var l && l == ReportStep.PathLossLabel ? ReportStep.PathLabel : l == ReportStep.OneLossLabel ? ReportStep.OneLabel : l;
        static string Carrier(JsonObject f) => Regex.Match(Label(f) ?? "", @", NR \d+ MHz$").Value;
        var dpdEq = eq.OfType<JsonObject>().FirstOrDefault(f => Label(f)?.StartsWith(Dpd, StringComparison.Ordinal) == true);
        var dpdEm = em.OfType<JsonObject>().FirstOrDefault(f => Label(f)?.StartsWith(Dpd, StringComparison.Ordinal) == true && (dpdEq is null || Carrier(f) == Carrier(dpdEq)));
        if (dpdEm is null || dpdEq is null || Label(dpdEm) == Label(dpdEq)) dpdEm = dpdEq = null;
        foreach (var f in em.OfType<JsonObject>())
        {
            var o = (JsonObject)f.DeepClone();
            if (eq.OfType<JsonObject>().FirstOrDefault(g => Label(g) == Label(f)) is { } its && (string?)its["value"] != (string?)f["value"])
                o["goal"] = $"{EmStep.EqBased}: {its["value"]}{((string?)f["goal"] is { } goal ? $"\n{goal}" : "")}";
            if (f == dpdEm) o["goal"] = $"{EmStep.EqBased}: {dpdEq!["value"]}{Label(dpdEq)![Dpd.Length..^Carrier(dpdEq).Length]}{((string?)f["goal"] is { } its1 ? $"\n{its1}" : "")}";
            all.Add(o);
        }
        foreach (var g in eq.OfType<JsonObject>().Where(g => g != dpdEq && em.OfType<JsonObject>().All(f => Label(f) != Label(g))))
        {
            var o = (JsonObject)g.DeepClone();
            o["goal"] = $"{EmStep.EqBased} only{((string?)g["goal"] is { } goal ? $"\n{goal}" : "")}";
            all.Add(o);
        }
        return all;
    }

    // ── tables ──────────────────────────────────────────────────────────────────

    private static string[] Row(JsonNode? r) => [.. (r as JsonArray ?? []).Select(v => (string?)v ?? "")];

    /// <summary>One table of both: a column they do not agree on is two, side by side; where that is too wide and few rows differ, such a row is two. Null where neither is to be read.</summary>
    internal static JsonObject? Tables(JsonObject em, JsonObject eq, double width) => Tables(em, eq, ByResult, width, Laid.Either);
    private enum Laid { Either, Beside, Under }
    private static JsonObject? Tables(JsonObject em, JsonObject eq, Names names, double width, Laid laid, bool narrow = false)
    {
        string[] head = Row(em["columns"]);
        if (!head.SequenceEqual(Row(eq["columns"]))) return null;
        var (a, b) = (((JsonArray)em["rows"]!).Select(Row).ToList(), ((JsonArray)eq["rows"]!).Select(Row).ToList());
        // rows go by the first column that names them: one that is not a count, and has each name once
        int key = Enumerable.Range(0, head.Length).FirstOrDefault(k => new[] { a, b }.All(t => t.All(r => k < r.Length && r[k].Length > 0 && !double.TryParse(r[k], NumberStyles.Float, CultureInfo.InvariantCulture, out _)) && t.Select(r => r[k]).Distinct().Count() == t.Count), -1);
        List<(string[]? Em, string[]? Eq)> rows = [];
        if (key < 0)
        {
            if (a.Count != b.Count) return null;
            rows = [.. a.Zip(b).Select(p => ((string[]?)p.First, (string[]?)p.Second))];
        }
        else
        {
            foreach (string[] r in a) rows.Add((r, b.FirstOrDefault(v => v[key] == r[key])));
            foreach (string[] r in b.Where(r => a.All(v => v[key] != r[key]))) rows.Add((null, r));
        }
        if (rows.Count(r => r.Em is null || r.Eq is null) > Math.Max(2, rows.Count / 2)) return null;
        static string At(string[]? r, int k) => r is not null && k < r.Length ? r[k] : "";
        // a running number is the row's place, not a value of it
        bool Differs(int k) => k != key && !(k == 0 && key > 0) && rows.Any(r => At(r.Em, k) != At(r.Eq, k));
        string Once(int k, (string[]? Em, string[]? Eq) r) => At(r.Em, k) is { Length: > 0 } v ? v : At(r.Eq, k);
        JsonObject Made(IEnumerable<string> columns, IEnumerable<string[]> of) => new() { ["columns"] = Designer.Strings(columns), ["rows"] = new JsonArray([.. of.Select(r => (JsonNode)Designer.Strings(r))]) };

        if (laid != Laid.Under) foreach (var (mark, other) in new[] { (EmStep.EmBased, EmStep.EqBased), (EmStep.EmBased.Replace("-", "-\n"), EmStep.EqBased.Replace("-", "-\n")) })
        {
            string[] columns = [.. Enumerable.Range(0, head.Length).SelectMany(k => Differs(k) ? [head[k].Length > 0 ? $"{head[k]}\n{mark}" : mark, (head[k].Length > 0 ? "\n" : "") + other] : new[] { head[k] })];
            string[][] cells = [.. rows.Select(r => (string[])[.. Enumerable.Range(0, head.Length).SelectMany(k => Differs(k) ? [At(r.Em, k), At(r.Eq, k)] : new[] { Once(k, r) })])];
            // about what the letters take; the names of the rows may be cut a little
            double room = Enumerable.Range(0, columns.Length).Sum(k => 10 + 4.9 * Math.Min(k == 0 ? 24 : 60, cells.Select(r => r[k].Length).Concat(columns[k].Split('\n').Select(v => v.Length)).Max()));
            if (room <= width) return Made(columns, cells);
        }
        if (laid == Laid.Beside || rows.Count(r => Enumerable.Range(0, head.Length).Any(k => Differs(k) && At(r.Em, k) != At(r.Eq, k))) > 5) return null;
        // where the columns are narrow the longer names would be cut: the rows that differ stand under a line that says whose they are
        if (narrow && key == 0 && rows.Max(r => Once(0, r).Length) > 5)
        {
            bool Alike((string[]? Em, string[]? Eq) r) => Enumerable.Range(0, head.Length).All(k => !Differs(k) || At(r.Em, k) == At(r.Eq, k));
            IEnumerable<string[]> Its(string mark, Func<(string[]? Em, string[]? Eq), string[]?> of) => rows.Where(r => !Alike(r)).Select(of).OfType<string[]>().Select(r => (string[])["  " + r[0], .. r[1..]]).Prepend([mark]);
            return Made(head, [.. rows.Where(Alike).Select(r => r.Em!), .. Its(EmStep.EmBased, r => r.Em), .. Its(EmStep.EqBased, r => r.Eq)]);
        }
        return Made(head, rows.SelectMany(r => Enumerable.Range(0, head.Length).All(k => !Differs(k) || At(r.Em, k) == At(r.Eq, k)) ? [[.. Enumerable.Range(0, head.Length).Select(k => Once(k, r))]]
            : new[] { (EmStep.EmBased, r.Em), (EmStep.EqBased, r.Eq) }.Where(v => v.Item2 is not null).Select(v => (string[])[$"{v.Item2![0]}, {v.Item1}", .. v.Item2[1..]])));
    }

    /// <summary>A list of both: a line that is the same stands once, the others say whose they are.</summary>
    private static JsonObject? Listed(JsonObject em, JsonObject eq, Names names, bool two)
    {
        if (!Row(em["columns"]).SequenceEqual(Row(eq["columns"]))) return null;
        var (a, b) = (((JsonArray)em["rows"]!).Select(Row).ToList(), ((JsonArray)eq["rows"]!).Select(Row).ToList());
        string Whose(string[] r, string whose) => r[0].Contains("-based", StringComparison.Ordinal) ? r[0] : $"{r[0]}, {whose}";
        var rows = new List<string[]>();
        foreach (string[] r in a) rows.Add(b.Any(r.SequenceEqual) ? r : [Whose(r, two ? "tuned on " + EmStep.EmBased : EmStep.EmBased), .. r[1..]]);
        foreach (string[] r in b.Where(r => !a.Any(r.SequenceEqual))) rows.Add([two ? $"{r[0]}, tuned on {EmStep.EqBased}" : Whose(r, EmStep.EqBased), .. r[1..]]);
        return new() { ["columns"] = em["columns"]!.DeepClone(), ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode)Designer.Strings(r))]) };
    }

    // ── pictures ────────────────────────────────────────────────────────────────

    private static string? Of(string trace, string key) => Regex.Match(trace, $"(?:^|,){key}=(\"[^\"]*\"|[^,]*)") is { Success: true } m ? m.Groups[1].Value : null;
    private static string With(string trace, string key, string value) => Of(trace, key) is null ? $"{trace},{key}={value}" : Regex.Replace(trace, $"(^|,){key}=(\"[^\"]*\"|[^,]*)", m => $"{m.Groups[1].Value}{key}={value}");

    /// <summary>Both plots in one, the equations dashed in the same colours, or where that is too full or their charts have different references, one each on the same axes.</summary>
    internal static (JsonArray? One, (JsonArray Em, JsonArray Eq)? Both) Plots(JsonArray em, JsonArray eq, bool oneChart = true) => Plots(em, eq, ByResult, oneChart);
    private static (JsonArray? One, (JsonArray Em, JsonArray Eq)? Both) Plots(JsonArray em, JsonArray eq, Names names, bool oneChart)
    {
        var (ta, oa) = Parts(em);
        var (tb, ob) = Parts(eq);
        if ((string?)em[0] != "plot" || (string?)eq[0] != "plot" || !oa.Select(v => v.Option).SequenceEqual(ob.Select(v => v.Option))) return (null, ((JsonArray)em.DeepClone(), (JsonArray)eq.DeepClone()));
        // an axis reaches as far as either needs
        var options = oa.Zip(ob).SelectMany(p => new[] { p.First.Option, Wider(p.First.Value, p.Second.Value) }).ToArray();
        // a curve both have, such as a device's own, is drawn once
        // and so are the current curves behind a loadline, of one device in both
        bool Behind(string t) => Of(t, "cube") == "iv" && tb.Any(u => With(u, "file", "") == With(t, "file", ""));
        bool Shared(string t) => Behind(t) || tb.Any(u => Of(u, "cube") == Of(t, "cube") && With(u, "file", "") == With(t, "file", "") && File.ReadAllBytes(Of(u, "file")!).AsSpan().SequenceEqual(File.ReadAllBytes(Of(t, "file")!)));
        var shared = ta.Where(Shared).ToList();
        var its = tb.Where(u => !shared.Any(t => Of(u, "cube") == Of(t, "cube") && With(u, "file", "") == With(t, "file", ""))).ToList();
        bool smith = em.Any(v => (string?)v == "smith"), sameKind = oa.Zip(ob).All(p => !p.First.Option.Contains("type", StringComparison.Ordinal) || p.First.Value == p.Second.Value);
        if (!sameKind || smith && !oneChart || ta.Count - shared.Count + its.Count > Curves) return (null, (Made(em, ta, options), Made(eq, tb, options)));
        string[] colors = ["red", "blue", "green", "orange", "purple", "teal"];
        string Colored(string t, int k) => Of(t, "color") is null ? With(t, "color", colors[k % colors.Length]) : t;
        string Named(string t) => (Of(t, "label") ?? Of(t, "cube") ?? "").Trim('"');
        var all = ta.Select((t, k) => shared.Contains(t) ? t : With(Colored(t, k), "label", $"\"{Named(t)}\"")).ToList();
        foreach (string u in its)
        {
            string t = With(With(Colored(u, tb.IndexOf(u)), "line", "dashed"), "label", $"\"{Named(u)}\"");
            // the caption says what a dashed line is: a curve named as its fellow needs no entry of its own
            // nor do the current curves behind a loadline
            if (Of(u, "cube") == "iv" || ta.Any(v => Named(v) == Named(u))) t = With(t, "legend", "off");
            // points on a chart: the paler ones are the equations'
            if (Of(t, "glyphcolor") is { } glyph) t = With(t, "glyphcolor", glyph switch { "blue" => "cornflower", "red" => "pink", "green" => "mint", _ => "gray" });
            all.Add(t);
        }
        return (Made(em, all, options), null);
    }

    private static JsonArray Made(JsonArray from, List<string> traces, string[] options) => new([.. new[] { "plot", (string)from[1]! }.Concat(traces.SelectMany(t => new[] { "--trace", t })).Concat(options).Select(v => (JsonNode)v)]);

    private static (List<string> Traces, List<(string Option, string Value)> Options) Parts(JsonArray argv)
    {
        var traces = new List<string>();
        var options = new List<(string, string)>();
        string file = (string)argv[1]!;
        for (int k = 2; k + 1 < argv.Count; k += 2)
        {
            string option = (string)argv[k]!, value = (string)argv[k + 1]!;
            if (option == "--trace") traces.Add(Of(value, "file") is null ? $"file={file},{value}" : value);
            else options.Add((option, value));
        }
        return (traces, options);
    }

    /// <summary>A column's share of the slide; a slide may state it as a whole number, which a cast to double refuses.</summary>
    internal static double Share(JsonNode? v) => double.Parse(v!.ToJsonString(), CultureInfo.InvariantCulture);

    /// <summary>The range that holds both, where the two are ranges.</summary>
    internal static string Wider(string a, string b)
    {
        const string Number = @"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?";
        var (x, y) = (Regex.Match(a, $"({Number}):({Number})"), Regex.Match(b, $"({Number}):({Number})"));
        if (a == b || !x.Success || !y.Success) return a;
        string Pick(int g, bool least) { var (p, q) = (x.Groups[g].Value, y.Groups[g].Value); return double.Parse(p, CultureInfo.InvariantCulture) <= double.Parse(q, CultureInfo.InvariantCulture) == least ? p : q; }
        return a[..x.Index] + Pick(1, true) + ":" + Pick(2, false) + a[(x.Index + x.Length)..];
    }

    // ── one drawing under two names ─────────────────────────────────────────────

    /// <summary>An item as text, with each file it draws replaced by what is in it, and the 3D EM version's name by the other's: two that read alike look alike.</summary>
    private static string Plain(JsonNode item, string nameEm, string nameEq)
    {
        if (item is not JsonObject o || o["picture"] is not JsonArray argv) return Renamed(item.ToJsonString(), nameEm, nameEq);
        var rest = (JsonObject)o.DeepClone();
        rest.Remove("picture");
        int drawing = argv.ToList().FindIndex(v => (string?)v == "--drawing");
        // a board's sheets are drawn from the layout alone; a package's print its parts' values
        bool sheet = drawing >= 0 && drawing + 1 < argv.Count && (string?)argv[drawing + 1] is not ("board" or "board-lines" or "line-list" or "metal-density" or "die-section");
        var said = argv.Select(v => Regex.Replace((string)v!, @"(?:(?<=file=)|^)([^,]+\.(?:npy|clay|c3d|json|s\dp|cnl))", m => File.Exists(m.Value) ? Contents(m.Value, sheet, nameEm, nameEq) : m.Value));
        return Renamed(rest.ToJsonString(), nameEm, nameEq) + string.Join('\n', said);
    }

    private static string Renamed(string text, string nameEm, string nameEq) => nameEm == nameEq ? text : text.Replace(nameEm, nameEq, StringComparison.Ordinal);

    /// <summary>What a drawing shows: its file and those of the cells placed in it; for a sheet with its schematic, whose values it prints.</summary>
    private static string Contents(string file, bool sheet, string nameEm, string nameEq)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string path)
        {
            if (!File.Exists(path) || !seen.Add(Path.GetFullPath(path))) return;
            if (path.EndsWith(".npy", StringComparison.Ordinal)) { sha.AppendData(File.ReadAllBytes(path)); return; }
            string text = File.ReadAllText(path);
            // a 3D view lists its schematic's variables: one that nothing in it is drawn from is not seen
            if (path.EndsWith(".c3d", StringComparison.Ordinal))
                text = Regex.Replace(text, "\"Name\": *\"(\\w+)\",\\s*\"Expression\": *\"[^\"]*\"", m => Regex.Matches(text, $@"\b{m.Groups[1].Value}\b").Count == 1 ? "" : m.Value);
            string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Renamed(text, nameEm, nameEq)));
            if (sheet && path.EndsWith(".clay", StringComparison.Ordinal)) Add(Path.Combine(dir, "..", "schematic", Path.GetFileNameWithoutExtension(path) + ".csch"));
            foreach (string cell in Regex.Matches(text, "\"CellRef\": *\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct())
                if (!cell.Contains(".generated-cells", StringComparison.Ordinal) && Path.GetFullPath(Path.Combine(dir, cell)) is var folder)
                    Add(Path.Combine(folder, "layout", Path.GetFileName(folder) + ".clay"));
        }
        Add(file);
        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
