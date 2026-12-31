namespace CircuitRF.PaDesign;

/// <summary>The type of amplifier a design is: the number and the roles of its signal paths follow from it (<see cref="PaPath.Of"/>).</summary>
public enum AmplifierType { SinglePath, Doherty }

/// <summary>
/// One signal path of an amplifier, from its input match to where its output leaves it. The steps, the placement and the report loop over a design's
/// paths and take every name from here, so a design with one path has no name, cell or row of another.
/// </summary>
/// <param name="Index">Its place in the design's paths, and in every list that has one entry a path.</param>
/// <param name="Id">What its device is called in tables, messages and wire arrays: <c>main</c>, <c>peaking</c>, <c>final</c>.</param>
/// <param name="Tag">Its cells' suffix, after an underscore.</param>
/// <param name="Letter">Its nodes' and parts' suffix.</param>
/// <param name="Param">What its own settings' names start with (<see cref="Of"/> and <see cref="Own"/>).</param>
public sealed record PaPath(int Index, string Id, string Tag, string Letter, string Param)
{
    public static readonly IReadOnlyList<PaPath> DohertyPaths = [new(0, "main", "main", "m", "main"), new(1, "peaking", "peak", "p", "peak")];
    /// <summary>One path, called by its stage.</summary>
    public static readonly IReadOnlyList<PaPath> SinglePath = [new(0, "final", "final", "f", "final")];

    public static IReadOnlyList<PaPath> Of(AmplifierType type) => type == AmplifierType.Doherty ? DohertyPaths : SinglePath;
    /// <summary>The paths of a design by how many final devices it has.</summary>
    public static IReadOnlyList<PaPath> Of(int devices) => Of(devices == 1 ? AmplifierType.SinglePath : AmplifierType.Doherty);

    /// <summary>Its name as a title or a row starts with it.</summary>
    public string Label => char.ToUpperInvariant(Id[0]) + Id[1..];
    /// <summary>The same letter in capitals.</summary>
    public string Upper => Letter.ToUpperInvariant();
    /// <summary>A setting named after the path first: <c>mainVgs</c>.</summary>
    public string Own(string setting) => Param + setting;
    /// <summary>A setting named after the path last: <c>biasMain</c>.</summary>
    public string With(string setting) => setting + char.ToUpperInvariant(Param[0]) + Param[1..];
}
