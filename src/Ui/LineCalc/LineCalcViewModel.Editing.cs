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

        /// <summary>The formula is a solve that takes long enough for its numbers to trail the mouse.</summary>
        public bool FormulaLags { get; set; }

        /// <summary>Stops what is being worked out for the drag once it is over.</summary>
        public CancellationTokenSource Over { get; } = new();
        public double Angle { get; init; }
        public LinePlace Place { get; init; }
        public bool Upright { get; init; }

        /// <summary>For a whole strip, the one it is measured from, as it was when this one was taken hold of.</summary>
        public CrossSectionGrip? Other { get; init; }

        /// <summary>How high the plane or shield over the line is, and the dimension that keeps it there; null with none, or when it is what is dragged.</summary>
        public (double Y, Dimension Keeps)? Roof { get; init; }

        /// <summary>How far the mouse was when the strip last had room.</summary>
        public (double X, double Y) Reached { get; set; }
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

    private readonly Newest _drafts = new(), _answers = new(), _formulas = new(), _studies = new();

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
            // The distance between two levels of metal is none, or less, once they are side by side
            double least = canBeNone ? upward ? double.NegativeInfinity : 0 : 0.02 * (key == "Hs" ? Math.Max(start, this["T"].Value ?? 0) : start);
            return new(box, start, box.Value, box.Text, upward, gain, least, canBeNone ? 0.4 * (this["W"].Value ?? 0) : 0);
        }
        // The level a strip stands on takes the strip with it, straight up and down
        bool upright = grip.Carries >= 0 && Section is not null;
        if (upright) grip = Section!.Grips.First(g => g.Strip == grip.Carries);
        var dimensions = new List<Drag.Dimension>();
        if (grip.Across is { } across) dimensions.Add(Of(across, grip.AcrossGain, false));
        if (grip.Up is { } up) dimensions.Add(Of(up, grip.UpGain, true));
        _sharpening?.Cancel();
        CrossSectionGrip? other = null;
        (double, Drag.Dimension)? roof = null;
        if (grip.Shape == CrossSectionGripShape.Body && Section is { } section)
        {
            other = grip.Against < 0 ? null : section.Grips.First(g => g.Strip == grip.Against);
            // Another strip that stays where it is changes its own distance to this one
            if (grip.Across == "O") dimensions.Add(Of(grip.Up == "Hs" ? "Hb" : "Hs", 0, true));
        }
        if (Section is { Problem.TopGround.Y: var lid, HasShield: var shield } && (shield || Element.Substrate.Any(b => b.Key == "Ha")) && grip.Up != (shield ? "Shield" : "Ha"))
        {
            dimensions.Add(Of(shield ? "Shield" : "Ha", 0, true));
            roof = (lid, dimensions[^1]);
        }
        _drag = new(grip, dimensions) { Angle = _pinAngle, Place = _place, Upright = upright, Other = other, Roof = roof };
    }

    void ILineDrag.Move(double dx, double dy)
    {
        if (_drag is not { } drag) return;
        if (drag.Grip.Shape == CrossSectionGripShape.Body)
        {
            var was = _place;
            var texts = drag.Dimensions.Select(d => d.Box.Text).ToArray();
            Carry(drag, drag.Upright ? 0 : dx, dy);
            Moved(drag, was != _place, drag.Dimensions.Where((d, i) => d.Box.Text != texts[i] || d.Box.Text != d.Text));
            return;
        }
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
        drag.At = to;
        // One that only holds a plane in place is the user's number once it has had to change
        Moved(drag, turned, drag.Dimensions.Where(d => d.Gain != 0 || d.Box.Text != d.Text));
    }

    private void Moved(Drag drag, bool elsewhere, IEnumerable<Drag.Dimension> written)
    {
        bool changed = elsewhere || drag.Dimensions.Any(d => d.Box.Text != d.Text);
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
        foreach (var d in written.Where(d => d.Box != Centres).ToList()) Took(d.Box);
        Follow(drag);
    }

    // ── a whole strip, which goes wherever the mouse does ───────────────────────────────────────

    /// <summary>Takes the strip this far from where it was taken hold of. The other metal stays where it is, so what is in the way is slid along or
    /// stepped over: a strip is never in another, but on the side of it the mouse is.</summary>
    private void Carry(Drag drag, double dx, double dy)
    {
        var (x, y) = drag.Reached;
        double Until(Func<double, bool> put)
        {
            double good = 0, bad = 1;
            for (int i = 0; i < 6; i++) { double half = (good + bad) / 2; if (put(half)) good = half; else bad = half; }
            put(good);
            return good;
        }
        if (PutStrip(drag, dx, dy)) (x, y) = (dx, dy);
        else if (PutStrip(drag, dx, y)) (x, y) = (dx, y + Until(part => PutStrip(drag, dx, y + part * (dy - y))) * (dy - y));
        else if (PutStrip(drag, x, dy)) (x, y) = (x + Until(part => PutStrip(drag, x + part * (dx - x), dy)) * (dx - x), dy);
        else
        {
            double part = Until(share => PutStrip(drag, x + share * (dx - x), y + share * (dy - y)));
            (x, y) = (x + part * (dx - x), y + part * (dy - y));
        }
        drag.Reached = (x, y);
    }

    /// <summary>Writes the boxes for the strip there, and says whether such a line can be built.</summary>
    private bool PutStrip(Drag drag, double dx, double dy)
    {
        var (grip, other) = (drag.Grip, drag.Other);
        double w = grip.X1 - grip.X0, t = grip.Y1 - grip.Y0, x = grip.X0 + dx, y = grip.Y0 + dy;
        Drag.Dimension? Named(string key) => drag.Dimensions.FirstOrDefault(d => d.Box == BoxOf(key));
        // From where it was: what the last move wrote there is not what this one starts from
        if (drag.Roof is { } roof) Write(roof.Keeps, roof.Keeps.Start);

        bool toRight = true;
        if (grip.Across is { } across && other is not null)
        {
            double apart = x - other.X0;
            toRight = apart != 0 ? apart > 0 : grip.X0 >= other.X0;
            var d = drag.Dimensions[0];
            Write(d, Math.Max(Math.Abs(apart) - (across == "S" ? w : 0), d.Least));
        }

        if (grip.Across == "O" && other is not null && Named("Hb") is { } hb && Named("Hs") is { } hs)
        {
            double foot = other.Y0, thick = other.Y1 - other.Y0;
            // Strips clear of each other sideways can be at any heights, and settle level when they nearly are
            bool clear = (this["O"].Value ?? 0) - w >= 0.02 * w;
            if (clear && dy != 0 && Snapping && Math.Abs(y - foot) < 0.2 * t) y = foot;
            bool over = y == foot || (dy == 0 ? grip.Y0 > foot : y > foot);
            if (y == foot && clear)
            {
                Write(hb, foot, round: false);
                Write(hs, -thick, round: false);
                over = grip.Strip % 2 == 1 == _place.Inverted;   // neither is the upper: they keep their order
            }
            else if (over)
            {
                Write(hb, foot, round: false);
                Write(hs, clear ? y - foot - thick : Math.Max(y - foot - thick, hs.Least));
            }
            else
            {
                double low = Write(hb, Math.Max(y, hb.Least)), between = foot - t - low;
                if (!clear && between < hs.Least)
                {
                    between = hs.Least;
                    low = Write(hb, foot - t - between, round: false);
                }
                if (low < hb.Least) return false;
                Write(hs, between, round: false);
            }
            _place = _place with { Inverted = over == (grip.Strip % 2 == 1) };
        }
        else if (grip.Up is { } up && Named(up) is { } height)
        {
            double to = height.Start + grip.UpGain * dy;
            if (to < height.Least) return false;
            Write(height, to);
        }

        if (!HoldRoof(drag)) return false;
        try
        {
            // Built where it would stand, then moved so that what is not held stays put
            LineCrossSection Built()
            {
                _place = _place with { ShiftX = 0 };
                return SectionNow(out _, out _);
            }
            CrossSectionGrip Of(LineCrossSection s, int strip) => s.Grips.First(g => g.Strip == strip);
            var section = Built();
            if (other is not null)
            {
                double apart = Of(section, grip.Strip).X0 - Of(section, other.Strip).X0;
                if (Math.Abs(apart) > 1e-15 && apart > 0 != toRight)
                {
                    _place = _place with { Crossed = !_place.Crossed };
                    section = Built();
                }
            }
            double shift = other is null ? x - Of(section, grip.Strip).X0 : other.X0 - Of(section, other.Strip).X0;
            _place = _place with { ShiftX = Math.Abs(shift) < 1e-12 ? 0 : shift };
            return true;
        }
        catch (TransmissionLineException) { return false; }
    }

    void ILineDrag.End(bool cancel)
    {
        if (_drag is not { } drag) return;
        if (cancel) (_pinAngle, _place) = (drag.Angle, drag.Place);
        if (cancel) foreach (var d in drag.Dimensions) d.Box.Rewrite(d.Text, d.Held);
        _drag = null;
        drag.Over.Cancel();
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
        return HoldRoof(drag);
    }

    /// <summary>Puts the plane or shield over the line back where it was, which what was just written may have moved, and says whether the line can be built.</summary>
    private bool HoldRoof(Drag drag)
    {
        try
        {
            var section = SectionNow(out _, out _);
            if (drag.Roof is not { } roof || section.Problem.TopGround is not { } now || Math.Abs(now.Y - roof.Y) < 1e-12) return true;
            double left = (roof.Keeps.Box.Value ?? 0) - (now.Y - roof.Y);
            if (left < Math.Min(roof.Keeps.Least, 0.99 * roof.Keeps.Start)) return false;
            Write(roof.Keeps, left, round: false);
            SectionNow(out _, out _);
            return true;
        }
        catch (TransmissionLineException) { return false; }
    }

    /// <summary>Writes one box, and says what it now holds.</summary>
    private double Write(Drag.Dimension d, double value, bool round = true)
    {
        if (Math.Abs(value - d.Start) <= 1e-9 * Math.Abs(d.Start) + 1e-15) { d.Box.Rewrite(d.Text, d.Held); return d.Start; }
        double shown = value / d.Box.Unit.Scale;
        d.Box.Rewrite(round ? Rounded(shown, d.Scale / d.Box.Unit.Scale, Snapping) : ((double)(decimal)shown).ToString("G7", CultureInfo.InvariantCulture));
        return d.Box.Value ?? value;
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

    // Likewise where the strips were taken, of the places that are the same line
    private LinePlace _place;

    private LineBoardDetails AsDrawn(LineCalcValues given, LineBoardDetails details) => details with { Neighbour = NeighbourShown(given, details), PinAngle = _pinAngle, Place = _place };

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
        var (element, over, magnetic, drive) = (Element, FieldMap, FieldShown.Shown == LineFieldShown.Magnetic, DriveShown);
        void Live(Newest solver, Func<Task> work) => solver.Ask(async () =>
        {
            if (_drag != drag) return;
            try { await work(); }
            catch (Exception e) when (e is TransmissionLineException or OperationCanceledException) { }
        });

        if (!element.FieldSolved)
        {
            try { _formula = element.Analyze(given); }
            catch (TransmissionLineException) { _formula = null; }
            ShowRows();
        }
        else Live(_formulas, async () =>
        {
            var clock = Stopwatch.StartNew();
            LineCalcAnswer? answer = null;
            try { answer = await Task.Run(() => element.Analyze(given)); }
            catch (TransmissionLineException) { }
            if (_drag != drag) return;
            _formula = answer;
            ShowRows();
            drag.FormulaLags = clock.ElapsedMilliseconds > 200;
            OnPropertyChanged(nameof(FormulaIsOld));
        });

        if (!ShowField || over is null) Section = section;
        else Live(_drafts, async () =>
        {
            var (clock, detail) = (Stopwatch.StartNew(), drag.Pace.Next);
            var map = await Task.Run(() => LineCrossSectionRenderer.FieldMap(section, given["F"], magnetic, drive, over: over, draft: detail));
            drag.Pace.Took(clock.Elapsed);
            if (_drag == drag) (Section, FieldMap) = (section, map);
        });
        Live(_answers, async () =>
        {
            var answer = await Task.Run(() => element.AnalyzeField(given, details, draft: true));
            if (_drag != drag) return;
            // What a shield does takes several solves and waits for the mouse to be let go; its rows keep their places
            var late = (_field?.Readings ?? []).Skip(answer.Readings.Count).Select(r => r with { Value = double.NaN });
            _field = answer with { Readings = [.. answer.Readings, .. late] };
            ShowRows();
        });
        // The open tab's plot or table, for the boxes as they are when its turn comes
        if (Tab != ResultsTab) Live(_studies, () => Tab switch
        {
            FrequencyTab => SweepAgain(drag.Over.Token, draft: true),
            ToleranceTab => TolerateAgain(drag.Over.Token, draft: true),
            _ => Task.CompletedTask,
        });
    }
}
