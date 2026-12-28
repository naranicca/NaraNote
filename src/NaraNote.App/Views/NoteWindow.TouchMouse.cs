using System.Runtime.InteropServices;
using System.Windows;
using Point = System.Windows.Point;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private const int WmMouseMove = 0x0200, WmRightButtonDown = 0x0204, WmRightButtonUp = 0x0205;
    private const int WmCancelMode = 0x001F, WmCaptureChanged = 0x0215;
    private const uint TouchMouseId = uint.MaxValue; // WM_POINTER IDs occupy the low 16 bits.
    private IntPtr _touchMouseCapture;

    // Indirect tablets can send only mouse messages for finger taps and drags.
    // Identify these at button down, since the move/up messages may be untagged.
    private bool ProcessTouchMouse(int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmCancelMode || (message == WmCaptureChanged && _touchMouseCapture != IntPtr.Zero))
            CancelTouch();

        if (message is WmRightButtonDown or WmRightButtonUp)
        {
            if (!IsTouchMouseMessage()) return false;
            var point = TouchMousePoint(lParam);
            if (!IsNoteContextTarget(point)) return false;
            // Some drivers recognize two fingers after the primary press has arrived.
            // A right click supersedes that press, including a pending toolbar click.
            CancelTouch();
            if (message == WmRightButtonUp) OpenTouchContextMenu(point);
            return true;
        }

        if (message is WmLeftButtonDown or WmLeftButtonDoubleClick)
        {
            if (!IsTouchMouseMessage())
            {
                if (_touchMouseCapture != IntPtr.Zero) CancelTouch();
                return false;
            }
            if (_touch is not null && _touchMouseCapture == IntPtr.Zero) return true;
            var point = TouchMousePoint(lParam);
            CancelTouch();
            if (_markerPen is not null || _inkPointerId is not null || _inkInputActive || _pointerResizeId is not null ||
                _pointerTitleDragId is not null || (GetInteractiveResizeEdge(point) != 0 && !IsPointerOverHeaderButton(point)) ||
                !BeginTouch(TouchMouseId, point))
                return false;
            // WPF may not have activated its MouseDevice yet on the first click.
            _touchMouseCapture = _imeHwndSource!.Handle;
            SetCapture(_touchMouseCapture);
            return true;
        }

        if (_touchMouseCapture == IntPtr.Zero)
            return message == WmLeftButtonUp && _touch is not null && IsTouchMouseMessage();
        if (message is not (WmMouseMove or WmLeftButtonUp)) return false;
        if (message == WmMouseMove && (wParam.ToInt64() & 1) == 0)
        {
            CancelTouch();
            return false;
        }
        UpdateTouch(TouchMouseId, TouchMousePoint(lParam), message == WmLeftButtonUp);
        return true;
    }

    private bool IsNoteContextTarget(Point point) =>
        InputHitTest(point) is DependencyObject hit && !IsSearchBarElement(hit) && !ObjectCanvas.IsAncestorOf(hit) &&
        (ReferenceEquals(hit, TitleArea) || TitleArea.IsAncestorOf(hit) ||
         ReferenceEquals(hit, Surface) || Surface.IsAncestorOf(hit));

    private Point TouchMousePoint(IntPtr lParam) =>
        _imeHwndSource!.CompositionTarget.TransformFromDevice.Transform(PointFromLParam(lParam));

    private void ReleaseTouchMouseCapture()
    {
        var hwnd = _touchMouseCapture;
        _touchMouseCapture = IntPtr.Zero;
        if (hwnd != IntPtr.Zero && GetCapture() == hwnd) ReleaseCapture();
    }

    private static bool IsTouchMouseMessage()
    {
        // MI_WP_SIGNATURE with the touch bit set. The low seven bits are the cursor ID.
        const uint touchTag = 0xFF515780;
        if ((unchecked((uint)GetMessageExtraInfo().ToInt64()) & 0xFFFFFF80) == touchTag) return true;
        const uint touch = 4, touchpad = 16;
        return GetCurrentInputMessageSource(out var source) && source.DeviceType is touch or touchpad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputMessageSource
    {
        public uint DeviceType, OriginId;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCurrentInputMessageSource(out InputMessageSource source);

    [DllImport("user32.dll")]
    private static extern IntPtr GetMessageExtraInfo();

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
}
