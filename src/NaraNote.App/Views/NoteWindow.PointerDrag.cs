using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private const uint PenFlagBarrel = 0x01;
    private const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    private uint? _pointerTitleDragId;
    private NativePoint _pointerTitleStartPen, _pointerTitleStartWindow, _pointerTitleLastWindow;
    private uint? _pointerResizeId;
    private int _pointerResizeEdge;
    private NativePoint _pointerResizeStartPen;
    private Rect _pointerResizeStartBounds, _pointerResizeLastBounds;
    private Size _pointerResizeMinimum;

    private bool BeginPointerResize(IntPtr hwnd, uint pointerId, PointerPenInfo sample)
    {
        if (WindowState != WindowState.Normal || (sample.Flags & PenFlagBarrel) != 0) return false;
        var pixel = sample.Pointer.Location;
        var point = PointFromScreen(new Point(pixel.X, pixel.Y));
        if (!new Rect(0, 0, ActualWidth, ActualHeight).Contains(point) || IsPointerOverHeaderButton(point)) return false;
        var edge = GetPenResizeEdge(point);
        if (edge == 0 || !GetWindowRect(hwnd, out var bounds)) return false;

        if (_resizeEdge != 0) FinishResize(restoreInkNow: true);
        FinishPointerTitleDrag(canceled: true);
        FinishStylusWindowDrag();
        CancelStylusTextScroll();
        if (_inkPointerId is not null) EndPointerInk(canceled: true);
        else FinishSurfaceInk();
        ResetShiftLineMode();

        // The contact keeps its HWND capture. Keep both the pen and window bounds in screen pixels.
        var dpi = VisualTreeHelper.GetDpi(this);
        _pointerResizeMinimum = new Size(Math.Ceiling(MinWidth * dpi.DpiScaleX), Math.Ceiling(MinHeight * dpi.DpiScaleY));
        _pointerResizeStartBounds = _pointerResizeLastBounds =
            new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        _pointerResizeStartPen = pixel;
        _pointerResizeEdge = edge;
        _pointerResizeId = pointerId;
        Mouse.OverrideCursor = CursorForEdge(edge);
        return true;
    }

    private bool ProcessPointerResize(IntPtr hwnd, int message, uint pointerId)
    {
        if (message is WmPointerUp or WmPointerLeave or WmPointerCaptureChanged)
        {
            FinishPointerResize();
            return true;
        }
        if (GetPointerPenInfo(pointerId, out var latest))
        {
            var flags = latest.Pointer.Flags;
            if ((flags & PointerFlagCanceled) != 0) FinishPointerResize();
            else if ((flags & PointerFlagInContact) != 0) MovePointerResize(hwnd, latest.Pointer.Location);
        }
        return true;
    }

    private void MovePointerResize(IntPtr hwnd, NativePoint pen)
    {
        var bounds = GetResizedBounds(_pointerResizeStartBounds, _pointerResizeEdge,
            (double)pen.X - _pointerResizeStartPen.X, (double)pen.Y - _pointerResizeStartPen.Y,
            _pointerResizeMinimum.Width, _pointerResizeMinimum.Height);
        if (bounds == _pointerResizeLastBounds) return;
        if (SetWindowPos(hwnd, IntPtr.Zero, (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height,
            SwpNoZOrder | SwpNoActivate))
            _pointerResizeLastBounds = bounds;
    }

    private void FinishPointerResize()
    {
        if (_pointerResizeId is null) return;
        _pointerResizeId = null;
        _hoverResizeEdge = 0;
        Mouse.OverrideCursor = null;
        TouchLayout();
        FinishReminderPress(moved: true);
    }

    private bool BeginPointerTitleDrag(IntPtr hwnd, uint pointerId, PointerPenInfo sample)
    {
        if ((sample.Flags & PenFlagBarrel) != 0) return false;
        var pixel = sample.Pointer.Location;
        var point = PointFromScreen(new Point(pixel.X, pixel.Y));
        if (InputHitTest(point) is not DependencyObject hit ||
            (!ReferenceEquals(hit, TitleArea) && !TitleArea.IsAncestorOf(hit)) ||
            FindAncestor<Button>(hit) is not null || GetPenResizeEdge(point) != 0 ||
            !GetWindowRect(hwnd, out var bounds)) return false;

        // A pen contact already captures the pointer to this HWND on Windows.
        if (_stylusResizeActive) FinishResize(restoreInkNow: true);
        if (_inkPointerId is not null) EndPointerInk(canceled: true);
        FinishStylusWindowDrag();
        FinishPointerTitleDrag(canceled: true);
        _pointerTitleStartPen = pixel;
        _pointerTitleStartWindow = _pointerTitleLastWindow = new NativePoint { X = bounds.Left, Y = bounds.Top };
        _pointerTitleDragId = pointerId;
        return true;
    }

    private bool ProcessPointerTitleDrag(IntPtr hwnd, int message, uint pointerId)
    {
        if (message is WmPointerLeave or WmPointerCaptureChanged)
        {
            FinishPointerTitleDrag(canceled: true);
            return false;
        }

        if (GetPointerPenInfo(pointerId, out var latest))
        {
            if ((latest.Pointer.Flags & PointerFlagCanceled) != 0) FinishPointerTitleDrag(canceled: true);
            else MovePointerTitleDrag(hwnd, latest.Pointer.Location);
        }
        if (message == WmPointerUp) FinishPointerTitleDrag();
        return true;
    }

    private void MovePointerTitleDrag(IntPtr hwnd, NativePoint pen)
    {
        var x = _pointerTitleStartWindow.X + pen.X - _pointerTitleStartPen.X;
        var y = _pointerTitleStartWindow.Y + pen.Y - _pointerTitleStartPen.Y;
        if (x == _pointerTitleLastWindow.X && y == _pointerTitleLastWindow.Y) return;
        if (SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
            _pointerTitleLastWindow = new NativePoint { X = x, Y = y };
    }

    private void FinishPointerTitleDrag(bool canceled = false)
    {
        if (_pointerTitleDragId is null) return;
        _pointerTitleDragId = null;
        var moved = Math.Abs(_pointerTitleLastWindow.X - _pointerTitleStartWindow.X) > 2 ||
            Math.Abs(_pointerTitleLastWindow.Y - _pointerTitleStartWindow.Y) > 2;
        TouchLayout();
        FinishReminderPress(moved: canceled || moved);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
