using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using NaraNote.Core.Commands;
using NaraNote.Core.Models;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace NaraNote.App.Controls;

internal sealed class TextHighlightLayer : IBackgroundRenderer
{
    private readonly TextView _view;
    private readonly NoteData _note;
    private readonly UndoManager _history;
    private readonly List<Mark> _marks = [];
    private Mark? _preview;

    public KnownLayer Layer => KnownLayer.Background;

    public TextHighlightLayer(TextView view, NoteData note, UndoManager history)
    {
        _view = view;
        _note = note;
        _history = history;
        view.BackgroundRenderers.Add(this);
        view.Document.Changing += DocumentChanging;
        Load(note.TextHighlights);
    }

    public void Load(List<TextHighlightData>? highlights)
    {
        _marks.Clear();
        foreach (var data in highlights ?? [])
        {
            if (data?.Ranges == null || string.IsNullOrEmpty(data.Color)) continue;
            var ranges = data.Ranges.Where(range => range.Start >= 0 && range.Length > 0 &&
                range.Start <= _view.Document.TextLength - range.Length).ToArray();
            if (ranges.Length == 0) continue;
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(data.Color);
                _marks.Add(new Mark(_view.Document, color, ranges));
            }
            catch (FormatException) { continue; }
        }
        Refresh();
    }

    public void Preview(Color color, IEnumerable<HighlightRange> ranges)
    {
        _preview = new Mark(_view.Document, color, ranges.OrderBy(range => range.Start).ToArray());
        _view.InvalidateLayer(Layer);
    }

    public void FinishPreview(bool discard)
    {
        if (_preview is not { } mark) return;
        _preview = null;
        if (discard)
        {
            _view.InvalidateLayer(Layer);
            return;
        }
        _history.Execute(new DelegateCommand(() => Insert(mark, _marks.Count), () => Remove(mark)));
    }

    private void Insert(Mark mark, int index)
    {
        _marks.Insert(index, mark);
        Refresh();
    }

    private void Remove(Mark mark)
    {
        _marks.Remove(mark);
        Refresh();
    }

    private void Refresh()
    {
        SaveRanges();
        _view.InvalidateLayer(Layer);
    }

    public void SaveRanges()
    {
        if (_marks.Count == 0 && _note.TextHighlights is { Count: 0 }) return;
        var highlights = new List<TextHighlightData>(_marks.Count);
        foreach (var mark in _marks)
        {
            var ranges = mark.Segments.Where(segment => segment.Length > 0)
                .Select(segment => new HighlightRange(segment.Offset, segment.Length)).ToArray();
            if (ranges.Length > 0) highlights.Add(new TextHighlightData(mark.Brush.Color.ToString(), ranges));
        }
        _note.TextHighlights = highlights;
    }

    private void DocumentChanging(object? sender, DocumentChangeEventArgs change)
    {
        var document = _view.Document;
        if (change.RemovalLength == 0 || !document.UndoStack.AcceptChanges) return;

        // Anchors track ordinary edits. A deletion can swallow an endpoint, so remember
        // it in the same undo group as the removed text, before AvalonEdit records it.
        foreach (var mark in _marks)
        {
            for (var i = 0; i < mark.Segments.Length; i++)
            {
                var segment = mark.Segments[i];
                if (segment.Length == 0 || segment.EndOffset <= change.Offset ||
                    segment.Offset >= change.Offset + change.RemovalLength) continue;
                document.UndoStack.PushOptional(new RestoreRange(document, mark, i, segment.Offset, segment.Length));
            }
        }
    }

    private sealed class RestoreRange(TextDocument document, Mark mark, int index, int start, int length) : IUndoableOperation
    {
        public void Undo() => mark.Segments[index] = new AnchorSegment(document, start, length);
        public void Redo() { } // The repeated text edit moves the anchors again.
    }

    private sealed class Mark
    {
        public SolidColorBrush Brush { get; }
        public AnchorSegment[] Segments { get; }

        public Mark(TextDocument document, Color color, HighlightRange[] ranges)
        {
            Brush = new SolidColorBrush(color);
            Brush.Freeze();
            Segments = ranges.Select(range => new AnchorSegment(document, range.Start, range.Length)).ToArray();
        }
    }

    private IEnumerable<(Mark Mark, Rect Bounds)> VisibleRects()
    {
        if (!_view.VisualLinesValid || _view.VisualLines.Count == 0) yield break;
        var start = _view.VisualLines[0].FirstDocumentLine.Offset;
        var end = _view.VisualLines[^1].LastDocumentLine.EndOffset;
        foreach (var mark in _preview == null ? _marks : _marks.Append(_preview))
        {
            foreach (var segment in mark.Segments)
            {
                if (segment.Length == 0 || segment.EndOffset <= start || segment.Offset >= end) continue;
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(_view, segment))
                    if (rect.Width > 0) yield return (mark, rect);
            }
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        foreach (var (mark, rect) in VisibleRects())
            drawingContext.DrawRectangle(mark.Brush, null, rect);
    }

    // Give WPF's continuous eraser the same rectangles that are currently painted.
    // These temporary strokes never enter the ink canvas or the saved note.
    public IncrementalStrokeHitTester? CreateEraser(UIElement canvas, StylusShape shape, Action changed)
    {
        if (_marks.Count == 0) return null;
        _view.EnsureVisualLines();
        var targets = new StrokeCollection();
        var owners = new Dictionary<Stroke, Mark>();
        foreach (var (mark, rect) in VisibleRects())
        {
            var center = _view.TranslatePoint(new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2), canvas);
            var points = new StylusPointCollection { new StylusPoint(center.X, center.Y) };
            var target = new Stroke(points, new DrawingAttributes
            {
                StylusTip = StylusTip.Rectangle, Width = rect.Width, Height = rect.Height, IgnorePressure = true
            });
            targets.Add(target);
            owners.Add(target, mark);
        }
        if (targets.Count == 0) return null;
        var tester = targets.GetIncrementalStrokeHitTester(shape);
        tester.StrokeHit += (_, e) =>
        {
            var mark = owners[e.HitStroke];
            var index = _marks.IndexOf(mark);
            if (index < 0) return;
            _history.Execute(new DelegateCommand(() => Remove(mark), () => Insert(mark, index)));
            changed();
        };
        return tester;
    }
}
