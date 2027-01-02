using System.Reflection;
using Foyer.Host.Calendar;
using Foyer.Host.Home;
using Foyer.Host.Lumen;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

/// <summary>What the home's own settings do, and that until somebody sets one Foyer does what it always has (ADR-0019). What needs a database is in the integration tests' HomeSettingsTests.</summary>
public sealed class HomeSettingsTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"), Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");

    /// <summary>These are what Foyer had fixed before any of them could be set: one that changes here changes it for a home that never chose.</summary>
    [Theory]
    [InlineData("home.clock", "12")]
    [InlineData("home.theme", "auto")]
    [InlineData("home.currency_sign", "$")]
    [InlineData("home.emergency_number", "000")]
    [InlineData("home.calendar_days", "7")]
    [InlineData("home.weather_hours_shown", "48")]
    [InlineData("home.weather_days_shown", "7")]
    [InlineData("home.cleared_for", "60")]
    [InlineData("home.assistant_grant", "720")]
    [InlineData("home.lumen_draft_life", "86400")]
    [InlineData("home.lumen_talks_kept", "forever")]
    [InlineData("home.quiet", "false")]
    [InlineData("home.quiet_from", "21:00")]
    [InlineData("home.quiet_until", "07:00")]
    public void Until_its_set_Foyer_does_as_it_always_has(string id, string usual) => Assert.Equal(usual, HomeSettings.All.Single(s => s.Id == id).Usual);

    /// <summary>One from the list, whatever is said: never empty, and never a number nobody answers.</summary>
    [Theory]
    [Setting("home.emergency_number")]
    [InlineData("")]
    [InlineData("0000")]
    [InlineData("13 11 26")]
    public void The_emergency_number_is_always_one(string said)
    {
        Assert.Null(HouseSettings.Emergency.Read(said));
        var words = "Phone " + HouseSettings.EmergencyHere + " first.";
        Assert.Equal("Phone 000 first.", HouseSettings.WithEmergency(words, new Chosen()));
        Assert.Equal("Phone 111 first.", HouseSettings.WithEmergency(words, new Chosen().With(HouseSettings.Emergency, "111")));
    }

    [Theory]
    [Setting("home.clock")]
    [InlineData("12", "6 pm", "5:30 pm")]
    [InlineData("24", "18:00", "17:30")]
    public void Times_are_said_by_the_clock_chosen(string clock, string onTheHour, string other)
    {
        var day = new DateTime(2026, 12, 23);
        using (Wording.For(new Chosen().With(HouseSettings.Clock, clock), Whom.Home))
        {
            Assert.Equal(onTheHour, CalendarLook.Short(day.AddHours(18)));
            Assert.Equal(other, CalendarLook.Short(day.AddHours(17.5)));
            Assert.Equal(other, SettingWords.Of(SettingKind.TimeOfDay, "17:30", null));
        }

        Assert.Equal("5:30 pm", CalendarLook.Short(day.AddHours(17.5)));
    }

    /// <summary>Each is written for as they have it, though both are written for at once.</summary>
    [Fact]
    public async Task Nobody_is_given_anothers_clock()
    {
        async Task<string> WriteAsync(string clock)
        {
            using var words = Wording.For(new Chosen().With(HouseSettings.Clock, clock), Whom.Home);
            await Task.Delay(20, TestContext.Current.CancellationToken);
            return CalendarLook.Short(new(2026, 12, 23, 18, 0, 0));
        }

        Assert.Equal(["18:00", "6 pm", "18:00"], await Task.WhenAll(WriteAsync("24"), WriteAsync("12"), WriteAsync("24")));
    }

    [Theory]
    [Setting("home.calendar_days")]
    [InlineData(1, "2026-12-30", "2026-12-29", "2026-12-31", "30 December 2026")]
    [InlineData(7, "2027-01-05", "2026-12-23", "2027-01-06", "30 December 2026 to 5 January 2027")]
    [InlineData(14, "2027-01-12", "2026-12-16", "2027-01-13", "30 December 2026 to 12 January 2027")]
    public void The_list_goes_over_as_many_days_as_chosen(int days, string last, string before, string after, string said)
    {
        var first = new DateOnly(2026, 12, 30);
        var look = new CalendarLook(CalendarViews.List, first, first, first.ToDateTime(new(9, 0)), DayOfWeek.Monday, false, Brisbane, []) { Listed = days };
        Assert.Equal((first, DateOnly.Parse(last)), CalendarLook.DaysOf(CalendarViews.List, first, DayOfWeek.Monday, days));
        Assert.Equal((look.To(DateOnly.Parse(before)), look.To(DateOnly.Parse(after)), said), (look.Previous, look.Next, look.Period));
        // A week is a week.
        Assert.EndsWith("first=2027-01-06", (look with { View = CalendarViews.Week }).Next);
    }

    [Fact]
    [Setting("home.parts_order")]
    public void Parts_are_in_the_order_chosen_and_a_new_one_is_last()
    {
        var modules = new ModuleSet([new Alpha(), new Beta(), new Gamma()], new ConfigurationBuilder().Build());
        string[] In(ISettings settings) => [.. modules.InOrder(modules.Known, m => m.Id, settings, Whom.Home).Select(m => m.Id)];
        Assert.Equal(["alpha", "beta", "gamma"], In(new Chosen()));
        // Chosen before there was a gamma.
        Assert.Equal(["beta", "alpha", "gamma"], In(new Chosen().With(modules.Order!, modules.Order!.Of(modules.Order.Read("beta,alpha")!))));
        // Its choices name parts a child may not be told of.
        Assert.False(modules.Order.Children);
        Assert.Null(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()).Order);
    }

    [Fact]
    [Setting("home.parts_order")]
    public void The_order_names_no_part_thats_closed_and_leaves_it_where_it_was()
    {
        var order = new ModuleSet([new Alpha(), new Beta(), new Gamma()], new ConfigurationBuilder().Build()).Order!;
        var closed = new HashSet<string> { "beta" };
        Assert.Equal(("alpha,gamma", "alpha,gamma"), (OrderSeen.Of(order, closed).Usual, OrderSeen.Value(order, closed, "beta,alpha,gamma")));
        Assert.DoesNotContain(OrderSeen.Of(order, closed).Choices!, c => c.Value == "beta");
        Assert.Equal("beta,gamma,alpha", OrderSeen.Kept(order, closed, "gamma,alpha", "beta,alpha,gamma"));
        Assert.Equal("gamma,beta,alpha", OrderSeen.Kept(order, closed, "gamma,alpha", "alpha,beta,gamma"));
        // Named all the same, it's no different from one there isn't.
        Assert.Equal(OrderSeen.Kept(order, closed, "nothing,gamma,alpha", "alpha,beta,gamma"), OrderSeen.Kept(order, closed, "beta,gamma,alpha", "alpha,beta,gamma"));
        Assert.False(OrderSeen.Offered(order, new HashSet<string> { "beta", "gamma" }));
        Assert.Equal((true, "beta,alpha,gamma"), (OrderSeen.Offered(order, new HashSet<string>()), OrderSeen.Value(order, new HashSet<string>(), "beta,alpha,gamma")));
    }

    [Theory]
    [Setting("home.quiet")]
    [Setting("home.quiet_from")]
    [Setting("home.quiet_until")]
    [InlineData("21:00", "07:00", "20:59", false)]
    [InlineData("21:00", "07:00", "21:00", true)]
    [InlineData("21:00", "07:00", "00:00", true)]
    [InlineData("21:00", "07:00", "06:59", true)]
    [InlineData("21:00", "07:00", "07:00", false)]
    [InlineData("12:00", "14:00", "13:00", true)]
    [InlineData("12:00", "14:00", "14:00", false)]
    [InlineData("09:00", "09:00", "09:00", false)]
    public void Quiet_hours_may_go_over_midnight(string from, string until, string at, bool quiet) => Assert.Equal(quiet, QuietHours.Holds(TimeOnly.Parse(from), TimeOnly.Parse(until), TimeOnly.Parse(at)));

    [Fact]
    public void What_was_held_is_counted_and_what_isnt_listed_is_named()
    {
        AfterQuiet.Held Listed(string item) => new("alpha.dinner", item);
        var votes = new AfterQuiet.Held("alpha.votes", null);
        (string, string) Says(params AfterQuiet.Held[] held) => AfterQuiet.Says(held, k => k == "beta.buy" ? ("beta", "Something to buy") : ("alpha", "Plan changes")) is var said ? (said.Body, said.Path) : default;
        Assert.Equal(("There's 1 thing to see.", "/attention"), Says(Listed("a")));
        Assert.Equal(("There are 2 things to see. Also: Plan changes (2).", "/attention"), Says(Listed("a"), Listed("b"), votes, votes));
        // Nothing of it is under the bell, so it goes to where it is.
        Assert.Equal(("Plan changes.", "/alpha"), Says(votes));
        Assert.Equal(("Plan changes, Something to buy.", "/"), Says(votes, new("beta.buy", null)));
    }

    /// <summary>A wrong one could cost a life, so it isn't among what's left out.</summary>
    [Fact]
    [Setting("home.emergency_number")]
    public void The_emergency_number_holds_when_the_rest_is_ignored()
    {
        var reader = new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()), null, true);
        reader.TakeUp(new([new(HouseSettings.Emergency.Id, From.Household, null, "", new("111")), new(HouseSettings.Currency.Id, From.Household, null, "", new("€"))], new Dictionary<string, Guid>(), new(1, default)));
        Assert.Equal(("111", "$"), (reader.Get(HouseSettings.Emergency), reader.Get(HouseSettings.Currency)));
    }

    [Fact]
    [Setting("home.lumen_talks_kept")]
    public void Whose_conversations_would_go_is_told_the_day_and_that_it_can_be_put_back()
    {
        var from = DateTimeOffset.Parse("2027-01-05T15:00Z");
        var one = LumenKeeping.Tells(1, from, Brisbane);
        Assert.Equal("An old conversation with Lumen will be deleted", one.Title);
        // The day where they are.
        Assert.Contains("On Wednesday 6 January, unless you ask something more in it.", one.Detail, StringComparison.Ordinal);
        Assert.Contains("put that back in Settings until then", one.Detail, StringComparison.Ordinal);
        // Changed again, it's another.
        Assert.NotEqual(one.Occasion, LumenKeeping.Tells(1, from.AddMinutes(1), Brisbane).Occasion);
    }

    /// <summary>By what it says it's for: one of these that waited for morning could do harm.</summary>
    [Fact]
    public void What_cant_wait_is_sent_at_any_hour()
    {
        IModule[] parts = [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()];
        var kinds = parts.SelectMany(p => p.Info.Notifications ?? []).ToList();
        Assert.All(kinds.Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Id + " " + k.Title, "timer|medic|dose|frost|time to start|thaw", System.Text.RegularExpressions.RegexOptions.IgnoreCase)), k => Assert.True(k.AnyHour, k.Id));
        Assert.Equal(["cook_timers", "early_steps", "frost", "spray", "start_by", "thaw"], kinds.Where(k => k.AnyHour).Select(k => k.Id).Order());
        // Somebody's at the keyboard, and it lapses in an hour.
        Assert.True(Foyer.Host.Assistants.AssistantStore.Asking.AnyHour);
    }

    [Theory]
    [Setting("home.lumen_talks_kept")]
    [InlineData("90", null, false, 90)]
    [InlineData("forever", null, false, null)]
    [InlineData(null, null, false, null)]
    // Fixed shorter by whoever runs Foyer, it's never shorter than the home chose, and nothing is deleted that the home didn't say to.
    [InlineData("365", "30", false, 365)]
    [InlineData(null, "30", false, null)]
    [InlineData("forever", "30", false, null)]
    // Longer holds.
    [InlineData("30", "365", false, 365)]
    // Started without what's chosen.
    [InlineData("30", null, true, null)]
    public void Only_what_the_home_chose_deletes_conversations(string? home, string? running, bool ignoring, int? days)
    {
        var reader = new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()), null, ignoring);
        var rows = new List<KeptSetting>();
        if (home is not null) rows.Add(new(LumenSettings.TalksKept.Id, From.Household, null, "", new(home)));
        if (running is not null) rows.Add(new(LumenSettings.TalksKept.Id, From.Platform, null, "", new(running, Locked: true)));
        reader.TakeUp(new(rows, new Dictionary<string, Guid>(), new(1, default)));
        Assert.Equal(days, LumenKeeping.InForce(reader));
    }

    /// <summary>A person's, then a device's; the home has no say in it.</summary>
    [Fact]
    [Setting("home.theme")]
    public void Light_or_dark_is_a_persons_and_then_a_devices()
    {
        var alex = Guid.NewGuid();
        var reader = new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()));
        reader.TakeUp(new([new(HouseSettings.Theme.Id, From.Person, alex, "", new("dark"))], new Dictionary<string, Guid> { ["alex"] = alex }, new(1, default)));
        Microsoft.AspNetCore.Http.DefaultHttpContext On(string? cookie)
        {
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = new(new System.Security.Claims.ClaimsIdentity([new("sub", "alex")], "test")) };
            if (cookie is not null) http.Request.Headers.Cookie = "foyer.theme=" + cookie;
            return http;
        }

        Assert.Equal("dark", reader.Get(HouseSettings.Theme, Whom.Asking(On(null))));
        Assert.Equal("light", reader.Get(HouseSettings.Theme, Whom.Asking(On("light"))));
        Assert.Equal("auto", reader.Get(HouseSettings.Theme, Whom.Asking(On("auto"))));
        Assert.Equal("dark", reader.Get(HouseSettings.Theme, Whom.Asking(On("mauve"))));
        Assert.Equal("auto", reader.Get(HouseSettings.Theme, Whom.Person("robin")));
        // What's saved for being offline is drawn again when any of it changes.
        Assert.NotEqual(HouseSettings.LookOf(reader, On(null)), HouseSettings.LookOf(reader, On("light")));
    }
}
