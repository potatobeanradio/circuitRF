using System.Diagnostics;
using System.Globalization;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render;
using CircuitRF.Ui.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.LineCalc;

/// <summary>
/// The cross-section dragged by the mouse. A drag writes the boxes its grip names, as typing would. While it goes on the field and the results come from
/// solves of their own, each for the newest line when the one before is done, so what is shown follows the mouse at the rate this computer solves;
/// letting go solves the line as typing it does.
/// </summary>
public sealed partial class LineCalcViewModel : ILineDrag
{
    /// <summary>The drawing's parts can be dragged.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Editor))] private bool _editing;

    /// <summary>The drawing keeps its scale: from the first drag, until it is fitted to the line again.</summary>
    [ObservableProperty] private bool _holdsView;

    partial void OnEditingChanged(bool value) { if (!value) Fit(); }

    /// <summary>Scales the drawing to the line.</summary>
    [RelayCommand]
    private void Fit()
    {
        if (!HoldsView) return;
        HoldsView = false;
        if (ShowField) Refresh();   // the field is only of what was shown
    }

    /// <summary>A drag gives round numbers, in the unit of the box.</summary>
    [ObservableProperty] private bool _snapping = true;

    public ILineDrag? Editor => Editing ? this : null;

    private sealed class Drag(CrossSectionGrip grip, IReadOnlyList<Drag.Dimension> dimensions)
    {
        public sealed record Dimension(LineCalcField Box, double Start, double? Held, string Text, bool Upward, double Gain, double Least, double Scale);

        public CrossSectionGrip Grip => grip;
        public IReadOnlyList<Dimension> Dimensions => dimensions;
        public double[] At { get; set; } = [.. dimensions.Select(d => d.Start)];
        public bool Moved { get; set; }
        public double Angle { get; init; }
        public LineFieldPace Pace { get; } = new();
    }

    private Drag? _drag;

    /// <summary>Work done one at a time, of which only the newest waiting is kept.</summary>
    private sealed class Newest
    {
        private Func<Task>? _next;
        private bool _busy;

        public async void Ask(Func<Task> work)
        {
            _next = work;
            if (_busy) return;
            _busy = true;
            try { while (_next is { } next) { _next = null; await next(); } }
            finally { _busy = false; }
        }
    }

    private readonly Newest _drafts = new(), _answers = new();

    private LineCalcField BoxOf(string key) => key == "Centres" ? Centres : this[key];

    string ILineDrag.Label(CrossSectionGrip grip) => string.Join("   ", new[] { grip.Across, grip.Up }.OfType<string>().Select(key =>
    {
        string name = key switch { "CoverH" => "Cover", "LowerH" => "H2", "Cutout" => "Opening", "Centres" => "Centre to centre", "W" when Element.Part == LineCalcPart.Coaxial => "Pin", _ => key };
        var box = BoxOf(key);
        return $"{name} {(box.Text.Length > 0 ? box.Text : (UsualCentres() / box.Unit.Scale).ToString("G4", CultureInfo.InvariantCulture))} {box.Unit.Name}";
    }));

    private double UsualCentres()
    {
        try { return CentresOf(Element, Given(), ReadDetails(), null); }
        catch (TransmissionLineException) { return 0; }
    }

    void ILineDrag.Begin(CrossSectionGrip grip)
    {
        Drag.Dimension Of(string key, double gain, bool upward)
        {
            var box = BoxOf(key);
            double start = box.Value ?? UsualCentres();
            bool canBeNone = key is "O" or "Offset";
            // An offset near none still moves in steps that suit the strip
            return new(box, start, box.Value, box.Text, upward, gain, canBeNone ? 0 : 0.02 * start, canBeNone ? 0.4 * (this["W"].Value ?? 0) : 0);
        }
        var dimensions = new List<Drag.Dimension>();
        if (grip.Across is { } across) dimensions.Add(Of(across, grip.AcrossGain, false));
        if (grip.Up is { } up) dimensions.Add(Of(up, grip.UpGain, true));
        _sharpening?.Cancel();
        _drag = new(grip, dimensions) { Angle = _pinAngle };
    }

    void ILineDrag.Move(double dx, double dy)
    {
        if (_drag is not { } drag) return;
        double[] from = drag.At, to = [.. drag.Dimensions.Select(d => Math.Max(d.Start + d.Gain * (d.Upward ? dy : dx), d.Least))];
        bool turned = false;
        if (drag.Grip.Shape == CrossSectionGripShape.Pin)
        {
            double x = (drag.Grip.X0 + drag.Grip.X1) / 2 + dx, y = (drag.Grip.Y0 + drag.Grip.Y1) / 2 + dy, angle = Math.Atan2(y, x);
            to = [Math.Sqrt(x * x + y * y)];
            (turned, _pinAngle) = (angle != _pinAngle, angle);
        }
        double[] Part(double share) => [.. from.Zip(to, (a, b) => a + share * (b - a))];

        if (!Put(drag, to))
        {
            // Past what can be built the line stops at the last that can: metal does not pass through metal
            double good = 0, bad = 1;
            for (int i = 0; i < 6; i++) { double half = (good + bad) / 2; if (Put(drag, Part(half))) good = half; else bad = half; }
            to = Part(good);
            Put(drag, to);
        }
        bool changed = turned || drag.Dimensions.Any(d => d.Box.Text != d.Text);
        if (!changed && !drag.Moved) return;
        if (!drag.Moved)
        {
            // What was being solved is not for this line
            (drag.Moved, HoldsView) = (true, true);
            ++_asked;
            _next = null;
            _running?.Cancel();
            _studying?.Cancel();
            IsSolving = false;
            OnPropertyChanged(nameof(FormulaIsOld));
        }
        drag.At = to;
        foreach (var d in drag.Dimensions.Where(d => d.Box != Centres)) Took(d.Box);
        Follow(drag);
    }

    void ILineDrag.End(bool cancel)
    {
        if (_drag is not { } drag) return;
        if (cancel) _pinAngle = drag.Angle;
        if (cancel) foreach (var d in drag.Dimensions) d.Box.Rewrite(d.Text, d.Held);
        _drag = null;
        OnPropertyChanged(nameof(FormulaIsOld));
        if (drag.Moved) Refresh(); else SharpenIfIdle();
    }

    /// <summary>Writes the boxes, and says whether a line of those dimensions can be built.</summary>
    private bool Put(Drag drag, double[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            var d = drag.Dimensions[i];
            // The dimension not dragged keeps the number it has
            if (values[i] == d.Start) d.Box.Rewrite(d.Text, d.Held); else d.Box.Rewrite(Rounded(values[i] / d.Box.Unit.Scale, d.Scale / d.Box.Unit.Scale, Snapping));
        }
        try { SectionNow(out _, out _); return true; }
        catch (TransmissionLineException) { return false; }
    }

    /// <summary>To a step of 1, 2 or 5 of some decimal place, a fortieth of the number or less; not snapping, to four digits.</summary>
    internal static string Rounded(double value, double atLeast, bool snap)
    {
        double size = Math.Max(Math.Abs(value), atLeast);
        if (!(size > 0)) return "0";
        double wanted = size * (snap ? 0.025 : 0.0005), ten = Math.Pow(10, Math.Floor(Math.Log10(wanted))), step = (wanted / ten) switch { >= 5 => 5, >= 2 => 2, _ => 1 } * ten;
        return ((double)(decimal)(Math.Round(value / step) * step)).ToString("G6", CultureInfo.InvariantCulture);
    }

    // Which way a coaxial line's pin was dragged: only the picture knows it, since the line does not change with it
    private double _pinAngle;

    private LineBoardDetails AsDrawn(LineCalcValues given, LineBoardDetails details) => details with { Neighbour = NeighbourShown(given, details), PinAngle = _pinAngle };

    private LineCrossSection SectionNow(out LineCalcValues given, out LineBoardDetails details)
    {
        Need([.. Physical, .. Board]);
        (given, details) = (Given(), ReadDetails());
        return Drawn(Element.Section(given, AsDrawn(given, details)));
    }

    private void Follow(Drag drag)
    {
        LineCrossSection section;
        LineCalcValues given;
        LineBoardDetails details;
        try { section = SectionNow(out given, out details); }
        catch (TransmissionLineException) { return; }

        (IsError, Status) = (false, "");
        if (!Element.FieldSolved)
        {
            try { _formula = Element.Analyze(given); }
            catch (TransmissionLineException) { _formula = null; }
        }
        var (element, over, magnetic, drive) = (Element, FieldMap, FieldShown.Shown == LineFieldShown.Magnetic, DriveShown);
        if (!ShowField || over is null) Section = section;
        else _drafts.Ask(async () =>
        {
            try
            {
                var (clock, detail) = (Stopwatch.StartNew(), drag.Pace.Next);
                var map = await Task.Run(() => LineCrossSectionRenderer.FieldMap(section, given["F"], magnetic, drive, over: over, draft: detail));
                drag.Pace.Took(clock.Elapsed);
                if (_drag == drag) (Section, FieldMap) = (section, map);
            }
            catch (TransmissionLineException) { }
        });
        _answers.Ask(async () =>
        {
            try
            {
                var answer = await Task.Run(() => element.AnalyzeField(given, details, draft: true));
                if (_drag != drag) return;
                // What a shield does takes several solves and waits for the mouse to be let go; its rows keep their places
                var late = (_field?.Readings ?? []).Skip(answer.Readings.Count).Select(r => r with { Value = double.NaN });
                _field = answer with { Readings = [.. answer.Readings, .. late] };
                ShowRows();
            }
            catch (TransmissionLineException) { }
        });
    }
}
