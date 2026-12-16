using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NaraNote.App.Controls;
using NaraNote.App.Localization;
using Button = System.Windows.Controls.Button;

namespace NaraNote.App.Views;

public partial class NoteWindow
{
    private readonly Dictionary<string, Button> _toolButtons = [];
    private readonly List<Button> _orderedTools = [];
    private readonly List<Button> _overflowTools = [];

    private void InitializeToolbar()
    {
        _toolButtons.Add("NewNote", NewNoteButton);
        _toolButtons.Add("AlwaysOnTop", PinButton);
        _toolButtons.Add("Reminder", ReminderButton);
        foreach (var key in NoteTools.Keys.Except(_toolButtons.Keys))
        {
            var button = new Button
            {
                Tag = key, Style = (Style)FindResource("HeaderButtonStyle"), Content = NoteTools.Icon(key)
            };
            button.Click += (_, _) => RunTool(button);
            _toolButtons.Add(key, button);
        }
        ReminderButton.SizeChanged += (_, _) => LayoutToolbar();
        HeaderTools.SizeChanged += (_, _) => UpdateExportPathDisplay();
        RefreshToolLabels();
        ArrangeToolbar();
    }

    private void RefreshToolLabels()
    {
        foreach (var (key, button) in _toolButtons)
            button.ToolTip = UiText.Get(button == PinButton && _note.IsAlwaysOnTop ? "DisableAlwaysOnTop" : key);
        MoreToolsButton.ToolTip = UiText.Get("MoreTools");
    }

    private void ArrangeToolbar()
    {
        _orderedTools.Clear();
        HeaderTools.Children.Clear();
        var selected = NoteTools.Selected(_controller.State.Settings).ToArray();
        foreach (var key in selected.Concat(NoteTools.Keys.Except(selected)))
        {
            var button = _toolButtons[key];
            button.Visibility = Visibility.Collapsed;
            HeaderTools.Children.Add(button);
            if (selected.Contains(key)) _orderedTools.Add(button);
        }
        HeaderTools.Children.Add(MoreToolsButton);
        LayoutToolbar();
    }

    private void LayoutToolbar()
    {
        // Reserve space for the fixed controls, a draggable gap and an active reminder.
        var room = (ActualWidth > 0 ? ActualWidth : Width) - 6 - 60 - 32;
        var count = _orderedTools.Count;
        if (IsReminderDisplayActive)
        {
            ReminderButton.Visibility = Visibility.Visible;
            room -= Math.Max(ReminderButton.MinWidth, ReminderButton.ActualWidth);
            if (_orderedTools.Contains(ReminderButton)) count--;
        }
        else if (!_orderedTools.Contains(ReminderButton)) ReminderButton.Visibility = Visibility.Collapsed;

        var slots = Math.Max(0, (int)(room / MoreToolsButton.Width));
        if (count > slots) slots = Math.Max(0, slots - 1);
        _overflowTools.Clear();
        foreach (var button in _orderedTools)
        {
            if (IsReminderDisplayActive && button == ReminderButton) continue;
            if (slots > 0)
            {
                button.Visibility = Visibility.Visible;
                slots--;
            }
            else
            {
                button.Visibility = Visibility.Collapsed;
                _overflowTools.Add(button);
            }
        }
        MoreToolsButton.Visibility = _overflowTools.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MoreTools_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreToolsButton, Placement = PlacementMode.Bottom };
        foreach (var button in _overflowTools)
        {
            var item = new MenuItem { Header = button.ToolTip, Icon = NoteTools.Icon((string)button.Tag) };
            if (button.Tag is "PenColor") PopulatePenColors(item);
            else if (button.Tag is "NoteColor") PopulateNoteColors(item);
            else item.Click += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void RunTool(Button button)
    {
        switch (button.Tag)
        {
            case "Search": OpenSearch(); break;
            case "PenMode":
                if (Ink.EditingMode == InkCanvasEditingMode.Ink) SwitchToTextMode();
                else SwitchToPenMode();
                break;
            case "HighlighterMode":
                if (Highlighter.EditingMode == InkCanvasEditingMode.Ink) SwitchToTextMode();
                else SwitchToHighlighterMode();
                break;
            case "NoteColor":
            case "PenColor":
                var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
                if (button.Tag is "NoteColor") PopulateNoteColors(menu);
                else PopulatePenColors(menu);
                menu.IsOpen = true;
                break;
        }
    }
}
