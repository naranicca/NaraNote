using NaraNote.Core.Models;

namespace NaraNote.Core.Utilities;

public sealed record ReminderOccurrence(DateTimeOffset DueUtc, string Name);

public static class ReminderSchedule
{
    public static DateTimeOffset? NextDue(NoteData note) =>
        note.Reminders.Where(r => r.IsEnabled).Min(r => (DateTimeOffset?)r.NextDueUtc);

    public static double[] ClockMarkerAngles(NoteData note, DateTimeOffset nowUtc, TimeZoneInfo? timeZone = null) =>
        ClockReminders(note, nowUtc, timeZone).Angles;

    public static (double[] Angles, DateTimeOffset? NextDueUtc) ClockReminders(
        NoteData note, DateTimeOffset nowUtc, TimeZoneInfo? timeZone = null)
    {
        var upcoming = ClockEntries(note, nowUtc, timeZone ?? TimeZoneInfo.Local).ToArray();
        var angles = upcoming.Select(entry => entry.Angle).Distinct().ToArray();
        return (angles, upcoming.Length > 0 ? upcoming[0].Reminder.NextDueUtc : null);
    }

    public static IEnumerable<ReminderData> RemindersAtClockMarker(
        NoteData note, DateTimeOffset nowUtc, double angle, TimeZoneInfo? timeZone = null) =>
        ClockEntries(note, nowUtc, timeZone ?? TimeZoneInfo.Local)
            .Where(entry => entry.Angle == angle).Select(entry => entry.Reminder);

    private static IEnumerable<(double Angle, ReminderData Reminder)> ClockEntries(
        NoteData note, DateTimeOffset nowUtc, TimeZoneInfo timeZone)
    {
        var end = nowUtc.AddHours(12);
        return note.Reminders
            .Where(r => r.IsEnabled && r.NextDueUtc > nowUtc && r.NextDueUtc <= end)
            .OrderBy(r => r.NextDueUtc)
            .Select(r => (HourHandAngle(TimeZoneInfo.ConvertTime(r.NextDueUtc, timeZone).DateTime), r));
    }

    public static double HourHandAngle(DateTime time) => time.TimeOfDay.TotalSeconds % (12 * 60 * 60) / 120;

    public static bool ShouldAutoHide(NoteData note, DateTimeOffset nowUtc) =>
        note.AutoHideReminders && NextDue(note) > nowUtc;

    public static IReadOnlyList<ReminderOccurrence> TakeDue(NoteData note, DateTimeOffset nowUtc, TimeZoneInfo? timeZone = null)
    {
        var due = note.Reminders.Where(r => r.IsEnabled && r.NextDueUtc <= nowUtc)
            .OrderBy(r => r.NextDueUtc).ToList();
        if (due.Count == 0) return [];

        var occurrences = new List<ReminderOccurrence>(due.Count);
        foreach (var reminder in due)
        {
            // Snapshot the alert before advancing a recurring schedule or removing a one-shot.
            occurrences.Add(new(reminder.NextDueUtc, reminder.Name));
            AdvanceAfterTrigger(reminder, nowUtc, timeZone);
        }
        var completed = due.Where(r => r.Recurrence == ReminderRecurrence.Once).ToHashSet();
        if (completed.Count > 0) note.Reminders.RemoveAll(completed.Contains);
        return occurrences;
    }

    public static void AdvanceAfterTrigger(ReminderData reminder, DateTimeOffset nowUtc, TimeZoneInfo? timeZone = null)
    {
        if (!reminder.IsEnabled) return;
        if (reminder.Recurrence == ReminderRecurrence.Once) { reminder.IsEnabled = false; return; }
        timeZone ??= TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        if (reminder.Recurrence == ReminderRecurrence.Monthly)
        {
            var day = Math.Clamp(reminder.DayOfMonth, 1, 31);
            for (var offset = 0; offset <= 13; offset++)
            {
                var month = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(offset);
                var date = month.AddDays(Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
                var unspecified = DateTime.SpecifyKind(date + reminder.TimeOfDay, DateTimeKind.Unspecified);
                if (timeZone.IsInvalidTime(unspecified)) continue;
                var monthlyCandidateUtc = TimeZoneInfo.ConvertTimeToUtc(unspecified, timeZone);
                if (monthlyCandidateUtc <= nowUtc.UtcDateTime) continue;
                reminder.NextDueUtc = new DateTimeOffset(monthlyCandidateUtc, TimeSpan.Zero);
                return;
            }
            reminder.IsEnabled = false;
            return;
        }
        var days = reminder.Recurrence == ReminderRecurrence.Daily
            ? Enum.GetValues<DayOfWeek>()
            : reminder.DaysOfWeek.Distinct().ToArray();
        if (days.Length == 0) { reminder.IsEnabled = false; return; }
        var selected = days.ToHashSet();
        for (var offset = 0; offset <= 8; offset++)
        {
            var date = nowLocal.Date.AddDays(offset);
            if (!selected.Contains(date.DayOfWeek)) continue;
            var unspecified = DateTime.SpecifyKind(date + reminder.TimeOfDay, DateTimeKind.Unspecified);
            if (timeZone.IsInvalidTime(unspecified)) continue;
            var candidateUtc = TimeZoneInfo.ConvertTimeToUtc(unspecified, timeZone);
            if (candidateUtc <= nowUtc.UtcDateTime) continue;
            reminder.NextDueUtc = new DateTimeOffset(candidateUtc, TimeSpan.Zero);
            return;
        }
        reminder.IsEnabled = false;
    }
}
