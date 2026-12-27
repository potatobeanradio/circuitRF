using System;
using System.Collections.Generic;
using System.IO;
using CircuitRF.Design.Workspace;

using CircuitRF.Design.Symbol;
namespace CircuitRF.Design.Schematic;

// `CircuitRF.Design.Symbol` is BOTH a namespace and, inside it, the type `Symbol`
// (SymbolModel.cs). From a sibling `CircuitRF.Design.*` namespace, C# name lookup finds the
// NAMESPACE first (spec 7.8.1 checks "is I the name of a namespace in N" before any
// using-alias), so bare `Symbol` is CS0118 here and no compilation-unit `using` can fix it.
// A using-alias placed INSIDE the namespace declaration is checked while N is still this
// namespace, and does. See src/Design/RESOLVED.md.
using Symbol = global::CircuitRF.Design.Symbol.Symbol;

/// <summary>
/// The symbol of a placed <see cref="SymbolKind.SpiceModel"/>, generated from the SPICE file the
/// component's <c>File</c> and <c>Name</c> parameters point at.
///
/// <h3>Why this is another virtual symbol source rather than a variadic built-in</h3>
/// <para>Three mechanisms already produce a component's symbol, and this needs what none of them
/// gives on its own:</para>
/// <list type="bullet">
///   <item><b>A fixed <c>SymbolKind</c></b> draws one glyph; a SpiceModel draws a <i>diode</i> for a
///     diode card and a <i>four-pin box</i> for a four-port subcircuit, and which one is a property
///     of the file rather than of the kind.</item>
///   <item><b>A variadic <c>SymbolKind</c> + <c>PortCount</c></b> (SnP, SDD, ZPort) lets the USER
///     set the count. Here the file already knows it, and the pins carry the subcircuit's own port
///     NAMES, which that route has nowhere to put.</item>
///   <item><b>A <c>CellRef</c> to a cell folder</b> needs a <c>.csym</c> on disk, and writing one
///     makes a second copy of the interface that goes stale the moment the file is edited — the
///     staleness <see cref="WBondSymbolProvider"/> exists to avoid. Importing the file AS a cell is
///     already offered (Copy to Workspace as Cell…); this component is the other choice, and its
///     whole point is that there is no copy.</item>
/// </list>
///
/// <h3>What the reference carries, and what it deliberately does not</h3>
/// <para>The reference is <c>pitch | pinconfig | section | name | file</c> — every input the symbol
/// depends on, in a form derived from the instance's own parameters on each access
/// (<c>EditableComponent.ExternalSymbolRef</c>) and never written to a file. The FILE'S CONTENT is
/// not in it and cannot be: it is read through <see cref="SpiceModelPeek"/>, which keys its own
/// cache on the file's mtime, so editing the <c>.subckt</c> and returning to the schematic redraws
/// the pins without anything here being invalidated.</para>
///
/// <para>It plugs into the seam <see cref="CellSymbolResolver"/> already has for
/// <see cref="PdkKitRegistry"/> and <see cref="WBondSymbolProvider"/>, checked ahead of the path
/// branch and for the same reason: the reference is not a path and must never be reported as a
/// bad one.</para>
/// </summary>
public static class SpiceModelSymbolProvider
{
    /// <summary>Marks a symbol reference as naming a SPICE file's definition rather than a cell folder.</summary>
    public const string Scheme = "spicemodel://";

    /// <summary>Separator between the reference's fields.</summary>
    private const char Separator = '|';

    /// <summary>The instance parameter naming the file.</summary>
    public const string FileParameter = "File";

    /// <summary>The instance parameter naming which definition IN that file to run.</summary>
    public const string NameParameter = "Name";

    /// <summary>
    /// The instance parameter naming which <c>.lib</c> SECTION of that file to read. Blank — the
    /// default, and what every instance placed before sections existed carries — is the whole file.
    /// </summary>
    public const string SectionParameter = "Section";

    /// <summary>
    /// The instance parameter that gives ngspice circuitRF's translation in place of the file itself. Blank — the default — is
    /// the file. Every other solver runs the translation either way.
    /// </summary>
    public const string TranslateParameter = "Translate";

    /// <summary>
    /// The instance parameter a vendor library part stores its glyph in — <c>C</c>, <c>L</c> or blank
    /// (brief vendorlib-2 R-vl2-3a). Stored on the instance, not looked up, so a schematic whose
    /// library is missing still draws a capacitor where a capacitor was.
    /// </summary>
    public const string GlyphParameter = "Glyph";

    /// <summary>
    /// The parameters the SpiceModel's own dialog panel owns — which file, which definition, and how
    /// the box is drawn. <b>One definition, read by three places</b>: the panel (to keep them out of
    /// the generic rows), the extractor (to keep them out of the netlist), and the row adopter (to
    /// keep them from being mistaken for a subcircuit's declared parameters). They used to be three
    /// hand-maintained lists, which is the shape of bug this repository has already paid for twice.
    /// </summary>
    public static bool IsPanelParameter(string? name)
        => name is FileParameter or NameParameter or SectionParameter or GlyphParameter or TranslateParameter or "PinConfig" or "Pitch";

    // ── The reference form ────────────────────────────────────────────────────

    /// <summary>
    /// The symbol reference for a SpiceModel carrying these parameters. Never null — a blank file
    /// resolves to the generic two-port, which is what an unconfigured instance is.
    ///
    /// <para><b>The file goes LAST, positionally</b>, and the reference is split with a field limit,
    /// so a path containing the separator cannot be mistaken for one of the leading fields. The
    /// leading fields are a closed vocabulary each, or a bare <c>.lib</c>/<c>.subckt</c> token.</para>
    ///
    /// <para><b>The SECTION is part of the reference and cannot be left out.</b> Two sections of one
    /// file are two different sets of definitions, so a reference that named only the file and the
    /// definition would be the same string for both — and <see cref="CellSymbolResolver"/>'s cache,
    /// which is keyed on exactly this string, would hand back the previous section's symbol when the
    /// section is the only thing that changed.</para>
    /// </summary>
    public static string RefFor(string? file, string? name, SnpPinConfig cfg, SnpPitch pitch,
                               string? section = null, string? glyph = null)
        => Scheme + pitch + Separator + cfg + Separator + (glyph ?? "").Trim() + Separator
                  + (section ?? "").Trim() + Separator + (name ?? "").Trim() + Separator + (file ?? "").Trim();

    /// <summary>True when this reference names a SPICE file's definition.</summary>
    public static bool IsSpiceModelRef(string? symbolRef)
        => symbolRef is not null && symbolRef.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The six fields of a reference, or null when it is not one.</summary>
    public static (SnpPitch Pitch, SnpPinConfig Config, string Glyph, string Section, string Name, string File)?
        Parse(string? symbolRef)
    {
        if (!IsSpiceModelRef(symbolRef)) return null;

        var fields = symbolRef![Scheme.Length..].Split(Separator, 6);
        if (fields.Length < 6) return null;

        return (Enum.TryParse<SnpPitch>(fields[0], ignoreCase: true, out var pitch) ? pitch : SnpPitch.Loose,
                Enum.TryParse<SnpPinConfig>(fields[1], ignoreCase: true, out var cfg) ? cfg : SnpPinConfig.Standard,
                fields[2], fields[3], fields[4], fields[5]);
    }

    // ── Path resolution ───────────────────────────────────────────────────────

    /// <summary>
    /// The absolute path a stored <c>File</c> value names, or null when it cannot be made absolute.
    ///
    /// <para><b>One rule, shared with SnP</b> — <see cref="SnpPathPolicy.Resolve"/>: absolute passes
    /// through, relative resolves against the WORKSPACE ROOT (which is what
    /// <see cref="SnpPathPolicy.ToStored"/> wrote it against and what makes a design portable), and
    /// the schematic's own directory serves only when there is no workspace at all.</para>
    ///
    /// <para><b>The root is derived by walking up to the nearest <c>.cws</c></b>, not taken from
    /// <c>WorkspaceViewModel.CurrentWorkspaceRoot</c> the way <c>SetSnpFileCommand</c> takes it,
    /// because this is reached from <see cref="CellSymbolResolver"/> and from
    /// <c>NetExtractor</c> — both framework-free, neither holding a view model, and both given only
    /// the schematic's directory. For a document inside the open workspace the two agree; for a
    /// FOREIGN document the walk-up is the one that is right, and it is the same rule the technology
    /// and layout references already follow. Editor and extractor call THIS, so the drawn pins and
    /// the simulated circuit cannot disagree about which file was read.</para>
    /// </summary>
    public static string? ResolvePath(string? file, string? schematicDir)
        => ResolvePath(file, schematicDir, out _);

    /// <summary>
    /// The same answer, and — when it is null — why. A <c>vendorlib://</c> reference (brief
    /// vendorlib-1 R-vl1-1b) resolves through the library the nearest ancestor <c>.cws</c> names,
    /// the same walk-up a relative path takes, and its two failures say different things: a name
    /// the workspace does not reference, and a referenced library whose folder is missing.
    /// </summary>
    public static string? ResolvePath(string? file, string? schematicDir, out string? reason)
    {
        reason = null;
        if (VendorLibraries.VendorLibraryRefs.IsVendorRef(file))
            return VendorLibraries.VendorLibraryRefs.ResolveFile(file, schematicDir, out reason);
        return SnpPathPolicy.Resolve(file, OwningRoot.Of(schematicDir), schematicDir);
    }

    /// <summary>
    /// What to store in the <c>File</c> parameter for a picked absolute path — the exact inverse of
    /// <see cref="ResolvePath"/>, and defined beside it so the pair cannot drift.
    ///
    /// <para><b>The root must be the same one the resolver will use.</b> The picker used to pass
    /// <c>SchematicViewModel.WorkspaceRoot</c> (the OPEN WINDOW's workspace) while the resolver
    /// walked up from the schematic's own directory for a <c>.cws</c>. The two agree for a saved
    /// document inside the open workspace and disagree everywhere else — most sharply for a SCRATCH
    /// document, which has no directory to walk up from: the pick stored a workspace-relative path,
    /// and the resolver, finding no <c>.cws</c>, joined it to whatever base directory the model
    /// happened to carry. With no root there is nothing portable to write, so the absolute path is
    /// kept — which is exactly what <see cref="SnpPathPolicy.ToStored"/> already does when handed a
    /// null root.</para>
    /// </summary>
    public static string ToStored(string absolutePath, string? schematicDir)
        => SnpPathPolicy.ToStored(absolutePath, OwningRoot.Of(schematicDir), schematicDir);

    // ── The CellSymbolResolver seam ───────────────────────────────────────────

    /// <summary>
    /// Resolves a <c>spicemodel://</c> reference to the three-state result every other symbol source
    /// produces, so the renderer, the hit-test and the extractor need no SpiceModel-specific branch.
    ///
    /// <list type="bullet">
    ///   <item><b>Resolved</b> — no file yet (the generic two-port every freshly placed instance
    ///     shows, which is wirable on purpose), or a definition circuitRF can build.</item>
    ///   <item><b>NotFound</b> — the file does not exist, or holds nothing importable.</item>
    ///   <item><b>PrimaryMissing</b> — the file reads, but the named definition is absent or is one
    ///     circuitRF refuses. The refusal ITSELF is not carried here: a resolution is three states
    ///     wide, and the sentence belongs where there is room to read it — the parameter dialog and
    ///     the extraction report, both of which call <see cref="SpiceModelPeek"/> directly.</item>
    /// </list>
    /// </summary>
    public static CellSymbolResolution Resolve(string symbolRef, string? schematicDir)
    {
        if (Parse(symbolRef) is not { } r) return CellSymbolResolution.NotFoundResult;

        if (r.File.Length == 0)
            return new CellSymbolResolution
                { State = CellSymbolState.Resolved, Symbol = UnconfiguredSymbol(r.Config, r.Pitch) };

        if (VendorLibraries.VendorPartPlacement.GlyphKind(r.Glyph) is { } glyphKind
            && VendorLibraries.VendorLibraryRefs.IsVendorRef(r.File))
            return ResolveVendorGlyph(r.File, r.Name, glyphKind, schematicDir);

        SpiceModelFile file;
        if (VendorLibraries.VendorLibraryRefs.IsVendorRef(r.File))
        {
            // A vendor part with no C/L glyph is drawn from its own block, never from a whole-file
            // parse of a library file (brief vendorlib-3 R-vl3-2).
            if (VendorLibraries.VendorPartSource.Resolve(r.File, r.Name, schematicDir, out _) is not { } part)
                return CellSymbolResolution.NotFoundResult;
            file = VendorLibraries.VendorPartSource.Read(part);
        }
        else
        {
            string? path = ResolvePath(r.File, schematicDir);
            if (path is null) return CellSymbolResolution.NotFoundResult;
            file = SpiceModelPeek.Read(path, r.Section);
        }
        if (file.Error is not null || file.Definitions.Count == 0)
            return CellSymbolResolution.NotFoundResult;

        var def = SpiceModelPeek.Select(file, r.Name);
        if (def is null || !def.IsSupported || def.PortNames.Count == 0)
            return CellSymbolResolution.PrimaryMissingResult;

        return new CellSymbolResolution { State = CellSymbolState.Resolved, Symbol = SymbolFor(def, r.Config, r.Pitch) };
    }

    /// <summary>
    /// A vendor library part whose <c>Glyph</c> is C or L (brief vendorlib-2 R-vl2-3b): the BUILT-IN
    /// capacitor or inductor at the standard pitch, so wiring and rotation behave exactly as they do
    /// for a placed C or L — its pins are the built-in's own, unnamed, as a placed C's are.
    ///
    /// <para><b>It reads no file.</b> The glyph comes from the instance's own parameter and the value
    /// caption from the library's in-memory index (empty while that is still building). A library
    /// whose folder is missing — or that the workspace does not name — still draws the part, with the
    /// existing NotFound mark over it: a capacitor that has lost its model is still a capacitor on the
    /// page, and the wires drawn to it still mean what they did.</para>
    /// </summary>
    private static CellSymbolResolution ResolveVendorGlyph(string file, string part, SymbolKind kind, string? schematicDir)
    {
        var symbol = BuiltInSymbols.Primitives(kind, 2);

        VendorLibraries.VendorLibraryRefs.TryParse(file, out string library, out _);
        string? wsRoot = Workspace.WorkspaceRootFinder.WorkspaceDirOf(schematicDir);
        string? root = wsRoot is null ? null
            : VendorLibraries.VendorLibraryRefs.ResolveLibraryRoot(wsRoot, library, out _);
        if (root is null)
            return new CellSymbolResolution { State = CellSymbolState.NotFound, Symbol = symbol };

        string caption = VendorLibraries.VendorLibraryIndex.Latest(root)?.Find(part)?.Header.ValueText() ?? "";
        return new CellSymbolResolution
            { State = CellSymbolState.Resolved, Symbol = symbol, Caption = caption.Length > 0 ? caption : null };
    }

    /// <summary>
    /// The glyph for one resolved definition: the device's own artwork for a <c>.model</c> card, an
    /// N-port box carrying the subcircuit's port names for a <c>.subckt</c>.
    ///
    /// <para><b>A card draws as the DEVICE and not as a box</b> — that is the whole of what the
    /// dynamic symbol buys. A diode card placed as a generic rectangle tells a reader nothing the
    /// instance name did not; the diode glyph tells them which lead is the anode without their
    /// opening anything.</para>
    /// </summary>
    public static Symbol SymbolFor(SpiceModelDefinition definition, SnpPinConfig cfg, SnpPitch pitch)
    {
        ArgumentNullException.ThrowIfNull(definition);

        return definition.DeviceSymbol is { } kind
            ? BuiltInSymbols.Primitives(kind, definition.PortNames.Count)
            : BuiltInSymbols.PrimitivesForNamedPortBox(definition.PortNames, cfg, pitch);
    }

    /// <summary>
    /// What an instance with no file yet draws: the generic two-port the palette tile shows, with
    /// its pins already where a wire can reach them.
    ///
    /// <para><b>Resolved, not NotFound.</b> An unconfigured instance is not a broken reference — it
    /// is one the user has not filled in yet, and it has to be placeable, wirable and movable while
    /// they do. The broken-reference placeholder has no pins at all, so a component drawn as one
    /// cannot be wired up first and pointed at a file second.</para>
    /// </summary>
    public static Symbol UnconfiguredSymbol(SnpPinConfig cfg, SnpPitch pitch)
        => BuiltInSymbols.PrimitivesForNamedPortBox(["1", "2"], cfg, pitch);
}
