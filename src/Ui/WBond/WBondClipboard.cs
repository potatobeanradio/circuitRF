using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CircuitRF.WBond;

namespace CircuitRF.Ui.WBond;

/// <summary>
/// Copy and paste of wires within (and between) wBond editors — wbond.md §6.7.
///
/// <h3>Array membership is carried, and re-created where it is missing</h3>
/// <para>"Preserving array membership where the target array exists and creating it where it does
/// not" is the whole requirement, and it is not cosmetic: the array reduction sums over arrays
/// (§3.4), so a pasted wire that landed in the wrong array — or in none — would be drawn, would be
/// measured, and would report its inductance against the wrong pin.</para>
///
/// <h3>Marker-guarded text, like every other clipboard in this application</h3>
/// <para>The payload rides <c>DataFormat.Text</c> as marker-prefixed JSON, so it survives crossing a
/// process boundary and a foreign paste is silently ignored rather than half-parsed. The same shape
/// <c>SchematicClipboard</c> and <c>LayoutFragment</c> already use — and, as they found the hard way,
/// an in-process typed format writes NOTHING to the macOS pasteboard and crashes the drag.</para>
/// </summary>
public static class WBondClipboard
{
    /// <summary>Checked before anything else is trusted.</summary>
    public const string Marker = "circuitrf/wbond-clipboard-v1";

    /// <summary>One copied wire, plus the array it came from.</summary>
    public sealed class WireEntry
    {
        public string ArrayName { get; set; } = "";

        public long DiameterNm { get; set; }

        public string Material { get; set; } = "";

        /// <summary>Flat x,y,z triples — the same convention the `.wBond` file uses.</summary>
        public long[] Points { get; set; } = [];

        // brief-em3d-4 — the 3D model's per-wire fields ride with the shape; null is the default.
        public WireCrossSection? CrossSection { get; set; }
        public BondStyle? StartBond { get; set; }
        public BondStyle? EndBond { get; set; }
        public long? FootLengthNm { get; set; }

        // What the array's ends stand on: read only when the paste makes the array.
        public BondLanding? StartLanding { get; set; }
        public BondLanding? EndLanding { get; set; }
        public long? StartLandingNm { get; set; }
        public long? EndLandingNm { get; set; }
    }

    public sealed class Payload
    {
        [JsonPropertyName("marker")] public string? Marker { get; set; }

        public List<WireEntry> Wires { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Serialises the selected wires. Returns null when the selection carries no whole wire.</summary>
    public static string? Copy(WBondDesign design, WireSelection selection)
    {
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(selection);

        var payload = new Payload { Marker = Marker };
        int flat = -1;

        foreach (var array in design.Arrays)
        {
            foreach (var wire in array.Wires)
            {
                flat++;
                if (!selection.TouchedWires().Contains(flat)) continue;

                payload.Wires.Add(new WireEntry
                {
                    ArrayName = array.Name,
                    DiameterNm = wire.DiameterNm,
                    Material = wire.Material,
                    Points = [.. wire.Points.SelectMany(p => new[] { p.X, p.Y, p.Z })],
                    CrossSection = wire.CrossSection,
                    StartBond = wire.StartBond,
                    EndBond = wire.EndBond,
                    FootLengthNm = wire.FootLengthNm,
                    StartLanding = array.StartLanding,
                    EndLanding = array.EndLanding,
                    StartLandingNm = array.StartLandingNm,
                    EndLandingNm = array.EndLandingNm,
                });
            }
        }

        if (payload.Wires.Count == 0) return null;

        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    /// <summary>
    /// Parses a payload. Returns null for anything that is not ours — a foreign clipboard is a
    /// no-op, never a half-applied paste.
    /// </summary>
    public static Payload? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains(Marker, StringComparison.Ordinal))
            return null;

        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(text, JsonOpts);
            return payload?.Marker == Marker && payload.Wires.Count > 0 ? payload : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Adds the payload's wires to <paramref name="design"/>, offset by the given displacement.
    ///
    /// <para>Each wire rejoins an array of its original NAME, found or created. <b>The points travel
    /// and they are the whole of the shape</b> — nothing else has to, which is what made the
    /// profile-carrying half of this redundant even before loop profiles were removed.</para>
    /// </summary>
    /// <returns>
    /// <b>The flat <see cref="WBondDesign.AllWires"/> indices of the wires that were added</b>, in
    /// ascending order — not merely how many, and that distinction is the fix for an owner-reported
    /// bug (2026-08-16: "pasting many wires with different groups and position clusters results in
    /// the wrong selection after paste").
    ///
    /// <para><b>A paste is not an append.</b> Each wire rejoins an array of its own NAME, so a paste
    /// touching any array other than the last one INSERTS into the middle of the flat order and
    /// shifts every index above it. The caller used to select <c>[before, before + added)</c> — the
    /// last N — which on a multi-group paste names some of the ORIGINAL wires and none of the new
    /// ones. On a single-group paste into a one-array design those two answers coincide exactly,
    /// which is why it went unnoticed.</para>
    /// </returns>
    public static IReadOnlyList<int> Paste(WBondDesign design, Payload payload,
                                           long dxNm, long dyNm, long dzNm = 0)
    {
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(payload);

        // Held by REFERENCE while the arrays are being filled, because a wire's flat index is not
        // knowable until every insertion is done — inserting into an earlier array moves the ones
        // already placed.
        var pasted = new List<Wire>();

        foreach (var entry in payload.Wires)
        {
            if (entry.Points.Length < 6 || entry.Points.Length % 3 != 0) continue;   // needs 2+ points

            var array = design.Arrays.FirstOrDefault(
                a => string.Equals(a.Name, entry.ArrayName, StringComparison.OrdinalIgnoreCase));

            if (array is null)
            {
                array = new WireArray
                {
                    Name = entry.ArrayName, StartLanding = entry.StartLanding, EndLanding = entry.EndLanding,
                    StartLandingNm = entry.StartLandingNm, EndLandingNm = entry.EndLandingNm,
                };
                design.Arrays.Add(array);
            }

            var wire = new Wire
            {
                DiameterNm = entry.DiameterNm > 0 ? entry.DiameterNm : WBondDefaults.ShippedDiameterNm,
                Material = string.IsNullOrWhiteSpace(entry.Material) ? WBondDefaults.ShippedMaterial : entry.Material,
                CrossSection = entry.CrossSection,
                StartBond = entry.StartBond,
                EndBond = entry.EndBond,
                FootLengthNm = entry.FootLengthNm,
            };

            for (int i = 0; i + 2 < entry.Points.Length; i += 3)
                wire.Points.Add(new Point3(entry.Points[i] + dxNm,
                                           entry.Points[i + 1] + dyNm,
                                           entry.Points[i + 2] + dzNm));

            array.Wires.Add(wire);
            pasted.Add(wire);
        }

        // Resolved in ONE walk of the final layout, by reference identity: a pasted wire may be an
        // exact geometric duplicate of one already there (the paste-pitch search exists because that
        // is a real case), so matching on coordinates would select the wrong one.
        var wanted = new HashSet<Wire>(pasted, ReferenceEqualityComparer.Instance as IEqualityComparer<Wire>);
        var indices = new List<int>(pasted.Count);

        int flat = 0;
        foreach (var wire in design.AllWires())
        {
            if (wanted.Contains(wire)) indices.Add(flat);
            flat++;
        }

        return indices;
    }
}
