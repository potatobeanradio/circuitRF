using CircuitRF.Design.Layout.PCells.Wire;
using CircuitRF.Design.PCellDesigner;
using CircuitRF.Design.Workspace;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Layout.PCells;

/// <summary>What <see cref="DeviceDrawingCheck.Run"/> found, and the kits it was not allowed to ask.</summary>
public sealed record DeviceDrawingResult(IReadOnlyList<TechProblem> Problems, IReadOnlyList<KitNotAllowed> KitsNotAllowed);

/// <summary>
/// Whether every generator a technology's <see cref="Technology.Devices"/> and <see cref="Technology.PartLayouts"/> name exists.
/// A device naming one that does not is skipped by Update Layout, one placed part at a time; this finds it from the technology.
///
/// <para>Not part of <see cref="TechValidation"/>, which reads the technology alone and runs on every edit: only a kit's own
/// script can say which generators it offers, so this starts the script, under the same trust as any other run.</para>
/// </summary>
public static class DeviceDrawingCheck
{
    /// <param name="ctechPath">The technology's file: the kit beside or above it is asked first, then its workspace.</param>
    /// <param name="trust">Whether a kit's scripts may run. A kit that may not is listed in the result, never started.</param>
    /// <param name="moduleInterpreter">As <see cref="PCellWorkerResolver"/> takes it.</param>
    public static DeviceDrawingResult Run(Technology tech, string ctechPath, Func<string, PCellTrustDecision> trust,
                                          Func<string, string?>? moduleInterpreter = null)
    {
        var missing = (tech.Devices ?? []).Select(d => (Where: $"Devices[{d.Name}]", Id: d.Layout, IsDevice: true))
            .Concat((tech.PartLayouts ?? []).Select(p => (Where: $"PartLayouts[{p.Key}]", Id: (string?)p.Value, IsDevice: false)))
            .Where(u => !string.IsNullOrWhiteSpace(u.Id) && !PCellRegistry.TryGet(u.Id!, out _))
            .Select(u => (u.Where, Id: u.Id!, u.IsDevice)).ToList();

        var problems = new List<TechProblem>();
        var notAllowed = new List<KitNotAllowed>();
        var notStarted = new List<string>();
        foreach (string root in Roots(ctechPath))
        {
            if (missing.Count == 0) break;
            var reports = new List<string>();
            using var designed = DesignedPCellResolver.Register(root);
            using var kits = new PCellWorkerResolver(root, report: reports.Add, trust: trust, moduleInterpreter: moduleInterpreter)
            {
                Recorded = GeneratedCellsRun.RecordedInterpreter(root),
            };
            var offered = kits.KnownGeneratorIds;
            missing.RemoveAll(u => offered.Contains(u.Id) || PCellRegistry.TryGet(u.Id, out _));

            var answered = kits.KitDirectoryByGeneratorId.Values.ToHashSet(StringComparer.Ordinal);
            foreach (var kit in kits.Kits)
                if (trust(kit.TrustKey) is var decision && decision != PCellTrustDecision.Allowed)
                {
                    var refused = new KitNotAllowed(PCellTrustStore.Normalize(kit.TrustKey), decision);
                    if (!notAllowed.Contains(refused)) notAllowed.Add(refused);
                }
                else if (!answered.Contains(kit.Directory))
                    notStarted.AddRange(reports.Where(r => !r.StartsWith("Using Python", StringComparison.Ordinal))
                                               .DefaultIfEmpty($"The kit '{kit.Directory}' offered no generators."));
        }

        if (missing.Count == 0) return new([], []);

        // A kit that was not asked may offer any of them, so nothing is called missing on its account.
        if (notAllowed.Count > 0 || notStarted.Count > 0)
        {
            string why = notStarted.Count > 0 ? string.Join(" ", notStarted.Distinct()) : "The kit that may offer them was not allowed to run.";
            problems.Add(new(TechProblemArea.Stackup,
                $"Not checked, whether these generators exist: {string.Join(", ", missing.Select(u => $"\"{u.Id}\"").Distinct())}. {why}",
                Id: TechValidation.Ids.DeviceLayoutUnchecked,
                Severity: notStarted.Count > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info));
            return new(problems, notAllowed);
        }

        foreach (var (where, id, isDevice) in missing)
            problems.Add(isDevice
                ? new(TechProblemArea.Stackup, $"{where}: no kit here offers its Layout \"{id}\", so Update Layout draws nothing for it.",
                      Id: TechValidation.Ids.DeviceLayoutMissing, Severity: DiagnosticSeverity.Error)
                : new(TechProblemArea.Stackup, $"{where}: no kit here offers \"{id}\", so the part is drawn with its own generator.",
                      Id: TechValidation.Ids.PartLayoutMissing, Severity: DiagnosticSeverity.Warning));
        return new(problems, []);
    }

    /// <summary>The folder of the nearest generator manifest at or above the technology, no higher than its workspace, then the
    /// workspace; else the technology's own folder.</summary>
    private static IEnumerable<string> Roots(string ctechPath)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(ctechPath))!;
        string? workspace = Path.GetDirectoryName(WorkspaceRootFinder.FindAncestorCws(folder));
        string? kit = null;
        for (string? dir = folder; dir is not null && kit is null; dir = dir == workspace ? null : Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, PCellGeneratorManifest.FileName))) kit = dir;

        if (kit is not null) yield return kit;
        if (workspace is not null && workspace != kit) yield return workspace;
        if (kit is null && workspace is null) yield return folder;
    }
}
