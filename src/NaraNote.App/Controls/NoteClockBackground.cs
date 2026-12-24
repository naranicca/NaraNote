using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace NaraNote.App.Controls;

public sealed class NoteClockBackground : FrameworkElement
{
    public static readonly DependencyProperty DialBrushProperty = DependencyProperty.Register(
        nameof(DialBrush), typeof(Brush), typeof(NoteClockBackground),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush DialBrush
    {
        get => (Brush)GetValue(DialBrushProperty);
        set => SetValue(DialBrushProperty, value);
    }

    private static readonly Pen MinuteRim = CreateRim(0.55);
    private static readonly Pen FiveMinuteRim = CreateRim(0.85);
    private static readonly Pen HourRim = CreateRim(1.2);
    private static readonly Pen TriangleRim = CreateRim(0.55);
    private static readonly Pen NumberRim = CreateRim(4.4);
    private static readonly Geometry Midnight = CreateGeometry("M -6,-4.2 L 6,-4.2 0,4.2 Z");
    private static readonly (int Hour, Geometry Shape)[] Numbers =
    [
        (3, CreateGeometry("""
            M50 6 C81 6 92 8 92 28 C92 35 89 39 83 42 C91 44 94 48 94 57 C94 77 84 80 51 80
            C16 80 6 77 6 57 V53 H29 C29 62 32 63 51 63 C67 63 70 62 70 55 C70 50 67 49 58 49
            H43 V36 H58 C67 36 69 35 69 29 C69 22 66 21 50 21 C32 21 30 23 30 32 H7 V29 C7 10 17 6 50 6 Z
            """)),
        (6, CreateGeometry("""
            F0 M51 6 C80 6 91 8 91 27 H68 C67 22 64 21 51 21 C33 21 30 24 30 35 V40
            C35 35 42 33 55 33 C84 33 93 38 93 55 C93 76 83 80 53 80 H46 C13 80 7 75 7 54
            V34 C7 11 15 6 51 6 Z M50 47 C34 47 30 49 30 55 C30 61 33 62 50 62
            C67 62 69 61 69 55 C69 49 66 47 50 47 Z
            """)),
        (9, CreateGeometry("""
            F0 M50 6 C84 6 93 10 93 35 V49 C93 74 87 80 49 80 C17 80 6 78 6 63 V57 H29
            C30 62 34 63 49 63 C66 63 69 61 69 49 V44 C64 50 58 52 44 52
            C16 52 7 47 7 30 C7 10 17 6 50 6 Z M49 21 C33 21 30 23 30 31
            C30 37 33 38 49 38 C66 38 69 37 69 30 C69 23 66 21 49 21 Z
            """))
    ];
    private static readonly int[] BatonHours = [1, 2, 4, 5, 7, 8, 10, 11];

    // These transforms stay in the drawing so each tick only rotates the hands.
    private readonly RotateTransform _hourHand = new();
    private readonly RotateTransform _minuteHand = new();
    private readonly RotateTransform _secondHand = new();
    private double[] _reminderAngles = [];
    private bool _dimmed;

    internal void SetDimmed(bool dimmed)
    {
        if (_dimmed == dimmed) return;
        _dimmed = dimmed;
        InvalidateVisual();
    }

    internal void SetReminderAngles(double[] angles)
    {
        if (_reminderAngles.AsSpan().SequenceEqual(angles)) return;
        _reminderAngles = angles;
        InvalidateVisual();
    }

    internal void SetTime(DateTime time)
    {
        var seconds = time.Second;
        var minutes = time.Minute + seconds / 60d;
        _hourHand.Angle = time.Hour % 12 * 30 + minutes / 2;
        _minuteHand.Angle = minutes * 6;
        _secondHand.Angle = seconds * 6;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 16) return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var margin = Math.Max(6, size * .025);
        var halfWidth = center.X - margin;
        var halfHeight = center.Y - margin;
        var ink = DialBrush;

        Point MarkAt(double angle, double inset)
        {
            var radians = angle * Math.PI / 180;
            var dx = Math.Sin(radians);
            var dy = -Math.Cos(radians);
            var edge = Math.Min(halfWidth / Math.Abs(dx), halfHeight / Math.Abs(dy));
            var distance = edge - size * inset;
            return new Point(center.X + dx * distance, center.Y + dy * distance);
        }

        if (_dimmed) drawing.PushOpacity(0.19);
        for (var minute = 0; minute < 60; minute++)
        {
            var angle = minute * 6;
            var major = minute % 5 == 0;
            var width = major ? Math.Max(1.5, size * .0093) : Math.Max(1, size * .0056);
            DrawMark(drawing, ink, major ? FiveMinuteRim : MinuteRim, MarkAt(angle, 0),
                angle, width, size * (major ? .0355 : .0235), .3);
        }

        foreach (var hour in BatonHours)
        {
            var angle = hour * 30;
            DrawMark(drawing, ink, HourRim, MarkAt(angle, .09), angle, size * .0345, size * .1116, size * .006);
        }

        DrawEmblem(drawing, ink, TriangleRim, Midnight, MarkAt(0, .071), size / 100, new Point());
        foreach (var (hour, shape) in Numbers)
        {
            var scale = size * .13905 / 88;
            DrawEmblem(drawing, ink, NumberRim, shape, MarkAt(hour * 30, .105), scale, new Point(50, 43));
        }

        var handRimScale = Math.Max(1, size / 240);
        var handRim = CreateRim(2.6 * handRimScale);
        var handWidth = size * .032;
        var handEndRadius = handWidth / 2;
        var pinRadius = size * .0299;
        // The stroke extends past the hand's geometry by half its thickness.
        var handInnerEnd = -pinRadius - handRim.Thickness / 2;

        drawing.PushTransform(new TranslateTransform(center.X, center.Y));
        DrawHand(drawing, ink, _hourHand, handWidth, size * .29, handInnerEnd, handEndRadius, handRim);
        DrawHand(drawing, ink, _minuteHand, handWidth, size * .42, handInnerEnd, handEndRadius, handRim);
        DrawHand(drawing, handRim.Brush, _secondHand, Math.Max(1, size * .0054), size * .45, size * .07);
        drawing.DrawEllipse(handRim.Brush, null, new Point(), pinRadius, pinRadius);
        drawing.DrawEllipse(ink, null, new Point(), pinRadius * .79, pinRadius * .79);
        drawing.Pop();
        if (_dimmed) drawing.Pop();

        // Keep markers legible when note content dims the clock face.
        var markerRadius = Math.Clamp(size * .021, 3.5, 7);
        foreach (var angle in _reminderAngles)
            drawing.DrawEllipse(Brushes.Gray, null, MarkAt(angle, 0), markerRadius, markerRadius);
    }

    private static void DrawMark(DrawingContext drawing, Brush ink, Pen rim, Point position,
        double angle, double width, double height, double corner)
    {
        var bounds = new Rect(position.X - width / 2, position.Y - height / 2, width, height);
        drawing.PushTransform(new RotateTransform(angle, position.X, position.Y));
        drawing.DrawRoundedRectangle(ink, rim, bounds, corner, corner);
        drawing.Pop();
    }

    private static void DrawEmblem(DrawingContext drawing, Brush ink, Pen rim, Geometry geometry,
        Point position, double scale, Point origin)
    {
        drawing.PushTransform(new TranslateTransform(position.X - origin.X * scale, position.Y - origin.Y * scale));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        drawing.DrawGeometry(null, rim, geometry);
        drawing.DrawGeometry(ink, null, geometry);
        drawing.Pop();
        drawing.Pop();
    }

    private static void DrawHand(DrawingContext drawing, Brush ink, RotateTransform rotation,
        double width, double length, double innerEnd, double cornerRadius = 0, Pen? rim = null)
    {
        var bounds = new Rect(-width / 2, -length, width, length + innerEnd);
        drawing.PushTransform(rotation);
        if (rim is not null)
            drawing.DrawRoundedRectangle(null, rim, bounds, cornerRadius, cornerRadius);
        drawing.DrawRoundedRectangle(ink, null, bounds, cornerRadius, cornerRadius);
        drawing.Pop();
    }

    private static Pen CreateRim(double thickness)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(133, 133, 133)), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Geometry CreateGeometry(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }
}
