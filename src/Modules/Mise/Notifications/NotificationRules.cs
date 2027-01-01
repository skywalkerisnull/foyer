using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Notifications;

/// <summary>Something a cook session has to say at a moment: a heat change, a roast going in or coming out.</summary>
/// <param name="Key">Names it within the session, so the same moment is sent once.</param>
public sealed record CookAlert(string Key, DateTimeOffset At, string Title, string Body)
{
    /// <summary>What replaces what: the oven's next heat replaces its last, and two said at once about the oven and the air fryer are both there.</summary>
    public string Tag(Guid session) => $"heat-{session}-{(Key.StartsWith("heat:", StringComparison.Ordinal) ? Key[..Key.LastIndexOf(':')] : Key).Replace(':', '-')}";
}

/// <summary>The pure rules of notifications: when each is due, who gets it, and what a person has turned on.</summary>
public static class NotificationRules
{
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>
    /// How late a notification is still worth sending (after a restart, or with the server busy): a timer or the oven
    /// minutes, a start-by a little longer, a thaw reminder hours.
    /// </summary>
    public static TimeSpan Grace(NotificationKind kind) => kind.GoodFor ?? TimeSpan.FromHours(1);

    /// <summary>
    /// Whether to say it now. Late, "nearly time to start" is worth as long as anything, but never once it's time: that says so itself.
    /// </summary>
    public static bool IsStartByDue(DateTimeOffset due, bool headsUp, DateTimeOffset start, DateTimeOffset now, TimeSpan grace) => IsDue(due, now, grace) && (!headsUp || now < start);

    /// <summary>Due at or before <paramref name="now"/>, and not so long ago it's no use.</summary>
    public static bool IsDue(DateTimeOffset due, DateTimeOffset now, TimeSpan grace) => due <= now && now - due <= grace;

    /// <summary>The start-by notifications for a meal that should start at <paramref name="start"/>: the heads-up, then the start.</summary>
    public static IReadOnlyList<(DateTimeOffset Due, bool HeadsUp)> StartByTimes(DateTimeOffset start, int minutesAhead) => [(start.AddMinutes(-minutesAhead), true), (start, false)];

    /// <summary>
    /// What "nearly time" is remembered by: the start it's about, however far ahead of it somebody is told, so changing that doesn't say it again.
    /// As far ahead as is usual, which is how those sent already were remembered.
    /// </summary>
    public static DateTimeOffset NearlyKnownBy(DateTimeOffset start) => start.AddMinutes(-MiseSettings.StartByAhead.Usually());

    /// <summary>"15 minutes": what's really left, however late it's said.</summary>
    public static string MinutesTo(DateTimeOffset start, DateTimeOffset now) => Math.Max(1, (int)Math.Ceiling((start - now).TotalMinutes)) is var left && left == 1 ? "1 minute" : $"{left} minutes";

    /// <summary>
    /// What a reminder set by the clock on the wall is remembered by: "5 pm on the 30th", whichever zone that's in. By the moment, changing the household's
    /// time zone would make it another reminder and send it twice.
    /// </summary>
    public static DateTimeOffset ByTheClock(DateTimeOffset due, TimeZoneInfo zone) => new(TimeZoneInfo.ConvertTime(due, zone).DateTime, TimeSpan.Zero);

    /// <summary>When to say to thaw a freezer meal on <paramref name="mealDate"/>, by a person's lead: days before, at a time of day.</summary>
    public static DateTimeOffset ThawAt(DateOnly mealDate, NotificationLead lead, TimeZoneInfo zone) =>
        ServeTimes.At(mealDate.AddDays(-lead.DaysBefore), lead.Time, zone);

    /// <summary>
    /// Who's told: the people named for it (a meal's cooks) who listen, or, when nobody's named, everyone who does. Never the
    /// person who caused it. Whether it's sent to someone's phone too is for Foyer, by what they have on.
    /// </summary>
    public static IReadOnlyList<Guid> Recipients(IReadOnlyCollection<Guid> named, IEnumerable<Guid> listening, Guid? actor = null)
    {
        var on = listening.ToHashSet();
        var to = named.Count > 0 ? named.Where(on.Contains) : on;
        return [.. to.Where(p => p != actor).Distinct()];
    }

    /// <summary>
    /// The moments a cook session's plan calls for: each heat change (oven on, up, down, off), and a roast's own stages
    /// (oven on, into the oven, turned down, out to rest), which the heat changes leave to it.
    /// </summary>
    public static IReadOnlyList<CookAlert> CookAlerts(CookPlan plan, RoastProfile? profile)
    {
        var alerts = new List<CookAlert>();
        foreach (var heat in plan.Heat)
        {
            if (heat.Time is null) continue;
            alerts.Add(new CookAlert($"heat:{(int)heat.Appliance}:{heat.Celsius}", heat.Time.ToDateTimeOffset(), Web.CookPlanText.HeatTitle(heat), heat.Dish));
        }

        if (plan.Roast is { } roast && profile is not null)
        {
            var dish = plan.Steps.FirstOrDefault()?.Dish is { Length: > 0 } d ? d : "The roast";
            foreach (var step in roast.Steps)
            {
                if (step.StartTime is null) continue;
                var at = step.StartTime.ToDateTimeOffset();
                var title = step.Kind switch
                {
                    // The timeline's own words (CookPlanText.Rows).
                    RoastStepKind.Preheat => $"Turn the oven on to {(profile.InitialMinutes > 0 ? Web.CookPlanText.InitialHeat(profile) : $"{profile.OvenC} °C")}",
                    RoastStepKind.Initial => $"Into the oven at {Web.CookPlanText.InitialHeat(profile)}",
                    RoastStepKind.Roast => profile.InitialMinutes > 0 ? $"Turn the oven down to {profile.OvenC} °C" : $"Into the oven at {profile.OvenC} °C",
                    RoastStepKind.Rest => "Out to rest",
                    _ => null,
                };
                if (title is not null) alerts.Add(new CookAlert($"roast:{(int)step.Kind}", at, title, dish));
            }
        }

        return [.. alerts.OrderBy(a => a.At)];
    }

    /// <summary>"tonight", "tomorrow", "on Tuesday" or "on Tue 5 Jan": how far off a meal's day is, said plainly.</summary>
    public static string When(DateOnly date, MealSlot slot, DateOnly today)
    {
        var meal = SlotWord(slot);
        if (date == today) return slot == MealSlot.Dinner ? "tonight" : $"today's {meal}";
        if (date == today.AddDays(1)) return $"tomorrow's {meal}";
        if (date > today && date <= today.AddDays(6)) return $"{date.ToString("dddd", Au)}'s {meal}";
        return $"{meal} on {date.ToString("ddd d MMM", Au)}";
    }

    /// <summary>"today", "tomorrow", "on Sunday" or "on Tue 5 Jan".</summary>
    public static string DayWord(DateOnly date, DateOnly today) => date == today ? "today" : date == today.AddDays(1) ? "tomorrow"
        : date > today && date <= today.AddDays(6) ? $"on {date.ToString("dddd", Au)}" : $"on {date.ToString("ddd d MMM", Au)}";

    public static string SlotWord(MealSlot slot) => slot switch
    {
        MealSlot.Breakfast => "breakfast",
        MealSlot.Lunch => "lunch",
        MealSlot.Snacks => "snacks",
        MealSlot.Supper => "supper",
        _ => "dinner",
    };

    /// <summary>"lasagne" from "Lasagne", for the middle of a sentence; an acronym ("BBQ ribs") and somebody's ("Sam's lasagne") are left alone.</summary>
    public static string InSentence(string name) =>
        name.Length >= 2 && char.IsUpper(name[0]) && !char.IsUpper(name[1]) && !Somebodys(name) ? char.ToLower(name[0], Au) + name[1..] : name;

    private static bool Somebodys(string name) => name.Split(' ', 2)[0] is var first && (first.EndsWith("'s", StringComparison.Ordinal) || first.EndsWith("\u2019s", StringComparison.Ordinal) || first.EndsWith("s'", StringComparison.Ordinal));

    /// <summary>A step's words with a full stop, so more can follow: most recipes leave it off.</summary>
    public static string Sentence(string text) => text.TrimEnd() is { Length: > 0 } said && !".!?".Contains(said[^1], StringComparison.Ordinal) ? said + "." : text.TrimEnd();

    /// <summary>"5:10 pm", in the household's zone.</summary>
    public static string Clock(DateTimeOffset at, TimeZoneInfo zone) => Web.CookPlanText.Clock(at, zone);
}
