namespace CircuitRF.Design.Interchange.Abl;

/// <summary>
/// The strings an ABL file holds that are data of the format rather than words of circuitRF's (R-abl-35). They are
/// written as real files have them, matched nowhere by the reader except where a part's library is compared, and never
/// shown: no message, menu or page repeats one.
/// </summary>
internal static class AblFixedStrings
{
    public const string RootElement = "ABLRoot";
    public const string Prefix = "abl";
    public const string NamespaceUri = "http://keysight.com/eesof/abl";
    public const string Version = "1.13";

    /// <summary>What the standard part libraries' names begin with. A cell of any other library is somebody's own part,
    /// whatever its name is.</summary>
    public const string StandardLibraryPrefix = "ads_";

    public const string LumpedLibrary = "ads_rflib";
    public const string SimulationLibrary = "ads_simulation";

    /// <summary>The layer and purpose a schematic wire is drawn on.</summary>
    public const string WireLayer = "228", WirePurpose = "-1";
}
