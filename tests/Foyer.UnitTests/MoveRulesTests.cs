using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Moving;
using Foyer.Host.Weather;

namespace Foyer.Tests;

/// <summary>ADR-0027: a move is within one time zone for now, and says what it changes before it does.</summary>
public sealed class MoveRulesTests
{
    private static readonly DateTimeOffset Winter = new(2027, 6, 10, 2, 0, 0, TimeSpan.Zero);

    private static HomeEntity Home(string name, string town, short source = PlaceFacts.OpenMeteo) => new() { Name = name, Town = town, Zone = "Australia/Sydney", Source = source };
    private static TimeZoneInfo Zone(string id) => Zones.Find(id)!;

    [Theory]
    [InlineData("Australia/Melbourne", null)]
    [InlineData("Australia/Hobart", null)]
    [InlineData("Australia/Sydney", null)]
    [InlineData("Australia/Perth", "2 hours behind here")]
    [InlineData("Australia/Adelaide", "30 minutes behind here")]
    [InlineData("Pacific/Auckland", "2 hours ahead of here")]
    // The same in winter, and not in summer.
    [InlineData("Australia/Brisbane", "1 hour behind here from October")]
    public void Clocks_that_agree_all_year_are_one_zone_whatever_theyre_called(string there, string? differs)
    {
        Assert.Equal(differs, MoveRules.Differs(Zone(there), Zone("Australia/Sydney"), Winter));
        Assert.Equal(differs is null, MoveRules.ClocksAgree(Zone(there), Zone("Australia/Sydney"), Winter));
        Assert.Equal(differs is null ? null : $"Fernmere is {differs}. Foyer can’t move a home to another time zone yet, so the clock here stays as it is.", MoveRules.Refuses("Fernmere", Zone(there), Zone("Australia/Sydney"), Winter));
    }

    [Fact]
    public void Every_town_in_the_list_has_a_clock()
    {
        var zones = "abcdefghijklmnopqrstuvwxyz".SelectMany(a => "aeiouylrhntmcgw".SelectMany(b => Towns.Starting($"{a}{b}"))).GroupBy(t => t.State).ToDictionary(s => s.Key, s => s.Select(t => t.Zone).Where(z => z != "Australia/Broken_Hill").Distinct().Single());
        Assert.Equal(8, zones.Count);
        Assert.All(zones.Values, z => Assert.Contains(z, Setting.TimeZones));
        Assert.Equal("Australia/Broken_Hill", Towns.Starting("Broken Hill").First().Zone);
    }

    [Fact]
    public void Those_with_the_homes_clock_come_first_however_small()
    {
        Assert.DoesNotContain("Port Douglas", Towns.Starting("port").Select(t => t.Name));
        var found = Towns.Starting("port", z => z == "Australia/Brisbane").ToList();
        Assert.Equal(["Port Douglas", "Port Macquarie", "Port Melbourne"], found.Take(3).Select(t => t.Name));
        Assert.Equal(Towns.Most, found.Count);
    }

    /// <summary>To the end of the last day at home, whatever time it was pressed.</summary>
    [Fact]
    [Setting("home.move_take_back")]
    public void Its_taken_back_until_the_end_of_a_day()
    {
        Assert.Equal(new DateOnly(2027, 6, 24), MoveRules.TakeBackUntil(Winter, 14, Zone("Australia/Sydney")));
        // After midnight at home, and still the day before in UTC.
        Assert.Equal(new DateOnly(2027, 6, 14), MoveRules.TakeBackUntil(new(2027, 6, 10, 20, 0, 0, TimeSpan.Zero), 3, Zone("Australia/Sydney")));
    }

    [Fact]
    public void What_isnt_known_of_the_new_place_is_said()
    {
        var (from, to) = (Home("Gullhaven", "Gullhaven, New South Wales"), Home("Fernmere", "Fernmere, Tasmania"));
        (from.SuggestedClimate, from.ClimateTo) = ((short)Foyer.Climate.WarmTemperate, new(2026, 12, 31));
        Assert.Equal(["Home: Gullhaven, Fernmere", "Time: Sydney time, The same", "Weather: Gullhaven, Fernmere", "Climate: Warm temperate, Not known yet", "Frost: Hardly ever, Not known yet"], Said(from, to));

        (to.SuggestedClimate, to.ClimateTo, to.FirstFrost, to.LastFrost) = ((short)Foyer.Climate.CoolTemperate, new(2026, 12, 31), new(2000, 5, 3), new(2000, 9, 12));
        Assert.Equal(["Climate: Warm temperate, Cool temperate", "Frost: Hardly ever, 3 May to 12 September"], Said(from, to)[3..]);
    }

    /// <summary>A home with no weather isn't given any by moving.</summary>
    [Fact]
    public void Weather_nobody_chose_isnt_started()
    {
        Assert.Equal(["Home: Ours, Fernmere", "Time: Sydney time, The same", "Weather: None, None until you choose"], Said(Home("Ours", ""), Home("Fernmere", "Fernmere, Tasmania")));
        Assert.Contains("stays quiet", MoveRules.Place(Home("Ours", "Gullhaven", PlaceFacts.HomeAssistant), Home("Fernmere", "Fernmere"), Zone("Australia/Sydney")).Changes[2].Note, StringComparison.Ordinal);
    }

    private static List<string> Said(HomeEntity from, HomeEntity to) => [.. MoveRules.Place(from, to, Zone("Australia/Sydney")).Changes.Select(c => $"{c.What}: {c.Now}, {c.After}")];
}
