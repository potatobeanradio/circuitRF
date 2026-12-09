namespace CircuitRF.Core.Devices.External;

/// <summary>
/// Produces a device provider from a <see cref="DeviceWorkerManifest.FileName"/> that sits INSIDE a model
/// folder, beside the part that uses it.
///
/// <para><b>Why this exists beside the kit resolver.</b> That one serves kits a workspace imported, from
/// the settings the workspace recorded for them. A model library's part is not imported that way: it is
/// placed from a library the workspace references, and its netlist runs as written. A part whose netlist
/// holds an <c>ExtDevice</c> — a compiled model evaluated by a worker — therefore needs its manifest to
/// travel with it, exactly as every other file a model uses does, and needs a way to be found from
/// wherever the library sits.</para>
///
/// <para><b>The provider name carries the manifest's path</b> (<c>Manifest|/abs/device-provider.json</c>),
/// for the reason <see cref="VerilogAFileResolver"/> gives: the registry keys providers by name, so two
/// model folders that both call their provider by the same short name still get a worker each, and every
/// instance of one part shares one. The model's netlist keeps the short name; the extraction substitutes
/// this one (<c>NetExtractor</c>), so a netlist never holds a machine's path.</para>
///
/// <para><b>Built in</b>, for the reason <see cref="VerilogAFileResolver"/> is: it belongs to no
/// workspace and must survive <c>ClearResolvers</c>. Starting the worker goes through the kit resolver's
/// own launch path, so choosing the entry for this machine, resolving a bare command to the helper
/// circuitRF ships, and resolving arguments against the manifest's folder cannot differ by where the
/// manifest came from. The worker policy is enforced where every worker starts.</para>
/// </summary>
public sealed class ModelFolderProviderResolver : IExternalProviderResolver
{
    /// <summary>Marks a provider name as "the manifest at the path after the separator".</summary>
    public const string Prefix = "Manifest|";

    /// <summary>The provider name an instance asks for to be served by the manifest at <paramref name="manifestPath"/>.</summary>
    public static string ProviderNameFor(string manifestPath) => Prefix + Path.GetFullPath(manifestPath);

    /// <summary>The manifest a composed provider name refers to, or null for any other name.</summary>
    public static string? ManifestIn(string providerName)
        => providerName.StartsWith(Prefix, StringComparison.Ordinal) ? providerName[Prefix.Length..] : null;

    /// <summary>
    /// The manifest a model folder carries, or null when it carries none. Read for its provider name, which is
    /// what the folder's own netlist calls it by.
    /// </summary>
    public static DeviceWorkerManifest? InFolder(string modelDir, out string manifestPath)
    {
        manifestPath = Path.Combine(modelDir, DeviceWorkerManifest.FileName);
        return File.Exists(manifestPath) ? DeviceWorkerManifest.TryRead(manifestPath, out _) : null;
    }

    private readonly DeviceWorkerProviderResolver.Launcher? _launch;

    /// <param name="launcher">How to start a worker; the default runs it as a child process. Overridable so a
    /// test can check the command and arguments the manifest resolves to without starting one.</param>
    public ModelFolderProviderResolver(DeviceWorkerProviderResolver.Launcher? launcher = null) => _launch = launcher;

    public string Describe => "a device-provider manifest inside a model folder";

    public IExternalDeviceProvider? Resolve(string name)
    {
        if (ManifestIn(name) is not { Length: > 0 } path) return null;

        // A refusal, not null: the name IS a path, so the useful message is about that file.
        if (!File.Exists(path))
            throw new ExternalDeviceException(
                $"The model's worker description '{path}' does not exist; the model folder it belongs to is incomplete.");

        var manifest = DeviceWorkerManifest.TryRead(path, out string? problem)
            ?? throw new ExternalDeviceException(
                $"The model's worker description '{path}' could not be used: {problem}");

        return DeviceWorkerProviderResolver.LaunchFor(name, manifest, _launch);
    }
}
