// What differs between the Palace versions circuitRF runs, in one place (src/Design/Em3d/RESOLVED.md §Palace 0.20.0). It is read
// off the configuration schema version the program prints, never off its release: an untested or a development build states
// its schema too, and a program too old to state one is before every change here.
//
//   schema 4-0-0 (0.19)  a metal sheet inside the model is no longer split into two faces unless its boundary says "Crack": true.
//                        Uncracked, a sheet carries both faces' admittance on one field, which halves the loss of a current
//                        that flows on one side only. circuitRF's sheets are metal thicker than a skin depth, so it asks for
//                        the split, which is what 0.18 always did. An older schema refuses the key.
//   schema 6-0-0 (0.20)  a port is driven with 1 W time-averaged, not with 1 W on peak phasors (0.5 W, PalaceDrive), so fields
//                        and port voltages are √2 larger; energy densities and the Poynting vector are written as time
//                        averages, where they were products of the peak phasors (twice that). S and Z do not change.
//                        A wave port's modal amplitudes come from the unconjugated reaction, not from the power, so that a
//                        lossy mode's S is reciprocal; a terminal conversion pairs current with voltage the same way.
//
// A saved field outlives the Palace that wrote it, so a run records its own conventions beside its results. A run folder with
// no record is from before this file existed, and so from 0.18.

using System.Globalization;
using System.Text.Json;

namespace CircuitRF.Design.Em3d;

/// <summary>How one Palace reads its configuration and writes its fields.</summary>
/// <param name="CrackKey">Whether a conductor boundary says <c>"Crack": true</c>.</param>
/// <param name="TimeAveraged">Whether ports are driven at 1 W time-averaged, and energies and powers are time averages.</param>
public sealed record PalaceConventions(bool CrackKey, bool TimeAveraged)
{
    /// <summary>0.18's, which every run folder without a record was solved with.</summary>
    public static PalaceConventions Legacy { get; } = new(false, false);

    /// <summary>The file a run keeps its conventions in, in its run directory.</summary>
    public const string FileName = "palace-conventions.json";

    /// <summary>What a Palace that prints schema version <paramref name="schema"/> (<c>6-0-0</c>) does.</summary>
    public static PalaceConventions Of(string? schema)
        => schema is not null && int.TryParse(schema.Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            ? new(major >= 4, major >= 6)
            : Legacy;

    /// <summary>Whether a wave port's modal amplitudes are paired by the unconjugated reaction
    /// (<see cref="CircuitRF.Engine.Em3d.ModalTerminalTransform.Solve"/>); the same schema brought it.</summary>
    public bool ReactionPairing => TimeAveraged;

    /// <summary>What multiplies a field strength or a port voltage of a driven run to put it at
    /// <see cref="PalaceDrive.IncidentPowerW"/>.</summary>
    public double DrivenAmplitudeScale => TimeAveraged ? Math.Sqrt(PalaceDrive.IncidentPowerW) : 1;

    /// <summary>What multiplies an eigenmode's energy density or Poynting vector so that it is the product of the peak fields
    /// shown beside it, as 0.18 wrote it. A driven run's needs nothing: halving the power and doubling the average cancel.</summary>
    public double ModePowerScale => TimeAveraged ? 2 : 1;

    /// <summary>Records the conventions of the Palace about to solve in <paramref name="runDir"/>.</summary>
    public void Write(string runDir, SolverInstallation palace)
        => File.WriteAllText(Path.Combine(runDir, FileName), JsonSerializer.Serialize(
               new Record(palace.DescribeVersion(), CrackKey, TimeAveraged), new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>The conventions <paramref name="runDir"/>'s run was solved with.</summary>
    public static PalaceConventions ReadIn(string runDir)
    {
        try
        {
            string path = Path.Combine(runDir, FileName);
            return File.Exists(path) && JsonSerializer.Deserialize<Record>(File.ReadAllText(path)) is { } r
                ? new(r.CrackKey, r.TimeAveraged) : Legacy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return Legacy; }
    }

    private sealed record Record(string Palace, bool CrackKey, bool TimeAveraged);
}
