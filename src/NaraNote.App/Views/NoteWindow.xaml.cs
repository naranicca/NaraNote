using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Ink;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using NaraNote.App.Services;
using NaraNote.App.Localization;
using NaraNote.App.ViewModels;
using NaraNote.Core.Commands;
using NaraNote.Core.Drawing;
using NaraNote.Core.Models;
using NaraNote.Core.Utilities;
using NaraNote.Infrastructure.Persistence;
using Microsoft.Win32;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using System.Xml;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Colors = System.Windows.Media.Colors;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using FontFamily = System.Windows.Media.FontFamily;
using Image = System.Windows.Controls.Image;
using MessageBox = System.Windows.MessageBox;
using Cursors = System.Windows.Input.Cursors;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using IDataObject = System.Windows.IDataObject;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace NaraNote.App.Views;

public partial class NoteWindow : Window
{
    private const int WmKillFocus = 0x0008, WmNcHitTest = 0x0084, WmImeStartComposition = 0x010D, WmImeEndComposition = 0x010E, WmImeComposition = 0x010F, Grip = 6;
    private const int WmTabletQuerySystemGestureStatus = 0x02CC;
    private const int TabletGestureDisableFlags = 0x00000001 /*PressAndHold*/ | 0x00000008 /*PenTabFeedback*/ | 0x00000010 /*PenBarrelFeedback*/
        | 0x00010000 /*Flicks*/ | 0x00080000 /*SmoothScrolling*/ | 0x00100000 /*FlickFallbackKeys*/;
    private const int GcsCompStr = 0x0008, GcsResultStr = 0x0800, CfsForcePosition = 0x0020;
    private const int NiCompositionStr = 0x0015, CpsCancel = 0x0004;
    private const int DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34;
    private const int DwmWindowCornerPreferenceRound = 2;
    private const uint DwmColorNone = 0xFFFFFFFE;
    private const double DefaultPenThickness = 3.5;
    private static readonly Guid StrokeIdProperty = new("6DD0CE91-4A58-4F3C-922E-5D891B0B29A4");
    private static readonly double[] PenThicknessSteps = [1d, 2d, DefaultPenThickness, 6d, 10d];
    private static IHighlightingDefinition? _luaHighlighting;
    private readonly NoteData _note; private readonly AppController _controller; private readonly NoteViewModel _vm;
    private bool _loading = true; private readonly ScribbleRecognizer _scribble = new();
    private readonly UndoManager _history = new();
    private readonly NoteDocumentExporter _documentExporter = new();
    private NoteElement? _selectedElement;
    private FrameworkElement? _selectedVisual;
    private System.Windows.Point _dragOrigin;
    private (double X, double Y) _elementOrigin;
    private bool _inkObjectDragActive;
    private const double StylusTextScrollDragThreshold = 6d;
    private const double TextScrollInertiaDecayPerSecond = 0.05d;
    private const double TextScrollInertiaStopSpeed = 15d;
    private bool _stylusTextDragActive;
    private bool _stylusTextScrolling;
    private System.Windows.Point _stylusTextDragStart;
    private double _stylusTextScrollStartVerticalOffset;
    private double _stylusTextScrollStartHorizontalOffset;
    private System.Windows.Point _stylusScrollLastPoint;
    private int _stylusScrollLastTimestamp;
    private System.Windows.Vector _stylusScrollVelocity;
    private bool _textScrollInertiaActive;
    private System.Windows.Vector _textScrollInertiaVelocity;
    private TimeSpan? _textScrollInertiaLastTick;
    private StylusDevice? _windowDragPen;
    private bool _stylusWindowDragActive => _windowDragPen is not null || _pointerTitleDragId is not null;
    private System.Windows.Point _stylusWindowDragStartScreen;
    private System.Windows.Point _stylusWindowDragStartPosition;
    private int _resizeEdge;
    private int _hoverResizeEdge;
    private const double CornerGrip = 16, PenDownEdgeTolerance = 14;
    private System.Drawing.Point _resizeStartCursor;
    private System.Windows.Point _stylusResizeStartScreen;
    private Rect _resizeStartBounds;
    private bool _stylusResizeActive;
    private InkCanvasEditingMode _inkModeBeforeStylusResize;
    private bool _inkHitTestBeforeStylusResize;
    private InkCanvasEditingMode _highlighterModeBeforeStylusResize;
    private bool _highlighterHitTestBeforeStylusResize;
    private bool _inkInputActive;
    private ContextMenu? _headerMenu;
    private MenuItem? _reminderMenuItem;
    private System.Windows.Point? _shiftLineAnchor;
    private DateTime _lastInkAutoExpandUtc = DateTime.MinValue;
    private const double InkScrollSpacerBuffer = 24d;
    private double _inkScrollSpacerHeight;
    private bool _imeCompositionActive;
    private double _imeCompositionWidth;
    private HwndSource? _imeHwndSource;
    private DateTime _observedExportWriteUtc;
    private long _observedExportLength = -1;
    private bool _hasObservedExportVersion;
    private bool _observedExportExists;
    private bool _checkingExternalFile;
    private bool _reminderAnimationActive;
    private readonly List<ReminderOccurrence> _pendingReminders = [];
    private bool _reminderPressPending;
    private int _reminderPressSequence;
    private System.Windows.Point _reminderPressStart;
    private double _reminderOriginalLeft;
    private SoundPlayer? _reminderSoundPlayer;
    private readonly NoteSearchResults _searchResults = new();
    private readonly DispatcherTimer _countdownTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _clockTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _markerHoverTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
    private double? _hoveredMarkerAngle;
    private double? _pressedMarkerAngle;
    private System.Windows.Controls.ToolTip? _markerToolTip;
    private long _clockMarkerMinute = -1;
    private DateTimeOffset? _clockNextReminderUtc;
    private Task _activationFileCheck = Task.CompletedTask;
    public NoteWindow(NoteData note, AppController controller)
    {
        if (!note.IsSyntaxLanguageExplicit && note.SyntaxLanguage == "PlainText") note.SyntaxLanguage = "Auto";
        InitializeComponent(); _note = note; _controller = controller; _vm = new(note, controller.ScheduleSave); DataContext = _vm;
        Stylus.SetIsFlicksEnabled(this, false);
        _countdownTimer.Tick += (_, _) => UpdateReminderCountdown();
        _clockTimer.Tick += (_, _) => UpdateClockTime();
        _markerHoverTimer.Tick += (_, _) => ShowMarkerToolTip();
        Surface.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(Surface_MarkerQueryCursor), true);
        Surface.PreviewMouseMove += Surface_MarkerMouseMove;
        Surface.PreviewMouseLeftButtonDown += Surface_MarkerMouseDown;
        Surface.PreviewMouseLeftButtonUp += Surface_MarkerMouseUp;
        Surface.LostMouseCapture += (_, _) => { if (!Surface.IsMouseCaptured) _pressedMarkerAngle = null; };
        Surface.MouseLeave += (_, _) => ClearMarkerHover();
        BackgroundClock.SizeChanged += (_, _) => ClearMarkerHover();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                FinishPointerResize();
                CancelTouch();
            }
            _controller.RefreshTaskbarProxy();
            UpdateReminderCountdown();
            UpdateBackgroundClock();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Normal) FinishPointerResize();
            if (WindowState == WindowState.Minimized) CancelTouch();
            UpdateBackgroundClock();
        };
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.Caret.PositionChanged += (_, _) => UpdateSearchCounter();
        Editor.TextArea.SelectionChanged += (_, _) => UpdateSearchCounter();
        Editor.TextArea.LostKeyboardFocus += Editor_LostKeyboardFocus;
        Editor.PreviewStylusDown += Editor_PreviewStylusDown;
        Editor.PreviewStylusMove += Editor_PreviewStylusMove;
        Editor.PreviewStylusUp += Editor_PreviewStylusUp;
        // covers every text paste path (Ctrl+V, Shift+Insert, context menu); detection runs
        // at background priority, i.e. after the pasted text has been inserted
        System.Windows.DataObject.AddPastingHandler(Editor.TextArea, (_, _) => ScheduleSyntaxDetection(force: true));
        SourceInitialized += (_, _) => EnableNativeWindowAppearance();
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NoteViewModel.Color)) ApplyAppearance();
            if (e.PropertyName == nameof(NoteData.IsExportDirty)) UpdateExportPathDisplay();
        };
        Left = note.Left; Top = note.Top; Width = note.Width; Height = note.Height; Topmost = note.IsAlwaysOnTop;
        ApplyPenSettings();
        InitializeToolbar();
        Editor.Text = note.Text;
        _textHighlights = new(Editor.TextArea.TextView, note, _history);
        ApplyAppearance(); RestoreElements(); BuildContextMenu(); RefreshReminderMenu();
        UpdateBackgroundClock();
        AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Reminder_PreviewMouseDown), true);
        AddHandler(Stylus.PreviewStylusDownEvent, new StylusDownEventHandler(Reminder_PreviewStylusDown), true);
        AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler(Reminder_MouseUp), true);
        AddHandler(Stylus.StylusUpEvent, new StylusEventHandler(Reminder_StylusUp), true);
        PreviewMouseWheel += Reminder_PreviewMouseWheel;
        PreviewMouseDown += SwallowPromotedPointerMouse;
        PreviewMouseMove += SwallowPromotedPointerMouse;
        PreviewMouseUp += SwallowPromotedPointerMouse;
        PreviewMouseLeftButtonDown += Resize_MouseLeftButtonDown;
        PreviewMouseMove += Resize_MouseMove;
        PreviewMouseLeftButtonUp += Resize_MouseLeftButtonUp;
        TitleArea.PreviewStylusDown += TitleArea_PreviewStylusDown;
        TitleArea.PreviewStylusMove += TitleArea_PreviewStylusMove;
        TitleArea.PreviewStylusUp += TitleArea_PreviewStylusUp;
        TitleArea.LostStylusCapture += TitleArea_LostStylusCapture;
        AddHandler(Stylus.PreviewStylusDownEvent, new StylusDownEventHandler(Resize_PreviewStylusDown), true);
        AddHandler(Stylus.PreviewStylusMoveEvent, new StylusEventHandler(Resize_PreviewStylusMove), true);
        AddHandler(Stylus.PreviewStylusInAirMoveEvent, new StylusEventHandler(Resize_PreviewStylusInAirMove), true);
        LostStylusCapture += (_, e) =>
        {
            if (_stylusResizeActive && ReferenceEquals(e.OriginalSource, this)) FinishResize();
        };
        AddHandler(Stylus.PreviewStylusUpEvent, new StylusEventHandler(Resize_PreviewStylusUp), true);
        Surface.PreviewMouseLeftButtonDown += Surface_PreviewMouseLeftButtonDown;
        InitializeInkInput();
        Ink.PreviewMouseLeftButtonDown += (_, _) => _inkInputActive = Ink.EditingMode == InkCanvasEditingMode.Ink;
        Ink.PreviewMouseMove += (_, e) => { if (_inkInputActive && e.LeftButton == MouseButtonState.Pressed) AutoExpandForInk(e.GetPosition(Surface)); };
        Ink.PreviewMouseLeftButtonUp += (_, _) => _inkInputActive = false;
        Ink.StrokeErasing += Ink_StrokeErasing;
        Highlighter.PreviewMouseLeftButtonDown += (_, _) => _inkInputActive = Highlighter.EditingMode == InkCanvasEditingMode.Ink;
        Highlighter.PreviewMouseLeftButtonUp += (_, _) => _inkInputActive = false;
        Highlighter.StrokeErasing += Highlighter_StrokeErasing;
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => UpdateScrollTransforms();
        Editor.TextArea.TextView.ElementGenerators.Add(new EndOfDocumentSpacerGenerator(() => _inkScrollSpacerHeight));
        Editor.TextArea.TextView.ElementGenerators.Add(new ImeCompositionSpacerGenerator(() => _imeCompositionActive ? Editor.CaretOffset : -1, () => _imeCompositionWidth));
        Ink.Strokes.StrokesChanged += NoteStrokesChanged;
        Highlighter.Strokes.StrokesChanged += NoteStrokesChanged;
        Ink.AddHandler(Stylus.PreviewStylusMoveEvent, new StylusEventHandler(Ink_PreviewStylusMoveForObjectDrag), true);
        Ink.AddHandler(Stylus.PreviewStylusUpEvent, new StylusEventHandler(Ink_PreviewStylusUpForObjectDrag), true);
        Ink.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Ink_PreviewMouseDownForObjectSelection), true);
        Ink.AddHandler(Mouse.PreviewMouseMoveEvent, new System.Windows.Input.MouseEventHandler(Ink_PreviewMouseMoveForObjectDrag), true);
        Ink.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(Ink_PreviewMouseUpForObjectDrag), true);
        Ink.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Ink_PreviewMouseDownForStraightLine), true);
        Ink.PreviewMouseMove += (_, _) => UpdateShiftLineCursor();
        MouseLeave += (_, _) => { if (_resizeEdge == 0) { Mouse.OverrideCursor = null; _hoverResizeEdge = 0; } };
        AddHandler(DragDrop.PreviewDragEnterEvent, new System.Windows.DragEventHandler(Surface_DragOver), true);
        AddHandler(DragDrop.PreviewDragOverEvent, new System.Windows.DragEventHandler(Surface_DragOver), true);
        AddHandler(DragDrop.PreviewDropEvent, new System.Windows.DragEventHandler(Surface_Drop), true);
        LocationChanged += (_, _) => { if (_reminderAnimationActive) return; _note.Left = Left; _note.Top = Top; TouchLayout(); };
        SizeChanged += (_, _) =>
        {
            _note.Width = Width; _note.Height = Height; _controller.RememberFileParameterNoteSize(_note); UpdateSearchBarLayout(); LayoutToolbar(); UpdateExportPathDisplay(); TouchLayout();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateInkScrollSpacer));
        };
        Activated += NoteWindow_Activated;
        AddHandler(Keyboard.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler(Window_PreviewKeyDown), true);
        PreviewKeyUp += Window_PreviewKeyUp;
        Deactivated += (_, _) =>
        {
            ClearMarkerHover();
            CancelMarkerPen();
            CancelTouch();
            FinishPointerResize();
            FinishSurfaceInk();
            FinishPointerTitleDrag(canceled: true);
            ResetShiftLineMode(); FinishStylusWindowDrag(); CancelInkObjectDrag(); CancelStylusTextScroll();
        };
        RememberExportFileVersion();
        _loading = false;
    }
    public void FocusEditor(NoteBodyMatch? match = null)
    {
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (match is not null)
            {
                FocusSearchResult(match);
                return;
            }
            FocusEditorTextArea(true);
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => FocusEditorTextArea(false)));
        }));
    }
    private async void FocusSearchResult(NoteBodyMatch hit)
    {
        await _activationFileCheck;
        if (!IsVisible || !IsActive) return;
        var text = Editor.Text;
        int start = hit.Start, length = hit.Length;
        if (start > text.Length - length || !text.AsSpan(start, length).SequenceEqual(hit.Text.AsSpan(hit.Start, length)))
        {
            // An externally linked document can reload when its window becomes active.
            var updated = new NoteSearchResults();
            updated.Update(text, hit.Match, false, false);
            if (updated.Count == 0)
            {
                OpenSearch();
                SearchTextBox.Text = hit.Match;
                return;
            }
            var next = updated.FirstAtOrAfter(start);
            (start, length) = updated[Math.Min(next, updated.Count - 1)];
        }
        SearchBar.Visibility = Visibility.Collapsed;
        _searchResults.Clear();
        SwitchToTextMode();
        FocusEditorTextArea(false);
        SelectEditorRange(start, length);
    }
    private void FocusEditorTextArea(bool moveCaretToEnd)
    {
        if (!IsVisible || !IsActive) return;
        Editor.TextArea.Focus();
        Keyboard.Focus(Editor.TextArea);
        if (moveCaretToEnd) Editor.CaretOffset = Editor.Text.Length;
        CommandManager.InvalidateRequerySuggested();
    }
    public void ApplyAppSettings()
    {
        ApplyPenSettings();
        ArrangeToolbar();
    }
    public void ApplyLanguage()
    {
        RefreshToolLabels();
        SettingsButton.ToolTip = UiText.Get("Menu");
        CloseNoteButton.ToolTip = UiText.Get("CloseNote");
        ExportDirtyIndicator.ToolTip = UiText.Get("DirtyExport");
        ReplaceToggle.ToolTip = ReplaceButton.Content = UiText.Get("Replace");
        ReplacementText.ToolTip = UiText.Get("ReplaceWith");
        ReplaceAllButton.Content = UiText.Get("ReplaceAll");
        System.Windows.Automation.AutomationProperties.SetName(ReplaceToggle, UiText.Get("Replace"));
        System.Windows.Automation.AutomationProperties.SetName(ReplacementText, UiText.Get("ReplaceWith"));
        BuildContextMenu();
        RefreshReminderMenu();
        UpdateExportPathDisplay();
    }
    private string ReminderMenuHeader => _note.Reminders.Count == 0
        ? UiText.Get("ReminderMenu") : UiText.Format("ManageReminders", _note.Reminders.Count);
    public void RefreshReminderMenu()
    {
        ClearMarkerHover();
        if (_reminderMenuItem is not null)
            _reminderMenuItem.Header = ReminderMenuHeader;
        var count = _note.Reminders.Count;
        ReminderBadge.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ReminderCount.Text = count.ToString();
        ReminderCountdown.Visibility = _reminderAnimationActive || ReminderSchedule.NextDue(_note) != null
            ? Visibility.Visible : Visibility.Collapsed;
        ReminderButton.ToolTip = UiText.Get("Reminder");
        UpdateReminderCountdown();
        if (_clockTimer.IsEnabled) UpdateClockTime(refreshMarkers: true);
        LayoutToolbar();
    }
    private bool IsReminderDisplayActive => _note.Reminders.Count > 0 || _reminderAnimationActive;
    private void UpdateReminderCountdown()
    {
        _countdownTimer.Stop();
        if (!IsVisible) return;
        var elapsed = _pendingReminders.Count > 0;
        var target = elapsed ? _pendingReminders[0].DueUtc : ReminderSchedule.NextDue(_note);
        if (target is null) return;
        var now = DateTimeOffset.UtcNow;
        var amount = elapsed ? now - target.Value : target.Value - now;
        if (elapsed && amount < TimeSpan.Zero) amount = TimeSpan.Zero;
        ReminderCountdown.Text = FormatReminderTime(amount, elapsed, compact: true);
        if (!elapsed && amount <= TimeSpan.Zero) return;
        var seconds = amount.TotalSeconds;
        var nextChange = seconds >= 60 ? (elapsed ? 60 - seconds % 60 : seconds % 60) + 0.05 : 1;
        _countdownTimer.Interval = TimeSpan.FromSeconds(Math.Min(60, nextChange));
        _countdownTimer.Start();
    }
    private void ReminderButton_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (!IsReminderDisplayActive) return;
        var now = DateTimeOffset.UtcNow;
        var lines = new List<string>();
        foreach (var alert in _pendingReminders)
        {
            lines.Add($"{FormatReminderTime(now - alert.DueUtc, true)}  {alert.Name}".TrimEnd());
        }
        foreach (var reminder in _note.Reminders.OrderByDescending(r => r.IsEnabled).ThenBy(r => r.NextDueUtc))
        {
            var when = ReminderDisplay.When(reminder, _note.Use24HourFormat);
            var status = reminder.IsEnabled ? FormatReminderTime(reminder.NextDueUtc - now, false) : UiText.Get("ReminderOff");
            lines.Add($"{when}  ·  {ReminderDisplay.Repeat(reminder)}  ·  {status}  {reminder.Name}".TrimEnd());
        }
        ReminderButton.ToolTip = new TextBlock { Text = string.Join(Environment.NewLine, lines), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
    }
    private static string FormatReminderTime(TimeSpan amount, bool elapsed, bool compact = false)
    {
        if (!elapsed && amount <= TimeSpan.Zero) return UiText.Get("Soon");
        var unit = compact ? "Short" : elapsed ? "Elapsed" : "Remaining";
        var text = amount.TotalDays >= 1 ? UiText.Format(unit + "Days", amount.Days, amount.Hours, amount.Minutes)
            : amount.TotalHours >= 1 ? UiText.Format(unit + "Hours", amount.Hours, amount.Minutes)
            : amount.TotalMinutes >= 1 ? UiText.Format(unit + "Minutes", amount.Minutes)
            : UiText.Format(unit + "Seconds", (int)Math.Ceiling(amount.TotalSeconds));
        return compact && elapsed ? "+" + text : text;
    }
    private void UpdateReminderOverlay()
    {
        ReminderMessage.Text = string.Join(Environment.NewLine, _pendingReminders
            .Select(r => r.Name).Where(name => !string.IsNullOrWhiteSpace(name)));
        ReminderOverlay.Visibility = ReminderMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReminderMessageScroll.ScrollToTop();
    }
    private void Reminder_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!ReminderOverlay.IsVisible || ReminderMessageScroll.ScrollableHeight <= 0) return;
        ReminderMessageScroll.ScrollToVerticalOffset(ReminderMessageScroll.VerticalOffset - e.Delta * 0.5);
        e.Handled = true;
    }
    public void ActivateForReminder(IReadOnlyList<ReminderOccurrence> occurrences)
    {
        _pendingReminders.InsertRange(0, occurrences.OrderByDescending(r => r.DueUtc));
        UpdateReminderOverlay();
        var alreadyActive = _reminderAnimationActive;
        _reminderAnimationActive = true;
        RefreshReminderMenu();
        StartReminderSound();
        if (alreadyActive) return;
        _reminderPressPending = false;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Topmost = true;
        _reminderOriginalLeft = Left;
        var rotation = new RotateTransform();
        Frame.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        Frame.RenderTransform = rotation;
        var shake = new DoubleAnimation(-1.5, 1.5, TimeSpan.FromMilliseconds(100))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(shake, 30);
        rotation.BeginAnimation(RotateTransform.AngleProperty, shake);
        var windowShake = new DoubleAnimation(_reminderOriginalLeft - 6, _reminderOriginalLeft + 6, TimeSpan.FromMilliseconds(70))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(windowShake, 30);
        BeginAnimation(LeftProperty, windowShake, HandoffBehavior.SnapshotAndReplace);
    }
    private void ReminderFocusTimer_Tick(object? sender, EventArgs e) => ForceReminderFocus();
    private void StartReminderSound()
    {
        StopReminderSound();
        var path = _controller.State.Settings.ReminderSoundPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            _reminderSoundPlayer = new SoundPlayer(path);
            _reminderSoundPlayer.Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _controller.LogError("ReminderSound", ex);
            StopReminderSound();
        }
    }
    private void StopReminderSound()
    {
        if (_reminderSoundPlayer is null) return;
        try { _reminderSoundPlayer.Stop(); }
        catch (Exception ex) when (ex is InvalidOperationException) { _controller.LogError("ReminderSound", ex); }
        _reminderSoundPlayer.Dispose();
        _reminderSoundPlayer = null;
    }
    private void ForceReminderFocus()
    {
        if (!_reminderAnimationActive) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Topmost = true;
        Activate();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) ForceForegroundWindow(hwnd);
        FocusEditor();
    }
    private static void ForceForegroundWindow(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        var currentThread = GetCurrentThreadId();
        var foregroundThread = foreground == IntPtr.Zero ? 0u : GetWindowThreadProcessId(foreground, IntPtr.Zero);
        var attached = foregroundThread != 0 && foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            _ = ShowWindow(hwnd, 9);
            _ = BringWindowToTop(hwnd);
            _ = SetForegroundWindow(hwnd);
            _ = SetActiveWindow(hwnd);
            _ = SetFocus(hwnd);
        }
        finally { if (attached) _ = AttachThreadInput(currentThread, foregroundThread, false); }
    }
    private void StopReminderAnimation(bool applyAutoHide = true)
    {
        if (!_reminderAnimationActive) return;
        BeginAnimation(LeftProperty, null);
        Left = _reminderOriginalLeft;
        if (Frame.RenderTransform is RotateTransform rotation)
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        Frame.RenderTransform = Transform.Identity;
        _reminderAnimationActive = false;
        _pendingReminders.Clear();
        UpdateReminderOverlay();
        StopReminderSound();
        RefreshReminderMenu();
        Topmost = _note.IsAlwaysOnTop;
        if (applyAutoHide && ReminderSchedule.ShouldAutoHide(_note, DateTimeOffset.UtcNow))
            Hide();
    }
    private void Reminder_PreviewMouseDown(object sender, MouseButtonEventArgs e) => BeginReminderPress();
    private void Reminder_PreviewStylusDown(object sender, StylusDownEventArgs e) => BeginReminderPress();
    private void BeginReminderPress()
    {
        ClearMarkerHover();
        if (!_reminderAnimationActive) return;
        StopReminderAnimation(applyAutoHide: false);
        _reminderPressStart = new System.Windows.Point(Left, Top);
        _reminderPressSequence++;
        _reminderPressPending = true;
    }
    private void QueueReminderPressCompletion()
    {
        if (!_reminderPressPending) return;
        var sequence = _reminderPressSequence;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (sequence == _reminderPressSequence)
                FinishReminderPress(moved: _resizeEdge != 0 || PointerGestureActive || HasMovedSince(_reminderPressStart));
        }, System.Windows.Threading.DispatcherPriority.Background);
    }
    private void Reminder_MouseUp(object sender, MouseButtonEventArgs e) => FinishReminderPress(moved: false);
    private void Reminder_StylusUp(object sender, StylusEventArgs e) => FinishReminderPress(moved: false);
    private void FinishReminderPress(bool moved)
    {
        if (!_reminderPressPending) return;
        _reminderPressPending = false;
        if (!moved && IsVisible && ReminderSchedule.ShouldAutoHide(_note, DateTimeOffset.UtcNow)) Hide();
    }
    private bool HasMovedSince(System.Windows.Point start) => Math.Abs(Left - start.X) > 2 || Math.Abs(Top - start.Y) > 2;

    private void Editor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CommitImeComposition();
        Editor.TextArea.Caret.Hide();
    }
    private static bool IsPenStylusDevice(StylusDevice? device) => device?.TabletDevice?.Type == TabletDeviceType.Stylus;
    private void Editor_PreviewStylusDown(object sender, StylusDownEventArgs e)
    {
        if (!IsPenStylusDevice(e.StylusDevice)) return;
        BeginPenTextDrag(e.GetPosition(Editor), e.Timestamp);
    }
    private void BeginPenTextDrag(System.Windows.Point point, int timestamp)
    {
        StopTextScrollInertia();
        _stylusTextDragActive = true;
        _stylusTextScrolling = false;
        _stylusTextDragStart = point;
        _stylusTextScrollStartVerticalOffset = Editor.VerticalOffset;
        _stylusTextScrollStartHorizontalOffset = Editor.HorizontalOffset;
        _stylusScrollLastPoint = _stylusTextDragStart;
        _stylusScrollLastTimestamp = timestamp;
        _stylusScrollVelocity = default;
    }
    private void Editor_PreviewStylusMove(object sender, StylusEventArgs e)
    {
        if (!_stylusTextDragActive) return;
        MovePenTextDrag(e.GetPosition(Editor), e.Timestamp, captureStylus: true);
        if (_stylusTextScrolling) e.Handled = true;
    }
    private void MovePenTextDrag(System.Windows.Point point, int timestamp, bool captureStylus)
    {
        var delta = point - _stylusTextDragStart;
        if (!_stylusTextScrolling)
        {
            if (Math.Abs(delta.X) < StylusTextScrollDragThreshold && Math.Abs(delta.Y) < StylusTextScrollDragThreshold)
            {
                _stylusScrollLastPoint = point; _stylusScrollLastTimestamp = timestamp;
                return;
            }
            _stylusTextScrolling = true;
            Editor.TextArea.ClearSelection();
            if (captureStylus) Stylus.Capture(Editor, CaptureMode.SubTree);
        }
        Editor.ScrollToVerticalOffset(_stylusTextScrollStartVerticalOffset - delta.Y);
        Editor.ScrollToHorizontalOffset(_stylusTextScrollStartHorizontalOffset - delta.X);
        UpdateStylusScrollVelocity(point, timestamp);
    }
    private void UpdateStylusScrollVelocity(System.Windows.Point point, int timestamp)
    {
        var elapsedSeconds = (timestamp - _stylusScrollLastTimestamp) / 1000d;
        if (elapsedSeconds > 0)
        {
            var instant = (point - _stylusScrollLastPoint) / elapsedSeconds;
            _stylusScrollVelocity = _stylusScrollVelocity * 0.7 + instant * 0.3;
        }
        _stylusScrollLastPoint = point; _stylusScrollLastTimestamp = timestamp;
    }
    private void Editor_PreviewStylusUp(object sender, StylusEventArgs e)
    {
        if (!_stylusTextDragActive) return;
        FinishPenTextDrag();
        // Keep PreviewStylusUp unhandled. WPF's pointer stack expects a touch device
        // when promoting a handled stylus up, but a pen does not have one.
    }
    private void FinishPenTextDrag()
    {
        _stylusTextDragActive = false;
        if (!_stylusTextScrolling) return;
        _stylusTextScrolling = false;
        if (ReferenceEquals(Stylus.Captured, Editor)) Stylus.Capture(null);
        if (Mouse.Captured is not null) Mouse.Capture(null);
        Editor.TextArea.ClearSelection();
        BeginTextScrollInertia(_stylusScrollVelocity);
        FinishReminderPress(moved: true);
    }
    private void CancelStylusTextScroll()
    {
        StopTextScrollInertia();
        if (!_stylusTextDragActive) return;
        _stylusTextDragActive = false;
        if (!_stylusTextScrolling) return;
        _stylusTextScrolling = false;
        if (ReferenceEquals(Stylus.Captured, Editor)) Stylus.Capture(null);
        if (Mouse.Captured is not null) Mouse.Capture(null);
    }
    private void BeginTextScrollInertia(System.Windows.Vector velocity)
    {
        if (velocity.Length < TextScrollInertiaStopSpeed) return;
        _textScrollInertiaVelocity = velocity;
        _textScrollInertiaLastTick = null;
        if (_textScrollInertiaActive) return;
        _textScrollInertiaActive = true;
        CompositionTarget.Rendering += TextScrollInertia_Tick;
    }
    private void TextScrollInertia_Tick(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_textScrollInertiaLastTick is not { } last) { _textScrollInertiaLastTick = now; return; }
        var dt = (now - last).TotalSeconds;
        _textScrollInertiaLastTick = now;
        if (dt <= 0) return;
        Editor.ScrollToVerticalOffset(Editor.VerticalOffset - _textScrollInertiaVelocity.Y * dt);
        Editor.ScrollToHorizontalOffset(Editor.HorizontalOffset - _textScrollInertiaVelocity.X * dt);
        _textScrollInertiaVelocity *= Math.Pow(TextScrollInertiaDecayPerSecond, dt);
        if (_textScrollInertiaVelocity.Length < TextScrollInertiaStopSpeed) StopTextScrollInertia();
    }
    private void StopTextScrollInertia()
    {
        if (!_textScrollInertiaActive) return;
        _textScrollInertiaActive = false;
        CompositionTarget.Rendering -= TextScrollInertia_Tick;
    }

    private void ApplyPenSettings()
    {
        var settings = _controller.State.Settings;
        try { Ink.DefaultDrawingAttributes.Color = (Color)ColorConverter.ConvertFromString(settings.DefaultPenColor); }
        catch (FormatException) { Ink.DefaultDrawingAttributes.Color = Color.FromRgb(34, 34, 34); }
        Ink.DefaultDrawingAttributes.IgnorePressure = false;
        Ink.DefaultDrawingAttributes.FitToCurve = true;
        Ink.DefaultDrawingAttributes.StylusTip = StylusTip.Ellipse;
        SetPenThickness(Math.Clamp(settings.DefaultPenThickness, 1d, 10d), false);
    }
    private void ApplyHighlighterSettings()
    {
        Highlighter.DefaultDrawingAttributes.Color = MakeHighlighterColor(Ink.DefaultDrawingAttributes.Color);
        Highlighter.DefaultDrawingAttributes.IsHighlighter = true;
        Highlighter.DefaultDrawingAttributes.IgnorePressure = true;
        Highlighter.DefaultDrawingAttributes.FitToCurve = false;
        Highlighter.DefaultDrawingAttributes.StylusTip = StylusTip.Rectangle;
        Highlighter.DefaultDrawingAttributes.Width = Ink.DefaultDrawingAttributes.Width;
        Highlighter.DefaultDrawingAttributes.Height = Math.Max(10, Editor.FontSize * 1.15);
    }
    private static Color MakeHighlighterColor(Color penColor) => Color.FromArgb(90, penColor.R, penColor.G, penColor.B);
    private void UpdateScrollTransforms()
    {
        var offset = Editor.TextArea.TextView.ScrollOffset;
        InkScrollTransform.X = -offset.X;
        InkScrollTransform.Y = -offset.Y;
        HighlighterScrollTransform.X = -offset.X;
        HighlighterScrollTransform.Y = -offset.Y;
    }
    private double ComputeMaxInkBottom()
    {
        var max = 0d;
        foreach (var stroke in Ink.Strokes) { var bottom = stroke.GetBounds().Bottom; if (bottom > max) max = bottom; }
        foreach (var stroke in Highlighter.Strokes) { var bottom = stroke.GetBounds().Bottom; if (bottom > max) max = bottom; }
        return max;
    }
    private void UpdateInkScrollSpacer()
    {
        var maxBottom = ComputeMaxInkBottom();
        var viewportHeight = Editor.TextArea.TextView.ActualHeight;
        if (maxBottom <= viewportHeight)
        {
            if (_inkScrollSpacerHeight == 0) return;
            _inkScrollSpacerHeight = 0;
            Editor.TextArea.TextView.Redraw();
            return;
        }
        var textOnlyHeight = Math.Max(0, Editor.TextArea.TextView.DocumentHeight - _inkScrollSpacerHeight);
        var required = Math.Max(0, maxBottom - textOnlyHeight + InkScrollSpacerBuffer);
        if (Math.Abs(required - _inkScrollSpacerHeight) < 1d) return;
        _inkScrollSpacerHeight = required;
        Editor.TextArea.TextView.Redraw();
    }
    private sealed class EndOfDocumentSpacerGenerator(Func<double> heightProvider) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var end = CurrentContext.Document.TextLength;
            return startOffset <= end ? end : -1;
        }
        public override VisualLineElement? ConstructElement(int offset)
        {
            if (offset != CurrentContext.Document.TextLength) return null;
            var height = heightProvider();
            if (height <= 0) return null;
            var spacer = new System.Windows.Shapes.Rectangle { Width = 0, Height = height, Fill = Brushes.Transparent, IsHitTestVisible = false, Focusable = false };
            return new InlineObjectElement(0, spacer);
        }
    }
    private sealed class ImeCompositionSpacerGenerator(Func<int> offsetProvider, Func<double> widthProvider) : VisualLineElementGenerator
    {
        public override int GetFirstInterestedOffset(int startOffset)
        {
            var offset = offsetProvider();
            return offset >= startOffset ? offset : -1;
        }
        public override VisualLineElement? ConstructElement(int offset)
        {
            if (offset != offsetProvider()) return null;
            var width = widthProvider();
            if (width <= 0) return null;
            var spacer = new System.Windows.Shapes.Rectangle { Width = width, Height = 1, Fill = Brushes.Transparent, IsHitTestVisible = false, Focusable = false };
            return new InlineObjectElement(0, spacer);
        }
    }
    private void ApplyAppearance()
    {
        try
        {
            var background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_note.Color));
            Frame.Background = background; Background = background;
        }
        catch (FormatException) { Frame.Background = Brushes.LightYellow; Background = Brushes.LightYellow; }
        var foreground = ColorContrast.UseLightForeground(_note.Color) ? Brushes.White : Brushes.Black;
        var headerForeground = ColorContrast.UseLightForeground(_note.Color)
            ? new SolidColorBrush(Color.FromArgb(210, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(145, 0, 0, 0));
        headerForeground.Freeze();
        foreach (var button in HeaderTools.Children.OfType<Button>()) button.Foreground = headerForeground;
        SettingsButton.Foreground = CloseNoteButton.Foreground = headerForeground;
        PinButton.Background = Brushes.Transparent;
        PinButton.Opacity = 1;
        PinHeadPath.Fill = _note.IsAlwaysOnTop ? headerForeground : Brushes.Transparent;
        PinIconViewbox.RenderTransform = new RotateTransform(_note.IsAlwaysOnTop ? 0 : 90);
        PinButton.ToolTip = UiText.Get(_note.IsAlwaysOnTop ? "DisableAlwaysOnTop" : "AlwaysOnTop");
        ExportPathTextBlock.Foreground = foreground; //headerForeground;
        ExportDirtyIndicator.Foreground = foreground; //headerForeground;
        UpdateExportPathDisplay();
        Foreground = foreground; Editor.Foreground = foreground; Editor.FontSize = _note.FontSize; Editor.FontFamily = new FontFamily(_note.FontFamily);
        Editor.TextArea.SelectionCornerRadius = Math.Clamp(Editor.FontSize * 0.18, 1.5, 6.0);
        ApplyHighlighterSettings();
        ApplySyntaxHighlighting();
        ApplyCaptionTypography();
        UpdateInkScrollSpacer();
    }
    private void ApplyCaptionTypography()
    {
        if (ObjectCanvas is null) return;
        foreach (var caption in ObjectCanvas.Children.OfType<TextBlock>().Where(x => x.Tag is ImageElement or FileAttachmentElement))
        {
            caption.FontFamily = Editor.FontFamily; caption.FontSize = Editor.FontSize; caption.Foreground = Editor.Foreground;
        }
        foreach (var captionEditor in ObjectCanvas.Children.OfType<TextBox>())
        {
            captionEditor.FontFamily = Editor.FontFamily; captionEditor.FontSize = Editor.FontSize; captionEditor.Foreground = Editor.Foreground;
        }
    }
    private void New_Click(object sender, RoutedEventArgs e) => _controller.NewNote(_note);
    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        _note.IsAlwaysOnTop = !_note.IsAlwaysOnTop;
        Topmost = _note.IsAlwaysOnTop;
        ApplyAppearance();
        _vm.Touch(markExportDirty: false);
    }
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_controller.State.Settings) { Owner = this };
        var confirmed = dialog.ShowDialog() == true;
        ApplyAppearance(); if (confirmed) _controller.ApplySettings(); await _controller.SaveNowAsync();
    }
    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        OpenNoteMenu(false);
        e.Handled = true;
    }
    private void OpenNoteMenu(bool focusFirstItem)
    {
        var menu = _headerMenu ??= CreateNoteMenu(includeEditCommands: false);
        menu.PlacementTarget = SettingsButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        if (!focusFirstItem) return;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            menu.Items.OfType<MenuItem>().FirstOrDefault()?.Focus()));
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    protected override void OnClosing(CancelEventArgs e)
    {
        StopReminderAnimation(false);
        FinishPointerResize();
        CancelTouch();
        FinishPointerTitleDrag(canceled: true);
        CommitImeComposition();
        base.OnClosing(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        FinishSurfaceInk();
        _countdownTimer.Stop();
        _clockTimer.Stop();
        ClearMarkerHover();
        StopTextScrollInertia();
        EndImeComposition();
        if (_imeHwndSource is not null)
        {
            _imeHwndSource.RemoveHook(ImeWndProc);
            _imeHwndSource.RemoveHook(NoteInputWndProc);
        }
        PersistInk(); _controller.Closed(_note); base.OnClosed(e);
    }
    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_pointerResizeId is not null || _stylusWindowDragActive) { e.Handled = true; return; }
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        var start = new System.Windows.Point(Left, Top);
        DragMove(); e.Handled = true;
        FinishReminderPress(moved: HasMovedSince(start));
    }
    private void TitleArea_PreviewStylusDown(object sender, StylusDownEventArgs e)
    {
        if (_pointerResizeId is not null || _pointerTitleDragId is not null) { e.Handled = true; return; }
        var point = e.GetPosition(this);
        if (GetInteractiveResizeEdge(point) != 0) return;
        if (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null) return;
        FinishStylusWindowDrag();
        var device = e.StylusDevice;
        if (!device.Capture(TitleArea, CaptureMode.SubTree)) return;
        _windowDragPen = device;
        _stylusWindowDragStartScreen = PointToScreen(point);
        _stylusWindowDragStartPosition = new System.Windows.Point(Left, Top);
        e.Handled = true;
    }
    private void TitleArea_PreviewStylusMove(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice != _windowDragPen || e.StylusDevice.Captured != TitleArea) return;
        var current = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = _stylusWindowDragStartPosition.X + (current.X - _stylusWindowDragStartScreen.X) / dpi.DpiScaleX;
        Top = _stylusWindowDragStartPosition.Y + (current.Y - _stylusWindowDragStartScreen.Y) / dpi.DpiScaleY;
        e.Handled = true;
    }
    private void TitleArea_PreviewStylusUp(object sender, StylusEventArgs e)
    {
        if (e.StylusDevice != _windowDragPen) return;
        var moved = HasMovedSince(_stylusWindowDragStartPosition);
        FinishStylusWindowDrag();
        FinishReminderPress(moved);
        // e.Handled stays false: see Editor_PreviewStylusUp.
    }
    private void TitleArea_LostStylusCapture(object sender, StylusEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, TitleArea) || e.StylusDevice != _windowDragPen) return;
        FinishStylusWindowDrag();
        FinishReminderPress(moved: true);
    }
    private void FinishStylusWindowDrag()
    {
        if (_windowDragPen is not { } device) return;
        _windowDragPen = null;
        if (device.Captured == TitleArea) device.Capture(null);
        TouchLayout();
    }
    private static T? FindAncestor<T>(DependencyObject source) where T : DependencyObject
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current)) if (current is T match) return match;
        return null;
    }
    private bool PointerGestureActive => _pointerResizeId is not null || _markerPen is not null || _touch is not null || _stylusResizeActive ||
        _stylusWindowDragActive || _inkObjectDragActive || _stylusTextScrolling;
    private void SwallowPromotedPointerMouse(object sender, MouseEventArgs e)
    {
        if (_pointerResizeId is not null ||
            (e.StylusDevice is not null && PointerGestureActive)) e.Handled = true;
    }
    private bool IsPenDrivenMouseEvent(MouseEventArgs e) =>
        _pointerResizeId is not null || _stylusResizeActive || e.StylusDevice is not null;
    private void Resize_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsPenDrivenMouseEvent(e)) return;
        if (IsPointerOverHeaderButton(e.GetPosition(this))) return;
        var edge = GetInteractiveResizeEdge(e.GetPosition(this));
        if (edge == 0) return;
        _resizeEdge = edge; _resizeStartCursor = System.Windows.Forms.Cursor.Position; _resizeStartBounds = new Rect(Left, Top, Width, Height);
        Mouse.Capture(this, CaptureMode.SubTree); e.Handled = true;
    }
    private void Resize_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pointerResizeId is not null) return;
        if (_resizeEdge == 0)
        {
            if (IsPointerOverHeaderButton(e.GetPosition(this))) { Mouse.OverrideCursor = null; return; }
            Mouse.OverrideCursor = CursorForEdge(GetInteractiveResizeEdge(e.GetPosition(this))); return;
        }
        if (IsPenDrivenMouseEvent(e)) return;
        if (e.LeftButton != MouseButtonState.Pressed) { FinishResize(); return; }
        var current = System.Windows.Forms.Cursor.Position; var dpi = VisualTreeHelper.GetDpi(this);
        var dx = (current.X - _resizeStartCursor.X) / dpi.DpiScaleX; var dy = (current.Y - _resizeStartCursor.Y) / dpi.DpiScaleY;
        ApplyResizeDelta(dx, dy);
        e.Handled = true;
    }
    private void Resize_PreviewStylusDown(object sender, StylusDownEventArgs e)
    {
        if (_pointerResizeId is not null) { e.Handled = true; return; }
        if (_stylusResizeActive) FinishResize(restoreInkNow: true);
        var point = e.GetPosition(this);
        if (IsPointerOverHeaderButton(point)) return;
        var edge = GetPenResizeEdge(point);
        if (edge == 0) return;
        FinishSurfaceInk();
        if (!e.StylusDevice.Capture(this, CaptureMode.SubTree)) return;
        _resizeEdge = edge;
        _stylusResizeStartScreen = PointToScreen(point);
        _resizeStartBounds = new Rect(Left, Top, Width, Height);
        _stylusResizeActive = true;
        _inkModeBeforeStylusResize = Ink.EditingMode;
        _inkHitTestBeforeStylusResize = Ink.IsHitTestVisible;
        _highlighterModeBeforeStylusResize = Highlighter.EditingMode;
        _highlighterHitTestBeforeStylusResize = Highlighter.IsHitTestVisible;
        Ink.EditingMode = InkCanvasEditingMode.None;
        Ink.IsHitTestVisible = false;
        Highlighter.EditingMode = InkCanvasEditingMode.None;
        Highlighter.IsHitTestVisible = false;
        _inkInputActive = false;
        ResetShiftLineMode();
        e.Handled = true;
    }
    private int GetPenResizeEdge(System.Windows.Point point)
    {
        var edge = GetInteractiveResizeEdge(point);
        if (edge == 0 && _hoverResizeEdge != 0 && GetInteractiveResizeEdge(point, PenDownEdgeTolerance) == _hoverResizeEdge)
            return _hoverResizeEdge;
        return edge;
    }
    private void Resize_PreviewStylusInAirMove(object sender, StylusEventArgs e)
    {
        if (_resizeEdge != 0 || _pointerResizeId is not null) return;
        var point = e.GetPosition(this);
        _hoverResizeEdge = IsPointerOverHeaderButton(point) ? 0 : GetInteractiveResizeEdge(point);
        Mouse.OverrideCursor = CursorForEdge(_hoverResizeEdge);
    }
    private void Resize_PreviewStylusMove(object sender, StylusEventArgs e)
    {
        if (!_stylusResizeActive || !ReferenceEquals(Stylus.Captured, this)) return;
        ApplyStylusResizePosition(e);
        e.Handled = true;
    }
    private void Resize_PreviewStylusUp(object sender, StylusEventArgs e)
    {
        if (!_stylusResizeActive) return;
        if (ReferenceEquals(Stylus.Captured, this)) ApplyStylusResizePosition(e);
        FinishResize();
        FinishReminderPress(moved: true);
        // e.Handled stays false: see Editor_PreviewStylusUp.
    }
    private void ApplyStylusResizePosition(StylusEventArgs e)
    {
        var current = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        ApplyResizeDelta((current.X - _stylusResizeStartScreen.X) / dpi.DpiScaleX, (current.Y - _stylusResizeStartScreen.Y) / dpi.DpiScaleY);
    }
    private void ApplyResizeDelta(double dx, double dy)
    {
        var bounds = GetResizedBounds(_resizeStartBounds, _resizeEdge, dx, dy, MinWidth, MinHeight);
        Left = bounds.X; Top = bounds.Y; Width = bounds.Width; Height = bounds.Height;
    }
    private static Rect GetResizedBounds(Rect start, int edge, double dx, double dy, double minWidth, double minHeight)
    {
        var left = start.Left; var top = start.Top; var width = start.Width; var height = start.Height;
        if ((edge & 1) != 0) { width = Math.Max(minWidth, start.Width - dx); left = start.Right - width; }
        if ((edge & 2) != 0) width = Math.Max(minWidth, start.Width + dx);
        if ((edge & 4) != 0) { height = Math.Max(minHeight, start.Height - dy); top = start.Bottom - height; }
        if ((edge & 8) != 0) height = Math.Max(minHeight, start.Height + dy);
        return new Rect(left, top, width, height);
    }
    private void Resize_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) { if (_resizeEdge != 0 && !IsPenDrivenMouseEvent(e)) { FinishResize(); e.Handled = true; } }
    private void FinishResize(bool restoreInkNow = false)
    {
        var restoreStylusMode = _stylusResizeActive;
        var previousMode = _inkModeBeforeStylusResize;
        var previousHitTest = _inkHitTestBeforeStylusResize;
        var previousHighlighterMode = _highlighterModeBeforeStylusResize;
        var previousHighlighterHitTest = _highlighterHitTestBeforeStylusResize;
        _stylusResizeActive = false;
        _resizeEdge = 0;
        if (Mouse.Captured is not null) Mouse.Capture(null);
        if (Stylus.Captured is not null) Stylus.Capture(null);
        Mouse.OverrideCursor = null;
        TouchLayout();
        if (!restoreStylusMode) return;
        var restore = new Action(() =>
        {
            Ink.IsHitTestVisible = previousHitTest;
            Ink.EditingMode = previousMode;
            Highlighter.IsHitTestVisible = previousHighlighterHitTest;
            Highlighter.EditingMode = previousHighlighterMode;
        });
        if (restoreInkNow) restore();
        else _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, restore);
    }
    private bool IsPointerOverHeaderButton(System.Windows.Point point)
    {
        if (InputHitTest(point) is not DependencyObject hit) return false;
        var button = FindAncestor<Button>(hit);
        return button is not null && TitleArea.IsAncestorOf(button);
    }
    private int GetResizeEdge(System.Windows.Point point, double grip = Grip)
    {
        var onEdge = point.X <= grip || point.X >= ActualWidth - grip || point.Y <= grip || point.Y >= ActualHeight - grip;
        if (!onEdge) return 0;
        var corner = Math.Max(grip, CornerGrip);
        var edge = 0; if (point.X <= corner) edge |= 1; else if (point.X >= ActualWidth - corner) edge |= 2;
        if (point.Y <= corner) edge |= 4; else if (point.Y >= ActualHeight - corner) edge |= 8;
        return edge;
    }
    private int GetInteractiveResizeEdge(System.Windows.Point point, double grip = Grip)
    {
        var edge = GetResizeEdge(point, grip);
        var overTitleDragArea = point.Y > grip && point.Y <= TitleArea.ActualHeight && point.X > grip && point.X < ActualWidth - grip;
        return overTitleDragArea ? edge & ~4 : edge;
    }
    private static System.Windows.Input.Cursor? CursorForEdge(int edge) => edge switch
    {
        1 or 2 => Cursors.SizeWE, 4 or 8 => Cursors.SizeNS, 5 or 10 => Cursors.SizeNWSE,
        6 or 9 => Cursors.SizeNESW, _ => null
    };
    private void Editor_TextChanged(object? sender, EventArgs e)
    {
        if (!_loading)
        {
            _textHighlights.SaveRanges();
            _vm.Text = Editor.Text;
        }
        UpdateInkScrollSpacer();
        RefreshSearchResults();
        UpdateBackgroundClockOpacity();
    }
    private void NoteStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        UpdateInkScrollSpacer();
        UpdateBackgroundClockOpacity();
    }
    private void TouchLayout()
    {
        _note.LastModifiedUtc = DateTimeOffset.UtcNow;
        _controller.ScheduleSave();
    }

    private void OpenSearch(bool replace = false)
    {
        UpdateSearchBarLayout();
        SetReplaceExpanded(replace);
        if (!SearchBar.IsVisible && Editor.SelectionLength > 0 && Editor.SelectedText.IndexOfAny(['\r', '\n']) < 0)
            SearchTextBox.Text = Editor.SelectedText;
        SearchBar.Visibility = Visibility.Visible;
        RefreshSearchResults();
        if (replace && _searchResults.Count > 0 && CurrentSearchIndex() < 0)
            SelectSearchMatch(_searchResults.FirstAtOrAfter(Editor.CaretOffset));
        var input = replace && SearchTextBox.Text.Length > 0 ? ReplacementText : SearchTextBox;
        input.Focus();
        input.SelectAll();
    }
    private void SearchAllNotes()
    {
        var query = SearchBar.IsVisible ? SearchTextBox.Text : Editor.SelectedText;
        if (query.Contains('\n') || query.Contains('\r')) query = "";
        var dialog = new NoteSearchWindow(_controller.State.Notes, query) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.SelectedMatch is { } match)
            _controller.ShowSearchResult(match);
    }
    private void SetReplaceExpanded(bool expanded)
    {
        ReplaceRow.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ReplaceToggle.Content = expanded ? "▾" : "▸";
    }
    private void ReplaceToggle_Click(object sender, RoutedEventArgs e)
    {
        SetReplaceExpanded(!ReplaceRow.IsVisible);
        (ReplaceRow.IsVisible ? ReplacementText : SearchTextBox).Focus();
    }
    private void ReplacementText_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; ReplaceCurrent(); }
    }
    private void Replace_Click(object sender, RoutedEventArgs e) => ReplaceCurrent();
    private void ReplaceCurrent()
    {
        if (_searchResults.Count == 0) return;
        var index = CurrentSearchIndex();
        if (index < 0) index = _searchResults.FirstAtOrAfter(Editor.CaretOffset) % _searchResults.Count;
        var (start, length) = _searchResults[index];
        var replacement = ReplacementText.Text;
        Editor.Document.Replace(start, length, replacement);
        Editor.Select(start + replacement.Length, 0);
        if (_searchResults.Count > 0) SelectSearchMatch(_searchResults.FirstAtOrAfter(Editor.CaretOffset));
    }
    private void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        var replacement = ReplacementText.Text;
        // AvalonEdit raises TextChanged after EndUpdate. All offsets refer to the original text.
        using (Editor.Document.RunUpdate())
            for (var i = _searchResults.Count - 1; i >= 0; i--)
            {
                var (start, length) = _searchResults[i];
                Editor.Document.Replace(start, length, replacement);
            }
    }
    private void CloseSearch()
    {
        SearchBar.Visibility = Visibility.Collapsed;
        _searchResults.Clear();
        Editor.Focus();
    }
    private void SearchCriteriaChanged(object sender, RoutedEventArgs e) => RefreshSearchResults(selectFirst: true);
    private void SearchTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
        {
            FindSearchMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            e.Handled = true;
        }
    }
    private void SearchPrevious_Click(object sender, RoutedEventArgs e) => FindSearchMatch(true);
    private void SearchNext_Click(object sender, RoutedEventArgs e) => FindSearchMatch(false);
    private void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch();
    private void UpdateSearchBarLayout()
    {
        if (SearchBar is null || ActualWidth <= 0) return;
        SearchBar.Width = Math.Max(120, Math.Min(350, ActualWidth - 24));
        var narrow = SearchBar.Width < 325;
        Grid.SetRow(SearchCounter, narrow ? 1 : 0);
        Grid.SetColumn(SearchCounter, narrow ? 0 : 1);
        Grid.SetColumnSpan(SearchCounter, narrow ? 7 : 1);
    }
    private void FindSearchMatch(bool previous)
    {
        if (_searchResults.Count == 0) return;
        var current = CurrentSearchIndex();
        var index = current >= 0 ? current + (previous ? -1 : 1)
                                 : _searchResults.FirstAtOrAfter(Editor.CaretOffset) - (previous ? 1 : 0);
        SelectSearchMatch(index);
    }
    private void RefreshSearchResults(bool selectFirst = false)
    {
        if (SearchBar?.Visibility != Visibility.Visible) return;
        _searchResults.Update(Editor.Text, SearchTextBox.Text, SearchCaseCheckBox.IsChecked == true, SearchWordCheckBox.IsChecked == true);
        if (selectFirst && _searchResults.Count > 0)
            SelectSearchMatch(_searchResults.FirstAtOrAfter(Editor.SelectionStart));
        else
            UpdateSearchCounter();
    }
    private void SelectSearchMatch(int index)
    {
        if (index < 0) index = _searchResults.Count - 1;
        else if (index == _searchResults.Count) index = 0;
        var (start, length) = _searchResults[index];
        SelectEditorRange(start, length);
        UpdateSearchCounter();
    }
    private void SelectEditorRange(int start, int length)
    {
        Editor.Select(start, length);
        Editor.ScrollToLine(Editor.Document.GetLineByOffset(start).LineNumber);
        Editor.TextArea.Caret.BringCaretToView();
    }
    private int CurrentSearchIndex() => _searchResults.CurrentIndex(Editor.CaretOffset, Editor.SelectionStart, Editor.SelectionLength);
    private void UpdateSearchCounter()
    {
        if (SearchBar?.Visibility != Visibility.Visible) return;
        ReplaceButton.IsEnabled = ReplaceAllButton.IsEnabled = _searchResults.Count > 0;
        SearchCounter.Visibility = SearchTextBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var current = CurrentSearchIndex();
        SearchCounter.Text = current >= 0 ? $"{current + 1} / {_searchResults.Count}"
            : _searchResults.Count == 0 ? "0 / 0" : $"— / {_searchResults.Count}";
    }

    private void Editor_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.N) { _controller.NewNote(_note); e.Handled = true; }
        else if (ctrl && (e.Key == Key.Add || (e.Key == Key.OemPlus))) { _vm.FontSize += 2; ApplyAppearance(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.Subtract || e.Key == Key.OemMinus)) { _vm.FontSize -= 2; ApplyAppearance(); e.Handled = true; }
        else if (ctrl && e.Key == Key.D0) { _vm.FontSize = _controller.State.Settings.DefaultFontSize; ApplyAppearance(); e.Handled = true; }
        else if ((ctrl && e.Key == Key.V) || (!ctrl && shift && e.Key == Key.Insert)) { if (TryPasteRich()) e.Handled = true; }
        else if (e.Key is Key.Enter or Key.Return) ScheduleSyntaxDetection();
        else if (e.Key == Key.Escape && IsDrawingToolActive()) { SwitchToTextMode(); e.Handled = true; }
    }
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        ClearMarkerHover();
        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        if ((modifiers == (ModifierKeys.Control | ModifierKeys.Alt) || modifiers == (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)) && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            const double step = 5;
            switch (e.Key)
            {
                case Key.Left:
                    if (!shift)
                    {
                        Left -= step;
                        Width += step;
                    }
                    else
                    {
                        Width = Math.Max(MinWidth, Width - step);
                    }
                    break;
                case Key.Right:
                    if (!shift)
                    {
                        Width += step;
                    }
                    else
                    {
                        var newWidth = Math.Max(MinWidth, Width - step);
                        Left += Width - newWidth;
                        Width = newWidth;
                    }
                    break;
                case Key.Up:
                    if (!shift)
                    {
                        Top -= step;
                        Height += step;
                    }
                    else
                    {
                        Height = Math.Max(MinHeight, Height - step);
                    }
                    break;
                case Key.Down:
                    if(!shift)
                    {
                        Height += step;
                    }
                    else
                    {
                        var newHeight = Math.Max(MinHeight, Height - step);
                        Top += Height - newHeight;
                        Height = newHeight;
                    }
                    break;
            }
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Control && e.Key == Key.R)
        {
            if (_reminderAnimationActive) StopReminderAnimation(false);
            EditReminders(startWithNewReminder: true);
            e.Handled = true;
            return;
        }
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && (e.Key == Key.H || e.SystemKey == Key.H))
        {
            HideCurrentNote();
            e.Handled = true;
            return;
        }
        if (_reminderAnimationActive)
        {
            if (e.Key == Key.Escape) StopReminderAnimation();
            else if (e.Key == Key.PageDown) ReminderMessageScroll.PageDown();
            else if (e.Key == Key.PageUp) ReminderMessageScroll.PageUp();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.LeftShift or Key.RightShift) UpdateShiftLineCursor();
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F) { e.Handled = true; SearchAllNotes(); return; }
        if (modifiers == ModifierKeys.Control && e.Key == Key.F) { OpenSearch(); e.Handled = true; return; }
        if (modifiers == ModifierKeys.Control && e.Key == Key.H) { OpenSearch(replace: true); e.Handled = true; return; }
        if (e.Key == Key.Escape && SearchBar.Visibility == Visibility.Visible) { CloseSearch(); e.Handled = true; return; }
        if (e.Key == Key.F5 || e.SystemKey == Key.F5) { SwitchToTextMode(); e.Handled = true; return; }
        if (e.Key == Key.F6 || e.SystemKey == Key.F6) { SwitchToHighlighterMode(); e.Handled = true; return; }
        if (e.Key == Key.F7 || e.SystemKey == Key.F7) { SwitchToPenMode(); e.Handled = true; return; }
        if (e.Key == Key.F8 || e.SystemKey == Key.F8) { SwitchToEraserMode(); e.Handled = true; return; }
        if (e.Key == Key.F10 || e.SystemKey == Key.F10) { OpenNoteMenu(true); e.Handled = true; return; }
        if (e.Key == Key.Escape && IsDrawingToolActive()) { SwitchToTextMode(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { _ = ExportCurrentNoteAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }
        else if (ctrl && Ink.EditingMode == InkCanvasEditingMode.Ink && (e.Key == Key.Add || e.Key == Key.OemPlus)) { ChangePenThickness(1); e.Handled = true; }
        else if (ctrl && Ink.EditingMode == InkCanvasEditingMode.Ink && (e.Key == Key.Subtract || e.Key == Key.OemMinus)) { ChangePenThickness(-1); e.Handled = true; }
        else if (ctrl && Ink.EditingMode == InkCanvasEditingMode.Ink && (e.Key == Key.D0 || e.Key == Key.NumPad0)) { SetPenThickness(DefaultPenThickness); e.Handled = true; }
        else if (ctrl && !shift && e.Key == Key.Z && (_selectedElement is not null || Ink.EditingMode != InkCanvasEditingMode.None || Highlighter.EditingMode != InkCanvasEditingMode.None)) { _history.Undo(); RestoreElements(); RestoreInk(); _vm.Touch(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) && (_selectedElement is not null || Ink.EditingMode != InkCanvasEditingMode.None || Highlighter.EditingMode != InkCanvasEditingMode.None)) { _history.Redo(); RestoreElements(); RestoreInk(); _vm.Touch(); e.Handled = true; }
        else if (e.Key == Key.Delete && _selectedElement is not null) { DeleteElement(_selectedElement); e.Handled = true; }
        else if (e.Key == Key.Escape) ClearObjectSelection();
    }
    private bool IsDrawingToolActive() => Ink.EditingMode != InkCanvasEditingMode.None || Ink.IsHitTestVisible || Highlighter.EditingMode != InkCanvasEditingMode.None || Highlighter.IsHitTestVisible || _inkInputActive;
    private void SwitchToPenMode()
    {
        ResetSurfaceInkInput();
        StopTextScrollInertia();
        ClearObjectSelection();
        Highlighter.EditingMode = InkCanvasEditingMode.None;
        Highlighter.IsHitTestVisible = false;
        UpdateScrollTransforms();
        Ink.IsHitTestVisible = true;
        Ink.EditingMode = InkCanvasEditingMode.Ink;
        UpdateShiftLineCursor();
    }
    private void SwitchToHighlighterMode()
    {
        ResetSurfaceInkInput();
        StopTextScrollInertia();
        ClearObjectSelection();
        ResetShiftLineMode();
        Ink.EditingMode = InkCanvasEditingMode.None;
        Ink.IsHitTestVisible = false;
        UpdateScrollTransforms();
        Highlighter.IsHitTestVisible = true;
        Highlighter.EditingMode = InkCanvasEditingMode.Ink;
    }
    private void SwitchToTextMode()
    {
        ResetSurfaceInkInput();
        Ink.EditingMode = InkCanvasEditingMode.None;
        Ink.IsHitTestVisible = false;
        Highlighter.EditingMode = InkCanvasEditingMode.None;
        Highlighter.IsHitTestVisible = false;
        _inkInputActive = false;
        ResetShiftLineMode();
        ClearObjectSelection();
        Editor.Focus();
        Keyboard.Focus(Editor);
    }
    private void SwitchToEraserMode()
    {
        ResetSurfaceInkInput();
        if (!HasInk) return;
        StopTextScrollInertia();
        ClearObjectSelection();
        Ink.IsHitTestVisible = true; Ink.EditingMode = InkCanvasEditingMode.EraseByStroke;
        Highlighter.IsHitTestVisible = true; Highlighter.EditingMode = InkCanvasEditingMode.EraseByStroke;
        ResetShiftLineMode();
    }
    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift) ResetShiftLineMode();
    }
    private void ChangePenThickness(int direction)
    {
        var current = Ink.DefaultDrawingAttributes.Width;
        var next = direction > 0
            ? PenThicknessSteps.FirstOrDefault(value => value > current + .01, PenThicknessSteps[^1])
            : PenThicknessSteps.LastOrDefault(value => value < current - .01, PenThicknessSteps[0]);
        SetPenThickness(next);
    }
    private void SetPenThickness(double thickness, bool saveSetting = true)
    {
        Ink.DefaultDrawingAttributes.Width = thickness;
        Ink.DefaultDrawingAttributes.Height = thickness;
        Highlighter.DefaultDrawingAttributes.Width = thickness;
        if (saveSetting)
        {
            _controller.State.Settings.DefaultPenThickness = thickness;
            _controller.ScheduleSave();
        }
    }
    private void AutoExpandForInk(System.Windows.Point point)
    {
        const double edgeThreshold = 18;
        const double expansion = 48;
        const double maximumDimension = 2400;
        var now = DateTime.UtcNow;
        if ((now - _lastInkAutoExpandUtc).TotalMilliseconds < 80) return;
        var expandWidth = point.X >= Ink.ActualWidth - edgeThreshold && Width < maximumDimension;
        var expandHeight = point.Y >= Ink.ActualHeight - edgeThreshold && Height < maximumDimension;
        if (!expandWidth && !expandHeight) return;
        _lastInkAutoExpandUtc = now;
        if (expandWidth) Width = Math.Min(maximumDimension, Width + expansion);
        if (expandHeight) Height = Math.Min(maximumDimension, Height + expansion);
    }
    private void Ink_PreviewMouseDownForStraightLine(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || Ink.EditingMode != InkCanvasEditingMode.Ink || !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        PlaceStraightInkPoint(e.GetPosition(Ink));
    }
    private void PlaceStraightInkPoint(System.Windows.Point current)
    {
        _inkInputActive = false;
        UpdateShiftLineCursor();
        if (_shiftLineAnchor is { } start && (current - start).Length >= 1) AddStraightInkLine(start, current);
        _shiftLineAnchor = current;
    }
    private void Ink_PreviewStylusDownForObjectSelection(object sender, StylusDownEventArgs e)
    {
        if (Ink.EditingMode != InkCanvasEditingMode.Ink || !TrySelectObjectAt(e.GetPosition(Surface))) return;
        _inkInputActive = false;
        ResetShiftLineMode();
        BeginInkObjectDrag(e.GetPosition(Surface));
        if (!e.StylusDevice.Capture(Ink, CaptureMode.SubTree))
        {
            CancelInkObjectDrag();
            return;
        }
        e.Handled = true;
    }
    private void Ink_PreviewMouseDownForObjectSelection(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || e.ChangedButton != MouseButton.Left || Ink.EditingMode != InkCanvasEditingMode.Ink || !TrySelectObjectAt(e.GetPosition(Surface))) return;
        _inkInputActive = false;
        ResetShiftLineMode();
        BeginInkObjectDrag(e.GetPosition(Surface));
        Ink.CaptureMouse();
        e.Handled = true;
    }
    private void BeginInkObjectDrag(System.Windows.Point point)
    {
        if (_selectedElement is not { } element) return;
        _inkObjectDragActive = true;
        _dragOrigin = point;
        _elementOrigin = GetElementPosition(element);
    }
    private void Ink_PreviewStylusMoveForObjectDrag(object sender, StylusEventArgs e)
    {
        if (!_inkObjectDragActive || !ReferenceEquals(Stylus.Captured, Ink)) return;
        MoveSelectedElement(e.GetPosition(Surface));
        e.Handled = true;
    }
    private void Ink_PreviewStylusUpForObjectDrag(object sender, StylusEventArgs e)
    {
        if (!_inkObjectDragActive || !ReferenceEquals(Stylus.Captured, Ink)) return;
        MoveSelectedElement(e.GetPosition(Surface));
        FinishInkObjectDrag();
        Stylus.Capture(null);
        FinishReminderPress(moved: true);
    }
    private void Ink_PreviewMouseMoveForObjectDrag(object sender, MouseEventArgs e)
    {
        if (!_inkObjectDragActive || !Ink.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        MoveSelectedElement(e.GetPosition(Surface));
        e.Handled = true;
    }
    private void Ink_PreviewMouseUpForObjectDrag(object sender, MouseButtonEventArgs e)
    {
        if (!_inkObjectDragActive || !Ink.IsMouseCaptured || e.ChangedButton != MouseButton.Left) return;
        MoveSelectedElement(e.GetPosition(Surface));
        FinishInkObjectDrag();
        Ink.ReleaseMouseCapture();
        e.Handled = true;
    }
    private void FinishInkObjectDrag()
    {
        if (!_inkObjectDragActive) return;
        _inkObjectDragActive = false;
        CommitElementDrag();
    }
    private void CancelInkObjectDrag()
    {
        if (!_inkObjectDragActive) return;
        _inkObjectDragActive = false;
        if (ReferenceEquals(Stylus.Captured, Ink)) Stylus.Capture(null);
        if (Ink.IsMouseCaptured) Ink.ReleaseMouseCapture();
    }
    private bool TrySelectObjectAt(System.Windows.Point point)
    {
        var element = FindInkObjectAt(point);
        if (element is null) return false;
        SelectObject(element);
        return true;
    }
    private NoteElement? FindInkObjectAt(System.Windows.Point point) => _note.Elements
            .Where(element => element is ImageElement or FileAttachmentElement)
            .OrderByDescending(element => element.ZIndex)
            .ThenByDescending(element => _note.Elements.IndexOf(element))
            .FirstOrDefault(element => ElementContainsPoint(element, point));
    private bool ElementContainsPoint(NoteElement element, System.Windows.Point point) => element switch
    {
        ImageElement image => new Rect(image.X, image.Y, image.Width, image.Height + (string.IsNullOrWhiteSpace(image.Caption) ? 0 : Math.Max(24, Editor.FontSize * 2.5))).Contains(point),
        FileAttachmentElement attachment => new Rect(attachment.X, attachment.Y, attachment.Width, attachment.Height).Contains(point),
        _ => false
    };
    private void AddStraightInkLine(System.Windows.Point start, System.Windows.Point end)
    {
        var now = Environment.TickCount64;
        var points = new List<InkPointData> { new(start.X, start.Y, .5f, now), new(end.X, end.Y, .5f, now + 1) };
        var attributes = Ink.DefaultDrawingAttributes.Clone(); attributes.FitToCurve = false;
        var stroke = new Stroke(new StylusPointCollection(points.Select(point => new StylusPoint(point.X, point.Y, point.Pressure)))) { DrawingAttributes = attributes };
        var added = new InkStrokeElement { Points = points, Color = attributes.Color.ToString(), Thickness = attributes.Width };
        SetStrokeId(stroke, added.Id);
        Ink.Strokes.Add(stroke); _history.Execute(new DelegateCommand(() => { if (!_note.Elements.Contains(added)) _note.Elements.Add(added); }, () => _note.Elements.Remove(added))); _vm.Touch();
    }
    private void UpdateShiftLineCursor()
    {
        var active = Ink.EditingMode == InkCanvasEditingMode.Ink && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Ink.UseCustomCursor = active;
        if (active) Ink.Cursor = Cursors.Cross;
        else _shiftLineAnchor = null;
    }
    private void ResetShiftLineMode()
    {
        _shiftLineAnchor = null; Ink.UseCustomCursor = false;
    }
    private bool TryPasteRich()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var data = System.Windows.Clipboard.GetDataObject();
                if (TryGetClipboardImage(data, out var image)) { AddBitmap(image, 24, 24); return true; }
                if (data?.GetDataPresent(DataFormats.FileDrop, true) == true && data.GetData(DataFormats.FileDrop, true) is string[] files)
                {
                    foreach (var file in files) AddFile(file, 24, 24); return true;
                }
                return false;
            }
            catch (ExternalException) when (attempt < 2) { Thread.Sleep(30); }
        }
        return false;
    }
    private static bool TryGetClipboardImage(IDataObject? data, out BitmapSource image)
    {
        image = null!;
        if (data is null) return false;
        if (data.GetDataPresent(DataFormats.Bitmap, true))
        {
            if (data.GetData(DataFormats.Bitmap, true) is BitmapSource bitmapSource) { bitmapSource.Freeze(); image = bitmapSource; return true; }
            var clipboardImage = System.Windows.Clipboard.GetImage(); if (clipboardImage is not null) { clipboardImage.Freeze(); image = clipboardImage; return true; }
        }
        if (data.GetDataPresent("PNG", true) && data.GetData("PNG", true) is Stream stream)
        {
            if (stream.CanSeek) stream.Position = 0; var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); image = decoder.Frames[0]; image.Freeze(); return true;
        }
        return false;
    }
    private void Surface_DragOver(object sender, System.Windows.DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop, true) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private void Surface_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop, true) is not string[] files) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        var p = e.GetPosition(Surface); var offset = 0d;
        foreach (var file in files) { AddFile(file, p.X + offset, p.Y + offset); offset += 12; }
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }
    private void AddFile(string path, double x, double y)
    {
        switch (FileClassifier.Classify(path))
        {
            case DroppedFileKind.Text:
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length > 5 * 1024 * 1024) { MessageBox.Show(UiText.Get("LargeTextError"), "NaraNote"); break; }
                    var text = File.ReadAllText(path);
                    InsertEditorText(text);
                    _note.ExportFilePath = Path.GetFullPath(path);
                    // A dropped text file establishes the current baseline; edits made afterwards
                    // will mark the linked file as dirty through NoteViewModel.Touch().
                    _note.IsExportDirty = false;
                    RememberExportFileVersion();
                    UpdateExportPathDisplay();
                    _controller.ScheduleSave();
                    ScheduleSyntaxDetection(path, preserveExportBaseline: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(UiText.Get("ReadFileError"), "NaraNote"); }
                break;
            case DroppedFileKind.Image:
                try { var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.UriSource = new Uri(path); bitmap.EndInit(); bitmap.Freeze(); AddBitmap(bitmap, x, y); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { MessageBox.Show(UiText.Get("OpenImageError"), "NaraNote"); } break;
            default: AddAttachment(new() { OriginalFilePath = path, DisplayName = GetAttachmentDisplayName(path), X = x, Y = y }); break;
        }
    }
    public void OpenDroppedFile(string path) => AddFile(path, 24, 24);
    private void InsertEditorText(string text)
    {
        var offset = Editor.SelectionStart;
        Editor.Document.Replace(offset, Editor.SelectionLength, text);
        Editor.CaretOffset = offset + text.Length;
    }
    private void AddBitmap(BitmapSource bitmap, double x, double y)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NaraNote", "images"); Directory.CreateDirectory(root);
        var path = Path.Combine(root, $"{Guid.NewGuid():N}.png"); using (var stream = File.Create(path)) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream); }
        var size = ImageSizing.Initial(bitmap.PixelWidth, bitmap.PixelHeight, Math.Max(80, Surface.ActualWidth - 40), Math.Max(80, Surface.ActualHeight - 40));
        var placedX = Math.Clamp(x, 0, Math.Max(0, Surface.ActualWidth - size.Width));
        var placedY = Math.Clamp(y, 0, Math.Max(0, Surface.ActualHeight - size.Height));
        AddImageElement(new() { StoredFilePath = path, X = placedX, Y = placedY, Width = size.Width, Height = size.Height });
    }
    private void AddImageElement(ImageElement element) { _history.Execute(new DelegateCommand(() => _note.Elements.Add(element), () => _note.Elements.Remove(element))); RestoreElements(); SelectObject(element); _vm.Touch(); }
    private void RenderImage(ImageElement element)
    {
        if (!File.Exists(element.StoredFilePath)) return;
        var image = new Image { Width = element.Width, Height = element.Height, Stretch = Stretch.Uniform, Source = new BitmapImage(new Uri(element.StoredFilePath)), ToolTip = string.IsNullOrWhiteSpace(element.Caption) ? null : element.Caption };
        image.Tag = element; image.Cursor = Cursors.SizeAll;
        Canvas.SetLeft(image, element.X); Canvas.SetTop(image, element.Y); Panel.SetZIndex(image, element.ZIndex); ObjectCanvas.Children.Add(image);
        AttachObjectInteraction(image, element); AddImageHandles(image, element);
        if (!string.IsNullOrWhiteSpace(element.Caption))
        {
            var caption = new TextBlock { Text = element.Caption, Width = element.Width, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Tag = element, Cursor = Cursors.IBeam, FontFamily = Editor.FontFamily, FontSize = Editor.FontSize, Foreground = Editor.Foreground };
            Canvas.SetLeft(caption, element.X); Canvas.SetTop(caption, element.Y + element.Height + 2); Panel.SetZIndex(caption, element.ZIndex); ObjectCanvas.Children.Add(caption);
            caption.MouseLeftButtonDown += (_, e) => { SelectObject(element); BeginCaptionEdit(element); e.Handled = true; };
            AttachObjectContextMenu(caption, element);
        }
    }
    private void AddAttachment(FileAttachmentElement element) { _history.Execute(new DelegateCommand(() => _note.Elements.Add(element), () => _note.Elements.Remove(element))); RestoreElements(); SelectObject(element); _vm.Touch(); }
    private void RenderAttachment(FileAttachmentElement element)
    {
        if (element.Height <= 44.5) { element.Width = Math.Max(element.Width, 176); element.Height = 120; }
        var exists = File.Exists(element.OriginalFilePath) || Directory.Exists(element.OriginalFilePath);
        var content = new Grid { Margin = new Thickness(6, 4, 6, 5) };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var icon = new Image { Source = ShellIconProvider.GetIcon(element.OriginalFilePath), Width = 48, Height = 48, Stretch = Stretch.Uniform, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center, Opacity = exists ? 1 : .42 };
        content.Children.Add(icon);
        var visual = new Border { Child = content, Width = element.Width, Height = element.Height, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ToolTip = element.OriginalFilePath, Cursor = Cursors.SizeAll };
        visual.Tag = element; Canvas.SetLeft(visual, element.X); Canvas.SetTop(visual, element.Y); Panel.SetZIndex(visual, element.ZIndex); ObjectCanvas.Children.Add(visual); AttachObjectInteraction(visual, element);
        var caption = new TextBlock { Text = element.DisplayName, Width = element.Width, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Tag = element, Cursor = Cursors.Hand, FontFamily = Editor.FontFamily, FontSize = Editor.FontSize, Foreground = Editor.Foreground, ToolTip = element.OriginalFilePath, Opacity = exists ? 1 : .58 };
        Canvas.SetLeft(caption, element.X); Canvas.SetTop(caption, element.Y + element.Height + 2); Panel.SetZIndex(caption, element.ZIndex); ObjectCanvas.Children.Add(caption);
        caption.MouseLeftButtonDown += (_, e) => { SelectObject(element); if (e.ClickCount >= 2) OpenAttachment(element); e.Handled = true; };
        AttachObjectContextMenu(caption, element);
        AddAttachmentHandles(visual, element);
    }
    private static void OpenAttachment(FileAttachmentElement element)
    {
        try { if (!File.Exists(element.OriginalFilePath) && !Directory.Exists(element.OriginalFilePath)) { MessageBox.Show(UiText.Get("AttachmentMissing"), "NaraNote"); return; } Process.Start(new ProcessStartInfo(element.OriginalFilePath) { UseShellExecute = true }); }
        catch { MessageBox.Show(UiText.Get("AttachmentOpenError"), "NaraNote"); }
    }
    private static string GetAttachmentDisplayName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }
    private void BeginCaptionEdit(ImageElement element)
    {
        const double captionSpace = 34;
        if (element.Y + element.Height + captionSpace > Surface.ActualHeight)
        {
            element.Y = Math.Max(0, Surface.ActualHeight - element.Height - captionSpace); RestoreElements(); SelectObject(element); _vm.Touch();
        }
        var original = element.Caption; var editor = new TextBox { Text = original, Width = element.Width, MinHeight = 28, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Padding = new Thickness(4), FontFamily = Editor.FontFamily, FontSize = Editor.FontSize, Foreground = Editor.Foreground };
        Canvas.SetLeft(editor, element.X); Canvas.SetTop(editor, element.Y + element.Height + 2); Panel.SetZIndex(editor, int.MaxValue); ObjectCanvas.Children.Add(editor);
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() => { editor.Focus(); Keyboard.Focus(editor); editor.SelectAll(); }));
        var completed = false;
        void Finish(bool commit)
        {
            if (completed) return; completed = true; ObjectCanvas.Children.Remove(editor);
            if (commit) { var updated = editor.Text.Trim(); if (updated != original) _history.Execute(new DelegateCommand(() => element.Caption = updated, () => element.Caption = original)); _vm.Touch(); }
            RestoreElements(); SelectObject(element);
        }
        editor.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { Finish(true); e.Handled = true; } else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; } };
        editor.LostKeyboardFocus += (_, _) => Finish(true);
    }
    private void AttachObjectInteraction(FrameworkElement visual, NoteElement element)
    {
        visual.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ClickCount >= 2 && element is ImageElement imageElement) { SelectObject(element); BeginCaptionEdit(imageElement); e.Handled = true; return; }
            if (e.ClickCount >= 2 && element is FileAttachmentElement attachmentElement) { SelectObject(element); OpenAttachment(attachmentElement); e.Handled = true; return; }
            SelectObject(element); _dragOrigin = e.GetPosition(ObjectCanvas); _elementOrigin = GetElementPosition(element); visual.CaptureMouse(); e.Handled = true;
        }), true);
        visual.AddHandler(Mouse.PreviewMouseMoveEvent, new System.Windows.Input.MouseEventHandler((_, e) =>
        {
            if (!visual.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            MoveSelectedElement(e.GetPosition(ObjectCanvas));
        }), true);
        visual.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (!visual.IsMouseCaptured) return; visual.ReleaseMouseCapture();
            CommitElementDrag();
            e.Handled = true;
        }), true);
        AttachObjectContextMenu(visual, element);
    }
    private void AttachObjectContextMenu(FrameworkElement visual, NoteElement element)
    {
        visual.ContextMenu = BuildObjectContextMenu(element);
        visual.ContextMenuOpening += (_, _) => { SelectObject(element); visual.ContextMenu = BuildObjectContextMenu(element); };
    }
    private ContextMenu BuildObjectContextMenu(NoteElement element)
    {
        var menu = new ContextMenu();
        var source = GetElementSourcePath(element);
        var saveAs = new MenuItem { Header = $"{UiText.Get("SaveAs")}...", IsEnabled = source is not null && File.Exists(source) };
        saveAs.Click += (_, _) => SaveElementAs(element);
        menu.Items.Add(saveAs);
        if (element is ImageElement imageElement)
        {
            var editCaption = new MenuItem { Header = UiText.Get("EditCaption") };
            editCaption.Click += (_, _) => { SelectObject(element); BeginCaptionEdit(imageElement); };
            menu.Items.Add(editCaption);
        }
        menu.Items.Add(new Separator());
        var delete = new MenuItem { Header = UiText.Get("Delete"), InputGestureText = "Delete" };
        delete.Click += (_, _) => DeleteElement(element);
        menu.Items.Add(delete);
        return menu;
    }
    private void DeleteElement(NoteElement element)
    {
        _history.Execute(new DelegateCommand(() => _note.Elements.Remove(element), () => _note.Elements.Add(element)));
        ClearObjectSelection(); RestoreElements(); _vm.Touch();
    }
    private static string? GetElementSourcePath(NoteElement element) => element switch
    {
        ImageElement image => image.StoredFilePath,
        FileAttachmentElement file => file.OriginalFilePath,
        _ => null
    };
    private void SaveElementAs(NoteElement element)
    {
        var source = GetElementSourcePath(element);
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) { MessageBox.Show(UiText.Get("ObjectSourceMissing"), "NaraNote"); return; }
        var extension = Path.GetExtension(source);
        var dialog = new SaveFileDialog
        {
            Title = UiText.Get("SaveAs"),
            AddExtension = true,
            OverwritePrompt = true,
            DefaultExt = extension,
            Filter = string.IsNullOrWhiteSpace(extension) ? UiText.Get("AllFilesFilter") : $"*{extension}|*{extension}|{UiText.Get("AllFilesFilter")}",
            FilterIndex = 1,
            FileName = CreateSuggestedObjectName(element, source) + extension
        };
        if (dialog.ShowDialog(this) != true) return;
        try { File.Copy(source, dialog.FileName, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            MessageBox.Show(UiText.Get("ObjectSaveError"), "NaraNote");
        }
    }
    private static string CreateSuggestedObjectName(NoteElement element, string source) => CreateSuggestedExportName(element switch
    {
        ImageElement image when !string.IsNullOrWhiteSpace(image.Caption) => image.Caption,
        FileAttachmentElement file when !string.IsNullOrWhiteSpace(file.DisplayName) => Path.GetFileNameWithoutExtension(file.DisplayName),
        _ => Path.GetFileNameWithoutExtension(source)
    });
    private void MoveSelectedElement(System.Windows.Point point)
    {
        if (_selectedElement is not { } element || _selectedVisual is not { } visual) return;
        var x = Math.Clamp(_elementOrigin.X + point.X - _dragOrigin.X, 0, Math.Max(0, ObjectCanvas.ActualWidth - visual.ActualWidth));
        var y = Math.Clamp(_elementOrigin.Y + point.Y - _dragOrigin.Y, 0, Math.Max(0, ObjectCanvas.ActualHeight - visual.ActualHeight));
        SetElementPosition(element, x, y); Canvas.SetLeft(visual, x); Canvas.SetTop(visual, y);
        if (element is ImageElement image) { PositionHandles(image); foreach (var caption in ObjectCanvas.Children.OfType<TextBlock>().Where(c => ReferenceEquals(c.Tag, image))) { Canvas.SetLeft(caption, x); Canvas.SetTop(caption, y + image.Height + 2); } }
        else if (element is FileAttachmentElement attachment) { PositionAttachmentHandles(attachment); PositionAttachmentCaption(attachment); }
    }
    private void CommitElementDrag()
    {
        if (_selectedElement is not { } element) return;
        var start = _elementOrigin; var end = GetElementPosition(element);
        if (start == end) return;
        _history.Execute(new DelegateCommand(() => SetElementPosition(element, end.X, end.Y), () => SetElementPosition(element, start.X, start.Y)));
        _vm.Touch(); RestoreElements(); SelectObject(element);
    }
    private void AddImageHandles(FrameworkElement image, ImageElement element)
    {
        foreach (var corner in Enum.GetValues<ResizeCorner>())
        {
            var resizeCursor = corner is ResizeCorner.TopLeft or ResizeCorner.BottomRight ? Cursors.SizeNWSE : Cursors.SizeNESW;
            var thumb = new Thumb { Width = 10, Height = 10, Background = Brushes.White, BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(1), Cursor = resizeCursor, Tag = (element, corner), Visibility = ReferenceEquals(_selectedElement, element) ? Visibility.Visible : Visibility.Collapsed };
            (double X, double Y, double Width, double Height) start = default;
            (double X, double Y, double Width, double Height) startScreen = default; System.Drawing.Point startCursor = default; double startLeft = 0, startTop = 0;
            thumb.DragStarted += (_, _) =>
            {
                start = (element.X, element.Y, element.Width, element.Height);
                startLeft = Left; startTop = Top; startCursor = System.Windows.Forms.Cursor.Position;
                var origin = ContentOriginInWindow();
                startScreen = (startLeft + origin.X + element.X, startTop + origin.Y + element.Y, element.Width, element.Height);
            };
            thumb.DragDelta += (_, _) =>
            {
                var dpi = VisualTreeHelper.GetDpi(this); var cursor = System.Windows.Forms.Cursor.Position;
                var r = ImageSizing.Resize(startScreen.X, startScreen.Y, startScreen.Width, startScreen.Height,
                    (cursor.X - startCursor.X) / dpi.DpiScaleX, (cursor.Y - startCursor.Y) / dpi.DpiScaleY, corner);
                var captionSpace = string.IsNullOrWhiteSpace(element.Caption) ? 0 : Math.Max(24, Editor.FontSize * 2.5);
                FitWindowToRect(r.X, r.Y, r.X + r.Width, r.Y + r.Height + captionSpace);
                var origin = ContentOriginInWindow();
                element.X = r.X - (Left + origin.X); element.Y = r.Y - (Top + origin.Y); element.Width = r.Width; element.Height = r.Height;
                image.Width = element.Width; image.Height = element.Height; Canvas.SetLeft(image, element.X); Canvas.SetTop(image, element.Y); PositionHandles(element);
            };
            thumb.DragCompleted += (_, _) =>
            {
                var end = (element.X, element.Y, element.Width, element.Height); _history.Execute(new DelegateCommand(() => ApplyBounds(element, end), () => ApplyBounds(element, start))); _vm.Touch(); RestoreElements(); SelectObject(element);
            };
            AttachObjectContextMenu(thumb, element);
            ObjectCanvas.Children.Add(thumb);
        }
        PositionHandles(element);
    }
    private void PositionHandles(ImageElement element)
    {
        foreach (var thumb in ObjectCanvas.Children.OfType<Thumb>().Where(x => x.Tag is ValueTuple<ImageElement, ResizeCorner> value && ReferenceEquals(value.Item1, element)))
        {
            var value = ((ImageElement, ResizeCorner))thumb.Tag; var left = value.Item2 is ResizeCorner.TopLeft or ResizeCorner.BottomLeft ? element.X - 5 : element.X + element.Width - 5; var top = value.Item2 is ResizeCorner.TopLeft or ResizeCorner.TopRight ? element.Y - 5 : element.Y + element.Height - 5;
            Canvas.SetLeft(thumb, left); Canvas.SetTop(thumb, top); Panel.SetZIndex(thumb, int.MaxValue);
        }
    }
    private void AddAttachmentHandles(FrameworkElement visual, FileAttachmentElement element)
    {
        foreach (var handle in Enum.GetValues<ResizeHandle>())
        {
            var cursor = handle switch
            {
                ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
                ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
                ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
                _ => Cursors.SizeNS
            };
            var thumb = new Thumb { Width = 10, Height = 10, Background = Brushes.White, BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(1), Cursor = cursor, Tag = (element, handle), Visibility = ReferenceEquals(_selectedElement, element) ? Visibility.Visible : Visibility.Collapsed };
            (double X, double Y, double Width, double Height) start = default;
            thumb.DragStarted += (_, _) => start = (element.X, element.Y, element.Width, element.Height);
            thumb.DragDelta += (_, e) =>
            {
                var resized = ObjectSizing.ResizeFree(element.X, element.Y, element.Width, element.Height, e.HorizontalChange, e.VerticalChange, handle);
                element.X = resized.X; element.Y = resized.Y; element.Width = resized.Width; element.Height = resized.Height; ConstrainAttachment(element);
                visual.Width = element.Width; visual.Height = element.Height; Canvas.SetLeft(visual, element.X); Canvas.SetTop(visual, element.Y); PositionAttachmentHandles(element); PositionAttachmentCaption(element);
            };
            thumb.DragCompleted += (_, _) =>
            {
                var end = (element.X, element.Y, element.Width, element.Height);
                _history.Execute(new DelegateCommand(() => ApplyAttachmentBounds(element, end), () => ApplyAttachmentBounds(element, start))); _vm.Touch(); RestoreElements(); SelectObject(element);
            };
            AttachObjectContextMenu(thumb, element);
            ObjectCanvas.Children.Add(thumb);
        }
        PositionAttachmentHandles(element);
    }
    private void PositionAttachmentHandles(FileAttachmentElement element)
    {
        foreach (var thumb in ObjectCanvas.Children.OfType<Thumb>().Where(x => x.Tag is ValueTuple<FileAttachmentElement, ResizeHandle> value && ReferenceEquals(value.Item1, element)))
        {
            var handle = ((FileAttachmentElement, ResizeHandle))thumb.Tag;
            var left = handle.Item2 switch { ResizeHandle.TopLeft or ResizeHandle.Left or ResizeHandle.BottomLeft => element.X - 5, ResizeHandle.Top or ResizeHandle.Bottom => element.X + element.Width / 2 - 5, _ => element.X + element.Width - 5 };
            var top = handle.Item2 switch { ResizeHandle.TopLeft or ResizeHandle.Top or ResizeHandle.TopRight => element.Y - 5, ResizeHandle.Left or ResizeHandle.Right => element.Y + element.Height / 2 - 5, _ => element.Y + element.Height - 5 };
            Canvas.SetLeft(thumb, left); Canvas.SetTop(thumb, top); Panel.SetZIndex(thumb, int.MaxValue);
        }
    }
    private void PositionAttachmentCaption(FileAttachmentElement element)
    {
        foreach (var caption in ObjectCanvas.Children.OfType<TextBlock>().Where(x => ReferenceEquals(x.Tag, element)))
        {
            caption.Width = element.Width;
            Canvas.SetLeft(caption, element.X);
            Canvas.SetTop(caption, element.Y + element.Height + 2);
        }
    }
    private void ConstrainAttachment(FileAttachmentElement element)
    {
        var availableWidth = Math.Max(1, ObjectCanvas.ActualWidth); var availableHeight = Math.Max(1, ObjectCanvas.ActualHeight);
        var minimumWidth = Math.Min(80, availableWidth); var minimumHeight = Math.Min(32, availableHeight);
        element.X = Math.Clamp(element.X, 0, Math.Max(0, availableWidth - minimumWidth)); element.Y = Math.Clamp(element.Y, 0, Math.Max(0, availableHeight - minimumHeight));
        element.Width = Math.Clamp(element.Width, minimumWidth, Math.Max(minimumWidth, availableWidth - element.X)); element.Height = Math.Clamp(element.Height, minimumHeight, Math.Max(minimumHeight, availableHeight - element.Y));
    }
    private void SelectObject(NoteElement element)
    {
        _selectedElement = element; _selectedVisual = ObjectCanvas.Children.OfType<FrameworkElement>().FirstOrDefault(x => ReferenceEquals(x.Tag, element));
        foreach (var thumb in ObjectCanvas.Children.OfType<Thumb>()) thumb.Visibility = IsHandleForElement(thumb, element) ? Visibility.Visible : Visibility.Collapsed;
        if (_selectedVisual is not null) _selectedVisual.Opacity = .86;
    }
    private static bool IsHandleForElement(Thumb thumb, NoteElement element) => thumb.Tag switch
    {
        ValueTuple<ImageElement, ResizeCorner> image => ReferenceEquals(image.Item1, element),
        ValueTuple<FileAttachmentElement, ResizeHandle> attachment => ReferenceEquals(attachment.Item1, element),
        _ => false
    };
    private void ClearObjectSelection()
    {
        if (_selectedVisual is not null) _selectedVisual.Opacity = 1; _selectedVisual = null; _selectedElement = null; foreach (var thumb in ObjectCanvas.Children.OfType<Thumb>()) thumb.Visibility = Visibility.Collapsed;
    }
    private void Surface_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectedElement is null || e.OriginalSource is not DependencyObject source) return;
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Thumb || current is FrameworkElement { Tag: NoteElement }) return;
            if (ReferenceEquals(current, Surface)) break;
        }
        ClearObjectSelection();
    }
    private static (double X, double Y) GetElementPosition(NoteElement element) => element switch { ImageElement image => (image.X, image.Y), FileAttachmentElement file => (file.X, file.Y), _ => (0, 0) };
    private static void SetElementPosition(NoteElement element, double x, double y) { if (element is ImageElement image) { image.X = x; image.Y = y; } else if (element is FileAttachmentElement file) { file.X = x; file.Y = y; } }
    private static void ApplyBounds(ImageElement element, (double X, double Y, double Width, double Height) value) { element.X = value.X; element.Y = value.Y; element.Width = value.Width; element.Height = value.Height; }
    private static void ApplyAttachmentBounds(FileAttachmentElement element, (double X, double Y, double Width, double Height) value) { element.X = value.X; element.Y = value.Y; element.Width = value.Width; element.Height = value.Height; }
    private System.Windows.Point ContentOriginInWindow() => ObjectCanvas.TranslatePoint(new System.Windows.Point(0, 0), this);
    private void FitWindowToRect(double left, double top, double right, double bottom)
    {
        const double maximumDimension = 2400;
        const double edgePadding = Grip + 10; // keep corner handles clear of the window-edge resize grip
        var newLeft = Math.Max(Math.Min(Left, left - edgePadding), Left + Width - maximumDimension);
        var newTop = Math.Max(Math.Min(Top, top - edgePadding), Top + Height - maximumDimension);
        var newRight = Math.Min(newLeft + maximumDimension, Math.Max(Left + Width, right + edgePadding));
        var newBottom = Math.Min(newTop + maximumDimension, Math.Max(Top + Height, bottom + edgePadding));
        Left = newLeft; Top = newTop; Width = newRight - newLeft; Height = newBottom - newTop;
    }
    private void RestoreElements()
    {
        var selected = _selectedElement;
        ObjectCanvas.Children.Clear();
        _selectedVisual = null;
        foreach (var element in _note.Elements.OrderBy(element => element.ZIndex))
        {
            if (element is ImageElement image) RenderImage(image);
            else if (element is FileAttachmentElement attachment) RenderAttachment(attachment);
        }
        if (selected is not null && _note.Elements.Contains(selected)) SelectObject(selected);
        UpdateBackgroundClockOpacity();
    }
    private void RestoreInk()
    {
        Ink.Strokes.Clear(); Highlighter.Strokes.Clear();
        foreach (var data in _note.Elements.OfType<InkStrokeElement>())
        {
            var points = new StylusPointCollection(data.Points.Select(p => new StylusPoint(p.X, p.Y, p.Pressure)));
            var color = (Color)ColorConverter.ConvertFromString(data.Color);
            if (data.IsHighlighter)
            {
                var stroke = new Stroke(points) { DrawingAttributes = new DrawingAttributes { Color = color, Width = data.Thickness, Height = data.HighlighterTipHeight > 0 ? data.HighlighterTipHeight : data.Thickness, IgnorePressure = true, FitToCurve = false, StylusTip = StylusTip.Rectangle, IsHighlighter = true } };
                SetStrokeId(stroke, data.Id); Highlighter.Strokes.Add(stroke);
            }
            else
            {
                var stroke = new Stroke(points) { DrawingAttributes = new DrawingAttributes { Color = color, Width = data.Thickness, Height = data.Thickness, IgnorePressure = false, FitToCurve = true, StylusTip = StylusTip.Ellipse } };
                SetStrokeId(stroke, data.Id); Ink.Strokes.Add(stroke);
            }
        }
    }
    private void PersistInk()
    {
        _note.Elements.RemoveAll(x => x is InkStrokeElement);
        foreach (var s in Ink.Strokes) _note.Elements.Add(CreateInkElement(s));
        foreach (var s in Highlighter.Strokes) _note.Elements.Add(CreateHighlighterElement(s));
    }
    private static InkStrokeElement CreateInkElement(Stroke stroke) => new()
    {
        Id = TryGetStrokeId(stroke, out var id) ? id : Guid.NewGuid(),
        Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width,
        Points = stroke.StylusPoints.Select(p => new InkPointData(p.X, p.Y, p.PressureFactor)).ToList()
    };
    private static InkStrokeElement CreateHighlighterElement(Stroke stroke) => new()
    {
        Id = TryGetStrokeId(stroke, out var id) ? id : Guid.NewGuid(),
        IsHighlighter = true, Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width, HighlighterTipHeight = stroke.DrawingAttributes.Height,
        Points = stroke.StylusPoints.Select(p => new InkPointData(p.X, p.Y, p.PressureFactor)).ToList()
    };
    private void Ink_StrokeErasing(object sender, InkCanvasStrokeErasingEventArgs erased)
        => RecordErasedStroke(erased.Stroke);
    private void Highlighter_StrokeErasing(object sender, InkCanvasStrokeErasingEventArgs erased)
        => RecordErasedStroke(erased.Stroke);
    private void RecordErasedStroke(Stroke erased)
    {
        var removed = TryGetStrokeId(erased, out var id) ? _note.Elements.OfType<InkStrokeElement>().FirstOrDefault(stroke => stroke.Id == id) : null;
        if (removed is not null)
            _history.Execute(new DelegateCommand(() => _note.Elements.Remove(removed), () => _note.Elements.Add(removed)));
        else
        {
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { PersistInk(); _vm.Touch(); }));
            return;
        }
        _vm.Touch();
    }
    private void Ink_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
        => ProcessInkStroke(e.Stroke);
    private void ProcessInkStroke(Stroke stroke)
    {
        var now = Environment.TickCount64; var pts = stroke.StylusPoints.Select((p, i) => new InkPointData(p.X, p.Y, p.PressureFactor, now - (stroke.StylusPoints.Count - i) * 8)).ToList();
        var existing = _note.Elements.OfType<InkStrokeElement>().Where(x => !x.IsHighlighter).ToList(); var result = _scribble.Analyze(pts, existing);
        if (result.IsScribble && result.TargetStrokeIds.Count > 0)
        {
            Ink.Strokes.Remove(stroke); var removed = existing.Where(x => result.TargetStrokeIds.Contains(x.Id)).ToList();
            _history.Execute(new DelegateCommand(() => _note.Elements.RemoveAll(x => removed.Contains(x)), () => _note.Elements.AddRange(removed))); RestoreInk();
        }
        else
        {
            var added = new InkStrokeElement { Points = pts, Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width };
            SetStrokeId(stroke, added.Id);
            _history.Execute(new DelegateCommand(() => { if (!_note.Elements.Contains(added)) _note.Elements.Add(added); }, () => _note.Elements.Remove(added)));
        }
        _vm.Touch();
    }
    private void Highlighter_StrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
    {
        if (TryAppendTextHighlight(e.Stroke.StylusPoints))
        {
            Highlighter.Strokes.Remove(e.Stroke);
            FinishTextHighlight(discard: false);
            return;
        }
        ProcessHighlighterStroke(e.Stroke);
    }
    private void ProcessHighlighterStroke(Stroke stroke)
    {
        var now = Environment.TickCount64;
        var pts = stroke.StylusPoints.Select((p, i) => new InkPointData(p.X, p.Y, p.PressureFactor, now - (stroke.StylusPoints.Count - i) * 8)).ToList();
        var added = new InkStrokeElement { Points = pts, IsHighlighter = true, Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width, HighlighterTipHeight = stroke.DrawingAttributes.Height };
        SetStrokeId(stroke, added.Id);
        _history.Execute(new DelegateCommand(() => { if (!_note.Elements.Contains(added)) _note.Elements.Add(added); }, () => _note.Elements.Remove(added)));
        _vm.Touch();
    }
    private static void SetStrokeId(Stroke stroke, Guid id) => stroke.AddPropertyData(StrokeIdProperty, id.ToString("D"));
    private static bool TryGetStrokeId(Stroke stroke, out Guid id)
    {
        id = default;
        return stroke.ContainsPropertyData(StrokeIdProperty)
            && stroke.GetPropertyData(StrokeIdProperty) is string value
            && Guid.TryParse(value, out id);
    }
    private void BuildContextMenu()
    {
        _headerMenu = null;
        _reminderMenuItem = null;
        var menu = CreateNoteMenu(includeEditCommands: true);
        TitleArea.ContextMenu = menu; Surface.ContextMenu = menu; Editor.ContextMenu = menu; RestoreInk();
    }
    private string BackgroundClockMenuHeader => UiText.Get(_note.HasBackgroundClock ? "RemoveClock" : "AddClock");

    private void UpdateBackgroundClockOpacity()
    {
        if (_note?.HasBackgroundClock != true) return;
        var hasContent = Ink.Strokes.Count > 0 || Highlighter.Strokes.Count > 0 ||
            ObjectCanvas.Children.Count > 0 || ImeCompositionCanvas.Children.Count > 0 ||
            !string.IsNullOrWhiteSpace(Editor.Text);
        BackgroundClock.SetDimmed(hasContent);
    }

    private double? MarkerAtMouse(MouseEventArgs e)
    {
        // Some drivers expose a pen tap as a promoted mouse click. Touch has its own gestures.
        if (!_clockTimer.IsEnabled || PointerGestureActive ||
            (e.StylusDevice is not null && !IsPenStylusDevice(e.StylusDevice)) ||
            e.RightButton != MouseButtonState.Released || e.MiddleButton != MouseButtonState.Released ||
            IsOverSearchBar(e) || e.OriginalSource is DependencyObject source && ObjectCanvas.IsAncestorOf(source))
            return null;
        return BackgroundClock.ReminderMarkerAt(e.GetPosition(BackgroundClock));
    }

    private void Surface_MarkerQueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && _pressedMarkerAngle is null) return;
        if (MarkerAtMouse(e) is null) return;
        e.Cursor = Cursors.Hand;
        e.Handled = true;
    }

    private void Surface_MarkerMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedMarkerAngle is { } pressed)
        {
            if (MarkerAtMouse(e) != pressed) Surface.ReleaseMouseCapture();
            return;
        }
        var angle = e.LeftButton == MouseButtonState.Released ? MarkerAtMouse(e) : null;
        if (_hoveredMarkerAngle == angle) return;
        ClearMarkerHover();
        if (angle is null) return;
        _hoveredMarkerAngle = angle;
        _markerHoverTimer.Start();
    }

    private void Surface_MarkerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (MarkerAtMouse(e) is not { } angle || !Surface.CaptureMouse()) return;
        _pressedMarkerAngle = angle;
        e.Handled = true;
    }

    private void Surface_MarkerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedMarkerAngle is not { } angle) return;
        e.Handled = true;
        var releasedAngle = MarkerAtMouse(e);
        _pressedMarkerAngle = null;
        Surface.ReleaseMouseCapture();
        if (releasedAngle != angle) return;
        OpenMarkerReminder(angle);
    }

    private void OpenMarkerReminder(double angle, System.Windows.Point? penPosition = null)
    {
        var reminders = ReminderSchedule.RemindersAtClockMarker(_note, DateTimeOffset.UtcNow, angle).ToArray();
        if (reminders.Length == 0) return;
        if (reminders.Length == 1)
        {
            EditReminders(reminders[0]);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = Surface, Placement = PlacementMode.MousePoint };
        if (penPosition is { } point)
        {
            menu.Placement = PlacementMode.RelativePoint;
            menu.HorizontalOffset = point.X;
            menu.VerticalOffset = point.Y;
        }
        foreach (var reminder in reminders)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = MarkerLabel(reminder), MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            item.Click += (_, _) =>
            {
                if (ReminderSchedule.RemindersAtClockMarker(_note, DateTimeOffset.UtcNow, angle).Contains(reminder))
                    EditReminders(reminder);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private string MarkerLabel(ReminderData reminder) =>
        $"{ReminderDisplay.Time(reminder, _note.Use24HourFormat)}  {reminder.Name}".TrimEnd();

    private void ShowMarkerToolTip()
    {
        _markerHoverTimer.Stop();
        if (_hoveredMarkerAngle is not { } angle) return;
        var lines = ReminderSchedule.RemindersAtClockMarker(_note, DateTimeOffset.UtcNow, angle).Select(MarkerLabel);
        var text = string.Join(Environment.NewLine, lines);
        if (text.Length == 0) return;
        _markerToolTip ??= new System.Windows.Controls.ToolTip
        {
            PlacementTarget = Surface, Placement = PlacementMode.Mouse, IsHitTestVisible = false
        };
        _markerToolTip.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        _markerToolTip.IsOpen = true;
    }

    private void ClearMarkerHover()
    {
        _markerHoverTimer.Stop();
        _hoveredMarkerAngle = null;
        if (_markerToolTip is not null) _markerToolTip.IsOpen = false;
    }

    private void UpdateClockTime(bool refreshMarkers = false)
    {
        var now = DateTimeOffset.UtcNow;
        // Refresh the target when it expires, including saved schedules with seconds.
        var minute = now.ToUnixTimeSeconds() / 60;
        if (refreshMarkers || minute != _clockMarkerMinute || _clockNextReminderUtc <= now)
        {
            _clockMarkerMinute = minute;
            var (angles, nextDueUtc) = ReminderSchedule.ClockReminders(_note, now);
            if (_hoveredMarkerAngle is { } angle && !angles.Contains(angle)) ClearMarkerHover();
            // Keep the markers visible, but wait for acknowledgement before starting the next sector.
            _clockNextReminderUtc = _reminderAnimationActive ? null : nextDueUtc;
            double? nextAngle = _clockNextReminderUtc is { } due ? ReminderSchedule.HourHandAngle(due.LocalDateTime) : null;
            BackgroundClock.SetReminderAngles(angles, nextAngle);
        }
        BackgroundClock.SetTime(now.LocalDateTime, _clockNextReminderUtc - now);
    }

    private void UpdateBackgroundClock()
    {
        UpdateBackgroundClockOpacity();
        BackgroundClock.Visibility = _note.HasBackgroundClock ? Visibility.Visible : Visibility.Collapsed;
        if (!_note.HasBackgroundClock || !IsVisible || WindowState == WindowState.Minimized)
        {
            CancelMarkerPen();
            ClearMarkerHover();
            _clockTimer.Stop();
            return;
        }

        UpdateClockTime(refreshMarkers: true);
        _clockTimer.Start();
    }

    private ContextMenu CreateNoteMenu(bool includeEditCommands)
    {
        var menu = new ContextMenu();
        AddNoteCommands(menu);
        if (includeEditCommands)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(EditCommand("Undo", ApplicationCommands.Undo, "Ctrl+Z"));
            menu.Items.Add(EditCommand("Redo", ApplicationCommands.Redo, "Ctrl+Y"));
            menu.Items.Add(new Separator());
            menu.Items.Add(EditCommand("Cut", ApplicationCommands.Cut, "Ctrl+X"));
            menu.Items.Add(EditCommand("Copy", ApplicationCommands.Copy, "Ctrl+C"));
            menu.Items.Add(EditCommand("Paste", ApplicationCommands.Paste, "Ctrl+V"));
            menu.Items.Add(EditCommand("Delete", ApplicationCommands.Delete, "Delete"));
            menu.Items.Add(EditCommand("SelectAll", ApplicationCommands.SelectAll, "Ctrl+A"));
        }
        menu.Items.Add(new Separator());
        var select = new MenuItem { Header = UiText.Get("TextMode"), IsCheckable = true, InputGestureText = "F5" };
        var highlighter = new MenuItem { Header = UiText.Get("HighlighterMode"), IsCheckable = true, InputGestureText = "F6" };
        var pen = new MenuItem { Header = UiText.Get("PenMode"), IsCheckable = true, InputGestureText = "F7" };
        var erase = new MenuItem { Header = UiText.Get("EraserMode"), IsCheckable = true, InputGestureText = "F8" };
        void UpdateToolModeMenu()
        {
            var hasInk = HasInk;
            if (!hasInk && (Ink.EditingMode == InkCanvasEditingMode.EraseByStroke || Highlighter.EditingMode == InkCanvasEditingMode.EraseByStroke))
            {
                Ink.EditingMode = InkCanvasEditingMode.None; Ink.IsHitTestVisible = false;
                Highlighter.EditingMode = InkCanvasEditingMode.None; Highlighter.IsHitTestVisible = false;
            }
            select.IsChecked = Ink.EditingMode == InkCanvasEditingMode.None && Highlighter.EditingMode == InkCanvasEditingMode.None;
            highlighter.IsChecked = Highlighter.EditingMode == InkCanvasEditingMode.Ink;
            pen.IsChecked = Ink.EditingMode == InkCanvasEditingMode.Ink;
            erase.IsChecked = Ink.EditingMode == InkCanvasEditingMode.EraseByStroke || Highlighter.EditingMode == InkCanvasEditingMode.EraseByStroke;
            erase.Visibility = hasInk ? Visibility.Visible : Visibility.Collapsed;
        }
        select.Click += (_, _) => { SwitchToTextMode(); UpdateToolModeMenu(); };
        highlighter.Click += (_, _) => { SwitchToHighlighterMode(); UpdateToolModeMenu(); };
        pen.Click += (_, _) => { SwitchToPenMode(); UpdateToolModeMenu(); };
        erase.Click += (_, _) => { SwitchToEraserMode(); UpdateToolModeMenu(); };
        menu.Items.Add(select); menu.Items.Add(highlighter); menu.Items.Add(pen); menu.Items.Add(erase); AddPenMenus(menu);
        menu.Items.Add(new Separator());
        AddSyntaxLanguageMenu(menu); AddNoteColorMenu(menu);
        menu.Items.Add(new Separator());
        var reminder = new MenuItem { Header = ReminderMenuHeader, InputGestureText = "Ctrl+R" };
        reminder.Click += Reminder_Click;
        menu.Items.Add(reminder);
        var clock = new MenuItem { Header = BackgroundClockMenuHeader };
        clock.Click += (_, _) =>
        {
            _note.HasBackgroundClock = !_note.HasBackgroundClock;
            UpdateBackgroundClock();
            clock.Header = BackgroundClockMenuHeader;
            _vm.TouchExportMetadata();
        };
        menu.Items.Add(clock);
        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = $"{UiText.Get("Settings")}..." };
        settings.Click += Settings_Click;
        menu.Items.Add(settings);
        menu.Opened += (_, _) =>
        {
            _reminderMenuItem = reminder;
            reminder.Header = ReminderMenuHeader;
            clock.Header = BackgroundClockMenuHeader;
            UpdateToolModeMenu();
        };
        return menu;
    }
    private void Reminder_Click(object sender, RoutedEventArgs e) => EditReminders();
    private void EditReminders(ReminderData? selectedReminder = null, bool startWithNewReminder = false)
    {
        _reminderPressPending = false;
        var dialog = new ReminderWindow(_note, selectedReminder, startWithNewReminder) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _note.Reminders = dialog.Result;
        _note.AutoHideReminders = dialog.AutoHide;
        _note.Use24HourFormat = dialog.Use24HourFormat;
        _controller.ScheduleSave();
        RefreshReminderMenu();
        _controller.CheckRemindersNow();
        if (!_reminderAnimationActive && ReminderSchedule.ShouldAutoHide(_note, DateTimeOffset.UtcNow))
            Hide();
    }
    private void AddSyntaxLanguageMenu(ContextMenu menu)
    {
        var syntax = new MenuItem { Header = UiText.Get("SyntaxHighlighting") };
        var languages = new (string Label, string Value)[]
        {
            (UiText.Get("AutoDetect"), "Auto"), (UiText.Get("PlainText"), "PlainText"), ("C#", "CSharp"), ("C/C++", "Cpp"), ("Python", "Python"), ("Lua", "Lua"),
            ("JSON", "Json"), ("XML", "Xml"), ("HTML", "Html"), ("JavaScript", "JavaScript"),
            ("CSS", "Css"), ("Markdown", "Markdown"), ("PowerShell", "PowerShell")
        };
        var items = new List<MenuItem>();
        foreach (var (label, value) in languages)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) =>
            {
                _note.SyntaxLanguage = value;
                _note.IsSyntaxLanguageExplicit = value != "Auto";
                ApplySyntaxHighlighting();
                _vm.TouchExportMetadata();
                if (value == "Auto") ScheduleSyntaxDetection();
            };
            items.Add(item);
            syntax.Items.Add(item);
        }
        syntax.SubmenuOpened += (_, _) =>
        {
            for (var i = 0; i < items.Count; i++) items[i].IsChecked = languages[i].Value == _note.SyntaxLanguage;
        };
        menu.Items.Add(syntax);
    }
    private void ScheduleSyntaxDetection(string? fileName = null, bool preserveExportBaseline = false, bool force = false)
    {
        if (!force && (_note.IsSyntaxLanguageExplicit || _note.SyntaxLanguage != "Auto")) return;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (!force && (_note.IsSyntaxLanguageExplicit || _note.SyntaxLanguage != "Auto")) return;
            var detected = SyntaxDetector.Detect(Editor.Text, fileName);
            if (detected is null || detected.Confidence < .75) return;
            _note.SyntaxLanguage = detected.Language;
            ApplySyntaxHighlighting();
            _vm.TouchExportMetadata();
            if (preserveExportBaseline)
            {
                _note.IsExportDirty = false;
                UpdateExportPathDisplay();
            }
        }));
    }
    private void ApplySyntaxHighlighting()
    {
        var definitionName = _note.SyntaxLanguage switch
        {
            "CSharp" => "C#",
            "Cpp" => "C++",
            "Python" => "Python",
            "Lua" => "Lua",
            "Json" => "Json",
            "Xml" => "XML",
            "Html" => "HTML",
            "JavaScript" => "JavaScript",
            "Css" => "CSS",
            "Markdown" => "MarkDown",
            "PowerShell" => "PowerShell",
            _ => null
        };
        var highlighting = definitionName switch
        {
            null => null,
            "Lua" => LoadLuaHighlighting(),
            _ => HighlightingManager.Instance.GetDefinition(definitionName)
        };
        Editor.SyntaxHighlighting = highlighting;
        Editor.ShowLineNumbers = highlighting is not null && _note.SyntaxLanguage != "Markdown";
        AdjustLineNumberMarginSpacing();
    }

    private void AdjustLineNumberMarginSpacing()
    {
        var margins = Editor.TextArea.LeftMargins;
        for (var i = 0; i < margins.Count; i++)
        {
            if (margins[i] is not ICSharpCode.AvalonEdit.Editing.LineNumberMargin lineNumberMargin) continue;
            if (i + 1 < margins.Count && ICSharpCode.AvalonEdit.Editing.DottedLineMargin.IsDottedLineMargin(margins[i + 1]))
                margins.RemoveAt(i + 1);
            var charWidth = new FormattedText("0", System.Globalization.CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight, new Typeface(Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                Editor.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
            lineNumberMargin.Margin = new Thickness(0, 0, charWidth * 3, 0);
            break;
        }
    }

    private static IHighlightingDefinition? LoadLuaHighlighting()
    {
        if (_luaHighlighting is not null) return _luaHighlighting;
        using var stream = typeof(NoteWindow).Assembly.GetManifestResourceStream("NaraNote.App.Resources.Lua.xshd");
        if (stream is null) return null;
        using var reader = XmlReader.Create(stream);
        _luaHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        return _luaHighlighting;
    }
    private MenuItem EditCommand(string label, RoutedUICommand command, string shortcut) =>
        new() { Header = UiText.Get(label), Command = command, CommandTarget = Editor.TextArea, InputGestureText = shortcut };

    private void AddNoteCommands(ContextMenu menu)
    {
        var save = new MenuItem { Header = $"{UiText.Get("SaveNote")}...", InputGestureText = "Ctrl+S" };
        save.Click += (_, _) => _ = ExportCurrentNoteAsync(false);
        menu.Items.Add(save);
        var saveAs = new MenuItem { Header = $"{UiText.Get("SaveAs")}...", InputGestureText = "Ctrl+Shift+S" };
        saveAs.Click += (_, _) => _ = ExportCurrentNoteAsync(true);
        menu.Items.Add(saveAs);
        var hideNote = new MenuItem { Header = UiText.Get("HideNote"), InputGestureText = "Ctrl+Alt+H" };
        hideNote.Click += (_, _) => HideCurrentNote();
        menu.Items.Add(hideNote);
        var search = new MenuItem { Header = UiText.Get("Search"), InputGestureText = "Ctrl+F" };
        search.Click += (_, _) => OpenSearch();
        menu.Items.Add(search);
        var replace = new MenuItem { Header = UiText.Get("Replace"), InputGestureText = "Ctrl+H" };
        replace.Click += (_, _) => OpenSearch(replace: true);
        menu.Items.Add(replace);
        var searchNotes = new MenuItem { Header = UiText.Get("SearchNotes"), InputGestureText = "Ctrl+Shift+F" };
        searchNotes.Click += (_, _) => SearchAllNotes();
        menu.Items.Add(searchNotes);
    }
    internal void HideCurrentNote()
    {
        if (_reminderAnimationActive) StopReminderAnimation(false);
        CommitImeComposition();
        _controller.Hide(_note);
    }
    private async Task ExportCurrentNoteAsync(bool saveAs)
    {
        var restoreEditorFocus = Editor.IsKeyboardFocusWithin;
        try
        {
            CommitImeComposition();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
            var snapshot = CreateExportSnapshot();
            var rich = snapshot.Elements.Count > 0 || snapshot.TextHighlights.Count > 0;
            var preferPackage = rich || snapshot.HasBackgroundClock;
            var path = _note.ExportFilePath;
            var showDialog = saveAs || string.IsNullOrWhiteSpace(path);
            while (true)
            {
                if (showDialog)
                {
                    var dialog = new SaveFileDialog
                    {
                        Title = UiText.Get("SaveDialogTitle"),
                        AddExtension = true,
                        OverwritePrompt = true,
                        DefaultExt = preferPackage ? ".naranote" : ".txt",
                        Filter = preferPackage
                            ? UiText.Get("NaraNoteFilter")
                            : UiText.Get("TextFilter"),
                        FilterIndex = 1,
                        FileName = CreateSuggestedExportName(snapshot.Text)
                    };
                    if (dialog.ShowDialog(this) != true) return;
                    path = dialog.FileName;
                }
                if (string.IsNullOrWhiteSpace(path)) return;
                if (!rich || string.Equals(Path.GetExtension(path), ".naranote", StringComparison.OrdinalIgnoreCase)) break;
                var result = MessageBox.Show(
                    UiText.Get("LossWarning"), UiText.Get("ObjectsExcluded"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (result == MessageBoxResult.Yes) break;
                if (!showDialog) return;
                path = null;
            }
            await _documentExporter.ExportAsync(snapshot, path);
            _vm.MarkExported(path);
            RememberExportFileVersion();
            UpdateExportPathDisplay();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            MessageBox.Show(UiText.Get("SaveError"), "NaraNote");
        }
        finally
        {
            if (restoreEditorFocus && IsActive) RestoreEditorFocusAfterSave();
        }
    }
    private void RestoreEditorFocusAfterSave()
    {
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (!IsActive) return;
            Editor.Focus();
            Keyboard.Focus(Editor);
            if (Editor.TextArea.IsKeyboardFocused) Editor.TextArea.Caret.Show();
        }));
    }
    private NoteData CreateExportSnapshot()
    {
        var elements = _note.Elements.Where(element => element is not InkStrokeElement).Select(element => element switch
        {
            ImageElement image => (NoteElement)new ImageElement { Id = image.Id, ZIndex = image.ZIndex, StoredFilePath = image.StoredFilePath, X = image.X, Y = image.Y, Width = image.Width, Height = image.Height, Caption = image.Caption },
            FileAttachmentElement file => new FileAttachmentElement { Id = file.Id, ZIndex = file.ZIndex, OriginalFilePath = file.OriginalFilePath, DisplayName = file.DisplayName, X = file.X, Y = file.Y, Width = file.Width, Height = file.Height },
            _ => throw new NotSupportedException($"지원하지 않는 노트 요소입니다: {element.GetType().Name}")
        }).ToList();
        elements.AddRange(Ink.Strokes.Select(stroke => (NoteElement)new InkStrokeElement
        {
            Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width,
            Points = stroke.StylusPoints.Select(point => new InkPointData(point.X, point.Y, point.PressureFactor)).ToList()
        }));
        elements.AddRange(Highlighter.Strokes.Select(stroke => (NoteElement)new InkStrokeElement
        {
            IsHighlighter = true, Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width,HighlighterTipHeight = stroke.DrawingAttributes.Height,
            Points = stroke.StylusPoints.Select(point => new InkPointData(point.X, point.Y, point.PressureFactor)).ToList()
        }));
        return new NoteData
        {
            Id = _note.Id, Width = Width, Height = Height, Color = _note.Color, FontFamily = _note.FontFamily,
            FontSize = _note.FontSize, Text = Editor.Text, TextHighlights = [.. _note.TextHighlights], SyntaxLanguage = _note.SyntaxLanguage,
            IsSyntaxLanguageExplicit = _note.IsSyntaxLanguageExplicit, HasBackgroundClock = _note.HasBackgroundClock,
            LastModifiedUtc = DateTimeOffset.UtcNow, Elements = elements
        };
    }
    private static string CreateSuggestedExportName(string text)
    {
        var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        var name = string.IsNullOrWhiteSpace(firstLine) ? $"NaraNote-{DateTime.Now:yyyyMMdd-HHmm}" : firstLine;
        foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        if (name.Length > 48) name = name[..48].Trim();
        return string.IsNullOrWhiteSpace(name) ? "NaraNote" : name;
    }
    private void UpdateExportPathDisplay()
    {
        if (ExportPathTextBlock is null) return;
        var path = _note.ExportFilePath;
        ExportPathTextBlock.Text = string.IsNullOrWhiteSpace(path) ? "" : CompactExportPath(path);
        ExportPathTextBlock.ToolTip = string.IsNullOrWhiteSpace(path) ? null : _note.IsExportDirty ? $"{path}\n{UiText.Get("DirtyExport")}" : path;
        ExportPathTextBlock.Visibility = string.IsNullOrWhiteSpace(path) ? Visibility.Collapsed : Visibility.Visible;
        ExportDirtyIndicator.Visibility = !string.IsNullOrWhiteSpace(path) && _note.IsExportDirty ? Visibility.Visible : Visibility.Collapsed;
    }
    private void NoteWindow_Activated(object? sender, EventArgs e)
    {
        _controller.NoteActivated(_note);
        if (!_checkingExternalFile) _activationFileCheck = CheckForExternalFileChangeAsync();
    }
    private void RememberExportFileVersion()
    {
        var path = _note.ExportFilePath;
        _hasObservedExportVersion = !string.IsNullOrWhiteSpace(path);
        _observedExportExists = _hasObservedExportVersion && File.Exists(path);
        if (!_observedExportExists) { _observedExportWriteUtc = default; _observedExportLength = -1; return; }
        var info = new FileInfo(path!);
        _observedExportWriteUtc = info.LastWriteTimeUtc;
        _observedExportLength = info.Length;
    }
    private async Task CheckForExternalFileChangeAsync()
    {
        if (_checkingExternalFile) return;
        var path = _note.ExportFilePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        var exists = File.Exists(path);
        if (!_hasObservedExportVersion) { RememberExportFileVersion(); return; }
        if (!exists)
        {
            if (!_observedExportExists) return;
            _observedExportExists = false;
            _observedExportWriteUtc = default;
            _observedExportLength = -1;
            _note.ExportFilePath = null;
            _note.IsExportDirty = false;
            _hasObservedExportVersion = false;
            UpdateExportPathDisplay();
            _controller.ScheduleSave();
            return;
        }
        FileInfo info;
        try { info = new FileInfo(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return; }
        var reappeared = !_observedExportExists;
        if (!reappeared && info.LastWriteTimeUtc == _observedExportWriteUtc && info.Length == _observedExportLength) return;

        _checkingExternalFile = true;
        _observedExportExists = true;
        _observedExportWriteUtc = info.LastWriteTimeUtc;
        _observedExportLength = info.Length;
        try
        {
            var answer = MessageBox.Show(this,
                UiText.Get(_note.IsExportDirty ? "ExternalChangedDirty" : "ExternalChanged"),
                "NaraNote", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return;
            var assetDirectory = AppController.NoteAssetDirectory(_note.Id);
            var imported = await _documentExporter.ImportAsync(path, assetDirectory);
            _loading = true;
            try
            {
                _note.Text = imported.Text;
                if (string.Equals(Path.GetExtension(path), ".naranote", StringComparison.OrdinalIgnoreCase))
                {
                    _note.SyntaxLanguage = imported.SyntaxLanguage;
                    _note.IsSyntaxLanguageExplicit = imported.IsSyntaxLanguageExplicit;
                    _note.HasBackgroundClock = imported.HasBackgroundClock;
                    if (!string.IsNullOrWhiteSpace(imported.Color)) _note.Color = imported.Color;
                    if (!string.IsNullOrWhiteSpace(imported.FontFamily)) _note.FontFamily = imported.FontFamily;
                    if (imported.FontSize is >= 8 and <= 72) _note.FontSize = imported.FontSize;
                    _note.Elements.Clear();
                    _note.Elements.AddRange(imported.Elements);
                }
                Editor.Text = _note.Text;
                _history.Clear();
                _textHighlights.Load(imported.TextHighlights);
                RestoreInk();
                _note.IsExportDirty = false;
                _note.LastModifiedUtc = DateTimeOffset.UtcNow;
                RestoreElements();
                ApplyAppearance();
                UpdateBackgroundClock();
                UpdateExportPathDisplay();
                _controller.ScheduleSave();
                RememberExportFileVersion();
            }
            finally { _loading = false; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or JsonException)
        {
            MessageBox.Show(this, UiText.Get("ReloadError"), "NaraNote", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _checkingExternalFile = false; }
    }
    private string CompactExportPath(string path)
    {
        var availableWidth = Math.Max(16, ActualWidth - 74 - HeaderTools.ActualWidth - (_note.IsExportDirty ? 12 : 0));
        bool Fits(string value)
        {
            var formatted = new FormattedText(value, System.Globalization.CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface(ExportPathTextBlock.FontFamily, ExportPathTextBlock.FontStyle,
                    ExportPathTextBlock.FontWeight, ExportPathTextBlock.FontStretch),
                ExportPathTextBlock.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            return formatted.WidthIncludingTrailingWhitespace <= availableWidth;
        }

        if (Fits(path)) return path;
        var fileName = Path.GetFileName(path);
        var directory = Path.GetDirectoryName(path);
        var parent = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.IsNullOrWhiteSpace(parent))
        {
            var withParent = $"…{Path.DirectorySeparatorChar}{parent}{Path.DirectorySeparatorChar}{fileName}";
            if (Fits(withParent)) return withParent;
        }
        var fileOnly = $"…{Path.DirectorySeparatorChar}{fileName}";
        if (Fits(fileOnly)) return fileOnly;

        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        for (var keep = Math.Max(1, stem.Length - 1); keep >= 1; keep--)
        {
            var prefixLength = (keep + 1) / 2;
            var suffixLength = keep / 2;
            var shortenedStem = suffixLength == 0 ? stem[..prefixLength] : $"{stem[..prefixLength]}…{stem[^suffixLength..]}";
            var candidate = $"…{Path.DirectorySeparatorChar}{shortenedStem}{extension}";
            if (Fits(candidate)) return candidate;
        }
        return extension.Length > 0 ? $"…{extension}" : "…";
    }
    private void AddNoteColorMenu(ContextMenu menu)
    {
        var colorMenu = new MenuItem { Header = UiText.Get("NoteColor") };
        PopulateNoteColors(colorMenu);
        colorMenu.SubmenuOpened += (_, _) => UpdateNoteColorChecks(colorMenu);
        menu.Items.Insert(0, colorMenu); menu.Items.Insert(1, new Separator());
    }
    private void PopulateNoteColors(ItemsControl colorMenu)
    {
        var presets = new[]
        {
            (UiText.Get("Yellow"), AppSettings.DefaultNoteColor), (UiText.Get("LightGreen"), "#FFCFF09E"), (UiText.Get("SkyBlue"), "#FFBDEBFF"),
            (UiText.Get("Pink"), "#FFFFC4D8"), (UiText.Get("Orange"), "#FFFFC27A"), (UiText.Get("LightPurple"), "#FFDCC6FF"), (UiText.Get("LightGray"), "#FFF3F3F3")
        };
        foreach (var (name, value) in presets)
        {
            var swatch = new System.Windows.Controls.Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(2), BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), BorderThickness = new Thickness(1), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)) };
            var item = new MenuItem { Header = name, Icon = swatch, IsCheckable = true, Tag = value };
            item.Click += (_, _) => { _vm.Color = value; UpdateNoteColorChecks(colorMenu); };
            colorMenu.Items.Add(item);
        }
        UpdateNoteColorChecks(colorMenu);
    }
    private void UpdateNoteColorChecks(ItemsControl colorMenu)
    {
        foreach (var item in colorMenu.Items.OfType<MenuItem>()) item.IsChecked = string.Equals(item.Tag as string, _note.Color, StringComparison.OrdinalIgnoreCase);
    }
    private void PopulatePenColors(ItemsControl colors)
    {
        foreach (var (name, value) in new[] { (UiText.Get("Black"), Color.FromRgb(0x11, 0x11, 0x11)), (UiText.Get("Red"), Color.FromRgb(0xE0, 0x30, 0x1E)), (UiText.Get("Orange"), Color.FromRgb(0xFF, 0x8C, 0x00)), (UiText.Get("Pink"), Color.FromRgb(0xFF, 0x4F, 0xA3)), (UiText.Get("Green"), Color.FromRgb(0x1E, 0x9E, 0x45)), (UiText.Get("Blue"), Color.FromRgb(0x1F, 0x6F, 0xE5)), (UiText.Get("Purple"), Color.FromRgb(0x7B, 0x3F, 0xD6)) })
        {
            var swatch = new System.Windows.Controls.Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(2), BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), BorderThickness = new Thickness(1), Background = new SolidColorBrush(value) };
            var item = new MenuItem { Header = name, Icon = swatch, IsCheckable = true, Tag = value, IsChecked = Ink.DefaultDrawingAttributes.Color == value };
            item.Click += (_, _) => { Ink.DefaultDrawingAttributes.Color = value; Highlighter.DefaultDrawingAttributes.Color = MakeHighlighterColor(value); _controller.State.Settings.DefaultPenColor = value.ToString(); _controller.ScheduleSave(); foreach (MenuItem sibling in colors.Items) sibling.IsChecked = ReferenceEquals(sibling, item); }; colors.Items.Add(item);
        }
    }
    private void AddPenMenus(ContextMenu menu)
    {
        var colors = new MenuItem { Header = UiText.Get("PenColor") };
        PopulatePenColors(colors);
        colors.SubmenuOpened += (_, _) => { foreach (MenuItem item in colors.Items) item.IsChecked = item.Tag is Color value && Ink.DefaultDrawingAttributes.Color == value; };
        var widths = new MenuItem { Header = UiText.Get("PenThickness") };
        foreach (var (name, value) in new[] { (UiText.Get("VeryThin"), 1d), (UiText.Get("Thin"), 2d), (UiText.Get("Normal"), DefaultPenThickness), (UiText.Get("Thick"), 6d), (UiText.Get("VeryThick"), 10d) })
        {
            var item = new MenuItem { Header = name, Tag = value, IsCheckable = true, IsChecked = Math.Abs(Ink.DefaultDrawingAttributes.Width - value) < .01 };
            item.Click += (_, _) => { SetPenThickness(value); foreach (MenuItem sibling in widths.Items) sibling.IsChecked = ReferenceEquals(sibling, item); }; widths.Items.Add(item);
        }
        widths.SubmenuOpened += (_, _) => { foreach (MenuItem item in widths.Items) item.IsChecked = item.Tag is double value && Math.Abs(Ink.DefaultDrawingAttributes.Width - value) < .01; };
        menu.Items.Add(new Separator()); menu.Items.Add(colors); menu.Items.Add(widths);
    }
    private void EnableNativeWindowAppearance()
    {
        if (!OperatingSystem.IsWindows()) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _imeHwndSource = HwndSource.FromHwnd(hwnd);
        _imeHwndSource?.AddHook(ImeWndProc);
        _imeHwndSource?.AddHook(NoteInputWndProc);
        var margins = new DwmMargins();
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var cornerPreference = DwmWindowCornerPreferenceRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPreference, sizeof(int));
        var borderColor = DwmColorNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(uint));
    }
    private IntPtr ImeWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTabletQuerySystemGestureStatus)
        {
            handled = true;
            return new IntPtr(TabletGestureDisableFlags);
        }
        // Commit pre-edit text before Windows releases the IME context. Waiting for
        // WPF's LostKeyboardFocus event can be too late when the whole note window
        // is deactivated, which would otherwise discard the composing syllable.
        if (msg == WmKillFocus) CommitImeComposition(hwnd);
        if (_reminderAnimationActive && msg is WmImeStartComposition or WmImeComposition)
        {
            var context = ImmGetContext(hwnd);
            if (context != IntPtr.Zero) { _ = ImmNotifyIME(context, NiCompositionStr, CpsCancel, 0); _ = ImmReleaseContext(hwnd, context); }
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WmImeStartComposition) BeginImeComposition();
        else if (msg == WmImeComposition && _imeCompositionActive)
        {
            UpdateImeComposition(hwnd, lParam);
            handled = true;
        }
        else if (msg == WmImeEndComposition) EndImeComposition();
        return IntPtr.Zero;
    }
    private void BeginImeComposition()
    {
        if (Editor.SelectionLength > 0)
        {
            var selectionStart = Editor.SelectionStart;
            Editor.Document.Remove(selectionStart, Editor.SelectionLength);
            Editor.CaretOffset = selectionStart;
            Editor.Select(selectionStart, 0);
        }
        if (_imeCompositionActive) return;
        _imeCompositionActive = true;
        SetImeCompositionWidth(0);
        Editor.TextArea.Caret.Hide();
    }
    private void SetImeCompositionWidth(double width)
    {
        if (Math.Abs(width - _imeCompositionWidth) < 0.5) return;
        _imeCompositionWidth = width;
        Editor.TextArea.TextView.Redraw();
    }
    private void EndImeComposition()
    {
        if (!_imeCompositionActive) return;
        _imeCompositionActive = false;
        ClearImeCompositionVisual();
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (Editor.TextArea.IsKeyboardFocused) Editor.TextArea.Caret.Show();
        }));
    }
    private void ClearImeCompositionVisual()
    {
        ImeCompositionCanvas.Children.Clear();
        SetImeCompositionWidth(0);
        UpdateBackgroundClockOpacity();
    }
    private void CommitImeComposition(IntPtr hwnd = default)
    {
        if (!_imeCompositionActive) return;
        if (hwnd == IntPtr.Zero) hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) { EndImeComposition(); return; }
        var context = ImmGetContext(hwnd);
        if (context == IntPtr.Zero) { EndImeComposition(); return; }
        try
        {
            var composition = ReadImeString(context, GcsCompStr);
            if (composition.Length > 0) InsertEditorText(composition);
            _ = ImmNotifyIME(context, NiCompositionStr, CpsCancel, 0);
        }
        finally { _ = ImmReleaseContext(hwnd, context); }
        EndImeComposition();
    }
    private void UpdateImeComposition(IntPtr hwnd, IntPtr compositionFlags)
    {
        Editor.TextArea.Caret.Hide();
        var context = ImmGetContext(hwnd);
        if (context == IntPtr.Zero) return;
        try
        {
            HideNativeImeComposition(context);
            if ((compositionFlags.ToInt64() & GcsResultStr) != 0)
            {
                var result = ReadImeString(context, GcsResultStr);
                if (result.Length > 0) InsertEditorText(result);
                ClearImeCompositionVisual();
                if ((compositionFlags.ToInt64() & GcsCompStr) == 0) return;
            }
            var composition = ReadImeString(context, GcsCompStr);
            if (composition.Length == 0) { ClearImeCompositionVisual(); return; }
            // The Microsoft Korean IME reports position 0 through the legacy IMM path
            // even though its visible composition caret belongs after the syllable.
            // Keep the inline pre-edit caret at the end, matching modern Windows editors.
            var cursorPosition = composition.Length;
            RenderImeComposition(composition, cursorPosition);
        }
        finally { _ = ImmReleaseContext(hwnd, context); }
    }
    private static string ReadImeString(IntPtr context, int index)
    {
        var byteCount = ImmGetCompositionString(context, index, IntPtr.Zero, 0);
        if (byteCount <= 0) return string.Empty;
        var buffer = Marshal.AllocHGlobal(byteCount);
        try
        {
            return ImmGetCompositionString(context, index, buffer, byteCount) > 0
                ? Marshal.PtrToStringUni(buffer, byteCount / 2) ?? string.Empty
                : string.Empty;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    private static void HideNativeImeComposition(IntPtr context)
    {
        var form = new CompositionForm { Style = CfsForcePosition, CurrentPosition = new NativePoint { X = -32000, Y = -32000 } };
        _ = ImmSetCompositionWindow(context, ref form);
    }
    private void RenderImeComposition(string composition, int cursorPosition)
    {
        ImeCompositionCanvas.Children.Clear();
        var view = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.CalculateCaretRectangle();
        var origin = view.TransformToAncestor(Surface).Transform(new System.Windows.Point(
            caret.Left - view.ScrollOffset.X, caret.Top - view.ScrollOffset.Y));
        var foreground = Editor.Foreground ?? Brushes.Black;
        var text = new TextBlock
        {
            Text = composition,
            FontFamily = Editor.FontFamily,
            FontSize = Editor.FontSize,
            Foreground = foreground,
            TextDecorations = TextDecorations.Underline,
            Background = Frame.Background
        };
        Canvas.SetLeft(text, origin.X);
        Canvas.SetTop(text, origin.Y);
        ImeCompositionCanvas.Children.Add(text);
        var beforeCaret = composition[..cursorPosition];
        var formatted = new FormattedText(beforeCaret, System.Globalization.CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight, new Typeface(Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            Editor.FontSize, foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var hasTrailingText = Editor.CaretOffset < Editor.Document.TextLength;
        SetImeCompositionWidth(hasTrailingText ? formatted.WidthIncludingTrailingWhitespace : 0);
        var caretLine = new System.Windows.Shapes.Line
        {
            X1 = origin.X + formatted.WidthIncludingTrailingWhitespace,
            X2 = origin.X + formatted.WidthIncludingTrailingWhitespace,
            Y1 = origin.Y + 1,
            Y2 = origin.Y + Math.Max(caret.Height, Editor.FontSize),
            Stroke = foreground,
            StrokeThickness = 1
        };
        ImeCompositionCanvas.Children.Add(caretLine);
        UpdateBackgroundClockOpacity();
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm { public int Style; public NativePoint CurrentPosition; public NativeRect Area; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hwnd);
    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr context);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionString(IntPtr context, int index, IntPtr buffer, int bufferLength);
    [DllImport("imm32.dll")]
    private static extern bool ImmSetCompositionWindow(IntPtr context, ref CompositionForm form);
    [DllImport("imm32.dll")]
    private static extern bool ImmNotifyIME(IntPtr context, int action, int index, int value);
    [StructLayout(LayoutKind.Sequential)]
    private struct DwmMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int valueSize);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmNcHitTest) return IntPtr.Zero; var point = PointFromLParam(lParam); var local = PointFromScreen(point); const double g = Grip;
        var left = local.X <= g; var right = local.X >= ActualWidth - g; var top = local.Y <= g; var bottom = local.Y >= ActualHeight - g;
        handled = left || right || top || bottom;
        return (left, right, top, bottom) switch { (true, _, true, _) => 13, (_, true, true, _) => 14, (true, _, _, true) => 16, (_, true, _, true) => 17, (true, _, _, _) => 10, (_, true, _, _) => 11, (_, _, true, _) => 12, (_, _, _, true) => 15, _ => IntPtr.Zero };
    }
    private static System.Windows.Point PointFromLParam(IntPtr value) { var n = value.ToInt64(); return new((short)(n & 0xffff), (short)((n >> 16) & 0xffff)); }
}
