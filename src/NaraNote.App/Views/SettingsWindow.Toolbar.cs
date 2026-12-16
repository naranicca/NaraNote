using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NaraNote.App.Controls;
using NaraNote.App.Localization;
using CheckBox = System.Windows.Controls.CheckBox;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;

namespace NaraNote.App.Views;

public partial class SettingsWindow
{
    private DockPanel? _draggedTool;
    private double _dragOffset;

    private void ToolbarPage_Click(object sender, RoutedEventArgs e)
    {
        var showTools = ToolbarPage.Visibility != Visibility.Visible;
        NoteSettingsCard.Visibility = GeneralSettingsCard.Visibility = showTools ? Visibility.Collapsed : Visibility.Visible;
        ToolbarPage.Visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = UiText.Get(showTools ? "NoteToolbar" : "Settings");
        ToolbarPageButton.Content = UiText.Get(showTools ? "Settings" : "NoteToolbar");
    }

    private void InitializeToolbarEditor()
    {
        var selected = NoteTools.Selected(_settings).ToList();
        foreach (var key in selected.Union(NoteTools.Keys))
        {
            var row = new DockPanel { Height = 40 };
            var handle = new Border
            {
                Width = 36, Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.SizeNS,
                ToolTip = UiText.Get("ToolbarOrder"),
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M2,2 h0.1 M7,2 h0.1 M2,7 h0.1 M7,7 h0.1 M2,12 h0.1 M7,12 h0.1"),
                    Stroke = System.Windows.Media.Brushes.DimGray, StrokeThickness = 2.5,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Width = 10, Height = 14,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            Stylus.SetIsPressAndHoldEnabled(handle, false);
            Stylus.SetIsFlicksEnabled(handle, false);
            handle.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (_draggedTool != null || !ToolbarRows.CaptureMouse()) return;
                BeginToolDrag(row, e.GetPosition(row).Y);
                e.Handled = true;
            };
            handle.PreviewStylusDown += (_, e) =>
            {
                if (_draggedTool != null || !e.StylusDevice.Capture(ToolbarRows)) return;
                BeginToolDrag(row, e.GetPosition(row).Y);
                e.Handled = true;
            };
            row.Children.Add(handle);
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(NoteTools.Icon(key));
            label.Children.Add(new TextBlock { Text = UiText.Get(key), Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var check = new CheckBox { Tag = key, Content = label, IsChecked = selected.Contains(key) };
            System.Windows.Automation.AutomationProperties.SetName(check, UiText.Get(key));
            check.Click += (_, _) => RefreshToolbarPreview();
            check.PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Up or Key.Down)) return;
                MoveTool(row, ToolbarRows.Children.IndexOf(row) + (e.SystemKey == Key.Up ? -1 : 1));
                check.Focus();
                e.Handled = true;
            };
            row.Children.Add(check);
            ToolbarRows.Children.Add(row);
        }
        RefreshToolbarPreview();
    }

    private IEnumerable<string> SelectedToolbarItems() =>
        ToolbarRows.Children.Cast<DockPanel>().SelectMany(row => row.Children.OfType<CheckBox>())
            .Where(check => check.IsChecked == true).Select(check => (string)check.Tag);

    private void RefreshToolbarPreview()
    {
        ToolbarPreview.Children.Clear();
        foreach (var key in SelectedToolbarItems())
        {
            var icon = NoteTools.Icon(key);
            icon.Margin = new Thickness(5);
            ToolbarPreview.Children.Add(icon);
        }
    }

    private void BeginToolDrag(DockPanel row, double offset)
    {
        _draggedTool = row;
        _dragOffset = offset;
        row.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(225, 240, 255));
    }

    private void MoveTool(DockPanel row, int index)
    {
        index = Math.Clamp(index, 0, ToolbarRows.Children.Count - 1);
        if (ToolbarRows.Children.IndexOf(row) == index) return;
        ToolbarRows.Children.Remove(row);
        ToolbarRows.Children.Insert(index, row);
        RefreshToolbarPreview();
    }

    // Capture stays on the list while the row is removed and reinserted.
    private void DragTool(double y)
    {
        if (_draggedTool is not { } row) return;
        MoveTool(row, (int)Math.Round((y - _dragOffset) / row.Height));
    }

    private void EndToolDrag()
    {
        if (_draggedTool is { } row) row.Background = null;
        _draggedTool = null;
    }

    private void ToolbarRows_MouseMove(object sender, MouseEventArgs e)
    {
        if (ToolbarRows.IsMouseCaptured) DragTool(e.GetPosition(ToolbarRows).Y);
    }
    private void ToolbarRows_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!ToolbarRows.IsMouseCaptured) return;
        DragTool(e.GetPosition(ToolbarRows).Y);
        ToolbarRows.ReleaseMouseCapture();
        e.Handled = true;
    }
    private void ToolbarRows_StylusMove(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice.Captured != ToolbarRows) return;
        DragTool(e.GetPosition(ToolbarRows).Y);
        e.Handled = true;
    }
    private void ToolbarRows_StylusUp(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice.Captured != ToolbarRows) return;
        DragTool(e.GetPosition(ToolbarRows).Y);
        e.StylusDevice.Capture(null);
        e.Handled = true;
    }
    private void ToolbarRows_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == ToolbarRows) EndToolDrag();
    }
    private void ToolbarRows_LostStylusCapture(object sender, StylusEventArgs e)
    {
        if (e.OriginalSource == ToolbarRows) EndToolDrag();
    }
}
