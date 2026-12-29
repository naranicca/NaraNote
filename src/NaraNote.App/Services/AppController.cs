using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using NaraNote.App.Views;
using NaraNote.App.Localization;
using NaraNote.Core.Models;
using NaraNote.Core.Services;
using NaraNote.Core.Utilities;
using NaraNote.Infrastructure.Logging;
using NaraNote.Infrastructure.Persistence;
using Application = System.Windows.Application;

namespace NaraNote.App.Services;

public sealed class AppController : IDisposable
{
    private readonly IAppStateStore _store; private readonly FileLogger _logger;
    private readonly Dictionary<Guid, NoteWindow> _windows = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _debounce; private NotifyIcon? _tray;
    private System.Drawing.Icon? _appIcon;
    private GlobalHotKeyManager? _hotKeys;
    private Guid? _lastActiveNoteId;
    private DispatcherTimer? _reminderTimer;
    private bool _isExiting;
    public AppState State { get; private set; } = new();
    public AppController(IAppStateStore store, FileLogger logger) { _store = store; _logger = logger; }
    public void LogError(string area, Exception exception) => _logger.Error(area, exception);

    public async Task StartAsync()
    {
        State = await _store.LoadAsync();
        _logger.Info("Startup", $"State loaded ({State.Notes.Count} notes).");
        UiText.SetLanguage(State.Settings.Language);
        foreach (var note in State.Notes) ClearMissingExportPath(note);
        var open = State.Notes.Where(n => n.IsOpen).ToList();
        foreach (var note in open)
        {
            var shouldRemainHidden = note.IsHidden || ReminderSchedule.ShouldAutoHide(note, DateTimeOffset.UtcNow);
            _logger.Info("Startup", $"Creating note window {note.Id}.");
            Show(note, clearHiddenState: false);
            _logger.Info("Startup", $"Note window {note.Id} shown.");
            if (shouldRemainHidden && _windows.TryGetValue(note.Id, out var window)) window.Hide();
        }
        SetupReminderTimer();
        _ = Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { SetupTray(); SetupHotKeys(); }));
    }
    public NoteData NewNote(NoteData? source = null)
    {
        source ??= GetLastActiveNote();
        var desiredLeft = source is null ? 96 : source.Left + source.Width + 12;
        var desiredTop = source?.Top ?? 96;
        var note = AppStateFactory.CreateNote(State.Settings, desiredLeft, desiredTop);
        PlaceNewNoteBesideAnchor(note, source);
        State.Notes.Add(note); Show(note); ScheduleSave(); return note;
    }
    public void HandleSingleInstanceCommand(string command)
    {
        if (string.Equals(command, "NEW", StringComparison.Ordinal)) { NewNote(); return; }
        if (!command.StartsWith("FILE:", StringComparison.Ordinal)) return;
        try
        {
            var path = Encoding.UTF8.GetString(Convert.FromBase64String(command[5..]));
            if (string.IsNullOrWhiteSpace(path)) return;
            _ = OpenFileInNewNoteAsync(path);
        }
        catch (FormatException ex) { _logger.Error("SingleInstance", ex); }
    }
    public async Task OpenFileInNewNoteAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var isPackage = string.Equals(Path.GetExtension(path), ".naranote", StringComparison.OrdinalIgnoreCase);
        NoteData note;
        if (isPackage)
        {
            // A package opened from Windows may also have a live source note.
            var id = Guid.NewGuid();
            try
            {
                note = await new NoteDocumentExporter().ImportAsync(path, NoteAssetDirectory(id));
                if (_isExiting) return;
                note.Id = id;
                note.ExportFilePath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or JsonException)
            {
                _logger.Error("OpenDocument", ex);
                System.Windows.MessageBox.Show(UiText.Get("OpenFileError"), "NaraNote");
                return;
            }
        }
        else note = AppStateFactory.CreateNote(State.Settings, 0, 0);
        note.Width = Math.Max(220, State.Settings.FileParameterNoteWidth);
        note.Height = Math.Max(160, State.Settings.FileParameterNoteHeight);
        note.IsFileParameterNote = true;
        PlaceFileParameterNoteCentered(note);
        State.Notes.Add(note);
        Show(note, center: true);
        ScheduleSave();
        if (!isPackage && _windows.TryGetValue(note.Id, out var window)) window.OpenDroppedFile(path);
    }
    internal static string NoteAssetDirectory(Guid id) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NaraNote", "external-cache", id.ToString("N"));
    public void RememberFileParameterNoteSize(NoteData note)
    {
        if (!note.IsFileParameterNote) return;
        State.Settings.FileParameterNoteWidth = Math.Max(220, note.Width);
        State.Settings.FileParameterNoteHeight = Math.Max(160, note.Height);
    }
    public void NoteActivated(NoteData note) { _lastActiveNoteId = note.Id; note.LastModifiedUtc = DateTimeOffset.UtcNow; }
    public void ShowSearchResult(NoteBodyMatch match)
    {
        if (State.Notes.FirstOrDefault(n => n.IsOpen && n.Id == match.NoteId) is { } note)
            Show(note, match: match);
    }
    public void Show(NoteData note, bool clearHiddenState = true, bool center = false, NoteBodyMatch? match = null)
    {
        ClearMissingExportPath(note);
        note.IsOpen = true;
        if (clearHiddenState) note.IsHidden = false;
        NormalizePlacement(note);
        if (!_windows.TryGetValue(note.Id, out var window))
        {
            _logger.Info("Startup", $"Constructing note window {note.Id}.");
            window = new NoteWindow(note, this);
            _windows[note.Id] = window;
            _logger.Info("Startup", $"Constructed note window {note.Id}.");
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Visibility = Visibility.Visible;
        EnsureFullyVisible(window, center);
        RefreshTaskbarProxy();
        window.Activate();
        window.FocusEditor(match);
        ScheduleSave();
    }
    public void Hide(NoteData note)
    {
        note.IsHidden = true;
        if (_windows.TryGetValue(note.Id, out var window)) window.Hide();
        RefreshTaskbarProxy();
        ScheduleSave();
    }
    public void RefreshTaskbarProxy()
    {
        /* use this code when you want only one note appears in taskbar
        var proxy = _windows.Values.FirstOrDefault(window => window.IsVisible)
                    ?? _windows.Values.FirstOrDefault();
        foreach (var window in _windows.Values)
            window.ShowInTaskbar = proxy is not null && ReferenceEquals(window, proxy);
        */
        foreach (var window in _windows.Values)
            window.ShowInTaskbar = true;
    }
    private void SetupReminderTimer()
    {
        _reminderTimer?.Stop();
        _reminderTimer = new DispatcherTimer(DispatcherPriority.Normal);
        _reminderTimer.Tick += ReminderTimer_Tick;
        CheckRemindersNow();
    }
    private void ReminderTimer_Tick(object? sender, EventArgs e)
    {
        _reminderTimer?.Stop();
        CheckRemindersNow();
    }
    private void ScheduleNextReminderCheck()
    {
        if (_reminderTimer is null || _isExiting) return;
        _reminderTimer.Stop();
        var nextDue = State.Notes.Where(note => note.IsOpen).Min(ReminderSchedule.NextDue);
        if (nextDue is null) return;

        var delay = nextDue.Value - DateTimeOffset.UtcNow;
        if (delay <= TimeSpan.Zero) delay = TimeSpan.FromMilliseconds(10);
        // Re-evaluate occasionally so sleep/resume and wall-clock changes cannot leave a stale long timer.
        if (delay > TimeSpan.FromHours(1)) delay = TimeSpan.FromHours(1);
        _reminderTimer.Interval = delay;
        _reminderTimer.Start();
    }
    public void CheckRemindersNow()
    {
        if (_isExiting) return;
        var now = DateTimeOffset.UtcNow;
        var triggered = false;
        foreach (var note in State.Notes.ToList())
        {
            if (!note.IsOpen) continue;
            var occurrences = ReminderSchedule.TakeDue(note, now);
            if (occurrences.Count == 0) continue;
            triggered = true;
            Show(note);
            if (_windows.TryGetValue(note.Id, out var window)) window.ActivateForReminder(occurrences);
        }
        if (triggered) _ = SaveNowAsync();
        ScheduleNextReminderCheck();
    }
    private static void ClearMissingExportPath(NoteData note)
    {
        if (string.IsNullOrWhiteSpace(note.ExportFilePath) || File.Exists(note.ExportFilePath)) return;
        note.ExportFilePath = null;
        note.IsExportDirty = false;
    }
    public void Closed(NoteData note)
    {
        _windows.Remove(note.Id);
        if (_isExiting) return;

        note.IsOpen = false;
        note.Reminders.Clear();
        RefreshTaskbarProxy();
        ScheduleNextReminderCheck();
        _ = SaveNowAsync();
        if (_windows.Count == 0 && !State.Settings.UseSystemTray) Exit();
    }
    public void ScheduleSave()
    {
        _debounce?.Cancel(); _debounce?.Dispose(); _debounce = new(); var token = _debounce.Token;
        _ = Task.Run(async () => { try { await Task.Delay(500, token); await SaveNowAsync(token); } catch (OperationCanceledException) { } });
    }
    public async Task SaveNowAsync(CancellationToken token = default)
    {
        await _saveGate.WaitAsync(token); try { await _store.SaveAsync(State, token); } catch (Exception ex) { _logger.Error("Persistence", ex); } finally { _saveGate.Release(); }
    }
    public void ToggleAll(bool visible)
    {
        foreach (var (id, window) in _windows)
        {
            var note = State.Notes.First(note => note.Id == id);
            note.IsHidden = !visible;
            if (visible) { window.Show(); EnsureFullyVisible(window); } else window.Hide();
        }
        RefreshTaskbarProxy();
        ScheduleSave();
    }
    public void ApplySettings()
    {
        UiText.SetLanguage(State.Settings.Language);
        SetupHotKeys(); SetupTray(); foreach (var window in _windows.Values) { window.ApplyAppSettings(); window.ApplyLanguage(); }
        try
        {
            var executable = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(executable)) new NaraNote.Infrastructure.Startup.StartupRegistration().SetEnabled(State.Settings.RunAtStartup, executable);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { _logger.Error("Startup", ex); }
        ScheduleSave();
    }
    internal void PrepareForShutdown()
    {
        _isExiting = true;
        _reminderTimer?.Stop();
    }
    public async void Exit()
    {
        if (_isExiting) return;
        PrepareForShutdown();
        await SaveNowAsync();
        Application.Current.Shutdown();
    }
    private void SetupTray()
    {
        _tray?.Dispose(); _tray = null; if (!State.Settings.UseSystemTray) return;
        var menu = new ContextMenuStrip();
        PopulateTrayMenu(menu);
        menu.Opening += (_, _) => Application.Current.Dispatcher.Invoke(() => PopulateTrayMenu(menu));
        _appIcon ??= LoadAppIcon();
        _tray = new NotifyIcon { Icon = _appIcon, Text = "NaraNote", Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => Application.Current.Dispatcher.Invoke(() => NewNote());
    }
    private void PopulateTrayMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Items.Add(UiText.Get("NewNote"), null, (_, _) => Application.Current.Dispatcher.Invoke(() => NewNote()));

        foreach (var (note, window) in _windows
                     .Select(pair => (State.Notes.First(note => note.Id == pair.Key), pair.Value))
                     .Where(pair => !pair.Value.IsVisible)
                     .OrderByDescending(pair => pair.Item1.LastModifiedUtc))
        {
            var hiddenNoteItem = new ToolStripMenuItem(GetTrayNoteTitle(note));
            hiddenNoteItem.Click += (_, _) => Application.Current.Dispatcher.Invoke(() => Show(note));
            menu.Items.Add(hiddenNoteItem);
        }

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(UiText.Get("ShowAll"), null, (_, _) => Application.Current.Dispatcher.Invoke(() => ToggleAll(true)));
        menu.Items.Add(UiText.Get("HideAll"), null, (_, _) => Application.Current.Dispatcher.Invoke(() => ToggleAll(false)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(UiText.Get("Exit"), null, (_, _) => Application.Current.Dispatcher.Invoke(Exit));
    }
    private static string GetTrayNoteTitle(NoteData note)
    {
        var title = note.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => !string.IsNullOrWhiteSpace(line));
        if (string.IsNullOrWhiteSpace(title)) title = UiText.Get("NewNote");
        if (title.Length > 40) title = string.Concat(title.AsSpan(0, 39), "…");
        return title.Replace("&", "&&", StringComparison.Ordinal);
    }
    private static System.Drawing.Icon LoadAppIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/NaraNote;component/Resources/NaraNote.ico"));
        if (resource?.Stream is null) return System.Drawing.SystemIcons.Application;
        using (resource.Stream) { using var icon = new System.Drawing.Icon(resource.Stream); return (System.Drawing.Icon)icon.Clone(); }
    }
    private static void NormalizePlacement(NoteData note)
    {
        var proposed = new System.Drawing.Rectangle((int)note.Left, (int)note.Top, Math.Max(220, (int)note.Width), Math.Max(160, (int)note.Height));
        var screen = Screen.AllScreens.OrderByDescending(s => System.Drawing.Rectangle.Intersect(s.WorkingArea, proposed).Width * System.Drawing.Rectangle.Intersect(s.WorkingArea, proposed).Height).FirstOrDefault() ?? Screen.PrimaryScreen;
        if (screen is null) return; var area = screen.WorkingArea;
        var clamped = NaraNote.Core.Utilities.WindowPlacement.Clamp(new(note.Left, note.Top, note.Width, note.Height), new(area.X, area.Y, area.Width, area.Height));
        note.Left = clamped.X; note.Top = clamped.Y; note.Width = clamped.Width; note.Height = clamped.Height;
    }
    private static void PlaceFileParameterNoteCentered(NoteData note)
    {
        var screen = Screen.FromPoint(System.Windows.Forms.Cursor.Position) ?? Screen.PrimaryScreen;
        if (screen is null) return;
        var area = screen.WorkingArea;
        note.Left = area.Left + (area.Width - note.Width) / 2;
        note.Top = area.Top + (area.Height - note.Height) / 2;
    }
    // Screen work areas are physical pixels while window bounds are DIPs, so the final check runs on the
    // shown window and converts its monitor's work area into the window's own coordinate space.
    private static void EnsureFullyVisible(Window window, bool center = false)
    {
        // Moving onto a monitor with a different DPI can rescale the window, so re-check a few times.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!TryGetWorkAreaInDips(window, out var area)) return;
            var current = new RectData(window.Left, window.Top, window.Width, window.Height);
            if (center && attempt == 0)
                current = current with { X = area.X + (area.Width - current.Width) / 2, Y = area.Y + (area.Height - current.Height) / 2 };
            var target = NaraNote.Core.Utilities.WindowPlacement.ClampFullyVisible(current, area);
            if (Math.Abs(target.X - window.Left) < 0.5 && Math.Abs(target.Y - window.Top) < 0.5 &&
                Math.Abs(target.Width - window.Width) < 0.5 && Math.Abs(target.Height - window.Height) < 0.5) return;
            window.Width = target.Width; window.Height = target.Height;
            window.Left = target.X; window.Top = target.Y;
        }
    }
    private static bool TryGetWorkAreaInDips(Window window, out RectData area)
    {
        area = default;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || PresentationSource.FromVisual(window) is null) return false;
        var pixels = Screen.FromHandle(hwnd).WorkingArea;
        var topLeft = window.PointFromScreen(new System.Windows.Point(pixels.Left, pixels.Top));
        var bottomRight = window.PointFromScreen(new System.Windows.Point(pixels.Right, pixels.Bottom));
        area = new(window.Left + topLeft.X, window.Top + topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y);
        return area.Width > 0 && area.Height > 0;
    }
    private NoteData? GetLastActiveNote()
    {
        if (_lastActiveNoteId is { } id && State.Notes.FirstOrDefault(note => note.Id == id && note.IsOpen) is { } active) return active;
        return State.Notes.Where(note => note.IsOpen).OrderByDescending(note => note.LastModifiedUtc).FirstOrDefault();
    }
    private void PlaceNewNoteBesideAnchor(NoteData note, NoteData? anchor)
    {
        var (screen, area) = GetMonitorWorkArea(anchor);
        var occupied = _windows
            .Where(pair => Screen.FromHandle(new WindowInteropHelper(pair.Value).Handle).DeviceName == screen.DeviceName)
            .Select(pair => State.Notes.First(noteData => noteData.Id == pair.Key))
            .Select(existing => new RectData(existing.Left, existing.Top, existing.Width, existing.Height));
        var placed = NaraNote.Core.Utilities.WindowPlacement.FindNonOverlapping(
            new(note.Left, note.Top, note.Width, note.Height), area, occupied, edgeMargin: 12);
        note.Left = placed.X; note.Top = placed.Y; note.Width = placed.Width; note.Height = placed.Height;
    }
    private (Screen Screen, RectData WorkArea) GetMonitorWorkArea(NoteData? anchor)
    {
        if (anchor is not null && _windows.TryGetValue(anchor.Id, out var window) && new WindowInteropHelper(window).Handle is var hwnd && hwnd != IntPtr.Zero)
        {
            var screen = Screen.FromHandle(hwnd); var pixels = screen.WorkingArea;
            var topLeft = window.PointFromScreen(new System.Windows.Point(pixels.Left, pixels.Top));
            var bottomRight = window.PointFromScreen(new System.Windows.Point(pixels.Right, pixels.Bottom));
            return (screen, new(window.Left + topLeft.X, window.Top + topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y));
        }
        var fallback = Screen.FromPoint(System.Windows.Forms.Cursor.Position); var area = fallback.WorkingArea;
        return (fallback, new(area.X, area.Y, area.Width, area.Height));
    }
    private void SetupHotKeys()
    {
        var useNewNote = State.Settings.UseGlobalHotKeys && State.Settings.UseNewNoteHotKey;
        var useToggleNotes = State.Settings.UseGlobalHotKeys && State.Settings.UseToggleNotesHotKey;
        if (!useNewNote && !useToggleNotes)
        {
            _hotKeys?.Dispose();
            _hotKeys = null;
            return;
        }
        _hotKeys ??= new GlobalHotKeyManager();
        var newNote = State.Settings.GlobalHotKeys.GetValueOrDefault("NewNote", "Ctrl+Alt+N");
        var toggle = State.Settings.GlobalHotKeys.GetValueOrDefault("ToggleNotes", "Ctrl+Alt+H");
        if (useNewNote)
        {
            if (!_hotKeys.Register(100, newNote, () => RunGlobalShortcut(newNote, () => NewNote()))) _logger.Error("HotKey", new InvalidOperationException($"Could not register {newNote}."));
        }
        else _hotKeys.Unregister(100);
        if (useToggleNotes)
        {
            if (!_hotKeys.Register(101, toggle, () => RunGlobalShortcut(toggle, () => ToggleAll(!_windows.Values.Any(w => w.IsVisible))))) _logger.Error("HotKey", new InvalidOperationException($"Could not register {toggle}."));
        }
        else _hotKeys.Unregister(101);
    }
    private void RunGlobalShortcut(string shortcut, Action globalAction)
    {
        // RegisterHotKey consumes the keystroke before the focused note receives PreviewKeyDown.
        if (HotKeyDefinition.TryParse(shortcut, out var key) &&
            key == new HotKeyDefinition(HotKeyModifiers.Control | HotKeyModifiers.Alt, 'H') &&
            _windows.Values.FirstOrDefault(window => window.IsActive) is { } active)
            active.HideCurrentNote();
        else globalAction();
    }
    public void Dispose() { _reminderTimer?.Stop(); _hotKeys?.Dispose(); _tray?.Dispose(); _appIcon?.Dispose(); _debounce?.Dispose(); _saveGate.Dispose(); }
}
