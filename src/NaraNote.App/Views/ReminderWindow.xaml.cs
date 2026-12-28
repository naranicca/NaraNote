using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NaraNote.Core.Models;
using NaraNote.Core.Utilities;
using NaraNote.App.Localization;
using MessageBox = System.Windows.MessageBox;

namespace NaraNote.App.Views;

public partial class ReminderWindow : Window
{
    private bool _initializing = true;
    private readonly ObservableCollection<ReminderRow> _rows = [];
    private readonly ReminderRow? _quickAddDraft;
    private ReminderRow? _current;
    private bool IsEditingQuickAddDraft => _quickAddDraft != null && ReferenceEquals(_current, _quickAddDraft);
    public List<ReminderData> Result { get; private set; } = [];
    public bool AutoHide => AutoHideCheck.IsChecked == true;
    public bool Use24HourFormat => Use24HourCheck.IsChecked == true;

    public ReminderWindow(NoteData note, ReminderData? selectedReminder = null, bool startWithNewReminder = false)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        if (UiText.Language != "ko") Width = 780;
        Use24HourCheck.IsChecked = note.Use24HourFormat;
        AutoHideCheck.IsChecked = note.AutoHideReminders;
        MinuteBox.ItemsSource = Enumerable.Range(0, 60).Select(value => value.ToString("00", CultureInfo.CurrentCulture)).ToList();
        PopulateTimeChoices(Use24HourFormat);
        var selectedIndex = 0;
        foreach (var reminder in note.Reminders.OrderByDescending(r => r.IsEnabled).ThenBy(r => r.NextDueUtc))
        {
            if (ReferenceEquals(reminder, selectedReminder)) selectedIndex = _rows.Count;
            _rows.Add(new ReminderRow(reminder, Use24HourFormat));
        }
        ReminderList.ItemsSource = _rows;
        NameBox.TextChanged += PreviewChanged;
        HourBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler(PreviewChanged));
        MinuteBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler(PreviewChanged));
        AmPmBox.SelectionChanged += PreviewChanged;
        ReminderCalendar.SelectedDatesChanged += PreviewChanged;
        foreach (var day in Enum.GetValues<DayOfWeek>()) GetDay(day).Click += PreviewChanged;
        _initializing = false;
        if (startWithNewReminder)
        {
            // Keep the shortcut's draft out of the list until the user confirms it.
            _quickAddDraft = new ReminderRow(null, Use24HourFormat);
            LoadRow(_quickAddDraft);
        }
        else if (_rows.Count == 0) AddReminder();
        else ReminderList.SelectedIndex = selectedIndex;
        Loaded += (_, _) => FocusHourInput();
    }

    private void PreviewChanged(object? sender, RoutedEventArgs e)
    {
        if (!_initializing) SaveCurrent(showErrors: false);
    }

    private void ReminderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || !ReferenceEquals(e.OriginalSource, ReminderList)) return;
        if (!IsEditingQuickAddDraft && !SaveCurrent())
        {
            _initializing = true;
            ReminderList.SelectedItem = _current;
            _initializing = false;
            return;
        }
        LoadRow(ReminderList.SelectedItem as ReminderRow);
    }

    private void LoadRow(ReminderRow? row)
    {
        _current = row;
        ConfirmButton.Content = UiText.Get(IsEditingQuickAddDraft ? "AddReminder" : "Ok");
        EditPane.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = row == null ? Visibility.Visible : Visibility.Collapsed;
        if (row == null) return;
        _initializing = true;
        var current = row.Data;
        var initial = current.NextDueUtc.ToLocalTime();
        ReminderCalendar.DisplayDateStart = initial.Date < DateTime.Today ? initial.Date : DateTime.Today;
        ReminderCalendar.SelectedDate = initial.Date;
        ReminderCalendar.DisplayDate = initial.Date;
        NameBox.Text = current.Name;
        AmPmBox.SelectedIndex = initial.Hour < 12 ? 0 : 1;
        HourBox.Text = Use24HourFormat
            ? initial.Hour.ToString("00", CultureInfo.CurrentCulture)
            : (initial.Hour % 12 == 0 ? 12 : initial.Hour % 12).ToString(CultureInfo.CurrentCulture);
        MinuteBox.Text = initial.Minute.ToString("00", CultureInfo.CurrentCulture);
        RecurrenceBox.SelectedIndex = (int)current.Recurrence;
        foreach (var day in Enum.GetValues<DayOfWeek>()) GetDay(day).IsChecked = current.DaysOfWeek.Contains(day);
        EditPane.ScrollToTop();
        if (!IsEditingQuickAddDraft) ReminderList.ScrollIntoView(row);
        _initializing = false;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_quickAddDraft == null)
        {
            AddReminder();
            return;
        }
        if (!IsEditingQuickAddDraft)
        {
            if (!SaveCurrent()) return;
            _initializing = true;
            ReminderList.SelectedItem = null;
            _initializing = false;
            LoadRow(_quickAddDraft);
        }
        FocusHourInput();
    }

    private void FocusHourInput()
    {
        HourBox.Focus();
        if (IsEditingQuickAddDraft && HourBox.Template.FindName("PART_EditableTextBox", HourBox) is System.Windows.Controls.TextBox input)
        {
            input.Focus();
            input.SelectAll();
        }
    }

    private void AddReminder()
    {
        if (!SaveCurrent()) return;
        var row = new ReminderRow(null, Use24HourFormat);
        _rows.Add(row);
        ReminderList.SelectedItem = row;
        if (IsLoaded) NameBox.Focus();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ReminderRow row }) return;
        var index = _rows.IndexOf(row);
        if (index < 0) return;
        var selectNeighbor = row == _current || IsEditingQuickAddDraft;
        _initializing = true;
        _rows.RemoveAt(index);
        if (selectNeighbor) ReminderList.SelectedIndex = Math.Min(index, _rows.Count - 1);
        _initializing = false;
        if (selectNeighbor) LoadRow(ReminderList.SelectedItem as ReminderRow);
    }

    private void TimeFormatCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || AmPmBox is null || HourBox is null) return;
        _initializing = true;
        if (!int.TryParse(HourBox.Text.Trim(), out var hour)) hour = 0;
        var use24Hour = Use24HourFormat;
        PopulateTimeChoices(use24Hour);
        if (use24Hour)
        {
            if (hour is >= 1 and <= 12) hour = hour % 12 + (AmPmBox.SelectedIndex == 1 ? 12 : 0);
            HourBox.Text = Math.Clamp(hour, 0, 23).ToString("00", CultureInfo.CurrentCulture);
        }
        else
        {
            hour = Math.Clamp(hour, 0, 23);
            AmPmBox.SelectedIndex = hour < 12 ? 0 : 1;
            HourBox.Text = (hour % 12 == 0 ? 12 : hour % 12).ToString(CultureInfo.CurrentCulture);
        }
        foreach (var row in _rows) row.Refresh(use24Hour);
        _initializing = false;
    }
    private void PopulateTimeChoices(bool use24Hour)
    {
        HourBox.ItemsSource = (use24Hour ? Enumerable.Range(0, 24) : Enumerable.Range(1, 12)).Select(value => value.ToString("00", CultureInfo.CurrentCulture)).ToList();
        AmPmBox.Visibility = use24Hour ? Visibility.Collapsed : Visibility.Visible;
        HourBox.ToolTip = UiText.Get(use24Hour ? "Hour023" : "Hour112");
    }

    private void ReminderCalendar_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyboardDevice.Modifiers == ModifierKeys.Shift)
            e.Handled = NameBox.Focus();
    }

    private void TimePart_DropDownOpened(object sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox box || !int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var value)) return;
        var normalized = value.ToString("00", CultureInfo.CurrentCulture);
        var matching = box.Items.OfType<string>().FirstOrDefault(item => item == normalized);
        if (matching is null) return;
        box.SelectedItem = matching;
        box.Text = matching;
    }

    private void TimePart_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!IsEditingQuickAddDraft || e.Key != Key.Enter || sender is not System.Windows.Controls.ComboBox { IsDropDownOpen: false }) return;
        e.Handled = true;
        ConfirmReminders();
    }

    private void RecurrenceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WeekdayPanel is null) return;
        WeekdayPanel.Visibility = RecurrenceBox.SelectedIndex == (int)ReminderRecurrence.SelectedWeekdays ? Visibility.Visible : Visibility.Collapsed;
        PreviewChanged(sender, e);
    }
    private void DropDownComboBox_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox box || box.IsDropDownOpen) return;
        box.Focus();
        box.IsDropDownOpen = true;
        e.Handled = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => ConfirmReminders();

    private void ConfirmReminders()
    {
        if (!SaveCurrent()) return;
        IEnumerable<ReminderRow> rows = _rows;
        if (IsEditingQuickAddDraft) rows = rows.Append(_quickAddDraft!);
        Result = rows.Select(row => row.Commit()).OfType<ReminderData>().ToList();
        DialogResult = true;
    }

    private bool SaveCurrent(bool showErrors = true)
    {
        if (_current == null) return true;
        var use24Hour = Use24HourFormat;
        if (ReminderCalendar.SelectedDate is not { } date ||
            !int.TryParse(HourBox.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var hour) ||
            (use24Hour ? hour is < 0 or > 23 : hour is < 1 or > 12) ||
            !int.TryParse(MinuteBox.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var minute) || minute is < 0 or > 59)
        {
            if (showErrors) MessageBox.Show(this, UiText.Get(use24Hour ? "TimeError24" : "TimeError12"), "NaraNote");
            return false;
        }
        var hour24 = use24Hour ? hour : hour % 12 + (AmPmBox.SelectedIndex == 1 ? 12 : 0);
        var time = new TimeSpan(hour24, minute, 0);
        var local = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Local);
        var due = new DateTimeOffset(local);
        var recurrence = (ReminderRecurrence)Math.Max(0, RecurrenceBox.SelectedIndex);
        List<DayOfWeek> days = recurrence switch
        {
            ReminderRecurrence.SelectedWeekdays => GetSelectedDays(),
            ReminderRecurrence.Weekly => [due.DayOfWeek],
            _ => []
        };
        if (recurrence == ReminderRecurrence.SelectedWeekdays && days.Count == 0)
        {
            if (showErrors) MessageBox.Show(this, UiText.Get("WeekdayError"), "NaraNote");
            return false;
        }
        var data = _current.Data;
        data.Name = NameBox.Text.Trim();
        data.TimeOfDay = time;
        data.NextDueUtc = due.ToUniversalTime();
        data.Recurrence = recurrence;
        data.DaysOfWeek = days;
        data.DayOfMonth = recurrence == ReminderRecurrence.Monthly ? due.Day : 0;
        _current.Refresh(use24Hour);
        return true;
    }

    private List<DayOfWeek> GetSelectedDays() => Enum.GetValues<DayOfWeek>().Where(day => IsDayChecked(day)).ToList();
    private bool IsDayChecked(DayOfWeek day) => GetDay(day).IsChecked == true;
    private System.Windows.Controls.CheckBox GetDay(DayOfWeek day) => day switch { DayOfWeek.Sunday => Sunday, DayOfWeek.Monday => Monday, DayOfWeek.Tuesday => Tuesday, DayOfWeek.Wednesday => Wednesday, DayOfWeek.Thursday => Thursday, DayOfWeek.Friday => Friday, _ => Saturday };

    private sealed class ReminderRow : INotifyPropertyChanged
    {
        private readonly ReminderData? _original;
        private readonly DateTimeOffset _initialDue;
        private bool _use24Hour;
        public ReminderData Data { get; }
        public string When => ReminderDisplay.When(Data, _use24Hour);
        public string Repeat => Data.IsEnabled ? ReminderDisplay.Repeat(Data) : UiText.Get("ReminderOff");
        public string Label => Data.Name.ReplaceLineEndings(" ");
        public event PropertyChangedEventHandler? PropertyChanged;

        public ReminderRow(ReminderData? original, bool use24Hour)
        {
            _original = original;
            _use24Hour = use24Hour;
            var initial = DateTime.Now.AddMinutes(60);
            var time = new TimeSpan(initial.Hour, initial.Minute, 0);
            Data = original == null
                ? new ReminderData { IsEnabled = true, NextDueUtc = new DateTimeOffset(initial.Date + time).ToUniversalTime(), TimeOfDay = time }
                : new ReminderData
                {
                    IsEnabled = original.IsEnabled, Name = original.Name, NextDueUtc = original.NextDueUtc,
                    Recurrence = original.Recurrence, TimeOfDay = original.TimeOfDay, DaysOfWeek = [.. original.DaysOfWeek],
                    DayOfMonth = original.DayOfMonth
                };
            _initialDue = Data.NextDueUtc;
        }

        public void Refresh(bool use24Hour)
        {
            _use24Hour = use24Hour;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        public ReminderData? Commit()
        {
            // A timer may have fired while this modal editor was open.
            if (_original != null && Data.NextDueUtc == _initialDue && Data.Recurrence == _original.Recurrence)
            {
                if (Data.Recurrence == ReminderRecurrence.Once && Data.IsEnabled && !_original.IsEnabled)
                    return null;
                if (_original.NextDueUtc != _initialDue) Data.NextDueUtc = _original.NextDueUtc;
                if (Data.Recurrence == ReminderRecurrence.Monthly) Data.DayOfMonth = _original.DayOfMonth;
            }
            if (Data.IsEnabled && Data.Recurrence == ReminderRecurrence.SelectedWeekdays &&
                !Data.DaysOfWeek.Contains(Data.NextDueUtc.ToLocalTime().DayOfWeek))
                ReminderSchedule.AdvanceAfterTrigger(Data, Data.NextDueUtc);
            return Data;
        }
    }
}
