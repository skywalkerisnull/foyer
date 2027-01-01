using System.Globalization;
using Foyer;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Upkeep;
using Tablinum.Web;

namespace Tablinum.UnitTests;

/// <summary>Jobs for the whole house, done once, booked, or only when they're wanted.</summary>
public class HouseJobsTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);
    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static Schedule Every(int months) => new() { Every = new Every { Count = months, Unit = Unit.Months } };
    private static readonly int Early = TablinumSettings.EarlyCounts.Usually();

    [Fact]
    public void Done_once_is_over_and_taken_back_is_due_again()
    {
        var was = new JobDates(D("2027-01-10"), null, DueBy.Person);
        var after = UpkeepDates.Finish(new Rhythm.Once(), was, D("2027-01-08"), Early);
        Assert.Equal((null, D("2027-01-08")), (after.Due, after.Done));
        var work = new Finished(Guid.CreateVersion7(), D("2027-01-08"), was, null);
        Assert.Equal(was, UpkeepDates.Without(new Rhythm.Once(), [work], work.Id, after, Early).Dates);
    }

    [Fact]
    public void Only_when_its_needed_is_never_due()
    {
        Assert.Null(UpkeepDates.First(new Rhythm.WhenNeeded(), D("2026-01-01"), Today, Early));
        Assert.Null(UpkeepDates.Finish(new Rhythm.WhenNeeded(), new(null, null), Today, Early).Due);
    }

    [Fact]
    public void A_spare_battery_is_what_is_left_after_every_job()
    {
        Need[] needs = [new("Change the battery", new(2027, 1, 1), 2)];
        Assert.Null(Shortages.Of(4, needs, 2));
        Assert.Equal(new Shortage(1, null, Shortages.NextLow), Shortages.Of(3, needs, 2));
        // What has a day goes first.
        Assert.Equal(new Shortage(1, new(2027, 1, 1), "Change the battery"), Shortages.Of(1, needs, 2));
        Assert.Null(Shortages.Of(0, []));
    }

    [Theory]
    [InlineData("", "", "The whole house")]
    [InlineData("", "Hallway", "Hallway")]
    [InlineData("Smoke alarms", "", "Smoke alarms")]
    [InlineData("Smoke alarms", "Hallway", "Smoke alarms, Hallway")]
    public void What_its_for(string thing, string place, string said) => Assert.Equal(said, Text.For(thing, place));

    [Fact]
    public void A_things_own_place_isnt_said_but_a_rooms_is()
    {
        Assert.Equal("Dishwasher", Text.For(new Job { ThingId = "t", ThingName = "Dishwasher", Place = "Kitchen" }));
        Assert.Equal("Sensors, Study", Text.For(new Job { ThingId = "t", ThingName = "Sensors", Place = "Study", RoomId = "r" }));
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("09:00", "", "from 9 am")]
    [InlineData("09:00", "11:00", "9 am to 11 am")]
    [InlineData("09:30", "13:00", "9:30 am to 1 pm")]
    public void Times_of_a_booking(string from, string until, string said) => Assert.Equal(said, Text.Times(new Booking { From = from, Until = until }));

    [Fact]
    public void Booked_isnt_due()
    {
        var job = new Job { NextDue = "2026-12-20", Schedule = Every(12) };
        Assert.Equal("Was due 20 December", Text.When(job, Today));
        job.Booking = new Booking { On = "2026-12-28", From = "09:00", Until = "11:00" };
        Assert.Equal("Booked for tomorrow, 9 am to 11 am", Text.When(job, Today));
        Assert.Equal(D("2026-12-28"), Text.On(job));
        job.Booking.On = "2026-12-26";
        Assert.StartsWith("Was booked for yesterday", Text.When(job, Today), StringComparison.Ordinal);
        Assert.Equal("Only when it's needed", Text.When(new Job { Schedule = new() { WhenNeeded = new() } }, Today));
        Assert.Equal("Just once", Text.Often(new() { Once = new() }));
    }

    /// <summary>It asks whether it happened, and never says it's overdue.</summary>
    [Fact]
    public void After_the_day_it_asks()
    {
        GetOverviewResponse On(string today) => new() { Today = today, Due = { new Job { Id = "a", Name = "Pest control", NextDue = "2026-12-01", Schedule = Every(12), Booking = new() { On = "2026-12-27", From = "09:00", TradeName = "Ant & Co" } } } };
        var then = Assert.Single(HouseAttention.For(On("2026-12-27"), false, false));
        Assert.Equal(("Pest control", "The whole house. Booked for today, from 9 am, Ant & Co"), (then.Title, then.Detail));
        var after = Assert.Single(HouseAttention.For(On("2026-12-28"), false, false));
        Assert.Equal("Pest control: did it happen?", after.Title);
        Assert.DoesNotContain("due", after.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(then.Occasion, after.Occasion);
    }

    [Theory]
    [InlineData(1, "1 day")]
    [InlineData(20, "20 days")]
    [InlineData(21, "3 weeks")]
    [InlineData(240, "8 months")]
    [InlineData(731, "2 years")]
    public void How_long_a_battery_lasted(int days, string said) => Assert.Equal(said, Text.Lasted(days));

    /// <summary>A figure is somebody's who is responsible for it, with where to read it; without one it's left for the person.</summary>
    [Fact]
    public void Quick_starts_say_where_a_figure_is_from()
    {
        Assert.Equal(["Pest control", "Test the smoke alarms", "Change smoke alarm batteries", "Replace the smoke alarms", "Clean the gutters", "Service the air conditioner", "Termite inspection"], QuickStart.All.Select(q => q.Name));
        Assert.All(QuickStart.All, q => Assert.Equal(q.Count is null, q.Source is null));
        Assert.All(QuickStart.All.Where(q => q.Source is not null), q => Assert.Matches(@"^https://[a-z.]+\.gov\.au/", q.Source));
    }

    [Fact]
    public void Nobody_chosen_and_a_new_name_is_the_new_one()
    {
        var said = new BookingInput { On = "2027-01-05", From = "09:00:00", Trade = "t", Name = "Ant & Co", Cost = "1,149" }.Read(costs: true);
        Assert.Equal(("", "Ant & Co", "09:00", 114900), (said.TradeId, said.TradeName, said.From, said.CostCents));
        Assert.Equal(0, new BookingInput { Cost = "nonsense" }.Read(costs: false).CostCents);
        Assert.True(Assert.Throws<ApiValidationException>(() => new BookingInput { Cost = "nonsense" }.Read(costs: true)).Fields.ContainsKey("booking.costCents"));
    }
}
