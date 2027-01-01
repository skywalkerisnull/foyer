using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>When the home's own chores come round, and what the weather and a label have to say of it.</summary>
public class ChoreRulesTests
{
    private static readonly Often Fortnight = new(2, EveryUnit.Weeks), Monthly = new(1, EveryUnit.Months), Yearly = new(12, EveryUnit.Months);
    private static readonly ChoreWeather Home = new(1, 5, 35);
    private static DateOnly D(int month, int day, int year = 2027) => new(year, month, day);
    private static int Months(params int[] months) => months.Sum(m => 1 << (m - 1));
    private static readonly int Growing = Months(9, 10, 11, 12, 1, 2, 3, 4);
    private static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(new(9, 0)), TimeSpan.Zero);

    [Fact]
    public void All_year_its_counted_from_when_it_was_done()
    {
        Assert.Equal(D(3, 15), new Turns(Fortnight).Next(D(3, 1)));
        // A month without that day ends sooner.
        Assert.Equal(D(2, 28), new Turns(Monthly).Next(D(1, 31)));
        Assert.Null(new Turns(null).Next(D(1, 1)));
    }

    [Fact]
    public void Mown_each_fortnight_from_september_to_april_and_monthly_otherwise()
    {
        var mow = new Turns(Fortnight, Growing, Monthly);
        Assert.Equal(D(3, 15), mow.Next(D(3, 1)));
        Assert.Equal(D(7, 10), mow.Next(D(6, 10)));
        // Into winter it waits the month, and into spring no longer than spring has it.
        Assert.Equal(D(5, 25), mow.Next(D(4, 25)));
        Assert.Equal(D(9, 3), mow.Next(D(8, 20)));
        // Long enough ago for September's fortnight, on the first day of it.
        Assert.Equal(D(9, 1), mow.Next(D(8, 5)));
        Assert.Equal("Every 2 weeks from September to April, every month otherwise", ChoreRules.Says(mow, D(1, 1)));
    }

    [Fact]
    public void Out_of_its_months_it_waits_for_them()
    {
        var mow = new Turns(Fortnight, Growing);
        Assert.Equal(D(4, 20), mow.Next(D(4, 6)));
        Assert.Equal(D(9, 1), mow.Next(D(4, 28)));
        Assert.Equal(D(1, 8, 2028), mow.Next(D(12, 25)));
    }

    [Fact]
    public void Done_a_little_late_next_years_isnt_passed_over()
    {
        var hedge = new Turns(Yearly, Months(3));
        Assert.Equal(D(3, 20, 2028), hedge.Next(D(3, 20)));
        Assert.Equal(D(3, 31, 2028), hedge.Next(D(4, 2)));
        // Twice a year, in March and October.
        Assert.Equal(D(3, 31, 2028), new Turns(new(6, EveryUnit.Months), Months(3, 10)).Next(D(10, 5)));
        Assert.Equal("Every 12 months in March", ChoreRules.Says(hedge, D(1, 1)));
        Assert.Equal("Every 6 months in March and October", ChoreRules.Says(new(new(6, EveryUnit.Months), Months(3, 10)), D(1, 1)));
    }

    [Fact]
    public void A_new_one_starts_in_its_own_months_or_is_counted_from_today()
    {
        Assert.Equal(D(3, 1), new Turns(Yearly, Months(3)).First(D(1, 15)));
        Assert.Equal(D(3, 10), new Turns(Yearly, Months(3)).First(D(3, 10)));
        Assert.Equal(D(1, 29), new Turns(Fortnight).First(D(1, 15)));
    }

    [Fact]
    public void A_day_somebody_chose_stands_until_its_done()
    {
        ChoreDates mow = new(new(Fortnight), D(1, 1), new(D(3, 1), D(3, 1), false, At(D(3, 1))));
        Assert.Equal(new ChoreDue(D(3, 15), false, false, false), ChoreRules.Due(mow));
        Assert.Equal(new ChoreDue(D(3, 20), true, false, false), ChoreRules.Due(mow with { PutOff = new(D(3, 20), At(D(3, 15))) }));
        Assert.Equal(new ChoreDue(D(3, 22), true, true, false), ChoreRules.Due(mow with { PutOff = new(D(3, 20), At(D(3, 15))), Booked = new(D(3, 22), At(D(3, 16))) }));
        // Done since, both are behind it.
        Assert.Equal(D(4, 3), ChoreRules.Due(mow with { PutOff = new(D(3, 20), At(D(3, 15))), Booked = new(D(3, 22), At(D(3, 16))), Last = new(D(3, 20), D(3, 20), false, At(D(3, 20))) }).Due);
    }

    [Fact]
    public void Just_once_is_over_when_its_done_even_early()
    {
        var turns = new Turns(null, Once: D(5, 10));
        ChoreDates once = new(turns, D(1, 1), null);
        Assert.Equal(new ChoreDue(D(5, 10), true, false, false), ChoreRules.Due(once));
        var early = ChoreRules.CountsFrom(turns, D(5, 8), D(5, 10), skipped: false);
        Assert.Equal(new ChoreDue(null, false, false, true), ChoreRules.Due(once with { Last = new(D(5, 8), early, false, At(D(5, 8))) }));
        Assert.Equal(new ChoreDue(null, false, false, false), ChoreRules.Due(new(new(null), D(1, 1), null)));
    }

    [Fact]
    public void Skipped_ahead_of_its_day_the_next_is_counted_from_that_day()
    {
        Assert.Equal(D(3, 15), ChoreRules.CountsFrom(new(Fortnight), D(3, 13), D(3, 15), skipped: true));
        Assert.Equal(D(3, 20), ChoreRules.CountsFrom(new(Fortnight), D(3, 20), D(3, 15), skipped: true));
        // Done early it's counted from when it was done.
        Assert.Equal(D(3, 13), ChoreRules.CountsFrom(new(Fortnight), D(3, 13), D(3, 15), skipped: false));
    }

    private static DayForecast[] Forecast(params (double? Mm, double? Kmh)[] days) => [.. days.Select((d, i) => new DayForecast(D(3, 14).AddDays(i), d.Mm, d.Kmh))];

    [Fact]
    public void One_that_wants_a_dry_day_goes_to_the_next_and_says_why()
    {
        // Yesterday was the 14th. Rain today and tomorrow.
        var forecast = Forecast((0, 10), (6, 10), (3, 10), (0, 10), (0, 50));
        ChoreDue due = new(D(3, 15), false, false, false);
        Assert.Equal(new Offer(D(3, 17), "Due today. Rain is likely. Wednesday 17 March is the next day that suits.", true), ChoreRules.Offer(due, DayWants.Dry, forecast, Home, D(3, 15)));
        Assert.Equal(new Offer(D(3, 15), "", false), ChoreRules.Offer(due, DayWants.None, forecast, Home, D(3, 15)));
        // What they chose themselves stays, and only says.
        Assert.Equal(new Offer(D(3, 15), "Rain is likely. Wednesday 17 March suits better.", true), ChoreRules.Offer(due with { Fixed = true }, DayWants.Dry, forecast, Home, D(3, 15)));
        Assert.Equal(new Offer(D(3, 15), "", false), ChoreRules.Offer(due with { Fixed = true, Booked = true }, DayWants.Dry, forecast, Home, D(3, 15)));
        // Nor does one they chose that's gone by, whatever today's like.
        Assert.Equal(new Offer(D(3, 15), "", true), ChoreRules.Offer(due with { Fixed = true }, DayWants.Dry, forecast, Home, D(3, 17)));
        // Passed over for the weather, it's for the first day that suits, when that comes.
        Assert.Equal(new Offer(D(3, 17), "", true), ChoreRules.Offer(due, DayWants.Dry, forecast, Home, D(3, 17)));
    }

    [Fact]
    public void Before_and_after_rain_go_by_the_days_beside()
    {
        var forecast = Forecast((0, 10), (0, 10), (0, 10), (8, 10), (0, 10));
        ChoreDue due = new(D(3, 15), false, false, false);
        Assert.Equal(D(3, 16), ChoreRules.Offer(due, DayWants.BeforeRain, forecast, Home, D(3, 15)).On);
        Assert.Equal(D(3, 18), ChoreRules.Offer(due, DayWants.AfterRain, forecast, Home, D(3, 15)).On);
        Assert.Equal(D(3, 18), ChoreRules.Offer(due, DayWants.AfterRain | DayWants.Dry | DayWants.NotWindy, forecast, Home, D(3, 15)).On);
    }

    [Fact]
    public void When_nothing_suits_or_nobody_can_say_it_keeps_its_day()
    {
        ChoreDue due = new(D(3, 15), false, false, false);
        Assert.Equal(new Offer(D(3, 15), "There's no forecast to go by.", false), ChoreRules.Offer(due, DayWants.Dry, [], Home, D(3, 15)));
        Assert.Equal(new Offer(D(3, 15), "Rain is likely. No day in the forecast suits yet.", true), ChoreRules.Offer(due, DayWants.Dry, Forecast((9, 9), (9, 9), (9, 9)), Home, D(3, 15)));
        Assert.Equal(new Offer(D(3, 15), "The forecast doesn't say enough.", true), ChoreRules.Offer(due, DayWants.NotWindy, Forecast((0, null), (0, null), (0, null)), Home, D(3, 15)));
        // Further off than any forecast goes.
        Assert.Equal(new Offer(D(6, 15), "", false), ChoreRules.Offer(due with { Due = D(6, 15) }, DayWants.Dry, Forecast((9, 9), (9, 9)), Home, D(3, 15)));
    }

    [Fact]
    public void A_label_comes_before_the_day_and_the_weather()
    {
        ChoreDue due = new(D(3, 15), true, false, false);
        Assert.Equal(new Offer(D(3, 17), "Its label allows it again from Wednesday 17 March.", false), ChoreRules.Offer(due, DayWants.None, [], Home, D(3, 15), D(3, 17)));
        Assert.Equal(new Offer(D(3, 18), "Its label allows it again from Wednesday 17 March. Rain is likely. Thursday 18 March is the next day that suits.", true),
            ChoreRules.Offer(due with { Fixed = false }, DayWants.Dry, Forecast((0, 9), (0, 9), (0, 9), (8, 9), (0, 9)), Home, D(3, 15), D(3, 17)));
    }

    [Fact, Setting("potager.chore_dry"), Setting("potager.chore_rain"), Setting("potager.chore_wind")]
    public void Dry_rain_and_windy_are_the_homes_own()
    {
        ChoreWeather Of(ISettings settings) => new(settings.Get(GardenSettings.ChoreDry), settings.Get(GardenSettings.ChoreRain), settings.Get(GardenSettings.ChoreWind));
        Assert.Equal(Home, Of(new Chosen()));
        var forecast = Forecast((0, 10), (2, 30), (3, 30), (0, 30));
        DateOnly? On(DayWants wants, ISettings settings) => ChoreRules.Offer(new(D(3, 15), false, false, false), wants, forecast, Of(settings), D(3, 15)).On;
        Assert.Equal((D(3, 17), D(3, 15)), (On(DayWants.Dry, new Chosen()), On(DayWants.Dry, new Chosen((GardenSettings.ChoreDry, 3)))));
        string Rain(ISettings settings) => ChoreRules.Offer(new(D(3, 15), false, false, false), DayWants.BeforeRain, forecast, Of(settings), D(3, 15)).Says;
        Assert.Equal(("There's no rain the day after. No day in the forecast suits yet.", ""), (Rain(new Chosen()), Rain(new Chosen((GardenSettings.ChoreRain, 3)))));
        Assert.Equal("", ChoreRules.Offer(new(D(3, 15), false, false, false), DayWants.NotWindy, forecast, Home, D(3, 15)).Says);
        Assert.NotEqual("", ChoreRules.Offer(new(D(3, 15), false, false, false), DayWants.NotWindy, forecast, Of(new Chosen((GardenSettings.ChoreWind, 25))), D(3, 15)).Says);
    }

    /// <summary>One worked out from how often waits until what was sprayed may be walked on. One somebody chose or booked stays, and the warning is beside it.</summary>
    [Fact]
    public void A_sprayed_lawn_is_left_until_its_keep_off_is_over()
    {
        var due = new ChoreDue(D(3, 15), false, false, false);
        Assert.Equal(new Offer(D(3, 17), "Due today.", false), ChoreRules.Offer(due, DayWants.None, [], Home, D(3, 15), keptFrom: D(3, 17)));
        Assert.Equal(new Offer(D(3, 18), "Due today. Rain is likely. Thursday 18 March is the next day that suits.", true),
            ChoreRules.Offer(due, DayWants.Dry, Forecast((0, 9), (0, 9), (0, 9), (8, 9), (0, 9)), Home, D(3, 15), keptFrom: D(3, 17)));
        Assert.Equal(D(3, 15), ChoreRules.Offer(due with { Fixed = true }, DayWants.None, [], Home, D(3, 15), keptFrom: D(3, 17)).On);
        Assert.Equal(D(3, 15), ChoreRules.Offer(due with { Fixed = true, Booked = true }, DayWants.None, [], Home, D(3, 15), keptFrom: D(3, 17)).On);
        // Not for days yet, it has nothing to wait for.
        Assert.Equal(new Offer(D(3, 20), "", false), ChoreRules.Offer(due with { Due = D(3, 20) }, DayWants.None, [], Home, D(3, 15), keptFrom: D(3, 17)));
    }

    [Fact]
    public void Its_called_by_what_it_is_and_where()
    {
        Assert.Equal("Mow Back lawn", ChoreRules.Title(ChoreKind.Mow, "Mow", "Back lawn"));
        Assert.Equal("Weed the garden", ChoreRules.Title(ChoreKind.Weed, "Weed", ""));
        Assert.Equal("Check the netting: Lemon", ChoreRules.Title(ChoreKind.Own, "Check the netting", "Lemon"));
    }

    [Fact]
    public void Children_and_pets_are_kept_off_as_long_as_the_label_says()
    {
        var zone = TimeZoneInfo.Utc;
        var sprayed = new DateTimeOffset(2027, 3, 15, 9, 0, 0, TimeSpan.Zero);
        string? Says(double hoursLater, int? hours, bool dry, bool ask = true) => KeepOff.Says([new(sprayed, hours, dry)], "Back lawn", sprayed.AddHours(hoursLater), zone, ask);
        Assert.Equal("Keep children and pets off Back lawn until 9 am on Tuesday.", Says(1, 24, false));
        Assert.Null(Says(24, 24, false));
        Assert.Equal("Keep children and pets off Back lawn until 11 am on Monday, and until it's dry.", Says(1, 2, true));
        Assert.Equal("Keep children and pets off Back lawn until it's dry.", Says(3, 2, true));
        Assert.Null(Says(16, null, true));
        // Nobody has typed what it says, so it isn't taken to say nothing.
        Assert.Equal("Check the label for how long to keep children and pets off Back lawn.", Says(1, null, false));
        Assert.Null(Says(1, null, false, ask: false));
        // Of two, the longer.
        Assert.Equal("Keep children and pets off until 9 am on Wednesday.", KeepOff.Says([new(sprayed, 48, false), new(sprayed.AddHours(1), 4, false)], "", sprayed.AddHours(2), zone));
        // For whoever goes on it to do a job, and the first whole day after.
        (string, DateOnly?) Work(double hoursLater, int? hours, bool dry) => KeepOff.Of([new(sprayed, hours, dry)], sprayed.AddHours(hoursLater), zone) is { } kept ? (kept.ForWork, kept.Free) : ("", null);
        Assert.Equal(("It was sprayed: keep off until 9 am on Tuesday.", D(3, 17)), Work(1, 24, false));
        // To the stroke of midnight, the day after is whole.
        Assert.Equal(D(3, 16), Work(1, 15, false).Item2);
        Assert.Equal(("It was sprayed: keep off until it's dry.", D(3, 16)), Work(1, null, true));
        Assert.Equal(("It was sprayed: check the label for how long to keep off.", null), Work(1, null, false));
        Assert.Equal(("", null), Work(24, 24, false));
        // Sprayed in the evening, it isn't forgotten at midnight.
        Assert.NotNull(KeepOff.Says([new(new(2027, 3, 15, 22, 0, 0, TimeSpan.Zero), null, true)], "", new(2027, 3, 16, 1, 0, 0, TimeSpan.Zero), zone));
    }
}
