// Which interchange format a file holds — by its extension where that is telling, and by its CONTENT where
// it is not (a Gerber or an Excellon file is named however the toolchain that wrote it liked).
//
// ONE RULE, two callers: `circuitrf convert` infers its source format from it, and the GUI's File ▸ Open File…
// decides which import a file goes to. A second copy in either would let a file the CLI converts be
// "not recognised" by the application, or the other way round.

using CircuitRF.Design.Interchange.Abl;
using CircuitRF.Design.ThreeD.Step;

namespace CircuitRF.Design.Layout.Interchange;

/// <summary>An interchange format circuitRF reads.</summary>
public enum InterchangeFormat { Clay, Gdsii, Oasis, Dxf, Gerber, Board, Step, Ipc2581, Abl }

public static class InterchangeDetect
{
    /// <summary>
    /// The format <paramref name="path"/> holds, or null when it is none circuitRF reads. A FOLDER is a Gerber
    /// file set. Content is read only when the extension says nothing.
    /// </summary>
    public static InterchangeFormat? Detect(string path)
    {
        if (Directory.Exists(path)) return InterchangeFormat.Gerber;
        if (ByExtension(path) is { } byExt) return byExt;

        // A STEP file says so on its first line (ISO 10303-21's header).
        if (StepImport.LooksLikeStep(path)) return InterchangeFormat.Step;
        // An OASIS file says so in its first 13 bytes; nothing else begins that way.
        if (StreamInterchange.LooksLikeOasis(path)) return InterchangeFormat.Oasis;
        // By its root element, whatever the file is called. Before the Gerber classifier, which reads text.
        if (Ipc2581Reader.LooksLikeIpc2581(path)) return InterchangeFormat.Ipc2581;
        if (AblReader.LooksLikeAbl(path)) return InterchangeFormat.Abl;
        try
        {
            var kind = GerberFileClassifier.Classify(path).Kind;
            if (kind is GerberFileKind.Artwork or GerberFileKind.Drill or GerberFileKind.JobFile) return InterchangeFormat.Gerber;
        }
        catch (IOException) { /* cannot tell */ }
        return null;
    }

    /// <summary>The format the extension alone names, or null.</summary>
    public static InterchangeFormat? ByExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".clay" => InterchangeFormat.Clay,
        ".gds" or ".gdsii" or ".gds2" => InterchangeFormat.Gdsii,
        ".oas" or ".oasis" => InterchangeFormat.Oasis,
        ".dxf" => InterchangeFormat.Dxf,
        ".kicad_pcb" => InterchangeFormat.Board,
        ".cvg" => InterchangeFormat.Ipc2581,
        ".step" or ".stp" => InterchangeFormat.Step,
        _ => null,
    };
}
