// Which layer a Gerber file IS (docs/sonnet-briefs/brief-L4g-gerber-import-orchestration.md §2).
//
// NOTHING IN A GERBER FILE RELIABLY SAYS WHICH LAYER IT IS. That is the whole difficulty of importing
// a set, and R-L4g-5 answers it with a RANKED CASCADE rather than a guess — four sources, strongest
// first, and the rung that settled each file is reported so a confident answer and a plausible one are
// never presented as the same thing:
//
//   0. the .gbrjob job file      — settles set membership and identity together
//   1. %TF.FileFunction (X2)     — the file's own statement of what it is; what L4c's writer emits
//   2. a .ctech GerberSuffix     — ours too, and it closes the loop against a technology already held
//   3. a generic name/extension heuristic — the one that can be CONFIDENTLY WRONG, so it is flagged
//   4. the shared layer-mapping dialog for whatever is left (GerberImport, not this file)
//
// The rung-3 table is DATA, not a chain of ifs, and it is GENERIC: patterns for what a layer IS, never
// a table keyed to a particular tool's or vendor's private naming, which root CLAUDE.md
// §"Commercial Vendor References" forbids outright.

namespace CircuitRF.Design.Layout.Interchange;

/// <summary>Which rung of R-L4g-5's cascade identified a file. Ordered strongest first, so a
/// comparison reads as "at least as strong as".</summary>
public enum GerberLayerRung
{
    JobFile,
    FileFunction,
    TechnologySuffix,
    Heuristic,
    Unidentified,
}

/// <summary>A parsed <c>FileFunction</c> value — <c>Copper,L2,Inr,Signal</c>, <c>Soldermask,Top</c>,
/// <c>Profile,NP</c>. <see cref="CopperIndex"/> is the copper layer's POSITION IN THE STACK, which is
/// what R-L4g-10 depends on and the single most valuable thing this attribute carries.</summary>
public sealed record GerberFileFunction(string Kind, string? Side, int? CopperIndex, string Raw);

/// <summary>What one artwork (or drill) file was decided to be, and on what authority.</summary>
public sealed record GerberLayerIdentity(
    string FilePath,
    string Extension,
    GerberLayerRung Rung,
    string LayerName,
    string? FileFunction,
    string? Purpose,
    string? Side,
    int? CopperIndex,
    LayerKey? DestLayer)
{
    public string FileName => Path.GetFileName(FilePath);

    /// <summary>A drill file bound to a via layer other drill files of the set land on too: it adds its holes to that
    /// layer rather than taking a layer of its own.</summary>
    public bool SharesDrillLayer { get; init; }

    /// <summary>R-L4g-5's flag: rung 3 is the one that can be confidently wrong, so anything identified
    /// there is reported AS A GUESS by name.</summary>
    public bool IsGuess => Rung == GerberLayerRung.Heuristic;

    public bool IsConductor => string.Equals(Purpose, GerberLayerCascade.ConductorPurpose, StringComparison.Ordinal);
}

public static class GerberLayerCascade
{
    public const string ConductorPurpose = "conductor";
    public const string DrillPurpose = "drill";

    /// <summary>The name a layer nothing identified gets — the dialog's row, and the name the user sees
    /// when they have to answer for it.</summary>
    public const string UnidentifiedPurpose = "drawing";

    /// <summary>
    /// Whether a drawing layer is one of the NON-CONDUCTOR artwork kinds a fabrication set carries —
    /// mask, paste, legend, the fabrication and assembly drawings, the outline, the drill map.
    /// </summary>
    /// <remarks>
    /// <b>This decides a SENTENCE and never a stackup</b>, which is the whole reason it may read a
    /// name at all. Guessing a conductor from a name is the costly wrong guess and this file refuses
    /// it everywhere; guessing that "Soldermask Top" is not a plane costs, at worst, a line of text
    /// that should not have been printed — the same bargain <c>GerberImport.IsMaskPasteOrLegend</c>
    /// already states for its own sentence.
    ///
    /// <para><b>The names it matches are the ones THIS CASCADE PRODUCES</b> (<see cref="Patterns"/>'s
    /// own <c>LayerName</c> column), not a table of conventions, so a layer table written by an
    /// import and a layer table written by hand are asked the same question. The declared
    /// <c>FileFunction</c> outranks the name wherever there is one.</para>
    /// </remarks>
    public static bool IsNonConductorArtwork(string? fileFunction, string? layerName)
    {
        if (fileFunction is { Length: > 0 } fn)
        {
            string kind = fn.Split(',')[0].Trim();
            foreach (string known in DeclaredNonConductorKinds)
                if (kind.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
        }

        if (layerName is not { Length: > 0 } name) return false;

        foreach (string known in NonConductorNames)
            if (name.StartsWith(known, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    /// <summary>
    /// <see cref="IsNonConductorArtwork(string?, string?)"/>, also asking the layer's Gerber SUFFIX
    /// through the rung-3 table (field report, 2026-09-22).
    /// </summary>
    /// <remarks>
    /// <b>A layer named after its file's STEM says nothing about what it is.</b> An import made before
    /// the table knew the fabrication drawing named that layer after the file — the board's own part
    /// number with <c>FAB</c> glued to the end — and the suffix it recorded is the one word that says
    /// what the file was. Unasked, a fabrication drawing's drill chart and stackup table were
    /// reported as copper no conductor claims, right beside the plane that really was. The suffix
    /// goes through the SAME table an import reads a set by, so the two cannot disagree.
    /// </remarks>
    public static bool IsNonConductorArtwork(string? fileFunction, string? layerName, string? gerberSuffix)
    {
        if (IsNonConductorArtwork(fileFunction, layerName)) return true;
        if (gerberSuffix is not { Length: > 0 } suffix) return false;

        return Heuristic($"{layerName ?? "layer"}.{suffix}") is { } guess
               && string.Equals(guess.Purpose, UnidentifiedPurpose, StringComparison.Ordinal)
               && IsNonConductorArtwork(null, guess.LayerName);
    }

    private static readonly string[] DeclaredNonConductorKinds =
    [
        "Soldermask", "Paste", "SolderPaste", "Legend", "Profile", "AssemblyDrawing",
        "FabricationDrawing", "ArrayDrawing", "OtherDrawing", "Drillmap", "Glue", "Carbonmask",
        "Goldmask", "Heatsinkmask", "Peelablemask", "Silvermask", "Tinmask", "Vcut", "Vcutmap",
        "Depthrout", "Viafill", "Pads", "Other",
        // KindNames' own keys that name no copper. "Drawing" was missing (field report,
        // 2026-09-29): a set's documentation drawing — 601 shapes of dimensions and notes — was
        // reported as copper no conductor claims, beside a stackup whose copper was all attached.
        "Drawing", "Component", "Peelablesoldermask",
    ];

    /// <summary><see cref="Patterns"/>' own non-conductor <c>LayerName</c>s, as prefixes.</summary>
    private static readonly string[] NonConductorNames =
    [
        "Soldermask", "Paste", "Silk", "Legend", "Assembly", "Fabrication", "Outline", "Mechanical",
        "V-Cut", "Drill Map", "Drill",
        // The rest of KindNames' non-copper names — the claim above is that this list IS that
        // table's, and a name the cascade writes but this does not know is a documentation layer
        // reported as unclaimed copper ("Drawing", field report 2026-09-29).
        "Drawing", "Array Drawing", "Glue", "Carbon Mask", "Peelable Mask", "Via Fill",
        "Heatsink Mask", "Depth Rout", "Component",
    ];

    // ── The cascade ───────────────────────────────────────────────────────────

    /// <summary>
    /// Identifies one artwork file. <paramref name="jobFunction"/> is the <c>FileFunction</c> the set's
    /// job file gave for this path (rung 0), or null; <paramref name="read"/> supplies the file's own
    /// X2 attributes (rung 1); <paramref name="destTech"/> supplies the <c>GerberSuffix</c> aliases
    /// (rung 2). Everything else falls to the generic table (rung 3) and then to nothing at all.
    /// </summary>
    public static GerberLayerIdentity Identify(
        string filePath, GerberReadResult? read, string? jobFunction, Technology? destTech)
    {
        string extension = Path.GetExtension(filePath).TrimStart('.');

        // Rung 0 — the job file. It is the only source that can say a file belongs to this board at
        // all, so it outranks the file's own statement about itself.
        if (ParseFileFunction(jobFunction) is { } fromJob)
            return FromFunction(filePath, extension, GerberLayerRung.JobFile, fromJob, destTech);

        // Rung 1 — %TF.FileFunction. An explicit statement of what the file is, and what L4c's own
        // writer emits, so a file circuitRF produced is identified exactly with no heuristic involved.
        if (ParseFileFunction(read?.FileFunction) is { } fromX2)
            return FromFunction(filePath, extension, GerberLayerRung.FileFunction, fromX2, destTech);

        // Rung 2 — a .ctech layer whose GerberSuffix matches this file's extension. Export wrote
        // "<cell>.<GerberSuffix>", so import reads the suffix back to the same layer: the loop closes
        // against a technology the user already has.
        if (SuffixOwner(destTech, extension) is { } owner)
            return new GerberLayerIdentity(
                filePath, extension, GerberLayerRung.TechnologySuffix, owner.Name,
                owner.Interchange?.GerberFileFunction, PurposeOf(destTech, owner),
                SideOfName(owner.Name), CopperIndexOf(destTech, owner), owner.Key);

        // Rung 3 — the generic table. Flagged as a guess wherever it is reported.
        if (Heuristic(filePath) is { } guess)
            return guess with { DestLayer = NameOwner(destTech, guess.LayerName)?.Key };

        // Rung 4 — nothing identified it. The file's own base name is the only thing left to call it,
        // and GerberImport hands the row to the shared layer-mapping dialog.
        return new GerberLayerIdentity(
            filePath, extension, GerberLayerRung.Unidentified,
            Path.GetFileNameWithoutExtension(filePath) is { Length: > 0 } stem ? stem : "Unidentified",
            null, UnidentifiedPurpose, null, null, null);
    }

    /// <summary>The drill layer minted for one drill file. Drill data is never in doubt about what it
    /// is — the classification already settled that by content — so this is a naming decision, not a
    /// cascade. Rung 2 still applies: a technology that already declares a drill layer by suffix
    /// donates it, which is what keeps a re-import landing on the same layer as the first.</summary>
    public static GerberLayerIdentity IdentifyDrill(
        string filePath, string? fileFunction, Technology? destTech, string layerName)
    {
        string extension = Path.GetExtension(filePath).TrimStart('.');

        if (SuffixOwner(destTech, extension) is { } owner)
            return new GerberLayerIdentity(
                filePath, extension, GerberLayerRung.TechnologySuffix, owner.Name,
                fileFunction, DrillPurpose, null, null, owner.Key);

        return new GerberLayerIdentity(
            filePath, extension,
            fileFunction is { Length: > 0 } ? GerberLayerRung.FileFunction : GerberLayerRung.Heuristic,
            layerName, fileFunction, DrillPurpose, null, null,
            NameOwner(destTech, layerName)?.Key);
    }

    // ── FileFunction (rungs 0 and 1) ──────────────────────────────────────────

    /// <summary>Parses a <c>FileFunction</c> value into its kind, side and copper index. Returns null
    /// for null, blank, or a value whose first word means nothing here — an unknown function is NOT an
    /// identification, and pretending otherwise would put artwork on a layer named after a word nobody
    /// recognized.</summary>
    public static GerberFileFunction? ParseFileFunction(string? raw)
    {
        if (raw is not { Length: > 0 }) return null;
        var fields = raw.Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length == 0 || fields[0].Length == 0) return null;

        string kind = fields[0];
        string? side = null;
        int? copperIndex = null;

        if (kind.Equals("Copper", StringComparison.OrdinalIgnoreCase))
        {
            // Copper,L<n>,<Top|Inr|Bot>[,<Signal|Plane|Mixed|Hatched>]
            if (fields.Length > 1 && fields[1].StartsWith('L') &&
                int.TryParse(fields[1][1..], out int n) && n >= 1) copperIndex = n;
            if (fields.Length > 2) side = NormalizeSide(fields[2]);
        }
        else if (kind.Equals("Plated", StringComparison.OrdinalIgnoreCase) ||
                 kind.Equals("NonPlated", StringComparison.OrdinalIgnoreCase))
        {
            // Plated,<from>,<to>,<PTH|Blind|Buried> — a drill file's own function.
        }
        else if (fields.Length > 1)
        {
            side = NormalizeSide(fields[1]);
        }

        if (!IsKnownKind(kind)) return null;
        return new GerberFileFunction(kind, side, copperIndex, raw);
    }

    private static bool IsKnownKind(string kind) => KindNames.ContainsKey(kind);

    private static string? NormalizeSide(string field) => field.ToLowerInvariant() switch
    {
        "top" => "Top",
        "bot" or "bottom" => "Bot",
        "inr" or "inner" => "Inr",
        _ => null,
    };

    /// <summary>Every <c>FileFunction</c> first word this import understands, and the circuitRF layer
    /// name it becomes when the function carries no side. Names deliberately match the shipped starter
    /// technologies' own layer names, so a set imported next to one of those reconciles by NAME rather
    /// than minting a near-duplicate.</summary>
    private static readonly Dictionary<string, string> KindNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Copper"] = "Copper",
        ["Soldermask"] = "Soldermask",
        ["Legend"] = "Silk",
        ["Paste"] = "Paste",
        ["Glue"] = "Glue",
        ["Profile"] = "Outline",
        ["Plated"] = "Drill",
        ["NonPlated"] = "Drill",
        ["Drillmap"] = "Drill Map",
        ["Pads"] = "Pads",
        ["Component"] = "Component",
        ["Carbonmask"] = "Carbon Mask",
        ["Peelablesoldermask"] = "Peelable Mask",
        ["Viafill"] = "Via Fill",
        ["Heatsinkmask"] = "Heatsink Mask",
        ["Depthrout"] = "Depth Rout",
        ["Vcut"] = "V-Cut",
        ["Vcutmap"] = "V-Cut Map",
        ["AssemblyDrawing"] = "Assembly",
        ["ArrayDrawing"] = "Array Drawing",
        ["FabricationDrawing"] = "Fabrication",
        ["Drawing"] = "Drawing",
        ["Other"] = "Other",
    };

    private static GerberLayerIdentity FromFunction(
        string filePath, string extension, GerberLayerRung rung, GerberFileFunction fn, Technology? destTech)
    {
        string name = NameFor(fn);
        string? purpose =
            fn.Kind.Equals("Copper", StringComparison.OrdinalIgnoreCase) ? ConductorPurpose :
            fn.Kind.Equals("Plated", StringComparison.OrdinalIgnoreCase) ||
            fn.Kind.Equals("NonPlated", StringComparison.OrdinalIgnoreCase) ? DrillPurpose :
            UnidentifiedPurpose;

        // A destination layer that already declares this exact file function donates its key and name.
        // The IDENTITY still came from the file — the rung is unchanged — but reusing the existing
        // layer is what keeps a round trip landing back where it started.
        var owner = FunctionOwner(destTech, fn.Raw) ?? NameOwner(destTech, name) ?? SuffixOwner(destTech, extension);

        // The purpose comes from the FUNCTION, never from the donor layer: the shipped starter
        // technologies mark every layer "drawing", and letting that overwrite a declared Copper
        // function would silently drop the layer out of the stackup and out of the copper order.
        return new GerberLayerIdentity(
            filePath, extension, rung, owner?.Name ?? name, fn.Raw,
            purpose == UnidentifiedPurpose && owner is not null ? PurposeOf(destTech, owner) : purpose,
            fn.Side, fn.CopperIndex, owner?.Key);
    }

    /// <summary>The circuitRF layer name a parsed function becomes. Copper is named by its stack
    /// position when the function states one — <c>Copper,L2,Inr</c> is "Inner 1", the same spelling the
    /// shipped four-layer starter technology uses.</summary>
    public static string NameFor(GerberFileFunction fn)
    {
        string baseName = KindNames.TryGetValue(fn.Kind, out var known) ? known : fn.Kind;

        if (fn.Kind.Equals("Copper", StringComparison.OrdinalIgnoreCase))
            return fn.Side switch
            {
                "Top" => "Top Copper",
                "Bot" => "Bottom Copper",
                "Inr" => fn.CopperIndex is { } n && n >= 2 ? $"Inner {n - 1}" : "Inner Copper",
                _ => fn.CopperIndex is { } idx ? $"Copper L{idx}" : "Copper",
            };

        return fn.Side switch
        {
            "Top" => $"{baseName} Top",
            "Bot" => $"{baseName} Bottom",
            _ => baseName,
        };
    }

    // ── The generic table (rung 3) ────────────────────────────────────────────

    /// <summary>
    /// One row of R-L4g-5's rung-3 table: the word GROUPS that must all be satisfied by a file's name
    /// signature — one word from each group, so a row states "paste, on the bottom" once instead of
    /// once per spelling of "bottom" — what the layer then is, and which side it sits on.
    ///
    /// <para><b>Every row describes what a layer IS.</b> No row names a tool, a vendor or a product,
    /// and none may ever be added: this table is exactly the place a private naming convention would
    /// leak into the repo, and root <c>CLAUDE.md</c> §"Commercial Vendor References" forbids it
    /// outright.</para>
    /// </summary>
    /// <param name="IndexAfter">The word a stack NUMBER is read from — "inner 2", "layer 3". When it
    /// is set the row matches ONLY if a number actually follows that word, which is what keeps the
    /// broad rows below from claiming every file whose name happens to contain the word.</param>
    /// <param name="IndexOffset">Added to that number to get the inner-layer index, because the two
    /// conventions differ by exactly this: "inner 2" is already the second INNER layer, while "layer 2"
    /// counts the whole copper stack from the top and is therefore the FIRST inner layer.</param>
    /// <param name="OneIsTop">The stated number 1 is the TOP copper — a set that numbers every copper
    /// layer from the top, outer ones included, so no file of it says "top" or "bottom".</param>
    private sealed record NamePattern(
        string[][] WordGroups, string LayerName, string Purpose, string? Side,
        string? IndexAfter = null, int IndexOffset = 0, int MinIndex = 1, bool OneIsTop = false);

    // The side words, once. Grouping them is not tidying: they were written out row by row and "bot"
    // was missing from every row while "bottom", "back", "top" and "front" were present, so a set
    // spelling its sides the way the format's own FileFunction does ("Top"/"Bot") had its top layers
    // guessed and its bottom layers dropped to the mapping dialog — an asymmetry no one would choose
    // and nothing announced.
    private static readonly string[] TopWords = ["top", "front"];
    private static readonly string[] BotWords = ["bottom", "bot", "btm", "back"];

    // The abbreviated spellings of three functions, once each: "slk" for the silkscreen, "sm" and (beside a
    // side word) "sld" for the solder mask, "cop" for copper. All are short, so ContainsWord reads them as
    // whole words only. A set written entirely in these (TOP-COP, BTM-COP, TOP-SLD) identified nothing, so
    // its stackup had no copper and came out EMPTY (designer report, round 18).
    private static readonly string[] SilkWords = ["silk", "legend", "slk"];
    private static readonly string[] MaskWords = ["mask", "sm"];
    private static readonly string[] SidedMaskWords = ["mask", "sm", "sld"];
    private static readonly string[] CopperWords = ["copper", "cop"];
    // "sp" beside a side word is the paste stencil — the same two letters FunctionSideFamily already reads
    // off an extension (".spt"), here written into the name ("SP_Top").
    private static readonly string[] PasteWords = ["paste", "sp"];

    // Ordered: the FIRST match wins, so the more specific rows come first. "solder mask top" must be
    // tested before "top", and "paste" before "mask", because a paste file's name commonly says both.
    private static readonly NamePattern[] Patterns =
    [
        // A drill DRAWING is a dimensioned fabrication sheet with a tool legend beside the board, not
        // drill data — so it must not land on the layer the actual hits go to, where its legend table
        // extends the drill layer far outside the board outline. Ahead of the plain "drill" row.
        new([["drill", "hole", "holes"], ["drawing", "map", "legend", "chart"]], "Drill Map", UnidentifiedPurpose, null),
        new([["drill"]], "Drill", DrillPurpose, null),
        // A Gerber file of the holes, named for them ("HOLE.GBR"): a flash per hole, which is what the
        // drill-purpose artwork path builds its via entry from (designer feedback 02's fix).
        new([["hole", "holes"]], "Drill", DrillPurpose, null),
        // A Gerber file of the VIAS, named for them ("Via_1_2_3" — a flash per via, and the copper layers it
        // joins). Unread, a three-layer set's vias stayed a drawing layer and the stackup had no via entry to
        // make a barrel of them (designer report, round 20). The span the numbers state is read by
        // SpanFromName. "via" is three letters, so ContainsWord takes it as a whole word only.
        new([["via", "vias"]], "Drill", DrillPurpose, null),
        new([PasteWords, TopWords], "Paste Top", UnidentifiedPurpose, "Top"),
        new([PasteWords, BotWords], "Paste Bottom", UnidentifiedPurpose, "Bot"),
        new([SidedMaskWords, TopWords], "Soldermask Top", UnidentifiedPurpose, "Top"),
        new([SidedMaskWords, BotWords], "Soldermask Bottom", UnidentifiedPurpose, "Bot"),
        new([SilkWords, TopWords], "Silk Top", UnidentifiedPurpose, "Top"),
        new([SilkWords, BotWords], "Silk Bottom", UnidentifiedPurpose, "Bot"),
        // A silkscreen or mask that names no side is the component side's: a set with one of each
        // prints it there (SLK-NS / SM-NS on a four-layer set with parts on top only). A guess, and
        // reported as one like every rung-3 answer.
        new([SilkWords], "Silk Top", UnidentifiedPurpose, "Top"),
        new([MaskWords], "Soldermask Top", UnidentifiedPurpose, "Top"),

        // THE ASSEMBLY AND FABRICATION DRAWINGS. Both are declared file functions this file's own
        // KindNames table already names ("AssemblyDrawing" -> "Assembly", "FabricationDrawing" ->
        // "Fabrication"), and the spellings here are NameFor's own, so a set that DECLARES one and a
        // set that merely names one land on the same layer rather than on two near-duplicates.
        //
        // They were missing, and it costs more than a label (reported from the field, 2026-09-21:
        // besides the silkscreen, a real output set also ships a top and a bottom assembly drawing).
        // A land pattern draws its courtyard on whatever the technology
        // offers for the assembly role, and LandPatternLayers resolves that role by NAME when no
        // alias declares it — "Assembly Top" is a front-side name containing "assembly", so importing
        // one gives every hand-placed footprint on that board its courtyard outline. Unidentified,
        // the same file became a drawing layer with a generated name that matched nothing, and the
        // courtyard was omitted with a diagnostic nobody had a reason to read.
        //
        // "fab" is three characters and therefore whole-word only (ContainsWord's floor); "assy" and
        // "assembly" clear it as substrings. Neither row names a tool or a vendor: an assembly
        // drawing is what the layer IS.
        new([["assembly", "assy"], TopWords], "Assembly Top", UnidentifiedPurpose, "Top"),
        new([["assembly", "assy"], BotWords], "Assembly Bottom", UnidentifiedPurpose, "Bot"),
        new([["assembly", "assy"]], "Assembly", UnidentifiedPurpose, null),
        new([["fabrication", "fab"], TopWords], "Fabrication Top", UnidentifiedPurpose, "Top"),
        new([["fabrication", "fab"], BotWords], "Fabrication Bottom", UnidentifiedPurpose, "Bot"),
        new([["fabrication", "fab"]], "Fabrication", UnidentifiedPurpose, null),
        new([["outline"]], "Outline", UnidentifiedPurpose, null),
        new([["profile"]], "Outline", UnidentifiedPurpose, null),
        new([["keepout"]], "Outline", UnidentifiedPurpose, null),
        new([["edge"], ["cut", "cuts"]], "Outline", UnidentifiedPurpose, null),
        new([["board"], ["shape"]], "Outline", UnidentifiedPurpose, null),
        new([["frame"]], "Outline", UnidentifiedPurpose, null),
        new([["mechanical"]], "Mechanical", UnidentifiedPurpose, null),
        // The score lines a panel is broken along. It has a FileFunction of its own (KindNames spells
        // it "V-Cut"), so the name here is that one — a set declaring it and a set merely naming it
        // must land on the same layer. "vcut" clears ContainsWord's floor; the two-group row catches
        // the spellings that separate the letter, which Signature has already split apart.
        new([["vcut", "vscore"]], "V-Cut", UnidentifiedPurpose, null),
        new([["v"], ["cut", "score", "groove"]], "V-Cut", UnidentifiedPurpose, null),
        new([CopperWords, TopWords], "Top Copper", ConductorPurpose, "Top"),
        new([CopperWords, BotWords], "Bottom Copper", ConductorPurpose, "Bot"),
        new([TopWords, ["layer"]], "Top Copper", ConductorPurpose, "Top"),
        new([BotWords, ["layer"]], "Bottom Copper", ConductorPurpose, "Bot"),
        new([["copper"], ["inner"]], "Inner Copper", ConductorPurpose, "Inr"),
        new([["inner"], ["layer"]], "Inner Copper", ConductorPurpose, "Inr"),

        // A NUMBERED MID LAYER — "layer 2", "layer 3" — is copper, and without this row a six-layer
        // board imports as two copper layers and four unidentified drawing layers, which is not a
        // labelling nuisance: only conductors enter the stackup and the copper order, so four sixths
        // of the board silently leaves the part of the import the EM path reads.
        //
        // The row is LAST so every function row above it wins first (a "soldermask top" file says both
        // "mask" and, often, "layer"), and it matches only when a NUMBER follows the word, so a name
        // that merely contains "layer" is not read as copper. A set that numbers its mid layers this
        // way names its outer ones "top layer" / "bottom layer" — both matched above — so "layer 2" is
        // the second layer of the whole stack and hence the FIRST inner one, which is the -1.
        new([["layer"]], "Inner Copper", ConductorPurpose, "Inr", IndexAfter: "layer", IndexOffset: -1, MinIndex: 2),

        // A NUMBERED METAL — "MET-1" … "MET-4", "Metal2" — numbers the WHOLE copper stack from the top
        // and has no other word for the outer layers, so 1 is the top copper and the rest are inner
        // until NameBottomConductor renames the last one. Unread, a four-layer set of these named
        // nothing as copper and its Technology list offered no four-conductor stackup (designer
        // report, round 17). Two rows because the number is read after one exact word.
        new([["met"]], "Inner Copper", ConductorPurpose, "Inr", IndexAfter: "met", IndexOffset: -1, OneIsTop: true),
        new([["metal"]], "Inner Copper", ConductorPurpose, "Inr", IndexAfter: "metal", IndexOffset: -1, OneIsTop: true),
        // A NUMBERED SIGNAL LAYER — "Signal_01" … "Signal_03" — numbers the whole copper stack the same way,
        // planes included: a three-layer set named this way identified no copper at all and its stackup came
        // out EMPTY (designer report, round 20).
        new([["signal"]], "Inner Copper", ConductorPurpose, "Inr", IndexAfter: "signal", IndexOffset: -1, OneIsTop: true),
    ];

    /// <summary>
    /// The copper layers a via file's NAME says it joins — the first and last of the numbers that follow the
    /// word "via": <c>Via_1_2_3</c> is 1 to 3, <c>Via_2-3</c> is 2 to 3. Null when the name states fewer
    /// than two, which leaves the span to the file's own FileFunction or the through-hole default. Numbers
    /// count the copper stack from the top, as the numbered copper rows above read them.
    /// </summary>
    public static (int From, int To)? SpanFromName(string filePath)
    {
        string signature = Signature(Path.GetFileNameWithoutExtension(filePath));
        int at = signature.IndexOf(" via ", StringComparison.Ordinal);
        if (at < 0) at = signature.IndexOf(" vias ", StringComparison.Ordinal);
        if (at < 0) return null;

        var numbers = new List<int>();
        foreach (string word in signature[(at + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            if (!word.All(char.IsAsciiDigit)) break;
            if (int.TryParse(word, out int n) && n >= 1) numbers.Add(n);
        }
        if (numbers.Count < 2) return null;
        int from = numbers.Min(), to = numbers.Max();
        return from < to ? (from, to) : null;
    }

    /// <summary>
    /// The copper layers a DRILL file's name says it spans — the last two numbers of its name, with nothing but words
    /// after them: <c>board-1-2-laser.drl</c> is 1 to 2, <c>board-3-8.drl</c> 3 to 8, <c>board_1-10.drl</c> 1 to 10.
    /// That is how a set drilled by layer pair names its files, and on a ten-layer set it was the only statement of
    /// the span in the drill files (designer report, round 25). A number before the pair (<c>2024-05-17</c>) makes it
    /// no pair. A name a via FILE would carry (<c>Via_1_2_3</c>) is read as <see cref="SpanFromName"/> reads it, 1 to 3.
    /// The caller checks the two against the copper count; numbers count the copper stack from the top.
    /// </summary>
    public static (int From, int To)? DrillSpanFromName(string filePath)
    {
        if (SpanFromName(filePath) is { } via) return via;
        string stem = Path.GetFileNameWithoutExtension(filePath);
        var words = new string([.. stem.Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        int end = words.Count;
        while (end > 0 && !words[end - 1].Any(char.IsAsciiDigit)) end--;   // "laser", "blind", "drill" …
        if (end < 2) return null;

        static bool Number(string w) => w.Length <= 3 && w.All(char.IsAsciiDigit);
        if (!Number(words[end - 2]) || !Number(words[end - 1])) return null;
        if (end >= 3 && words[end - 3].All(char.IsAsciiDigit)) return null;

        int from = int.Parse(words[end - 2], System.Globalization.CultureInfo.InvariantCulture);
        int to = int.Parse(words[end - 1], System.Globalization.CultureInfo.InvariantCulture);
        return from >= 1 && from < to ? (from, to) : null;
    }

    private static GerberLayerIdentity? Heuristic(string filePath)
    {
        string extension = Path.GetExtension(filePath).TrimStart('.');
        string signature = Signature(Path.GetFileNameWithoutExtension(filePath) + " " + extension);

        foreach (var pattern in Patterns)
        {
            if (!pattern.WordGroups.All(g => g.Any(w => ContainsWord(signature, w)))) continue;

            int? index = pattern.Side == "Inr" ? NumberAfter(signature, pattern.IndexAfter ?? "inner") : null;
            // A row that reads its index from the name matches ONLY when the name states one, at or
            // above the row's own floor.
            if (pattern.IndexAfter is not null)
            {
                if (index is not { } stated || stated < pattern.MinIndex) continue;
                if (pattern.OneIsTop && stated == 1)
                    return new GerberLayerIdentity(
                        filePath, extension, GerberLayerRung.Heuristic, "Top Copper", null,
                        pattern.Purpose, "Top", null, null);
                index = stated + pattern.IndexOffset;
            }

            string name = index is { } n && n >= 1 ? $"Inner {n}" : pattern.LayerName;
            return new GerberLayerIdentity(
                filePath, extension, GerberLayerRung.Heuristic, name, null,
                pattern.Purpose, pattern.Side, null, null);
        }

        return ExtensionFamily(filePath, extension) ?? FunctionSideFamily(filePath, extension);
    }

    /// <summary>
    /// The conventional extension family, read STRUCTURALLY rather than as a lookup of names: an
    /// extension of the shape <c>g&lt;side&gt;&lt;function&gt;</c> spells out its own meaning —
    /// <c>t</c>/<c>b</c> for the side the artwork is on, then <c>l</c> for the copper layer, <c>s</c>
    /// for the solder mask, <c>o</c> for the silkscreen overlay and <c>p</c> for the paste stencil.
    /// <c>g</c> followed by digits is inner copper by number, and <c>gko</c>/<c>gm&lt;n&gt;</c> are the
    /// keep-out and mechanical drawings.
    ///
    /// <para>This is decomposition, not a vendor table: no tool or product is named, and the rule
    /// generalizes to extensions nobody has seen rather than enumerating ones somebody has.</para>
    /// </summary>
    private static GerberLayerIdentity? ExtensionFamily(string filePath, string extension)
    {
        string ext = extension.ToLowerInvariant();
        if (ext.Length < 2 || ext[0] != 'g') return null;

        GerberLayerIdentity Make(string name, string purpose, string? side) =>
            new(filePath, extension, GerberLayerRung.Heuristic, name, null, purpose, side, null, null);

        if (ext == "gko") return Make("Outline", UnidentifiedPurpose, null);
        if (ext.StartsWith("gm", StringComparison.Ordinal) && ext[2..].All(char.IsAsciiDigit))
            return Make("Mechanical", UnidentifiedPurpose, null);

        // `g<n>` IS AN INNER COPPER LAYER, NUMBERED FROM 1 — never the top layer, whatever the digit.
        //
        // Two conventions for this extension are in circulation and they disagree by one: some sets
        // number the whole copper stack (`g1` = top) and some number only the mid layers (`g1` = the
        // first inner). The digit alone cannot separate them, so the choice is made on which mistake
        // is recoverable. Naming `g1` "Top Copper" is not: a set carrying `.g1` carries `.gtl` too —
        // `.gtl` is the one unambiguous spelling of top copper and every such set uses it — so the two
        // files collide on one layer name AND both rank as "Top", which puts the copper stack order
        // wrong (top, top, inner, bottom) in a way R-L4g-10 says must never happen silently. Reading
        // every `g<n>` as inner cannot collide with either outer layer, and orders `.g1`, `.g2`, `.g3`
        // correctly among themselves whichever convention wrote them.
        //
        // What it can still get wrong is the NUMBER on a set using the other convention (`.g2` shown
        // as "Inner 2" where the file meant the first inner layer). That is a label, it is reported as
        // a guess like every other rung-3 answer, and it is what a declared `%TF.FileFunction` or a
        // job file settles exactly — neither of which this rung ever runs against.
        if (ext.Length >= 2 && ext[1..].All(char.IsAsciiDigit) && int.TryParse(ext[1..], out int level) && level >= 1)
            return Make($"Inner {level}", ConductorPurpose, "Inr");

        if (ext.Length != 3) return null;
        string? side = ext[1] switch { 't' => "Top", 'b' => "Bot", _ => null };
        if (side is null) return null;
        bool top = side == "Top";

        return ext[2] switch
        {
            'l' => Make(top ? "Top Copper" : "Bottom Copper", ConductorPurpose, side),
            's' => Make(top ? "Soldermask Top" : "Soldermask Bottom", UnidentifiedPurpose, side),
            'o' => Make(top ? "Silk Top" : "Silk Bottom", UnidentifiedPurpose, side),
            'p' => Make(top ? "Paste Top" : "Paste Bottom", UnidentifiedPurpose, side),
            _ => null,
        };
    }

    /// <summary>
    /// The SAME decomposition read in the other order — <c>&lt;function&gt;&lt;side&gt;</c>, where a
    /// two-letter function comes first and the side last: <c>ss</c> for the silkscreen, <c>sm</c> for
    /// the solder mask and <c>sp</c> for the paste stencil, then <c>t</c> or <c>b</c>. So
    /// <c>.sst</c>/<c>.ssb</c> are the top and bottom silkscreens, <c>.smt</c>/<c>.smb</c> the two
    /// solder masks, <c>.spt</c>/<c>.spb</c> the two paste stencils.
    ///
    /// <para>A set spelling its layers this way was otherwise wholly unidentified, and that is worse
    /// here than it sounds: its files all carry the board's own stem, so rung 4 named every one of
    /// them after that one word and the mapping dialog asked about six layers that all read
    /// "&lt;board&gt;". The extension was the only thing telling them apart and nothing was looking at
    /// it.</para>
    ///
    /// <para><b>Non-conductors only, deliberately.</b> The same convention spells copper with words
    /// that are not a decomposition of anything (a side's name, or an unrelated abbreviation), and a
    /// wrong guess there is the one that costs something real: only conductors enter the stackup and
    /// the copper order, so a mis-read copper layer puts the stack order wrong — which R-L4g-10 says
    /// must never happen quietly. A mis-read mask or silkscreen costs a label, and is reported as a
    /// guess like every other rung-3 answer.</para>
    /// </summary>
    private static GerberLayerIdentity? FunctionSideFamily(string filePath, string extension)
    {
        string ext = extension.ToLowerInvariant();
        if (ext.Length != 3) return null;

        string? side = ext[2] switch { 't' => "Top", 'b' => "Bot", _ => null };
        if (side is null) return null;
        bool top = side == "Top";

        GerberLayerIdentity Make(string name) =>
            new(filePath, extension, GerberLayerRung.Heuristic, name, null, UnidentifiedPurpose, side, null, null);

        return ext[..2] switch
        {
            "ss" => Make(top ? "Silk Top" : "Silk Bottom"),
            "sm" => Make(top ? "Soldermask Top" : "Soldermask Bottom"),
            "sp" => Make(top ? "Paste Top" : "Paste Bottom"),
            _ => null,
        };
    }

    /// <summary>
    /// Lower-cases and turns every non-alphanumeric run into a single space, so a name can be
    /// searched for WORDS rather than substrings — without this "topology" contains "top".
    ///
    /// <para><b>A run-together name is split where its CASE or its digits change</b>, so
    /// <c>EtchLayer1Top</c> reads as "etch layer 1 top". Without that split it is one word, and
    /// <see cref="ContainsWord"/>'s four-character floor then makes the table ASYMMETRIC in a way
    /// nothing announces: "bottom", "back", "mask", "silk", "paste", "copper" and "layer" all clear
    /// the floor and match inside a word, while "top" and "bot" are three characters and can only
    /// match as whole words. So a set spelling its layers <c>SoldermaskTop</c>/<c>SoldermaskBottom</c>
    /// had every BOTTOM-side file identified and every TOP-side file dropped to the mapping dialog —
    /// measured on a real two-layer set, where it also cost the board its second conductor and
    /// therefore its only dielectric, since <c>GerberStackupMapping</c> builds a dielectric only
    /// BETWEEN two conductors. The rows below were written twice to guard against exactly this
    /// asymmetry (see <see cref="TopWords"/>) and it came back through the floor instead.</para>
    ///
    /// <para><b>Splitting is the fix rather than lowering the floor</b>, because the floor is load
    /// bearing: "solderstopmask" — a real spelling — ENDS the word "stop" with the letters "top", so
    /// any rule that let a short word match inside a word would read a side off a file that states
    /// none. Split first and "stop" is its own word, which is both correct and what the floor was
    /// always trying to express.</para>
    /// </summary>
    private static string Signature(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length * 2 + 2);
        sb.Append(' ');
        bool lastWasSpace = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!char.IsAsciiLetterOrDigit(c))
            {
                if (!lastWasSpace) { sb.Append(' '); lastWasSpace = true; }
                continue;
            }

            if (!lastWasSpace && StartsAWord(text, i)) sb.Append(' ');
            sb.Append(char.ToLowerInvariant(c));
            lastWasSpace = false;
        }
        if (!lastWasSpace) sb.Append(' ');
        return sb.ToString();
    }

    /// <summary>Whether position <paramref name="i"/> is where a space would have gone in a
    /// run-together name — the three boundaries a name carries when it was written without
    /// separators. The last of them is the tail of an acronym: "PCBTop" breaks before the "T", not
    /// before the "B".</summary>
    private static bool StartsAWord(string text, int i)
    {
        char prev = text[i - 1], c = text[i];
        if (!char.IsAsciiLetterOrDigit(prev)) return false;         // a separator already spaced it

        if (char.IsAsciiDigit(c) != char.IsAsciiDigit(prev)) return true;       // layer1 -> layer 1
        if (char.IsAsciiLetterUpper(c) && char.IsAsciiLetterLower(prev)) return true;   // etchLayer
        return char.IsAsciiLetterUpper(prev) && char.IsAsciiLetterUpper(c) &&
               i + 1 < text.Length && char.IsAsciiLetterLower(text[i + 1]);            // PCBTop
    }

    private static bool ContainsWord(string signature, string word) =>
        signature.Contains(' ' + word + ' ', StringComparison.Ordinal) ||
        signature.Contains(word, StringComparison.Ordinal) && word.Length >= 4;

    /// <summary>The number that follows <paramref name="word"/> in a name signature — the 2 of
    /// "inner 2" or of "layer 2". A LETTER before the digits means the word was part of something else
    /// and there is no number to read.</summary>
    private static int? NumberAfter(string signature, string word)
    {
        int at = signature.IndexOf(word, StringComparison.Ordinal);
        if (at < 0) return null;
        int i = at + word.Length;
        while (i < signature.Length && !char.IsAsciiDigit(signature[i]))
        {
            if (char.IsAsciiLetter(signature[i])) return null;
            i++;
        }
        int start = i;
        while (i < signature.Length && char.IsAsciiDigit(signature[i])) i++;
        return i > start && int.TryParse(signature[start..i], out int n) && n >= 1 ? n : null;
    }

    // ── Destination-technology lookups ────────────────────────────────────────

    /// <summary>Rung 2's own test: a destination layer whose <c>InterchangeMapping.GerberSuffix</c> IS
    /// this file's extension.</summary>
    public static LayerDef? SuffixOwner(Technology? tech, string extension) =>
        extension.Length == 0 ? null : tech?.Layers.FirstOrDefault(l =>
            string.Equals(l.Interchange?.GerberSuffix, extension, StringComparison.OrdinalIgnoreCase));

    private static LayerDef? FunctionOwner(Technology? tech, string? fileFunction) =>
        fileFunction is not { Length: > 0 } ? null : tech?.Layers.FirstOrDefault(l =>
            string.Equals(l.Interchange?.GerberFileFunction, fileFunction, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a DESTINATION layer is for, when the layer table itself says only "drawing" —
    /// which every shipped starter technology does. The stackup is the authority: a layer named by a
    /// <see cref="StackupKind.Conductor"/> entry is copper and a layer named by a
    /// <see cref="StackupKind.Via"/> entry is a drill layer, whatever the layer table calls it.</summary>
    internal static string PurposeOf(Technology? tech, LayerDef layer)
    {
        if (string.Equals(layer.Purpose, ConductorPurpose, StringComparison.Ordinal) ||
            string.Equals(layer.Purpose, DrillPurpose, StringComparison.Ordinal))
            return layer.Purpose!;

        if (ParseFileFunction(layer.Interchange?.GerberFileFunction) is { } fn)
        {
            if (fn.Kind.Equals("Copper", StringComparison.OrdinalIgnoreCase)) return ConductorPurpose;
            if (fn.Kind.Equals("Plated", StringComparison.OrdinalIgnoreCase) ||
                fn.Kind.Equals("NonPlated", StringComparison.OrdinalIgnoreCase)) return DrillPurpose;
        }

        if (tech is not null)
            foreach (var entry in tech.Stackup.Layers)
            {
                if (!entry.DrawingLayers.Contains(layer.Key)) continue;
                if (entry.Kind == StackupKind.Conductor) return ConductorPurpose;
                if (entry.Kind == StackupKind.Via) return DrillPurpose;
            }

        return UnidentifiedPurpose;
    }

    /// <summary>A rung-2 match's position in the destination technology's own conductor stack, which is
    /// a DECLARATION (the technology's stackup order) and not a guess — so a set identified entirely by
    /// suffix needs no ordering heuristic at all.</summary>
    private static int? CopperIndexOf(Technology? tech, LayerDef layer)
    {
        if (tech is null) return null;
        int rank = 0;
        foreach (var entry in tech.Stackup.Layers)
        {
            if (entry.Kind != StackupKind.Conductor) continue;
            rank++;
            if (entry.DrawingLayers.Contains(layer.Key)) return rank;
        }
        return null;
    }

    /// <summary>
    /// An artwork file called a drill layer by its NAME alone, read instead as a drill map — a drawing that drills
    /// nothing — or null when it stays what it was. Only when the set brings real drill data of its own: then the holes
    /// come from those files, and a Gerber named "DRILL" beside them is the fabrication drawing's drill figures and
    /// legend. Imported as the drill layer, its symbols became 372 hole-shaped polygons on a layer the real drill files
    /// were not on, and the board's own holes were left to a layer nothing named. A file DECLARED as drill data (its
    /// %TF.FileFunction, or the job file) is never second-guessed.
    /// </summary>
    public static GerberLayerIdentity? AsDrillMap(GerberLayerIdentity identity, Technology? destTech)
        => identity.Rung == GerberLayerRung.Heuristic && string.Equals(identity.Purpose, DrillPurpose, StringComparison.Ordinal)
            ? identity with { LayerName = "Drill Map", Purpose = UnidentifiedPurpose, DestLayer = NameOwner(destTech, "Drill Map")?.Key }
            : null;

    private static LayerDef? NameOwner(Technology? tech, string name) =>
        tech?.Layers.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The side a technology layer's own NAME implies, for a rung-2 identification that has no
    /// file function to read it from — enough to order copper when the set declares no order at all.</summary>
    private static string? SideOfName(string name)
    {
        string signature = Signature(name);
        if (ContainsWord(signature, "top") || ContainsWord(signature, "front")) return "Top";
        if (ContainsWord(signature, "bottom") || ContainsWord(signature, "back")) return "Bot";
        if (ContainsWord(signature, "inner")) return "Inr";
        return null;
    }

    // ── Reporting ─────────────────────────────────────────────────────────────

    /// <summary>How a rung is named in the import summary. R-L4g-5's own requirement: report, per file,
    /// WHICH rung identified it, and flag rung 3 specifically.</summary>
    public static string Describe(GerberLayerRung rung) => rung switch
    {
        GerberLayerRung.JobFile => "declared by the job file",
        GerberLayerRung.FileFunction => "declared by the file's own %TF.FileFunction",
        GerberLayerRung.TechnologySuffix => "matched to a technology layer by its Gerber suffix",
        GerberLayerRung.Heuristic => "GUESSED from the file name",
        _ => "not identified — mapped by hand",
    };
}
