using System.Windows;
using System.Windows.Controls.Primitives;
using ICSharpCode.AvalonEdit.Editing;
using NaraNote.Core.Utilities;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private sealed record NoteTouch(TouchGesture Gesture, Point Start, Button? Button, int Anchor, double? ScrollOffset);
    private NoteTouch? _touch;

    private bool BeginPointerTouch(IntPtr hwnd, uint pointerId, PointerInfo contact)
    {
        var point = PointFromScreen(new Point(contact.Location.X, contact.Location.Y));
        if ((contact.Flags & PointerFlagPrimary) == 0)
        {
            if (_touch is null || _touch.Gesture.Contains(TouchMouseId)) return false;
            _touch.Gesture.Add(pointerId, point.X, point.Y);
            return true;
        }

        CancelTouch();
        if (_markerPen is not null || _inkPointerId is not null || _inkInputActive ||
            _pointerResizeId is not null || _pointerTitleDragId is not null)
            return false;

        return BeginPointerResize(hwnd, pointerId, contact.Location, touch: true) ||
            BeginPointerTitleDrag(hwnd, pointerId, contact.Location, touch: true) ||
            BeginTouch(pointerId, point);
    }

    private bool BeginTouch(uint id, Point point)
    {
        if (InputHitTest(point) is not DependencyObject hit) return false;
        var button = FindAncestor<Button>(hit);
        if (button is null || !TitleArea.IsAncestorOf(button))
        {
            if ((!ReferenceEquals(hit, Surface) && !Surface.IsAncestorOf(hit)) || IsSearchBarElement(hit) ||
                ObjectCanvas.IsAncestorOf(hit) || FindAncestor<ScrollBar>(hit) is not null)
                return false;
            button = null;
        }

        CancelStylusTextScroll();
        var pan = button is null && IsDrawingToolActive();
        var anchor = button is null && !pan ? TouchOffset(point) : 0;
        var gesture = new TouchGesture(id, point.X, point.Y, Environment.TickCount64);
        _touch = new NoteTouch(gesture, point, button, anchor, pan ? Editor.VerticalOffset : null);
        return true;
    }

    private void ProcessPointerTouch(int message, uint id, IntPtr lParam)
    {
        if (message is WmPointerLeave or WmPointerCaptureChanged)
        {
            CancelTouch();
            return;
        }

        var found = GetPointerInfo(id, out var contact);
        if (found && (contact.Flags & PointerFlagCanceled) != 0)
        {
            CancelTouch();
            return;
        }
        if (message == WmPointerUpdate && found && (contact.Flags & PointerFlagInContact) == 0) return;
        var pixel = found ? new Point(contact.Location.X, contact.Location.Y) : PointFromLParam(lParam);
        UpdateTouch(id, PointFromScreen(pixel), message == WmPointerUp);
    }

    private void UpdateTouch(uint id, Point point, bool released)
    {
        if (_touch is not { } touch) return;
        var action = touch.Gesture.Update(id, point.X, point.Y, released, Environment.TickCount64);
        if (touch.Gesture.IsComplete)
        {
            _touch = null;
            ReleaseTouchMouseCapture();
        }

        // Leave the selection and toolbar untouched until a tap or drag is confirmed.
        if (action == TouchAction.ContextMenu) OpenTouchContextMenu(touch.Start);
        else if (action is TouchAction.Drag or TouchAction.Tap)
        {
            if (touch.Button is { } button)
            {
                if (action == TouchAction.Tap && button.IsVisible && button.IsEnabled &&
                    InputHitTest(point) is DependencyObject hit && FindAncestor<Button>(hit) == button)
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (touch.ScrollOffset is double offset)
            {
                if (action == TouchAction.Drag) Editor.ScrollToVerticalOffset(offset - (point.Y - touch.Start.Y));
            }
            else
            {
                if (_selectedElement is not null) ClearObjectSelection();
                if (!Editor.TextArea.IsKeyboardFocused) FocusEditorTextArea(false);
                var anchor = Math.Min(touch.Anchor, Editor.Document.TextLength);
                var end = action == TouchAction.Drag ? TouchOffset(point) : anchor;
                Editor.TextArea.Selection = Selection.Create(Editor.TextArea, anchor, end);
                Editor.CaretOffset = end;
                Editor.TextArea.Caret.BringCaretToView();
            }
        }

        if (touch.Gesture.IsComplete) FinishReminderPress(moved: action != TouchAction.Tap);
    }

    private int TouchOffset(Point point)
    {
        var view = Editor.TextArea.TextView;
        var local = TranslatePoint(point, view) + view.ScrollOffset;
        if (local.Y < 0) return 0;
        return view.GetPosition(new Point(Math.Max(0, local.X), local.Y)) is { } position
            ? Editor.Document.GetOffset(position.Location) : Editor.Document.TextLength;
    }

    private void OpenTouchContextMenu(Point point)
    {
        var menu = Editor.ContextMenu;
        if (menu is null || menu.IsOpen) return;
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.RelativePoint;
        menu.HorizontalOffset = point.X;
        menu.VerticalOffset = point.Y;
        menu.Closed += RestorePlacement;
        menu.IsOpen = true;

        void RestorePlacement(object sender, RoutedEventArgs e)
        {
            menu.Closed -= RestorePlacement;
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
            menu.ClearValue(ContextMenu.PlacementProperty);
            menu.ClearValue(ContextMenu.HorizontalOffsetProperty);
            menu.ClearValue(ContextMenu.VerticalOffsetProperty);
        }
    }

    private void CancelTouch()
    {
        if (_touch is null) return;
        _touch = null;
        ReleaseTouchMouseCapture();
        FinishReminderPress(moved: true);
    }
}
