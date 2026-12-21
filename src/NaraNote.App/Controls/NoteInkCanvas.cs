using System.Windows.Controls;

namespace NaraNote.App.Controls;

public sealed class NoteInkCanvas : InkCanvas
{
    // WPF's raw stylus plug-in runs before PreviewStylusDown. Clear its transient
    // stroke when the note takes ownership of a pen gesture.
    internal void ClearDynamicInk()
    {
        if (!DynamicRenderer.Enabled) return;
        DynamicRenderer.Enabled = false;
        DynamicRenderer.Enabled = true;
    }
}
