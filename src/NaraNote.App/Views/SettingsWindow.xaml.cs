using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Globalization;
using System.IO;
using NaraNote.Core.Models;
using NaraNote.App.Localization;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using System.Reflection;
using NaraNote.App.Services;
using NaraNote.Infrastructure.Logging;

namespace NaraNote.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings; private string _color; private string _penColor;
    private readonly Dictionary<Button, string> _colorButtons = [];
    private readonly Dictionary<Button, string> _penColorButtons = [];
    private static readonly string[] Palette = [AppSettings.DefaultNoteColor, "#FFCFF09E", "#FFBDEBFF", "#FFFFC4D8", "#FFFFC27A", "#FFDCC6FF", "#FFF3F3F3"];
    private static readonly (string NameKey, string Value)[] PenPalette = [("Black", "#FF111111"), ("Red", "#FFE0301E"), ("Orange", "#FFFF8C00"), ("Pink", "#FFFF4FA3"), ("Green", "#FF1E9E45"), ("Blue", "#FF1F6FE5"), ("Purple", "#FF7B3FD6")];
    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        if (UiText.Language != "ko") Width = 460;
        _settings = settings; _color = settings.DefaultColor; _penColor = settings.DefaultPenColor;
        InitializeToolbarEditor();
        foreach (var (label, value) in new[]
        {
            (UiText.Get("SystemDefault"), "system"), ("English", "en"), ("Français", "fr"),
            ("Español", "es"), ("Tiếng Việt", "vi"), ("한국어", "ko")
        }) LanguageBox.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        LanguageBox.SelectedItem = LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, settings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageBox.Items[0];
        var executable = Environment.ProcessPath; if (!string.IsNullOrWhiteSpace(executable)) { try { settings.RunAtStartup = new NaraNote.Infrastructure.Startup.StartupRegistration().IsEnabled(executable); } catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { } }
        var fontFamilies = Fonts.SystemFontFamilies.OrderBy(x => x.Source).ToList(); FontBox.ItemsSource = fontFamilies;
        FontBox.SelectedItem = fontFamilies.FirstOrDefault(x => string.Equals(x.Source, settings.DefaultFontFamily, StringComparison.OrdinalIgnoreCase)); FontBox.Text = settings.DefaultFontFamily;
        SizeBox.ItemsSource = new[] { 8d, 9d, 10d, 11d, 12d, 14d, 16d, 18d, 20d, 22d, 24d, 28d, 32d, 36d, 48d, 60d, 72d };
        PenThicknessSlider.Value = Math.Clamp(settings.DefaultPenThickness, 1d, 10d);
        PenThicknessTextBox.Text = PenThicknessSlider.Value.ToString("0.#", CultureInfo.CurrentCulture);
        AlarmSoundPath.Text = string.IsNullOrWhiteSpace(settings.ReminderSoundPath) ? AppSettings.DefaultReminderSoundPath : settings.ReminderSoundPath;
        SizeBox.Text = settings.DefaultFontSize.ToString("0.#", CultureInfo.CurrentCulture); TrayBox.IsChecked = settings.UseSystemTray; StartupBox.IsChecked = settings.RunAtStartup;
        AutoUpdateBox.IsChecked = settings.CheckForUpdatesAutomatically;
        VersionText.Text = UiText.Format("CurrentVersion", Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0");
        NewNoteHotKeyEnabledBox.IsChecked = settings.UseGlobalHotKeys && settings.UseNewNoteHotKey;
        ToggleNotesHotKeyEnabledBox.IsChecked = settings.UseGlobalHotKeys && settings.UseToggleNotesHotKey;
        NewNoteHotKey.Text = settings.GlobalHotKeys.GetValueOrDefault("NewNote", "Ctrl+Alt+N"); ToggleHotKey.Text = settings.GlobalHotKeys.GetValueOrDefault("ToggleNotes", "Ctrl+Alt+H");
        UpdateGlobalHotKeyEditors();
        foreach (var color in Palette)
        {
            var button = new Button { Width = 38, Height = 30, Margin = new Thickness(2), Padding = new Thickness(0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), ToolTip = color, Style = (Style)FindResource("ColorPresetButtonStyle") };
            _colorButtons[button] = color;
            button.Click += (_, _) => { _color = color; UpdateColorSelection(); };
            Colors.Children.Add(button);
        }
        foreach (var (nameKey, value) in PenPalette)
        {
            var button = new Button { Width = 38, Height = 30, Margin = new Thickness(2), Padding = new Thickness(0), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)), ToolTip = UiText.Get(nameKey), Style = (Style)FindResource("ColorPresetButtonStyle") };
            _penColorButtons[button] = value;
            button.Click += (_, _) => { _penColor = value; UpdatePenColorSelection(); };
            PenColors.Children.Add(button);
        }
        UpdateColorSelection(); UpdatePenColorSelection();
    }
    private void UpdatePenColorSelection()
    {
        foreach (var pair in _penColorButtons)
        {
            var selected = string.Equals(pair.Value, _penColor, StringComparison.OrdinalIgnoreCase);
            pair.Key.BorderThickness = new Thickness(selected ? 3 : 1);
            pair.Key.BorderBrush = selected ? new SolidColorBrush(System.Windows.Media.Colors.DodgerBlue) : new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));
        }
    }
    private void PenThicknessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PenThicknessTextBox is not null && !PenThicknessTextBox.IsKeyboardFocusWithin)
            PenThicknessTextBox.Text = e.NewValue.ToString("0.#", CultureInfo.CurrentCulture);
    }
    private void PenThicknessTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => TryApplyPenThicknessInput(false);
    private void PenThicknessTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        if (TryApplyPenThicknessInput(true)) Keyboard.ClearFocus();
        e.Handled = true;
    }
    private bool TryApplyPenThicknessInput(bool showError)
    {
        if (double.TryParse(PenThicknessTextBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && value is >= 1 and <= 10)
        {
            PenThicknessSlider.Value = value;
            PenThicknessTextBox.Text = value.ToString("0.#", CultureInfo.CurrentCulture);
            return true;
        }
        if (showError) System.Windows.MessageBox.Show(UiText.Get("PenThicknessError"), "NaraNote");
        PenThicknessTextBox.Text = PenThicknessSlider.Value.ToString("0.#", CultureInfo.CurrentCulture);
        return false;
    }
    private void UpdateColorSelection()
    {
        foreach (var pair in _colorButtons)
        {
            var selected = string.Equals(pair.Value, _color, StringComparison.OrdinalIgnoreCase);
            pair.Key.BorderThickness = new Thickness(selected ? 3 : 1);
            pair.Key.BorderBrush = selected ? new SolidColorBrush(System.Windows.Media.Colors.DodgerBlue) : new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));
        }
    }
    private void HotKeyEnabledBox_Changed(object sender, RoutedEventArgs e) => UpdateGlobalHotKeyEditors();
    private void LanguageBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (LanguageBox.IsDropDownOpen) return;
        LanguageBox.Focus();
        LanguageBox.IsDropDownOpen = true;
        e.Handled = true;
    }
    private void BrowseAlarmSound_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = UiText.Get("SelectAlarmSound"),
            Filter = UiText.Get("WavFilter"),
            CheckFileExists = true,
            Multiselect = false,
            FileName = AlarmSoundPath.Text
        };
        if (dialog.ShowDialog(this) == true) AlarmSoundPath.Text = dialog.FileName;
    }
    private void ResetAlarmSound_Click(object sender, RoutedEventArgs e) => AlarmSoundPath.Text = AppSettings.DefaultReminderSoundPath;
    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button checkButton) checkButton.IsEnabled = false;
        try { await new UpdateService(new FileLogger()).CheckAsync(true); }
        finally { if (sender is Button completedButton) completedButton.IsEnabled = true; }
    }
    private void UpdateGlobalHotKeyEditors()
    {
        if (NewNoteHotKey is null || ToggleHotKey is null) return;
        NewNoteHotKey.IsEnabled = NewNoteHotKeyEnabledBox.IsChecked == true;
        ToggleHotKey.IsEnabled = ToggleNotesHotKeyEnabledBox.IsChecked == true;
    }
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        DialogResult = false;
        e.Handled = true;
    }
    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if ((NewNoteHotKeyEnabledBox.IsChecked == true && !NaraNote.Core.Utilities.HotKeyDefinition.TryParse(NewNoteHotKey.Text, out _)) || (ToggleNotesHotKeyEnabledBox.IsChecked == true && !NaraNote.Core.Utilities.HotKeyDefinition.TryParse(ToggleHotKey.Text, out _))) { System.Windows.MessageBox.Show(UiText.Get("HotKeyError"), "NaraNote"); return; }
        if (!TryApplyPenThicknessInput(true)) return;
        var alarmSoundPath = AlarmSoundPath.Text.Trim();
        if (string.IsNullOrWhiteSpace(alarmSoundPath)) alarmSoundPath = AppSettings.DefaultReminderSoundPath;
        if (!File.Exists(alarmSoundPath)) { System.Windows.MessageBox.Show(this, UiText.Get("SoundMissing"), "NaraNote"); return; }
        var selectedFont = FontBox.SelectedItem is FontFamily family ? family.Source : FontBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(selectedFont) || !Fonts.SystemFontFamilies.Any(x => string.Equals(x.Source, selectedFont, StringComparison.OrdinalIgnoreCase))) selectedFont = "Segoe UI";
        if (!double.TryParse(SizeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var selectedSize) || selectedSize is < 8 or > 72) { System.Windows.MessageBox.Show(UiText.Get("FontSizeError"), "NaraNote"); return; }
        _settings.DefaultFontFamily = selectedFont; _settings.DefaultFontSize = selectedSize;
        _settings.DefaultColor = _color;
        _settings.DefaultPenColor = _penColor;
        _settings.DefaultPenThickness = PenThicknessSlider.Value;
        _settings.ToolbarItems = SelectedToolbarItems().ToList();
        _settings.ReminderSoundPath = alarmSoundPath;
        _settings.Language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";
        UiText.SetLanguage(_settings.Language);
        _settings.UseGlobalHotKeys = true;
        _settings.UseNewNoteHotKey = NewNoteHotKeyEnabledBox.IsChecked == true;
        _settings.UseToggleNotesHotKey = ToggleNotesHotKeyEnabledBox.IsChecked == true;
        _settings.UseSystemTray = TrayBox.IsChecked == true; _settings.RunAtStartup = StartupBox.IsChecked == true;
        _settings.CheckForUpdatesAutomatically = AutoUpdateBox.IsChecked == true;
        _settings.GlobalHotKeys["NewNote"] = NewNoteHotKey.Text; _settings.GlobalHotKeys["ToggleNotes"] = ToggleHotKey.Text; DialogResult = true;
    }
}
