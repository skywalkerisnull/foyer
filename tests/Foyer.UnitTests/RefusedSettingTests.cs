using Foyer.Host.Home;

namespace Foyer.UnitTests;

/// <summary>What's said when a setting can't be what was asked: which one, in quotes, and what it can be.</summary>
public class RefusedSettingTests
{
    private static readonly Setting Soon = Setting.Number("a.soon", null, "How far ahead is soon", "", 7, 1, 30) with { Measure = "days", Highest = SettingLevel.Household, Lowest = SettingLevel.Person };
    private static readonly Setting Style = Setting.Choice("a.style", null, "Style", "", "a", [("a", "Plain"), ("b", "Fancy"), ("c", "Both")]) with { Highest = SettingLevel.Household, Lowest = SettingLevel.Person };

    private static string? No(Setting setting, string value, params (From At, Said Says)[] above) => No(setting, From.Household, value, above);
    private static string? No(Setting setting, From at, string value, params (From At, Said Says)[] above) => SettingRules.Refusal(setting, at, value, above.ToDictionary(a => a.At, a => a.Says));
    private static Setting Homes(Setting setting) => setting with { Highest = SettingLevel.Household, Lowest = SettingLevel.Household };

    [Fact]
    public void A_number_says_from_what_to_what_and_of_what()
    {
        Assert.Equal("“How far ahead is soon” has to be from 1 to 30 days.", No(Soon, "45"));
        Assert.Equal("“How far ahead is soon” has to be from 1 to 30 days.", No(Soon, "0"));
        Assert.Equal("“How far ahead is soon” has to be a whole number, from 1 to 30 days.", No(Soon, "2.5"));
        Assert.Equal("“How far ahead is soon” has to be a whole number, from 1 to 30 days.", No(Soon, ""));
        Assert.Equal("“Low” has to be from 25 to 50%.", No(Homes(Setting.Number("a.low", null, "Low", "", 30, 25, 50) with { Measure = "%" }), "60"));
        Assert.Equal("“Rows” has to be from 1 to 9.", No(Homes(Setting.Number("a.rows", null, "Rows", "", 3, 1, 9)), "10"));
        Assert.Equal("“Timers” has to be whole numbers from 1 to 120 minutes, with commas between them.", No(Homes(Setting.Numbers("a.timers", null, "Timers", "", [5], 1, 120) with { Measure = "minutes" }), "5,500"));
    }

    [Fact]
    public void A_length_of_time_and_a_size_are_said_in_their_units()
    {
        static Setting Lasts(TimeSpan least, TimeSpan most) => Homes(Setting.Duration("a.lasts", null, "Wait", "", most, least, most));
        Assert.Equal("“Wait” has to be from 1 to 30 minutes.", No(Lasts(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30)), "5"));
        Assert.Equal("“Wait” has to be from 30 seconds to 1 hour.", No(Lasts(TimeSpan.FromSeconds(30), TimeSpan.FromHours(1)), "5"));
        Assert.Equal("“Wait” has to be from 0 to 10 minutes.", No(Lasts(TimeSpan.Zero, TimeSpan.FromMinutes(10)), "-5"));
        Assert.Equal("“Largest” has to be from 100 KB to 10 MB.", No(Homes(Setting.Size("a.size", null, "Largest", "", 1024 * 1024, 100 * 1024, 10 * 1024 * 1024)), "5"));
    }

    [Fact]
    public void A_time_of_day_says_between_which()
    {
        Assert.Equal($"“Eat at” has to be from {Clock(16)} to {Clock(20)}.", No(Homes(Setting.TimeOfDay("a.eat", null, "Eat at", "", new(18, 0), new(16, 0), new(20, 0))), "23:00"));
        Assert.Equal("“Eat at” has to be a time of day, such as 18:30.", No(Homes(Setting.TimeOfDay("a.eat", null, "Eat at", "", new(18, 0))), "teatime"));
        static string Clock(int hour) => SettingWords.Limit(SettingKind.TimeOfDay, hour * 60);
    }

    [Fact]
    public void One_with_choices_names_them()
    {
        Assert.Equal("“Style” has to be Plain, Fancy or Both.", No(Style, "z"));
        Assert.Equal("“On” has to be on or off.", No(Homes(Setting.Flag("a.on", null, "On", "", true)), "maybe"));
        Assert.Equal("“Zone” has to be a time zone, such as Australia/Brisbane.", No(Homes(Setting.Zone("a.zone", null, "Zone", "", "UTC")), "Mars/Base"));
        Assert.Equal("“Order” has to be Plain and Fancy, in any order.", No(Homes(Setting.Order("a.order", null, "Order", "", [("a", "Plain"), ("b", "Fancy")])), "z"));
        Assert.Equal("“Name” has to be 20 letters or fewer, on one line.", No(Homes(Setting.Words("a.name", null, "Name", "", "x", 20)), new string('x', 21)));
        Assert.Equal("“Sign” has to be Dollars, $; Pounds, £; or Euros, €.", No(Homes(Setting.Choice("a.sign", null, "Sign", "", "$", [("$", "Dollars, $"), ("£", "Pounds, £"), ("€", "Euros, €")])), "z"));
        // Too many to say at once.
        var many = Homes(Setting.Choice("a.many", null, "Many", "", "0", [.. Enumerable.Range(0, 40).Select(n => ($"{n}", $"The choice that's number {n}"))]));
        Assert.Equal("“Many” has to be one of its choices.", No(many, "z"));
    }

    [Fact]
    public void Narrower_limits_are_said_with_whose_they_are()
    {
        // Whether or not it could have been that anywhere else.
        foreach (var asked in new[] { "20", "45" })
        {
            Assert.Equal("“How far ahead is soon” can't be that here. Your home allows 3 to 14 days.", No(Soon, From.Person, asked, (From.Household, new(Least: 3, Most: 14))));
            Assert.Equal("“How far ahead is soon” can't be that here. Whoever runs Foyer allows 3 to 14 days.", No(Soon, asked, (From.Platform, new(Least: 3, Most: 14))));
        }

        Assert.Equal("“How far ahead is soon” can't be that here. Your home allows 5 days.", No(Soon, From.Person, "20", (From.Household, new(Least: 5, Most: 5))));
        Assert.Equal("“Style” can't be that here. Your home allows Plain or Both.", No(Style, From.Person, "b", (From.Household, new(Choices: ["a", "c"]))));
        // One that's no tighter is no limit of anybody's.
        Assert.Equal("“How far ahead is soon” has to be from 1 to 30 days.", No(Soon, "45", (From.Platform, new(Least: 1, Most: 90))));
        // Whoever runs Foyer, held to what they've just said themselves.
        Assert.Equal("“How far ahead is soon” can't be that here. Its limits are 1 to 14 days.", No(Soon, From.Platform, "20", (From.Platform, new("20", Most: 14, Locked: true))));
    }

    [Fact]
    public void Limits_that_cant_be_say_what_they_can()
    {
        Assert.Equal("“How far ahead is soon” can only be limited to something from 1 to 30 days.", SettingRules.Unfit(Soon, From.Platform, new(Most: 45)));
        Assert.Equal("“How far ahead is soon” can't have a least that's more than its most.", SettingRules.Unfit(Soon, From.Platform, new(Least: 9, Most: 5)));
        Assert.Equal("“Style” needs at least one choice left.", SettingRules.Unfit(Style, From.Platform, new(Choices: [])));
        Assert.Equal("“Style” needs at least one choice left.", SettingRules.Unfit(Style, From.Platform, new(Choices: [""])));
        Assert.Equal("“Style” can only be limited to Plain, Fancy or Both.", SettingRules.Unfit(Style, From.Platform, new(Choices: ["z"])));
        Assert.Equal("“Style” has no least or most.", SettingRules.Unfit(Style, From.Platform, new(Least: 1)));
    }

    [Fact]
    public void Any_other_refusal_has_the_title_in_quotes_too()
    {
        Assert.Equal("“How far ahead is soon” is fixed for the home.", No(Soon, From.Person, "5", (From.Household, new("7", Locked: true))));
        Assert.Equal("“How far ahead is soon” isn't set there.", No(Soon, From.Subject, "5") ?? No(Homes(Soon), From.Person, "5"));
        // A title that quotes something itself is still seen to begin and end.
        Assert.Equal("“‘Start again’ kept for” has to be from 1 to 30 days.", No(Soon with { Title = "“Start again” kept for" }, "45"));
        Assert.Equal("“‘Tell me when’ waits for” has to be from 1 to 30 days.", No(Soon with { Title = "\"Tell me when\" waits for" }, "45"));
    }
}
