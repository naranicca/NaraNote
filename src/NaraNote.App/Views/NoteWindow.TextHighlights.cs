using System.Windows;
using System.Windows.Input;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit.Rendering;
using NaraNote.App.Controls;
using NaraNote.Core.Models;
using Point = System.Windows.Point;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private readonly TextHighlightLayer _textHighlights;
    private readonly Dictionary<TextLine, HighlightRange> _highlightRows = [];
    private Point _lastHighlightPoint;
    private bool HasInk => Ink.Strokes.Count > 0 || Highlighter.Strokes.Count > 0 || _note.TextHighlights.Count > 0;

    private bool TryAppendTextHighlight(StylusPointCollection points)
    {
        var view = Editor.TextArea.TextView;
        if (!view.IsVisible || Editor.Document.TextLength == 0) return _highlightRows.Count > 0;
        view.EnsureVisualLines();

        // Translate through the viewport to account for padding, line numbers and scrolling.
        var toView = Highlighter.TransformToVisual(view);
        var viewport = new Rect(view.RenderSize);
        var changed = false;
        void Include(Point point)
        {
            var position = toView.Transform(point);
            if (!viewport.Contains(position) || HitText(view, position + view.ScrollOffset) is not { } hit) return;
            if (ObjectCanvas.Children.Count > 0 && ObjectCanvas.InputHitTest(Highlighter.TranslatePoint(point, ObjectCanvas)) != null)
                return;

            var (row, start, end) = hit;
            if (_highlightRows.TryGetValue(row, out var range))
            {
                if (start >= range.Start && end <= range.Start + range.Length) return;
                start = Math.Min(start, range.Start);
                end = Math.Max(end, range.Start + range.Length);
            }
            _highlightRows[row] = new HighlightRange(start, end - start);
            changed = true;
        }

        // Only the first contact chooses text or freehand. A miss starts a normal ink
        // stroke, so later packets bypass this method for the rest of that gesture.
        var index = 0;
        if (_highlightRows.Count == 0)
        {
            _lastHighlightPoint = points[index++].ToPoint();
            if (Ink.Strokes.Count > 0 && Ink.Strokes.HitTest(_lastHighlightPoint, Editor.FontSize * .5).Count > 0)
                return false;
            Include(_lastHighlightPoint);
            if (!changed) return false;
        }

        // Interpolate sparse packets so a fast drag also covers intermediate rows.
        var step = Math.Min(3, Editor.FontSize / 4);
        for (; index < points.Count; index++)
        {
            var current = points[index].ToPoint();
            var delta = current - _lastHighlightPoint;
            var length = delta.Length;
            for (var distance = step; distance < length; distance += step)
                Include(_lastHighlightPoint + delta * (distance / length));
            Include(current);
            _lastHighlightPoint = current;
        }
        if (changed)
            _textHighlights.Preview(Highlighter.DefaultDrawingAttributes.Color, _highlightRows.Values);
        return true;
    }

    private void FinishTextHighlight(bool discard)
    {
        _highlightRows.Clear();
        _textHighlights.FinishPreview(discard);
        if (!discard) _vm.Touch();
    }

    private static (TextLine Row, int Start, int End)? HitText(TextView view, Point position)
    {
        var line = view.GetVisualLineFromVisualTop(position.Y);
        if (line == null) return null;
        var row = line.GetTextLineByVisualYPosition(position.Y);
        // WPF snaps blank margins to a caret. Only accept points in the actual text.
        if (position.X < row.Start || position.X >= row.Start + row.Width ||
            position.Y < line.GetTextLineVisualYPosition(row, VisualYPosition.TextTop) ||
            position.Y >= line.GetTextLineVisualYPosition(row, VisualYPosition.TextBottom)) return null;

        var hit = row.GetCharacterHitFromDistance(position.X);
        var next = row.GetNextCaretCharacterHit(new CharacterHit(hit.FirstCharacterIndex, 0));
        var start = line.FirstDocumentLine.Offset + line.GetRelativeOffset(hit.FirstCharacterIndex);
        var endColumn = Math.Min(line.VisualLength, next.FirstCharacterIndex + next.TrailingLength);
        var end = line.FirstDocumentLine.Offset + line.GetRelativeOffset(endColumn);
        if (end <= start || char.IsWhiteSpace(view.Document.GetCharAt(start))) return null;
        return (row, start, end);
    }
}
