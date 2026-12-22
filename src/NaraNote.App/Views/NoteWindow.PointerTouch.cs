using System.Windows;
using System.Windows.Media;
using Point = System.Windows.Point;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private const double TouchDragThreshold = 6;
    private uint? _pointerTextTouchId;
    private NativePoint _pointerTextTouchStart;
    private DpiScale _pointerTextTouchDpi;
    private double _pointerTextTouchOffset;
    private bool _pointerTextTouchMoved;

    private bool BeginPointerTouch(IntPtr hwnd, uint pointerId, PointerInfo contact)
    {
        if ((contact.Flags & PointerFlagPrimary) == 0 || _inkPointerId is not null || _inkInputActive ||
            _pointerResizeId is not null || _pointerTitleDragId is not null || _pointerTextTouchId is not null)
            return false;

        return BeginPointerResize(hwnd, pointerId, contact.Location, touch: true) ||
            BeginPointerTitleDrag(hwnd, pointerId, contact.Location, touch: true) ||
            BeginPointerTextTouch(pointerId, contact.Location);
    }

    private bool BeginPointerTextTouch(uint pointerId, NativePoint pixel)
    {
        var point = PointFromScreen(new Point(pixel.X, pixel.Y));
        if (InputHitTest(point) is not DependencyObject hit ||
            (!ReferenceEquals(hit, Surface) && !Surface.IsAncestorOf(hit)) ||
            IsSearchBarElement(hit) || ObjectCanvas.IsAncestorOf(hit) || FindAncestor<ScrollBar>(hit) is not null)
            return false;

        CancelStylusTextScroll();
        _pointerTextTouchId = pointerId;
        _pointerTextTouchStart = pixel;
        _pointerTextTouchDpi = VisualTreeHelper.GetDpi(Editor);
        _pointerTextTouchOffset = Editor.VerticalOffset;
        _pointerTextTouchMoved = false;
        return true;
    }

    private bool ProcessPointerTextTouch(int message, uint pointerId)
    {
        if (message is WmPointerLeave or WmPointerCaptureChanged)
        {
            FinishPointerTextTouch(canceled: true);
            return true;
        }

        if (GetPointerInfo(pointerId, out var contact))
        {
            if ((contact.Flags & PointerFlagCanceled) != 0)
            {
                FinishPointerTextTouch(canceled: true);
                return true;
            }
            if (message == WmPointerUpdate && (contact.Flags & PointerFlagInContact) != 0)
                MovePointerTextTouch(contact.Location);
        }
        if (message == WmPointerUp) FinishPointerTextTouch(canceled: false);
        return true;
    }

    private void MovePointerTextTouch(NativePoint pixel)
    {
        var dx = ((double)pixel.X - _pointerTextTouchStart.X) / _pointerTextTouchDpi.DpiScaleX;
        var dy = ((double)pixel.Y - _pointerTextTouchStart.Y) / _pointerTextTouchDpi.DpiScaleY;
        if (!_pointerTextTouchMoved && Math.Abs(dx) < TouchDragThreshold && Math.Abs(dy) < TouchDragThreshold) return;

        _pointerTextTouchMoved = true;
        Editor.ScrollToVerticalOffset(_pointerTextTouchOffset - dy);
    }

    private void FinishPointerTextTouch(bool canceled)
    {
        if (_pointerTextTouchId is null) return;
        _pointerTextTouchId = null;
        var isTap = !canceled && !_pointerTextTouchMoved;
        if (isTap && !IsDrawingToolActive())
        {
            var pixel = _pointerTextTouchStart;
            FocusEditorTextArea(false);
            Editor.TextArea.ClearSelection();
            if (Editor.GetPositionFromPoint(Editor.PointFromScreen(new Point(pixel.X, pixel.Y))) is { } position)
                Editor.TextArea.Caret.Position = position;
            else
                Editor.CaretOffset = Editor.Document.TextLength;
        }
        FinishReminderPress(moved: !isTap);
    }
}
