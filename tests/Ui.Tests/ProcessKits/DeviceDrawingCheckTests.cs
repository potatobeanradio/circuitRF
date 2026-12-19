// A device whose Layout names a generator its kit does not offer draws nothing. DeviceDrawingCheck asks the kit's own script,
// and calls nothing missing on the account of a kit it was not allowed to ask.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.PCells.Wire;
using CircuitRF.Diagnostics;
using CircuitRF.Ui.Tests.Layout.PCells;

namespace CircuitRF.Ui.Tests.ProcessKits;

[Collection(PCellResolverCollection.Name)]
public sealed class DeviceDrawingCheckTests : IDisposable
{
    private readonly string _kit = Directory.CreateTempSubdirectory("crf-drawing-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_kit, recursive: true); } catch { /* a temp folder */ }
    }

    private DeviceDrawingResult Run(PCellTrustDecision trust, string script = Script)
    {
        File.WriteAllText(Path.Combine(_kit, PCellGeneratorManifest.FileName), """{ "entry": "draw.py" }""");
        File.WriteAllText(Path.Combine(_kit, "draw.py"), script);
        var tech = new Technology
        {
            Devices =
            [
                new() { Name = "Drawn", Kind = "Fet", Layout = "INVENTED_FET" },
                new() { Name = "BuiltIn", Kind = "Fet", Layout = "FET" },
                new() { Name = "Undrawn", Kind = "Passive" },
                new() { Name = "Lost", Kind = "SwitchFet", Layout = "INVENTED_SWITCH" },
            ],
            PartLayouts = new() { ["TFR"] = "INVENTED_FILM" },
        };
        return DeviceDrawingCheck.Run(tech, Path.Combine(_kit, "invented.ctech"), _ => trust);
    }

    private const string Script = """
        from circuitrf_pcell import Layer, Rect, Result, generator, run

        @generator("INVENTED_FET", [])
        def fet(params, tech):
            return Result(shapes=[Rect(Layer(1, 0), 0, 0, 10, 10)], pins=[])

        if __name__ == "__main__":
            run()
        """;

    [PythonFact]
    public void AGeneratorTheKitDoesNotOffer_IsFlagged_AndOnlyThat()
    {
        var found = Run(PCellTrustDecision.Allowed).Problems;
        Assert.Equal([(TechValidation.Ids.DeviceLayoutMissing, DiagnosticSeverity.Error), (TechValidation.Ids.PartLayoutMissing, DiagnosticSeverity.Warning)],
                     found.Select(p => (p.Id!, p.Severity)));
        Assert.Contains("Devices[Lost]", found[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AKitNotAllowedToRun_IsNamed_AndNothingIsCalledMissing()
    {
        var result = Run(PCellTrustDecision.Unknown);
        var p = Assert.Single(result.Problems);
        Assert.Equal((TechValidation.Ids.DeviceLayoutUnchecked, DiagnosticSeverity.Info), (p.Id!, p.Severity));
        Assert.Single(result.KitsNotAllowed);
    }

    [PythonFact]
    public void AKitWhoseScriptFails_IsAWarning_NotAMissingDevice()
    {
        var p = Assert.Single(Run(PCellTrustDecision.Allowed, "raise SystemExit('broken')").Problems);
        Assert.Equal((TechValidation.Ids.DeviceLayoutUnchecked, DiagnosticSeverity.Warning), (p.Id!, p.Severity));
    }
}
