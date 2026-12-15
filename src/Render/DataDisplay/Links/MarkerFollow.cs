// ================================================================
//  MarkerFollow.cs  —  a marker that sits at another marker's frequency
//  (discussion #125)
//
//  Marker.FreqFrom names a leader. Every link pass (LinkResolve, which
//  the window and `circuitrf render` both run) puts each follower at the
//  sample of its OWN trace nearest its leader's frequency, so two traces
//  swept on different points each read a sample they have.
//
//  One way: the leader never hears of its followers. A follower the user
//  moves stops following (Marker.StopFollowing, called by the gesture),
//  as a Maximum marker that is dragged becomes an ordinary one.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;

namespace CircuitRF.Render.DataDisplay;

/// <summary>One marker another can take its frequency from, as a menu or a picker lists it.</summary>
/// <param name="Label">"m1 — S(1,1)".</param>
/// <param name="IsFollowed">The marker asked about follows this one now.</param>
/// <param name="Refusal">Why it cannot be chosen (it already follows the marker asked about), or null.</param>
public sealed record FrequencySource(string Id, string Name, string Label, bool IsFollowed, string? Refusal);

public static class MarkerFollow
{
    /// <summary>Whether a marker on this trace has a frequency to give or to take: a frequency sweep, read at a sample
    /// of one curve.</summary>
    public static bool HasFrequency(Trace trace, Marker marker)
        => !trace.IsContourTrace && trace.TryGetMarkerFrequency(marker, out _);

    /// <summary>The leader <paramref name="marker"/> names — by id, or by name in a hand-written file — or null when it
    /// follows none or that marker is gone.</summary>
    public static LinkDocument.MarkerSite? LeaderOf(LinkDocument doc, LinkDocument.MarkerSite marker)
    {
        if (marker.Marker.FreqFrom is not { Length: > 0 } key) return null;
        if (doc.FindMarker(key) is { } byId) return byId;
        return !Guid.TryParse(key, out _) && doc.TryFindByName(key, marker.TabIndex, out var byName, out _) ? byName : null;
    }

    /// <summary>Whether following its leaders up from <paramref name="marker"/> reaches any of <paramref name="targets"/>.</summary>
    public static bool FollowsAny(LinkDocument doc, Marker marker, IReadOnlyCollection<Marker> targets)
    {
        var site = doc.FindMarker(marker.Id.ToString("D"));
        var seen = new HashSet<Guid> { marker.Id };
        while (site is { } at && LeaderOf(doc, at) is { } leader && seen.Add(leader.Marker.Id))
        {
            if (targets.Any(t => t.Id == leader.Marker.Id)) return true;
            site = leader;
        }
        return false;
    }

    /// <summary>
    /// The markers <paramref name="marker"/> can take its frequency from: those on its own plot first, then its tab's, then
    /// the other tabs'. One that already follows it is listed with the reason it cannot be chosen. Null when the marker
    /// itself is not on a frequency sweep.
    /// </summary>
    public static IReadOnlyList<FrequencySource>? SourcesFor(LinkDocument doc, Marker marker)
    {
        if (doc.FindMarker(marker.Id.ToString("D")) is not { } self || !HasFrequency(self.Trace, marker)) return null;
        var leader = LeaderOf(doc, self)?.Marker.Id;
        return
        [
            .. doc.Markers()
                  .Where(s => s.Marker.Id != marker.Id && HasFrequency(s.Trace, s.Marker))
                  .OrderBy(s => ReferenceEquals(s.Plot, self.Plot) ? 0 : s.TabIndex == self.TabIndex ? 1 : 2)
                  .ThenBy(s => s.Marker.Index)
                  .Select(s => new FrequencySource(s.Marker.Id.ToString("D"), s.Marker.Name,
                      $"{s.Marker.Name} — {LinkCatalog.MarkerWhere(doc, s, self.TabIndex)}", s.Marker.Id == leader,
                      FollowsAny(doc, s.Marker, [marker]) ? $"{s.Marker.Name} already follows {marker.Name}" : null))
        ];
    }

    /// <summary>
    /// Puts every follower in <paramref name="doc"/> at its leader's frequency, a leader that follows another first, and
    /// lists those that moved (or whose leader was renamed or lost) in <see cref="LinkDocument.FollowedMarkers"/>. A leader
    /// that is gone, or has no frequency now, leaves its follower where it is.
    /// </summary>
    public static void Apply(LinkDocument doc)
    {
        var followers = doc.Markers().Where(s => s.Marker.FreqFrom is not null).ToList();
        if (followers.Count == 0) return;
        var started = new HashSet<Guid>();
        foreach (var s in followers) Follow(s);

        void Follow(LinkDocument.MarkerSite site)
        {
            var m = site.Marker;
            // Entered twice, it is either done or on a loop a hand-written file closed; the loop is cut there.
            if (m.FreqFrom is null || !started.Add(m.Id)) return;
            var (freq, at, name, from) = (m.Freq, m.PositionStatic, m.FollowedName, m.FreqFrom);
            string? follows = null;
            if (LeaderOf(doc, site) is { } leader && leader.Marker.Id != m.Id)
            {
                m.FreqFrom = leader.Marker.Id.ToString("D");
                Follow(leader);
                var shown = leader.Plot.ResolveMarker(leader.Trace, leader.Marker);   // a Maximum reads where its peak is
                if (!shown.Unavailable && !leader.Trace.IsContourTrace
                    && leader.Trace.TryGetMarkerFrequency(shown, out double hz)
                    && !site.Trace.IsContourTrace && site.Trace.TrySetMarkerFrequency(m, hz, out _))
                {
                    if (m.Function is MarkerFunction.Minimum or MarkerFunction.Maximum) m.Function = MarkerFunction.Normal;
                    follows = leader.Marker.Name;
                }
            }
            m.FollowedName = follows;
            if ((m.Freq != freq || m.PositionStatic != at || m.FollowedName != name || m.FreqFrom != from)
                && !doc.FollowedMarkers.Contains(site))
                doc.FollowedMarkers.Add(site);
        }
    }
}
