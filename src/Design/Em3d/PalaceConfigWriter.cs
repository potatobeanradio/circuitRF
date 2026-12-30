// brief-em3d-7 R-em3d7-4 — the Palace lowering's physics half: the resolved problem and the mesh
// groups GmshGeoWriter assigned, as Palace's JSON configuration.
//
// WRITTEN AGAINST THE TESTED VERSIONS' SCHEMAS (R-em3d7-4a; em-3d.md §5.3; F0 Q10). The schema each tested Palace
// installs is committed under testdata/em3d/palace-schema/, and the gate validates this writer's goldens against
// them. What differs between versions is PalaceConventions'. Every key below is that schema's, never one from memory or from an
// example: Palace says its configuration is not compatible across versions, and its schema rejects an
// unknown key (additionalProperties: false) — which is the behaviour this writer wants, since a key
// read differently is a plausible wrong answer.
//
// Deterministic like the .geo (R-em3d7-2b): Utf8JsonWriter's round-trip number format, two-space
// indent, '\n' on every platform, groups in attribute order. NO comments: Palace's own parser accepts
// them, a schema validator does not.

using System.Numerics;
using System.Text;
using System.Text.Json;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

/// <summary>The configuration, or why the problem cannot be stated to Palace.</summary>
public sealed record PalaceConfig(string? Json, string? Refusal)
{
    public bool Ok => Refusal is null;
}

public static class PalaceConfigWriter
{
    public const string ConfigFile = "config.json";

    /// <summary>Palace's output directory, relative to the run directory.</summary>
    public const string OutputDirectory = "postpro";

    /// <summary>
    /// The configuration for <paramref name="problem"/> meshed as <paramref name="groups"/> describes.
    /// </summary>
    /// <param name="farField">brief-em3d-31 — ask Palace for the far field (<see cref="FarFieldRefusal"/> says when
    /// it cannot be); false writes exactly the bytes written before the pattern existed.</param>
    /// <param name="device">brief-em3d-136 — <c>Solver.Device</c>, in both Solver blocks. A machine setting the run
    /// passes in, never a <see cref="PalaceSettings"/> field (R-em3d136-1b).</param>
    /// <param name="conventions">What the Palace that will read it expects (<see cref="PalaceConventions"/>); null is 0.18's.</param>
    public static PalaceConfig Write(Em3dProblem problem, IReadOnlyList<Em3dGroup> groups, PalaceSettings settings,
                                     bool farField = false, PalaceDevice device = PalaceDevice.Cpu,
                                     PalaceConventions? conventions = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(settings);

        if (problem.Type == Em3dProblemType.Thermal) return new(null, Em3dProblem.ThermalIsNotEm);
        var materials = problem.Materials.ToDictionary(m => m.Name, StringComparer.Ordinal);
        materials.TryAdd(GmshGeoWriter.FreeSpace.Name, GmshGeoWriter.FreeSpace);

        if (problem.IsStatic && StaticRefusal(problem) is { } staticRefusal) return new(null, staticRefusal);

        // A lumped port's reference is a resistance. A reactive Z0 would need an inductance or a
        // capacitance, which is one frequency's reactance and not the whole sweep's: refused rather
        // than fitted at a frequency nobody chose.
        foreach (var p in problem.Ports)
            if (p.Z0.Imaginary != 0 || !(p.Z0.Real > 0))
                return new(null, p.Kind == Em3dPortKind.Wave
                    ? $"Port {p.Number}'s reference impedance is {Ohms(p.Z0)}. A wave port's S-parameters are stated " +
                      "against one real reference impedance per port, so a reactive or non-positive reference is not " +
                      "supported. Set the port's Z0 to a real, positive value."
                    : $"Port {p.Number}'s reference impedance is {Ohms(p.Z0)}. A Palace lumped port " +
                      "is referenced to a positive resistance; a reactive or non-positive reference is " +
                      "not supported in this version. Set the port's Z0 to a real, positive value.");

        if (!problem.IsStatic && problem.Type == Em3dProblemType.Driven && SaveRefusal(problem.Frequency, settings) is { } saveRefusal)
            return new(null, saveRefusal);

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            w.WriteStartObject();

            w.WriteStartObject("Problem");
            w.WriteString("Type", problem.Type.ToString());
            w.WriteNumber("Verbose", 2);
            w.WriteString("Output", OutputDirectory);
            // brief-em3d-29 R-em3d29-1a — stated although it is the schema's default: a default is not a
            // contract, and the 3D view reads these files.
            w.WriteStartObject("OutputFormats");
            w.WriteBoolean("Paraview", true);
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteStartObject("Model");
            w.WriteString("Mesh", GmshGeoWriter.MeshFile);
            w.WriteNumber("L0", GmshGeoWriter.LengthUnitM);
            w.WriteStartObject("Refinement");
            w.WriteNumber("Tol", settings.AdaptiveTol);
            w.WriteNumber("MaxIts", settings.AdaptiveMaxIterations);
            w.WriteEndObject();
            w.WriteEndObject();

            // ── Domains: a material per meshed volume group ───────────────────────────────────
            w.WriteStartObject("Domains");
            w.WriteStartArray("Materials");
            foreach (var g in groups.Where(g => g.Dimension == 3))
            {
                var m = materials[g.Material!];
                w.WriteStartObject();
                Attributes(w, [g.Attribute]);
                w.WriteNumber("Permeability", m.Mur);
                if (m.EpsrTensor is { Count: 3 } t)
                {
                    w.WriteStartArray("Permittivity");
                    foreach (double v in t) w.WriteNumberValue(v);
                    w.WriteEndArray();
                }
                else w.WriteNumber("Permittivity", m.Epsr);
                w.WriteNumber("LossTan", m.TanD);
                if (m.SigmaSm > 0 && !double.IsInfinity(m.SigmaSm)) w.WriteNumber("Conductivity", m.SigmaSm);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            // brief-em3d-23 R-em3d23-4c — an eigenmode problem's energy by domain, one index per meshed
            // volume group in attribute order: Palace's domain-E.csv then carries each mode's
            // participation p_elec[k], which is what says where a mode lives.
            bool energy = problem.Type == Em3dProblemType.Eigenmode;
            if (energy || settings.ProbesM.Count > 0)
            {
                w.WriteStartObject("Postprocessing");
                if (energy)
                {
                    w.WriteStartArray("Energy");
                    int index = 0;
                    foreach (var g in groups.Where(g => g.Dimension == 3))
                    {
                        w.WriteStartObject();
                        w.WriteNumber("Index", ++index);
                        Attributes(w, [g.Attribute]);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                // brief-em3d-29 R-em3d29-4 — Palace's own field at a point, written by Palace (probe-E.csv).
                if (settings.ProbesM.Count > 0)
                {
                    w.WriteStartArray("Probe");
                    for (int k = 0; k < settings.ProbesM.Count; k++)
                    {
                        var q = settings.ProbesM[k];
                        w.WriteStartObject();
                        w.WriteNumber("Index", k + 1);
                        w.WriteStartArray("Center");
                        w.WriteNumberValue(Math.Round(q.X / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteNumberValue(Math.Round(q.Y / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteNumberValue(Math.Round(q.Z / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();

            if (problem.IsStatic) WriteStatic(w, problem, groups, settings, device);
            else WriteDriven(w, problem, groups, settings, materials, farField, device, conventions ?? PalaceConventions.Legacy);

            w.WriteEndObject();
        }
        return new(Encoding.UTF8.GetString(ms.ToArray()) + "\n", null);
    }

    /// <summary>The Boundaries and Solver of a driven problem: brief-em3d-7's, unchanged.</summary>
    private static void WriteDriven(Utf8JsonWriter w, Em3dProblem problem, IReadOnlyList<Em3dGroup> groups,
                                    PalaceSettings settings, Dictionary<string, Em3dMaterial> materials, bool farField,
                                    PalaceDevice device, PalaceConventions conventions)
    {
        // ── Boundaries ─────────────────────────────────────────────────────────────────────
        var pec        = new List<int>();
        var pmc        = new List<int>();
        var absorbing  = new List<int>();
        var conductive = new List<(Em3dGroup Group, Em3dMaterial Metal)>();
        // a metal's impedance follows frequency, which makes the eigenvalue problem nonlinear: Palace then refines each mode on its own, minutes long, and on an empty box
        // came back without the second of its modes. A search for all the modes in a range has to have them all, so its metal is perfect
        bool perfect = problem is { Type: Em3dProblemType.Eigenmode, EigenmodeStopHz: not null };
        foreach (var g in groups)
        {
            switch (g.Kind)
            {
                // brief-em3d-23 — a face a wave port or a conductor covers whole has no surface to name.
                case Em3dGroupKind.Face when g.Expected == 0 && !g.AtLeast: break;
                case Em3dGroupKind.Face when g.Boundary == Em3dBoundaryKind.Pec: pec.Add(g.Attribute); break;
                case Em3dGroupKind.Face when g.Boundary == Em3dBoundaryKind.Pmc: pmc.Add(g.Attribute); break;
                case Em3dGroupKind.Face:                                          absorbing.Add(g.Attribute); break;
                // brief-em3d-49 — a face boundary: a perfect conductor, or its metal's surface impedance (no thickness:
                // the face is the outside of a thick conductor).
                case Em3dGroupKind.FaceBoundary when g.Material is null:          pec.Add(g.Attribute); break;
                case Em3dGroupKind.Conductor or Em3dGroupKind.Sheet or Em3dGroupKind.FaceBoundary:
                {
                    var metal = materials[g.Material!];
                    // A conductor stated with no finite conductivity is a perfect one.
                    if (perfect || !(metal.SigmaSm > 0) || double.IsInfinity(metal.SigmaSm)) pec.Add(g.Attribute);
                    else conductive.Add((g, metal));
                    break;
                }
            }
        }

        w.WriteStartObject("Boundaries");
        if (pec.Count > 0)
        {
            w.WriteStartObject("PEC");
            Attributes(w, pec);
            w.WriteEndObject();
        }
        if (pmc.Count > 0)
        {
            w.WriteStartObject("PMC");
            Attributes(w, pmc);
            w.WriteEndObject();
        }
        if (absorbing.Count > 0)
        {
            w.WriteStartObject("Absorbing");
            Attributes(w, absorbing);
            w.WriteNumber("Order", 1);
            w.WriteEndObject();
        }
        if (conductive.Count > 0)
        {
            w.WriteStartArray("Conductivity");
            foreach (var (g, metal) in conductive)
            {
                w.WriteStartObject();
                Attributes(w, [g.Attribute]);
                w.WriteNumber("Conductivity", metal.SigmaSm);
                w.WriteNumber("Permeability", metal.Mur);
                // A sheet carries its real thickness, and a thin conductor its h, in the mesh's length unit.
                if (g.ThicknessM is { } t && t > 0)
                    w.WriteNumber("Thickness", Math.Round(t / GmshGeoWriter.LengthUnitM, 9));
                // Two faces, each with its own current: the metal is thicker than a skin depth. Read only where the surface is
                // inside the model.
                if (conventions.CrackKey) w.WriteBoolean("Crack", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // One lumped port per port, each its own excitation, so Palace solves every column of S
        // and writes it to port-S.csv under the port's own number. In an eigenmode problem there is no
        // excitation: a lumped port is its resistance, a load (R-em3d23-4b).
        bool eigen = problem.Type == Em3dProblemType.Eigenmode;
        var portGroups = groups.Where(g => g.Kind == Em3dGroupKind.Port)
                               .Select(g => (Group: g, Port: problem.Ports.Single(q => q.Number == g.PortNumber))).ToList();
        if (portGroups.Any(x => x.Port.Kind == Em3dPortKind.Lumped) || !problem.HasWavePorts)
        {
            w.WriteStartArray("LumpedPort");
            foreach (var (g, p) in portGroups.Where(x => x.Port.Kind == Em3dPortKind.Lumped))
            {
                w.WriteStartObject();
                w.WriteNumber("Index", p.Number);
                Attributes(w, [g.Attribute]);
                WriteDirection(w, p);
                w.WriteNumber("R", p.Z0.Real);
                if (!eigen) w.WriteNumber("Excitation", p.Number);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        // brief-em3d-23 R-em3d23-2 — a wave port: its first mode (R-em3d23-3), its de-embedding distance in
        // Palace's own field (§4.4), and a voltage path across its face so Palace reports the mode's
        // impedance (port-Z.csv's Z_PV), which the S-parameters are renormalised from. The path runs
        // from the negative object to the positive one, the sense a lumped port's Direction has here,
        // so the two kinds share one polarity.
        if (problem.HasWavePorts)
        {
            w.WriteStartArray("WavePort");
            foreach (var (g, leader) in portGroups.Where(x => x.Port.Kind == Em3dPortKind.Wave))
            {
                // brief-em3d-115 R-em3d115-2b — a terminal group's face carries one entry per terminal, in number order:
                // Mode k on the k-th, the first Active (the only one Palace gives a Robin term), every one excited, and ONE
                // MaxSize on all of them, the largest Palace's default would pick for any (max(2·Mode, Mode + 15) at Mode N),
                // so the face's modes come from one shared eigen-solve (113). Offset is 0: Palace's V_wp ignores it, and a
                // shifted reference plane is refused before this (TerminalPortRefusal).
                var entries = leader.FaceGroup is { } fg
                    ? problem.Ports.Where(q => q.FaceGroup == fg).OrderBy(q => q.Number).ToList()
                    : [leader];
                int maxSize = Math.Max(2 * entries.Count, entries.Count + 15);
                for (int k = 0; k < entries.Count; k++)
                {
                    var p = entries[k];
                    var v = p.VoltagePath!.Value;
                    w.WriteStartObject();
                    w.WriteNumber("Index", p.Number);
                    Attributes(w, [g.Attribute]);
                    w.WriteNumber("Mode", k + 1);
                    if (entries.Count > 1)
                    {
                        w.WriteBoolean("Active", k == 0);
                        w.WriteNumber("MaxSize", maxSize);
                    }
                    w.WriteNumber("Offset", Math.Round(p.ReferencePlane.ShiftM / GmshGeoWriter.LengthUnitM, 9));
                    if (!eigen) w.WriteNumber("Excitation", p.Number);
                    w.WriteStartArray("VoltagePath");
                    foreach (var q in PulledInside(v))
                    {
                        w.WriteStartArray();
                        w.WriteNumberValue(Math.Round(q.X / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteNumberValue(Math.Round(q.Y / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteNumberValue(Math.Round(q.Z / GmshGeoWriter.LengthUnitM, 9));
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
        }
        // brief-em3d-31 R-em3d31-3 — the far field: Palace's own Stratton–Chu integral over the absorbing faces,
        // which must enclose the whole problem (FarFieldRefusal), at the 1° sphere circuitRF's cubes carry. The
        // poles are asked once: Palace writes a pole once whatever azimuths it is given there.
        if (farField && !eigen && absorbing.Count > 0 && FarFieldRefusal(problem) is null)
        {
            w.WriteStartObject("Postprocessing");
            w.WriteStartObject("FarField");
            Attributes(w, absorbing);
            w.WriteStartArray("ThetaPhis");
            for (int t = 0; t <= 180; t++)
                for (int ph = 0; ph < (t is 0 or 180 ? 1 : 360); ph++)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(t);
                    w.WriteNumberValue(ph);
                    w.WriteEndArray();
                }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndObject();

        // ── Solver ─────────────────────────────────────────────────────────────────────────
        var f = problem.Frequency;
        w.WriteStartObject("Solver");
        w.WriteNumber("Order", settings.ElementOrder);
        WriteDevice(w, device);
        if (eigen)
        {
            // R-em3d23-4a — N modes above the target, and nothing else the schema does not require.
            w.WriteStartObject("Eigenmode");
            w.WriteNumber("N", problem.EigenmodeCount);
            w.WriteNumber("Target", problem.EigenmodeTargetHz / 1e9);
            // brief-em3d-118 — stated, never left to Palace: 0.18.1 resolves an unset MaxIts to 1,000,000 when it reads
            // the file, which pre-empts its nonlinear solver's own default of 100, so a mode whose quasi-Newton
            // refinement stalls (a lossy metal) never gives up and the run never ends.
            w.WriteNumber("MaxIts", EigenmodeMaxIterations);
            if (SavesFields(settings)) w.WriteNumber("Save", problem.EigenmodeCount);     // R-em3d29-1a: every mode
            w.WriteEndObject();
            WriteLinear(w, settings);
            w.WriteEndObject();
            return;
        }
        w.WriteStartObject("Driven");
        w.WriteStartArray("Samples");
        w.WriteStartObject();
        if (f.ListHz is { Count: > 0 } plan)
        {
            // GitHub discussion 26 — a frequency plan's exact frequencies, as Palace's own list form.
            w.WriteString("Type", "Point");
            w.WriteStartArray("Freq");
            foreach (double hz in plan) w.WriteNumberValue(hz / 1e9);
            w.WriteEndArray();
        }
        else if (f.Points == 1 || f.StopHz == f.StartHz)
        {
            w.WriteString("Type", "Point");
            w.WriteStartArray("Freq");
            w.WriteNumberValue(f.StartHz / 1e9);
            w.WriteEndArray();
        }
        else
        {
            w.WriteString("Type", f.Kind == Em3dSweepKind.Log ? "Log" : "Linear");
            w.WriteNumber("MinFreq", f.StartHz / 1e9);
            w.WriteNumber("MaxFreq", f.StopHz / 1e9);
            w.WriteNumber("NSample", f.Points);
        }
        w.WriteEndObject();
        // R-em3d29-1a/1b — the fields the 3D view shows: the sweep's centre (D7) unless the setup says.
        // AS A SAMPLE OF THEIR OWN as well as in Driven's "Save" list: the pinned Palace REFUSES a Save entry
        // that is not an explicitly sampled frequency (MFEM_VERIFY "must be an explicitly sampled
        // frequency!", measured on 0.18.1), and the default — the sweep's centre — is not a sample of any
        // sweep with an even number of points. A Point sample is one Palace evaluates
        // like any other (a duplicate of a sweep point is merged, measured), and PalaceRunService drops
        // the rows it adds to port-S.csv, so the .sNp holds the sweep's frequencies only.
        // Designer round 32: the Point sample carries no SaveStep; Driven's "Save" list names the frequencies
        // instead. Palace merges samples within 1e-9 GHz of each other and keeps the lower one, then looked a
        // SaveStep frequency up EXACTLY — so a 0.4-5 GHz, 101-point sweep, whose centre 2.7 is its own sample
        // 2.6999999999999997, aborted ("Save frequency 2.7 not found in sample frequencies"). A "Save" entry is
        // snapped to the merged sample within that tolerance (configfile.cpp, FindNearestValue), so it cannot miss.
        var save = SaveFrequenciesGHz(problem.Frequency, settings);
        if (save.Count > 0)
        {
            w.WriteStartObject();
            w.WriteString("Type", "Point");
            w.WriteStartArray("Freq");
            foreach (double g in save) w.WriteNumberValue(g);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (save.Count > 0)
        {
            w.WriteStartArray("Save");
            foreach (double g in save) w.WriteNumberValue(g);
            w.WriteEndArray();
        }
        w.WriteNumber("AdaptiveTol", settings.SweepAdaptiveTol);
        w.WriteEndObject();
        WriteLinear(w, settings);
        w.WriteEndObject();

    }

    /// <summary>
    /// <b>brief-em3d-31 R-em3d31-3 — why Palace cannot give this problem a far field, or null when it can.</b>
    /// The installed Palace's schema (0.18.1) carries <c>Boundaries.Postprocessing.FarField</c>, a Stratton–Chu
    /// integral over boundary attributes that "must enclose the system and be on an external boundary"
    /// (its own words; the dry run accepts any attribute list and does not check). It applies no image, so a
    /// conducting floor leaves its surface open, and a wave port is part of the box that is not absorbing.
    /// Neither refuses the RUN: the S-parameters are unaffected, and on FEM &amp; FDTD - Compare the openEMS
    /// half still produces the pattern (it closes a floor by image).
    /// </summary>
    public static string? FarFieldRefusal(Em3dProblem problem)
    {
        var f = problem.Boundary.Faces;
        var kinds = new[] { ("xmin", f.XMin), ("xmax", f.XMax), ("ymin", f.YMin), ("ymax", f.YMax), ("zmin", f.ZMin), ("zmax", f.ZMax) };
        var mirrors = problem.Boundary.SymmetryPlanes.Select(p => p.Face).ToHashSet(StringComparer.Ordinal);
        if (kinds.FirstOrDefault(k => k.Item2 != Em3dBoundaryKind.Absorbing && !mirrors.Contains(k.Item1)) is { Item1: not null } wall)
            return $"No radiation pattern from Palace: the air box's {wall.Item1} face is {wall.Item2}, and Palace's far-field " +
                   "integral runs over absorbing faces that must enclose the whole problem — a conducting face closes it only as " +
                   "a symmetry plane, whose image the pattern adds (Symmetry true on the face). FDTD 3D (openEMS) closes a " +
                   "conducting floor by its image as an infinite ground plane; or set every other AirBox face to Absorbing " +
                   "(drawing the ground plane, if there is one).";
        if (problem.HasWavePorts)
            return "No radiation pattern from Palace: a wave port lies on the air box, so the box is not absorbing all round " +
                   "and Palace's far-field integral has no closed surface to run over. Make every port a lumped port for a pattern.";
        return null;
    }

    /// <summary>brief-em3d-118 — an eigenmode solve's <c>MaxIts</c>: Palace's own default for its nonlinear refinement,
    /// which bounds each restart of a mode's quasi-Newton iteration.</summary>
    public const int EigenmodeMaxIterations = 100;

    /// <summary>Whether the setup saves fields at all: only <c>SaveFieldsGHz: []</c> says no.</summary>
    public static bool SavesFields(PalaceSettings settings) => settings.SaveFieldsGHz is not { Count: 0 };

    /// <summary>Where under <see cref="OutputDirectory"/> Palace writes the saved fields (its ParaView output).</summary>
    public const string FieldDirectory = "paraview";

    /// <summary>
    /// Designer feedback round 11 — the directories under <see cref="OutputDirectory"/> a run of
    /// <paramref name="settings"/> asks Palace to write fields into: <see cref="FieldDirectory"/> unless
    /// <c>SaveFieldsGHz: []</c> says save none. A run staged elsewhere (the Linux subsystem) copies exactly these back.
    /// </summary>
    public static IReadOnlyList<string> FieldDirectories(PalaceSettings settings) => SavesFields(settings) ? [FieldDirectory] : [];

    /// <summary>
    /// brief-em3d-29 R-em3d29-1b — the driven sweep's field-save frequencies, GHz: the setup's list, or the
    /// sweep's centre when it names none (D7) — the arithmetic middle of a linear sweep, the geometric
    /// middle of a logarithmic one, the point of a one-point sweep. Empty saves nothing.
    /// </summary>
    public static IReadOnlyList<double> SaveFrequenciesGHz(Em3dFrequency f, PalaceSettings settings)
    {
        if (settings.SaveFieldsGHz is { } list) return list;
        double centre = f.Points == 1 || f.StopHz == f.StartHz ? f.StartHz
                      : f.Kind == Em3dSweepKind.Log ? Math.Sqrt(f.StartHz * f.StopHz)
                      : 0.5 * (f.StartHz + f.StopHz);
        return [centre / 1e9];
    }

    /// <summary>brief-em3d-83 R-em3d83-6 — the frequency a setup saves fields at when it names none (the sweep's centre, as
    /// <see cref="SaveFrequenciesGHz"/> reads it), GHz; null when its sweep does not resolve to a positive frequency.</summary>
    public static double? SweepCentreGHz(EmSetup setup)
    {
        double[] freqs;
        try { freqs = setup.ExpandFrequencies(); }
        catch (Exception) { return null; }
        var positive = freqs.Where(f => f > 0).ToArray();
        if (positive.Length == 0) return null;
        var f = setup.ToEm3dFrequency(positive);
        return SaveFrequenciesGHz(f, PalaceSettings.Resolve(null))[0];
    }

    /// <summary>
    /// A save frequency outside the sweep. Palace would add it to the samples its adaptive sweep is built
    /// over, which moves the sweep's own answer at every other frequency — so a field asked for outside the
    /// band is refused rather than allowed to change the S-parameters it was not asked about.
    /// </summary>
    public static string? SaveRefusal(Em3dFrequency f, PalaceSettings settings)
    {
        double lo = Math.Min(f.StartHz, f.StopHz) / 1e9, hi = Math.Max(f.StartHz, f.StopHz) / 1e9, tol = 1e-9 * Math.Max(1, hi);
        foreach (double g in settings.SaveFieldsGHz ?? [])
            if (g < lo - tol || g > hi + tol)
                return $"Palace.SaveFieldsGHz asks for the field at {GmshGeoWriter.Num(g)} GHz, outside the sweep " +
                       $"({GmshGeoWriter.Num(lo)} to {GmshGeoWriter.Num(hi)} GHz). Palace would sample it as part of the sweep, " +
                       "which changes the S-parameters at every other frequency. Choose a frequency inside the sweep, or widen it.";
        return null;
    }

    /// <summary>F0's linear solver, which every reference ran with — or, when the setup asks for it, SuperLU_DIST's
    /// factorisation as the whole preconditioner (one multigrid level, so the direct solve is not only the coarse
    /// grid's). The writer is otherwise byte-identical, so no golden moves (brief-em3d-52).</summary>
    private static void WriteLinear(Utf8JsonWriter w, PalaceSettings settings)
    {
        w.WriteStartObject("Linear");
        w.WriteString("Type", settings.LinearSolver == PalaceLinearSolver.Direct ? "SuperLU" : "Default");
        w.WriteString("KSPType", "GMRES");
        w.WriteNumber("Tol", 1e-8);
        w.WriteNumber("MaxIts", 400);
        if (settings.LinearSolver == PalaceLinearSolver.Direct) w.WriteNumber("MGMaxLevels", 1);
        w.WriteEndObject();
    }

    // ── brief-em3d-22 — the electrostatic and magnetostatic problems ─────────────────────────────

    /// <summary>
    /// What Palace cannot be told about a static problem, before anything runs. <b>Palace 0.18.1's
    /// electrostatic solver has no floating conductor</b> (R-em3d22-2b): its boundaries are Terminal
    /// (a prescribed potential), Ground and ZeroCharge, and ZeroCharge is a Neumann wall, not an
    /// isolated equipotential. So an electrostatic problem with a conductor in no terminal is refused
    /// naming it, never grounded silently. A magnetostatic conductor in no terminal is simply a
    /// conductor carrying no source current.
    /// </summary>
    public static string? StaticRefusal(Em3dProblem problem)
    {
        if (problem.Type == Em3dProblemType.Electrostatic && problem.FloatingConductors() is { Count: > 0 } floating)
            return $"{string.Join(", ", floating.Select(n => $"'{n}'"))} {(floating.Count == 1 ? "is" : "are")} in no terminal " +
                   "and not ground. Palace's electrostatic solver (0.18.1) has no floating conductor — its only boundaries " +
                   "are a terminal's potential, ground and a zero-charge wall — so the metal would have to be grounded or " +
                   "given a potential, and either changes the matrix. List its net as a terminal, or make it the ground.";
        return null;
    }

    /// <summary>
    /// The Boundaries and Solver of a static problem. Each air-box face is what it is: a PEC face is
    /// ground (electrostatic) or a perfect conductor (magnetostatic); a PMC face — and an absorbing
    /// one, which a static field has no radiation to absorb through — is the natural boundary, Palace's
    /// ZeroCharge (no field line ends on it) or PMC (no current crosses it). Conductivity plays no part
    /// in either solve (Palace says so itself for the magnetostatic one), so every conductor is a
    /// perfect one here, whatever its metal.
    /// </summary>
    private static void WriteStatic(Utf8JsonWriter w, Em3dProblem problem, IReadOnlyList<Em3dGroup> groups, PalaceSettings settings,
                                    PalaceDevice device)
    {
        bool es = problem.Type == Em3dProblemType.Electrostatic;
        var ground   = new List<int>();         // ES: Ground; MS: PEC
        var natural  = new List<int>();         // ES: ZeroCharge; MS: PMC
        var terminal = problem.Terminals.Select(_ => new List<int>()).ToList();
        var index = problem.Terminals.Select((t, k) => (t.Name, k)).ToDictionary(x => x.Name, x => x.k, StringComparer.Ordinal);
        foreach (var g in groups)
        {
            switch (g.Kind)
            {
                case Em3dGroupKind.Face when g.Boundary == Em3dBoundaryKind.Pec: ground.Add(g.Attribute); break;
                case Em3dGroupKind.Face:                                          natural.Add(g.Attribute); break;
                // brief-em3d-49 — a conducting face in no terminal is at the reference, as a PEC air-box face is.
                case Em3dGroupKind.FaceBoundary:                                  ground.Add(g.Attribute); break;
                case Em3dGroupKind.Conductor or Em3dGroupKind.Sheet:
                    if (es && g.Terminal is { Length: > 0 } t) terminal[index[t]].Add(g.Attribute);
                    else ground.Add(g.Attribute);       // ES: the ground's conductors; MS: every conductor
                    break;
            }
        }

        w.WriteStartObject("Boundaries");
        if (ground.Count > 0)
        {
            w.WriteStartObject(es ? "Ground" : "PEC");
            Attributes(w, ground);
            w.WriteEndObject();
        }
        if (natural.Count > 0)
        {
            w.WriteStartObject(es ? "ZeroCharge" : "PMC");
            Attributes(w, natural);
            w.WriteEndObject();
        }
        if (es)
        {
            // One terminal per matrix row, indexed 1..N in the setup's order: terminal-C.csv's columns.
            w.WriteStartArray("Terminal");
            for (int k = 0; k < problem.Terminals.Count; k++)
            {
                w.WriteStartObject();
                w.WriteNumber("Index", k + 1);
                Attributes(w, terminal[k]);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else
        {
            // R-em3d22-4a — each terminal's current enters through its source port's sheet: Palace drives
            // one ampere across it, in the port's direction, one terminal at a time.
            w.WriteStartArray("SurfaceCurrent");
            for (int k = 0; k < problem.Terminals.Count; k++)
            {
                var port = problem.Ports.Single(p => p.Name == problem.Terminals[k].SourcePort);
                var sheet = groups.Single(g => g.Kind == Em3dGroupKind.Port && g.PortNumber == port.Number);
                w.WriteStartObject();
                w.WriteNumber("Index", k + 1);
                Attributes(w, [sheet.Attribute]);
                WriteDirection(w, port);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();

        w.WriteStartObject("Solver");
        w.WriteNumber("Order", settings.ElementOrder);
        WriteDevice(w, device);
        w.WriteStartObject(es ? "Electrostatic" : "Magnetostatic");
        if (SavesFields(settings)) w.WriteNumber("Save", problem.Terminals.Count);     // R-em3d29-1a: every terminal
        w.WriteEndObject();
        // Palace's own choice of solver for each problem (CG, with AMG or AMS). The magnetostatic
        // tolerance is looser, and measured: curl-curl is singular, and a coaxial source's 1/r current
        // is divergence-free only to quadrature accuracy, so on the coax gate CG reached a relative
        // residual of 1.6e-5 and then DIVERGED (to 1e8) at a tighter tolerance. At 1e-4 it stops before
        // that, 0.06 % from the closed form (src/Design/RESOLVED.md §brief-em3d-22).
        w.WriteStartObject("Linear");
        w.WriteNumber("Tol", es ? 1e-8 : 1e-4);
        w.WriteNumber("MaxIts", 400);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>A port's direction: +R/-R for a coaxial one, +X… for an axis, else the vector.</summary>
    /// <summary>
    /// brief-em3d-136 R-em3d136-1c — <c>Solver.Device</c>, the one key a GPU run changes. <b>Deliberately no
    /// <c>PartialAssemblyOrder</c> and no <c>Backend</c>.</b> Palace's GPU guidance asks for partial assembly, and
    /// 0.18.1 already uses it at every element order not below <c>PartialAssemblyOrder</c>, whose default is 1
    /// (<c>configfile.hpp</c>, <c>fem/bilinearform.cpp</c>) — so every order circuitRF writes (1 and 2) is already
    /// partially assembled. <c>Backend</c> defaults to the right one for the device. Adding either would change
    /// nothing at best and pin a choice Palace makes better at worst.
    /// </summary>
    private static void WriteDevice(Utf8JsonWriter w, PalaceDevice device) => w.WriteString("Device", device.ConfigValue());

    private static void WriteDirection(Utf8JsonWriter w, Em3dPort p)
    {
        if (p.Annulus is { } ring) w.WriteString("Direction", ring.Outward ? "+R" : "-R");
        else if (AxisDirection(p.Direction) is { } axis) w.WriteString("Direction", axis);
        else
        {
            w.WriteStartArray("Direction");
            w.WriteNumberValue(p.Direction.X);
            w.WriteNumberValue(p.Direction.Y);
            w.WriteNumberValue(p.Direction.Z);
            w.WriteEndArray();
        }
    }

    /// <summary>A wave port's voltage path with each end moved in by 1e-9 of its length. Its ends lie on the port surface's
    /// boundary, where metal starts, and Palace looks up each quadrature point on the surface: whether a point exactly on that
    /// boundary is found depends on how the mesh is partitioned, and when it is not found Palace aborts (TFR-V, 10 ranks on one
    /// mesh and not on 4). The integral moves by the same 1e-9, which no S-parameter shows.</summary>
    private static Point3[] PulledInside(Em3dSegment v)
    {
        const double fraction = 1e-9;
        double dx = fraction * (v.To.X - v.From.X), dy = fraction * (v.To.Y - v.From.Y), dz = fraction * (v.To.Z - v.From.Z);
        return [new Point3(v.From.X + dx, v.From.Y + dy, v.From.Z + dz), new Point3(v.To.X - dx, v.To.Y - dy, v.To.Z - dz)];
    }

    private static void Attributes(Utf8JsonWriter w, IEnumerable<int> attributes)
    {
        w.WriteStartArray("Attributes");
        foreach (int a in attributes) w.WriteNumberValue(a);
        w.WriteEndArray();
    }

    /// <summary>"+Z" and so on for an axis-aligned unit vector; null for any other.</summary>
    private static string? AxisDirection(Point3 d) => d switch
    {
        { X: 1, Y: 0, Z: 0 }  => "+X",
        { X: -1, Y: 0, Z: 0 } => "-X",
        { X: 0, Y: 1, Z: 0 }  => "+Y",
        { X: 0, Y: -1, Z: 0 } => "-Y",
        { X: 0, Y: 0, Z: 1 }  => "+Z",
        { X: 0, Y: 0, Z: -1 } => "-Z",
        _ => null,
    };

    private static string Ohms(Complex z)
        => $"{GmshGeoWriter.Num(z.Real)}{(z.Imaginary < 0 ? "-" : "+")}j{GmshGeoWriter.Num(Math.Abs(z.Imaginary))} Ohm";
}
