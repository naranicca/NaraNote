using NaraNote.App.Localization;
using NaraNote.Core.Models;

namespace NaraNote.App.Views;

internal static class ReminderDisplay
{
    public static string Time(ReminderData reminder, bool use24Hour)
    {
        var local = reminder.NextDueUtc.ToLocalTime();
        return use24Hour ? local.ToString("HH:mm") : $"{UiText.Get(local.Hour < 12 ? "AM" : "PM")} {local:h:mm}";
    }

    public static string When(ReminderData reminder, bool use24Hour) =>
        $"{reminder.NextDueUtc.ToLocalTime():d}  {Time(reminder, use24Hour)}";

    public static string Repeat(ReminderData reminder) => reminder.Recurrence switch
    {
        ReminderRecurrence.Daily => UiText.Get("RepeatDaily"),
        ReminderRecurrence.Weekly => UiText.Get("RepeatWeekly"),
        ReminderRecurrence.SelectedWeekdays => string.Join(" · ", reminder.DaysOfWeek
            .Select(day => UiText.Get(day.ToString()[..3]))),
        ReminderRecurrence.Monthly => UiText.Get("RepeatMonthly"),
        _ => UiText.Get("RepeatOnce")
    };
}
