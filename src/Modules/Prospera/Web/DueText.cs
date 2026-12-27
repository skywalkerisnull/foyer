using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>
/// How a due date reads for whoever is looking: by their own date, or by the bill's when it has a zone. The API says what is late by the household's date,
/// which every figure goes by, and that stays so. What it no longer counts, or counts as paid, reads the same for everyone.
/// </summary>
internal static class DueText
{
    /// <summary>It with its state as it reads for them. A copy: the original may be shared.</summary>
    public static Occurrence For(this Occurrence due, PersonClock clock)
    {
        if (due.State is not (OccurrenceState.Due or OccurrenceState.Late) && !(due.State == OccurrenceState.Missed && due.EnteredOn is not null)) return due;
        var read = due.Clone();
        read.State = due.EnteredOn is null && due.Due.ToDay() < clock.TodayFor(due.TimeZone) ? OccurrenceState.Late : OccurrenceState.Due;
        return read;
    }

    /// <summary>The same for what is due in a budget.</summary>
    public static BudgetDue For(this BudgetDue due, PersonClock clock)
    {
        var read = due.Clone();
        read.Late = !due.OtherAccountHasIt && due.EnteredOn is null && due.Due.ToDay() < clock.TodayFor(due.TimeZone);
        return read;
    }

    /// <summary>"1 day", for something late.</summary>
    public static string DaysLate(Google.Type.Date due, string zone, PersonClock clock)
    {
        var days = clock.TodayFor(zone).DayNumber - due.ToDay().DayNumber;
        return days == 1 ? "1 day" : string.Create(CultureInfo.InvariantCulture, $"{days} days");
    }

    public static bool IsToday(Google.Type.Date due, string zone, PersonClock clock) => due.ToDay() == clock.TodayFor(zone);

    /// <summary>"Entered, counts from tomorrow": what will pay it is here, but dated after the household's today. Null when there is no such thing.</summary>
    public static string? Entered(Google.Type.Date? enteredOn, PersonClock clock) => enteredOn is null ? null : $"Entered, counts from {CountsFrom(enteredOn, clock)}";

    /// <summary>"tomorrow"; for someone whose own tomorrow is another day, the date and whose it is.</summary>
    public static string CountsFrom(Google.Type.Date enteredOn, PersonClock clock) =>
        enteredOn.ToDay() == clock.Today.AddDays(1) ? "tomorrow" : $"{enteredOn.ToDay().ToString("d MMM", CultureInfo.InvariantCulture)} at home";
}
