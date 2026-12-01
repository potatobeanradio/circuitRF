// Gerber file-set import orchestrator (docs/sonnet-briefs/brief-L4g-gerber-import-orchestration.md).
//
// This is PcbImport to GerberReader/ExcellonReader's PcbReader: the only piece of the Gerber stack
// that touches CellFolder, layer reconciliation, Technology and Messages. Both readers deliberately
// know nothing about any of those, which is what makes them headlessly testable against fixtures with
// no workspace anywhere — and what leaves this file holding everything they refuse to know: which
// files in a folder are artwork at all, what layer each one is, which technology the result belongs
// to, where the cell lands, and what the user is told.
//
// R-L4g-0: this is ONE MORE CONSUMER of InterchangeStructure and the shared layer-mapping dialog. If
// a second reconciliation ever appears here, this file has gone wrong — the identity CASCADE below
// (R-L4g-5) decides what a file is; LayoutLayerMapping decides where that lands, exactly as it does
// for GDSII, DXF and board import.
//
// R-L4g-6 (§6): no menu item, no picker, no prompt. The entry point takes a RESOLVED list of file
// paths and returns a result; it asks no one anything except through the two callbacks it is handed —
// the shared layer dialog, and L4f's drill-format resolution. L4h is where a human is involved.


using Clipper2Lib;

using CircuitRF.Design.Cells;
using CircuitRF.Engine;

namespace CircuitRF.Design.Layout.Interchange;

public static class GerberImport
{
    /// <summary>
    /// How far a chord may stray from an arc where the import has to turn a curve into a polyline (round
    /// aperture strokes, arcs in regions, holes, thermals). <b>1 µm</b>: far inside any PCB process tolerance,
    /// and against 0.1 µm it more than halves a pour-heavy board — a production ten-layer set went from
    /// 5.6 M to 2.4 M vertices and its layout file from 144 to 65 MB (designer report, round 25).
    /// Settings ▸ General's "Gerber arc tolerance" and <c>convert --arc-tolerance</c> change it.
    /// </summary>
    public const double DefaultArcToleranceMicrons = 1.0;

    /// <summary>The smallest arc tolerance accepted, in microns — one DBU at the default resolution.</summary>
    public const double MinArcToleranceMicrons = 0.001;

    /// <summary>The largest arc tolerance accepted, in microns — Settings and <c>convert --arc-tolerance</c> both refuse more.</summary>
    public const double MaxArcToleranceMicrons = 100;

    /// <summary><paramref name="microns"/> in DBU, never less than one.</summary>
    internal static long ArcToleranceDbu(double microns, int dbuPerMicron) =>
        Math.Max(1, (long)Math.Round(microns * dbuPerMicron));

    /// <summary>What a drill-format prompt answered. A null <see cref="DrillFormatChoice"/> from the
    /// callback CANCELS the whole import (R-L4h-6); a non-null one with a null
    /// <see cref="Override"/> accepts the inference as it stands. Two states, said once, rather than a
    /// nullable-of-nullable nobody can read at the call site.</summary>
    /// <param name="ApplyToAll">Answer every REMAINING drill file the same way without asking again.
    /// A set's drill files come out of one exporter in one format, so being asked the same question
    /// once per file is repetition, not diligence — and the second dialog is the one a user answers
    /// without reading. A null <see cref="Override"/> carried this way accepts each later file's OWN
    /// inference rather than forcing this file's format onto it: the user confirmed the inference, and
    /// only what they actually CHANGED is worth propagating.</param>
    public sealed record DrillFormatChoice(DrillFormatOverride? Override, bool ApplyToAll = false);

    /// <summary>L4f's format resolution, as L4h will implement it: the file, what was inferred, and
    /// the cross-check against the artwork's own extent — the strongest single piece of evidence
    /// available, and free here because this is the only place that holds both readers' output.</summary>
    /// <param name="remainingFiles">How many further drill files would be asked this same question if
    /// the answer is not marked <see cref="DrillFormatChoice.ApplyToAll"/> — so the prompt can offer
    /// "apply to all" only when there is something to apply it to.</param>
    public delegate DrillFormatChoice? ResolveDrillFormat(
        string fileName, DrillFormatInference inferred, DrillExtentsCheck crossCheck, int remainingFiles);

    /// <summary>
    /// The shared layer-mapping dialog, as THIS import takes it — <b>rows in, rows out</b>.
    /// </summary>
    /// <remarks>
    /// Every other importer hands the dialog's answer back as a dictionary of reconciliation
    /// choices, because reconciliation is the only question they ask. R-rail27-1b adds a second one
    /// to the same table — <i>is this unclassified file copper, and where does it sit in the copper
    /// order?</i> — and the answer belongs on the ROW (<see cref="LayerMappingRow.Stackup"/>), which
    /// a choice dictionary has nowhere to put. So this one returns what the dialog itself already
    /// returns: the settled rows. Null cancels the whole import.
    /// </remarks>
    public delegate IReadOnlyList<LayerMappingRow>? ResolveGerberLayerMapping(
        IReadOnlyList<LayerMappingRow> rows);

    /// <summary>
    /// The shared layer-mapping dialog, asked ALSO which technology the import lands in
    /// (brief-gerber-import-target-technology R-gt-2) — the request carries the rows as proposed and a
    /// way to propose them again against another technology without reading a single file twice.
    /// </summary>
    /// <remarks>
    /// <b>Asked on every import that has rows</b>, not only when a file is unidentified: the
    /// technology is a question about the whole set, and a set every file of which identified itself
    /// is exactly the one most likely to belong to a technology the workspace already has. Null
    /// cancels the whole import.
    /// </remarks>
    public delegate ImportMappingAnswer? ResolveGerberMapping(ImportMappingRequest request);

    /// <summary>One artwork file's row of R-L4g-15's per-layer summary.</summary>
    public sealed record LayerReport(
        string FileName,
        string LayerName,
        GerberLayerRung Rung,
        int Flashes,
        int Strokes,
        int Regions,
        bool Composited,
        bool OrderGuessed)
    {
        public bool IdentityGuessed => Rung == GerberLayerRung.Heuristic;
    }

    public sealed record ImportResult(
        bool Cancelled,
        IReadOnlyList<string> CreatedCellDirs,
        string? CellDir,
        string? ImportDir,
        string? TechPath,
        Technology? Technology,
        IReadOnlyList<LayerReport> Layers,
        IReadOnlyList<string> DrillCandidates,
        IReadOnlyList<string> SkippedFiles,
        IReadOnlyList<string> Messages,
        IReadOnlyList<string> ArchiveCandidates)
    {
        /// <summary>R-gt-3/R-gt-5: the one sentence an import into a chosen technology refused with,
        /// or null. A refusal also sets <see cref="Cancelled"/> — nothing was created either way —
        /// and this is what lets a caller say "refused" rather than "cancelled".</summary>
        public string? Refusal { get; init; }

        public ImportResult(
            bool cancelled, IReadOnlyList<string> createdCellDirs, string? cellDir, string? importDir,
            string? techPath, Technology? technology, IReadOnlyList<LayerReport> layers,
            IReadOnlyList<string> drillCandidates, IReadOnlyList<string> skippedFiles,
            IReadOnlyList<string> messages)
            : this(cancelled, createdCellDirs, cellDir, importDir, techPath, technology, layers,
                   drillCandidates, skippedFiles, messages, []) { }
    }

    /// <summary>GI4 R-gi4-10's OFFER, and it is only ever an offer. Called when the chosen folder
    /// yielded no artwork of its own and does hold an archive; returning true unpacks it to a
    /// temporary location, imports from there, and leaves nothing behind. A null callback — the CLI's
    /// case before its flag, and every existing test's — never opens anything, which is what keeps
    /// this additive.</summary>
    public delegate bool OfferArchive(IReadOnlyList<string> archivePaths);

    private static ImportResult Nothing(
        IReadOnlyList<string> messages, IReadOnlyList<string>? candidates = null,
        IReadOnlyList<string>? archives = null)
        => new(true, [], null, null, null, null, [], candidates ?? [], [], messages, archives ?? []);

    /// <summary>R-gt-3/R-gt-5: refuses, says why in the summary, and creates nothing.</summary>
    private static ImportResult Refused(
        List<string> messages, string refusal, IReadOnlyList<string> candidates, IReadOnlyList<string> archives)
    {
        messages.Add(refusal);
        return Nothing(messages, candidates, archives) with { Refusal = refusal };
    }

    /// <summary>
    /// Imports one Gerber file SET as a single flat cell plus a technology of its own.
    /// </summary>
    /// <param name="filePaths">The files to import — already resolved by the caller (L4h turns a
    /// folder or a single file into this list). Classification still runs over them, because the
    /// caller may hand over a whole folder's contents and R-L4g-1 decides by CONTENT what each one is.</param>
    /// <param name="parentDir">Where the import folder is created.</param>
    /// <param name="importName">What to call the import folder, its technology and its cell — normally
    /// the source folder's name, or the single file's base name.</param>
    /// <param name="destTech">The workspace's own technology. Read for rung 2 of the cascade and for
    /// the shared mapping dialog, and <b>never modified</b> (R-L4g-8).</param>
    /// <param name="resolveLayerMapping">The shared layer-mapping dialog. <b>It hands back the ROWS,
    /// not the choices</b> (R-rail27-1b): this import asks a second question in the same table — which
    /// unclassified file is COPPER, and where it goes in the copper order — and a dictionary of
    /// reconciliation choices has nowhere to carry the answer. Returning null aborts the whole import
    /// and creates nothing.</param>
    /// <param name="resolveDrillFormat">L4f's format prompt. Called only when the inference actually
    /// had to guess, or when the hits disagree with the artwork's extent.</param>
    /// <param name="control">Cancellation and progress, exactly as <c>EmRunService.Run</c> takes them
    /// — the ONE object rather than two parameters. Null (the CLI's case, and every existing test's)
    /// runs the import unobserved and uncancellable, which is what makes this an additive parameter.
    /// See <see cref="ImportUnobserved"/> for where the ticks are and where cancellation stops being
    /// answered.</param>
    /// <param name="coalesceRasterFill">R-rf3-7. <b>True — the default — turns a painted pour back
    /// into the region it paints</b>, which is the shape the renderer, the mesher, the DRC engine and
    /// every writer actually want; see step 7b for what is grouped and what is counted. Pass false to
    /// get the primitives exactly as the CAM tool authored them, which is what someone comparing
    /// against the source or chasing an import bug needs. The default is on rather than off because
    /// the coalesced document is the one that can be simulated: 29,000 scanline strokes are neither
    /// editable copper nor meshable, and the import already had to say so in words.</param>
    /// <param name="target">R-gt-1. Null or <see cref="ImportTechnologyTarget.New"/> is the behaviour
    /// this import always had: a technology of its own beside the cell. <b>Use</b> imports against an
    /// existing technology, references it from the <c>.clay</c>, writes no <c>.ctech</c> and changes
    /// nothing in the one it uses (D5) — and refuses when the set's copper does not agree with that
    /// technology's stackup (R-gt-3, R-gt-5).</param>
    /// <param name="resolveMapping">R-gt-2. The mapping dialog that also chooses the technology. Given,
    /// it is asked instead of <paramref name="resolveLayerMapping"/>, and on every import with rows;
    /// its answer's target overrides <paramref name="target"/>.</param>
    public static ImportResult Import(
        IReadOnlyList<string> filePaths,
        string parentDir,
        string importName,
        Technology? destTech,
        int destDbuPerMicron,
        ResolveGerberLayerMapping? resolveLayerMapping = null,
        ResolveDrillFormat? resolveDrillFormat = null,
        RunControl? control = null,
        OfferArchive? offerArchive = null,
        bool coalesceRasterFill = true,
        ImportTechnologyTarget? target = null,
        ResolveGerberMapping? resolveMapping = null,
        double arcToleranceMicrons = DefaultArcToleranceMicrons)
    {
        var messages = new List<string>();
        try
        {
            return ImportUnobserved(filePaths, parentDir, importName, destTech, destDbuPerMicron,
                                    resolveLayerMapping, resolveDrillFormat, control, messages, offerArchive,
                                    coalesceRasterFill, target ?? ImportTechnologyTarget.New, resolveMapping,
                                    arcToleranceMicrons);
        }
        catch (OperationCanceledException)
        {
            // GRACEFUL, and "nothing was created" is literally true: every cancellation checkpoint
            // below is BEFORE step 10's ImportFolder.Create, so there is no half-written folder to
            // clean up here. What the import had already worked out is still reported — a cancelled
            // run that says nothing at all reads as a crash.
            messages.Add("Import cancelled — nothing was created.");
            return Nothing(messages);
        }
    }

    /// <summary>
    /// The import proper. Split out only so <see cref="Import"/> can own the one
    /// <see cref="OperationCanceledException"/> catch: <see cref="RunControl.Tick"/> and
    /// <see cref="RunControl.TickStage"/> answer cancellation by THROWING, and a checkpoint spelled
    /// out at every one of the dozen work boundaries below would be a dozen places to forget one.
    ///
    /// <para><b>Where progress is reported.</b> One monotone stage bar over
    /// <c>artwork + drill + 1</c> units, because the measured cost is overwhelmingly the per-artwork-file
    /// read (1.5 s of a 1.9 s import on a real 20-layer board) and a bar that only moves between
    /// phases would sit still through all of it. The label is renamed THROUGH the tick
    /// (<see cref="RunControl.TickStage"/>'s <c>nextLabel</c>) rather than through
    /// <see cref="RunControl.BeginStage"/>, which would reset the sub-counter and send the bar
    /// backwards every time a phase changed.</para>
    ///
    /// <para><b>Where cancellation stops being answered: step 10.</b> Everything before it is
    /// reading and arithmetic in memory, so stopping there creates nothing. From
    /// <c>ImportFolder.Create</c> onward the import is writing a folder, a technology and a cell —
    /// about 150 ms of the run — and a stop landing in the middle of that would leave exactly the
    /// half-written import R-L4g-14 exists to make impossible. So it runs to the end.</para>
    /// </summary>
    private static ImportResult ImportUnobserved(
        IReadOnlyList<string> filePaths,
        string parentDir,
        string importName,
        Technology? destTech,
        int destDbuPerMicron,
        ResolveGerberLayerMapping? resolveLayerMapping,
        ResolveDrillFormat? resolveDrillFormat,
        RunControl? control,
        List<string> messages,
        OfferArchive? offerArchive,
        bool coalesceRasterFill,
        ImportTechnologyTarget target,
        ResolveGerberMapping? resolveMapping,
        double arcToleranceMicrons)
    {
        // ── 1. What is in the set at all (R-L4g-1) ──────────────────────────────────────────────
        // Indeterminate: the classifier reads every candidate file's CONTENT (R-L4g-1 decides by
        // content, never by extension), so on a folder of any size this is real work — but its own
        // denominator is the file count, which is not worth a second bar for the one pass that is
        // always the cheapest thing here.
        control?.BeginStage("looking at what the folder holds");

        // Deduplicated first: this entry point is public and takes any list, and every per-file map
        // below is keyed on the path. One repeated path is a duplicate key, which is an exception out
        // of the middle of an import rather than a message about it.
        var classified = filePaths
            .DistinctBy(Path.GetFullPath, StringComparer.OrdinalIgnoreCase)
            .Select(GerberFileClassifier.Classify)
            .ToList();
        var artworkFiles = classified.Where(c => c.Kind == GerberFileKind.Artwork).ToList();
        var drillFiles = classified.Where(c => c.Kind == GerberFileKind.Drill).ToList();
        var jobFiles = classified.Where(c => c.Kind == GerberFileKind.JobFile).ToList();
        var declarationFiles = classified.Where(c => c.Kind == GerberFileKind.Declaration).ToList();
        var netlistFiles = classified.Where(c => c.Kind == GerberFileKind.Netlist).ToList();
        var archiveFiles = classified.Where(c => c.Kind == GerberFileKind.Archive).ToList();
        // railRF R-rail2-12 added Placement and Bom as KINDS, and they belong here: a Gerber import
        // does not consume either, so both stay genuinely skipped — what changed is that they are now
        // named. A new kind left out of this list would vanish from the report entirely, which is the
        // silent drop R-L4g-2 exists against.
        var skipped = classified
            .Where(c => c.Kind is GerberFileKind.Other or GerberFileKind.Archive
                              or GerberFileKind.Placement or GerberFileKind.Bom)
            .ToList();

        // R-L4g-2: a folder scan that silently ignores half of what it found is the same failure as a
        // reader that silently ignores a token, and it is more alarming because the user can see the
        // files sitting there.
        //
        // GI4 R-gi4-9: this list keeps naming everything genuinely skipped, and an archive is
        // genuinely skipped — it is the DECLARATIONS that leave it, because they are now read. It
        // gets shorter, which is the point.
        var skippedNames = skipped.Select(s => s.FileName).ToList();
        foreach (var file in skipped)
            messages.Add($"Skipped {file.FileName} — {file.Why}.");

        var drillCandidates = GerberFileClassifier.FindSiblingDrillCandidates(
            [.. classified.Where(c => c.Kind is not (GerberFileKind.Other or GerberFileKind.Archive
                                                     or GerberFileKind.Placement or GerberFileKind.Bom))
                          .Select(c => c.Path)]);

        // ── 1b. The archive, which is an OFFER and never an action (R-gi4-10, R-gi4-11) ──────────
        //
        // Reached ONLY when the folder yielded no artwork of its own. A set that already yields
        // artwork imports from the files on disk and never touches an archive sitting beside it, even
        // if it holds the same board — reading both is how two versions of one board get silently
        // merged.
        var archivePaths = archiveFiles.Select(a => a.Path).ToList();
        if (artworkFiles.Count == 0 && archiveFiles.Count > 0)
        {
            messages.Add(
                $"This set holds no Gerber artwork of its own, and {archiveFiles.Count} archive(s) sit " +
                $"beside it: {string.Join(", ", archiveFiles.Select(a => a.FileName))}.");

            if (offerArchive is not null && offerArchive(archivePaths))
                foreach (var archive in archiveFiles)
                {
                    using var extracted = ExtractedArchive.Open(archive.Path, out string? archiveError);
                    if (extracted is null) { messages.Add(archiveError!); continue; }

                    messages.Add(
                        $"Looking inside {extracted.SourceName}: {extracted.Files.Count} file(s) were " +
                        "unpacked to a temporary folder, imported from there, and the temporary folder " +
                        "was deleted. Nothing was added to the folder you pointed at.");

                    // No nested offer: an archive inside an archive is not something to open on the
                    // strength of one "yes", and one round of unpacking is the whole of what was
                    // agreed to.
                    var inner = ImportUnobserved(
                        extracted.Files, parentDir, importName, destTech, destDbuPerMicron,
                        resolveLayerMapping, resolveDrillFormat, control, messages, offerArchive: null,
                        coalesceRasterFill, target, resolveMapping, arcToleranceMicrons);
                    if (inner.CellDir is not null) return inner;
                }
        }

        if (artworkFiles.Count == 0 && drillFiles.Count == 0)
        {
            messages.Add("None of the files given hold Gerber artwork or drill data, so nothing was imported.");
            return Nothing(messages, drillCandidates, archivePaths);
        }

        // ── 1c. The folder's own declarations (R-gi4-1, R-gi4-6) ────────────────────────────────
        //
        // Scoped to the files of their own kind in their own folder, and no further. What they settle
        // is reported by the format inference itself, one rung above every guess (R-gi4-3); what
        // could NOT be used is reported here, by name, with the reason (R-gi4-8).
        var companions = GerberCompanionFiles.Read(declarationFiles);
        messages.AddRange(companions.Messages);

        // ── 1d. The folder's own BOARD NETLIST (GI5) ────────────────────────────────────────────
        //
        // Read here and settled later: its coordinates cannot be trusted until they have been checked
        // against the artwork's own extent (R-gi5-10), and the artwork has not been read yet. What it
        // contributes — the via/component-hole distinction, plating, layer spans and net names — is
        // EVIDENCE about shapes the readers below build, and never a shape (R-gi5-1).
        var netlists = netlistFiles.Count > 0
            ? BoardNetlistEvidence.Read(netlistFiles, destDbuPerMicron)
            : BoardNetlistEvidence.None(destDbuPerMicron);
        messages.AddRange(netlists.Messages);
        int netlistMessagesReported = netlists.Messages.Count;

        // ONE counted stage from here to the end, and the only BeginStage after this point — every
        // later phase renames the label THROUGH the tick, which is what keeps the bar monotone. The
        // +1 is step 10's write, ticked when the cell is on disk.
        control?.BeginStage("reading the artwork", artworkFiles.Count + drillFiles.Count + 1);

        // ── 2. The job file (R-L4g-5 rung 0) ────────────────────────────────────────────────────
        GerberJobFile.JobFileContents? job = null;
        var jobFunctionByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (jobFiles.Count > 0)
        {
            try
            {
                job = GerberJobFile.Read(File.ReadAllText(jobFiles[0].Path));
            }
            catch (IOException ex)
            {
                messages.Add($"{jobFiles[0].FileName} could not be read ({ex.GetType().Name}); the import fell back to each file's own attributes.");
            }

            if (job is null)
                messages.Add($"{jobFiles[0].FileName} is not readable as a job file; the import fell back to each file's own attributes.");
            else
            {
                messages.AddRange(job.Diagnostics);
                foreach (var entry in job.Files)
                    if (entry.FileFunction is { Length: > 0 } fn)
                        jobFunctionByName[Path.GetFileName(entry.Path)] = fn;
                messages.Add(
                    $"{jobFiles[0].FileName} names {job.Files.Count} file(s) as part of this board" +
                    (job.LayerNumber is { } n ? $" and declares {n} copper layer(s)" : "") + ".");
            }
            if (jobFiles.Count > 1)
                messages.Add($"{jobFiles.Count} job files were given; {jobFiles[0].FileName} was used and the rest ignored.");
        }

        // ── 3. Read the artwork ─────────────────────────────────────────────────────────────────
        var reads = new List<(GerberFileClass File, GerberReadResult Read)>();
        LegacyArtworkHeader? legacyArtwork = null;
        foreach (var file in artworkFiles)
        {
            // Ticked on ENTRY, naming the file about to be read, so the counter is "which of the N
            // files is being worked on" and every exit from this body — read, IOException, refusal —
            // advances it. A tick at the bottom would have to be repeated before each `continue`,
            // and the one that got forgotten would leave the bar permanently short of its own end.
            control?.TickStage(1, $"reading {file.FileName}");

            GerberReadResult read;
            try
            {
                using var stream = File.OpenRead(file.Path);
                using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
                string text = reader.ReadToEnd();

                // RS-274D: no format and no apertures in the file, only in a printed report beside it.
                // The report becomes the header the file would have carried (GerberLegacyCompanions).
                if (GerberLegacyCompanions.IsRs274D(text))
                {
                    var tables = companions.ApertureTablesFor(file.Path);
                    if (tables.Count == 0)
                    {
                        messages.Add(
                            $"{file.FileName}: this is RS-274D artwork — it defines no apertures of its own, " +
                            "and no aperture report (a table of D-code, size and shape) was found beside it, " +
                            "so nothing was imported from it.");
                        continue;
                    }
                    var header = GerberLegacyCompanions.SynthesizeArtworkHeader(text, tables);
                    text = header.Header + text;
                    legacyArtwork ??= header;
                    messages.Add(
                        $"{file.FileName}: RS-274D artwork — {header.AperturesDefined} aperture(s) taken from " +
                        $"{string.Join(", ", header.Sources)}.");
                    foreach (string note in header.Notes) messages.Add($"{file.FileName}: {note}");
                }

                read = GerberReader.Read(text, destDbuPerMicron, arcToleranceMicrons);
            }
            catch (IOException ex)
            {
                messages.Add($"{file.FileName} could not be read ({ex.GetType().Name}) and was not imported.");
                continue;
            }

            if (read.Refusal is { } refusal)
            {
                // A refusal is per FILE, never per set: the other layers are still real artwork, and an
                // import that threw away four good files because the fifth declared a negative image
                // would be strictly less useful than one that says which file it dropped.
                messages.Add($"{file.FileName}: {refusal}");
                continue;
            }
            reads.Add((file, read));
        }

        if (reads.Count == 0 && drillFiles.Count == 0)
        {
            messages.Add("No artwork could be read, so nothing was imported.");
            return Nothing(messages, drillCandidates, archivePaths);
        }

        // Said ONCE for the set: the size of everything above rests on it.
        if (legacyArtwork is { } legacy)
            messages.Add(
                $"The RS-274D artwork states no units or coordinate format, so its size was INFERRED: read " +
                $"as inch, {legacy.IntegerDigits}.{legacy.DecimalDigits} with " +
                $"{(legacy.ZeroOmission == GerberZeroOmission.Leading ? "leading" : "trailing")} zeros " +
                "omitted, and aperture sizes as mils. If the board comes out the wrong size, rescale it.");

        // ── 4. The technology the layers are identified against (R-gt-1) ──────────────────────
        //
        // Loaded HERE, before any drill file is read, so a technology that cannot be read refuses
        // before the drill prompt has asked anybody anything. The cascade itself (R-L4g-5) runs in
        // BuildProposal, because it is part of what a different technology changes (R-gt-2).
        Technology? useTech = null;
        if (target.UsePath is { } usePath && (useTech = LoadTarget(usePath, messages)) is null)
            return Nothing(messages, drillCandidates, archivePaths);

        // ── 5. Drill files: read, and mint a drill layer for each (R-L4f, R-L4g-4) ──────────────
        var artworkForExtent = new List<GerberImportedShape>();
        foreach (var (_, read) in reads) artworkForExtent.AddRange(read.Shapes);
        var artworkExtent = DrillViaPairing.ArtworkExtents(artworkForExtent);

        // GI5 R-gi5-10, at the first moment it can be asked: this format carries its own units AND
        // its own resolution, and the two inch resolutions in circulation differ by a factor of ten.
        // A netlist read at a wrong scale that still lands inside the board mislabels every pad on
        // it, silently — the artwork's extent is what separates that from a netlist that simply
        // matches nothing.
        netlists.CrossCheck(artworkExtent);
        for (int i = netlistMessagesReported; i < netlists.Messages.Count; i++)
            messages.Add(netlists.Messages[i]);
        netlistMessagesReported = netlists.Messages.Count;

        var drillReads = new List<(GerberFileClass File, ExcellonReadResult Read, string LayerName)>();
        var drillNames = new List<string>();
        DrillFormatChoice? standingFormat = null;   // set once the user says "apply to all"
        for (int drillIndex = 0; drillIndex < drillFiles.Count; drillIndex++)
        {
            var file = drillFiles[drillIndex];
            control?.TickStage(1, $"reading {file.FileName}");

            // GI4 R-gi4-3. The folder's own parameter file, scoped to this file, handed to EVERY read
            // of it below — the first one, the cross-check retries and the re-read after a prompt.
            // A declaration that reached only the first read would be silently dropped by exactly the
            // paths that exist because the format was uncertain.
            var declaration = companions.DrillDeclarationFor(file.Path);

            // A drill file that selects its tools and sizes none of them takes its tool table from a
            // printed drill size report beside it (GerberLegacyCompanions), handed to every read below
            // for the reason the declaration is.
            string? legacyDrillText = null;
            bool legacyFormatInferred = false;
            if (companions.DrillSizesFor(file.Path) is { } sizes)
            {
                try
                {
                    string drillText = File.ReadAllText(file.Path);
                    if (GerberLegacyCompanions.NeedsToolSizes(drillText))
                    {
                        legacyDrillText = GerberLegacyCompanions.WithToolTable(drillText, sizes, out string? inferred);
                        legacyFormatInferred = inferred is not null;
                        messages.Add(
                            $"{file.FileName}: sizes none of its tools, so the {sizes.Rows.Count} tool size(s) " +
                            $"in {sizes.FileName} were used, read as mils.");
                    }
                }
                catch (IOException) { }
            }

            ExcellonReadResult ReadDrill(DrillFormatOverride? overrides)
            {
                if (legacyDrillText is not null)
                {
                    var legacyRead = ExcellonReader.Read(legacyDrillText, destDbuPerMicron, overrides, declaration);
                    return legacyFormatInferred ? GerberLegacyCompanions.AsInferred(legacyRead) : legacyRead;
                }
                using var stream = File.OpenRead(file.Path);
                return ExcellonReader.Read(stream, destDbuPerMicron, overrides, declaration);
            }

            // The holes of an RS-274D-era set sit at board coordinates while its artwork sits at a
            // film position. When one shift puts most of the holes on pads, that shift is taken.
            void Register(ref ExcellonReadResult drill, ref DrillExtentsCheck check)
            {
                if (check.Agrees) return;
                var offset = GerberLegacyCompanions.FindDrillOffset(drill, artworkForExtent, 5L * destDbuPerMicron);
                if (offset is not { } o) return;
                drill = GerberLegacyCompanions.Shift(drill, o.Dx, o.Dy);
                check = ExcellonReader.CrossCheckExtents(drill, artworkExtent);
                double mm = 1000.0 * destDbuPerMicron;
                messages.Add(
                    $"{file.FileName}: the holes did not sit on the artwork, so they were shifted by " +
                    $"({(o.Dx / mm).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} mm, " +
                    $"{(o.Dy / mm).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} mm), " +
                    $"which puts {o.Matched:N0} of {o.Total:N0} on a pad.");
            }

            ExcellonReadResult read;
            try
            {
                read = ReadDrill(null);
            }
            catch (IOException ex)
            {
                messages.Add($"{file.FileName} could not be read ({ex.GetType().Name}) and was not imported.");
                continue;
            }

            if (read.Refusal is { } refusal)
            {
                messages.Add($"{file.FileName}: {refusal}");
                continue;
            }

            // R-L4h-6's prompt, asked from here because this is the only place that holds both the
            // inference and the artwork it can be checked against.
            // R-L4h-6: the prompt appears only when L4f's INFERENCE is uncertain. A cross-check that
            // disagrees while the file DECLARED its own format is not format uncertainty — it means the
            // drill file and the artwork do not belong to the same board, and that is a message, not a
            // question the user can answer with two dropdowns. The cross-check still travels to the
            // prompt as evidence whenever the prompt does appear.
            var crossCheck = ExcellonReader.CrossCheckExtents(read, artworkExtent);
            Register(ref read, ref crossCheck);

            // R-L4f-1's EVIDENCE SOURCE 5, used as evidence rather than only printed. It is the
            // strongest source on the ladder and it is free here, because this is the only place that
            // holds both readers' output: hits that do not land inside the artwork's own bounding box
            // mean the inference is wrong, whatever the tool table implied. So where the file left
            // something for us to guess AND the guess disagrees with the artwork, the alternatives to
            // that guess are tried and one that agrees is taken — only ever flipping what was guessed,
            // never something the file declared.
            //
            // The case this exists for is not hypothetical: one real drill file declares no units, no
            // format and no LZ/TZ word, and its tool table settles the unit (inch) while nothing at all
            // settles the suppression. Defaulted to leading-suppressed, its 751 holes land in a strip
            // 1/400th the size of the board and 175 of them fall outside it entirely; read
            // trailing-suppressed, every one lands on the board.
            //
            // The digit count is one of the things a file may leave unsaid while stating its unit and its LZ/TZ word, and
            // under leading-zero suppression it is the SCALE: 2:4 and 2:5 differ by exactly ten. A set that said INCH,TZ
            // and nothing more was read at 2:4, ten times too large, and only the unit and the zeros were ever retried.
            // Every alternative is tried now, and of those under which every hole lands on the board, the one whose holes
            // spread widest is taken: the scales differ by factors of ten, so at the true one the holes fill the board,
            // and one step smaller they huddle in a tenth of it (a file of two mounting holes fits inside at both).
            string? undecided = null;
            if (read.Format.RequiredAGuess && !crossCheck.Agrees)
            {
                var fits = new List<(ExcellonReadResult Read, DrillExtentsCheck Check)>();
                foreach (var candidate in GuessAlternatives(read.Format))
                {
                    ExcellonReadResult retry;
                    try
                    {
                        retry = ReadDrill(candidate);
                    }
                    catch (IOException) { break; }

                    if (retry.Refusal is not null || (retry.Hits.Count == 0 && retry.Slots.Count == 0)) continue;
                    var retryCheck = ExcellonReader.CrossCheckExtents(retry, artworkExtent);
                    // readings that land the holes in the same places are one answer: the first spelling of it is kept
                    if (retryCheck.Agrees && !fits.Any(f => f.Read.Extents == retry.Extents)) fits.Add((retry, retryCheck));
                }
                fits.Sort((a, b) => Spread(b.Check).CompareTo(Spread(a.Check)));
                // Decisive: one answer, or the widest spreads the holes at least twice as wide as the next. A few holes
                // fit inside the artwork at several scales, and only one of them fills it; a single hole fits at all of
                // them equally, and then nothing is chosen for the user.
                if (fits.Count == 1 || (fits.Count > 1 && Spread(fits[0].Check) >= 2 * Spread(fits[1].Check) && Spread(fits[0].Check) > 0))
                {
                    var b = fits[0];
                    messages.Add(
                        $"{file.FileName}: read as {read.Format}, {crossCheck.HitsOutside:N0} of " +
                        $"{crossCheck.HitCount:N0} hole(s) fell outside the artwork. The file does not state that, " +
                        $"so it was settled against the artwork instead, as {b.Read.Format} — under which every " +
                        $"hole lands on the board. {b.Check.Spans(destDbuPerMicron)}");
                    read = SettledByArtwork(b.Read);
                    crossCheck = b.Check;
                }
                else if (fits.Count > 1)
                    undecided = $"Every hole lands on the artwork under each of {string.Join(", ", fits.Select(f => f.Read.Format.ToString()))}, " +
                                "and the artwork cannot choose between them.";
            }

            if (read.Format.RequiredAGuess && (resolveDrillFormat is not null || standingFormat is not null))
            {
                // the prompt shows where the holes land under each setting it is given, before anything is imported
                crossCheck = crossCheck with
                {
                    Report = undecided is null ? crossCheck.Report : $"{crossCheck.Report} {undecided}",
                    DbuPerMicron = destDbuPerMicron,
                    Recheck = o =>
                    {
                        ExcellonReadResult again;
                        try { again = ReadDrill(o); }
                        catch (IOException ex) { return new DrillExtentsCheck(false, 0, 0, 0, 0, $"The file could not be read again: {ex.Message}"); }
                        return again.Refusal is { } why
                            ? new DrillExtentsCheck(false, 0, 0, 0, 0, why)
                            : ExcellonReader.CrossCheckExtents(again, artworkExtent) with { DbuPerMicron = destDbuPerMicron };
                    },
                };
                var choice = standingFormat
                             ?? resolveDrillFormat!(file.FileName, read.Format, crossCheck,
                                                    drillFiles.Count - drillIndex - 1);
                if (choice is null)
                {
                    messages.Add("The drill format was not settled, so nothing was imported.");
                    return Nothing(messages, drillCandidates, archivePaths);
                }
                if (choice.ApplyToAll && standingFormat is null)
                {
                    standingFormat = choice;
                    messages.Add(
                        choice.Override is null
                            ? $"{file.FileName}: the inferred drill format was accepted for this file and " +
                              "every remaining drill file in the set, each read as its own inference."
                            : $"{file.FileName}: the drill format stated here was applied to every " +
                              "remaining drill file in the set as well.");
                }
                if (choice.Override is { } overrides)
                {
                    read = ReadDrill(overrides);
                    if (read.Refusal is { } reread)
                    {
                        messages.Add($"{file.FileName}: {reread}");
                        continue;
                    }
                    crossCheck = ExcellonReader.CrossCheckExtents(read, artworkExtent);
                    Register(ref read, ref crossCheck);
                }
            }

            messages.Add($"{file.FileName}: {read.Format}. {string.Join(" ", read.Format.Evidence)}");
            if (!crossCheck.Agrees) messages.Add($"{file.FileName}: {crossCheck.Report}");

            // GI5 R-gi5-4. The read as the drill FILE itself left it, kept before either companion
            // speaks: it is the only way to tell a value the file declared from a value a companion
            // contributed, and "if the two companions disagree, prefer neither" needs exactly that.
            var fileOwnRead = read;

            // GI4 R-gi4-7. AFTER the format is settled and never before: the listing is matched by
            // tool number AND diameter, and a diameter cannot be compared until the file's own unit
            // is known. It contributes the plating column and nothing else — the drill file remains
            // authoritative about every hit, every coordinate and every diameter.
            if (companions.ListingFor(file.Path) is { } listing)
            {
                read = ExcellonReader.ApplyToolListing(read, listing, destDbuPerMicron, out var listingNotes);
                foreach (string note in listingNotes) messages.Add($"{file.FileName}: {note}");
            }

            // GI5 R-gi5-4. Where a drill file declares nothing, the netlist's per-record plating flag
            // settles it — and the case that matters is a board's mounting holes, because a
            // millimetre-scale barrel modelled as plated shorts every layer it passes through and
            // produces a run that completes cleanly and is wrong.
            if (netlists.Any)
            {
                read = netlists.ApplyPlating(read, fileOwnRead, out var platingNotes);
                foreach (string note in platingNotes) messages.Add($"{file.FileName}: {note}");
            }

            bool? plated = read.Plated ?? ExcellonReader.PlatingFromFileName(file.Path);
            string layerName = plated == false ? "Drill (non-plated)" : "Drill";
            if (drillNames.Contains(layerName, StringComparer.OrdinalIgnoreCase))
                layerName = $"{layerName} ({Path.GetFileNameWithoutExtension(file.Path)})";
            drillNames.Add(layerName);

            drillReads.Add((file, read, layerName));
        }

        // ── 6-7 (first pass). The post-read stage, against the technology the import starts on ──
        //
        // Everything from the identity cascade to the proposed rows, run once here and again only if
        // the dialog chooses a different technology (R-gt-2) — see BuildProposal. Its messages are
        // held back until step 6, where they have always been said.
        var proposal = BuildProposal(reads, drillReads, jobFunctionByName, useTech ?? destTech, useTech is not null);
        var identities = proposal.Identities;

        // R-L4g-4: an artwork set with no drill data imports, and says so — it is a perfectly ordinary
        // thing to want, and it must not read as a failure.
        if (drillReads.Count == 0 &&
            !identities.Any(i => string.Equals(i.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal)))
        {
            messages.Add(
                "No drill data was read, so no vias were reconstructed. Any via in this board is present " +
                "as its copper pad only." +
                (drillCandidates.Count > 0
                    ? $" {drillCandidates.Count} drill file(s) next to this folder look like they belong to it — they were NOT imported."
                    : ""));

            // R-L4f-3's refusal, said at the moment it matters. A set whose drill data is emitted in
            // the BINARY (EIA-coded) form never reaches the drill reader at all — the classifier sees
            // bytes that are not text and skips the file as a sibling — so the import succeeds and the
            // board simply has no holes. "Skipped, not text" is true and tells the user nothing they
            // can act on; this names the one cause they can do something about, and only when the set
            // actually came out with no drill data.
            int notText = skipped.Count(s => s.Why.Contains("not text", StringComparison.Ordinal));
            if (notText > 0)
                messages.Add(
                    $"{notText} file(s) in this set are not text and were skipped. A drill file emitted " +
                    "in the BINARY (EIA-coded) form looks exactly like that — circuitRF reads only the " +
                    "ASCII/Excellon form. If this board's holes are missing, re-export the drill data as " +
                    "ASCII and import it with the set.");
        }

        // GI4 R-gi4-8. What a declaration SETTLED is named by the format evidence above, in the same
        // sentence as the format itself. What it did NOT settle has to say why — otherwise a file
        // that was recognised, read and then ignored reads exactly like a file that was skipped, and
        // the whole point of this phase is that those two are different.
        foreach (var declaration in companions.Declarations)
        {
            if (declaration.Refusal is not null || declaration.Scope == GerberDeclarationScope.Artwork) continue;
            if (companions.DrillDeclarationFor(declaration.Path) != declaration) continue;   // already reported

            var inFolder = drillReads.Where(d => SameFolder(d.File.Path, declaration.Path)).ToList();
            if (inFolder.Count == 0)
                messages.Add(
                    $"{declaration.FileName} declares {declaration.Summary} for this job's drill data, " +
                    "but no drill file in its folder was read, so it settled nothing.");
            else if (!inFolder.Any(d => SettledByDeclaration(d.Read.Format)))
                messages.Add(
                    $"{declaration.FileName} declares {declaration.Summary}, and it settled nothing: " +
                    "every drill file in its folder states its own format, and a file is authoritative " +
                    "about itself.");
        }

        // ── 6-7. Layer order, source layers, rows — and the one question (R-L4g-0, R-gt-2) ──────
        control?.SetStageLabel("working out the layer stack");
        int proposalAt = messages.Count;
        messages.AddRange(proposal.Messages);
        var rows = proposal.Rows;

        IReadOnlyDictionary<LayerKey, LayoutFragment.LayerReconciliationChoice>? choices = null;
        if (resolveMapping is not null && rows.Count > 0)
        {
            // R-gt-2. Asked on EVERY import with rows, not only one with an unidentified file — which
            // technology the board lands in is a question about the whole set. Re-proposing runs the
            // post-read stage again against another technology and reads nothing: the reads above are
            // the expensive part (~1.8 s Release on a 20-layer set) and the stage is arithmetic.
            var request = new ImportMappingRequest(
                rows, proposal.CopperTopToBottom.Count, target,
                technology => BuildProposal(reads, drillReads, jobFunctionByName,
                                            technology ?? destTech, technology is not null).Rows);
            var answer = resolveMapping(request);
            if (answer is null)
            {
                messages.Add("Layer mapping was cancelled, so nothing was imported.");
                return Nothing(messages, drillCandidates, archivePaths);
            }

            if (answer.Target != target)
            {
                useTech = null;
                if (answer.Target.UsePath is { } chosenPath && (useTech = LoadTarget(chosenPath, messages)) is null)
                    return Nothing(messages, drillCandidates, archivePaths);
                target = answer.Target;

                messages.RemoveRange(proposalAt, proposal.Messages.Count);
                proposal = BuildProposal(reads, drillReads, jobFunctionByName, useTech ?? destTech, useTech is not null);
                messages.InsertRange(proposalAt, proposal.Messages);
            }

            // The dialog may have re-proposed against several technologies before settling, and each
            // one re-stamped the shapes' source keys; put back the ones this proposal names.
            AssignSourceLayers(reads, proposal);
            rows = answer.Rows;
            choices = LayoutLayerMapping.BuildChoices(rows);
        }
        else if (proposal.Unidentified.Count > 0 && rows.Count > 0 && resolveLayerMapping is not null)
        {
            // The dialog is rung 4 and ONLY rung 4: whatever rungs 0-3 identified is settled, and
            // asking about it would make an exactly-identified set (gates 6 and 7) interrupt for
            // nothing. What is left is genuinely unidentified, and nothing else can answer for it.
            var settled = resolveLayerMapping(rows);
            if (settled is null)
            {
                messages.Add("Layer mapping was cancelled, so nothing was imported.");
                return Nothing(messages, drillCandidates, archivePaths);
            }
            rows = settled;
            choices = LayoutLayerMapping.BuildChoices(rows);
        }
        choices ??= LayoutLayerMapping.BuildChoices(rows);

        // The technology everything below is resolved against: the one this import USES (R-gt-1), or
        // the workspace's, which only donates names, keys and colours to the one it mints.
        var mappingTech = useTech ?? destTech;
        identities = proposal.Identities;
        var allIdentities = proposal.AllIdentities;
        var copperTopToBottom = proposal.CopperTopToBottom;
        var sourceLayers = proposal.SourceLayers;
        var keyByFile = proposal.KeyByFile;
        var unidentified = proposal.Unidentified;
        var drills = drillReads
            .Select((d, i) => (d.File, d.Read, Identity: proposal.DrillIdentities[i]))
            .ToList();
        var allShapes = reads.SelectMany(r => r.Read.Shapes.Select(s => s.Shape)).ToList();

        // R-rail27-1b applied: a row answered "copper, after <conductor>" joins the copper order at
        // the stated position and becomes a conductor everywhere downstream — the stackup, the layer
        // table's purpose, and the z-order the technology sorts by. Done HERE, after the answer and
        // before `copperKeys` is read off `copperTopToBottom`, which is the one place the stackup
        // learns how many conductors there are.
        PromoteAnsweredCopper(rows, keyByFile, identities, allIdentities, copperTopToBottom,
                              sourceLayers, proposal.ConductorOffer, messages);
        PromoteMappedCopper(rows, mappingTech, keyByFile, identities, allIdentities, copperTopToBottom,
                            sourceLayers, messages);
        PromoteAnsweredVias(rows, keyByFile, identities, allIdentities, sourceLayers, messages);

        if (rows.Count > 0) messages.Add("Layers: " + LayoutLayerMapping.SummarizeMapping(rows, mappingTech));

        // The FINAL key each file's layer landed on — what the new technology must define, and what a
        // via's barrel and landing must name.
        var finalKeyByFile = allIdentities.ToDictionary(
            i => i.FilePath,
            i => ResolveKey(keyByFile[i.FilePath], choices));

        // R-gt-3 / R-gt-5. Into a technology that already has a stackup, the set's copper must agree
        // with it — count, binding, one file per conductor and rank — and its drill data must land on
        // a via layer. Checked before anything is built or written, so a refusal creates nothing.
        if (useTech is not null &&
            UseRefusal(useTech, copperTopToBottom, allIdentities, finalKeyByFile, sourceLayers, NotVias(drills)) is { } useRefusal)
            return Refused(messages, useRefusal, drillCandidates, archivePaths);

        var reconciled = LayoutFragment.ApplyReconciliation(allShapes, sourceLayers, choices);
        var artwork = new List<GerberImportedShape>(allShapes.Count);
        // Which of those shapes came out of a COMPOSITED read, by reference — the only shapes a via
        // pad may be carved out of. Two files can land on one layer, so "everything on this layer" is
        // not the same set and would re-polygonise a neighbour's untouched artwork.
        var compositedShapes = new HashSet<LayoutShape>(ReferenceEqualityComparer.Instance);
        // Which slice of `artwork` each read contributed — what the raster-fill coalescing below
        // groups within, and the reason its notes can name a FILE and not just a layer.
        var artworkByRead = new (int Start, int Count)[reads.Count];
        {
            int at = 0;
            for (int ri = 0; ri < reads.Count; ri++)
            {
                var read = reads[ri].Read;
                int start = artwork.Count;
                foreach (var imported in read.Shapes)
                {
                    var shape = reconciled.Shapes[at++];
                    artwork.Add(imported with { Shape = shape });
                    if (read.Composited) compositedShapes.Add(shape);
                }
                artworkByRead[ri] = (start, artwork.Count - start);
            }
        }

        // R-L4g-12: %TO.C and %TO.P ride onto the shapes, and NOTHING here builds hierarchy from them.
        //
        // Component membership CAN be declared — %TO.C names a component reference and %TO.P its pad,
        // so grouping pads by component is a lookup rather than the threshold-driven clustering it
        // would otherwise be. The conclusion is still no, on three grounds that survive that:
        //   * There is no cell DEFINITION to build. Two placements of the same part carry different
        //     references and their geometry is in absolute board coordinates, so recovering a shared
        //     cell plus two transforms means INFERRING the transform — the clustering problem again by
        //     another name.
        //   * It would break the round trip. L4c's writer emits no %TO.C, so hierarchy built from it
        //     could not survive a re-export and L4h's byte-identity gate would fail on the first cycle.
        //   * It is not needed. The pads are on the right layers with the right nets either way.
        // This is the site where footprint inference would go. Do not add it here.
        foreach (var imported in artwork)
        {
            imported.Shape.Component = imported.Component;
            imported.Shape.Pin = imported.Pin;
        }

        // ── 7b. Raster fill becomes the region it paints (R-rf3) ────────────────────────────────
        //
        // A CAM tool may express a copper pour by PAINTING it with thousands of abutting scanline
        // strokes rather than emitting a G36/G37 region. The reader is right to keep each one a
        // stroke; what nothing downstream wants is 29,000 overlapping stroked outlines where the
        // board has one pour — the renderer rasterizes all of them every frame, PlanarExtractor
        // meshes all of them, DrcEngine measures clearances against all of them, and L4c's writer
        // writes them all back out.
        //
        // WHY IT IS GROUPED PER READ AND NOT PER LAYER. R-rf3-3 asks for "same layer and same
        // polarity". Per FILE is strictly narrower than per layer and buys two things: two files CAN
        // land on one layer and they are different artwork (the note on CarveClaimedPads below makes
        // the same point about the same hazard), and a composited read is excluded wholesale — which
        // is what settles polarity, since compositing is the only branch in which a clear object
        // reaches a shape at all, and a read that never painted one is uniformly dark by
        // construction. The rest of the key is everything else that makes two strokes
        // interchangeable: layer, net, aperture function, component and pin.
        //
        // The TOLERANCE is the round end cap's arc flattening and it is the only approximation in
        // any of this (R-rf3-5). The destination technology's own default is honoured when it states
        // one; otherwise it is 0.1 µm, and either way the note below says which.
        var coalescedByRead = new Dictionary<int, LayoutRasterFillCoalesce.Plan>();
        if (coalesceRasterFill)
        {
            control?.SetStageLabel("coalescing painted fill");
            long coalesceTol = mappingTech is { DefaultFlattenTolDbu: > 0 } dtech
                ? dtech.DefaultFlattenTolDbu
                : LayoutRasterFillCoalesce.DefaultToleranceDbu(destDbuPerMicron);

            for (int ri = 0; ri < reads.Count; ri++)
            {
                if (reads[ri].Read.Composited) continue;
                // Holes are not a pour: a Gerber drawing of the drill program keeps its strokes as drawn.
                if (string.Equals(identities[ri].Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal)) continue;
                var (start, count) = artworkByRead[ri];
                if (count < LayoutRasterFillCoalesce.MinStrokesPerPaintedRegion) continue;

                string layerName = identities[ri].LayerName;
                var candidates = new List<LayoutRasterFillCoalesce.Candidate>(count);
                for (int i = start; i < start + count; i++)
                {
                    var imported = artwork[i];
                    if (imported.Shape is not PathShape) continue;
                    candidates.Add(new LayoutRasterFillCoalesce.Candidate(
                        imported.Shape,
                        string.Join('\u0001',
                            imported.Shape.Layer.Layer, imported.Shape.Layer.Datatype,
                            imported.Shape.Net, imported.AperFunction, imported.Component, imported.Pin),
                        layerName));
                }

                var plan = LayoutRasterFillCoalesce.Build(candidates, coalesceTol, perRegion: true);
                if (!plan.IsEmpty) coalescedByRead[ri] = plan;
            }

            if (coalescedByRead.Count > 0)
            {
                var regionsByFirst = new Dictionary<LayoutShape, IReadOnlyList<LayoutShape>>(ReferenceEqualityComparer.Instance);
                var replacedStrokes = new HashSet<LayoutShape>(ReferenceEqualityComparer.Instance);
                foreach (var plan in coalescedByRead.Values)
                {
                    foreach (var (shape, regions) in plan.RegionsByFirstReplaced) regionsByFirst[shape] = regions;
                    replacedStrokes.UnionWith(plan.Replaced);
                }

                var rebuilt = new List<GerberImportedShape>(artwork.Count);
                foreach (var imported in artwork)
                {
                    if (regionsByFirst.TryGetValue(imported.Shape, out var regions))
                        foreach (var region in regions) rebuilt.Add(imported with { Shape = region });
                    else if (!replacedStrokes.Contains(imported.Shape))
                        rebuilt.Add(imported);
                }
                artwork.Clear();
                artwork.AddRange(rebuilt);
            }
        }

        // ── 8. Vias (R-L4f) ─────────────────────────────────────────────────────────────────────
        control?.SetStageLabel("reconstructing vias");
        var copperKeys = copperTopToBottom.Select(c => finalKeyByFile[c.FilePath]).ToList();
        var copperPaths = copperTopToBottom.Select(c => c.FilePath).ToHashSet(StringComparer.Ordinal);
        int compositedCopper = reads.Count(r => r.Read.Composited && copperPaths.Contains(r.File.Path));
        IReadOnlyList<GerberImportedShape> remaining = artwork;
        var drillShapes = new List<LayoutShape>();
        int vias = 0, declaredVias = 0, unpairedHoles = 0, componentHoles = 0, slots = 0, tools = 0, hits = 0;

        // The pads a composited COPPER layer painted before its pour swallowed them, on the layer key
        // that file actually landed on. Copper only: a hole through a solder mask is not a via, and
        // offering mask openings as pads would pair holes to them wherever the copper was composited
        // away. Every pad is already inside the copper in `remaining`, so anything that claims one owes
        // that layer the same disc back — which is what CarveClaimedPads below does.
        IReadOnlyList<GerberImportedShape> compositedPads =
        [
            .. reads
                .Where(r => r.Read.CompositedFlashes.Count > 0 && copperPaths.Contains(r.File.Path))
                .SelectMany(r => r.Read.CompositedFlashes.Select(f =>
                {
                    var onLayer = (CircleShape)LayoutGeometry.Clone(f.Shape);
                    onLayer.Layer = finalKeyByFile[r.File.Path];
                    return f with { Shape = onLayer };
                })),
        ];
        var carved = new List<CircleShape>();

        var netlistHoles = netlists.Any ? netlists.Holes : null;
        var netlistSpans = new List<string>();
        var spanByDrillFile = new Dictionary<string, DrillSpan>(StringComparer.Ordinal);
        int netlistVias = 0, netlistComponentHoles = 0, netlistHolesUncovered = 0;

        foreach (var (file, read, identity) in drills)
        {
            var drillKey = finalKeyByFile[identity.FilePath];

            // GI5 R-gi5-5, and designer report round 25. The span comes from the first of these that states one,
            // and the line below names which: the drill file's own FileFunction attribute, a board netlist in the
            // set, the drill file's NAME (a set drilled by layer pair names each file for its pair). NOTHING here
            // synthesises a stackup entry per distinct span — one is applied to the via entry this file already
            // mints.
            var span = read.Span is { FromLayer: > 0, ToLayer: > 0 } declared ? declared : null;
            string? spanEvidence = span is not null ? "Its FileFunction attribute" : null;
            if (span is null && netlists.Any)
            {
                var (fromNetlist, found, _, uncovered) = netlists.SpanFor(read, copperKeys.Count);
                netlistSpans.AddRange(found);
                if (fromNetlist is not null)
                {
                    span = fromNetlist;
                    spanEvidence = $"The board netlist ({string.Join(", ", netlists.Usable.Select(n => n.FileName))})";
                }
                else if (found.Count > 1)
                    messages.Add(
                        $"{file.FileName}: the board netlist names {found.Count} different layer spans " +
                        $"for this file's holes ({string.Join(", ", found)}), so it settled none — one " +
                        "drill file is one stackup entry and it cannot carry two. Split them into one " +
                        "drill file per span if the difference matters.");
                if (uncovered > 0 && fromNetlist is not null)
                    messages.Add(
                        $"{file.FileName}: the span below was read from the {read.Hits.Count - uncovered} " +
                        $"hole(s) the netlist covers; {uncovered} more are not in it and were given the " +
                        "same span.");
            }
            if (span is null && GerberLayerCascade.DrillSpanFromName(file.Path) is { } named)
            {
                if (named.To <= copperKeys.Count)
                {
                    span = new DrillSpan(named.From, named.To, DrillSpan.KindOf(named.From, named.To, copperKeys.Count), read.Plated);
                    spanEvidence = "Its file name";
                }
                else
                    messages.Add(
                        $"{file.FileName}: its name reads as the layer pair {named.From}-{named.To}, but this set has " +
                        $"{copperKeys.Count} copper layer(s), so the name was not taken as a span.");
            }

            // The span reaches the stackup entry too, whatever stated it: a blind or buried hole modelled as
            // through-hole is a barrel shorting layers it never touches. Only a span this board can honour —
            // MapSpan treats any other as through-hole and says so, and an entry narrowed at its one in-range end
            // would contradict that sentence. Recorded top first, as the stackup reads.
            if (span is { FromLayer: >= 1, ToLayer: >= 1 } &&
                span.FromLayer <= copperKeys.Count && span.ToLayer <= copperKeys.Count)
                spanByDrillFile[identity.FilePath] = span with
                {
                    FromLayer = Math.Min(span.FromLayer, span.ToLayer),
                    ToLayer = Math.Max(span.FromLayer, span.ToLayer),
                };
            var spanLayers = DrillViaPairing.MapSpan(span, drillKey, copperKeys, spanEvidence,
                netlists.Any ? "its FileFunction attribute, the board netlist or its file name"
                             : "its FileFunction attribute or its file name");
            var paired = DrillViaPairing.Pair(
                remaining, read, spanLayers.Barrel, spanLayers.Landing, destDbuPerMicron, compositedCopper,
                compositedPads, copperKeys, netlistHoles);

            if (paired.Refusal is { } refusal)
            {
                messages.Add($"{file.FileName}: {refusal}");
                continue;
            }

            drillShapes.AddRange(paired.AllShapes);
            remaining = paired.RemainingArtwork;
            compositedPads = paired.RemainingCompositedPads;
            carved.AddRange(paired.CarvedPads);
            vias += paired.Vias.Count;
            declaredVias += paired.DeclaredVias;
            unpairedHoles += paired.UnpairedHoles.Count;
            componentHoles += paired.ComponentHoles.Count;
            slots += paired.Slots.Count;
            tools += read.Tools.Count;
            hits += read.Hits.Count;

            netlistVias += paired.NetlistVias;
            netlistComponentHoles += paired.NetlistComponentHoles;
            netlistHolesUncovered += paired.NetlistUnclassified;

            messages.Add($"{file.FileName}: {read.Tools.Count} tool(s), {read.Hits.Count} hit(s) → {paired.Vias.Count} via(s). {spanLayers.Note}");
            foreach (var diagnostic in paired.Diagnostics) messages.Add($"{file.FileName}: {diagnostic}");
            foreach (var diagnostic in read.Diagnostics)
            {
                // GI5 R-gi5-12: REPLACE the apology, never print it beside its replacement. The drill
                // reader's sentence is about the drill FILE alone; the line above has already said what
                // the whole set stated, or that nothing did.
                if (diagnostic.StartsWith(NoSpanDeclared, StringComparison.Ordinal)) continue;
                messages.Add($"{file.FileName}: {diagnostic}");
            }
            if (!read.ToolDiametersExact)
                messages.Add($"{file.FileName}: at least one tool diameter did not land on a whole DBU and was rounded.");
        }

        if (carved.Count > 0)
        {
            int before = remaining.Count;
            remaining = CarveClaimedPads(remaining, carved, compositedShapes, destDbuPerMicron,
                                             ArcToleranceDbu(arcToleranceMicrons, destDbuPerMicron));
            messages.Add(
                $"{carved.Count:N0} via pad(s) were cut back out of the pour they had been composited " +
                "into, so the copper is not counted twice — each one is now the pad of a via object " +
                "instead of part of the surrounding copper. The layer's copper is unchanged: every pad " +
                "cut lay wholly inside it, and the via puts the same disc back." +
                (remaining.Count != before ? $" ({before:N0} → {remaining.Count:N0} artwork shape(s).)" : ""));
        }

        // ── 8b. Net names, from the netlist (GI5 R-gi5-6, R-gi5-8, R-gi5-9) ─────────────────────
        //
        // THE ONE THING THIS PHASE GIVES BACK THAT IS OTHERWISE PERMANENTLY LOST. A clear-polarity
        // layer has had its per-object identities unioned away by compositing and no amount of
        // re-reading the artwork recovers them — but a netlist coordinate still falls INSIDE the
        // composited region, so the union that destroyed the pad's identity did not destroy its
        // LOCATION, and the region containing it can be named.
        //
        // Runs AFTER the carve, deliberately: CarveClaimedPads rebuilds the shapes it cuts, so a name
        // attached before it would be attached to a shape that is no longer in the document.
        //
        // R-gi5-1 holds here as hard as anywhere: this walks a list it was handed and sets a string
        // on shapes already in it. Nothing is created, moved or removed.
        NetlistAttachment? netlistNets = null;
        if (netlists.Any)
        {
            var named = new List<LayoutShape>(remaining.Count + drillShapes.Count);
            named.AddRange(remaining.Select(s => s.Shape));
            named.AddRange(drillShapes);

            netlistNets = netlists.AttachNets(named, copperKeys);
            messages.Add(
                $"Net names: {netlistNets.ShapesNamed:N0} shape(s) took a net name from the board " +
                $"netlist ({netlistNets.Containment:N0} coordinate(s) fell inside a shape, " +
                $"{netlistNets.Near:N0} within {netlists.ToleranceText} of one — one count of the " +
                "netlist's own coordinate resolution, which is the whole of the tolerance used). " +
                $"{netlistNets.AlreadyNamed:N0} already carried the same name from the artwork's own " +
                "attributes.");
            foreach (string note in netlistNets.Messages) messages.Add(note);
        }

        // ── 9. The technology: the one this import USES (R-gt-1), or one it mints (R-L4g-8) ─────
        control?.SetStageLabel("building the technology");
        var tech = useTech ?? MintTechnology(
            importName, identities, allIdentities, copperTopToBottom, copperKeys, finalKeyByFile, destTech,
            sourceLayers, reads, drills, artwork, job, spanByDrillFile, destDbuPerMicron, messages);
        if (useTech is not null)
            ReportUse(useTech, target.UsePath!, rows, allIdentities, copperKeys, finalKeyByFile, job,
                      destDbuPerMicron, messages);
        else
            GerberImportPlanes.Apply(tech, [.. remaining.Select(s => s.Shape), .. drillShapes], destDbuPerMicron, messages);

        // ── 10. Write (R-L4g-13) — nothing is created before this point ─────────────────────────
        //
        // THE LAST CANCELLATION CHECKPOINT, and the stage's last unit, in one call — TickStage checks
        // the token and advances the counter, so the bar reaches its own end here and NOTHING after
        // this line touches `control` at all.
        //
        // That is the point of doing it here rather than after the write. Past this line the import
        // is creating a folder, a technology and a cell, and a token check landing between any two of
        // those would throw with the cell already on disk — turning R-L4g-14's "nothing was created"
        // into a lie told by the cancellation path itself. The write is ~150 ms on a real 20-layer
        // board, so running it to the end costs a cancelling user nothing they would notice, and a
        // full bar labelled "writing the cell" for those 150 ms is the honest reading of it.
        control?.TickStage(1, "writing the cell");
        string importDir = ImportFolder.Create(parentDir, importName);
        string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(importDir));
        string cellDir;
        string techPath;
        try
        {
            if (target.UsePath is { } used)
            {
                // R-gt-1, D5: the chosen file is REFERENCED and nothing is written to it — not its
                // name, not a layer, not a stackup entry. The .clay below is what points at it.
                techPath = used;
            }
            else
            {
                techPath = Path.Combine(importDir, folderName + ".ctech");
                tech.Name = folderName;
                TechPersistence.SaveToFile(techPath, tech);
            }

            cellDir = CellFolder.CreateCellFolder(importDir, folderName);
            var layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);

            // R-L4g-12: ONE cell, ONE LayoutView, NO sub-cells. Gerber has no hierarchy; the only
            // construct that resembles one is step-and-repeat, which is panelization and which L4e
            // already flattens (its R-L4e-15). No LayoutInstance is created here, ever.
            var view = new LayoutView
            {
                DbuPerMicron = destDbuPerMicron,
                TechRef = CircuitRF.Core.RefPath.ToStored(Path.GetRelativePath(layoutDir, techPath)),
            };
            view.Shapes.AddRange(remaining.Select(s => s.Shape));
            view.Shapes.AddRange(drillShapes);

            string fileName = folderName + ".clay";
            LayoutPersistence.SaveToFile(Path.Combine(layoutDir, fileName), view);

            string ccellPath = Path.Combine(cellDir, CellFolder.CcellFileName);
            var ccell = CellPersistence.LoadFromFile(ccellPath);
            ccell.PrimaryLayout = fileName;
            CellPersistence.SaveToFile(ccellPath, ccell);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // R-L4g-14: "nothing was created" has to stay literally true on every exit path.
            ImportFolder.RemoveIfEmpty(importDir);
            messages.Add($"The import could not be written ({ex.Message}), so nothing was created.");
            return Nothing(messages, drillCandidates, archivePaths);
        }

        // ── 11. What the user is told (R-L4g-15, -16, -17) ──────────────────────────────────────
        var layerReports = new List<LayerReport>(reads.Count);
        int reportIndex = -1;
        foreach (var ((file, read), identity) in reads.Zip(identities))
        {
            reportIndex++;
            bool orderGuessed = identity.IsConductor && identity.CopperIndex is null;
            layerReports.Add(new LayerReport(
                file.FileName, identity.LayerName, identity.Rung,
                read.FlashCount, read.StrokeCount, read.RegionCount, read.Composited, orderGuessed));

            messages.Add(
                $"{file.FileName} → {identity.LayerName} ({GerberLayerCascade.Describe(identity.Rung)}): " +
                $"{read.FlashCount:N0} flash(es), {read.StrokeCount:N0} stroke(s), {read.RegionCount:N0} region(s)" +
                (read.StepRepeatFactor > 1 ? $", multiplied {read.StepRepeatFactor}× by step-and-repeat" : "") +
                (read.Composited ? " — COMPOSITED for polarity, so its individual shape identities are gone" : "") +
                ".");
            if (read.Composited && read.CompositeReason is { Length: > 0 } reason)
                messages.Add($"{file.FileName}: {reason}");

            // R-rf3-6: a structural change to somebody's artwork is reported, per layer, with both
            // counts — never silently, however much of an improvement it is. This is also the line
            // that makes the whole tier diagnosable from a log when a board comes back looking wrong.
            if (coalescedByRead.TryGetValue(reportIndex, out var coalescePlan))
                foreach (string note in coalescePlan.Notes(destDbuPerMicron))
                    messages.Add($"{file.FileName}: {note}");

            // R-L4g-16: the stroke count is ACTIONABLE, not decorative. A pour that arrived as N
            // parallel strokes is correct artwork that is neither editable copper nor meshable, and the
            // fix already exists in the editor. Name the layer, the count and the action.
            //
            // NOT said about a layer R-rf3 has just coalesced: the Merge it asks for has already
            // happened, and telling someone to perform an action the import performed for them is the
            // one way this advice becomes noise.
            //
            // Nor about a layer that is not copper (a silkscreen's text and a drill map's legend are
            // hundreds of strokes and no pour), nor when coalescing ran and found nothing to merge: then
            // the strokes overlap too little to be a fill, and they are the layer's tracks (designer
            // report, round 18 — every layer of a four-layer set was told it was a "vector-filled pour").
            else if (!coalesceRasterFill && identity.IsConductor && read.StrokeCount >= VectorFillStrokeThreshold)
                messages.Add(
                    $"{identity.LayerName} arrived as {read.StrokeCount:N0} separate strokes — that is a " +
                    "vector-filled pour, which is correct artwork but is neither editable copper nor " +
                    "meshable. Select them on that layer and use the editor's Merge action to turn them " +
                    "into one region before setting up EM ports.");

            foreach (var (command, count) in read.UnknownCommandCounts.OrderByDescending(kv => kv.Value))
                messages.Add($"{file.FileName}: unrecognized command \"{command}\" ({count:N0} occurrence(s)) — skipped.");
            foreach (var (what, count) in read.SkippedConstructCounts.OrderByDescending(kv => kv.Value))
                messages.Add($"{file.FileName}: {count:N0} × {what}.");
            foreach (var diagnostic in read.Diagnostics) messages.Add($"{file.FileName}: {diagnostic}");
            if (!read.CoordinatesExact)
                messages.Add(
                    $"{file.FileName}: the declared format's unit is not a whole number of DBU, so coordinates " +
                    $"were rounded — worst case {read.WorstCaseRoundingErrorDbu:0.###} DBU.");
        }

        var guessedIdentities = identities.Where(i => i.IsGuess).ToList();
        messages.Add(
            $"Imported {reads.Count} artwork file(s) as {layerReports.Count} layer(s) and " +
            $"{remaining.Count + drillShapes.Count:N0} shape(s): " +
            $"{identities.Count(i => i.Rung <= GerberLayerRung.TechnologySuffix)} layer(s) identified exactly, " +
            $"{guessedIdentities.Count} guessed from the file name, " +
            $"{unidentified.Count} mapped by hand.");

        // R-L4h-8: name the PERMANENT, BY-TYPE losses here, once, at the moment they happen — not only
        // in a brief. A user who exports a design, re-imports it and finds their rounded rectangles are
        // now polygons has to be told; and it must be said as a property of the FORMAT, because none of
        // it is something a better reader would recover. The import cannot know which of these the
        // source design actually used (the files carry no such types to lose), so it names the class
        // and only when the class applies — a set with no regions in it says nothing about regions.
        int regionsRead = reads.Sum(r => r.Read.RegionCount);
        var losses = new List<string>();
        if (regionsRead > 0)
            losses.Add(
                $"{regionsRead:N0} filled region(s) arrived as POLYGONS — the format has no rectangle, " +
                "rounded-rectangle or curve type, and a path drawn with a square or extended end style " +
                "is written as its outline, so any of those in the design that produced these files is " +
                "a polygon here");
        if (reads.Any(r => r.Read.Composited))
            // GI5 R-gi5-12. The identities are still gone and always will be — but where a netlist
            // came with the set, the net names are NOT, and the sentence has to stop saying they
            // are. Only the half that is still true is printed.
            losses.Add(
                netlistNets is { ShapesNamed: > 0 }
                    ? "a layer that painted in clear polarity was COMPOSITED, so its individual shape " +
                      $"identities are gone (the geometry is exact); its per-object NET NAMES were " +
                      $"recovered from the board netlist in this set, which is the only reason they " +
                      "survived"
                    : "a layer that painted in clear polarity was COMPOSITED, so its individual shape " +
                      "identities and its per-object net names are gone (the geometry is exact)");
        losses.Add(
            "text is not a type this format carries, so a label in the source design is polygon " +
            "outlines here and cannot become a label again");
        losses.Add(drills.Count > 0
            ? $"a via is written as a copper flash PLUS a drill hit, and the two were rejoined into " +
              $"{vias:N0} via(s) because the drill data came with the artwork — a flash whose hole was " +
              "not in the set stays a plain pad"
            : identities.Any(i => string.Equals(i.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal))
                ? "a via is written as a copper flash PLUS a drill hit; this set's holes came as a Gerber " +
                  "drawing, so each is a barrel on its drill layer beside the copper pad it was drawn with"
                : "a via is written as a copper flash PLUS a drill hit; with no drill file in this set, " +
                  "every via in the source design is here as its copper pad alone");
        messages.Add(
            "What this format cannot carry back, permanently — this is the format's limit, not the " +
            "reader's: " + string.Join("; ", losses) + ".");

        if (guessedIdentities.Count > 0)
            messages.Add(
                "GUESSED from the file name, so check them: " +
                string.Join(", ", guessedIdentities.Select(g => $"{g.FileName} → {g.LayerName}")) + ".");

        if (drills.Count > 0)
            messages.Add(
                $"Drill: {tools:N0} tool(s), {hits:N0} hit(s) → {vias:N0} via(s) ({declaredVias:N0} declared as vias " +
                $"by the files themselves), {unpairedHoles:N0} unpaired hole(s), {componentHoles:N0} component hole(s), " +
                $"{slots:N0} slot(s).");

        // GI5 R-gi5-11. A hole the netlist names and no drill file drilled is information about the
        // SET — one of the two files is from a different revision of this job — and it is invisible
        // without a reader for the netlist. Counted and said; repaired in no way.
        if (netlists.Any && drills.Count > 0 &&
            netlists.HolesNotDrilled(drills.Select(d => d.Read)) is > 0 and var notDrilled)
            messages.Add(
                $"The board netlist names {notDrilled:N0} hole(s) that no drill file in this set drills. " +
                "Nothing was created for them — a netlist is evidence about the artwork, never geometry " +
                "— and the usual cause is that the netlist and the drill data come from different " +
                "revisions of this job.");

        // GI5 R-gi5-13. ONE line with the counts that matter, so the value of the netlist can be read
        // off a run without reading the twenty lines above it. Printed only when there was a netlist:
        // R-gi5-2's absent-is-bit-identical gate is the whole reason this phase is safe to add.
        if (netlists.Any)
        {
            int records = netlists.Usable.Sum(n => n.Records.Count);
            int nets = netlists.Usable.SelectMany(n => n.Nets).Distinct(StringComparer.Ordinal).Count();
            messages.Add(
                $"Board netlist: {records:N0} record(s) read from " +
                $"{string.Join(", ", netlists.Usable.Select(n => n.FileName))} naming {nets:N0} net(s). " +
                $"Holes: {netlistVias:N0} classified as vias, {netlistComponentHoles:N0} as component " +
                $"holes, {netlistHolesUncovered:N0} not covered by it. Pads: " +
                $"{netlistNets?.Containment ?? 0:N0} matched by containment, {netlistNets?.Near ?? 0:N0} " +
                $"by nearest-within-{netlists.ToleranceText}, {netlistNets?.Unmatched ?? 0:N0} matched " +
                $"nothing. Nets: {netlistNets?.ShapesNamed ?? 0:N0} attached, " +
                $"{netlistNets?.Ambiguous ?? 0:N0} region(s) left unnamed for holding more than one. " +
                (netlistSpans.Count > 0
                    ? $"Layer spans found: {string.Join(", ", netlistSpans.Distinct())}."
                    : "No layer span was recoverable from it."));
        }

        if (skippedNames.Count > 0)
            messages.Add($"{skippedNames.Count} file(s) in the set were not artwork or drill data: {string.Join(", ", skippedNames)}.");

        // GI5. A netlist in the set that was recognised and then contributed nothing must not read
        // like a file that was skipped — that difference is the whole point of recognising it.
        if (netlistFiles.Count > 0 && !netlists.Any)
            messages.Add(
                $"{netlistFiles.Count} board netlist(s) were recognised in this set — " +
                $"{string.Join(", ", netlistFiles.Select(f => f.FileName))} — and none of them could be " +
                "used; the reason is above. The import's via, plating and net-name reporting is what it " +
                "would have been without them.");

        if (drillCandidates.Count > 0)
            messages.Add(
                $"{drillCandidates.Count} drill file(s) sit one folder away and share this board's file names: " +
                string.Join(", ", drillCandidates.Select(Path.GetFileName)) +
                ". They were NOT imported — import them with this set if they belong to it.");

        // The technology is named relative to where the import was put — the workspace in the GUI, the
        // output folder in `convert` — the way the user would find it, and so that the summary prints no
        // machine path (a figure of the Messages panel carries this sentence; brief R-an02-6).
        messages.Add(target.UsePath is null
            ? $"This import wrote its own technology, {folderName}.ctech, next to the cell, and left the " +
              "workspace's technology untouched. A Gerber set describes a whole board's drawing layers, and " +
              "grafting them onto a technology other cells share is a permanent cost for a temporary " +
              "convenience."
            : $"This import uses the technology '{tech.Name}' " +
              $"({Path.GetRelativePath(parentDir, techPath).Replace('\\', '/')}): the layout references it, no " +
              "technology was written, and nothing in that one was changed.");

        // R-L4g-17, unchanged from L4d's R-L4d-19: the whole set comes in, unfiltered, because cropping
        // is an EDIT and the editor already has one.
        messages.Add(
            "The whole file set was imported. A real board is not a MoM problem as a whole — crop the " +
            "region you intend to simulate before setting up EM ports.");

        return new ImportResult(
            false, [cellDir], cellDir, importDir, techPath, tech,
            layerReports, drillCandidates, skippedNames, messages, archivePaths);
    }

    /// <summary>
    /// R-gt-2 — everything between the reads and the dialog, for ONE technology: the identity cascade
    /// (R-L4g-5), the copper order (R-L4g-10), the source layers and the proposed rows (R-L4g-7).
    /// </summary>
    /// <remarks>
    /// <b>It reads nothing.</b> The reads are the import's cost — ~1.8 s Release on a 20-layer set —
    /// and this is arithmetic over them, so the dialog can ask for it again each time its Technology
    /// choice changes and the rows it shows are the rows the import will apply. Its messages are
    /// returned rather than posted, so the proposal that is NOT used says nothing.
    ///
    /// <para>One side effect, on purpose: every artwork shape is stamped with its file's source key,
    /// because <see cref="LayoutLayerMapping.Propose"/> counts shapes by key. A later proposal
    /// re-stamps them, which is why the import calls <see cref="AssignSourceLayers"/> once more for
    /// the proposal it settles on.</para>
    /// </remarks>
    /// <param name="use">True when <paramref name="tech"/> is the technology the import will USE
    /// rather than a donor to the one it mints — an unmatched row then defaults to Keep as unknown,
    /// since nothing is ever added to a technology that is used (R-gt-4).</param>
    private static Proposal BuildProposal(
        IReadOnlyList<(GerberFileClass File, GerberReadResult Read)> reads,
        IReadOnlyList<(GerberFileClass File, ExcellonReadResult Read, string LayerName)> drillReads,
        IReadOnlyDictionary<string, string> jobFunctionByName,
        Technology? tech,
        bool use)
    {
        var messages = new List<string>();

        // ── 4. The identity cascade (R-L4g-5) ───────────────────────────────────────────────────
        var identities = new List<GerberLayerIdentity>(reads.Count);
        foreach (var (file, read) in reads)
        {
            jobFunctionByName.TryGetValue(file.FileName, out string? jobFunction);
            identities.Add(GerberLayerCascade.Identify(file.Path, read, jobFunction, tech));
        }
        var drillIdentities = drillReads
            .Select(d => GerberLayerCascade.IdentifyDrill(d.File.Path, d.Read.FileFunction, tech, d.LayerName))
            .ToList();

        // An artwork file named for drill holes, in a set whose plated (or unstated) holes come from drill files: a drill
        // map, read as the drawing it is. See GerberLayerCascade.AsDrillMap.
        var holeFiles = drillReads.Where(d => (d.Read.Plated ?? ExcellonReader.PlatingFromFileName(d.File.Path)) != false)
                                  .Select(d => d.File.FileName).ToList();
        if (holeFiles.Count > 0)
            for (int k = 0; k < identities.Count; k++)
                if (GerberLayerCascade.AsDrillMap(identities[k], tech) is { } map)
                {
                    identities[k] = map;
                    messages.Add($"{map.FileName}: its name says drill, but this set's holes come from its drill file(s) " +
                                 $"({string.Join(", ", holeFiles)}), so it was read as a drill map — a drawing on 'Drill Map' " +
                                 "that drills nothing. Map it to the via layer in the table if it really is the holes.");
                }

        // ── 6. Layer order (R-L4g-10) ───────────────────────────────────────────────────────────
        var conductors = identities.Where(i => i.IsConductor).ToList();
        // GI1 R-gi1-4. A numeric prefix in the file names, when EVERY conductor has one and they are
        // all distinct, is what a production output set uses to say its own stack order — and it is a
        // far better tiebreak than the alphabetical one it replaces here ("Layer_10" sorts before
        // "Layer_2"). It is applied strictly INSIDE SideRank, so it can only order the layers whose
        // side is unknown; a file the cascade identified as Top or Bottom keeps that position
        // whatever its number says. That bound is the whole safety argument: the worst a misleading
        // prefix can do is shuffle the inner layers, which is the case that was already being
        // guessed.
        var prefixes = NumericPrefixes(conductors);
        var copperTopToBottom = conductors
            .OrderBy(c => c.CopperIndex ?? SideRank(c.Side))
            .ThenBy(c => prefixes is null ? 0 : prefixes[c.FilePath])
            .ThenBy(InnerRank)                                  // "Inner 2" before "Inner 10"
            .ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // AFTER the order and BEFORE the report, because the report must name the layers as the rest
        // of the import will call them. See NameBottomConductor.
        NameBottomConductor(identities, copperTopToBottom, tech, messages);
        var guessedOrder = copperTopToBottom.Where(c => c.CopperIndex is null).ToList();

        if (conductors.Count > 0 && guessedOrder.Count == 0)
            messages.Add(
                $"Copper stack order was DECLARED for all {conductors.Count} copper layer(s): " +
                string.Join(", ", copperTopToBottom.Select(c => c.LayerName)) + ", top to bottom.");
        else if (guessedOrder.Count > 0)
            // A silently wrong stack order produces a simulation that runs cleanly and answers a
            // different question (L4d's R-L4d-5), which is why the guess must never be
            // indistinguishable from the declaration.
            //
            // GI1 R-gi1-5: naming the numeric prefix does NOT promote this out of the guessed class.
            // A prefix is a convention and a set numbered in export order rather than stack order
            // exists. But "we had nothing" and "we used the numbering the files carry" are different
            // guesses and the reader can only check the second one.
            messages.Add(
                $"Copper stack order was GUESSED for {guessedOrder.Count} of {conductors.Count} copper layer(s) — " +
                string.Join(", ", copperTopToBottom.Where(guessedOrder.Contains).Select(g => g.LayerName)) +
                " — because neither the job file nor %TF.FileFunction ranked them" +
                (prefixes is null
                    ? ". The order used, top to "
                    : ", so the numeric prefix in the file names was used instead. The order used, top to ") +
                "bottom, is: " + string.Join(", ", copperTopToBottom.Select(c => c.LayerName)) + ".");

        BindDrillsBySpan(drillIdentities, copperTopToBottom.Count, tech, messages);
        if (use) BindRemainingDrillsToThrough(drillIdentities, drillReads, copperTopToBottom.Count, tech, messages);

        // ── 7. Source layers, and the one reconciliation (R-L4g-0, R-L4g-7, R-L4g-11) ───────────
        var allIdentities = new List<GerberLayerIdentity>(identities);
        allIdentities.AddRange(drillIdentities);

        var (sourceLayers, keyByFile) = BuildSourceLayers(allIdentities, copperTopToBottom, tech, messages);

        var proposalRows = new List<LayerMappingRow>();
        var proposal = new Proposal(
            identities, drillIdentities, allIdentities, copperTopToBottom, sourceLayers, keyByFile,
            proposalRows, identities.Where(i => i.Rung == GerberLayerRung.Unidentified).ToList(),
            copperTopToBottom.Select(c => c.LayerName).ToList(), messages);
        AssignSourceLayers(reads, proposal);

        var allShapes = reads.SelectMany(r => r.Read.Shapes.Select(s => s.Shape)).ToList();
        // R-rail27-1b: EVEN WITH NO DESTINATION TECHNOLOGY. A Gerber set imported into a fresh
        // workspace has nothing to reconcile against and used to get no rows at all — so the dialog
        // never ran, and the one question this import genuinely cannot answer for itself (is that
        // unclassified file a plane?) was never asked on exactly the path where it matters most.
        var rows = LayoutLayerMapping.Propose(allShapes, sourceLayers, tech, evenWithoutDestination: true);

        // WHICH FILE each row is asking about — the one thing the row's own name cannot say here.
        // A layer is a FILE in this format, and a set's files share the board's stem by construction
        // (<board>.gtl, <board>.ssb, …), so every row the cascade could not identify is named after
        // that one stem and the table reads as the same word repeated. The extension is what the
        // author used to tell the layers apart, so the file name rides along and the dialog shows it.
        // One key can hold more than one file (a composited read, or two files donated the same
        // technology layer), so this is a list and not a lookup.
        var filesByKey = new Dictionary<LayerKey, List<string>>();
        foreach (var identity in allIdentities)
        {
            var key = keyByFile[identity.FilePath];
            if (!filesByKey.TryGetValue(key, out var named)) filesByKey[key] = named = [];
            named.Add(identity.FileName);
        }

        var unidentifiedKeys = proposal.Unidentified.Select(i => keyByFile[i.FilePath]).ToHashSet();

        // R-L4g-6: an unmatched row defaults to "Add to technology", following L4b's and L4d's own
        // divergence from the paste path — a file set's layer names are the author's deliberate intent,
        // not an accident of a paste. NOT into a technology the import USES (R-gt-4): nothing is ever
        // added to that one, so an unmatched row stays Keep as unknown, which is Propose's own default.
        //
        // R-rail27-1b's offer: the conductors already in order, top to bottom, as the combo lists
        // them. Only an UNCLASSIFIED row is offered one — rung 4's existing rule is unchanged, and a
        // file the cascade identified as copper is already in this list.
        proposalRows.AddRange(rows.Select(r => r with
        {
            Choice = r.Match == LayerMatchKind.NoMatch && !use
                ? new LayoutFragment.LayerReconciliationChoice(LayoutFragment.LayerReconciliationAction.AddToTechnology)
                : r.Choice,
            SourceDetail = filesByKey.TryGetValue(r.Source, out var named) ? string.Join(", ", named) : null,
            StackupConductors = unidentifiedKeys.Contains(r.Source) ? proposal.ConductorOffer : null,
            Stackup = unidentifiedKeys.Contains(r.Source) ? LayerStackupChoice.Artwork : null,
        }));

        return proposal;
    }

    /// <summary>Stamps every artwork shape with the source key <paramref name="proposal"/> gave its
    /// file — what <see cref="LayoutLayerMapping.Propose"/> counts and what reconciliation maps.</summary>
    private static void AssignSourceLayers(
        IReadOnlyList<(GerberFileClass File, GerberReadResult Read)> reads, Proposal proposal)
    {
        foreach (var ((_, read), identity) in reads.Zip(proposal.Identities))
            foreach (var shape in read.Shapes)
                shape.Shape.Layer = proposal.KeyByFile[identity.FilePath];
    }

    /// <summary>What <see cref="BuildProposal"/> worked out for one technology.</summary>
    private sealed record Proposal(
        List<GerberLayerIdentity> Identities,
        List<GerberLayerIdentity> DrillIdentities,
        List<GerberLayerIdentity> AllIdentities,
        List<GerberLayerIdentity> CopperTopToBottom,
        List<LayerDef> SourceLayers,
        Dictionary<string, LayerKey> KeyByFile,
        IReadOnlyList<LayerMappingRow> Rows,
        List<GerberLayerIdentity> Unidentified,
        List<string> ConductorOffer,
        List<string> Messages);

    /// <summary>The technology a Use target names, or null with the reason said.</summary>
    internal static Technology? LoadTarget(string path, List<string> messages)
    {
        if (!File.Exists(path))
        {
            messages.Add($"The technology to import into, {path}, does not exist, so nothing was imported.");
            return null;
        }
        try
        {
            return TechPersistence.LoadFromFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                                      or InvalidDataException or NotSupportedException)
        {
            messages.Add($"The technology to import into, {path}, could not be read ({ex.Message}), so nothing was imported.");
            return null;
        }
    }

    /// <summary>
    /// R-gt-3 and R-gt-5 — whether this set's copper and drill data agree with the stackup of the
    /// technology it is being imported INTO, as one sentence naming the files and layers, or null.
    /// </summary>
    /// <remarks>
    /// <b>Why refuse rather than warn.</b> A copper file landing on the wrong conductor of a real
    /// stackup puts every trace on it over the wrong dielectric, and the run that follows completes
    /// cleanly. When the import mints its own technology the order is merely reported, because the
    /// stackup is its own invention and says so; here the stackup is a statement the user chose to
    /// trust, and a set that contradicts it has to be stopped, not annotated.
    /// </remarks>
    private static string? UseRefusal(
        Technology tech,
        IReadOnlyList<GerberLayerIdentity> copperTopToBottom,
        IReadOnlyList<GerberLayerIdentity> allIdentities,
        IReadOnlyDictionary<string, LayerKey> finalKeyByFile,
        IReadOnlyList<LayerDef> sourceLayers,
        IReadOnlySet<string> notVias)
    {
        string techName = tech.Name is { Length: > 0 } n ? n : "the chosen technology";
        var conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();

        string LayerName(LayerKey key) =>
            tech.Layers.FirstOrDefault(l => l.Key == key)?.Name
            ?? sourceLayers.FirstOrDefault(l => l.Key == key)?.Name
            ?? $"{key.Layer}/{key.Datatype}";

        if (copperTopToBottom.Count != conductors.Count)
            return
                $"Refused: this set has {copperTopToBottom.Count} copper file(s) " +
                $"({string.Join(", ", copperTopToBottom.Select(c => c.FileName))}) and '{techName}' has " +
                $"{conductors.Count} conductor(s) ({string.Join(", ", conductors.Select(c => c.Name))}), so " +
                "the set cannot be imported into it. Nothing was created.";

        var landedOn = new Dictionary<int, string>();
        for (int rank = 0; rank < copperTopToBottom.Count; rank++)
        {
            var copper = copperTopToBottom[rank];
            var key = finalKeyByFile[copper.FilePath];
            int at = conductors.FindIndex(c => c.DrawingLayers.Contains(key));

            if (at < 0)
                return
                    $"Refused: {copper.FileName} is copper and was mapped to '{LayerName(key)}', which no " +
                    $"conductor in the stackup of '{techName}' binds. Map it to one of " +
                    $"{string.Join(", ", conductors.Select(c => c.Name))}. Nothing was created.";

            if (landedOn.TryGetValue(at, out string? first))
                return
                    $"Refused: {first} and {copper.FileName} are both mapped to conductor " +
                    $"'{conductors[at].Name}' of '{techName}'. One copper file is one conductor. " +
                    "Nothing was created.";
            landedOn[at] = copper.FileName;

            if (at != rank)
                return
                    $"Refused: {copper.FileName} is copper layer {rank + 1} from the top of this set, but it " +
                    $"was mapped to '{LayerName(key)}', which is conductor {at + 1} " +
                    $"('{conductors[at].Name}') in the stackup of '{techName}'. Its traces would sit over " +
                    "the wrong dielectric. Nothing was created.";
        }

        var viaBound = tech.Stackup.Layers
            .Where(l => l.Kind == StackupKind.Via)
            .SelectMany(l => l.DrawingLayers)
            .ToHashSet();
        foreach (var drill in allIdentities.Where(i =>
                     string.Equals(i.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal) &&
                     !notVias.Contains(i.FilePath)))
        {
            var key = finalKeyByFile[drill.FilePath];
            if (!viaBound.Contains(key))
                return
                    $"Refused: {drill.FileName} is drill data and was mapped to '{LayerName(key)}', which no " +
                    $"via entry in the stackup of '{techName}' binds — its holes would become plain circles " +
                    "and no via would connect anything. Map it to a via layer of that technology. Nothing " +
                    "was created.";
        }

        return null;
    }

    /// <summary>
    /// The drill files that are not interconnect: one that drilled nothing and only routed (the board
    /// outline and its cutouts — GI1 R-gi1-3's rule, which mints them a NON-plated entry), and one that
    /// declares itself non-plated. Into a technology an import uses, neither has to land on a via layer:
    /// mapping a profile route onto a plated via layer would build a conductive wall round the board
    /// (designer report, round 17: an outline route refused with "map it to a via layer").
    /// </summary>
    private static HashSet<string> NotVias(
        IEnumerable<(GerberFileClass File, ExcellonReadResult Read, GerberLayerIdentity Identity)> drills)
    {
        var not = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, read, _) in drills)
        {
            bool? plated = read.Plated ?? ExcellonReader.PlatingFromFileName(file.Path);
            bool routedOnly = read.Hits.Count == 0 && read.Slots.Count > 0;
            if (plated == false || routedOnly && plated != true) not.Add(file.Path);
        }
        return not;
    }

    /// <summary>
    /// R-gt-6 — what an import INTO an existing technology says in place of the stackup it did not
    /// build: every layer kept unknown (R-gt-4), and where the set's job file disagrees with the
    /// chosen stackup, that disagreement (D7). The chosen technology wins; this only says so.
    /// </summary>
    private static void ReportUse(
        Technology tech,
        string techPath,
        IReadOnlyList<LayerMappingRow> rows,
        IReadOnlyList<GerberLayerIdentity> allIdentities,
        IReadOnlyList<LayerKey> copperKeys,
        IReadOnlyDictionary<string, LayerKey> finalKeyByFile,
        GerberJobFile.JobFileContents? job,
        int destDbuPerMicron,
        List<string> messages)
    {
        var kept = rows
            .Where(r => r.Choice.Action == LayoutFragment.LayerReconciliationAction.KeepUnknown)
            .Select(r => (r.SourceName ?? $"{r.Source.Layer}/{r.Source.Datatype}") +
                         (r.SourceDetail is { Length: > 0 } files ? $" ({files})" : ""))
            .ToList();
        if (kept.Count > 0)
            messages.Add(
                $"Kept as unknown layers, because '{tech.Name}' has no layer for them and nothing is added " +
                $"to a technology an import uses: {string.Join(", ", kept)}.");

        // A job file that states no stackup reads back as an EMPTY list, never null — and an empty list handed to
        // GerberStackupMapping.Build takes its no-entries branch and mints the FR-4 guess, which would then be
        // compared against the chosen technology as if the job file had stated it.
        if (job?.MaterialStackup is not { Count: > 0 }) return;

        var nameByKey = tech.Layers.GroupBy(l => l.Key).ToDictionary(g => g.Key, g => g.First().Name);
        var stated = GerberStackupMapping.Build(
            job.MaterialStackup, job.BoardThicknessMm, job.LayerNumber, copperKeys, destDbuPerMicron,
            [.. copperKeys.Select(k => nameByKey.TryGetValue(k, out string? n) ? n : "")],
            [.. allIdentities.Where(IsMaskPasteOrLegend)
                .Select(i => nameByKey.TryGetValue(finalKeyByFile[i.FilePath], out string? n) ? n : i.LayerName)
                .Distinct(StringComparer.Ordinal)]);
        if (stated.Stackup is null) return;

        var fromJob = new Technology { Stackup = stated.Stackup };
        fromJob.Stackup.Top = tech.Stackup.Top;
        fromJob.Stackup.Bottom = tech.Stackup.Bottom;
        var differences = StackupComparison.Differences(tech, fromJob, $"'{tech.Name}'", "the job file").ToList();
        if (differences.Count > 0)
            messages.Add(
                $"WARNING: the set's job file states a stackup that differs from '{tech.Name}' " +
                $"({Path.GetFileName(techPath)}), and the technology you chose was used as it is. " +
                string.Join(" ", differences));
    }

    /// <summary>
    /// Step 9 of an import that MINTS its technology (R-L4g-8, R-L4g-9) — everything it says about
    /// the stackup it built, the via entries it added and the layers it left out. Never reached by an
    /// import that uses an existing technology (R-gt-6): nothing there is built, so none of it is true.
    /// </summary>
    private static Technology MintTechnology(
        string importName,
        IReadOnlyList<GerberLayerIdentity> identities,
        IReadOnlyList<GerberLayerIdentity> allIdentities,
        IReadOnlyList<GerberLayerIdentity> copperTopToBottom,
        IReadOnlyList<LayerKey> copperKeys,
        IReadOnlyDictionary<string, LayerKey> finalKeyByFile,
        Technology? destTech,
        IReadOnlyList<LayerDef> sourceLayers,
        IReadOnlyList<(GerberFileClass File, GerberReadResult Read)> reads,
        IReadOnlyList<(GerberFileClass File, ExcellonReadResult Read, GerberLayerIdentity Identity)> drills,
        IReadOnlyList<GerberImportedShape> artwork,
        GerberJobFile.JobFileContents? job,
        IReadOnlyDictionary<string, DrillSpan> spanByDrillFile,
        int destDbuPerMicron,
        List<string> messages)
    {
        var tech = BuildTechnology(importName, allIdentities, copperTopToBottom, finalKeyByFile, destTech, sourceLayers);
        tech.DefaultDisplayUnit = DisplayUnitFor(reads, drills);

        // GI2 R-gi2-2/R-gi2-6. The skeleton names each conductor entry after the drawing layer it
        // binds, so the Stackup tab and the layer table read as one document rather than two — and
        // the mask/paste/legend layers this set imported as ARTWORK are named so their absence from
        // the stackup is a stated decision. Both are read off the technology this import has just
        // built, which is the only place the final, reconciled names exist.
        var nameByKey = tech.Layers
            .GroupBy(l => l.Key)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var copperLayerNames = copperKeys
            .Select(k => nameByKey.TryGetValue(k, out string? n) ? n : "")
            .ToList();
        var maskNames = allIdentities
            .Where(IsMaskPasteOrLegend)
            .Select(i => nameByKey.TryGetValue(finalKeyByFile[i.FilePath], out string? n) ? n : i.LayerName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var stackup = GerberStackupMapping.Build(
            job?.MaterialStackup, job?.BoardThicknessMm, job?.LayerNumber, copperKeys, destDbuPerMicron,
            copperLayerNames, maskNames);
        if (stackup.Stackup is not null) tech.Stackup = stackup.Stackup;
        messages.AddRange(stackup.Messages);

        ReportLayersLeftOutOfTheStackup(
            allIdentities, artwork, finalKeyByFile, nameByKey, copperKeys, maskNames, messages);

        // GI3 R-gi3-7. The job file's overall board thickness was read, reported once, and then
        // DROPPED — so the one number that could have checked a hand-entered stackup never reached the
        // document anyone enters it in. Carried here rather than inside GerberStackupMapping because it
        // has to survive the branches where that mapping builds no stackup at all (a drill-only set, a
        // job file whose stackup declares nothing electrical): the fact is about the BOARD, not about
        // whether we managed to build rows for it. Nothing derives geometry from it — see
        // Stackup.BoardThicknessDbu.
        if (job?.BoardThicknessMm is { } boardMm && boardMm > 0)
            tech.Stackup.BoardThicknessDbu = PcbUnits.Length(boardMm, destDbuPerMicron);

        // A drill layer is DECLARED by the file set (a drill file was actually read), and a
        // StackupKind.Via entry is what marks the drawing layer it landed on as one — it carries no
        // substrate value and nothing simulates it, so it is added in both branches of R-L4g-9. Without
        // it a bare, unpaired hole re-exports as copper on the drill layer instead of as a drill hit.
        //
        // Its SPAN is named from the stackup's own conductor entries when there are any. A through
        // hole goes from the topmost conductor to the bottommost, which is what the drill files here
        // are read as (no set declared a span), and naming it is what stops the technology validator
        // reporting a via that spans nothing on every import that HAS a job file. A set without one
        // has no conductor entries to name, and inventing two would be a substrate invented under
        // another name — that import already says, in words, that the technology is incomplete.
        var conductorEntries = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();
        int platedViaEntries = 0;
        foreach (var (drillFile, drillRead, identity) in drills)
        {
            // GI1 R-gi1-2. The plating of this file was already settled up in step 5, where it chose
            // the drawing layer's NAME — and was then thrown away, so every drill file, including one
            // that declared itself non-plated, minted a Plated via entry. Settle it once, here, by
            // the same rule, and carry it: PlanarExtractor builds a conductive barrel out of every
            // via entry it can bind, so a 4 mm non-plated mounting hole modelled as plated shorts
            // every layer it passes through and the run completes cleanly.
            bool? plated = drillRead.Plated ?? ExcellonReader.PlatingFromFileName(drillFile.Path);

            // GI1 R-gi1-3. A file that drilled NOTHING and only routed is board outline and cutouts,
            // not interconnect. The entry itself stays — it is the drawing-layer marker that makes a
            // bare opening re-export as a routed feature rather than as copper (see the note above) —
            // but a file that produced no holes is not evidence for a plated barrel spanning the whole
            // board, so it asserts neither plating nor a span.
            //
            // A rout file that says nothing about plating defaults to NON-plated rather than to the
            // usual "null means plated". That is not a symmetry break for its own sake: a slot IS a
            // drawn region on the drill layer, and PlanarExtractor's region branch builds a vertical
            // conductor out of every region on a via-bound layer — so leaving it unstated turns a
            // board outline and its cutouts into metal shorting the whole stack. A rout file that
            // DOES declare itself plated (a castellated edge) keeps what it declared.
            bool routedOnly = drillRead.Hits.Count == 0 && drillRead.Slots.Count > 0;
            bool? entryPlated = routedOnly ? plated ?? false : plated;
            bool conductive = entryPlated != false;

            // Designer round 35 — two files a technology's suffix sent to one layer are one via layer, and two layers are
            // two names: stackup entries are resolved by name, and the validator refuses a repeat.
            if (ViaBinds(tech, finalKeyByFile[identity.FilePath])) continue;

            tech.Stackup.Layers.Add(new StackupLayer
            {
                Kind = StackupKind.Via,
                Name = UniqueEntryName(tech, tech.Layers.FirstOrDefault(l => l.Key == finalKeyByFile[identity.FilePath])?.Name ?? identity.LayerName),
                DrawingLayers = [finalKeyByFile[identity.FilePath]],

                // Fill is a fill MODEL and only means anything for something that is metal, so it is
                // left unstated on an entry that is not — rather than reading "Plated" beside a
                // Plated flag of false.
                Fill = conductive ? ViaFillKind.Plated : null,
                Plated = entryPlated,

                // GI5 R-gi5-5. Where a span is actually KNOWN for this file — the drill file declared
                // one, or the netlist beside it did — the entry names the two conductors that span
                // reaches instead of the whole stack. A blind or buried hole modelled as through-hole
                // is a barrel shorting layers it never touches, which is the same class of silent
                // error as a non-plated mounting hole modelled as metal. No entry is SYNTHESISED per
                // span, which is R-gi5-5's other half: this is the entry the import already mints.
                SpanFromLayer = SpanEndName(identity.FilePath, conductive, conductorEntries, spanByDrillFile, true),
                SpanToLayer = SpanEndName(identity.FilePath, conductive, conductorEntries, spanByDrillFile, false),

                // GI3 R-gi3-4. The default already existed everywhere BUT here: every shipped
                // technology writes 25 µm and StarterTechnologies writes Um(25), while the one
                // document guaranteed to need the field — an imported board — minted its via entries
                // with no wall thickness at all, so it was the only technology in the product that
                // failed its own validator on a field with a known answer. Written through the same
                // constant those five documents now read, at THIS import's resolution, and named as a
                // default in the message below (R-L4d-7's pattern, which the conductivity default in
                // GerberStackupMapping already follows).
                //
                // Only on a conductive entry: wall thickness is a property of metal, and Fill is left
                // unstated on a non-plated hole for the same reason.
                WallThicknessDbu = conductive ? ViaDefaults.PlatedWallThicknessDbu(destDbuPerMicron) : null,
            });

            if (routedOnly)
                messages.Add(
                    $"{drillFile.FileName}: this file routed {drillRead.Slots.Count:N0} slot(s) and " +
                    "drilled no holes, so its layer was marked as a routed layer, not as a plated via " +
                    "layer — it states nothing about what connects to what, and its openings are not " +
                    "extracted as conductors. If these slots are plated (a castellated edge), tick " +
                    "Plated on that stackup entry in the Technology editor.");
            else if (plated == false)
                messages.Add(
                    $"{drillFile.FileName}: these holes are NON-PLATED, so this layer's holes are not " +
                    "conductors and an EM run will not build vias from them. The holes themselves are " +
                    "imported and drawn exactly as they are.");

            if (conductive) platedViaEntries++;
        }

        // Designer feedback 02. A drill layer written as GERBER (an X2 `Plated,1,4,PTH,Drill` or
        // `NonPlated,…,Drill` FileFunction) is read as artwork — its holes arrive as flashes on a
        // drill-purpose layer — so the loop above, which walks the Excellon reads, never saw it, and
        // the board came in with its holes drawn and no Via entry in the stackup. Nothing then built
        // a barrel out of them. The entry is minted here by the same rules: plating and span from the
        // file's own FileFunction, the file name when it states neither, through-hole otherwise.
        //
        // Skipped when an Excellon file of the same plating was read: a production set commonly
        // carries both spellings of ONE drill program, and two entries over the same holes would be
        // two barrels in every hole.
        foreach (var identity in identities)
        {
            if (!string.Equals(identity.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal)) continue;

            var (fnPlated, from, to, kind) = identity.FileFunction is { Length: > 0 } fn
                ? ExcellonReader.ParseFunctionFields(["FileFunction", .. fn.Split(',', StringSplitOptions.TrimEntries)])
                : (null, null, null, null);
            bool? plated = fnPlated ?? ExcellonReader.PlatingFromFileName(identity.FilePath);
            bool conductive = plated != false;
            if (drills.Any(d => ((d.Read.Plated ?? ExcellonReader.PlatingFromFileName(d.File.Path)) != false) == conductive))
            {
                messages.Add(
                    $"{identity.FileName}: a Gerber drawing of drill holes, imported as artwork on '{identity.LayerName}'. " +
                    "An Excellon drill file of the same plating in this set already defines these vias, so no " +
                    "second via entry was added for it.");
                continue;
            }

            // No FileFunction span: the one a via file's name states ("Via_1_2_3"), if it states one.
            string spanSource = from is not null && to is not null ? "stated by its FileFunction attribute" : "";
            if ((from is null || to is null) && GerberLayerCascade.SpanFromName(identity.FilePath) is { } named)
            {
                (from, to) = (named.From, named.To);
                spanSource = "stated by its file name";
            }
            if (spanSource.Length == 0)
                spanSource = "no span was declared by a FileFunction attribute or the file's name, so the whole board";

            var spans = new Dictionary<string, DrillSpan>(StringComparer.Ordinal);
            if (from is not null && to is not null)
                spans[identity.FilePath] = new DrillSpan(from.Value, to.Value, kind ?? "PTH", plated);

            if (ViaBinds(tech, finalKeyByFile[identity.FilePath])) continue;
            tech.Stackup.Layers.Add(new StackupLayer
            {
                Kind = StackupKind.Via,
                Name = UniqueEntryName(tech, tech.Layers.FirstOrDefault(l => l.Key == finalKeyByFile[identity.FilePath])?.Name ?? identity.LayerName),
                DrawingLayers = [finalKeyByFile[identity.FilePath]],
                Fill = conductive ? ViaFillKind.Plated : null,
                Plated = plated,
                SpanFromLayer = SpanEndName(identity.FilePath, conductive, conductorEntries, spans, true),
                SpanToLayer = SpanEndName(identity.FilePath, conductive, conductorEntries, spans, false),
                WallThicknessDbu = conductive ? ViaDefaults.PlatedWallThicknessDbu(destDbuPerMicron) : null,
            });
            if (conductive) platedViaEntries++;
            messages.Add(
                $"{identity.FileName}: drill holes written as Gerber, read as flashes on '{identity.LayerName}' — " +
                (conductive
                    ? $"added to the stackup as a plated via layer spanning {SpanEndName(identity.FilePath, true, conductorEntries, spans, true) ?? "the board"}" +
                      $" to {SpanEndName(identity.FilePath, true, conductorEntries, spans, false) ?? "the board"} ({spanSource}), so every hole on it is a barrel."
                    : "added to the stackup as a NON-PLATED drill layer, so its holes are not conductors."));
        }

        // GI3 R-gi3-4 — said ONCE for the whole import, not once per drill file: it is one fact about
        // one process, and the per-file lines above are already the busiest part of this report.
        if (platedViaEntries > 0)
            messages.Add(
                $"Plated via wall thickness is defaulted to {ViaDefaults.PlatedWallThicknessUm:0.###} µm " +
                $"on {platedViaEntries} via layer(s) and is named here as a default — no Gerber or " +
                "Excellon file states a plating thickness. It is the same value every technology " +
                "shipped with circuitRF uses, and it is a PLATING thickness (the metal on the barrel " +
                "wall), not the hole radius. Above roughly 1 GHz a wall this thick is already many skin " +
                "depths, so an S-parameter run is insensitive to it; a thermal one is not. Change it on " +
                "the Technology editor's Stackup tab.");

        // The defaulted copper as the Copper material, not a bare σ — see PcbStackupMapping.NameDefaultedCopper.
        PcbStackupMapping.NameDefaultedCopper(tech);

        return tech;
    }

    private static bool ViaBinds(Technology tech, LayerKey key)
        => tech.Stackup.Layers.Any(l => l.Kind == StackupKind.Via && l.DrawingLayers.Contains(key));

    private static string UniqueEntryName(Technology tech, string name)
    {
        string candidate = name;
        for (int n = 2; tech.Stackup.Layers.Any(l => string.Equals(l.Name, candidate, StringComparison.Ordinal)); n++)
            candidate = $"{name} {n}";
        return candidate;
    }

    /// <summary>
    /// GI5 R-gi5-5. Which conductor entry one end of a drill file's span names.
    ///
    /// <para>The stack's own end when no span was declared for the file — the pre-GI5 behaviour, and
    /// what a through hole is — and the named conductor when one WAS. A span naming a layer the
    /// stackup does not have falls back to the stack's end rather than to nothing, because an entry
    /// with one end named and the other null is a via that spans nothing, which is exactly what the
    /// technology validator reports.</para>
    /// </summary>
    private static string? SpanEndName(
        string filePath, bool conductive, IReadOnlyList<StackupLayer> conductors,
        IReadOnlyDictionary<string, DrillSpan> spans, bool from)
    {
        if (!conductive || conductors.Count == 0) return null;

        if (spans.TryGetValue(filePath, out var span))
        {
            int index = (from ? span.FromLayer : span.ToLayer) - 1;
            if (index >= 0 && index < conductors.Count) return conductors[index].Name;
        }

        return from ? conductors[0].Name : conductors[^1].Name;
    }

    /// <summary>The opening of <c>ExcellonReader</c>'s own no-span sentence — matched as a PREFIX so
    /// the two copies cannot drift into silently never matching, which is the failure mode of
    /// comparing a whole paragraph.</summary>
    private const string NoSpanDeclared = "No layer span was declared";

    /// <summary>GI4: whether any part of a resolved format came from a companion parameter file.</summary>
    private static bool SettledByDeclaration(DrillFormatInference format) =>
        format.UnitEvidence == DrillFormatEvidence.Declaration ||
        format.DigitsEvidence == DrillFormatEvidence.Declaration ||
        format.ZeroOmissionEvidence == DrillFormatEvidence.Declaration;

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(a)),
                      Path.GetDirectoryName(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>The other readings of a drill file that the file itself did not rule out — one
    /// override per thing that was GUESSED, and their combination. Ordered cheapest-mistake first:
    /// zero suppression is the unknown a headerless file most often leaves open and the one that moves
    /// a coordinate by orders of magnitude, so it is tried before the unit.</summary>
    /// <summary>Every reading of the file that changes only what it did not state: its unit, its zero convention and
    /// its digit count, each tried only when guessed. The inference itself is not among them.</summary>
    private static IEnumerable<DrillFormatOverride> GuessAlternatives(DrillFormatInference inferred)
    {
        bool unitGuessed = inferred.UnitEvidence
            is DrillFormatEvidence.ToolDiameters or DrillFormatEvidence.Defaulted;
        bool zeroGuessed = !inferred.DecimalCoordinates
            && inferred.ZeroOmissionEvidence == DrillFormatEvidence.Defaulted;
        bool digitsGuessed = !inferred.DecimalCoordinates
            && inferred.DigitsEvidence == DrillFormatEvidence.Defaulted;

        GerberUnit[] units = unitGuessed
            ? [inferred.Unit, inferred.Unit == GerberUnit.Inches ? GerberUnit.Millimetres : GerberUnit.Inches] : [inferred.Unit];
        GerberZeroOmission[] zeros = zeroGuessed
            ? [inferred.ZeroOmission, inferred.ZeroOmission == GerberZeroOmission.Leading ? GerberZeroOmission.Trailing : GerberZeroOmission.Leading]
            : [inferred.ZeroOmission];
        foreach (var unit in units)
            foreach (var zero in zeros)
                foreach (var (i, d) in digitsGuessed ? DigitCandidates(unit) : [(inferred.IntegerDigits, inferred.DecimalDigits)])
                {
                    if (unit == inferred.Unit && zero == inferred.ZeroOmission && i == inferred.IntegerDigits && d == inferred.DecimalDigits)
                        continue;
                    yield return new DrillFormatOverride(
                        Unit: unitGuessed ? unit : null,
                        IntegerDigits: digitsGuessed ? i : null, DecimalDigits: digitsGuessed ? d : null,
                        ZeroOmission: zeroGuessed ? zero : null);
                }
    }

    /// <summary>A read whose format the artwork settled, saying so: its retry was read as an override, and "set by the
    /// caller" would name someone who was never asked — in the format's evidence and in the reader's own lines.</summary>
    private static ExcellonReadResult SettledByArtwork(ExcellonReadResult read)
        => read with { Format = SettledByArtwork(read.Format), Diagnostics = [.. read.Diagnostics.Select(ByArtwork)] };

    private static string ByArtwork(string line) => line.Replace("— set by the caller, overriding the file.",
        "— settled against the artwork: the file does not state it, and under it every hole lands on the board.", StringComparison.Ordinal);

    private static DrillFormatInference SettledByArtwork(DrillFormatInference f) => new()
    {
        Unit = f.Unit, UnitEvidence = f.UnitEvidence,
        IntegerDigits = f.IntegerDigits, DecimalDigits = f.DecimalDigits, DigitsEvidence = f.DigitsEvidence,
        ZeroOmission = f.ZeroOmission, ZeroOmissionEvidence = f.ZeroOmissionEvidence,
        DecimalCoordinates = f.DecimalCoordinates, ZeroSuppressionApplies = f.ZeroSuppressionApplies,
        Evidence = [.. f.Evidence.Select(ByArtwork)],
    };

    /// <summary>The digit formats drill files are written in, for one unit — the classic default first.</summary>
    private static (int Integers, int Decimals)[] DigitCandidates(GerberUnit unit) => unit == GerberUnit.Inches
        ? [(2, 4), (2, 5), (2, 3), (2, 6), (3, 4), (3, 5)]
        : [(3, 3), (3, 4), (3, 2), (4, 3), (4, 4), (3, 5)];

    /// <summary>How much of the artwork the holes span: the larger of the two ratios.</summary>
    private static double Spread(DrillExtentsCheck check) => Math.Max(check.WidthRatio, check.HeightRatio);

    /// <summary>Above this, a layer's strokes are a vector-filled pour rather than a handful of traces
    /// — the point at which R-L4g-16's Merge advice is worth giving rather than noise. A real pour is
    /// thousands of strokes; a hand-drawn layer is a few dozen.</summary>
    private const int VectorFillStrokeThreshold = 200;

    /// <summary>Top first, bottom last, everything unranked in between — the ONLY ordering available to
    /// a set that declares none, and the reason R-L4g-10 insists such a set says so by name.</summary>
    /// <summary>
    /// Cuts the pads a via claimed out of the composited copper they were merged into.
    ///
    /// <para>Restricted to <paramref name="compositedShapes"/> BY REFERENCE, not by layer: two files
    /// can land on one layer, and a boolean over everything on that layer would re-polygonise a
    /// neighbour's untouched artwork into the pour — a silent change to shapes nothing asked about.
    /// Only the polygons that compositing itself produced are rebuilt.</para>
    ///
    /// <para>One boolean per LAYER, not one per pad. A board of this shape has a thousand-odd vias and
    /// a pour carrying hundreds of thousands of vertices; a difference per pad would be a thousand
    /// passes over all of it.</para>
    /// </summary>
    private static IReadOnlyList<GerberImportedShape> CarveClaimedPads(
        IReadOnlyList<GerberImportedShape> artwork,
        IReadOnlyList<CircleShape> pads,
        HashSet<LayoutShape> compositedShapes,
        int dbuPerMicron,
        long arcTolDbu)
    {
        var padsByLayer = pads.GroupBy(p => p.Layer).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<GerberImportedShape?>(artwork.Count);
        var rebuilt = new Dictionary<LayerKey, List<GerberImportedShape>>();
        var slotAt = new Dictionary<LayerKey, int>();

        // Everything untouched keeps its place and its identity; each carved layer's shapes come out
        // and its rebuilt ones go back in where the FIRST of them stood, so the layer's artwork does
        // not migrate to the end of the cell.
        foreach (var imported in artwork)
        {
            if (!compositedShapes.Contains(imported.Shape) ||
                !padsByLayer.ContainsKey(imported.Shape.Layer))
            {
                result.Add(imported);
                continue;
            }

            var layer = imported.Shape.Layer;
            if (!rebuilt.TryGetValue(layer, out var replacement))
            {
                rebuilt[layer] = replacement = [];
                slotAt[layer] = result.Count;
                result.Add(null);
            }
            replacement.Add(imported);
        }

        // Descending, so splicing one layer cannot move another layer's slot out from under it.
        foreach (var layer in rebuilt.Keys.OrderByDescending(k => slotAt[k]))
        {
            var group = rebuilt[layer];

            var copper = new Paths64();
            foreach (var imported in group)
                copper.AddRange(LayoutClipper.ToClipperPaths(imported.Shape, arcTolDbu));

            var discs = new Paths64();
            foreach (var pad in padsByLayer[layer])
                discs.AddRange(LayoutClipper.ToClipperPaths(pad, arcTolDbu));

            var tree = new PolyTree64();
            Clipper.BooleanOp(ClipType.Difference,
                              Clipper.Union(copper, LayoutClipper.Rule),
                              Clipper.Union(discs, LayoutClipper.Rule), tree, LayoutClipper.Rule);

            var carvedShapes = LayoutClipper.FromClipperTree(tree, layer, group[0].Shape.Net);
            result.RemoveAt(slotAt[layer]);
            result.InsertRange(slotAt[layer],
                carvedShapes.Select(sh => (GerberImportedShape?)new GerberImportedShape(sh, null, null, null)));
        }

        return [.. result.Where(r => r is not null).Select(r => r!)];
    }

    /// <summary>Where a guessed inner layer sits among the other guessed inner layers. Every one of
    /// them shares a single <see cref="SideRank"/>, so without this they fall back to file name — which
    /// orders "Inner 10" before "Inner 2" whenever the names are what distinguishes them. It is NOT a
    /// <c>CopperIndex</c>: the number came from a file NAME, and the import's own report must go on
    /// calling this stack order a guess.</summary>
    private static int InnerRank(GerberLayerIdentity identity)
    {
        const string prefix = "Inner ";
        return identity.LayerName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(identity.LayerName.AsSpan(prefix.Length), out int n)
            ? n
            : int.MaxValue;
    }

    /// <summary>
    /// GI1 R-gi1-4. The leading run of digits in each conductor's file name, keyed by path — or
    /// <b>null unless EVERY conductor yields one and they are all distinct</b>.
    ///
    /// <para>All-or-nothing on purpose. A prefix on some of the files orders those against each other
    /// and says nothing about where the unnumbered ones go, so a partial answer is not a weaker
    /// version of this evidence — it is a different and worse ordering than the one it would replace.
    /// Repeated prefixes are the same problem: two files claiming position 3 rank equally and fall
    /// through to the alphabetical tiebreak anyway, having first displaced the layers around them.</para>
    ///
    /// <para>Two conditions, not one. The digits are read from the first digit run ANYWHERE in the
    /// name rather than only from position 0, because the numbering in these sets is routinely
    /// preceded by a fixed word — but that run must then START AT THE SAME INDEX in every conductor
    /// name. Without the second condition the rung fires on names that merely CONTAIN digits:
    /// "top_1oz" and "inner_35um" both yield a number, they are distinct, and ordering a stack by
    /// them is nonsense. A shared fixed prefix keeps the index equal by construction, so the pair
    /// admits exactly the sets that are systematically numbered.</para>
    /// </summary>
    private static Dictionary<string, int>? NumericPrefixes(IReadOnlyList<GerberLayerIdentity> conductors)
    {
        if (conductors.Count < 2) return null;

        var byPath = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<int>();
        int? sharedStart = null;
        foreach (var c in conductors)
        {
            if (FirstDigitRun(Path.GetFileNameWithoutExtension(c.FileName)) is not { } run) return null;
            var (n, start) = run;

            // The run must begin at the SAME index in every name. That is what separates a set that
            // is systematically NUMBERED from one whose names merely contain digits: "top_1oz" and
            // "inner_35um" both yield a number, and ordering by it would be nonsense. A fixed word
            // before the number is ordinary and stays allowed, because it is the same word every time.
            sharedStart ??= start;
            if (sharedStart != start) return null;

            if (!seen.Add(n)) return null;
            byPath[c.FilePath] = n;
        }
        return byPath;
    }

    /// <summary>The first run of digits in <paramref name="name"/>, and where it starts — null when
    /// there is none, or when it does not parse (a run longer than an int).</summary>
    private static (int Value, int Start)? FirstDigitRun(string name)
    {
        int i = 0;
        while (i < name.Length && !char.IsAsciiDigit(name[i])) i++;
        if (i == name.Length) return null;
        int start = i;
        while (i < name.Length && char.IsAsciiDigit(name[i])) i++;
        return int.TryParse(name.AsSpan(start, i - start), out int n) ? (n, start) : null;
    }

    private static int SideRank(string? side) => side switch
    {
        "Top" => 0,
        "Bot" => int.MaxValue - 1,
        _ => int.MaxValue / 2,
    };

    /// <summary>
    /// Names the bottom-most conductor "Bottom Copper" when the set numbers its copper from the top
    /// and therefore never spells the word.
    ///
    /// <para><b>Why this is needed.</b> The rung-3 table reads <c>Layer&lt;n&gt;</c> as inner copper
    /// at <c>n - 1</c>, which is right for a mid layer and wrong for the LAST one: on a two-layer
    /// board "layer 2" is the bottom, so the board came out as "Top Copper" plus "Inner 1" and had no
    /// bottom copper at all. That is not only a label — it is the ground plane on most two-layer
    /// boards, and it is the layer someone then has to find in order to set the stackup's ground
    /// reference and its bottom boundary condition.</para>
    ///
    /// <para><b>Why only the bottom, and only under these conditions.</b> The rename asserts a fact
    /// about the stack, so it is allowed exactly where the stack is already known: the ORDER is
    /// resolved, the TOP is identified by something other than this guess, there are at least two
    /// conductors, nothing else claims the bottom, and the layer being renamed was itself a rung-3
    /// guess. A declared <c>Copper,L2,Inr</c> is never touched. The symmetric "first one must be the
    /// top" rule is deliberately NOT here: a set spelling its outer layers with no side word at all
    /// fails the <c>MinIndex</c> floor on layer 1, so its first FILE is not among the conductors and
    /// the first conductor is genuinely an inner layer — renaming it would be confidently wrong in
    /// the one case the rule was meant to catch.</para>
    ///
    /// <para>Reported, because it is a guess — and reported as a rename, since the name it replaces
    /// is the one the file's own name argues for.</para>
    /// </summary>
    private static void NameBottomConductor(
        List<GerberLayerIdentity> identities, List<GerberLayerIdentity> copperTopToBottom,
        Technology? destTech, List<string> messages)
    {
        const string BottomName = "Bottom Copper";

        if (copperTopToBottom.Count < 2) return;
        if (!string.Equals(copperTopToBottom[0].Side, "Top", StringComparison.Ordinal)) return;
        if (copperTopToBottom.Any(c => string.Equals(c.Side, "Bot", StringComparison.Ordinal))) return;

        var last = copperTopToBottom[^1];
        if (last.Rung != GerberLayerRung.Heuristic || last.CopperIndex is not null) return;
        // A name already spoken for is a collision, and two drawing layers sharing one name is worse
        // than the label this is trying to correct.
        if (identities.Any(i => string.Equals(i.LayerName, BottomName, StringComparison.OrdinalIgnoreCase))) return;

        var renamed = last with
        {
            LayerName = BottomName,
            Side = "Bot",
            // Re-resolved, never carried over: the old key was looked up by the OLD name, and a
            // renamed layer pointing at the technology layer its former name found is the silent
            // half of this mistake.
            DestLayer = destTech?.Layers
                .FirstOrDefault(l => string.Equals(l.Name, BottomName, StringComparison.OrdinalIgnoreCase))?.Key,
        };

        copperTopToBottom[^1] = renamed;
        int at = identities.IndexOf(last);
        if (at >= 0) identities[at] = renamed;

        messages.Add(
            $"{last.FileName} was GUESSED to be \"{last.LayerName}\" from its name, but it is the " +
            $"bottom-most copper layer in the resolved stack, so it was renamed \"{BottomName}\". A set " +
            "that numbers its copper from the top carries no separate word for the outer layers, and on " +
            "a two-layer board this layer is usually the ground plane. The stack ORDER is unchanged — " +
            "only the name is.");
    }

    /// <summary>
    /// A drill file whose NAME states its layer pair (<c>board-1-2-laser.drl</c>, <c>board-3-8.drl</c>) lands on the
    /// destination technology's via entry spanning those same two conductors, rather than on whichever drawing layer
    /// its name resembles. Without this every drill file of a set drilled by layer pair named the technology's
    /// "Drill" layer: the first took it and the rest were minted layers of their own, which no via entry binds — so
    /// importing a board into the very technology made from its own stackup was refused (designer report, round 26).
    /// Only when the technology has exactly the set's conductor count, since a span counts conductors from the top;
    /// a via entry that states no span, or a non-plated one, is never matched.
    /// </summary>
    private static void BindDrillsBySpan(
        List<GerberLayerIdentity> drillIdentities, int copperCount, Technology? tech, List<string> messages)
    {
        if (tech is null || copperCount < 2) return;
        var conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Select(l => l.Name).ToList();
        if (conductors.Count != copperCount) return;

        var bySpan = new Dictionary<(int, int), StackupLayer>();
        foreach (var v in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Via && l.Plated != false && l.DrawingLayers.Count > 0))
        {
            int a = v.SpanFromLayer is { } f ? conductors.IndexOf(f) : -1;
            int b = v.SpanToLayer is { } t ? conductors.IndexOf(t) : -1;
            if (a < 0 || b < 0) continue;
            bySpan.TryAdd((Math.Min(a, b) + 1, Math.Max(a, b) + 1), v);
        }

        for (int i = 0; i < drillIdentities.Count; i++)
        {
            var d = drillIdentities[i];
            if (GerberLayerCascade.DrillSpanFromName(d.FilePath) is not { } span || !bySpan.TryGetValue(span, out var entry))
                continue;
            var key = entry.DrawingLayers[0];
            if (d.DestLayer == key) continue;
            string name = tech.Layers.FirstOrDefault(l => l.Key == key)?.Name ?? entry.Name;
            drillIdentities[i] = d with { DestLayer = key, LayerName = name };
            messages.Add($"{d.FileName}: its name gives the layer pair {span.From}-{span.To}, so it was mapped to " +
                         $"'{name}', the via layer of '{entry.Name}' ({entry.SpanFromLayer} to {entry.SpanToLayer}).");
        }
    }

    /// <summary>
    /// Designer round 35 — into a technology an import USES, a plated drill file no name or span has placed lands on that
    /// technology's through-hole via layer. A board commonly splits its holes across several files that state no span; the
    /// first took the "Drill" layer by name and each of the rest got a minted layer no via entry binds, so the default
    /// mapping of an ordinary four-layer set into a four-layer technology was refused. A file with no stated span is
    /// read as through-hole everywhere else in this import. A routed or non-plated file is not interconnect and stays put.
    /// </summary>
    private static void BindRemainingDrillsToThrough(
        List<GerberLayerIdentity> drillIdentities,
        IReadOnlyList<(GerberFileClass File, ExcellonReadResult Read, string LayerName)> drillReads,
        int copperCount, Technology? tech, List<string> messages)
    {
        if (tech is null || copperCount < 2) return;
        var conductors = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Select(l => l.Name).ToList();
        if (conductors.Count != copperCount) return;
        var vias = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Via && l.DrawingLayers.Count > 0).ToList();
        var through = vias.FirstOrDefault(v => v.Plated != false && v.SpanFromLayer == conductors[0] && v.SpanToLayer == conductors[^1]);
        if (through is null) return;
        var bound = vias.SelectMany(v => v.DrawingLayers).ToHashSet();
        var key = through.DrawingLayers[0];
        string name = tech.Layers.FirstOrDefault(l => l.Key == key)?.Name ?? through.Name;

        for (int i = 0; i < drillIdentities.Count; i++)
        {
            var d = drillIdentities[i];
            var read = drillReads[i].Read;
            bool? plated = read.Plated ?? ExcellonReader.PlatingFromFileName(d.FilePath);
            bool routedOnly = read.Hits.Count == 0 && read.Slots.Count > 0;
            if (plated == false || routedOnly || (d.DestLayer is { } dest && dest != key && bound.Contains(dest))) continue;
            drillIdentities[i] = d with { DestLayer = key, LayerName = name, SharesDrillLayer = true };
            if (d.DestLayer != key)
                messages.Add($"{d.FileName}: states no layer pair, so it was mapped to '{name}', the through-hole via layer of '{through.Name}'.");
        }
    }

    /// <summary>The extensions that identify exactly ONE file in this set — the only ones that can
    /// serve as a per-layer <c>GerberSuffix</c> alias. See <see cref="BuildSourceLayers"/>'s own note
    /// on the amendment to R-L4g-7 for why a shared extension is worse than no alias at all.</summary>
    private static HashSet<string> AliasableExtensions(IReadOnlyList<GerberLayerIdentity> identities)
        => identities
            .Where(i => i.Extension is { Length: > 0 })
            .GroupBy(i => i.Extension!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The synthetic "source layers" <see cref="LayoutLayerMapping.Propose"/> expects — one per FILE,
    /// which is the unit of layer identity in this format.
    ///
    /// <para>A destination layer the cascade matched donates its own key and name, so <c>Propose</c>
    /// sees a high-confidence match rather than a fresh unknown; everything else gets a minted key that
    /// collides with nothing in the destination technology.</para>
    ///
    /// <para><b>R-L4g-7: the source extension is recorded as the minted layer's
    /// <c>GerberSuffix</c></b> — including on a donated layer that already carried a different one.
    /// This is not decoration. Without it a re-export names its files from a synthetic fallback suffix
    /// instead of the names the import read, and L4h's byte-identity gate cannot pass; L4d measured the
    /// equivalent omission on a real board and every layer landed on a general drawing layer, turning
    /// tracks into graphics.</para>
    ///
    /// <para><b>…but only when the extension identifies ONE file in the set</b> — the one amendment to
    /// R-L4g-7's "unconditionally", and it is a correctness fix rather than a tidying. A
    /// <c>GerberSuffix</c> is a layer ALIAS: <c>GerberLayerIdentity.SuffixOwner</c> (rung 2 of the
    /// identification cascade) resolves an extension to the FIRST layer claiming it, and
    /// <c>GerberExport</c> writes <c>&lt;cell&gt;.&lt;suffix&gt;</c>. A board written as twenty
    /// <c>.art</c> files — an ordinary convention, where the layer is named by the file's STEM and the
    /// extension says only "artwork" — therefore minted twenty layers all claiming "art": the export
    /// had to disambiguate every one of them anyway, a re-import would have collapsed all twenty onto
    /// the first, and <c>TechValidation</c> reported the collision. Leaving it unset costs nothing the
    /// extension was ever able to buy, and the export's own <c>G{layer}_{datatype}</c> fallback is at
    /// least unique. A set of distinct extensions (<c>.gtl</c>/<c>.gbl</c>/…) is untouched, which is
    /// what L4h's round trip runs on.</para>
    /// </summary>
    private static (List<LayerDef> SourceLayers, Dictionary<string, LayerKey> KeyByFile) BuildSourceLayers(
        IReadOnlyList<GerberLayerIdentity> identities,
        IReadOnlyList<GerberLayerIdentity> copperTopToBottom,
        Technology? destTech,
        List<string> messages)
    {
        var uniqueExtensions = AliasableExtensions(identities);

        var sourceLayers = new List<LayerDef>(identities.Count);
        var keyByFile = new Dictionary<string, LayerKey>(StringComparer.Ordinal);
        var used = new HashSet<LayerKey>(destTech?.Layers.Select(l => l.Key) ?? []);
        var taken = new HashSet<LayerKey>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int next = 1;

        foreach (var identity in identities)
        {
            LayerKey key;
            // Holes on one via layer do not merge into anything, unlike artwork: the files just add their holes.
            if (identity is { SharesDrillLayer: true, DestLayer: { } shared } && taken.Contains(shared))
            {
                keyByFile[identity.FilePath] = shared;
                continue;
            }
            if (identity.DestLayer is { } donated && taken.Add(donated))
            {
                key = donated;
            }
            else
            {
                if (identity.DestLayer is not null)
                    messages.Add(
                        $"{identity.FileName} resolved to the same technology layer as an earlier file; it was " +
                        "given a layer of its own so the two files' artwork does not merge.");
                while (used.Contains(new LayerKey(next, 0)) || taken.Contains(new LayerKey(next, 0))) next++;
                key = new LayerKey(next, 0);
                taken.Add(key);
                next++;
            }

            string name = identity.LayerName;
            if (!names.Add(name))
            {
                // Disambiguated by the file's EXTENSION, not by its stem. A set's files share the
                // board's stem by construction, so the stem separates nothing: two unidentified files
                // both named after it produced the IDENTICAL name "<stem> (<stem>)", and a third
                // produced it again. The extension is what the author used to tell the layers apart,
                // and the counter is only there so the name is unique even when that is shared too.
                string tag = identity.Extension is { Length: > 0 } suffix ? suffix : identity.FileName;
                name = $"{identity.LayerName} ({tag})";
                for (int n = 2; !names.Add(name); n++) name = $"{identity.LayerName} ({tag} {n})";
            }

            var donor = destTech?.Layers.FirstOrDefault(l => l.Key == key);
            int rank = IndexOfFile(copperTopToBottom, identity.FilePath);
            int zOrder = rank >= 0 ? CopperZOrder(rank, copperTopToBottom.Count) : 1000 + sourceLayers.Count;

            sourceLayers.Add(new LayerDef
            {
                Key = key,
                Name = name,
                // R-L4g-11: FallbackPalette, the same deterministic gap-fill the renderer, DXF import
                // and board import already use — NEVER a `G04 Layer_Color=` comment. Those are one
                // tool's private annotation, they are not portable, and honouring them would make two
                // imports of the same board look different depending on who generated the files.
                // Deterministic in the key, so two imports of one set produce the same colours.
                Color = donor?.Color ?? FallbackPalette.For(key).Color,
                FillOpacity = donor?.FillOpacity ?? 0.35,
                ZOrder = zOrder,
                Purpose = identity.Purpose,
                Interchange = new InterchangeMapping(
                    donor?.Interchange?.GdsiiLayer,
                    donor?.Interchange?.GdsiiDatatype,
                    donor?.Interchange?.DxfLayerName,
                    identity.Extension is { Length: > 0 } ext && uniqueExtensions.Contains(ext)
                        ? ext
                        : donor?.Interchange?.GerberSuffix,
                    identity.FileFunction ?? donor?.Interchange?.GerberFileFunction,
                    donor?.Interchange?.PcbLayerName),
            });
            keyByFile[identity.FilePath] = key;
        }

        return (sourceLayers, keyByFile);
    }

    /// <summary>
    /// R-rail27-1b — applies the layer-mapping table's <i>"in the stackup as"</i> answers.
    /// </summary>
    /// <remarks>
    /// <b>What a promotion changes, and why each one is needed.</b> A file answered "copper, after
    /// <c>&lt;conductor&gt;</c>" joins <paramref name="copperTopToBottom"/> at the stated position,
    /// which is what <c>copperKeys</c> is read off and therefore what decides how many conductor
    /// entries the stackup gets and in what order. Its identity's <c>Purpose</c> becomes
    /// <c>conductor</c>, which is what <see cref="BuildTechnology"/> writes onto the drawing layer
    /// and what everything downstream asks. And the source layer's z-order is re-stamped, because
    /// <see cref="BuildSourceLayers"/> ranked it as artwork (1000 + n) before the question was asked
    /// and a plane that sorts below the silkscreen is a layer table nobody can read.
    ///
    /// <para><b>The POSITION is inserted rather than appended.</b> Answers are applied against the
    /// ORDER AS OFFERED — the combo listed the conductors the cascade resolved, and two files
    /// promoted in one dialog must land where the user put them relative to that list, not relative
    /// to each other's insertions.</para>
    ///
    /// <para><b>Nothing happens on the path that asks nothing.</b> Every row defaults to artwork, so
    /// a headless import, an import with no dialog, and an import nobody read behave exactly as they
    /// did before this existed.</para>
    /// </remarks>
    private static void PromoteAnsweredCopper(
        IReadOnlyList<LayerMappingRow> rows,
        IReadOnlyDictionary<string, LayerKey> keyByFile,
        List<GerberLayerIdentity> identities,
        List<GerberLayerIdentity> allIdentities,
        List<GerberLayerIdentity> copperTopToBottom,
        List<LayerDef> sourceLayers,
        IReadOnlyList<string> offeredOrder,
        List<string> messages)
    {
        var promoted = new List<(int After, GerberLayerIdentity Identity)>();

        foreach (var row in rows)
        {
            if (row.Stackup is not { AsCopper: true } answer) continue;

            foreach (var identity in identities)
            {
                if (identity.Rung != GerberLayerRung.Unidentified) continue;
                if (keyByFile[identity.FilePath] != row.Source) continue;
                promoted.Add((Math.Clamp(answer.AfterIndex, -1, offeredOrder.Count - 1), identity));
            }
        }

        if (promoted.Count == 0) return;

        // Several files answered at ONE position — a set none of whose copper the cascade could name, all
        // answered "above the top" — are ordered by the number in their names, then by name: the table
        // lists rows by shape count, and that is no order for a stack.
        promoted = [.. promoted
            .OrderBy(p => p.After)
            .ThenBy(p => FirstDigitRun(Path.GetFileNameWithoutExtension(p.Identity.FileName))?.Value ?? int.MaxValue)
            .ThenBy(p => p.Identity.FileName, StringComparer.OrdinalIgnoreCase)];

        foreach (var (_, identity) in promoted)
        {
            var conductor = identity with { Purpose = GerberLayerCascade.ConductorPurpose };
            int at = identities.IndexOf(identity);
            if (at >= 0) identities[at] = conductor;
            int all = allIdentities.IndexOf(identity);
            if (all >= 0) allIdentities[all] = conductor;
        }

        // Rebuilt against the offered order, so "after Top Copper" means the same thing whether one
        // file was promoted or three.
        var original = new List<GerberLayerIdentity>(copperTopToBottom);
        var rebuilt = new List<GerberLayerIdentity>(original.Count + promoted.Count);

        void EmitPromotedAfter(int index)
        {
            foreach (var (after, identity) in promoted)
                if (after == index)
                    rebuilt.Add(identities.First(i =>
                        string.Equals(i.FilePath, identity.FilePath, StringComparison.Ordinal)));
        }

        EmitPromotedAfter(LayerStackupChoice.AboveTheTop);
        for (int i = 0; i < original.Count; i++)
        {
            rebuilt.Add(original[i]);
            EmitPromotedAfter(i);
        }

        copperTopToBottom.Clear();
        copperTopToBottom.AddRange(rebuilt);

        // The z-order every copper layer sorts by, re-stamped from the NEW rank — see this method's
        // own note. Purpose too: the source layer is what carries it into the shape reconciliation.
        for (int i = 0; i < copperTopToBottom.Count; i++)
        {
            var key = keyByFile[copperTopToBottom[i].FilePath];
            foreach (var layer in sourceLayers)
            {
                if (layer.Key != key) continue;
                layer.ZOrder = CopperZOrder(i, copperTopToBottom.Count);
                layer.Purpose = GerberLayerCascade.ConductorPurpose;
            }
        }

        messages.Add(
            $"{promoted.Count} unclassified file(s) were answered as COPPER in the layer-mapping " +
            "table and are conductors in this stackup: " +
            string.Join(", ", promoted.Select(p => p.Identity.FileName)) +
            $". The copper order, top to bottom, is now: " +
            string.Join(", ", copperTopToBottom.Select(c => c.LayerName)) + ".");
    }

    /// <summary>
    /// A file the cascade could not name, mapped in the table onto a layer that a CONDUCTOR of the
    /// technology binds, is copper at that conductor's rank.
    /// </summary>
    /// <remarks>
    /// Mapping a file onto "Top Copper" is the ordinary way to say it is the top copper, and before
    /// this it moved the file's shapes onto that layer while the stackup went on believing the set had
    /// no copper at all: into a chosen technology the import was refused for "0 copper files", and into
    /// a minted one the stackup came out EMPTY with every layer correctly mapped (designer report,
    /// round 18 — a two-layer set named <c>TOP-COP</c>/<c>BTM-COP</c>). The rank is the conductor's
    /// own, read off the technology the row was mapped against, so two files mapped onto two
    /// conductors stack in the technology's order and not in the table's (which lists by shape count)
    /// or the alphabet's (which puts <c>BTM</c> above <c>TOP</c>).
    /// </remarks>
    private static void PromoteMappedCopper(
        IReadOnlyList<LayerMappingRow> rows,
        Technology? mappingTech,
        IReadOnlyDictionary<string, LayerKey> keyByFile,
        List<GerberLayerIdentity> identities,
        List<GerberLayerIdentity> allIdentities,
        List<GerberLayerIdentity> copperTopToBottom,
        List<LayerDef> sourceLayers,
        List<string> messages)
    {
        if (mappingTech is null) return;
        var conductors = mappingTech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();
        int RankOf(LayerKey key) => conductors.FindIndex(c => c.DrawingLayers.Contains(key));

        var promoted = new List<(int Rank, GerberLayerIdentity Identity)>();
        foreach (var row in rows)
        {
            if (row.Stackup is { AsCopper: true }) continue;   // answered explicitly — PromoteAnsweredCopper's
            if (row.Choice.Action != LayoutFragment.LayerReconciliationAction.MapToExisting ||
                row.Choice.MapTarget is not { } target) continue;
            int rank = RankOf(target);
            if (rank < 0) continue;

            foreach (var identity in identities)
                if (identity.Rung == GerberLayerRung.Unidentified && !identity.IsConductor &&
                    keyByFile[identity.FilePath] == row.Source)
                    promoted.Add((rank, identity));
        }
        if (promoted.Count == 0) return;

        foreach (var (rank, identity) in promoted.OrderBy(p => p.Rank))
        {
            var conductor = identity with { Purpose = GerberLayerCascade.ConductorPurpose };
            int at = identities.IndexOf(identity);
            if (at >= 0) identities[at] = conductor;
            int all = allIdentities.IndexOf(identity);
            if (all >= 0) allIdentities[all] = conductor;

            // Before the first copper already in the order that the technology ranks BELOW this one;
            // copper the technology does not rank stays where the cascade put it.
            int insertAt = copperTopToBottom.FindIndex(c =>
                RankOf(MappedKeyOf(rows, keyByFile[c.FilePath])) is var r && r > rank);
            copperTopToBottom.Insert(insertAt < 0 ? copperTopToBottom.Count : insertAt, conductor);
        }

        for (int i = 0; i < copperTopToBottom.Count; i++)
        {
            var key = keyByFile[copperTopToBottom[i].FilePath];
            foreach (var layer in sourceLayers)
            {
                if (layer.Key != key) continue;
                layer.ZOrder = CopperZOrder(i, copperTopToBottom.Count);
                layer.Purpose = GerberLayerCascade.ConductorPurpose;
            }
        }

        messages.Add(
            $"{promoted.Count} unclassified file(s) were mapped onto copper layers of '{mappingTech.Name}' and are " +
            "conductors in this stackup: " +
            string.Join(", ", promoted.OrderBy(p => p.Rank).Select(p => p.Identity.FileName)) +
            ". The copper order, top to bottom, is now: " +
            string.Join(", ", copperTopToBottom.Select(c => c.FileName)) + ".");
    }

    /// <summary>
    /// A file the cascade could not name, answered "vias" in the layer-mapping table, is a drill layer: the
    /// drill-as-Gerber step then gives it a plated via entry in the stackup, spanning what its name states or
    /// the whole board, exactly as a file the cascade names "Via…" or "HOLE" gets one. Without the answer the
    /// entry had to be added by hand on the Stackup tab (designer report, round 20).
    /// </summary>
    private static void PromoteAnsweredVias(
        IReadOnlyList<LayerMappingRow> rows,
        IReadOnlyDictionary<string, LayerKey> keyByFile,
        List<GerberLayerIdentity> identities,
        List<GerberLayerIdentity> allIdentities,
        List<LayerDef> sourceLayers,
        List<string> messages)
    {
        var promoted = new List<GerberLayerIdentity>();
        foreach (var row in rows)
        {
            if (row.Stackup is not { AsVias: true }) continue;
            foreach (var identity in identities)
                if (identity.Rung == GerberLayerRung.Unidentified && keyByFile[identity.FilePath] == row.Source)
                    promoted.Add(identity);
        }
        if (promoted.Count == 0) return;

        foreach (var identity in promoted)
        {
            var drill = identity with { Purpose = GerberLayerCascade.DrillPurpose };
            int at = identities.IndexOf(identity);
            if (at >= 0) identities[at] = drill;
            int all = allIdentities.IndexOf(identity);
            if (all >= 0) allIdentities[all] = drill;
            foreach (var layer in sourceLayers)
                if (layer.Key == keyByFile[identity.FilePath]) layer.Purpose = GerberLayerCascade.DrillPurpose;
        }

        // Said before the answer was applied, and no longer true.
        messages.RemoveAll(m => m.StartsWith("No drill data was read", StringComparison.Ordinal));
        messages.Add(
            $"{promoted.Count} unclassified file(s) were answered as VIAS in the layer-mapping table and are " +
            "drill layers: " + string.Join(", ", promoted.Select(p => p.FileName)) + ".");
    }

    private static LayerKey MappedKeyOf(IReadOnlyList<LayerMappingRow> rows, LayerKey source) =>
        rows.FirstOrDefault(r => r.Source == source) is { Choice: { Action: LayoutFragment.LayerReconciliationAction.MapToExisting, MapTarget: { } t } }
            ? t
            : source;

    private static int IndexOfFile(IReadOnlyList<GerberLayerIdentity> list, string filePath)
    {
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].FilePath, filePath, StringComparison.Ordinal)) return i;
        return -1;
    }

    /// <summary>
    /// R-rail27-1a — <b>every imported drawing layer that is NOT in the stackup, named, with the
    /// count of shapes on it.</b>
    /// </summary>
    /// <remarks>
    /// <b>The defect this closes was a silence, not a wrong answer.</b> Only conductors enter the
    /// stackup and the copper order — that is <see cref="GerberLayerCascade"/>'s own rule and it is
    /// right, because guessing a conductor from a name is the costly wrong guess. What was wrong is
    /// that a file which was neither copper, nor mask, paste or legend, nor drill was reported by
    /// NEITHER branch: a reported board's inner plane, named for the net it carries, became a
    /// drawing layer with 328 shapes on it and no sentence anywhere said so. Every consequence then
    /// appeared somewhere else — no reference to confirm in railRF, an EM run with a plane missing,
    /// a DRC that priced nothing on it.
    ///
    /// <para><b>The two halves mean different things and are kept apart.</b> Mask, paste and legend
    /// are a stated decision with its own paragraph above; anything else is a file nothing
    /// identified, and that is the half worth reading. <b>The shape count is the actionable part</b>
    /// — "unclassified" says nothing, <i>328 shapes</i> is what distinguishes a plane from a stray
    /// drawing, and it is free because the import already holds the artwork.</para>
    ///
    /// <para><b>Said only when there is something to say</b>: a set in which every file classified
    /// and nothing was left out raises no line at all, because a message that is always there is one
    /// nobody reads.</para>
    /// </remarks>
    private static void ReportLayersLeftOutOfTheStackup(
        IReadOnlyList<GerberLayerIdentity> allIdentities,
        IReadOnlyList<GerberImportedShape> artwork,
        IReadOnlyDictionary<string, LayerKey> finalKeyByFile,
        IReadOnlyDictionary<LayerKey, string> nameByKey,
        IReadOnlyList<LayerKey> copperKeys,
        IReadOnlyList<string> maskNames,
        List<string> messages)
    {
        var shapesOn = new Dictionary<LayerKey, int>();
        foreach (var imported in artwork)
            shapesOn[imported.Shape.Layer] = shapesOn.GetValueOrDefault(imported.Shape.Layer) + 1;

        var inStackup = new HashSet<LayerKey>(copperKeys);

        // A drill file's layer IS in the stackup — as a Via entry, which step 9 mints for every one
        // of them. Leaving it out of this set would report every drill layer as unclassified.
        foreach (var identity in allIdentities)
            if (string.Equals(identity.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal))
                inStackup.Add(finalKeyByFile[identity.FilePath]);

        var unclassified = new List<string>();
        var seen = new HashSet<LayerKey>();

        foreach (var identity in allIdentities)
        {
            var key = finalKeyByFile[identity.FilePath];
            if (inStackup.Contains(key) || IsMaskPasteOrLegend(identity) || !seen.Add(key)) continue;

            string name = nameByKey.TryGetValue(key, out string? n) ? n : identity.LayerName;
            int count = shapesOn.GetValueOrDefault(key);
            unclassified.Add($"'{name}' ({count:N0} shape(s))");
        }

        if (maskNames.Count == 0 && unclassified.Count == 0) return;

        var parts = new List<string>();
        if (maskNames.Count > 0)
            parts.Add(
                $"Imported as artwork and not in the stackup: {string.Join(", ", maskNames)} " +
                "(mask, paste and legend — see above).");
        if (unclassified.Count > 0)
            parts.Add(
                $"NOT CLASSIFIED AT ALL: {string.Join(", ", unclassified)}. If any of these is " +
                "copper it must be a conductor in the stackup, or nothing on it is priced, " +
                "extracted or usable as a reference — say so in the layer-mapping table on the " +
                "next import, or add it on the Technology editor's Stackup tab.");

        messages.Add(string.Join(" ", parts));
    }

    /// <summary>
    /// GI2 R-gi2-6 — a drawing layer that is soldermask, solder paste or legend/silkscreen.
    ///
    /// <para>Recognised from the file's own <c>FileFunction</c> when it declared one, and from the
    /// name the cascade's heuristic rung settled on otherwise — the two are the only places this fact
    /// exists, and the heuristic's names for these are a closed set it owns
    /// (<c>GerberLayerIdentity.Patterns</c>). Never from the file's extension: the point of the
    /// classifier's own doctrine is that an extension is the LAST evidence, not the first.</para>
    ///
    /// <para>Nothing branches on this except the sentence that says these layers were left out of the
    /// stackup, so a miss costs a line of text, not a wrong stackup.</para>
    /// </summary>
    private static bool IsMaskPasteOrLegend(GerberLayerIdentity identity)
    {
        if (identity.IsConductor) return false;
        if (string.Equals(identity.Purpose, GerberLayerCascade.DrillPurpose, StringComparison.Ordinal)) return false;

        if (identity.FileFunction is { Length: > 0 } fn)
        {
            string kind = fn.Split(',')[0].Trim();
            if (kind.Equals("Soldermask", StringComparison.OrdinalIgnoreCase) ||
                kind.Equals("Paste", StringComparison.OrdinalIgnoreCase) ||
                kind.Equals("SolderPaste", StringComparison.OrdinalIgnoreCase) ||
                kind.Equals("Legend", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return identity.LayerName.StartsWith("Soldermask", StringComparison.Ordinal)
            || identity.LayerName.StartsWith("Paste", StringComparison.Ordinal)
            || identity.LayerName.StartsWith("Silk", StringComparison.Ordinal);
    }

    /// <summary>R-L4g-8: a NEW technology, written into the import folder, pointed at by the new
    /// <c>.clay</c> — never a graft onto the workspace's own. The divergence from board import is about
    /// WHAT IS BEING GRAFTED ONTO WHAT: a board file's per-layer permittivity and loss tangent make a
    /// live override worth having, whereas a Gerber set brings a whole board's worth of drawing layers
    /// into a file possibly shared by every cell in the workspace and quite possibly describing an
    /// entirely different process. A file rather than a live override for the same reason in reverse:
    /// this technology has no prior state to preserve and nothing in it is a pending edit to something
    /// the user already had.</summary>
    private static Technology BuildTechnology(
        string name,
        IReadOnlyList<GerberLayerIdentity> identities,
        IReadOnlyList<GerberLayerIdentity> copperTopToBottom,
        IReadOnlyDictionary<string, LayerKey> finalKeyByFile,
        Technology? destTech,
        IReadOnlyList<LayerDef> sourceLayers)
    {
        var tech = new Technology { Name = name };
        var seen = new HashSet<LayerKey>();
        var aliasable = AliasableExtensions(identities);

        foreach (var identity in identities)
        {
            var key = finalKeyByFile[identity.FilePath];
            if (!seen.Add(key)) continue;

            // Where a shape landed on a DESTINATION layer (the cascade matched one, or the dialog
            // mapped one), that layer's own definition is COPIED — never referenced and never mutated,
            // because the workspace technology must come out of this untouched (gate 10).
            var donor = destTech?.Layers.FirstOrDefault(l => l.Key == key);
            var source = sourceLayers.FirstOrDefault(l => l.Key == key);

            tech.Layers.Add(new LayerDef
            {
                Key = key,
                Name = donor?.Name ?? source?.Name ?? identity.LayerName,
                Color = donor?.Color ?? source?.Color ?? FallbackPalette.For(key).Color,
                FillOpacity = donor?.FillOpacity ?? 0.35,
                ZOrder = source?.ZOrder ?? 0,
                Visible = true,
                Selectable = true,
                Purpose = identity.Purpose,
                FillPattern = donor?.FillPattern,
                // The source extension — see BuildSourceLayers' own note on R-L4g-7, including why an
                // extension shared by several files in the set is NOT recorded as an alias. Reached
                // only when reconciliation remapped this file onto a key no source layer carries.
                Interchange = source?.Interchange ?? new InterchangeMapping(
                    null, null, null,
                    identity.Extension is { Length: > 0 } ext && aliasable.Contains(ext) ? ext : null,
                    identity.FileFunction),
            });
        }

        // The layer TABLE reads copper top to bottom, then the artwork — which is no longer the
        // z-order itself, since the top of the stack now paints last (CopperZOrder's note).
        static bool IsCopper(LayerDef l) =>
            string.Equals(l.Purpose, GerberLayerCascade.ConductorPurpose, StringComparison.Ordinal);
        tech.Layers.Sort((a, b) =>
        {
            int c = IsCopper(b).CompareTo(IsCopper(a));
            if (c != 0) return c;
            return IsCopper(a) ? b.ZOrder.CompareTo(a.ZOrder) : a.ZOrder.CompareTo(b.ZOrder);
        });
        _ = copperTopToBottom;
        return tech;
    }

    /// <summary>
    /// The z-order of the copper at stackup <paramref name="rank"/> (0 = top) of
    /// <paramref name="count"/>: the TOP of the stack paints LAST, so it is the highest.
    /// </summary>
    /// <remarks>
    /// The renderer paints ascending z-order and the last layer painted is the topmost
    /// (docs/design/layout-view.md §2.1) — every shipped technology gives Top Copper the highest.
    /// Minting <c>rank * 10</c> inverted that: Bottom Copper painted over Top Copper, and every
    /// "the copper the user sees at this point" question (railRF's anchor pick, a click's hit test)
    /// answered with the BOTTOM layer — a source dropped on a top-side trace landed on the ground pour
    /// on the far side of the board. All copper stays below the artwork's 1000 + n, so silk and mask
    /// still draw over it.
    /// </remarks>
    internal static int CopperZOrder(int rank, int count) => (count - 1 - rank) * 10;

    /// <summary>
    /// The minted technology's display unit — the unit the file set was WRITTEN in, not the DBU.
    /// Left unset it was <see cref="LayoutUnit.Nm"/> (the enum's first member), so every imported
    /// board opened reading its traces in nanometres.
    ///
    /// <para>The artwork's own declarations (<c>%MO</c>/G70/G71) decide, by majority; a drill file
    /// counts only when no artwork declared anything, and only when its unit was STATED (by the
    /// file, its parameter file or the caller) — a unit inferred from a tool table or defaulted is
    /// not evidence of what the board was designed in. Inch maps to <see cref="LayoutUnit.Mil"/>,
    /// the unit an inch-based board is drawn in. Nothing stated at all is <see cref="LayoutUnit.Um"/>.</para>
    /// </summary>
    internal static LayoutUnit DisplayUnitFor(
        IReadOnlyList<(GerberFileClass File, GerberReadResult Read)> reads,
        IReadOnlyList<(GerberFileClass File, ExcellonReadResult Read, GerberLayerIdentity Identity)> drills)
    {
        var stated = reads.Where(r => r.Read.UnitDeclared).Select(r => r.Read.Unit).ToList();
        if (stated.Count == 0)
            stated = drills
                .Where(d => d.Read.Format.UnitEvidence is not (DrillFormatEvidence.ToolDiameters
                                                               or DrillFormatEvidence.Defaulted))
                .Select(d => d.Read.Format.Unit)
                .ToList();
        if (stated.Count == 0) return LayoutUnit.Um;

        int inches = stated.Count(u => u == GerberUnit.Inches);
        return inches > stated.Count - inches ? LayoutUnit.Mil : LayoutUnit.Mm;
    }

    /// <summary>The reconciled destination key for a source key — the same projection
    /// <see cref="LayoutFragment.ApplyReconciliation"/> applies to a shape's own layer, applied here to
    /// the things that are not shape layers (a via's barrel and landing, and the technology's own layer
    /// table). Mirrors <c>PcbImport.ResolveKey</c> exactly.</summary>
    private static LayerKey ResolveKey(
        LayerKey source, IReadOnlyDictionary<LayerKey, LayoutFragment.LayerReconciliationChoice>? choices)
    {
        if (choices is not null && choices.TryGetValue(source, out var choice)
            && choice.Action == LayoutFragment.LayerReconciliationAction.MapToExisting
            && choice.MapTarget is { } target)
            return target;
        return source;
    }
}
