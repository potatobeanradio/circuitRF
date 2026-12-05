using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Render.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

/// <summary>
/// A gain map's card (<see cref="GammaMap"/>): the contour card with the metric picker naming one of the four gains and the
/// frequency picker listing the source's own frequencies; the loadpull rows (constraint, Z0, MXP/MXE, fit) are hidden. And
/// the Shade switch of a stability or noise circle on a Smith chart.
/// </summary>
public partial class TraceRowViewModel
{
    /// <summary>True for a gain map, a contour drawn from the source's S rather than fitted to loadpull data.</summary>
    public bool IsGammaMap => _trace.ContourData?.Map is not null;

    /// <summary>A loadpull contour: the rows a gain map has no use for are shown on this only.</summary>
    public bool IsLoadpullContour => IsContourTrace && !IsGammaMap;

    /// <summary>The frequency of a gain map is picked, not followed.</summary>
    public bool CanLinkContourFreq => CanLinkFreq && !IsGammaMap;

    /// <summary>The four gains, as the metric picker lists them.</summary>
    public static IReadOnlyList<string> GammaMapMetrics { get; } = [.. GammaMap.All.Select(GammaMap.Label)];

    /// <summary>The map's gain. A different one re-derives the levels from its own top.</summary>
    public string? SelectedGammaMapMetric
    {
        get => _trace.ContourData?.Map is { } m ? GammaMap.Label(m) : null;
        set
        {
            if (_trace.ContourData is not { Map: not null } cd || value is null) return;
            var m = GammaMap.All.FirstOrDefault(x => GammaMap.Label(x) == value);
            if (cd.Map == m) return;
            cd.Map = m;
            OnPropertyChanged();
            RebuildGammaMap(resetLevels: true);
        }
    }

    /// <summary>
    /// The map from the trace's source as the library holds it now, and the frequency list beside it. The list is
    /// rebuilt only when the source's frequencies changed, with the picker's callback muted while it is, so the
    /// ComboBox's transient clear does not move the map's frequency.
    /// </summary>
    private void RebuildGammaMap(bool resetLevels = false)
    {
        var cd = _trace.ContourData!;
        var net = _trace.SourcePath is { } p ? new LibraryDataSources(_parent.Library).NetworkFor(p) : null;
        GammaMap.Rebuild(_trace, net, _parent.PlotType, resetLevels);

        var freqs = net is null || net.IsEmpty ? [] : net.Frequencies.Select(f => $"{f / 1e9:G4} GHz").ToList();
        bool prev = _suppressContourCallback;
        _suppressContourCallback = true;
        try
        {
            if (!freqs.SequenceEqual(AvailableFrequencies))
            {
                AvailableFrequencies.Clear();
                foreach (var f in freqs) AvailableFrequencies.Add(f);
                OnPropertyChanged(nameof(ShowContourFreqPicker));
            }
            ContourFreqIndex = Math.Clamp(cd.FreqIndex, 0, Math.Max(0, freqs.Count - 1));
        }
        finally { _suppressContourCallback = prev; }

        if (resetLevels) SyncContourVmFromData(cd);
        RaiseContourStatus();
        _parent.Notify();
    }

    // ---- Shade: a stability circle's unstable side, or a noise circle's inside ----

    /// <summary>On a Smith chart, for a stability-circle metric or an <c>ns_circle</c> expression.</summary>
    public bool ShowShadeRegion => _parent.PlotType == PlotType.Smith
        && (_trace.IsStabilityCircle || _trace.Expression?.TrimStart().StartsWith("ns_circle(", StringComparison.Ordinal) == true);

    public string ShadeRegionLabel => _trace.IsStabilityCircle ? "Shade unstable side" : "Shade inside";

    public bool ShadeRegion
    {
        get => _trace.ShadeRegion;
        set
        {
            if (_trace.ShadeRegion == value) return;
            _trace.ShadeRegion = value;
            OnPropertyChanged();
            _parent.Notify();
        }
    }

    /// <summary>The Shade row follows the trace becoming, or ceasing to be, a circle it applies to.</summary>
    private void RaiseShadeRegion()
    {
        OnPropertyChanged(nameof(ShowShadeRegion));
        OnPropertyChanged(nameof(ShadeRegionLabel));
    }
}
