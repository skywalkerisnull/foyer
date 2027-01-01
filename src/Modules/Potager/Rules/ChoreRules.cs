using System.Globalization;
using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <summary>"Every 2 weeks".</summary>
public readonly record struct Often(int Count, EveryUnit Unit)
{
    /// <summary>A month without that day ends sooner.</summary>
    public DateOnly After(DateOnly day) => Unit switch { EveryUnit.Days => day.AddDays(Count), EveryUnit.Weeks => day.AddDays(7 * Count), _ => day.AddMonths(Count) };

    public int Most => MostOf(Unit);
    public static int MostOf(EveryUnit unit) => unit switch { EveryUnit.Days => 365, EveryUnit.Weeks => 104, _ => 60 };
}

/// <summary>When a chore comes round. Without <paramref name="Every"/> or <paramref name="Once"/>, only when somebody wants it.</summary>
/// <param name="Months">A bit for each month it's for, January first. None is all year.</param>
/// <param name="Otherwise">How often in the other months.</param>
public sealed record Turns(Often? Every, int Months = 0, Often? Otherwise = null, DateOnly? Once = null)
{
    private bool Chosen(int month) => Months == 0 || (Months >> (month - 1) & 1) == 1;

    /// <summary>The day it's for again, counted from one it was done. Null without how often.</summary>
    public DateOnly? Next(DateOnly from)
    {
        if (Every is not { } every) return null;
        if (Otherwise is { } otherwise)
        {
            // Each day goes by how often its own month has it, so in spring the lawn isn't left till winter's month is up.
            for (var month = new DateOnly(from.Year, from.Month, 1); ; month = month.AddMonths(1))
                if ((Chosen(month.Month) ? every : otherwise).After(from) is var day && (day > month ? day : month) is var found && found < month.AddMonths(1)) return found;
        }

        var after = every.After(from);
        if (Chosen(after.Month)) return after;
        // Just past its months: done a little late this year, next year's isn't passed over.
        var end = new DateOnly(after.Year, after.Month, 1);
        while (!Chosen(end.AddDays(-1).Month)) end = end.AddMonths(-1);
        end = end.AddDays(-1);
        return 2 * (end.DayNumber - from.DayNumber) >= after.DayNumber - from.DayNumber ? end : Within(after);
    }

    /// <summary>The first time, for one that's never been done. In months of its own, it's the first day in them: what's for March isn't left till the next one.</summary>
    public DateOnly? First(DateOnly start) => Every is null || Months == 0 || Otherwise is not null ? Next(start) : Within(start);

    private DateOnly Within(DateOnly day)
    {
        while (!Chosen(day.Month)) day = new DateOnly(day.Year, day.Month, 1).AddMonths(1);
        return day;
    }
}

/// <summary>One time a chore was done or skipped.</summary>
/// <param name="From">What the next is counted from: the day it was done, or for one that's for once, or skipped, the day it was for when that's later.</param>
public sealed record ChoreTurn(DateOnly On, DateOnly From, bool Skipped, DateTimeOffset RecordedAt);

/// <summary>A day somebody chose, and when they did: another time it's done uses it up.</summary>
public sealed record ChosenDay(DateOnly On, DateTimeOffset At);

/// <param name="StartedOn">What a new one is counted from.</param>
public sealed record ChoreDates(Turns Turns, DateOnly StartedOn, ChoreTurn? Last, ChosenDay? PutOff = null, ChosenDay? Booked = null);

/// <param name="Due">Null when it isn't due by itself, or it's over.</param>
/// <param name="Fixed">Somebody chose the day, so the weather never moves it.</param>
/// <param name="Booked">The booking still stands.</param>
public sealed record ChoreDue(DateOnly? Due, bool Fixed, bool Booked, bool Over);

[Flags]
public enum DayWants { None = 0, Dry = 1, NotWindy = 2, BeforeRain = 4, AfterRain = 8 }

/// <summary>What the home calls a dry day, rain, and a windy day (<see cref="GardenSettings"/>).</summary>
public sealed record ChoreWeather(double DryMm, double RainMm, double GustKmh);

public sealed record DayForecast(DateOnly Day, double? RainMm, double? GustKmh);

/// <param name="On">The day it's offered. Null when it isn't due.</param>
/// <param name="Says">Why that's another day than it was due, or what the forecast has against it.</param>
/// <param name="ByWeather">The forecast had a part in it, so whom it's from is shown too.</param>
public sealed record Offer(DateOnly? On, string Says, bool ByWeather);

/// <summary>When a chore somebody set up is to be done. Worked out each time it's read, from how often it's for and when it was last done, so taking back a record puts everything as it was.</summary>
public static class ChoreRules
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    public static ChoreDue Due(ChoreDates chore)
    {
        var last = chore.Last;
        // Done since they said so, the day they chose is behind it.
        bool Stands(ChosenDay? said) => said is not null && !(last?.RecordedAt >= said.At);
        var over = chore.Turns.Once is { } once && last?.From >= once && !Stands(chore.PutOff);
        if (!over && Stands(chore.Booked)) return new(chore.Booked!.On, true, true, false);
        if (over) return new(null, false, false, true);
        if (Stands(chore.PutOff)) return new(chore.PutOff!.On, true, false, false);
        if (chore.Turns.Once is { } day) return new(day, true, false, false);
        return new(last is null ? chore.Turns.First(chore.StartedOn) : chore.Turns.Next(last.From), false, false, false);
    }

    /// <summary>What the next is counted from once it's done on a day, or skipped.</summary>
    /// <param name="due">When it was for.</param>
    public static DateOnly CountsFrom(Turns turns, DateOnly on, DateOnly? due, bool skipped) => (skipped || turns.Once is not null) && due > on ? due.Value : on;

    /// <summary>
    /// The day it's offered. One worked out from how often goes to the next day that suits by the forecast, and says so. One somebody chose stays, and only says what's against it. When no day in the forecast suits, or there's
    /// none to go by, it stays too. What a label allows comes before all of them.
    /// </summary>
    /// <param name="labelFrom">The first day a label allows its product there again.</param>
    /// <param name="keptFrom">The first whole day what was sprayed there may be walked on. Why is said beside the chore: <see cref="KeptOffNow.ForWork"/>.</param>
    public static Offer Offer(ChoreDue due, DayWants wants, IReadOnlyList<DayForecast> forecast, ChoreWeather home, DateOnly today, DateOnly? labelFrom = null, DateOnly? keptFrom = null)
    {
        if (due.Due is not { } day) return new(null, "", false);
        if (due.Booked) return new(day, "", false);
        var label = labelFrom > day && labelFrom > today ? $"Its label allows it again from {JobRules.Day(labelFrom.Value, today)}." : "";
        var from = label.Length > 0 ? labelFrom!.Value : day;
        if (!due.Fixed && keptFrom > from) (from, label) = (keptFrom.Value, label.Length > 0 ? label : $"Due {JobRules.Day(day, today)}.");
        if (wants == DayWants.None) return new(from, label, false);
        var start = from > today ? from : today;
        // Further off than anybody can say.
        if (forecast.Count == 0) return new(from, $"{label} {(start <= today.AddDays(1) ? "There's no forecast to go by." : "")}".Trim(), false);
        if (start > forecast[^1].Day) return new(from, label, false);
        var against = Against(wants, start, forecast, home);
        // Passed over till now for the weather, it's for today.
        if (against is null) return new(due.Fixed ? from : start, label, true);
        var suits = Enumerable.Range(1, Math.Max(0, forecast[^1].Day.DayNumber - start.DayNumber)).Select(start.AddDays).FirstOrDefault(d => Against(wants, d, forecast, home) is null);
        if (suits == default) return new(from, $"{label} {against}{(against == Unknown ? "" : " No day in the forecast suits yet.")}".Trim(), true);
        if (due.Fixed) return new(from, $"{label} {against} {Capital(JobRules.Day(suits, today))} suits better.".Trim(), true);
        return new(suits, $"{(label.Length > 0 ? label : $"Due {JobRules.Day(day, today)}.")} {against} {Capital(JobRules.Day(suits, today))} is the next day that suits.", true);
    }

    private const string Unknown = "The forecast doesn't say enough.";

    /// <summary>What's against a day, in words. Null when nothing is.</summary>
    private static string? Against(DayWants wants, DateOnly day, IReadOnlyList<DayForecast> forecast, ChoreWeather home)
    {
        DayForecast? Of(DateOnly d) => forecast.FirstOrDefault(f => f.Day == d);
        List<string> against = [];
        var unknown = false;
        void Look(DayWants one, double? figure, Func<double, bool> good, string says)
        {
            if (!wants.HasFlag(one)) return;
            if (figure is not { } it) unknown = true;
            else if (!good(it)) against.Add(says);
        }

        Look(DayWants.Dry, Of(day)?.RainMm, mm => mm < home.DryMm, "rain is likely");
        Look(DayWants.NotWindy, Of(day)?.GustKmh, kmh => kmh < home.GustKmh, "it's windy");
        Look(DayWants.BeforeRain, Of(day.AddDays(1))?.RainMm, mm => mm >= home.RainMm, "there's no rain the day after");
        Look(DayWants.AfterRain, Of(day.AddDays(-1))?.RainMm, mm => mm >= home.RainMm, "it hasn't rained the day before");
        return against.Count > 0 ? Capital(JobRules.List(against)) + "." : unknown ? Unknown : null;
    }

    private static readonly (ChoreKind Kind, string Verb, string Done)[] Words =
    [
        (ChoreKind.Mow, "Mow", "mowed"), (ChoreKind.Fertilise, "Fertilise", "fertilised"), (ChoreKind.Spray, "Spray", "sprayed"), (ChoreKind.Trim, "Trim", "trimmed"), (ChoreKind.Mulch, "Mulch", "mulched"),
        (ChoreKind.Weed, "Weed", "weeded"), (ChoreKind.Edge, "Edge", "edged"), (ChoreKind.Own, "", "done"),
    ];

    public static string Verb(ChoreKind kind) => Words.FirstOrDefault(w => w.Kind == kind).Verb ?? "";
    public static string Done(ChoreKind kind) => Words.FirstOrDefault(w => w.Kind == kind).Done ?? "done";

    /// <summary>"Mow Back lawn", "Weed the garden", "Check the netting: Back bed".</summary>
    /// <param name="about">Empty for the whole garden.</param>
    public static string Title(ChoreKind kind, string name, string about) =>
        kind != ChoreKind.Own && name == Verb(kind) ? $"{name} {(about.Length == 0 ? "the garden" : about)}" : about.Length == 0 ? name : $"{name}: {about}";

    /// <summary>"Every 2 weeks from September to April, every month otherwise".</summary>
    public static string Says(Turns turns, DateOnly today)
    {
        if (turns.Once is { } once) return "Once, " + JobRules.Day(once, today);
        if (turns.Every is not { } every) return "Only when it's needed";
        return Says(every) + (turns.Months == 0 ? "" : $" {Months(turns.Months)}{(turns.Otherwise is { } other ? $", {Says(other).ToLowerInvariant()} otherwise" : "")}");
    }

    private static string Says(Often every)
    {
        var unit = every.Unit switch { EveryUnit.Days => "day", EveryUnit.Weeks => "week", _ => "month" };
        return every.Count == 1 ? $"Every {unit}" : $"Every {every.Count} {unit}s";
    }

    /// <summary>"from September to April", or "in March and October".</summary>
    private static string Months(int months)
    {
        bool In(int m) => (months >> ((m + 11) % 12) & 1) == 1;
        string Name(int m) => Here.DateTimeFormat.GetMonthName((m + 11) % 12 + 1);
        List<int> starts = [.. Enumerable.Range(1, 12).Where(m => In(m) && !In(m + 11))];
        if (starts.Count != 1) return starts.Count == 0 ? "all year" : "in " + JobRules.List([.. Enumerable.Range(1, 12).Where(In).Select(Name)]);
        var to = starts[0];
        while (In(to + 1)) to++;
        return to == starts[0] ? "in " + Name(to) : to == starts[0] + 1 ? $"in {Name(starts[0])} and {Name(to)}" : $"from {Name(starts[0])} to {Name(to)}";
    }

    private static string Capital(string words) => char.ToUpper(words[0], Here) + words[1..];
}
