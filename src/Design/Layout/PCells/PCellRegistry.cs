using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Design.Layout.PCells;

/// <summary>
/// Maps a generator id to its <see cref="PCellGenerator"/>. §0/guardrails of
/// brief-L5a-pcell-contract-and-microstrip.md: "no scripting host, no PDK loading, no third-party
/// PCell mechanism" — this is a small closed, built-in dispatcher (mirrors
/// <c>ComponentModelFactory</c>'s registry shape), not an extensibility point. The generator id is
/// the same string used as the microstrip <c>ComponentModel</c>'s type name in
/// <c>ComponentModelFactory</c> ("MLIN", "MBEND", "MTEE", "MCROSS"), so the artwork and electrical
/// sides of one component are keyed identically.
/// </summary>
public static class PCellRegistry
{
    private static readonly Dictionary<string, PCellGenerator> _generators =
        new(StringComparer.OrdinalIgnoreCase)
        {
            { "MLIN",   MlinPCell.Generate   },
            { CoupledLinePCells.McLinId,  CoupledLinePCells.GenerateMclin  },
            { CoupledLinePCells.BcLinId,  CoupledLinePCells.GenerateBclin  },
            { CoupledLinePCells.MbcLinId, CoupledLinePCells.GenerateMbclin },
            // N coupled strips (MCLINN): one N-line section, each strip MLIN's.
            { PassivePlanPCells.CoupledStripsId, PassivePlanPCells.GenerateCoupledStrips },
            { "MBEND",  MBendPCell.Generate  },
            { MCurvePCell.GeneratorId, MCurvePCell.Generate },
            { MMiterPCell.GeneratorId, MMiterPCell.Generate },
            // The end-to-end gap (brief-sdl-9): two pins and no copper.
            { MGapPCell.GeneratorId,   MGapPCell.Generate   },
            { "MTEE",   MTeePCell.Generate   },
            { "MCROSS", MCrossPCell.Generate },
            { "MTAPER", MTaperPCell.Generate },
            { "MKLOPF", MKlopfPCell.Generate },
            // The radial stub: one sector or a butterfly on its one pin.
            { MRadialPCell.GeneratorId, MRadialPCell.Generate },
            // Drawn metal (brief-pcd-0 §4.3): the outline and pins its own parameters state.
            { MShapePCell.GeneratorId, MShapePCell.Generate },
            // The planned passives (docs/design/rf-passives.md): the plan the model stamps, drawn by its parts' generators.
            { PassivePlanPCells.WilkinsonId, PassivePlanPCells.GenerateWilkinson },
            { PassivePlanPCells.BranchLineId, PassivePlanPCells.GenerateBranchLine },
            { PassivePlanPCells.RatRaceId, PassivePlanPCells.GenerateRatRace },
            { PassivePlanPCells.GyselId, PassivePlanPCells.GenerateGysel },
            { PassivePlanPCells.BagleyId, PassivePlanPCells.GenerateBagley },
            { PassivePlanPCells.TeeDividerId, PassivePlanPCells.GenerateTeeDivider },
            { PassivePlanPCells.CoupledLineCouplerId, PassivePlanPCells.GenerateCoupledLineCoupler },
            { PassivePlanPCells.LangeId, PassivePlanPCells.GenerateLange },
            { PassivePlanPCells.MarchandId, PassivePlanPCells.GenerateMarchand },
            { PassivePlanPCells.CoupledResonatorId, PassivePlanPCells.GenerateCoupledResonator },
            { PassivePlanPCells.LadderId, PassivePlanPCells.GenerateLadder },
            { PassivePlanPCells.SchiffmanId, PassivePlanPCells.GenerateSchiffman },
            { PassivePlanPCells.DelayLineId, PassivePlanPCells.GenerateDelayLine },
            { PassivePlanPCells.CoupledArrayId, PassivePlanPCells.GenerateCoupledArray },
            // The resistive attenuator and splitter: its sites' interconnect (LumpedPlan).
            { PassivePlanPCells.ResistivePadId, PassivePlanPCells.GenerateResistivePad },
            // The recognised board's other two lines (designer report, round 16): a stripline is MLIN's strip on its
            // own layer, and a grounded coplanar line adds its side grounds.
            { CpwgPCell.GeneratorId, CpwgPCell.Generate },
            // MLIN's strip, on the conductor the stripline model takes.
            { "SLIN",   (p, t, l) => MlinPCell.Generate(p, t, SubstrateResolver.OnStripline(t, l)) },
            // With no plane under it the line's own copper is the same.
            { "CPW",    CpwgPCell.Generate   },
            { "GSLIN",  (p, t, l) => CpwgPCell.Generate(p, t, SubstrateResolver.OnStripline(t, l)) },
            { CoupledLinePCells.ScLinId,   CoupledLinePCells.GenerateSclin },
            { CoupledLinePCells.CpwgcLinId, CoupledLinePCells.GenerateCpwgclin },
            // CPWCLIN's metal is CPWGCLIN's; what differs is under it
            { CoupledLinePCells.CpwcLinId, CoupledLinePCells.GenerateCpwgclin },
            { CoupledLinePCells.GscLinId,  CoupledLinePCells.GenerateGsclin },
            { ViaPCell.GeneratorId,       ViaPCell.Generate       },
            { ViaPCell.GroundGeneratorId, ViaPCell.GenerateGround },
            { BumpPCell.GeneratorId,      BumpPCell.Generate      },
            // A test-point pad, through a via or fed from a side (brief-dfr26-7).
            { TestPadPCell.GeneratorId,   TestPadPCell.Generate   },
            // A ground-signal-ground probe pad and its line (brief-review-6 follow-up).
            { GsgPadPCell.GeneratorId,    GsgPadPCell.Generate    },
            // A bond pad and the opening in the covers over it.
            { BondPadPCell.GeneratorId,   BondPadPCell.Generate   },
            // The MMIC passives (brief-agent-authoring-overview.md AA-1).
            { MimCapPCell.GeneratorId,    MimCapPCell.Generate    },
            { SpiralPCell.GeneratorId,    SpiralPCell.Generate    },
            { OctSpiralPCell.GeneratorId, OctSpiralPCell.Generate },
            { TfrPCell.GeneratorId,       TfrPCell.Generate       },
            { AirbridgePCell.GeneratorId, AirbridgePCell.Generate },
            // A process's multi-finger transistor (brief-pk-6 R-pk6-3), drawn from its technology's Devices artwork.
            { FetPCell.GeneratorId,       FetPCell.Generate       },
        };

    /// <summary>
    /// The built-in generators that declare their interface as a script-backed one does, so a library cell drawn by one
    /// hands over only the parameters it declares, words as words. A process device's published cell carries the
    /// model's own rows (<c>Temp</c>, <c>File</c>) beside the artwork's, and the generator must not be fed those.
    /// </summary>
    private static readonly Dictionary<string, IReadOnlyDictionary<string, PCellValue>> _builtInDeclared =
        new(StringComparer.OrdinalIgnoreCase)
        {
            { FetPCell.GeneratorId, FetPCell.Declared },
        };

    // ── Resolvers: generators that are not built in ────────────────────────────
    //
    // The built-in dictionary above is closed and stays closed. A generator supplied from outside —
    // a script beside a kit — arrives through a RESOLVER instead, asked only when the id is not a
    // built-in and cached under that id once it answers.
    //
    // **This one seam is what makes an out-of-process cell indistinguishable from a built-in
    // everywhere above it.** The geometry cache, the content-addressed cell store, copy-on-write
    // parameter editing, the regeneration snapshots and both schematic↔layout directions all reach a
    // generator through TryGet and none of them needed changing. It is the same arrangement
    // ExternalDeviceRegistry already has for devices, and for the same reason.

    /// <summary>
    /// R-fp1-6/6a: the built-in SMT land patterns, reached through the resolver seam rather than by
    /// adding 69 rows to the closed dictionary above — those rows would be a second copy of
    /// <c>ChipLandPatternGenerator.GeneratorIds</c> that could disagree with the first.
    ///
    /// <para><b>It is BUILT IN, and the rest of this file treats it that way.</b> The case table is
    /// a constant: it belongs to no workspace, nothing owns a process to dispose, and there is no
    /// event at which footprints should stop resolving. So it is registered once here and is
    /// exempted from <see cref="RemoveResolver"/> and <see cref="ClearResolvers"/> — unlike a kit's
    /// resolver, which IS workspace-scoped (MW1's R-mw1-4) precisely because a kit belongs to a
    /// workspace.</para>
    /// </summary>
    private static readonly FootprintGeneratorResolver _builtInFootprints = new();

    static PCellRegistry() => AddResolver(_builtInFootprints);

    private static readonly List<Wire.IPCellGeneratorResolver> _resolvers = [];
    private static readonly Dictionary<string, PCellGenerator> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock _resolverGate = new();

    /// <summary>
    /// Registers a resolver. Registration starts nothing: a resolver is asked the first time a
    /// design actually names a generator it might own.
    /// </summary>
    public static void AddResolver(Wire.IPCellGeneratorResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        lock (_resolverGate)
        {
            if (!_resolvers.Contains(resolver)) _resolvers.Add(resolver);
            _resolved.Clear(); // a new resolver may answer for an id that previously resolved to nothing
        }
    }

    /// <summary>
    /// Drops ONE resolver and everything it produced — called when the workspace that registered it
    /// is left.
    ///
    /// <para><b>One resolver, not all of them</b> (MW1 R-mw1-4). A workspace registers exactly one
    /// and holds the instance, so the instance IS the scope key and no workspace path has to be
    /// carried here. The process-wide <c>ClearResolvers</c> this replaces meant that opening a second
    /// workspace unregistered the first one's generators, and its kit cells silently stopped
    /// resolving — with nothing reported, in the window the user was not looking at.</para>
    ///
    /// <para><b>Nothing here disposes a resolver</b>: this registry did not create them and does not
    /// own their processes. The owner (a workspace) disposes its own, which is what actually ends
    /// the interpreters; forgetting that leaves a generator running with nothing to talk to.</para>
    ///
    /// <para>Everything already resolved is forgotten, not just this resolver's own answers: a cached
    /// delegate records no resolver, and re-asking is cheap next to answering with one that has been
    /// disposed.</para>
    /// </summary>
    public static void RemoveResolver(Wire.IPCellGeneratorResolver? resolver)
    {
        if (resolver is null || ReferenceEquals(resolver, _builtInFootprints)) return;
        lock (_resolverGate)
        {
            _resolvers.Remove(resolver);
            _resolved.Clear();
        }
    }

    /// <summary>
    /// Drops every REGISTERED resolver — the built-in land patterns stay, because nothing here owns
    /// them (see <c>_builtInFootprints</c>). Process exit only, and the standalone shells' own exit
    /// handlers, which have no workspace to scope it to.
    ///
    /// <para><b>Never on a workspace open or close</b> (MW1 R-mw1-4): with two windows that unmounts
    /// the other workspace's generators. Use <see cref="RemoveResolver"/>, which the workspace can
    /// scope by the instance it registered. A test asserts no workspace-lifetime path reaches this.</para>
    /// </summary>
    public static void ClearResolvers()
    {
        lock (_resolverGate)
        {
            _resolvers.Clear();
            _resolved.Clear();
            // The built-in land patterns are not something a workspace, a kit or an exit handler
            // owns — see _builtInFootprints. Dropping them here would make smt: ids stop resolving
            // for the rest of the process, silently.
            _resolvers.Add(_builtInFootprints);
        }
    }

    /// <summary>
    /// Forgets what the resolvers previously answered, without dropping the resolvers themselves.
    ///
    /// <para>Needed when a resolver's own answer legitimately changes mid-session — today, when a kit
    /// is granted permission to run and its generators become available where a moment ago they were
    /// not. The cached delegate would otherwise keep pointing at the pre-change answer (or at a
    /// provider that has since been disposed).</para>
    /// </summary>
    public static void InvalidateResolved()
    {
        lock (_resolverGate) _resolved.Clear();
    }

    /// <summary>Every id currently offered, built-in and resolved. May start a generator.</summary>
    public static IReadOnlyCollection<string> AllKnownGeneratorIds()
    {
        var ids = new HashSet<string>(_generators.Keys, StringComparer.OrdinalIgnoreCase);
        lock (_resolverGate)
            foreach (var resolver in _resolvers)
                try { foreach (string id in resolver.KnownGeneratorIds) ids.Add(id); }
                catch { /* a broken kit must not make the others unlistable */ }
        return ids;
    }

    /// <summary>
    /// A generator's own declared parameter defaults, or null when nothing declares any.
    ///
    /// <para><b>Only script-backed generators answer here.</b> A built-in's defaults live with the
    /// component that declares it (<c>ComponentTypeRegistry.DefaultParameters</c>, reached through
    /// <c>SchematicLayoutPlanner.ResolveDefaultParameters</c>) and are keyed by
    /// <c>SymbolKind</c>, not by generator id — asking for them here would mean a second, reverse
    /// mapping that could disagree with the forward one.</para>
    /// </summary>
    public static IReadOnlyDictionary<string, PCellValue>? DeclaredDefaults(string generatorId)
    {
        if (string.IsNullOrEmpty(generatorId)) return null;
        // A built-in wins outright, exactly as it does in TryGet — a kit that happens to name a cell
        // MLIN gets its cell listed under its own kit, never asked about a built-in id. Without this
        // the two disagree, and a caller reading the declaration to decide how to feed the generator
        // would describe one cell while generating another.
        if (_generators.ContainsKey(generatorId)) return _builtInDeclared.GetValueOrDefault(generatorId);
        lock (_resolverGate)
            foreach (var resolver in _resolvers)
                try { if (resolver.DeclaredDefaults(generatorId) is { } d) return d; }
                catch { /* a broken kit must not make the others unusable */ }
        return null;
    }

    /// <summary>
    /// Everything a script-backed generator declares about its parameters, or null when nothing
    /// declares any. Same ownership rule as <see cref="DeclaredDefaults"/>: a built-in wins outright
    /// and is never asked here, so the two can never describe one cell and generate another.
    /// </summary>
    public static IReadOnlyList<PCellParameterInfo>? DeclaredParameters(string generatorId)
    {
        if (string.IsNullOrEmpty(generatorId)) return null;
        if (_generators.ContainsKey(generatorId)) return null;
        lock (_resolverGate)
            foreach (var resolver in _resolvers)
                try { if (resolver.DeclaredParameters(generatorId) is { } d) return d; }
                catch { /* a broken kit must not make the others unusable */ }
        return null;
    }

    public static bool TryGet(string generatorId, out PCellGenerator generator)
    {
        if (_generators.TryGetValue(generatorId, out generator!)) return true;
        if (string.IsNullOrEmpty(generatorId)) return false;

        lock (_resolverGate)
        {
            if (_resolved.TryGetValue(generatorId, out generator!)) return true;

            foreach (var resolver in _resolvers)
            {
                PCellGenerator? found;
                // A resolver that throws is one broken kit; it must not make every OTHER kit's cells
                // unresolvable. Its own reporting has already said what went wrong.
                try { found = resolver.Resolve(generatorId); }
                catch (Wire.PCellWireException) { continue; }

                if (found is null) continue;
                _resolved[generatorId] = found;
                generator = found;
                return true;
            }
        }

        generator = null!;
        return false;
    }

    /// <summary>The BUILT-IN ids only. Kept as-is because the callers that use it are asking "is this
    /// one of ours" — see <see cref="AllKnownGeneratorIds"/> for the full list.</summary>
    public static IReadOnlyCollection<string> KnownGeneratorIds => _generators.Keys;

    /// <summary>True for a generator every installation has — the closed dictionary above and the
    /// built-in land patterns. False means a kit's script drew it, which a recipient without that kit
    /// cannot redraw.</summary>
    public static bool IsBuiltIn(string generatorId)
        => _generators.ContainsKey(generatorId) || FootprintRef.IsBuiltInReference(generatorId);

    /// <summary>
    /// Content-addressing version for a generator's OWN geometry algorithm (independent of the
    /// pcell-contract.md "PCellContractVersion" and of the parameters/technology already in the
    /// hash key) — see <see cref="GeneratedCellStore.GetOrCreate"/>'s doc comment for why this
    /// exists: without it, fixing a generator's algorithm (e.g. a coordinate-sign bug) never
    /// invalidates an already-written on-disk generated cell that was created with the OLD, buggy
    /// output, because <c>(GeneratorId, parameters, tech, layers)</c> alone is unchanged. Bump the
    /// entry for a generator whenever its geometry OUTPUT changes for some existing parameter set
    /// (not for a change that only affects NEW parameters/behavior). Defaults to 1 for any
    /// generator not listed here.
    /// </summary>
    private static readonly Dictionary<string, int> _generatorVersions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // R-L5f-5 (brief-L5-followups.md §2): branch direction flipped from +Y to -Y.
            { "MTEE", 2 },
            // v2 (GitHub #131): the pins are renumbered, 1 and 2 along -X and +X, 3 down and 4 up, so W1-W4 and L1-L4 name
            // other arms. The copper of a symmetric cross is unchanged; its pins and those of any other are not.
            { "MCROSS", 2 },
            // v2: with no SignalLayer it is drawn on the conductor between two planes, as its model is, not on the outer copper.
            { "SLIN", 2 },
            // The bend outline is now built as one hexagon (two end caps + the real outer and inner
            // corners) instead of a union of two overlapping arm rectangles, so an oblique bend stops
            // rendering as two merged stubs. The 90° shape is unchanged, but the oblique ones are not,
            // and a generated cell already on disk was written by the old algorithm.
            // v3: each arm ends at the model's reference plane, (W/2)·tan(θ/2) from the corner, instead of
            // 2.5·W out — the extra line was artwork the L-C-L model never simulated.
            // v4: pin 2's end cap is built round the rounded pin, so an oblique bend's pin is on its own copper.
            { "MBEND", 4 },
            // v2: the same for the miter's pin 2 (brief-sdl-1).
            { "MMITER", 2 },
            // SmoothSteps' end blend is CLAMPED to half the taper instead of being skipped outright
            // when 3x the end width exceeds the taper's own length. Every taper short relative to its
            // end widths — an ordinary impedance transformer on a low-permittivity board — was
            // therefore drawn with the full end step, and a generated cell already on disk carries it.
            // v3: see MDLY's v3 below.
            { "MKLOPF", 3 },
            // A four-port now: the crossed line's segment is two bridge widths long and carries pin 4 on
            // its upper end. A cell on disk from the three-port was drawn without it.
            { "AIRBRIDGE", 2 },
            // A turn past 180 deg is two arcs meeting at mid-turn instead of one, so a full 360 deg
            // turn draws (one arc between coincident ends has no circle). Same copper below 360 deg,
            // but a different outline, and a cell on disk carries the single arc.
            // v3: pin 2's end cap is built round the rounded pin, so an oblique curve's pin is on its own copper.
            { "MCURVE", 3 },
            // v2: N and Lc added, and a placed part opens as a three-segment serpentine. A cell drawn before
            // them states neither and reads as N = 1, the same straight film.
            { "TFR", 2 },
            // v2: a planned passive's line sized to a phase at F follows MLIN's causal phase constant there
            // (PlanarLineAngle.LengthMeters over MicrostripLineParameters), not its εeff alone: MDLY's run, MSPS's
            // reference line, the ring dividers' quarter waves (MGPD, MBPD, MTPD), MRRC's meander and MCLC's tandem leads
            // and inductive sections are resized (shorter where the conductor loss dominates), and a cell on disk carries
            // the old lengths.
            // v3 (1.11.2): the microstrip model they are sized by reads thick, narrow metal differently (HammerstadJensen), so the
            // planned lines' widths and lengths moved for MDLY, MSPS, the ring dividers, MRRC, MBLC, MRPAD, MWPD and MKLOPF.
            { "MDLY", 3 }, { "MSPS", 3 }, { "MGPD", 3 }, { "MBPD", 3 }, { "MTPD", 3 }, { "MRRC", 3 }, { "MCLC", 2 },
            { "MBLC", 2 }, { "MRPAD", 2 }, { "MWPD", 2 },
            // v2 (brief-pk-7): on a technology with enclosure rules the capacitor's posts and MIM via sit inside their metals
            // by those rules, the strap is at least the bridge metal's width, and a top plate that is the capacitor mask is
            // not drawn again over the bottom plate. Unchanged with no technology.
            { "MIMCAP", 2 },
            // v2 (brief-pk-7): the source strap is at least the bridge metal's width.
            { "FET", 2 },
        };

    public static int GeneratorVersion(string generatorId)
        => _generatorVersions.TryGetValue(generatorId, out var v) ? v : 1;

    /// <summary>
    /// What goes into a generated cell's content hash to represent the GENERATOR itself.
    ///
    /// <para>For a built-in that is <see cref="GeneratorVersion"/> as text, and the text is
    /// deliberately identical to what the hash carried before this existed — so every generated cell
    /// in every existing workspace keeps its name, and every already-placed instance keeps
    /// resolving. For a resolved generator it is a hash of the script's own content, because a
    /// generator that is a FILE THE USER EDITS cannot have a hand-maintained version number: the
    /// number has to be the thing itself.</para>
    ///
    /// <para>A resolver with no answer falls back to the built-in default, which is the same "1"
    /// an unversioned built-in has always contributed.</para>
    /// </summary>
    public static string GeneratorContentKey(string generatorId)
    {
        if (_generators.ContainsKey(generatorId))
            return GeneratorVersion(generatorId).ToString(System.Globalization.CultureInfo.InvariantCulture);

        lock (_resolverGate)
            foreach (var resolver in _resolvers)
            {
                string? key;
                try { key = resolver.ContentKeyFor(generatorId); }
                catch (Wire.PCellWireException) { continue; }
                if (key is { Length: > 0 }) return key;
            }

        return GeneratorVersion(generatorId).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
