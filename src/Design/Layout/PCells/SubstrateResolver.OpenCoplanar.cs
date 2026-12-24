namespace CircuitRF.Design.Layout.PCells;

public static partial class SubstrateResolver
{
    /// <summary>
    /// The board of a coplanar line with no plane: every dielectric below the signal conductor, or above it when it is the
    /// bottom one, thickness-weighted. A plane among them is SAID and not refused: the technology lists the conductors a board
    /// has, not where this line's copper is cleared. <see cref="ResolvedSubstrate.GroundConductorName"/> is empty.
    /// </summary>
    public static (ResolvedSubstrate? Substrate, SubstrateResolutionFailure? Failure, IReadOnlyList<string> Warnings) ResolveOpenCoplanar(
        Technology? technology, string? signalLayerName)
    {
        var warn = new List<string>();
        if (technology is null) return (null, new SubstrateResolutionFailure("no technology resolved for this document"), warn);
        var signal = FindSignalConductor(technology, signalLayerName, warn);
        if (signal is null)
            return (null, new SubstrateResolutionFailure($"technology '{technology.Name}' stackup has no conductor layer"), warn);

        var layers = technology.Stackup.Layers;
        int at = layers.IndexOf(signal);
        static bool Board(StackupLayer l) => l.Kind == StackupKind.Dielectric && l.ThicknessDbu > 0;
        var side = layers.Skip(at + 1).ToList();
        if (!side.Any(Board)) side = layers.Take(at).ToList();
        var board = side.Where(Board).ToList();
        if (board.Count == 0)
            return (null, new SubstrateResolutionFailure($"technology '{technology.Name}' has no dielectric beside '{signal.Name}'"), warn);

        long h = board.Sum(l => l.ThicknessDbu);
        double er = board.Sum(l => l.Epsr * l.ThicknessDbu) / h, tanD = board.Sum(l => l.TanD * l.ThicknessDbu) / h;
        if (!(er >= 1))
            return (null, new SubstrateResolutionFailure(
                $"the dielectric beside '{signal.Name}' in technology '{technology.Name}' has a relative permittivity of {er:G4}; er is >= 1. " +
                "Set it on the technology editor's Stackup tab"), warn);

        if (side.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.IsGroundReference) is { } plane)
            warn.Add($"CPW has no plane under it: keep '{plane.Name}' clear along the line, or use CPWG");
        double sigma = board.Max(l => l.SigmaSm);
        if (ClosedFormConductionWarning(sigma, board) is { } conduction) warn.Add(conduction);

        return (new ResolvedSubstrate(
            SignalLayer: signal.DrawingLayers.Count > 0 ? signal.DrawingLayers[0] : new LayerKey(1, 0),
            SignalConductorName: signal.Name, GroundConductorName: "",
            HeightMeters: DbuToMeters(h, FallbackDbuPerMicron), RelativePermittivity: er,
            ThicknessMeters: DbuToMeters(signal.ThicknessDbu, FallbackDbuPerMicron), ConductivitySPerM: signal.SigmaSm,
            LossTangent: tanD, IsStripline: false, RoughnessRmsMeters: signal.RoughnessRmsM ?? 0.0, DielectricSigmaSPerM: sigma), null, warn);
    }
}
