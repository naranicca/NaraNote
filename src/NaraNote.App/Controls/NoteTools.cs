using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NaraNote.Core.Models;
using Path = System.Windows.Shapes.Path;

namespace NaraNote.App.Controls;

internal static class NoteTools
{
    // Stable keys are shared by the saved order, localized labels and icon geometry.
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["NewNote"] = "M9,3 V15 M3,9 H15",
        ["AlwaysOnTop"] = "M6,3 H12 L11,7 L13,10 H5 L7,7 Z M9,10 V15",
        ["Search"] = "M12.5,7.5 A5,5 0 1 1 2.5,7.5 A5,5 0 1 1 12.5,7.5 M11,11 L16,16",
        ["Reminder"] = "M3,13 Q5,11 5,8 V7 A4,4 0 0 1 13,7 V8 Q13,11 15,13 Z M7.5,15 Q9,17 10.5,15",
        ["HighlighterMode"] = "M14,2 L7,9 L10,12 L17,5 M7,9 L4,12 L7,13 L10,12 M2,16 H14",
        ["PenMode"] = "M3,11 L12,2 L16,6 L7,15 L2,16 Z M10,4 L14,8 M3,11 L7,15",
        ["PenColor"] = "M9,3 L15,9 M10,4 L13,1 A2.8,2.8 0 0 1 17,5 L14,8 M10,5 L3,12 L2,16 L6,15 L13,8",
        ["NoteColor"] = "M9,2 A7,7 0 1 0 9,16 C13,16 7,11 12,11 H14 C19,11 16,2 9,2 Z M5,9 h0.4 M7,5.8 h0.4 M11,5.8 h0.4 M13.5,8 h0.4"
    };

    public static IEnumerable<string> Keys => Icons.Keys;
    public static IEnumerable<string> Selected(AppSettings settings) =>
        (settings.ToolbarItems ?? ["NewNote", "AlwaysOnTop"]).Where(key => key != null && Icons.ContainsKey(key)).Distinct();

    public static Path Icon(string key)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(Icons[key]), Width = 18, Height = 18, StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false
        };
        icon.SetBinding(Path.StrokeProperty, new System.Windows.Data.Binding
        {
            Source = icon, Path = new PropertyPath(TextElement.ForegroundProperty)
        });
        return icon;
    }
}
