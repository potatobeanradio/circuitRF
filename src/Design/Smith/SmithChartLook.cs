// The Smith chart's LOOK — which grid families, how dense, the rim rings, the rulers under the chart and
// how far out the chart reaches (docs/design/smith-chart.md §5.4a). One record, shared by a Data Display
// Smith plot (Plot.SmithLook, saved in the .cdd) and the Smith Chart tool (SmithChartSettings.Look, saved
// in the .csmith), so a chart looks the same wherever it is drawn. Framework-free; CircuitRF.Render's
// SmithChartPaper draws it.

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CircuitRF.Design.Smith;

/// <summary>Which grid families a Smith chart draws: impedance, admittance, or both.</summary>
public enum SmithGridFamily
{
    Z,
    Y,
    ZY,
}

/// <summary>
/// How dense the grid is. <b><see cref="Normal"/> is the grid every chart drew before this existed</b>
/// and is the default; <see cref="Auto"/> picks one of the other four from how large the unit disc is
/// drawn, so zooming in brings in finer lines.
/// </summary>
public enum SmithGridDensity
{
    Normal,
    Auto,
    Coarse,
    Fine,
    Paper,
}

/// <summary>
/// Everything about how a Smith chart is drawn that is not the data on it. <b>Immutable, and replaced
/// whole</b>: a frame recorded on one thread and drawn on another reads the instance it was handed.
/// </summary>
/// <remarks>
/// <b>Stored only when it is not the default</b> (<see cref="ForFile"/>), so a document written before
/// it existed is read and re-saved byte for byte. The ZY grid is the one exception to "one place": it
/// was already saved as the older admittance-grid flag (<c>SmithAdmittanceGrid</c> in a <c>.cdd</c>,
/// <c>ShowAdmittanceGrid</c> in a <c>.csmith</c>), and it stays there.
/// </remarks>
public sealed record SmithChartLook
{
    /// <summary>The look every chart had before this record existed.</summary>
    public static SmithChartLook Default { get; } = new();

    /// <summary>The outer |Γ| a compressed chart may be set to: the ordinary chart, and the two
    /// conventional compressed ones (3.16 is √10, a 10 dB reflection gain at the rim).</summary>
    public static IReadOnlyList<double> OuterGammaChoices { get; } = [1.0, 2.0, 3.16];

    /// <summary>The largest outer |Γ| a file may ask for; past it the unit disc is a dot.</summary>
    public const double MaxOuterGamma = 10.0;

    // Each field is written only when it is not its own default, so a stored look says what was changed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SmithGridFamily  Grid    { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SmithGridDensity Density { get; init; }

    /// <summary>The rim ring of wavelengths toward the generator.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RingTowardGenerator { get; init; }

    /// <summary>The rim ring of wavelengths toward the load.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RingTowardLoad { get; init; }

    /// <summary>The rim ring of the angle of Γ, in degrees.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RingAngle { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RulerVswr         { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RulerReturnLoss   { get; init; }

    /// <summary>The |Γ| ruler.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RulerGamma        { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RulerMismatchLoss { get; init; }

    /// <summary>
    /// The |Γ| of the chart's rim: 1 is the ordinary chart, more is a COMPRESSED chart that shows the
    /// negative-resistance region outside the unit circle. It sets the chart's fitted window, so it does
    /// not depend on the zoom.
    /// </summary>
    public double OuterGamma { get; init; } = 1.0;

    /// <summary>How many rim rings are on.</summary>
    [JsonIgnore]
    public int RingCount => (RingAngle ? 1 : 0) + (RingTowardGenerator ? 1 : 0) + (RingTowardLoad ? 1 : 0);

    /// <summary>How many ruler scales are on.</summary>
    [JsonIgnore]
    public int RulerCount => (RulerVswr ? 1 : 0) + (RulerReturnLoss ? 1 : 0) + (RulerGamma ? 1 : 0)
                           + (RulerMismatchLoss ? 1 : 0);

    /// <summary>
    /// The look as a document stores it, or null for "the default, write nothing". ZY is written as the
    /// older admittance-grid flag beside it, never here — see the type's remarks.
    /// </summary>
    public SmithChartLook? ForFile()
    {
        var stored = Grid == SmithGridFamily.ZY ? this with { Grid = SmithGridFamily.Z } : this;
        return stored == Default ? null : stored;
    }

    /// <summary>
    /// The look a document's two fields describe: <paramref name="stored"/> (null when the file has none)
    /// and the older admittance-grid flag. An outer |Γ| a file cannot mean is read as 1, and a grid or a
    /// density this build has no name for (a number the reader accepts) as the default.
    /// </summary>
    public static SmithChartLook FromFile(SmithChartLook? stored, bool admittanceGrid)
    {
        var look = stored ?? Default;
        if (!Enum.IsDefined(look.Grid))    look = look with { Grid = Default.Grid };
        if (!Enum.IsDefined(look.Density)) look = look with { Density = Default.Density };
        if (admittanceGrid && look.Grid == SmithGridFamily.Z) look = look with { Grid = SmithGridFamily.ZY };
        if (!(look.OuterGamma >= 1.0 && look.OuterGamma <= MaxOuterGamma)) look = look with { OuterGamma = 1.0 };
        return look;
    }

    /// <summary>The look with the admittance grid switched on or off, the older flag's meaning: on adds
    /// the Y family to a Z chart, off leaves the Z chart alone.</summary>
    public SmithChartLook WithAdmittanceGrid(bool on)
        => on == (Grid != SmithGridFamily.Z) ? this
         : this with { Grid = on ? SmithGridFamily.ZY : SmithGridFamily.Z };
}
