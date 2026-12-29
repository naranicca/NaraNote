using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using NaraNote.App.Controls;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private StylusDevice? _surfaceInkPen;
    private StylusDevice? _lastSurfaceInkPen;
    private NoteInkCanvas? _strokeCanvas;
    private Stroke? _liveStroke;
    private IncrementalStrokeHitTester? _inkEraser;
    private IncrementalStrokeHitTester? _highlighterEraser;
    private IncrementalStrokeHitTester? _textEraser;
    private bool _mouseInkActive;

    private bool IsEraserMode => Ink.EditingMode == InkCanvasEditingMode.EraseByStroke;

    private void InitializeInkInput()
    {
        Surface.PreviewStylusDown += Surface_PreviewStylusDown;
        Surface.PreviewStylusMove += Surface_PreviewStylusMove;
        Surface.PreviewStylusUp += Surface_PreviewStylusUp;
        AddHandler(Stylus.StylusOutOfRangeEvent, new StylusEventHandler((_, e) =>
        {
            if (e.StylusDevice == _surfaceInkPen) FinishSurfaceInk();
        }));
        Surface.LostStylusCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, Surface) && e.StylusDevice == _surfaceInkPen)
                FinishSurfaceInk();
        };
        Surface.PreviewMouseDown += Surface_InkMouseDown;
        Surface.PreviewMouseMove += Surface_InkMouseMove;
        Surface.PreviewMouseUp += Surface_InkMouseUp;
        Surface.LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, Surface) && _mouseInkActive)
                FinishSurfaceInk();
        };
        Ink.LostStylusCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, Ink)) CancelInkObjectDrag();
        };
    }

    private bool IsOverSearchBar(InputEventArgs e) =>
        e.OriginalSource is DependencyObject source && IsSearchBarElement(source);

    private bool IsSearchBarElement(DependencyObject source) => ReferenceEquals(source, SearchBar) || SearchBar.IsAncestorOf(source);

    private NoteInkCanvas? GetDrawingCanvas() => Ink.EditingMode == InkCanvasEditingMode.Ink ? Ink
        : Highlighter.EditingMode == InkCanvasEditingMode.Ink ? Highlighter : null;

    private void Surface_PreviewStylusDown(object sender, StylusDownEventArgs e)
    {
        if (!IsPenStylusDevice(e.StylusDevice))
        {
            if (e.OriginalSource is DependencyObject source && FindAncestor<InkCanvas>(source) == Ink)
                Ink_PreviewStylusDownForObjectSelection(sender, e);
            return;
        }

        FinishSurfaceInk();
        _lastSurfaceInkPen = null;
        if (IsOverSearchBar(e)) return;
        var canvas = GetDrawingCanvas();
        if (canvas is null && !IsEraserMode) return;
        if (canvas == Ink && !e.Inverted)
        {
            Ink_PreviewStylusDownForObjectSelection(sender, e);
            if (e.Handled) return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _lastSurfaceInkPen = e.StylusDevice;
                Ink.ClearDynamicInk();
                PlaceStraightInkPoint(e.GetPosition(Ink));
                e.Handled = true;
                return;
            }
        }

        if (!e.StylusDevice.Capture(Surface)) return;
        _surfaceInkPen = _lastSurfaceInkPen = e.StylusDevice;
        canvas?.ClearDynamicInk();
        if (canvas is null || e.Inverted)
        {
            BeginErasing();
            AddEraserPacket(e);
        }
        else
        {
            _strokeCanvas = canvas;
            _inkInputActive = true;
            AddPenPacket(e);
        }
        // Keep InkCanvas from collecting a second stroke for the same pen press.
        e.Handled = true;
    }

    private void Surface_PreviewStylusMove(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice != _surfaceInkPen) return;
        if (_strokeCanvas is not null)
        {
            AddPenPacket(e);
            if (_strokeCanvas == Ink) AutoExpandForInk(e.GetPosition(Surface));
        }
        else AddEraserPacket(e);
        e.Handled = true;
    }

    private void Surface_PreviewStylusUp(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice != _surfaceInkPen) return;
        if (_strokeCanvas is not null) AddPenPacket(e, penUp: true);
        else AddEraserPacket(e);
        FinishSurfaceInk();
    }

    private void AddPenPacket(StylusEventArgs e, bool penUp = false)
    {
        if (_strokeCanvas is { } canvas) AppendPenPoints(canvas, e.GetStylusPoints(canvas), penUp);
    }

    private void AppendPenPoints(NoteInkCanvas canvas, IEnumerable<StylusPoint> samples, bool penUp)
    {
        var points = new StylusPointCollection();
        var previous = _liveStroke?.StylusPoints.LastOrDefault();
        foreach (var sample in samples)
        {
            var pressure = penUp && sample.PressureFactor == 0 && previous is { } last
                ? last.PressureFactor : sample.PressureFactor;
            var point = new StylusPoint(sample.X, sample.Y, pressure);
            if (previous is { } existing && existing == point) continue;
            points.Add(point);
            previous = point;
        }
        if (points.Count == 0) return;
        if (_liveStroke is { } stroke)
        {
            stroke.StylusPoints.Add(points);
            return;
        }
        if (canvas == Highlighter && TryAppendTextHighlight(points)) return;
        _liveStroke = new Stroke(points, canvas.DefaultDrawingAttributes.Clone());
        canvas.Strokes.Add(_liveStroke);
    }

    private void BeginErasing()
    {
        _inkEraser = CreateEraser(Ink);
        _highlighterEraser = CreateEraser(Highlighter);
        _textEraser = _textHighlights.CreateEraser(Highlighter, Highlighter.EraserShape, () => _vm.Touch());
    }

    private IncrementalStrokeHitTester CreateEraser(InkCanvas canvas)
    {
        var tester = canvas.Strokes.GetIncrementalStrokeHitTester(canvas.EraserShape);
        tester.StrokeHit += (_, e) =>
        {
            if (canvas.Strokes.Remove(e.HitStroke))
                RecordErasedStroke(e.HitStroke);
        };
        return tester;
    }

    private void AddEraserPacket(StylusEventArgs e)
    {
        _inkEraser?.AddPoints(e.GetStylusPoints(Ink));
        var points = e.GetStylusPoints(Highlighter);
        _highlighterEraser?.AddPoints(points);
        _textEraser?.AddPoints(points);
    }

    private void AddMouseInkPoint(MouseEventArgs e)
    {
        if (_strokeCanvas == Highlighter)
        {
            var point = e.GetPosition(Highlighter);
            AppendPenPoints(Highlighter, [new StylusPoint(point.X, point.Y)], penUp: false);
            return;
        }
        _inkEraser?.AddPoint(e.GetPosition(Ink));
        AddHighlighterEraserPoint(e.GetPosition(Highlighter));
    }

    private void AddHighlighterEraserPoint(System.Windows.Point point)
    {
        _highlighterEraser?.AddPoint(point);
        _textEraser?.AddPoint(point);
    }

    private bool SwallowInkMouse(MouseEventArgs e)
    {
        // WM_POINTER can promote the final click after PreviewStylusUp released capture.
        if (_lastSurfaceInkPen is null || e.StylusDevice != _lastSurfaceInkPen || IsOverSearchBar(e)) return false;
        e.Handled = true;
        return true;
    }

    private void Surface_InkMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SwallowInkMouse(e) || IsOverSearchBar(e) || e.ChangedButton != MouseButton.Left) return;
        if (!IsEraserMode && Highlighter.EditingMode != InkCanvasEditingMode.Ink) return;
        FinishSurfaceInk();
        if (!Surface.CaptureMouse()) return;
        _mouseInkActive = true;
        if (IsEraserMode) BeginErasing();
        else
        {
            _strokeCanvas = Highlighter;
            _inkInputActive = true;
        }
        AddMouseInkPoint(e);
        e.Handled = true;
    }

    private void Surface_InkMouseMove(object sender, MouseEventArgs e)
    {
        if (SwallowInkMouse(e) || !_mouseInkActive) return;
        if (e.LeftButton == MouseButtonState.Pressed) AddMouseInkPoint(e);
        else FinishSurfaceInk();
        e.Handled = true;
    }

    private void Surface_InkMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (SwallowInkMouse(e) || !_mouseInkActive || e.ChangedButton != MouseButton.Left) return;
        AddMouseInkPoint(e);
        FinishSurfaceInk();
        FinishReminderPress(moved: false);
        e.Handled = true;
    }

    private void ResetSurfaceInkInput()
    {
        FinishSurfaceInk();
        _lastSurfaceInkPen = null;
    }

    private void FinishSurfaceInk(bool discardStroke = false)
    {
        var pen = _surfaceInkPen;
        var canvas = _strokeCanvas;
        var stroke = _liveStroke;
        var erasing = _inkEraser is not null;
        var mouseInkActive = _mouseInkActive;
        if (pen is null && canvas is null && stroke is null && !erasing) return;

        _surfaceInkPen = null;
        _mouseInkActive = false;
        _strokeCanvas = null;
        _liveStroke = null;
        _inkEraser?.EndHitTesting();
        _highlighterEraser?.EndHitTesting();
        _textEraser?.EndHitTesting();
        _inkEraser = _highlighterEraser = _textEraser = null;
        _inkInputActive = false;

        if (pen?.Captured == Surface) pen.Capture(null);
        if (mouseInkActive && Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        if (_highlightRows.Count > 0)
        {
            FinishTextHighlight(discardStroke);
            return;
        }
        if (stroke is null) return;
        if (discardStroke)
        {
            canvas?.Strokes.Remove(stroke);
            return;
        }
        if (canvas == Ink) ProcessInkStroke(stroke);
        else ProcessHighlighterStroke(stroke);
    }
}
