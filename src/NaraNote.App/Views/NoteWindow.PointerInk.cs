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
    private const uint PointerFlagCanceled = 0x00008000;
    private const uint PenFlagInverted = 0x02, PenFlagEraser = 0x04, PenMaskPressure = 0x01;
    private uint? _inkPointerId;
    private PointerPenInfo[] _penHistory = [];

    private IntPtr NoteInputWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // A native pen contact may never raise a routed StylusDown. Release the alarm
        // before classifying the input as text, window manipulation, or ink.
        if (message is WmLeftButtonDown or WmLeftButtonDoubleClick or WmPointerDown)
            BeginReminderPress();
        else if (message is WmLeftButtonUp or WmPointerUp)
            QueueReminderPressCompletion();

        if (message is not (WmPointerDown or WmPointerUpdate or WmPointerUp or WmPointerLeave or WmPointerCaptureChanged))
            return IntPtr.Zero;

        var pointerId = (uint)(wParam.ToInt64() & 0xffff);
        if (message == WmPointerDown)
        {
            if ((IsDrawingToolActive() || _stylusResizeActive) && GetPointerPenInfo(pointerId, out var first))
                handled = BeginPointerInk(pointerId, first);
        }
        else if (_inkPointerId == pointerId)
        {
            if (message is WmPointerLeave or WmPointerCaptureChanged)
                EndPointerInk();
            else
            {
                if (GetPointerPenInfo(pointerId, out var latest))
                {
                    if ((latest.Pointer.Flags & PointerFlagCanceled) != 0) EndPointerInk();
                    else AddPointerInkHistory(pointerId, latest, penUp: message == WmPointerUp);
                }
                if (message == WmPointerUp) EndPointerInk();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private bool BeginPointerInk(uint pointerId, PointerPenInfo sample)
    {
        var screen = sample.ScreenPoint;
        var atWindow = PointFromScreen(screen);
        // Header controls and grips still use the WPF input path. Windows implicitly captures a contact to this HWND.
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
        AddPointerInkSample(sample, penUp: false);
        return true;
    }

    private void AddPointerInkHistory(uint pointerId, PointerPenInfo latest, bool penUp)
    {
        var count = latest.Pointer.HistoryCount;
        if (_strokeCanvas is not null || _inkEraser is not null)
        {
            if (count > 1 && count <= 256)
            {
                if (count > _penHistory.Length) _penHistory = new PointerPenInfo[count];
                if (GetPointerPenInfoHistory(pointerId, ref count, _penHistory))
                {
                    // The native API returns the newest sample first.
                    for (var i = (int)Math.Min(count, (uint)_penHistory.Length) - 1; i > 0; i--)
                        AddPointerInkSample(_penHistory[i], penUp: false);
                }
            }
            AddPointerInkSample(latest, penUp);
            if (!penUp && _strokeCanvas == Ink) AutoExpandForInk(Surface.PointFromScreen(latest.ScreenPoint));
        }
    }

    private void AddPointerInkSample(PointerPenInfo sample, bool penUp)
    {
        var screen = sample.ScreenPoint;
        if (_strokeCanvas is { } canvas)
        {
            var point = canvas.PointFromScreen(screen);
            var pressure = (sample.Mask & PenMaskPressure) != 0 ? Math.Min(sample.Pressure, 1024) / 1024f : .5f;
            AppendPenPoints(canvas, [new StylusPoint(point.X, point.Y, pressure)], penUp);
        }
        else
        {
            _inkEraser?.AddPoint(Ink.PointFromScreen(screen));
            _highlighterEraser?.AddPoint(Highlighter.PointFromScreen(screen));
        }
    }

    private void EndPointerInk()
    {
        if (_inkPointerId is null) return;
        _inkPointerId = null;
        FinishSurfaceInk();
        FinishReminderPress(moved: false);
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

        public readonly Point ScreenPoint => new(Pointer.Location.X, Pointer.Location.Y);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerPenInfo(uint pointerId, out PointerPenInfo penInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerPenInfoHistory(uint pointerId, ref uint entriesCount, [Out] PointerPenInfo[] penInfo);
}
