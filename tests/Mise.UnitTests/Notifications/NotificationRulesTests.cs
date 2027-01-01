using Mise.Server.Plans;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server;
using Mise.Server.Notifications;

namespace Mise.UnitTests.Notifications;

public class NotificationRulesTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly TimeSpan Plus10 = TimeSpan.FromHours(10);

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, Plus10);

    [Fact]
    public void Start_by_says_so_as_far_ahead_as_asked_and_again_at_the_time()
    {
        Assert.Equal([(At(22, 16, 10), true), (At(22, 17, 10), false)], NotificationRules.StartByTimes(At(22, 17, 10), 60));
        var times = NotificationRules.StartByTimes(At(22, 17, 10), MiseSettings.StartByAhead.Usually());

        Assert.Equal([(At(22, 16, 55), true), (At(22, 17, 10), false)], times);
    }

    /// <summary>A home that changes its time zone has the same reminders: what's been sent isn't sent again, and what hasn't is due by its new clock.</summary>
    [Theory, InlineData("Australia/Perth"), InlineData("Australia/Sydney"), InlineData("Pacific/Auckland"), InlineData("Europe/London")]
    public void A_reminder_is_the_same_one_in_whichever_zone_the_home_is(string moved)
    {
        var (there, day) = (TimeZoneInfo.FindSystemTimeZoneById(moved), new DateOnly(2026, 12, 22));
        DateTimeOffset Thaw(TimeZoneInfo zone) => NotificationRules.ThawAt(day, NotificationKinds.Thaw.Lead!, zone);
        DateTimeOffset Start(TimeZoneInfo zone) => ServeTimes.At(day, new TimeOnly(18, 0), zone).AddMinutes(-50);
        foreach (var due in new[] { Thaw, Start, z => NotificationRules.NearlyKnownBy(Start(z)) })
        {
            Assert.NotEqual(due(Brisbane), due(there));
            Assert.Equal(NotificationRules.ByTheClock(due(Brisbane), Brisbane), NotificationRules.ByTheClock(due(there), there));
        }
    }

    [Theory]
    [InlineData(0, true)]      // just due
    [InlineData(9, true)]      // a little late (a restart) is still worth it
    [InlineData(11, false)]    // too late to be any use
    [InlineData(-1, false)]    // not yet
    public void A_start_by_is_sent_while_it_is_still_some_use(int minutesLate, bool due)
    {
        var at = At(22, 17, 10);
        Assert.Equal(due, NotificationRules.IsDue(at, at.AddMinutes(minutesLate), NotificationRules.Grace(NotificationKinds.StartBy)));
    }

    [Fact]
    public void Nearly_time_isnt_said_once_it_is_time()
    {
        var (start, grace) = (At(22, 17, 10), TimeSpan.FromMinutes(20));
        bool Due(int ahead, bool headsUp, int minutesAfter) => NotificationRules.IsStartByDue(start.AddMinutes(-ahead), headsUp, start, start.AddMinutes(minutesAfter), grace);

        Assert.True(Due(5, true, -1));
        Assert.False(Due(5, true, 0)); // in time for its grace, but "Time to start" is what's true now
        Assert.True(Due(0, false, 0));
        Assert.True(Due(0, false, 19));
    }

    [Fact]
    public void Nearly_time_says_whats_really_left_and_is_the_same_news_however_far_ahead()
    {
        var start = At(22, 17, 10);
        Assert.Equal(["15 minutes", "8 minutes", "1 minute"], new[] { -15.0, -7.4, -0.2 }.Select(m => NotificationRules.MinutesTo(start, start.AddMinutes(m))));
        // As it was remembered before it could be chosen, and never the start itself.
        Assert.Equal(NotificationRules.StartByTimes(start, 15)[0].Due, NotificationRules.NearlyKnownBy(start));
    }

    [Fact]
    public void Timers_have_minutes_of_grace_and_thawing_hours()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), NotificationRules.Grace(NotificationKinds.CookTimers));
        Assert.Equal(TimeSpan.FromHours(12), NotificationRules.Grace(NotificationKinds.Thaw));
    }

    [Fact]
    public void Thawing_comes_the_day_before_at_five_unless_said_otherwise()
    {
        var due = NotificationRules.ThawAt(new DateOnly(2026, 12, 24), NotificationKinds.Thaw.Lead!, Brisbane);

        Assert.Equal(At(23, 17, 0), due);
    }

    [Fact]
    public void A_lead_can_be_more_than_a_day_and_at_any_time_of_day()
    {
        var lead = new NotificationLead(3, new TimeOnly(7, 30));

        Assert.Equal(At(21, 7, 30), NotificationRules.ThawAt(new DateOnly(2026, 12, 24), lead, Brisbane));
        // On the day itself, in the morning.
        Assert.Equal(At(24, 8, 0), NotificationRules.ThawAt(new DateOnly(2026, 12, 24), new NotificationLead(0, new TimeOnly(8, 0)), Brisbane));
    }

    [Fact]
    public void Every_kind_is_listed_once_and_on_by_default()
    {
        Assert.Equal(NotificationKinds.All.Count, NotificationKinds.All.Select(k => k.Id).Distinct().Count());
        Assert.All(NotificationKinds.All, k => Assert.Matches("^[a-z_]{1,40}$", k.Id));
        Assert.Equal(["start_by", "early_steps", "cook_timers", "plan_activity", "thaw"], NotificationKinds.All.Select(k => k.Id));
        Assert.All(NotificationKinds.All, k => Assert.True(k.DefaultOn));
    }

    [Fact]
    public void A_meals_cooks_get_it_when_named_and_everyone_who_listens_when_not()
    {
        Guid mum = Guid.NewGuid(), dad = Guid.NewGuid(), ella = Guid.NewGuid();
        var listening = new[] { mum, ella };

        // Named: only them, and only those who listen (the part is closed to Dad).
        Assert.Equal([mum], NotificationRules.Recipients([mum, dad], listening));
        // Nobody named: everyone.
        Assert.Equal([mum, ella], NotificationRules.Recipients([], listening));
    }

    [Fact]
    public void Whats_only_news_isnt_listed_and_a_timer_is_for_longer_than_a_phone_wants_it()
    {
        Assert.Equal(TimeSpan.Zero, NotificationKinds.PlanActivity.Listed);
        Assert.Equal(TimeSpan.FromHours(1), NotificationKinds.CookTimers.Listed);
        Assert.Equal(TimeSpan.FromMinutes(15), NotificationKinds.StartBy.Listed);
        Assert.Equal(TimeSpan.FromHours(12), NotificationKinds.Thaw.Listed);
    }

    [Fact]
    public void Whoever_did_it_is_never_told()
    {
        Guid mum = Guid.NewGuid(), ella = Guid.NewGuid();

        Assert.Equal([mum], NotificationRules.Recipients([], [mum, ella], actor: ella));
        Assert.Empty(NotificationRules.Recipients([ella], [mum, ella], actor: ella));
    }

    [Fact]
    public void A_cook_says_when_the_oven_goes_on_and_off()
    {
        var bake = new Recipe { Id = "bake", Title = "Bake", Servings = 4 };
        bake.Method.Add(new RecipeStep { Text = "Bake.", Appliance = Appliance.Oven, Celsius = 180, Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 40 } });
        var plan = CookPlanner.Plan(new CookPlanInput(bake, null, 4, 0, Doneness.Unspecified, At(20, 18, 0), null, At(20, 12, 0)));

        var alerts = NotificationRules.CookAlerts(plan, null);

        Assert.Equal(["17:00 Turn the oven on to 180 °C", "18:00 Turn the oven off"],
            alerts.Select(a => $"{a.At.ToOffset(Plus10):HH:mm} {a.Title}"));
        Assert.Equal(2, alerts.Select(a => a.Key).Distinct().Count());
    }

    /// <summary>One with the tag of another takes its place, on the phone and on the list.</summary>
    [Fact]
    public void Two_heat_changes_at_once_are_both_there_and_an_appliances_next_replaces_its_last()
    {
        var session = Guid.NewGuid();
        string Tag(string key) => new CookAlert(key, default, "", "").Tag(session);
        Assert.NotEqual(Tag("heat:1:180"), Tag("heat:2:180"));
        Assert.Equal(Tag("heat:1:180"), Tag("heat:1:0"));
        Assert.NotEqual(Tag("roast:1"), Tag("roast:3"));
        Assert.NotEqual(Tag("roast:1"), Tag("heat:1:180"));
    }

    [Fact]
    public void A_roast_says_its_own_oven_on_turn_down_and_out_to_rest()
    {
        var profile = new RoastProfile
        {
            Id = "rib-eye", Name = "Beef", OvenC = 180, BenchMinutes = 60, InitialMinutes = 20, InitialNote = "220°C to brown", RestMinutes = 20,
            Timings = { new RoastTiming { Doneness = Doneness.MediumRare, MinutesPerKg = 22, TargetCoreC = 54 } },
        };
        var roast = new Recipe { Id = "roast", Title = "Rib eye", Servings = 6, RoastProfileId = "rib-eye" };
        roast.Method.Add(new RecipeStep { Text = "Into the oven", Timing = new StepTiming { Kind = StepTimingKind.RoastGuide, RoastStage = RoastStage.Oven } });
        var plan = CookPlanner.Plan(new CookPlanInput(roast, profile, 6, 2000, Doneness.MediumRare, At(20, 19, 0), null, At(20, 12, 0)));

        var titles = NotificationRules.CookAlerts(plan, profile).Select(a => a.Title).ToList();

        Assert.Contains("Turn the oven on to 220 °C", titles);
        Assert.Contains("Into the oven at 220 °C", titles);
        Assert.Contains("Turn the oven down to 180 °C", titles);
        Assert.Contains("Out to rest", titles);
    }

    [Theory]
    [InlineData(22, MealSlot.Dinner, "tonight")]
    [InlineData(22, MealSlot.Lunch, "today's lunch")]
    [InlineData(23, MealSlot.Dinner, "tomorrow's dinner")]
    [InlineData(25, MealSlot.Dinner, "Friday's dinner")]
    [InlineData(31, MealSlot.Breakfast, "breakfast on Thu 31 Dec")]
    public void A_meals_day_is_said_plainly(int day, MealSlot slot, string said) =>
        Assert.Equal(said, NotificationRules.When(new DateOnly(2026, 12, day), slot, new DateOnly(2026, 12, 22)));

    [Theory]
    [InlineData("Lasagne", "lasagne")]
    [InlineData("BBQ ribs", "BBQ ribs")]
    [InlineData("beef stew", "beef stew")]
    [InlineData("Sam's Zucchini Slice", "Sam's Zucchini Slice")]
    [InlineData("Sam’s Zucchini Slice", "Sam’s Zucchini Slice")]
    [InlineData("Grandparents' Stew", "Grandparents' Stew")]
    public void A_name_reads_in_the_middle_of_a_sentence(string name, string said) => Assert.Equal(said, NotificationRules.InSentence(name));
}
