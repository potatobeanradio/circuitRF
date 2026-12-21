namespace CircuitRF.Design.Em3d.Install;

/// <summary>
/// One tool's row, as Settings ▸ Solvers shows it and <c>circuitrf solver list</c> prints it
/// (brief-em3d-24 R-em3d24-5a, R-em3d24-7): what discovery found, where and how, whether it is validated,
/// what its build can do, and whether the assistant offers to install it here. <b>Both call
/// <see cref="Of"/></b>, so the window and the terminal cannot disagree about a machine.
/// </summary>
/// <param name="Summary">The row's sentence — <see cref="SolverDiscovery.DescribeForSettings"/>.</param>
/// <param name="Capabilities">Each capability a run could ask, probed — empty when no program was found.</param>
/// <param name="Recipe">The recipe this machine would install, or null when it has none.</param>
/// <param name="OfferInstall">Whether <i>Install …</i> is offered — <see cref="SolverInstaller.OfferFor"/>'s rule.</param>
public sealed record SolverStatus(
    SolverTool Tool, string Name, SolverInstallation? Found, IReadOnlyList<string> Rejected, string Summary,
    IReadOnlyList<SolverCapabilityVerdict> Capabilities, SolverRecipe? Recipe, bool OfferInstall)
{
    /// <summary>What <i>Update to …</i> installs, offered in place of <i>Install …</i>, or null when no update is offered:
    /// <see cref="SolverInstaller.OffersUpdate"/>, for EMerge and Palace. Not always <see cref="Recipe"/>: a Palace in the Linux
    /// subsystem is updated by the Linux recipe, and Windows has none of its own.</summary>
    public SolverRecipe? Update { get; init; }

    /// <summary>True when the program found is one circuitRF installed — the only kind brief 25 may remove.</summary>
    public bool InstalledByCircuitRf => Found?.HowFound == SolverHowFound.Installed;

    /// <summary>brief-em3d-136 R-em3d136-4b — the GPU answer as one line (<c>GPU: 2 detected</c>, <c>GPU: not in this
    /// build</c>), or null when the GPU was not asked about.</summary>
    public string? GpuLine => Capabilities.FirstOrDefault(c => c.Capability == SolverCapability.Gpu) is not { } v ? null
        : v.Devices is { } n ? (n == 0 ? "GPU: none detected" : $"GPU: {n} detected")
        : v.Detail == SolverDiscovery.GpuNotBuiltDetail ? "GPU: not in this build"
        : $"GPU: not checked — {v.Detail}";

    /// <summary>Asks discovery about <paramref name="tool"/>. Starts short processes (a version question,
    /// and cached capability probes); call it off the UI thread.</summary>
    /// <param name="gpu">brief-em3d-136 R-em3d136-4b — also ask Palace whether it solves on a GPU. Only when the user
    /// chose GPU (Settings) or asked (<c>solver list --capability gpu</c>): a CPU user pays nothing.</param>
    public static SolverStatus Of(SolverTool tool, SolverDiscovery? discovery = null, bool gpu = false)
    {
        var d = discovery ?? SolverDiscovery.For(tool);
        var found = d.Find(out var rejected);
        var asked = SolverInstaller.CapabilitiesToCheck(tool).ToList();
        if (gpu && tool == SolverTool.Palace) asked.Add(SolverCapability.Gpu);
        var capabilities = found is not null
            ? asked.Select(c => d.Probe(found, c)).ToList()
            : [];
        var recipe = SolverRecipes.For(tool);
        // brief-em3d-26 — Palace on Windows has no recipe HERE; it installs into the Linux subsystem.
        bool offer = (recipe is not null || SolverInstallPlan.HasRoute(tool)) && SolverInstaller.WouldHelp(d, found);
        // With no Install … to offer, the row says where to build it from instead (Gmsh on Linux arm64).
        string summary = d.DescribeForSettings(found, rejected);
        // ngspice: any version runs, so one found needs no word on how to get another
        bool foundEnough = found is { Validated: true } || (tool == SolverTool.Ngspice && found is not null);
        if (recipe is null && !SolverInstallPlan.HasRoute(tool) && !foundEnough && SolverRecipes.ByHand(tool) is { } byHand)
            summary += " " + byHand;
        // brief VCK-1 R-vck1-4 — VACASK has no macOS build, so there circuitRF compiles it: the row says so, with what that cost when measured.
        if (tool == SolverTool.Vacask && found is null && recipe is { } built && SolverInstaller.BuildsFromSource(built))
            summary += " " + SolverInstaller.BuildsFromSourceSentence(built);
        // brief TRN-7 R-trn7-2 — an x64 build on arm64 Windows says that it runs under emulation.
        if (recipe?.EmulationNote is { } emulated && (found is null || found.HowFound == SolverHowFound.Installed))
            summary += " " + emulated;
        var update = tool is SolverTool.Emerge or SolverTool.Palace ? RecipeBeside(d, found, recipe) : null;
        return new SolverStatus(tool, d.Name, found, rejected, summary, capabilities, recipe, offer)
        {
            Update = SolverInstaller.OffersUpdate(d, found, update) ? update : null,
        };
    }

    /// <summary>The recipe that installs beside <paramref name="found"/>: this computer's, or Linux's when circuitRF installed it
    /// in a Linux subsystem distribution.</summary>
    private static SolverRecipe? RecipeBeside(SolverDiscovery d, SolverInstallation? found, SolverRecipe? here)
    {
        if (found is not { HowFound: SolverHowFound.Installed, Distribution: { } distribution }) return here;
        return d.Subsystem is { } wsl && new Wsl.WslSession(wsl, distribution).Architecture() is { } architecture
            ? SolverRecipes.For(d.Tool, null, RecipePlatform.Linux, architecture, SolverRecipes.All)
            : null;
    }
}
