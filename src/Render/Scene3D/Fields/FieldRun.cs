// brief-em3d-29 R-em3d29-2a / 6 — what a Palace (or openEMS) run directory holds in the way of fields, and
// one step of it opened. openEMS's dump is in VtrReader.cs; Palace's is below. The layout is the pinned Palace's, read off real runs (src/Render/RESOLVED.md §brief-em3d-29):
//
//   postpro/paraview/<problem>/<problem>.pvd                       one excitation (or eigen / static)
//   postpro/paraview/<problem>/excitation_<k>/excitation_<k>.pvd   a driven run exciting several ports
//   postpro/paraview/<problem>_boundary/…                          the same, on the boundary faces
//
// <problem> is driven, eigenmode, electrostatic or magnetostatic — or thermal, which circuitRF's own thermal run writes in
// the same layout (brief-em3d-74 R-em3d74-5b, brief-em3d-75 R-em3d75-4). A step's "timestep" is the frequency in
// GHz for a driven run, the 0-based mode for an eigenmode run, the 0-based terminal for a static one and the 0-based
// sweep point for a thermal one;
// Palace also writes one ERROR-INDICATOR step (timestep 99 or 999), recognised by its content — it has no
// point data, only per-cell "Indicator" and "Rank" — rather than by its number.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CircuitRF.Render.Scene3D.Fields;

/// <summary>Which Palace problem wrote the fields.</summary>
public enum FieldProblemKind { Driven, Eigenmode, Electrostatic, Magnetostatic, Thermal }

/// <summary>
/// One solution the view can show: a driven run's field at one saved frequency with one port excited, an
/// eigenmode's mode, or a static run's terminal. The volume and boundary steps of the same solution are
/// paired by their timestep.
/// </summary>
public sealed record FieldSolution(FieldProblemKind Kind, int Excitation, double Timestep, string? VolumePvtu, string? BoundaryPvtu,
                                   string Solver = "Palace")
{
    /// <summary>The saved frequency, Hz, for a driven solution.</summary>
    public double FrequencyHz => Kind == FieldProblemKind.Driven ? Timestep * 1e9 : double.NaN;
    /// <summary>The 0-based mode or terminal of an eigenmode or static solution, or the sweep point of a thermal one.</summary>
    public int Index => (int)Math.Round(Timestep);

    /// <summary>brief-em3d-100 — a driven solution's drive (FieldDrive): the port, its Z0, its reflection, the scale its arrays
    /// are loaded with. Null for every other kind.</summary>
    public FieldPortDrive? Drive { get; init; }

    /// <summary>The complex scale this solution's arrays are loaded with: an openEMS dump's referral to its incident wave
    /// (R-em3d100-1), a Palace step's to <see cref="CircuitRF.Design.Em3d.PalaceDrive.IncidentPowerW"/>, 1 otherwise.</summary>
    public Complex DumpScale => Drive?.DumpScale ?? Complex.One;

    /// <summary>What a Palace step's energy densities and Poynting vector are loaded with
    /// (<see cref="CircuitRF.Design.Em3d.PalaceConventions"/>); 1 for every other step.</summary>
    public double PowerScale { get; init; } = 1;

    /// <summary>brief-sar-6 — the arrays this solution's step holds, when it is one of a SAR run's (its SAR volumes, or its B1
    /// volumes), so a plot of SAR10g picks it and a plot of E picks the field dump at the same frequency and port. Null for an
    /// ordinary field step, which offers whatever its file lists.</summary>
    public IReadOnlyCollection<string>? Offers { get; init; }

    /// <summary>brief-sar-9 — the fields analysis whose recombined field this is (FieldSar.cs); null for a port's own.</summary>
    public string? Cosim { get; init; }

    /// <summary>brief-dfr31-3 — an electrostatic solution's terminal, by name, as the run itself recorded it
    /// (<see cref="FieldRun.TerminalNames"/>); null when the run does not say.</summary>
    public string? Terminal { get; init; }

    /// <summary>brief-sar-6 — what <see cref="Offers"/> holds, as the picker labels it: <c>SAR</c>, <c>B1</c>, or nothing.</summary>
    public string? OffersLabel => Offers is null ? null : Offers.Any(FieldNames.IsB1) ? "B1" : "SAR";
}

/// <summary>A run's fields: every solution, and (Palace) the error indicator.</summary>
public sealed partial class FieldRun
{
    /// <summary>Where the field files are: Palace's paraview folder, or openEMS's run directory.</summary>
    public required string Directory { get; init; }
    /// <summary>"Palace", "EMerge" or "openEMS".</summary>
    public string Solver { get; init; } = "Palace";
    public required FieldProblemKind Kind { get; init; }
    public required IReadOnlyList<FieldSolution> Solutions { get; init; }
    /// <summary>The error indicator's volume step, if Palace wrote one.</summary>
    public string? IndicatorPvtu { get; init; }
    /// <summary>Metres per mesh unit (the configuration's Model.L0).</summary>
    public required double ToMetres { get; init; }

    private static readonly (string Dir, FieldProblemKind Kind)[] Problems =
    [
        ("driven", FieldProblemKind.Driven), ("eigenmode", FieldProblemKind.Eigenmode),
        ("electrostatic", FieldProblemKind.Electrostatic), ("magnetostatic", FieldProblemKind.Magnetostatic),
        // brief-em3d-75 — the thermal run's folder (ThermalFieldFiles.Problem); its own run directory holds nothing else.
        ("thermal", FieldProblemKind.Thermal),
    ];

    /// <summary>
    /// The fields in run directory <paramref name="runDir"/> (it holds <c>config.json</c> and
    /// <c>postpro/</c>), or null when Palace saved none there.
    /// </summary>
    public static FieldRun? OpenPalace(string runDir, double defaultToMetres = 1e-6)
        => OpenParaview(runDir, "Palace", LengthUnit(runDir) ?? defaultToMetres, steps => NameTerminals(runDir, FieldDrive.Palace(runDir, ModeScale(runDir, steps))));

    private static IReadOnlyList<FieldSolution> ModeScale(string runDir, IReadOnlyList<FieldSolution> steps)
        => CircuitRF.Design.Em3d.PalaceConventions.ReadIn(runDir).ModePowerScale is var k && k == 1 ? steps
           : [.. steps.Select(s => s.Kind == FieldProblemKind.Eigenmode ? s with { PowerScale = k } : s)];

    /// <summary>
    /// brief-dfr31-3 — the terminals an electrostatic run solved, by name, in its solutions' order: its configuration's
    /// <c>Terminal</c> entries by Index, each named by the conductor group (groups.json) its attributes are. Null when either file
    /// is missing or does not say. The 3D view's own problem is a display one and names no terminal, so without this a static
    /// solution was keyed by its index and a plot naming its terminal (<c>TP</c>) never found it.
    /// </summary>
    public static IReadOnlyList<string>? TerminalNames(string runDir)
    {
        try
        {
            string config = Path.Combine(runDir, "config.json"), groups = Path.Combine(runDir, CircuitRF.Design.Em3d.GmshGeoWriter.GroupsFile);
            if (!File.Exists(config) || !File.Exists(groups)) return null;
            var byAttribute = new Dictionary<int, string>();
            using (var g = JsonDocument.Parse(File.ReadAllText(groups)))
                foreach (var e in g.RootElement.GetProperty("Groups").EnumerateArray())
                    if (e.TryGetProperty("Terminal", out var t) && t.GetString() is { Length: > 0 } name && name != "(ground)")
                        byAttribute[e.GetProperty("Attribute").GetInt32()] = name;
            using var c = JsonDocument.Parse(File.ReadAllText(config));
            if (!c.RootElement.TryGetProperty("Boundaries", out var b) || !b.TryGetProperty("Terminal", out var terminals)) return null;
            var names = new List<(int Index, string Name)>();
            foreach (var t in terminals.EnumerateArray())
            {
                string? name = t.GetProperty("Attributes").EnumerateArray().Select(a => byAttribute.GetValueOrDefault(a.GetInt32())).FirstOrDefault(n => n is not null);
                if (name is null) return null;
                names.Add((t.GetProperty("Index").GetInt32(), name));
            }
            return [.. names.OrderBy(n => n.Index).Select(n => n.Name)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IReadOnlyList<FieldSolution> NameTerminals(string runDir, IReadOnlyList<FieldSolution> steps)
    {
        if (!steps.Any(s => s.Kind == FieldProblemKind.Electrostatic) || TerminalNames(runDir) is not { } names) return steps;
        return [.. steps.Select(s => s.Kind == FieldProblemKind.Electrostatic && s.Index >= 0 && s.Index < names.Count ? s with { Terminal = names[s.Index] } : s)];
    }

    /// <summary>
    /// brief-emi-7 — the fields an EMerge run saved in <paramref name="runDir"/>, or null when it saved none: the driver writes
    /// Palace's layout (metres, so <see cref="ToMetres"/> is 1) and circuitRF the collections, so it is read as Palace's is;
    /// each driven step's drive comes from the run's own port voltages (FieldDrive.Emerge).
    /// </summary>
    public static FieldRun? OpenEmerge(string runDir)
        => OpenParaview(runDir, "EMerge", 1, steps => FieldDrive.Emerge(runDir, steps));

    private static FieldRun? OpenParaview(string runDir, string solver, double toMetres,
                                          Func<IReadOnlyList<FieldSolution>, IReadOnlyList<FieldSolution>> drives)
    {
        string paraview = Path.Combine(runDir, "postpro", "paraview");
        if (!System.IO.Directory.Exists(paraview)) return null;
        foreach (var (dir, kind) in Problems)
        {
            string vol = Path.Combine(paraview, dir);
            if (!System.IO.Directory.Exists(vol)) continue;
            var volume = Collections(vol, dir);
            var boundary = Collections(Path.Combine(paraview, dir + "_boundary"), dir + "_boundary");
            var solutions = new List<FieldSolution>();
            string? indicator = null;
            foreach (var (excitation, steps) in volume.OrderBy(v => v.Key))
            {
                boundary.TryGetValue(excitation, out var bsteps);
                foreach (var (t, pvtu) in steps)
                {
                    if (IsIndicator(pvtu)) { indicator ??= pvtu; continue; }
                    string? b = bsteps?.FirstOrDefault(s => s.Timestep == t).Pvtu;
                    solutions.Add(new FieldSolution(kind, excitation, t, pvtu, b, solver));
                }
            }
            if (solutions.Count == 0 && indicator is null) continue;
            return new FieldRun
            {
                Directory = paraview, Solver = solver, Kind = kind, IndicatorPvtu = indicator,
                Solutions = drives([.. solutions.OrderBy(s => s.Timestep).ThenBy(s => s.Excitation)]),
                ToMetres = toMetres,
            };
        }
        return null;
    }

    /// <summary>The collections under one problem directory, by excitation (0 when there is only one).</summary>
    private static Dictionary<int, List<(double Timestep, string Pvtu)>> Collections(string dir, string name)
    {
        var map = new Dictionary<int, List<(double, string)>>();
        if (!System.IO.Directory.Exists(dir)) return map;
        string single = Path.Combine(dir, name + ".pvd");
        if (File.Exists(single)) map[0] = Steps(single);
        foreach (string sub in System.IO.Directory.EnumerateDirectories(dir, "excitation_*"))
        {
            string ex = Path.GetFileName(sub);
            if (!int.TryParse(ex["excitation_".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int k)) continue;
            string pvd = Path.Combine(sub, ex + ".pvd");
            if (File.Exists(pvd)) map[k] = Steps(pvd);
        }
        return map;
    }

    private static readonly Regex OpenEmsDump = new(@"^efield(\d+)_f=([0-9.eE+-]+)_abs\.vtr$", RegexOptions.CultureInvariant);

    /// <summary>
    /// brief-em3d-29 R-em3d29-6 — the fields an openEMS run dumped: one solution per excited port (the run's
    /// <c>p&lt;k&gt;</c> folders) per dump frequency, each an <c>_abs.vtr</c>/<c>_arg.vtr</c> pair. Null when
    /// it dumped none.
    /// </summary>
    public static FieldRun? OpenOpenEms(string runDir)
    {
        if (!System.IO.Directory.Exists(runDir)) return null;
        var solutions = new List<FieldSolution>();
        foreach (string portDir in System.IO.Directory.EnumerateDirectories(runDir, "p*"))
        {
            if (!int.TryParse(Path.GetFileName(portDir)[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port)) continue;
            foreach (string file in System.IO.Directory.EnumerateFiles(portDir, "efield*_abs.vtr"))
            {
                var m = OpenEmsDump.Match(Path.GetFileName(file));
                if (!m.Success || !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz)) continue;
                if (!File.Exists(ArgFile(file))) continue;
                solutions.Add(new FieldSolution(FieldProblemKind.Driven, port, hz / 1e9, file, null, "openEMS"));
            }
            // brief-sar-6 — a SAR run's volumes, as solutions of their own (FieldSar.cs)
            solutions.AddRange(SarSolutions(portDir, port));
        }
        // brief-sar-9 — every fields analysis recombined from this run's per-port fields, beside its .sNp
        solutions.AddRange(CosimSolutions(runDir));
        if (solutions.Count == 0) return null;
        return new FieldRun
        {
            Directory = runDir, Solver = "openEMS", Kind = FieldProblemKind.Driven, ToMetres = 1,
            // brief-em3d-100 R-em3d100-1 — each step referred to its port's incident wave, read from the port's own probes
            Solutions = FieldDrive.OpenEms(runDir, [.. solutions.OrderBy(s => s.Timestep).ThenBy(s => s.Excitation)]),
        };
    }

    /// <summary>The phase file beside an openEMS <c>_abs.vtr</c>.</summary>
    public static string ArgFile(string absFile) => absFile[..^"_abs.vtr".Length] + "_arg.vtr";

    /// <summary>brief-em3d-82 R-em3d82-4 — the H dump's <c>_abs.vtr</c> beside an E dump's (<c>efield1_f=…</c> →
    /// <c>hfield1_f=…</c>, CsxcadWriter.HFieldDump), whether or not the run wrote one.</summary>
    public static string HFile(string eAbsFile)
    {
        string name = Path.GetFileName(eAbsFile);
        return Path.Combine(Path.GetDirectoryName(eAbsFile) ?? "", name.StartsWith("efield", StringComparison.Ordinal) ? "h" + name[1..] : name);
    }

    private static readonly Regex DataSet = new(@"<DataSet\b[^>]*?\btimestep=""([^""]+)""[^>]*?\bfile=""([^""]+)""", RegexOptions.CultureInvariant);
    private static readonly Regex Piece = new(@"<Piece\b[^>]*?\bSource=""([^""]+)""", RegexOptions.CultureInvariant);

    /// <summary>A .pvd's steps: each timestep and the .pvtu it names.</summary>
    public static List<(double Timestep, string Pvtu)> Steps(string pvd)
    {
        string dir = Path.GetDirectoryName(pvd)!;
        return [.. DataSet.Matches(File.ReadAllText(pvd)).Select(m =>
            (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Path.Combine(dir, m.Groups[2].Value)))];
    }

    /// <summary>A .pvtu's pieces, in the order it lists them (one per MPI rank).</summary>
    public static List<string> Pieces(string pvtu)
    {
        string dir = Path.GetDirectoryName(pvtu)!;
        return [.. Piece.Matches(File.ReadAllText(pvtu)).Select(m => Path.Combine(dir, m.Groups[1].Value))];
    }

    /// <summary>The error-indicator step: per-cell arrays only, no point data.</summary>
    private static bool IsIndicator(string pvtu)
    {
        string text = File.ReadAllText(pvtu);
        int a = text.IndexOf("<PPointData", StringComparison.Ordinal), b = text.IndexOf("</PPointData>", StringComparison.Ordinal);
        return a >= 0 && b > a && !text.AsSpan(a, b - a).Contains("<PDataArray", StringComparison.Ordinal);
    }

    /// <summary>The configuration's Model.L0 — the mesh's length unit in metres.</summary>
    private static double? LengthUnit(string runDir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDir, "config.json")),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("Model", out var m) && m.TryGetProperty("L0", out var l) ? l.GetDouble() : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// One step of a collection, opened: every piece's header read, the pieces' geometry MERGED into one
/// <see cref="FieldMesh"/>, and the arrays listed. An array is read only when <see cref="Load"/> asks.
/// </summary>
public sealed partial class FieldStep
{
    public required string Pvtu { get; init; }
    public required IReadOnlyList<VtuPiece> Pieces { get; init; }
    public required FieldMesh Mesh { get; init; }
    public required IReadOnlyList<FieldArrayInfo> Arrays { get; init; }

    private double _amplitude = 1, _power = 1;
    private readonly Dictionary<string, FieldArray> _loaded = new(StringComparer.Ordinal);

    public FieldArrayInfo? Info(string name) => Arrays.FirstOrDefault(a => a.Name == name);

    /// <summary>Bytes resident: the mesh and every array loaded so far.</summary>
    public long ResidentBytes { get { lock (_loaded) return Mesh.ResidentBytes + _loaded.Values.Sum(a => a.ResidentBytes); } }

    /// <summary>
    /// Opens <paramref name="pvtu"/>: every piece, merged. A cell of another type, or of an order other
    /// than 1 or 2, is refused by name.
    /// </summary>
    public static FieldStep Open(string pvtu, double toMetres) => Open(pvtu, toMetres, Complex.One);

    /// <summary>
    /// brief-em3d-100 — <see cref="Open(string, double)"/>, an openEMS dump's arrays multiplied by <paramref name="dumpScale"/>
    /// as they are rebuilt (the solution's <see cref="FieldSolution.DumpScale"/>: its referral to the port's incident wave). A
    /// Palace step's field strengths are multiplied by its magnitude as they are read, and its energy densities and Poynting
    /// vector by <paramref name="powerScale"/>. Every caller drawing a solution passes both, so no field is drawn unreferred.
    /// </summary>
    public static FieldStep Open(string pvtu, double toMetres, Complex dumpScale, double powerScale = 1)
    {
        if (pvtu.EndsWith("_abs.vtr", StringComparison.Ordinal)) return OpenOpenEms(pvtu, toMetres, dumpScale);
        if (IsSarStep(pvtu)) return OpenSar(pvtu, toMetres, dumpScale);
        var pieces = FieldRun.Pieces(pvtu).Select(VtuReader.ReadPiece).ToList();
        if (pieces.Count == 0) throw new FieldReadException($"'{pvtu}' names no pieces.");
        int nodes = 0, cells = 0, npc = -1, order = 0;
        FieldCellShape shape = FieldCellShape.Tetrahedron;
        byte type = 0;
        foreach (var p in pieces)
        {
            nodes += p.NumberOfPoints;
            cells += p.NumberOfCells;
        }
        var points = new float[3 * nodes];
        var attribute = new int[cells];
        int[]? conn = null;
        int nodeAt = 0, cellAt = 0;
        foreach (var p in pieces)
        {
            if (p.NumberOfCells == 0) continue;
            var types = new int[p.NumberOfCells];
            VtuReader.ReadInts(p, Need(p, "types"), types);
            var offsets = new int[p.NumberOfCells];
            VtuReader.ReadInts(p, Need(p, "offsets"), offsets);
            int n = offsets[0];
            for (int c = 0; c < offsets.Length; c++)
            {
                int count = offsets[c] - (c == 0 ? 0 : offsets[c - 1]);
                if (count != n || types[c] != types[0])
                    throw new FieldReadException($"'{p.Path}' mixes cell types or orders; the 3D view reads Palace's single-type meshes.");
            }
            if (npc < 0)
            {
                type = (byte)types[0];
                npc = n;
                (shape, order) = (type, n) switch
                {
                    (VtuReader.LagrangeTetrahedron, 4) => (FieldCellShape.Tetrahedron, 1),
                    (VtuReader.LagrangeTetrahedron, 10) => (FieldCellShape.Tetrahedron, 2),
                    (VtuReader.LagrangeTriangle, 3) => (FieldCellShape.Triangle, 1),
                    (VtuReader.LagrangeTriangle, 6) => (FieldCellShape.Triangle, 2),
                    _ => throw new FieldReadException(
                        $"'{p.Path}' holds VTK cell type {types[0]} with {n} nodes. The 3D view draws Palace's element orders 1 " +
                        "and 2 (tetrahedra of 4 or 10 nodes, triangles of 3 or 6); a higher order is not drawn rather than drawn " +
                        "through a subset of its nodes."),
                };
                conn = new int[cells * npc];
            }
            else if (types[0] != type || n != npc)
                throw new FieldReadException($"'{pvtu}': its pieces disagree on the cell type or order.");

            VtuReader.ReadFloats(p, Need(p, "Points"), points.AsSpan(3 * nodeAt, 3 * p.NumberOfPoints));
            var c2 = conn!.AsSpan(cellAt * npc, p.NumberOfCells * npc);
            VtuReader.ReadInts(p, Need(p, "connectivity"), c2);
            for (int i = 0; i < c2.Length; i++)
            {
                if ((uint)c2[i] >= (uint)p.NumberOfPoints)
                    throw new FieldReadException($"'{p.Path}': a cell names node {c2[i]} of {p.NumberOfPoints}.");
                c2[i] += nodeAt;          // the merge: each piece's nodes follow the previous pieces'
            }
            if (p.Array("attribute") is { } attr) VtuReader.ReadInts(p, attr, attribute.AsSpan(cellAt, p.NumberOfCells));
            nodeAt += p.NumberOfPoints;
            cellAt += p.NumberOfCells;
        }

        var mesh = new FieldMesh
        {
            Shape = shape, Order = order, NodesPerCell = Math.Max(npc, 0), Points = points, Cells = conn ?? [],
            Attribute = attribute, ToMetres = toMetres,
        };
        return new FieldStep { Pvtu = pvtu, Pieces = pieces, Mesh = mesh, Arrays = List(pieces[0]), _amplitude = dumpScale.Magnitude, _power = powerScale };
    }

    /// <summary>
    /// brief-em3d-29 R-em3d29-6 — an openEMS dump: the magnitude and phase files read, the complex field
    /// rebuilt from them (Re = |E|·cos∠E, Im = |E|·sin∠E per component — exactly the solver's complex value,
    /// to Float32), on the grid as tetrahedra. Named E, like Palace's, so the same quantities are offered — and H
    /// beside it when the run dumped H too (brief-em3d-82).
    /// </summary>
    private static FieldStep OpenOpenEms(string absFile, double toMetres, Complex scale)
    {
        var (mag, e) = OpenEmsArray(absFile, "E", scale);
        // brief-em3d-82 R-em3d82-4 — H, when the setup asked for it (OpenEms.SaveH): its own dump of the same box, mode and
        // file type, so it is on the same grid, node for node — refused by name if it is not.
        FieldArray? h = null;
        string hFile = FieldRun.HFile(absFile);
        if (hFile != absFile && File.Exists(hFile) && File.Exists(FieldRun.ArgFile(hFile)))
        {
            var (hGrid, ha) = OpenEmsArray(hFile, "H", scale);
            if (!hGrid.X.AsSpan().SequenceEqual(mag.X) || !hGrid.Y.AsSpan().SequenceEqual(mag.Y) || !hGrid.Z.AsSpan().SequenceEqual(mag.Z))
                throw new FieldReadException($"'{hFile}' is not on the grid of '{absFile}'.");
            h = ha;
        }
        var step = new FieldStep
        {
            Pvtu = absFile, Pieces = [], Mesh = VtrReader.Mesh(mag, toMetres), Arrays = h is null ? [e.Info] : [e.Info, h.Info],
        };
        step._loaded["E"] = e;
        if (h is not null) step._loaded["H"] = h;
        return step;
    }

    /// <summary>One openEMS dump's magnitude and phase files as the complex array <paramref name="name"/>
    /// (Re = |F|·cos∠F, Im = |F|·sin∠F per component), times <paramref name="scale"/> (brief-em3d-100: E and H take the same
    /// one), and the grid it is on.</summary>
    private static (VtrField Grid, FieldArray Array) OpenEmsArray(string absFile, string name, Complex scale)
    {
        var mag = VtrReader.Read(absFile);
        var arg = VtrReader.Read(FieldRun.ArgFile(absFile));
        if (arg.Values.Length != mag.Values.Length || arg.X.Length != mag.X.Length)
            throw new FieldReadException($"'{absFile}' and its phase file describe different grids.");
        var re = new float[mag.Values.Length];
        var im = new float[mag.Values.Length];
        for (int i = 0; i < re.Length; i++)
        {
            var v = Complex.FromPolarCoordinates(mag.Values[i], arg.Values[i]) * scale;
            re[i] = (float)v.Real;
            im[i] = (float)v.Imaginary;
        }
        var info = new FieldArrayInfo(name, mag.Components, true, false);
        return (mag, new FieldArray { Info = info, Re = re, Im = im });
    }

    /// <summary>
    /// brief-em3d-75 gate 7 — another step of the SAME mesh (a thermal run's next sweep point): the pieces of
    /// <paramref name="pvtu"/> are read for their headers and arrays only, and this step's <see cref="Mesh"/> is kept — no
    /// point, connectivity or cell type is read again. Pieces that do not match this step's, node for node and cell for
    /// cell, are refused by name.
    /// </summary>
    public FieldStep WithArraysOf(string pvtu)
    {
        if (pvtu == Pvtu) return this;
        var pieces = FieldRun.Pieces(pvtu).Select(VtuReader.ReadPiece).ToList();
        if (pieces.Count != Pieces.Count || pieces.Zip(Pieces).Any(p => p.First.NumberOfPoints != p.Second.NumberOfPoints ||
                                                                          p.First.NumberOfCells != p.Second.NumberOfCells))
            throw new FieldReadException($"'{pvtu}' is not a step of the mesh '{Pvtu}' was read on.");
        return new FieldStep { Pvtu = pvtu, Pieces = pieces, Mesh = Mesh, Arrays = List(pieces[0]), _amplitude = _amplitude, _power = _power };
    }

    /// <summary>A step held in memory — a synthetic mesh with its arrays already loaded, for the tests that build one.</summary>
    internal static FieldStep InMemory(FieldMesh mesh, params FieldArray[] arrays)
    {
        var step = new FieldStep { Pvtu = "", Pieces = [], Mesh = mesh, Arrays = [.. arrays.Select(a => a.Info)] };
        foreach (var a in arrays) step._loaded[a.Name] = a;
        return step;
    }

    private static VtuArray Need(VtuPiece p, string name)
        => p.Array(name) ?? throw new FieldReadException($"'{p.Path}' has no '{name}' array.");

    /// <summary>The arrays a piece holds, a _real/_imag pair as one complex array.</summary>
    private static List<FieldArrayInfo> List(VtuPiece p)
    {
        var list = new List<FieldArrayInfo>();
        var names = p.Arrays.Where(a => a.Name is not ("Points" or "connectivity" or "offsets" or "types"))
                            .ToDictionary(a => a.Name, StringComparer.Ordinal);
        foreach (var a in names.Values)
        {
            if (FieldNames.IsBookkeeping(a.Name) || a.Name.EndsWith("_imag", StringComparison.Ordinal)) continue;
            if (a.Name.EndsWith("_real", StringComparison.Ordinal))
            {
                string b = a.Name[..^5];
                bool pair = names.TryGetValue(b + "_imag", out var im) && im.Components == a.Components && im.PerCell == a.PerCell;
                list.Add(new FieldArrayInfo(pair ? b : a.Name, a.Components, pair, a.PerCell));
            }
            else list.Add(new FieldArrayInfo(a.Name, a.Components, false, a.PerCell));
        }
        return list;
    }

    /// <summary>Array <paramref name="name"/>, read from every piece now (and kept), or null when the
    /// step does not hold it.</summary>
    public FieldArray? Load(string name)
    {
        lock (_loaded) if (_loaded.TryGetValue(name, out var have)) return have;
        if (Info(name) is not { } info) return null;
        string reName = info.IsComplex ? name + "_real" : name, imName = name + "_imag";
        int per = info.Components, count = info.PerCell ? Mesh.CellCount : Mesh.NodeCount;
        var re = new float[per * count];
        var im = info.IsComplex ? new float[per * count] : null;
        int at = 0;
        foreach (var p in Pieces)
        {
            int n = info.PerCell ? p.NumberOfCells : p.NumberOfPoints;
            if (n == 0) continue;
            VtuReader.ReadFloats(p, Need(p, reName), re.AsSpan(at * per, n * per));
            if (im is not null) VtuReader.ReadFloats(p, Need(p, imName), im.AsSpan(at * per, n * per));
            at += n;
        }
        double k = FieldNames.DriveExponent(name) switch { 0.5 => _amplitude, 1 => _power, _ => 1 };
        if (k != 1)
            foreach (var values in new[] { re, im })
                for (int i = 0; i < (values?.Length ?? 0); i++) values![i] = (float)(values[i] * k);
        var array = new FieldArray { Info = info, Re = re, Im = im };
        lock (_loaded) _loaded[name] = array;
        return array;
    }
}

/// <summary>A mesh attribute's object, from the <c>groups.json</c> GmshGeoWriter writes beside the mesh.</summary>
public sealed record FieldGroup(string Name, int Attribute, int Dimension, string Kind);

public static class FieldGroups
{
    /// <summary>The groups of run directory <paramref name="runDir"/>, or empty when it has no groups.json.</summary>
    public static IReadOnlyList<FieldGroup> Read(string runDir)
    {
        string path = Path.Combine(runDir, CircuitRF.Design.Em3d.GmshGeoWriter.GroupsFile);
        if (!File.Exists(path)) return [];
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return [.. doc.RootElement.GetProperty("Groups").EnumerateArray().Select(g => new FieldGroup(
                g.GetProperty("Name").GetString() ?? "", g.GetProperty("Attribute").GetInt32(),
                g.GetProperty("Dimension").GetInt32(), g.GetProperty("Kind").GetString() ?? ""))];
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
    }
}
