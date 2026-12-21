using System.Runtime.InteropServices;
using System.Windows;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private const uint PenFlagBarrel = 0x01;
    private const uint SwpNoSize = 0x0001, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    private uint? _pointerTitleDragId;
    private NativePoint _pointerTitleStartPen, _pointerTitleStartWindow, _pointerTitleLastWindow;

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
