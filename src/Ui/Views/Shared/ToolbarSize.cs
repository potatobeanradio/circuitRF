using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Views.Shared;

/// <summary>
/// The one size the workspace toolbar and every document toolbar are drawn at, as a scale of its default height. Dragging any
/// toolbar's bottom edge changes it for all of them at once; View ▸ Reset Toolbar Size (or a
/// double-click on that edge) puts it back. Kept in <c>preferences.json</c>, not the
/// <c>.cwsuser</c>: it is about the person's eyes and screen, the same in every workspace, and a
/// document opened with no workspace has no <c>.cwsuser</c> to keep it in.
/// </summary>
public static class ToolbarSize
{
    /// <summary>Today's height: the toolbars never get smaller than they were designed at.</summary>
    public const double Min = 1.0;

    public const double Max = 2.0;

    /// <summary>A drag that ends this close to the default lands exactly on it.</summary>
    public const double SnapBand = 0.05;

    private static double? _scale;

    /// <summary>Raised on the UI thread whenever <see cref="Scale"/> changes, live during a drag.</summary>
    public static event Action? Changed;

    public static double Scale
    {
        get => _scale ??= Clamp(AppPreferencesIo.Load().ToolbarScale ?? Min);
        private set
        {
            if (_scale == value) return;
            _scale = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Into [<see cref="Min"/>, <see cref="Max"/>], snapping to the default near it.</summary>
    public static double Clamp(double scale)
    {
        if (double.IsNaN(scale)) return Min;
        scale = Math.Clamp(scale, Min, Max);
        return scale - Min < SnapBand ? Min : scale;
    }

    /// <summary>Live, while dragging: every open toolbar follows, nothing is written.</summary>
    public static void Preview(double scale) => Scale = Clamp(scale);

    /// <summary>Sets and keeps the size.</summary>
    public static void Commit(double scale)
    {
        Scale = Clamp(scale);
        var kept = Scale;
        AppPreferencesIo.Update(p => p.ToolbarScale = kept == Min ? null : kept);
    }

    public static void Reset() => Commit(Min);
}

/// <summary>
/// Wraps a toolbar's panel and draws it at <see cref="ToolbarSize.Scale"/> — icons, combo
/// boxes, text and sliders together, so the row stays in proportion. Its PARENT (the bordered strip
/// the toolbar sits in) becomes the grip: the bottom few pixels show an up/down cursor, dragging
/// them resizes every toolbar, and a double-click there resets.
/// </summary>
public class ToolbarScaleBox : LayoutTransformControl
{
    /// <summary>How far above the strip's bottom edge the grip reaches, in device-independent pixels.</summary>
    public const double GripHeight = 5;

    private readonly ScaleTransform _transform = new(1, 1);
    private Control? _strip;
    private bool _dragging;
    private double _startScale, _startHeight, _startY;

    public ToolbarScaleBox()
    {
        LayoutTransform = _transform;
        Apply();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ToolbarSize.Changed += Apply;
        Apply();
        _strip = Parent as Control;
        if (_strip is null) return;
        // The grip is mostly the strip's own padding and border, which a Border with no background
        // does not hit-test: the pointer would fall through to whatever is behind it.
        if (_strip is Border { Background: null } border) border.Background = Brushes.Transparent;
        _strip.AddHandler(PointerMovedEvent, OnStripMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _strip.AddHandler(PointerPressedEvent, OnStripPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _strip.AddHandler(PointerReleasedEvent, OnStripReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _strip.AddHandler(PointerCaptureLostEvent, OnStripCaptureLost, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        _strip.PointerExited += OnStripExited;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ToolbarSize.Changed -= Apply;
        if (_strip is not null)
        {
            _strip.RemoveHandler(PointerMovedEvent, OnStripMoved);
            _strip.RemoveHandler(PointerPressedEvent, OnStripPressed);
            _strip.RemoveHandler(PointerReleasedEvent, OnStripReleased);
            _strip.RemoveHandler(PointerCaptureLostEvent, OnStripCaptureLost);
            _strip.PointerExited -= OnStripExited;
            _strip.Cursor = null;
            _strip = null;
        }
        _dragging = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void Apply()
    {
        var s = ToolbarSize.Scale;
        _transform.ScaleX = s;
        _transform.ScaleY = s;
    }

    private bool InGrip(PointerEventArgs e)
    {
        if (_strip is null) return false;
        var y = e.GetPosition(_strip).Y;
        return y >= _strip.Bounds.Height - GripHeight && y <= _strip.Bounds.Height + 1;
    }

    private double PointerY(PointerEventArgs e) =>
        e.GetPosition(TopLevel.GetTopLevel(this) as Visual ?? this).Y;

    private void OnStripMoved(object? sender, PointerEventArgs e)
    {
        if (_strip is null) return;
        if (_dragging)
        {
            var dy = PointerY(e) - _startY;
            ToolbarSize.Preview(_startScale * (_startHeight + dy) / _startHeight);
            e.Handled = true;
            return;
        }
        _strip.Cursor = InGrip(e) ? GripCursor : null;
    }

    private void OnStripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_strip is null || !InGrip(e) || !e.GetCurrentPoint(_strip).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount >= 2)
        {
            _dragging = false;
            ToolbarSize.Reset();
            return;
        }
        _startScale  = ToolbarSize.Scale;
        _startHeight = Math.Max(Bounds.Height, 1);
        _startY      = PointerY(e);
        _dragging    = true;
        e.Pointer.Capture(_strip);
    }

    private void OnStripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        ToolbarSize.Commit(ToolbarSize.Scale);
        if (_strip is not null) _strip.Cursor = InGrip(e) ? GripCursor : null;
    }

    private void OnStripCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ToolbarSize.Commit(ToolbarSize.Scale);
    }

    private void OnStripExited(object? sender, PointerEventArgs e)
    {
        if (!_dragging && _strip is not null) _strip.Cursor = null;
    }

    private static Cursor? _gripCursor;
    private static Cursor GripCursor => _gripCursor ??= new Cursor(StandardCursorType.SizeNorthSouth);
}
