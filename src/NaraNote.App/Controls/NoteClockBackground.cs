using System.Windows;
using System.Windows.Media;
using NaraNote.Core.Utilities;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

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

    private static readonly Brush RimBrush = CreateGrayBrush(1);
    private static readonly Brush ReminderBrush = CreateGrayBrush(.39);
    private static readonly Pen MinuteRim = CreateRim(0.55);
    private static readonly Pen FiveMinuteRim = CreateRim(0.85);
    private static readonly Pen HourRim = CreateRim(1.2);
    private static readonly Pen TriangleRim = CreateRim(0.55);
    private static readonly Pen NumberRim = CreateRim(4.4);
    private static readonly Geometry Midnight = CreateGeometry("M -6,-4.2 L 6,-4.2 0,4.2 Z");
    // Glyphs are ordered by digit, from 0 through 9, on the same coordinate grid.
    private static readonly Geometry[] NumeralGlyphs =
    [
        CreateGeometry("""
            F0 M50 6 C84 6 94 12 94 34 V52 C94 74 84 80 50 80 C16 80 6 74 6 52 V34 C6 12 16 6 50 6 Z
            M50 22 C33 22 30 24 30 35 V51 C30 61 33 64 50 64 C67 64 70 61 70 51 V35 C70 24 67 22 50 22 Z
            """),
        CreateGeometry("M39 6 H63 V64 H85 V80 H16 V64 H39 V27 L23 36 L14 22 Z"),
        CreateGeometry("""
            M50 6 C83 6 93 10 93 28 C93 42 85 48 68 51 L41 56 C33 57 30 59 30 63 H93 V80 H7 V66
            C7 51 15 45 32 42 L59 37 C67 36 70 34 70 29 C70 23 66 21 50 21 C34 21 30 23 30 31 H7 V28
            C7 10 18 6 50 6 Z
            """),
        CreateGeometry("""
            M50 6 C81 6 92 8 92 28 C92 35 89 39 83 42 C91 44 94 48 94 57 C94 77 84 80 51 80
            C16 80 6 77 6 57 V53 H29 C29 62 32 63 51 63 C67 63 70 62 70 55 C70 50 67 49 58 49
            H43 V36 H58 C67 36 69 35 69 29 C69 22 66 21 50 21 C32 21 30 23 30 32 H7 V29 C7 10 17 6 50 6 Z
            """),
        CreateGeometry("F0 M48 6 H76 V50 H93 V67 H76 V80 H53 V67 H6 V52 Z M53 28 L32 50 H53 Z"),
        CreateGeometry("""
            M11 6 H91 V22 H32 L30 36 C36 33 44 32 56 32 C83 32 94 38 94 55 C94 76 83 80 52 80
            C19 80 6 76 6 59 V57 H29 C29 62 34 64 51 64 C67 64 70 62 70 55 C70 48 65 46 51 46
            C40 46 34 47 30 49 H7 Z
            """),
        CreateGeometry("""
            F0 M51 6 C80 6 91 8 91 27 H68 C67 22 64 21 51 21 C33 21 30 24 30 35 V40
            C35 35 42 33 55 33 C84 33 93 38 93 55 C93 76 83 80 53 80 H46 C13 80 7 75 7 54
            V34 C7 11 15 6 51 6 Z M50 47 C34 47 30 49 30 55 C30 61 33 62 50 62
            C67 62 69 61 69 55 C69 49 66 47 50 47 Z
            """),
        CreateGeometry("M6 6 H93 V21 C73 38 59 56 54 80 H28 C33 56 50 36 64 23 H6 Z"),
        CreateGeometry("""
            F0 M50 6 C80 6 91 10 91 27 C91 34 88 38 82 41 C90 44 94 49 94 57 C94 76 84 80 50 80
            C16 80 6 76 6 57 C6 49 10 44 18 41 C12 38 9 34 9 27 C9 10 20 6 50 6 Z
            M50 21 C35 21 31 23 31 29 C31 35 35 36 50 36 C65 36 69 35 69 29 C69 23 65 21 50 21 Z
            M50 49 C33 49 29 50 29 56 C29 62 33 64 50 64 C67 64 71 62 71 56 C71 50 67 49 50 49 Z
            """),
        CreateGeometry("""
            F0 M50 6 C84 6 93 10 93 35 V49 C93 74 87 80 49 80 C17 80 6 78 6 63 V57 H29
            C30 62 34 63 49 63 C66 63 69 61 69 49 V44 C64 50 58 52 44 52
            C16 52 7 47 7 30 C7 10 17 6 50 6 Z M49 21 C33 21 30 23 30 31
            C30 37 33 38 49 38 C66 38 69 37 69 30 C69 23 66 21 49 21 Z
            """)
    ];
    private static readonly int[] NumeralHours = [3, 6, 9];
    private static readonly int[] BatonHours = [1, 2, 4, 5, 7, 8, 10, 11];

    // Keep the moving parts in the drawing so a clock tick can update them without redrawing the dial.
    private readonly RotateTransform _hourHand = new();
    private readonly RotateTransform _minuteHand = new();
    private readonly RotateTransform _secondHand = new();
    private readonly GeometryDrawing _reminderSector = new(ReminderBrush, null, Geometry.Empty);
    private double[] _reminderAngles = [];
    private readonly List<(double Angle, Point Center)> _markerCenters = [];
    private double? _nextReminderAngle;
    private TimeSpan? _timeUntilReminder;
    private double _hourHandTipRadius;
    private bool _dimmed;

    internal void SetDimmed(bool dimmed)
    {
        if (_dimmed == dimmed) return;
        _dimmed = dimmed;
        InvalidateVisual();
    }

    internal void SetReminderAngles(double[] angles, double? nextAngle)
    {
        if (_nextReminderAngle == nextAngle && _reminderAngles.AsSpan().SequenceEqual(angles)) return;
        _reminderAngles = angles;
        _markerCenters.Clear();
        _nextReminderAngle = nextAngle;
        InvalidateVisual();
    }

    internal void SetTime(DateTime time, TimeSpan? timeUntilReminder)
    {
        var seconds = time.Second;
        var minutes = time.Minute + seconds / 60d;
        _hourHand.Angle = ReminderSchedule.HourHandAngle(time);
        _minuteHand.Angle = minutes * 6;
        _secondHand.Angle = seconds * 6;
        _timeUntilReminder = timeUntilReminder;
        if (_nextReminderAngle.HasValue && _hourHandTipRadius > 0)
            UpdateReminderSector();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        _markerCenters.Clear();
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 16) return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var margin = Math.Max(6, size * .025);
        var halfWidth = center.X - margin;
        var halfHeight = center.Y - margin;
        var ink = DialBrush;
        var handRim = CreateRim(2.6 * Math.Max(1, size / 240));
        var hourHandLength = size * .29;
        _hourHandTipRadius = hourHandLength + handRim.Thickness / 2;

        Point MarkAt(double angle, double inset)
        {
            var direction = DirectionAt(angle);
            var edge = Math.Min(halfWidth / Math.Abs(direction.X), halfHeight / Math.Abs(direction.Y));
            return center + direction * (edge - size * inset);
        }

        if (_nextReminderAngle.HasValue)
        {
            UpdateReminderSector();
            drawing.PushTransform(new TranslateTransform(center.X, center.Y));
            drawing.DrawDrawing(_reminderSector);
            drawing.Pop();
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
        foreach (var hour in NumeralHours)
        {
            var scale = size * .13905 / 88;
            DrawEmblem(drawing, ink, NumberRim, NumeralGlyphs[hour], MarkAt(hour * 30, .105), scale, new Point(50, 43));
        }

        var handWidth = size * .032;
        var handEndRadius = handWidth / 2;
        var pinRadius = size * .0299;
        // The stroke extends past the hand's geometry by half its thickness.
        var handInnerEnd = -pinRadius - handRim.Thickness / 2;

        drawing.PushTransform(new TranslateTransform(center.X, center.Y));
        DrawHand(drawing, ink, _hourHand, handWidth, hourHandLength, handInnerEnd, handEndRadius, handRim);
        DrawHand(drawing, ink, _minuteHand, handWidth, size * .42, handInnerEnd, handEndRadius, handRim);
        DrawHand(drawing, handRim.Brush, _secondHand, Math.Max(1, size * .0054), size * .45, size * .07);
        drawing.DrawEllipse(handRim.Brush, null, new Point(), pinRadius, pinRadius);
        drawing.DrawEllipse(ink, null, new Point(), pinRadius * .79, pinRadius * .79);
        drawing.Pop();
        if (_dimmed) drawing.Pop();

        if (_reminderAngles.Length > 0)
            DrawReminderMarkers(drawing, center, size);
    }

    private void UpdateReminderSector()
    {
        if (_nextReminderAngle is not { } end || _timeUntilReminder is not { } remaining || remaining <= TimeSpan.Zero)
        {
            _reminderSector.Geometry = Geometry.Empty;
            return;
        }

        var start = _hourHand.Angle;
        var sweep = (end - start + 360) % 360;
        var radius = _hourHandTipRadius;
        if (sweep == 0)
        {
            if (remaining >= TimeSpan.FromHours(12))
            {
                var fullTurn = new EllipseGeometry(new Point(), radius, radius);
                fullTurn.Freeze();
                _reminderSector.Geometry = fullTurn;
            }
            else
            {
                _reminderSector.Geometry = Geometry.Empty;
            }
            return;
        }

        var sector = new StreamGeometry();
        var center = new Point();
        using (var path = sector.Open())
        {
            path.BeginFigure(center, isFilled: true, isClosed: true);
            path.LineTo(center + DirectionAt(start) * radius, isStroked: true, isSmoothJoin: false);
            path.ArcTo(center + DirectionAt(end) * radius, new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        sector.Freeze();
        _reminderSector.Geometry = sector;
    }

    private void DrawReminderMarkers(DrawingContext drawing, Point center, double size)
    {
        var markers = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var path = markers.Open())
        {
            foreach (var angle in _reminderAngles)
            {
                var direction = DirectionAt(angle);
                var tip = center + direction * _hourHandTipRadius;
                var markerBase = tip + direction * (size * .046);
                var halfWidth = new Vector(-direction.Y, direction.X) * (size * .020);
                _markerCenters.Add((angle, tip + (markerBase - tip) * .5));
                path.BeginFigure(tip, isFilled: true, isClosed: true);
                path.LineTo(markerBase + halfWidth, isStroked: true, isSmoothJoin: false);
                path.LineTo(markerBase - halfWidth, isStroked: true, isSmoothJoin: false);
            }
        }
        markers.Freeze();
        drawing.DrawGeometry(ReminderBrush, null, markers);
    }

    internal double? ReminderMarkerAt(Point point)
    {
        // Include the triangle's corners and keep small markers easy to hover.
        var radius = Math.Max(7, Math.Min(ActualWidth, ActualHeight) * .031);
        var nearestSquared = radius * radius;
        double? nearest = null;
        foreach (var marker in _markerCenters)
        {
            var distanceSquared = (point - marker.Center).LengthSquared;
            if (distanceSquared > nearestSquared) continue;
            nearestSquared = distanceSquared;
            nearest = marker.Angle;
        }
        return nearest;
    }

    private static Vector DirectionAt(double angle)
    {
        var radians = angle * Math.PI / 180;
        return new Vector(Math.Sin(radians), -Math.Cos(radians));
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
        var pen = new Pen(RimBrush, thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Brush CreateGrayBrush(double opacity)
    {
        var brush = new SolidColorBrush(Color.FromRgb(133, 133, 133)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateGeometry(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }
}
