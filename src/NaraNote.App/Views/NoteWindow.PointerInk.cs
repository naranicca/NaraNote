using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Point = System.Windows.Point;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmLeftButtonDoubleClick = 0x0203;
    private const int WmPointerUpdate = 0x0245;
    private const int WmPointerDown = 0x0246;
    private const int WmPointerUp = 0x0247;
    private const int WmPointerLeave = 0x024A;
    private const int WmPointerCaptureChanged = 0x024C;
    private const uint PointerTypeTouch = 2;
    private const uint PointerFlagInContact = 0x00000004, PointerFlagPrimary = 0x00002000, PointerFlagCanceled = 0x00008000;
    private const uint PenFlagBarrel = 0x01, PenFlagInverted = 0x02, PenFlagEraser = 0x04, PenMaskPressure = 0x01;
    private uint? _inkPointerId;
    private sealed record MarkerPen(uint Id, double Angle, PointerPenInfo First, Point Start, bool Drawing);
    private MarkerPen? _markerPen;
    private PointerPenInfo[] _penHistory = [];

    private IntPtr NoteInputWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmCancelMode) CancelMarkerPen();
        // A native pointer contact may never raise a routed StylusDown. Release the alarm
        // before classifying the input as text, window manipulation, or ink.
        if (message is WmLeftButtonDown or WmLeftButtonDoubleClick or WmPointerDown)
            BeginReminderPress();
        else if (message is WmLeftButtonUp or WmPointerUp)
            QueueReminderPressCompletion();

        if (ProcessTouchMouse(message, wParam, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }

        if (message is not (WmPointerDown or WmPointerUpdate or WmPointerUp or WmPointerLeave or WmPointerCaptureChanged))
            return IntPtr.Zero;

        var pointerId = (uint)(wParam.ToInt64() & 0xffff);
        if (message == WmPointerDown)
        {
            if (GetPointerInfo(pointerId, out var contact) && contact.Type == PointerTypeTouch)
            {
                handled = BeginPointerTouch(hwnd, pointerId, contact);
            }
            else if (GetPointerPenInfo(pointerId, out var first))
            {
                CancelMarkerPen();
                CancelTouch();
                FinishPointerResize();
                var pixel = first.Pointer.Location;
                var windowDrag = (first.Flags & PenFlagBarrel) == 0 &&
                    (BeginPointerResize(hwnd, pointerId, pixel, touch: false) ||
                     BeginPointerTitleDrag(hwnd, pointerId, pixel, touch: false));
                handled = windowDrag ||
                    BeginMarkerPen(pointerId, first) ||
                    ((IsDrawingToolActive() || _stylusResizeActive) && BeginPointerInk(pointerId, first));
            }
        }
        else if (_pointerResizeId == pointerId)
        {
            handled = ProcessPointerResize(hwnd, message, pointerId);
        }
        else if (_pointerTitleDragId == pointerId)
        {
            handled = ProcessPointerTitleDrag(hwnd, message, pointerId);
        }
        else if (_touch?.Gesture.Contains(pointerId) == true)
        {
            ProcessPointerTouch(message, pointerId, lParam);
            handled = true;
        }
        else if (_markerPen is { } marker && marker.Id == pointerId)
        {
            var flags = (uint)(wParam.ToInt64() >> 16);
            if (message is WmPointerLeave or WmPointerCaptureChanged || (flags & PointerFlagCanceled) != 0)
                CancelMarkerPen();
            else if (GetPointerPenInfo(pointerId, out var sample))
                UpdateMarkerPen(marker, sample, message == WmPointerUp);
            else if (message == WmPointerUp)
            {
                // The up message still carries screen coordinates if the pen packet has expired.
                var pixel = PointFromLParam(lParam);
                sample.Pointer.Location = new NativePoint { X = (int)pixel.X, Y = (int)pixel.Y };
                sample.Pointer.Time = unchecked((uint)Environment.TickCount);
                UpdateMarkerPen(marker, sample, released: true);
            }
            handled = true;
        }
        else if (_inkPointerId == pointerId)
        {
            if (message is WmPointerLeave or WmPointerCaptureChanged)
                EndPointerInk();
            else
            {
                if (GetPointerPenInfo(pointerId, out var latest))
                {
                    // Windows abandoned this contact: drop the unfinished stroke instead of keeping it.
                    if ((latest.Pointer.Flags & PointerFlagCanceled) != 0) EndPointerInk(canceled: true);
                    else AddPointerInkHistory(pointerId, latest, penUp: message == WmPointerUp);
                }
                if (message == WmPointerUp) EndPointerInk();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    // WM_POINTER contacts consumed here never need a WPF mouse promotion to open the editor.
    private bool BeginMarkerPen(uint id, PointerPenInfo sample)
    {
        if (!_clockTimer.IsEnabled || _inkPointerId is not null || IsEraserMode || _stylusResizeActive ||
            (sample.Flags & (PenFlagBarrel | PenFlagInverted | PenFlagEraser)) != 0 ||
            (sample.Pointer.Flags & PointerFlagCanceled) != 0) return false;

        var screen = PenScreenPoint(sample);
        if (BackgroundClock.ReminderMarkerAt(BackgroundClock.PointFromScreen(screen)) is not { } angle ||
            InputHitTest(PointFromScreen(screen)) is not DependencyObject hit || !Surface.IsAncestorOf(hit) ||
            IsSearchBarElement(hit) || ObjectCanvas.IsAncestorOf(hit)) return false;

        var drawing = GetDrawingCanvas() is not null;
        if (drawing && (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ||
            FindInkObjectAt(Surface.PointFromScreen(screen)) is not null)) return false;

        CancelStylusTextScroll();
        var start = Editor.PointFromScreen(screen);
        _markerPen = new MarkerPen(id, angle, sample, start, drawing);
        if (!drawing) BeginPenTextDrag(start, unchecked((int)sample.Pointer.Time));
        return true;
    }

    private void UpdateMarkerPen(MarkerPen marker, PointerPenInfo sample, bool released)
    {
        if ((sample.Pointer.Flags & PointerFlagCanceled) != 0 ||
            (sample.Flags & (PenFlagBarrel | PenFlagInverted | PenFlagEraser)) != 0)
        {
            CancelMarkerPen();
            return;
        }
        if (!released && (sample.Pointer.Flags & PointerFlagInContact) == 0) return;
        var screen = PenScreenPoint(sample);
        var point = Editor.PointFromScreen(screen);
        if (marker.Drawing)
        {
            // Delay the first ink point so a tap leaves no dot. A drag keeps its starting point.
            var delta = point - marker.Start;
            if (Math.Abs(delta.X) >= StylusTextScrollDragThreshold || Math.Abs(delta.Y) >= StylusTextScrollDragThreshold)
            {
                _markerPen = null;
                if (BeginPointerInk(marker.Id, marker.First))
                {
                    AddPointerInkHistory(marker.Id, sample, released);
                    if (released) EndPointerInk();
                }
                return;
            }
        }
        else
        {
            // Windows already captures this pointer to the note.
            MovePenTextDrag(point, unchecked((int)sample.Pointer.Time), captureStylus: false);
        }
        if (!released) return;
        _markerPen = null;
        if (!marker.Drawing)
        {
            var scrolled = _stylusTextScrolling;
            FinishPenTextDrag();
            if (scrolled) return;
        }
        if (BackgroundClock.ReminderMarkerAt(BackgroundClock.PointFromScreen(screen)) != marker.Angle) return;

        // Let the pen-up message finish before a modal window takes focus.
        _reminderPressPending = false;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_clockTimer.IsEnabled) OpenMarkerReminder(marker.Angle, Surface.PointFromScreen(screen));
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CancelMarkerPen()
    {
        if (_markerPen is null) return;
        _markerPen = null;
        CancelStylusTextScroll();
        FinishReminderPress(moved: true);
    }

    private bool BeginPointerInk(uint pointerId, PointerPenInfo sample)
    {
        // Re-read the digitizer mapping on every contact so a display or tablet change is picked up.
        RefreshPenDeviceRects(sample.Pointer.SourceDevice);
        var screen = PenScreenPoint(sample);
        var atWindow = PointFromScreen(screen);
        // Header controls and grips stay on their own input paths.
        if (InputHitTest(atWindow) is not DependencyObject hit ||
            (!ReferenceEquals(hit, Surface) && !Surface.IsAncestorOf(hit)) ||
            IsSearchBarElement(hit) || GetPenResizeEdge(atWindow) != 0)
            return false;

        if (_stylusResizeActive) FinishResize(restoreInkNow: true);
        var canvas = GetDrawingCanvas();
        if (canvas is null && !IsEraserMode) return false;
        var erasing = canvas is null || (sample.Flags & (PenFlagInverted | PenFlagEraser)) != 0;
        if (canvas == Ink && !erasing && FindInkObjectAt(Surface.PointFromScreen(screen)) is not null)
            return false;

        if (_inkPointerId is not null) EndPointerInk();
        FinishSurfaceInk();
        _inkPointerId = pointerId;
        if (erasing) BeginErasing();
        else if (canvas == Ink && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            PlaceStraightInkPoint(Ink.PointFromScreen(screen));
        else
        {
            _strokeCanvas = canvas;
            _inkInputActive = true;
        }
        AddPointerInkSamples([sample], penUp: false);
        return true;
    }

    private void AddPointerInkHistory(uint pointerId, PointerPenInfo latest, bool penUp)
    {
        if (_strokeCanvas is null && _inkEraser is null) return;
        var samples = new List<PointerPenInfo>();
        var count = latest.Pointer.HistoryCount;
        if (count > 1 && count <= 256)
        {
            if (count > _penHistory.Length) _penHistory = new PointerPenInfo[count];
            if (GetPointerPenInfoHistory(pointerId, ref count, _penHistory))
            {
                // The native API returns the newest sample first; index 0 is `latest` itself.
                for (var i = (int)Math.Min(count, (uint)_penHistory.Length) - 1; i > 0; i--)
                    samples.Add(_penHistory[i]);
            }
        }
        samples.Add(latest);
        // One batch per message: every append re-renders the whole live stroke.
        AddPointerInkSamples(samples, penUp);
        if (!penUp && _strokeCanvas == Ink) AutoExpandForInk(Surface.PointFromScreen(PenScreenPoint(latest)));
    }

    private void AddPointerInkSamples(IReadOnlyList<PointerPenInfo> samples, bool penUp)
    {
        if (_strokeCanvas is { } canvas)
        {
            var points = new StylusPoint[samples.Count];
            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                var point = canvas.PointFromScreen(PenScreenPoint(sample));
                var pressure = (sample.Mask & PenMaskPressure) != 0 ? Math.Min(sample.Pressure, 1024) / 1024f : .5f;
                points[i] = new StylusPoint(point.X, point.Y, pressure);
            }
            AppendPenPoints(canvas, points, penUp);
            return;
        }
        foreach (var sample in samples)
        {
            var screen = PenScreenPoint(sample);
            _inkEraser?.AddPoint(Ink.PointFromScreen(screen));
            _highlighterEraser?.AddPoint(Highlighter.PointFromScreen(screen));
        }
    }

    private void EndPointerInk(bool canceled = false)
    {
        if (_inkPointerId is null) return;
        _inkPointerId = null;
        FinishSurfaceInk(discardStroke: canceled);
        // A canceled contact is not a deliberate tap, so it must not auto-hide a reminder note.
        FinishReminderPress(moved: canceled);
    }

    // ptPixelLocation is rounded to whole pixels, which loses the pen's sub-pixel precision and makes slow
    // handwriting look stepped. ptHimetricLocation keeps the precision; map it to screen pixels with the
    // digitizer's himetric range and the display area it covers. The result is used only while it agrees
    // with ptPixelLocation, so an unexpected mapping (or DPI virtualization) falls back to whole pixels.
    private IntPtr _penDevice;
    private bool _penRectsValid;
    private NativeRect _penDeviceRect, _penDisplayRect;

    private void RefreshPenDeviceRects(IntPtr device)
    {
        _penDevice = device;
        _penRectsValid = GetPointerDeviceRects(device, out _penDeviceRect, out _penDisplayRect)
            && _penDeviceRect.Right > _penDeviceRect.Left && _penDeviceRect.Bottom > _penDeviceRect.Top
            && _penDisplayRect.Right > _penDisplayRect.Left && _penDisplayRect.Bottom > _penDisplayRect.Top;
    }

    private Point PenScreenPoint(in PointerPenInfo sample)
    {
        var pixel = sample.Pointer.Location;
        if (sample.Pointer.SourceDevice != _penDevice) RefreshPenDeviceRects(sample.Pointer.SourceDevice);
        if (!_penRectsValid) return new Point(pixel.X, pixel.Y);
        var himetric = sample.Pointer.HimetricLocation;
        var x = _penDisplayRect.Left + (himetric.X - _penDeviceRect.Left)
            * (double)(_penDisplayRect.Right - _penDisplayRect.Left) / (_penDeviceRect.Right - _penDeviceRect.Left);
        var y = _penDisplayRect.Top + (himetric.Y - _penDeviceRect.Top)
            * (double)(_penDisplayRect.Bottom - _penDisplayRect.Top) / (_penDeviceRect.Bottom - _penDeviceRect.Top);
        return Math.Abs(x - pixel.X) <= 1.5 && Math.Abs(y - pixel.Y) <= 1.5 ? new Point(x, y) : new Point(pixel.X, pixel.Y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, FrameId, Flags;
        public IntPtr SourceDevice, WindowTarget;
        public NativePoint Location, HimetricLocation, RawLocation, RawHimetricLocation;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerPenInfo
    {
        public PointerInfo Pointer;
        public uint Flags, Mask, Pressure, Rotation;
        public int TiltX, TiltY;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerDeviceRects(IntPtr device, out NativeRect pointerDeviceRect, out NativeRect displayRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerInfo(uint pointerId, out PointerInfo pointerInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerPenInfo(uint pointerId, out PointerPenInfo penInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerPenInfoHistory(uint pointerId, ref uint entriesCount, [Out] PointerPenInfo[] penInfo);
}
