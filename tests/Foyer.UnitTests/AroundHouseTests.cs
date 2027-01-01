using Foyer.Contracts.Home.V1;
using Foyer.Host.Calendar;

namespace Foyer.UnitTests;

/// <summary>"Around the house": what any part says is work about the home, in one list, from invented parts.</summary>
public sealed class AroundHouseTests
{
    private static readonly DateOnly Today = new(2026, 6, 3);
    private static readonly Guid Kim = new("00000000-0000-0000-0000-00000000000a"), Robin = new("00000000-0000-0000-0000-00000000000b");
    private static readonly HomePeople People = new([new(Kim, "Kim", 1, PersonKind.Adult, null, true), new(Robin, "Robin", 2, PersonKind.Child, null, true)], "1");
    private static DatedItem Item(int day, string title, AroundHome? around, TimeOnly? time = null, TimeOnly? until = null) => new(Today.AddDays(day), time, title, "", "/x/y", Until: until, Around: around);

    private static readonly (string, DatedItem)[] All =
    [
        ("alpha", Item(0, "Dinner", null)),
        ("beta", Item(0, "Mow", new(AroundKind.Garden, Robin, GardenWaste: true))),
        ("beta", Item(7, "Trim the hedge", new(AroundKind.Garden, GardenWaste: true))),
        ("gamma", Item(0, "Gutters", new(AroundKind.Job))),
        ("gamma", Item(0, "Piano tuner", new(AroundKind.Job, Kim, Booked: true), new(9, 0), new(11, 0))),
        ("gamma", Item(-9, "Wipe the fan", new(AroundKind.Job, Kim))),
        ("gamma", Item(-1, "Bins collected", new(AroundKind.Bins, GardenWaste: true, Bins: [new("Old", "#111111")]))),
        ("gamma", Item(0, "Bins collected", new(AroundKind.Bins, Kim, Bins: [new("Red", "#d5224f")]))),
        ("gamma", Item(5, "Bins collected", new(AroundKind.Bins, GardenWaste: true, Bins: [new("Green", "#27b981", "#2b2e30")]))),
    ];

    [Fact]
    public void Its_by_day_late_first_then_bins_then_by_the_clock()
    {
        var found = AroundGrpcService.Gather(All, Today, 7, People, Kim, false);
        // A dinner isn't work about the home, a truck that has been is nobody's work, and a week on is another week.
        Assert.Equal(["Wipe the fan", "Bins collected", "Piano tuner", "Mow", "Gutters", "Bins collected"], found.Select(e => e.Title));
        Assert.Equal([true, false, false, false, false, false], found.Select(e => e.Late));
        Assert.Equal(("09:00", "11:00", true, "Kim", true), (found[2].Start, found[2].End, found[2].Booked, found[2].PersonName, found[2].IsMine));
        Assert.Equal(new CalendarBin { Name = "Green", Lid = "#27b981", Body = "#2b2e30" }, Assert.Single(found[^1].Bins));
    }

    [Fact]
    public void Whats_cut_says_when_the_gardens_bin_goes()
    {
        var found = AroundGrpcService.Gather(All, Today, 14, People, Kim, false);
        Assert.Equal("2026-06-08", found.Single(e => e.Title == "Mow").GardenWasteOn);
        // None is known after that one, so nothing is said.
        Assert.Equal("", found.Single(e => e.Title == "Trim the hedge").GardenWasteOn);
        Assert.Equal("", found.Single(e => e.Title == "Gutters").GardenWasteOn);
    }

    [Fact]
    public void Mine_is_whats_mine_across_the_parts()
    {
        Assert.Equal(["Wipe the fan", "Bins collected", "Piano tuner"], AroundGrpcService.Gather(All, Today, 7, People, Kim, true).Select(e => e.Title));
        Assert.Equal(["Mow"], AroundGrpcService.Gather(All, Today, 7, People, Robin, true).Select(e => e.Title));
        Assert.Empty(AroundGrpcService.Gather(All, Today, 7, People, null, true));
    }

    [Fact]
    public void Home_says_todays_or_whats_next()
    {
        string Words(int from) => Foyer.Host.Components.AroundLine.Words(Said(AroundGrpcService.Gather(All, Today.AddDays(from), 7, People, Kim, false), Today.AddDays(from)));
        static ListAroundHouseResponse Said(IReadOnlyList<AroundHouseEntry> all, DateOnly today) => new() { Today = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Entries = { all } };
        Assert.Equal("Today: Bins collected, Piano tuner and 2 more. 1 late", Words(0));
        Assert.Equal("Next, Monday: Bins collected. 4 late", Words(1));
    }

    [Fact]
    public void The_home_a_phone_saves_has_nothing_of_a_part_that_keeps_nothing()
    {
        var all = new ListAroundHouseResponse { Today = "2026-06-03", Entries = { AroundGrpcService.Gather(All, Today, 7, People, Kim, false) } };
        var kept = Foyer.Host.Components.AroundLine.ToKeep(all, [new("beta", "Beta", "", "box", "#fff", [], []), new("gamma", "Gamma", "", "box", "#fff", [], []) { KeepsNothing = true }]);
        Assert.Equal(["Mow"], kept.Entries.Select(e => e.Title));
    }
}
