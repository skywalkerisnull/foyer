namespace Tablinum.Bins;

/// <summary>What a home chooses about its bins (ADR-0019), apart from the bins themselves.</summary>
public static class BinSettings
{
    private const string Bins = "Bins";

    public static readonly Setting<DayOfWeek> Day = TablinumSettings.Homes(Setting.Weekday("tablinum.bins_day", "Tablinum:BinsDay", "Bins are collected on", "A bin that says a day of its own keeps it.", DayOfWeek.Monday)) with { Group = Bins, Everyday = true };

    public static readonly Setting<string> Holidays = TablinumSettings.Homes(Setting.Choice("tablinum.bins_holidays", "Tablinum:BinsHolidays", "On a public holiday, bins are", "Your council says. Foyer isn't told of holidays: say which days are, under Bins.", "usual",
        [("usual", "Collected as usual"), ("later", "A day later"), ("week", "A day later, and so is the rest of that week"), ("ask", "On a day I'll say")])) with { Group = Bins, Everyday = true };

    public static readonly Setting<string> Never = TablinumSettings.Homes(Setting.Words("tablinum.bins_never", "Tablinum:BinsNever", "Days bins are never collected", "Each year, such as: 25 December, 1 January. They're treated as a public holiday, and left out when holidays change nothing.", "")) with { Group = Bins };

    public static readonly Setting<bool> Remind = TablinumSettings.Homes(Setting.Flag("tablinum.bins_remind", "Tablinum:BinsRemind", "Say when to put the bins out", "The evening before, until somebody says they're out. Each person chooses about their own phone under Notifications.", true)) with { Group = Bins, Everyday = true };

    public static readonly Setting<TimeOnly> RemindAt = TablinumSettings.Homes(Setting.TimeOfDay("tablinum.bins_remind_at", "Tablinum:BinsRemindAt", "Say it the day before, at", "By the home's clock. A phone that's off then hears that morning.", new TimeOnly(18, 0))) with { Group = Bins, Takes = Takes.NextRound };

    public static readonly Setting<bool> BringIn = TablinumSettings.Homes(Setting.Flag("tablinum.bins_bring_in", "Tablinum:BinsBringIn", "Say when to bring them in", "Once, on the day they're collected, if somebody said they were put out.", false)) with { Group = Bins };

    public static readonly Setting<TimeOnly> BringInAt = TablinumSettings.Homes(Setting.TimeOfDay("tablinum.bins_bring_in_at", "Tablinum:BinsBringInAt", "Say to bring them in at", "By the home's clock, on the day they're collected.", new TimeOnly(17, 0))) with { Group = Bins, Takes = Takes.NextRound };

    public static readonly Setting<string> Calendar = TablinumSettings.Homes(Setting.Choice("tablinum.bins_calendar", "Tablinum:BinsCalendar", "Show bins in the calendar on", "As small bins beside the date, here and in the whole home's calendar.", "day", [("day", "The day they're collected"), ("night", "The night they go out")])) with { Group = Bins };

    /// <summary>Each person's own. "Around the house" has the bins either way.</summary>
    public static readonly Setting<bool> OnCalendar = Setting.Flag("tablinum.calendar_bins", null, "Calendar: bins", "As small bins beside the date, on your calendar.", on: true)
        with { Highest = SettingLevel.Person, Lowest = SettingLevel.Person, Children = true, Guests = true, Group = "Calendar" };

    public static HolidayRule RuleOf(string said) => said switch { "later" => HolidayRule.Later, "week" => HolidayRule.Week, "ask" => HolidayRule.Ask, _ => HolidayRule.Usual };
}
