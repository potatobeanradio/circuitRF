using System.Text.Json;
using System.Text.Json.Serialization;
using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Remote;

/// <summary>
/// brief-em3d-145 D1, D2 — another computer work can be sent to: what the user would type after <c>ssh</c>, and an optional name
/// to show instead. Port, key, jump host and user belong in the SSH configuration, so nothing else is asked.
/// </summary>
public sealed record RemoteHost(string Destination, string? Name = null)
{
    /// <summary>What is shown: the name, or the destination without the account.</summary>
    [JsonIgnore]
    public string Display => Name is { Length: > 0 } n ? n : Destination[(Destination.LastIndexOf('@') + 1)..];

    /// <summary>
    /// A typed host, or the sentence saying why it cannot be one. A destination beginning with <c>-</c> would be read by
    /// <c>ssh</c> as an option, and one with a space in it as a command.
    /// </summary>
    public static RemoteHost? Parse(string? destination, string? name, out string? refusal)
    {
        string d = destination?.Trim() ?? "", n = name?.Trim() ?? "";
        refusal = d.Length == 0 ? "Type what you would type after ssh: a host from your SSH configuration, or user@host."
                : d.StartsWith('-') ? $"'{d}' is not a host: it begins with '-', which ssh reads as an option."
                : d.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? $"'{d}' is not a host: type only what comes after ssh, without options or spaces."
                : RemoteSettings.IsLocal(d) || RemoteSettings.IsLocal(n) ? "'local' means this computer. Use another name for the host."
                : n.Any(char.IsControl) ? "A host's name is one line of text."
                : null;
        return refusal is null ? new RemoteHost(d, n.Length == 0 || n == d ? null : n) : null;
    }
}

/// <summary>The kinds of work that can be sent to a host, each with its own choice of where it runs.</summary>
public enum RemoteWork
{
    /// <summary>A 3D EM solve, whichever solver does it.</summary>
    Em3d,
}

/// <summary>
/// The saved hosts and where each kind of work runs. Per user, in the application's own state folder and never in a design: a
/// design travels to people who do not have that host, and a result does not depend on where it was computed. One file, read and
/// written here by the application and the command line alike.
/// </summary>
public sealed class RemoteSettings
{
    /// <summary>How the command line says "this computer".</summary>
    public const string Local = "local";

    public static bool IsLocal(string? host) => string.Equals(host?.Trim(), Local, StringComparison.OrdinalIgnoreCase);

    public List<RemoteHost> Hosts { get; set; } = [];

    /// <summary>The chosen host's destination for a kind of work; absent: this computer.</summary>
    public Dictionary<RemoteWork, string> RunOn { get; set; } = [];

    /// <summary>The hosts Test saw end a program when its login ended (R-em3d145-17).</summary>
    public HashSet<string> EndsAtLogout { get; set; } = [];

    public static string FilePath => Path.Combine(UserStateDirectory.Dir, "remote.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly Lock Gate = new();

    /// <summary>Raised after a change is written, on the thread that made it.</summary>
    public static event Action? Changed;

    /// <summary>What is saved. A file that cannot be read is no hosts, never an error: a run then stays on this computer.</summary>
    public static RemoteSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<RemoteSettings>(File.ReadAllText(FilePath), Json) is { } read)
            {
                // A file edited by hand is held to what Add… accepts.
                read.Hosts = [.. (read.Hosts ?? []).Select(h => RemoteHost.Parse(h?.Destination, h?.Name, out _)).OfType<RemoteHost>()
                                                   .DistinctBy(h => h.Destination)];
                read.RunOn ??= [];
                read.EndsAtLogout ??= [];
                return read;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return new();
    }

    public static void Update(Action<RemoteSettings> change)
    {
        lock (Gate)
        {
            var settings = Load();
            change(settings);
            Directory.CreateDirectory(UserStateDirectory.Dir);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Json));
        }
        Changed?.Invoke();
    }

    /// <summary>Where <paramref name="work"/> runs: a saved host, or null for this computer.</summary>
    public RemoteHost? HostFor(RemoteWork work)
        => RunOn.TryGetValue(work, out string? d) ? Hosts.FirstOrDefault(h => h.Destination == d) : null;

    public void Choose(RemoteWork work, RemoteHost? host)
    {
        if (host is null) RunOn.Remove(work);
        else RunOn[work] = host.Destination;
    }

    /// <summary>Saves <paramref name="host"/>, replacing one with the same destination. The reason it cannot be, or null.</summary>
    public string? Add(RemoteHost host)
    {
        if (Hosts.Any(h => h.Destination != host.Destination && string.Equals(h.Display, host.Display, StringComparison.OrdinalIgnoreCase)))
            return $"Another saved host is already shown as '{host.Display}'. Give this one a different name.";
        int at = Hosts.FindIndex(h => h.Destination == host.Destination);
        if (at >= 0) Hosts[at] = host;
        else Hosts.Add(host);
        return null;
    }

    /// <summary>Forgets <paramref name="host"/>, and puts every kind of work that used it back on this computer.</summary>
    public void Remove(RemoteHost host)
    {
        Hosts.RemoveAll(h => h.Destination == host.Destination);
        EndsAtLogout.Remove(host.Destination);
        foreach (var work in RunOn.Where(r => r.Value == host.Destination).Select(r => r.Key).ToList()) RunOn.Remove(work);
    }

    /// <summary>
    /// Where a command's <c>--host</c> sends a run: a saved host's name, what would be typed after <c>ssh</c>, or
    /// <c>local</c>. With no <c>--host</c>, the saved choice. Null with no <paramref name="refusal"/> is this computer.
    /// </summary>
    public RemoteHost? Resolve(string? flag, RemoteWork work, out string? refusal)
    {
        refusal = null;
        if (flag is null) return HostFor(work);
        if (IsLocal(flag)) return null;
        return Named(flag) ?? RemoteHost.Parse(flag, null, out refusal);
    }

    /// <summary>The saved host shown as, or reached as, <paramref name="text"/>.</summary>
    public RemoteHost? Named(string text)
        => Hosts.FirstOrDefault(h => string.Equals(h.Display, text.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Hosts.FirstOrDefault(h => h.Destination == text.Trim());
}
